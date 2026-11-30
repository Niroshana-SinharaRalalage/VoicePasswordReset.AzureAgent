using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using VoicePasswordReset.Agent.Sessions;
using VoicePasswordReset.Agent.Tools;
using VoicePasswordReset.Integrations.Abstractions.Recovery;
using VoicePasswordReset.Integrations.Abstractions.Ticketing;
using VoicePasswordReset.Host.Media;

namespace VoicePasswordReset.Browser.Tests;

public sealed class BrowserMediaSessionBridgeTests
{
    [Fact]
    public async Task StreamsFragmentedAudioBothWaysAndDisposesOnHangup()
    {
        var transport = new FakeVoiceLiveTransport(new VoiceLiveAudioDelta(new byte[] { 9, 8, 7, 6 }));
        var context = CreateContext("call-one");
        var socket = new FakeWebSocket();
        socket.EnqueueText(Metadata, 7);
        socket.EnqueueText(WriteAudio(new byte[] { 1, 2, 3, 4 }, silent: false), 11);
        var bridge = new BrowserMediaSessionBridge(CreateFactory(transport));

        var bridgeTask = bridge.RunAsync(socket, context, CancellationToken.None);
        using var outputTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var output = await socket.ReadSentAsync(outputTimeout.Token);

        using var outputDocument = JsonDocument.Parse(output);
        var outputAudio = BrowserMediaMessageParser.ParseAudioData(outputDocument.RootElement);
        Assert.Equal(new byte[] { 9, 8, 7, 6 }, outputAudio?.Data);
        using var audioTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await transport.AudioAppended.WaitAsync(audioTimeout.Token);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, Assert.Single(transport.AppendedAudio));

        socket.CompleteInput();
        await bridgeTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(transport.WasDisposed);
    }

    [Fact]
    public async Task StopsQueuedAudioWhenVoiceLiveDetectsCallerInterruption()
    {
        var transport = new FakeVoiceLiveTransport(
            new VoiceLiveAudioDelta(new byte[] { 9, 8 }),
            new VoiceLiveAudioDelta(new byte[] { 7, 6 }),
            new VoiceLiveSpeechStarted());
        transport.HoldSpeech();
        var socket = new FakeWebSocket(blockSends: true);
        socket.EnqueueText(Metadata, 64);
        var bridge = new BrowserMediaSessionBridge(CreateFactory(transport));

        var bridgeTask = bridge.RunAsync(socket, CreateContext("call-interrupt"), CancellationToken.None);
        using var outputTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await socket.WaitForSendStartAsync(outputTimeout.Token);
        transport.ReleaseSpeech();
        await transport.SpeechProcessed.WaitAsync(outputTimeout.Token);
        Assert.False(
            bridgeTask.IsCompleted,
            bridgeTask.Exception?.ToString() ?? "Media bridge stopped before the caller disconnected.");
        socket.AllowSends();

        using var audioDocument = JsonDocument.Parse(await socket.ReadSentAsync(outputTimeout.Token));
        using var stopDocument = JsonDocument.Parse(await socket.ReadSentAsync(outputTimeout.Token));
        Assert.Equal("AudioData", audioDocument.RootElement.GetProperty("kind").GetString());
        Assert.Equal("StopAudio", stopDocument.RootElement.GetProperty("kind").GetString());
        socket.CompleteInput();
        await bridgeTask.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task PropagatesWebSocketSendFailureAndDisposesVoiceSession()
    {
        var transport = new FakeVoiceLiveTransport(new VoiceLiveAudioDelta(new byte[] { 1, 2 }));
        var socket = new FakeWebSocket { FailSends = true };
        socket.EnqueueText(Metadata, 64);
        var bridge = new BrowserMediaSessionBridge(CreateFactory(transport));

        var exception = await Assert.ThrowsAsync<WebSocketException>(
            () => bridge.RunAsync(socket, CreateContext("call-send-failure"), CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Contains("Simulated WebSocket send failure", exception.Message);
        Assert.True(transport.WasDisposed);
    }

    [Theory]
    [InlineData("""{"kind":"AudioMetadata","audioMetadata":{"encoding":"PCM","sampleRate":24000,"channels":1,"length":960}}""")]
    [InlineData("""{"kind":"AudioMetadata","audioMetadata":{"encoding":"PCM","sampleRate":24000,"channels":1}}""")]
    public async Task StreamsSpeechAndSilenceForServerSideTurnDetection(string metadata)
    {
        var transport = new FakeVoiceLiveTransport();
        var socket = new FakeWebSocket();
        socket.EnqueueText(metadata, 64);
        socket.EnqueueText(WriteAudio(Array.Empty<byte>(), silent: true), 128);
        socket.EnqueueText(WriteAudio(new byte[] { 1, 2 }, silent: false), 64);
        socket.EnqueueText(WriteAudio(Array.Empty<byte>(), silent: true), 128);
        var bridge = new BrowserMediaSessionBridge(CreateFactory(transport));

        var bridgeTask = bridge.RunAsync(socket, CreateContext("call-silence"), CancellationToken.None);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await transport.ThreeFramesAppended.WaitAsync(timeout.Token);
        Assert.Equal(new byte[960], transport.AppendedAudio[0]);
        Assert.Equal(new byte[] { 1, 2 }, transport.AppendedAudio[1]);
        Assert.Equal(new byte[960], transport.AppendedAudio[2]);

        socket.CompleteInput();
        await bridgeTask.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task AppliesBoundedBackpressureWithoutReorderingVoiceLiveAudio()
    {
        var updates = Enumerable.Range(0, 64)
            .Select(index => (VoiceLiveUpdate)new VoiceLiveAudioDelta(new[] { (byte)index, (byte)0 }))
            .ToArray();
        var transport = new FakeVoiceLiveTransport(updates);
        var socket = new FakeWebSocket(blockSends: true);
        socket.EnqueueText(Metadata, 64);
        var bridge = new BrowserMediaSessionBridge(CreateFactory(transport));

        var bridgeTask = bridge.RunAsync(socket, CreateContext("call-backpressure"), CancellationToken.None);
        using var outputTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await socket.WaitForSendStartAsync(outputTimeout.Token);
        await transport.OutputQueuePressureReached.WaitAsync(outputTimeout.Token);
        Assert.False(transport.AllUpdatesProduced.IsCompleted);
        socket.AllowSends();

        var received = new List<byte[]>();
        for (var index = 0; index < updates.Length; index++)
        {
            using var document = JsonDocument.Parse(await socket.ReadSentAsync(outputTimeout.Token));
            received.Add(BrowserMediaMessageParser.ParseAudioData(document.RootElement)!.Data);
        }

        Assert.Equal(
            Enumerable.Range(0, updates.Length).Select(index => new byte[] { (byte)index, 0 }),
            received);

        socket.CompleteInput();
        await bridgeTask.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task KeepsConcurrentCallAudioIsolated()
    {
        var firstTransport = new FakeVoiceLiveTransport(new VoiceLiveAudioDelta(new byte[] { 1, 0 }));
        var secondTransport = new FakeVoiceLiveTransport(new VoiceLiveAudioDelta(new byte[] { 2, 0 }));
        var firstSocket = new FakeWebSocket();
        var secondSocket = new FakeWebSocket();
        firstSocket.EnqueueText(Metadata, 64);
        secondSocket.EnqueueText(Metadata, 64);
        var factory = new FakeVoiceLiveSessionFactory(callId =>
            CreateSession(callId, callId == "call-first" ? firstTransport : secondTransport));
        var bridge = new BrowserMediaSessionBridge(factory);

        var firstTask = bridge.RunAsync(firstSocket, CreateContext("call-first"), CancellationToken.None);
        var secondTask = bridge.RunAsync(secondSocket, CreateContext("call-second"), CancellationToken.None);
        using var outputTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        using var firstDocument = JsonDocument.Parse(await firstSocket.ReadSentAsync(outputTimeout.Token));
        using var secondDocument = JsonDocument.Parse(await secondSocket.ReadSentAsync(outputTimeout.Token));
        Assert.Equal(new byte[] { 1, 0 },
            BrowserMediaMessageParser.ParseAudioData(firstDocument.RootElement)?.Data);
        Assert.Equal(new byte[] { 2, 0 },
            BrowserMediaMessageParser.ParseAudioData(secondDocument.RootElement)?.Data);

        firstSocket.CompleteInput();
        secondSocket.CompleteInput();
        await Task.WhenAll(firstTask, secondTask).WaitAsync(TimeSpan.FromSeconds(5));
    }

    private const string Metadata =
        """{"kind":"AudioMetadata","audioMetadata":{"encoding":"PCM","sampleRate":24000,"channels":1,"length":960}}""";

    private static string WriteAudio(byte[] pcm, bool silent) =>
        JsonSerializer.Serialize(new
        {
            kind = "AudioData",
            audioData = new
            {
                timestamp = DateTimeOffset.UtcNow.ToString("O"),
                data = Convert.ToBase64String(pcm),
                silent
            }
        });

    private static CallContext CreateContext(string id) =>
        new()
        {
            CallContextId = id
        };

    private static IVoiceLiveSessionFactory CreateFactory(FakeVoiceLiveTransport transport) =>
        new FakeVoiceLiveSessionFactory(callId => CreateSession(callId, transport));

    private static VoiceLiveCallSession CreateSession(string callId, FakeVoiceLiveTransport transport)
    {
        var store = new InMemoryCallContextStore();
        store.Add(CreateContext(callId));
        var dispatcher = new VoiceToolDispatcher(store, new FakeRecoveryApi(), new FakeTicketApi());
        return new VoiceLiveCallSession(transport, dispatcher, callId);
    }

    private sealed class FakeVoiceLiveSessionFactory(
        Func<string, VoiceLiveCallSession> createSession) : IVoiceLiveSessionFactory
    {
        public Task<VoiceLiveCallSession> CreateAsync(string callContextId, CancellationToken cancellationToken) =>
            Task.FromResult(createSession(callContextId));
    }

    private sealed class FakeVoiceLiveTransport(params VoiceLiveUpdate[] updates) : IVoiceLiveTransport
    {
        public List<byte[]> AppendedAudio { get; } = new();
        public bool WasDisposed { get; private set; }
        public Task AudioAppended => _audioAppended.Task;
        public Task ThreeFramesAppended => _threeFramesAppended.Task;
        public Task SpeechProcessed => _speechProcessed.Task;
        public Task OutputQueuePressureReached => _outputQueuePressureReached.Task;
        public Task AllUpdatesProduced => _allUpdatesProduced.Task;
        private readonly TaskCompletionSource _audioAppended =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _threeFramesAppended =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _speechProcessed =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _outputQueuePressureReached =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _allUpdatesProduced =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource? _speechGate;
        private int _updatesProduced;

        public void HoldSpeech() => _speechGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void ReleaseSpeech() => _speechGate!.TrySetResult();

        public async IAsyncEnumerable<VoiceLiveUpdate> GetUpdatesAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            foreach (var update in updates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (update is VoiceLiveSpeechStarted && _speechGate is not null)
                    await _speechGate.Task.WaitAsync(cancellationToken);
                if (Interlocked.Increment(ref _updatesProduced) == 18)
                    _outputQueuePressureReached.TrySetResult();
                yield return update;
                if (update is VoiceLiveSpeechStarted)
                    _speechProcessed.TrySetResult();
                await Task.Yield();
            }

            _allUpdatesProduced.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        public Task AppendAudioAsync(byte[] audio, CancellationToken cancellationToken)
        {
            AppendedAudio.Add(audio.ToArray());
            _audioAppended.TrySetResult();
            if (AppendedAudio.Count >= 3)
                _threeFramesAppended.TrySetResult();
            return Task.CompletedTask;
        }

        public Task AddFunctionOutputAsync(string callId, string outputJson, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task StartResponseAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public ValueTask DisposeAsync()
        {
            WasDisposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeRecoveryApi : IRecoveryApi
    {
        public Task<RecoveryReference> BeginRecoveryAsync(
            BeginRecoveryRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new RecoveryReference("recovery", "awaiting_verification", DateTimeOffset.UtcNow, 2));

        public Task<VerifyCodeResponse> VerifyCodeAsync(
            string recoveryId,
            VerifyCodeRequest request,
            string idempotencyKey,
            CancellationToken cancellationToken) =>
            Task.FromResult(new VerifyCodeResponse("incorrect", 1));

        public Task<ResetLinkResponse> RequestResetLinkAsync(
            string recoveryId,
            ResetLinkRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new ResetLinkResponse("link_issued", DateTimeOffset.UtcNow));

        public Task<RecoveryStatusResponse> GetRecoveryAsync(string recoveryId, CancellationToken cancellationToken) =>
            Task.FromResult(new RecoveryStatusResponse(
                recoveryId, "awaiting_verification", DateTimeOffset.UtcNow, 2, null, null, null, null));

        public Task<ResetOperationResponse> GetResetOperationAsync(
            string operationId,
            CancellationToken cancellationToken) =>
            Task.FromResult(new ResetOperationResponse(operationId, "recovery", "pending", null, null, null));
    }

    private sealed class FakeTicketApi : ITicketApi
    {
        public Task<TicketResponse> CreateAsync(TicketRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new TicketResponse("ticket", request.RecoveryId, "open"));

        public Task<TicketOutcomeResponse> UpdateOutcomeAsync(
            string ticketId,
            TicketOutcomeRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new TicketOutcomeResponse(
                ticketId,
                "recovery",
                request.Outcome,
                request.ResetReceipt,
                request.ReasonCode));
    }

    private sealed class FakeWebSocket : WebSocket
    {
        private readonly Channel<IncomingFrame> _incoming = Channel.CreateUnbounded<IncomingFrame>();
        private readonly Channel<string> _sent = Channel.CreateUnbounded<string>();
        private readonly TaskCompletionSource _sendGate =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _sendStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private WebSocketState _state = WebSocketState.Open;

        public bool FailSends { get; set; }

        public FakeWebSocket(bool blockSends = false)
        {
            if (!blockSends)
                _sendGate.TrySetResult();
        }

        public override WebSocketCloseStatus? CloseStatus { get; }
        public override string? CloseStatusDescription { get; }
        public override WebSocketState State => _state;
        public override string? SubProtocol => null;

        public void EnqueueText(string message, int fragmentSize)
        {
            var bytes = Encoding.UTF8.GetBytes(message);
            for (var offset = 0; offset < bytes.Length;)
            {
                var count = Math.Min(fragmentSize, bytes.Length - offset);
                var fragment = bytes.AsSpan(offset, count).ToArray();
                offset += count;
                _incoming.Writer.TryWrite(new IncomingFrame(
                    fragment,
                    WebSocketMessageType.Text,
                    offset == bytes.Length));
            }
        }

        public void CompleteInput() =>
            _incoming.Writer.TryWrite(new IncomingFrame(
                Array.Empty<byte>(),
                WebSocketMessageType.Close,
                true));

        public void AllowSends() => _sendGate.TrySetResult();

        public Task WaitForSendStartAsync(CancellationToken cancellationToken) =>
            _sendStarted.Task.WaitAsync(cancellationToken);

        public ValueTask<string> ReadSentAsync(CancellationToken cancellationToken) =>
            _sent.Reader.ReadAsync(cancellationToken);

        public override async Task<WebSocketReceiveResult> ReceiveAsync(
            ArraySegment<byte> buffer,
            CancellationToken cancellationToken)
        {
            var frame = await _incoming.Reader.ReadAsync(cancellationToken);
            if (frame.MessageType == WebSocketMessageType.Close)
            {
                _state = WebSocketState.CloseReceived;
                return new WebSocketReceiveResult(0, WebSocketMessageType.Close, true);
            }

            Array.Copy(frame.Bytes, 0, buffer.Array!, buffer.Offset, frame.Bytes.Length);
            return new WebSocketReceiveResult(frame.Bytes.Length, frame.MessageType, frame.EndOfMessage);
        }

        public override async Task SendAsync(
            ArraySegment<byte> buffer,
            WebSocketMessageType messageType,
            bool endOfMessage,
            CancellationToken cancellationToken)
        {
            _sendStarted.TrySetResult();
            await _sendGate.Task.WaitAsync(cancellationToken);
            if (FailSends)
                throw new WebSocketException("Simulated WebSocket send failure.");
            _sent.Writer.TryWrite(Encoding.UTF8.GetString(buffer));
        }

        public override Task CloseAsync(
            WebSocketCloseStatus closeStatus,
            string? statusDescription,
            CancellationToken cancellationToken)
        {
            _state = WebSocketState.Closed;
            return Task.CompletedTask;
        }

        public override Task CloseOutputAsync(
            WebSocketCloseStatus closeStatus,
            string? statusDescription,
            CancellationToken cancellationToken) =>
            CloseAsync(closeStatus, statusDescription, cancellationToken);

        public override void Abort() => _state = WebSocketState.Aborted;

        public override void Dispose() => _state = WebSocketState.Closed;

        private sealed record IncomingFrame(byte[] Bytes, WebSocketMessageType MessageType, bool EndOfMessage);
    }
}
