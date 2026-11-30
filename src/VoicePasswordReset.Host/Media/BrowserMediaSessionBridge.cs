using System.Net.WebSockets;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using VoicePasswordReset.Agent.Sessions;

namespace VoicePasswordReset.Host.Media;

public sealed class BrowserMediaSessionBridge(IVoiceLiveSessionFactory sessionFactory)
{
    private const int MaxMessageBytes = 1024 * 1024;
    private const int OutputQueueCapacity = 16;
    private const int DefaultFrameBytes = 960;

    public async Task RunAsync(
        WebSocket socket,
        CallContext callContext,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(socket);
        ArgumentNullException.ThrowIfNull(callContext);

        var metadataMessage = await ReceiveMessageAsync(socket, cancellationToken).ConfigureAwait(false);
        if (metadataMessage is null)
            return;

        using var metadataDocument = JsonDocument.Parse(metadataMessage);
        var metadata = BrowserMediaMessageParser.ParseMetadata(metadataDocument.RootElement);
        if (metadata is null ||
            !string.Equals(metadata.Encoding, "PCM", StringComparison.OrdinalIgnoreCase) ||
            metadata.SampleRate != 24000 ||
            metadata.Channels != 1 ||
            metadata.Length is > 1_048_576 ||
            metadata.Length is not null && metadata.Length % 2 != 0)
            throw new InvalidDataException("Browser media must start with 24 kHz mono PCM metadata.");

        await using var voiceSession = await sessionFactory
            .CreateAsync(callContext.CallContextId, cancellationToken)
            .ConfigureAwait(false);

        var outputQueue = Channel.CreateBounded<OutboundFrame>(new BoundedChannelOptions(OutputQueueCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = true
        });
        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        long outputGeneration = 0;

        var outputTask = SendOutputAsync(
            socket,
            outputQueue.Reader,
            () => Interlocked.Read(ref outputGeneration),
            linkedCancellation.Token);
        var voiceTask = voiceSession.RunAsync(
            (audio, token) => outputQueue.Writer.WriteAsync(
                new OutboundFrame(Interlocked.Read(ref outputGeneration), audio.ToArray()),
                token),
            token =>
            {
                var generation = Interlocked.Increment(ref outputGeneration);
                return outputQueue.Writer.WriteAsync(
                    new OutboundFrame(generation, null),
                    token);
            },
            linkedCancellation.Token);
        var inputTask = ReceiveAudioAsync(
            socket,
            metadata.Length,
            voiceSession,
            linkedCancellation.Token);

        Exception? failure = null;
        try
        {
            var completed = await Task.WhenAny(inputTask, voiceTask, outputTask).ConfigureAwait(false);
            await completed.ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        finally
        {
            linkedCancellation.Cancel();
            outputQueue.Writer.TryComplete();
        }

        try
        {
            await Task.WhenAll(inputTask, voiceTask, outputTask).ConfigureAwait(false);
        }
        catch (Exception exception) when (failure is null &&
                                          exception is OperationCanceledException &&
                                          linkedCancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            failure ??= exception;
        }

        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static async Task ReceiveAudioAsync(
        WebSocket socket,
        int? silentFrameLength,
        VoiceLiveCallSession voiceSession,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            var message = await ReceiveMessageAsync(socket, cancellationToken).ConfigureAwait(false);
            if (message is null)
                return;

            using var document = JsonDocument.Parse(message);
            var root = document.RootElement;
            if (BrowserMediaMessageParser.ParseMetadata(root) is not null)
                throw new InvalidDataException("Browser sent audio metadata more than once.");

            var audio = BrowserMediaMessageParser.ParseAudioData(root);
            if (audio is null)
                throw new InvalidDataException("Browser sent an unsupported media message.");
            var audioBytes = audio.Data;
            if (audioBytes.Length == 0 && audio.Silent)
                audioBytes = new byte[silentFrameLength is > 0 ? silentFrameLength.Value : DefaultFrameBytes];
            if (audioBytes.Length > 0)
                await voiceSession.AppendAudioAsync(audioBytes, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task SendOutputAsync(
        WebSocket socket,
        ChannelReader<OutboundFrame> output,
        Func<long> currentGeneration,
        CancellationToken cancellationToken)
    {
        await foreach (var frame in output.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            if (socket.State != WebSocketState.Open)
                continue;

            var message = frame.Audio is null
                ? BrowserMediaMessageWriter.WriteStopAudio()
                : frame.Generation == currentGeneration()
                    ? BrowserMediaMessageWriter.WriteAudioData(frame.Audio)
                    : null;
            if (message is null)
                continue;

            var bytes = Encoding.UTF8.GetBytes(message);
            await socket.SendAsync(
                new ArraySegment<byte>(bytes),
                WebSocketMessageType.Text,
                true,
                cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<byte[]?> ReceiveMessageAsync(
        WebSocket socket,
        CancellationToken cancellationToken)
    {
        using var message = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var result = await socket.ReceiveAsync(
                new ArraySegment<byte>(buffer),
                cancellationToken).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
                return null;
            if (result.MessageType != WebSocketMessageType.Text)
                throw new InvalidDataException("Browser media messages must use WebSocket text frames.");
            if (message.Length + result.Count > MaxMessageBytes)
                throw new InvalidDataException("Browser media message exceeds the configured size limit.");

            message.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
                return message.ToArray();
        }
    }

    private sealed record OutboundFrame(long Generation, byte[]? Audio);
}
