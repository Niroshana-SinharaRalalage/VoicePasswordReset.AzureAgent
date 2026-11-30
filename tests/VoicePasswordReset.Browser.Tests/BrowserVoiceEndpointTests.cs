using System.Net;
using System.Net.WebSockets;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VoicePasswordReset.Agent.Sessions;
using VoicePasswordReset.Host;
using VoicePasswordReset.Host.Media;

namespace VoicePasswordReset.Browser.Tests;

public sealed class BrowserVoiceEndpointTests
{
    private const string Token = "test-token-with-at-least-32-characters";
    private const string Origin = "http://localhost:1234";

    [Fact]
    public async Task DisabledAndWrongOriginCannotStartSessions()
    {
        await using var disabled = await TestHost.StartAsync(enabled: false);
        using var http = new HttpClient();
        using var response = await http.GetAsync(new Uri(disabled.Address, "/api/browser-voice"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);

        await using var host = await TestHost.StartAsync(enabled: true);
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", "http://localhost:1235");
        socket.Options.CollectHttpResponseDetails = true;
        await Assert.ThrowsAsync<WebSocketException>(() => socket.ConnectAsync(host.WebSocketAddress, CancellationToken.None));
        Assert.Equal(HttpStatusCode.Forbidden, socket.HttpStatusCode);
        Assert.Empty(host.Store.GetAll());
    }

    [Fact]
    public async Task RejectsWrongTokenWithoutCreatingCallContext()
    {
        await using var host = await TestHost.StartAsync(enabled: true);
        using var socket = await ConnectAsync(host);
        await SendTextAsync(socket, "wrong-token");
        var result = await socket.ReceiveAsync(new byte[512], CancellationToken.None);
        Assert.Equal(WebSocketMessageType.Close, result.MessageType);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, result.CloseStatus);
        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
        Assert.Empty(host.Store.GetAll());
    }

    [Fact]
    public async Task LimitsConcurrencyAndMarksEachDisconnectedContextTerminal()
    {
        await using var host = await TestHost.StartAsync(enabled: true);
        using var first = await ConnectAsync(host);
        await SendTextAsync(first, Token);
        Assert.Equal("""{"kind":"Ready"}""", await ReceiveTextAsync(first));
        var firstContext = Assert.Single(host.Store.GetAll());
        Assert.Equal(CallLifecycleStatus.Active, firstContext.LifecycleStatus);

        using var rejected = new ClientWebSocket();
        rejected.Options.SetRequestHeader("Origin", Origin);
        rejected.Options.CollectHttpResponseDetails = true;
        await Assert.ThrowsAsync<WebSocketException>(() => rejected.ConnectAsync(host.WebSocketAddress, CancellationToken.None));
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.HttpStatusCode);

        await first.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
        await WaitForTerminalAsync(firstContext);

        using var second = await ConnectEventuallyAsync(host);
        await SendTextAsync(second, Token);
        Assert.Equal("""{"kind":"Ready"}""", await ReceiveTextAsync(second));
        Assert.Equal(2, host.Store.GetAll().Count);
        Assert.NotEqual(firstContext.CallContextId, host.Store.GetAll().Last().CallContextId);
        var secondContext = host.Store.GetAll().Last();
        await second.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
        await WaitForTerminalAsync(secondContext);
        Assert.Equal(0, host.Factory.CreateCount);
    }

    [Fact]
    public void RejectsIncompleteOrWeakConfiguration()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["BrowserVoice:AccessToken"] = "short",
            ["BrowserVoice:AllowedOrigin"] = Origin
        }).Build();
        Assert.Throws<InvalidOperationException>(() => new BrowserVoiceEndpoint(
            configuration, new BrowserMediaSessionBridge(new FakeFactory()), new InMemoryCallContextStore(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<BrowserVoiceEndpoint>.Instance));
    }

    private static async Task<ClientWebSocket> ConnectAsync(TestHost host)
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", Origin);
        try
        {
            await socket.ConnectAsync(host.WebSocketAddress, CancellationToken.None);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static async Task<ClientWebSocket> ConnectEventuallyAsync(TestHost host)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            try { return await ConnectAsync(host); }
            catch (WebSocketException) when (!timeout.IsCancellationRequested)
            {
                await Task.Delay(20, timeout.Token);
            }
        }
    }

    private static Task SendTextAsync(ClientWebSocket socket, string value) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(value), WebSocketMessageType.Text, true, CancellationToken.None);

    private static async Task<string> ReceiveTextAsync(ClientWebSocket socket)
    {
        var buffer = new byte[512];
        var result = await socket.ReceiveAsync(buffer, CancellationToken.None);
        Assert.Equal(WebSocketMessageType.Text, result.MessageType);
        Assert.True(result.EndOfMessage);
        return Encoding.UTF8.GetString(buffer, 0, result.Count);
    }

    private static async Task WaitForTerminalAsync(CallContext context)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (context.LifecycleStatus != CallLifecycleStatus.Terminal)
            await Task.Delay(20, timeout.Token);
    }

    private sealed class FakeFactory : IVoiceLiveSessionFactory
    {
        public int CreateCount { get; private set; }
        public Task<VoiceLiveCallSession> CreateAsync(string callContextId, CancellationToken cancellationToken)
        {
            CreateCount++;
            throw new InvalidOperationException("The test should not start a Voice Live session.");
        }
    }

    private sealed class TestHost(WebApplication app, InMemoryCallContextStore store, FakeFactory factory) : IAsyncDisposable
    {
        public InMemoryCallContextStore Store => store;
        public FakeFactory Factory => factory;
        public Uri Address => new(app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        public Uri WebSocketAddress => new UriBuilder(Address) { Scheme = "ws", Path = "/api/browser-voice" }.Uri;

        public static async Task<TestHost> StartAsync(bool enabled)
        {
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            if (enabled)
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["BrowserVoice:AccessToken"] = Token,
                    ["BrowserVoice:AllowedOrigin"] = Origin
                });
            var store = new InMemoryCallContextStore();
            var factory = new FakeFactory();
            var endpoint = new BrowserVoiceEndpoint(
                builder.Configuration, new BrowserMediaSessionBridge(factory), store,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<BrowserVoiceEndpoint>.Instance);
            var app = builder.Build();
            app.UseWebSockets();
            app.MapGet("/api/browser-voice", (Delegate)endpoint.HandleAsync);
            await app.StartAsync();
            return new TestHost(app, store, factory);
        }

        public async ValueTask DisposeAsync() => await app.DisposeAsync();
    }
}
