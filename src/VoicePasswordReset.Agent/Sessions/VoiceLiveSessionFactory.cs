using Azure.AI.VoiceLive;
using Azure.Identity;
using VoicePasswordReset.Agent.Tools;

namespace VoicePasswordReset.Agent.Sessions;

public sealed class VoiceLiveSessionFactory : IVoiceLiveSessionFactory
{
    private readonly VoiceLiveOptions _options;
    private readonly VoiceToolDispatcher _toolDispatcher;
    private readonly DefaultAzureCredential _credential = new();
    private readonly Lazy<VoiceLiveClient> _client;

    public VoiceLiveSessionFactory(VoiceLiveOptions options, VoiceToolDispatcher toolDispatcher)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _toolDispatcher = toolDispatcher ?? throw new ArgumentNullException(nameof(toolDispatcher));
        _client = new Lazy<VoiceLiveClient>(
            () => new VoiceLiveClient(new Uri(_options.Endpoint), _credential));
    }

    public async Task<VoiceLiveCallSession> CreateAsync(string callContextId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(callContextId);
        ValidateEndpoint(_options.Endpoint);
        var sessionOptions = VoiceLiveSessionConfiguration.Create(_options, callContextId, _toolDispatcher.IsSyntheticProvider);
        var session = await _client.Value.StartSessionAsync(_options.Model, cancellationToken).ConfigureAwait(false);

        try
        {
            await session.ConfigureSessionAsync(sessionOptions, cancellationToken).ConfigureAwait(false);
            await session.StartResponseAsync(cancellationToken).ConfigureAwait(false);
            return new VoiceLiveCallSession(
                new VoiceLiveSdkTransport(session),
                _toolDispatcher,
                callContextId);
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static void ValidateEndpoint(string endpoint)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
            throw new InvalidOperationException(
                "VoiceLive:Endpoint must be an HTTPS URL without user info, query, or fragment.");
    }
}
