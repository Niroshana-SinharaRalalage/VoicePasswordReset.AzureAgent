using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using VoicePasswordReset.Agent.Sessions;
using VoicePasswordReset.Host.Media;

namespace VoicePasswordReset.Host;

public sealed class BrowserVoiceEndpoint
{
    private readonly string? _accessToken;
    private readonly string? _allowedOrigin;
    private readonly SemaphoreSlim _sessionSlot = new(1, 1);
    private readonly BrowserMediaSessionBridge _bridge;
    private readonly ICallContextStore _store;
    private readonly ILogger<BrowserVoiceEndpoint> _logger;
    public string? WebSocketOrigin { get; }

    public BrowserVoiceEndpoint(
        IConfiguration configuration,
        BrowserMediaSessionBridge bridge,
        ICallContextStore store,
        ILogger<BrowserVoiceEndpoint> logger)
    {
        _accessToken = configuration["BrowserVoice:AccessToken"];
        _allowedOrigin = configuration["BrowserVoice:AllowedOrigin"];
        _bridge = bridge;
        _store = store;
        _logger = logger;

        if (string.IsNullOrEmpty(_accessToken) && string.IsNullOrEmpty(_allowedOrigin))
            return;

        if (string.IsNullOrWhiteSpace(_accessToken) || _accessToken.Length < 32 ||
            Encoding.UTF8.GetByteCount(_accessToken) > 512 ||
            !Uri.TryCreate(_allowedOrigin, UriKind.Absolute, out var origin) ||
            (origin.Scheme != Uri.UriSchemeHttps && !(origin.IsLoopback && origin.Scheme == Uri.UriSchemeHttp)) ||
            origin.GetLeftPart(UriPartial.Authority) != _allowedOrigin)
            throw new InvalidOperationException("Browser voice requires a strong access token and an allowed HTTPS origin.");

        WebSocketOrigin = new UriBuilder(origin)
        {
            Scheme = origin.Scheme == Uri.UriSchemeHttps ? "wss" : "ws",
            Port = origin.IsDefaultPort ? -1 : origin.Port
        }.Uri.GetLeftPart(UriPartial.Authority);
    }

    public async Task<IResult> HandleAsync(HttpContext context)
    {
        if (string.IsNullOrEmpty(_accessToken))
            return Results.Problem(statusCode: 503, title: "Browser voice is not configured.");
        if (!context.WebSockets.IsWebSocketRequest)
            return Results.BadRequest();
        if (!string.Equals(context.Request.Headers.Origin.ToString(), _allowedOrigin, StringComparison.Ordinal))
            return Results.StatusCode(403);
        if (!await _sessionSlot.WaitAsync(0, context.RequestAborted))
            return Results.Problem(statusCode: 429, title: "A voice session is already in progress.");

        try
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            using var sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            sessionCancellation.CancelAfter(TimeSpan.FromMinutes(5));

            using var authenticationCancellation = CancellationTokenSource.CreateLinkedTokenSource(sessionCancellation.Token);
            authenticationCancellation.CancelAfter(TimeSpan.FromSeconds(10));
            var buffer = new byte[512];
            var received = await socket.ReceiveAsync(buffer.AsMemory(), authenticationCancellation.Token);
            if (received.MessageType != WebSocketMessageType.Text || !received.EndOfMessage ||
                !TokensMatch(buffer.AsSpan(0, received.Count), _accessToken))
            {
                await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, "Access denied.", sessionCancellation.Token);
                return Results.Empty;
            }

            var callContext = new CallContext { CallContextId = Guid.NewGuid().ToString("N") };
            _store.Add(callContext);
            try
            {
                await socket.SendAsync(
                    Encoding.UTF8.GetBytes("{\"kind\":\"Ready\"}"),
                    WebSocketMessageType.Text,
                    true,
                    sessionCancellation.Token);
                await _bridge.RunAsync(socket, callContext, sessionCancellation.Token);
            }
            finally
            {
                _store.Update(callContext.CallContextId, call =>
                {
                    call.LifecycleStatus = CallLifecycleStatus.Terminal;
                    return true;
                });
            }

            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Session ended.", CancellationToken.None);
            return Results.Empty;
        }
        catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
        {
            _logger.LogWarning("Browser voice session expired or authentication timed out.");
            return Results.Empty;
        }
        finally
        {
            _sessionSlot.Release();
        }
    }

    private static bool TokensMatch(ReadOnlySpan<byte> supplied, string expected)
    {
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        var suppliedHash = SHA256.HashData(supplied);
        return CryptographicOperations.FixedTimeEquals(expectedHash, suppliedHash);
    }
}
