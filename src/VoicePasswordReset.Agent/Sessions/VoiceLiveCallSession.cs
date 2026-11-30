using VoicePasswordReset.Agent.Tools;

namespace VoicePasswordReset.Agent.Sessions;

public sealed class VoiceLiveCallSession : IAsyncDisposable
{
    private readonly IVoiceLiveTransport _transport;
    private readonly VoiceToolDispatcher _toolDispatcher;
    private readonly string _callContextId;
    private int _runStarted;
    private int _disposed;

    public VoiceLiveCallSession(
        IVoiceLiveTransport transport,
        VoiceToolDispatcher toolDispatcher,
        string callContextId)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _toolDispatcher = toolDispatcher ?? throw new ArgumentNullException(nameof(toolDispatcher));
        ArgumentException.ThrowIfNullOrWhiteSpace(callContextId);
        _callContextId = callContextId;
    }

    public Task AppendAudioAsync(byte[] audio, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(audio);
        if (audio.Length == 0)
            throw new ArgumentException("Audio data must not be empty.", nameof(audio));
        return _transport.AppendAudioAsync(audio, cancellationToken);
    }

    public async Task RunAsync(
        Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> sendAudioOutputAsync,
        Func<CancellationToken, ValueTask> stopAudioOutputAsync,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sendAudioOutputAsync);
        ArgumentNullException.ThrowIfNull(stopAudioOutputAsync);
        ThrowIfDisposed();
        if (Interlocked.Exchange(ref _runStarted, 1) != 0)
            throw new InvalidOperationException("The Voice Live update stream can only be consumed once.");

        var toolOutputPendingResponse = false;
        await foreach (var update in _transport.GetUpdatesAsync(cancellationToken)
                           .WithCancellation(cancellationToken)
                           .ConfigureAwait(false))
        {
            switch (update)
            {
                case VoiceLiveAudioDelta audioDelta when audioDelta.Audio.Length > 0:
                    await sendAudioOutputAsync(audioDelta.Audio, cancellationToken).ConfigureAwait(false);
                    break;

                case VoiceLiveSpeechStarted:
                    await stopAudioOutputAsync(cancellationToken).ConfigureAwait(false);
                    break;

                case VoiceLiveFunctionCallDone functionCall:
                    if (string.IsNullOrWhiteSpace(functionCall.CallId))
                        throw new InvalidOperationException("Voice Live returned a function call without an invocation ID.");

                    var result = await _toolDispatcher.DispatchAsync(
                        _callContextId,
                        functionCall.Name,
                        functionCall.Arguments,
                        functionCall.CallId,
                        cancellationToken).ConfigureAwait(false);
                    await _transport.AddFunctionOutputAsync(
                        functionCall.CallId,
                        result,
                        cancellationToken).ConfigureAwait(false);
                    toolOutputPendingResponse = true;
                    break;

                case VoiceLiveResponseDone when toolOutputPendingResponse:
                    toolOutputPendingResponse = false;
                    await _transport.StartResponseAsync(cancellationToken).ConfigureAwait(false);
                    break;

                case VoiceLiveError:
                    throw new InvalidOperationException("Voice Live reported an error while processing the session.");
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            await _transport.DisposeAsync().ConfigureAwait(false);
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    }
}
