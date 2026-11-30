using Azure.AI.VoiceLive;
using System.Runtime.CompilerServices;

namespace VoicePasswordReset.Agent.Sessions;

internal sealed class VoiceLiveSdkTransport : IVoiceLiveTransport
{
    private readonly VoiceLiveSession _session;

    public VoiceLiveSdkTransport(VoiceLiveSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    public async IAsyncEnumerable<VoiceLiveUpdate> GetUpdatesAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var update in _session.GetUpdatesAsync(cancellationToken)
                           .WithCancellation(cancellationToken)
                           .ConfigureAwait(false))
        {
            switch (update)
            {
                case SessionUpdateResponseAudioDelta audioDelta:
                    yield return new VoiceLiveAudioDelta(audioDelta.Delta.ToArray());
                    break;

                case SessionUpdateResponseAudioDone:
                    yield return new VoiceLiveAudioDone();
                    break;

                case SessionUpdateInputAudioBufferSpeechStarted:
                    yield return new VoiceLiveSpeechStarted();
                    break;

                case SessionUpdateResponseDone:
                    yield return new VoiceLiveResponseDone();
                    break;

                case SessionUpdateResponseFunctionCallArgumentsDone functionCall:
                    yield return new VoiceLiveFunctionCallDone(
                        functionCall.CallId ?? string.Empty,
                        functionCall.Name ?? string.Empty,
                        functionCall.Arguments ?? string.Empty);
                    break;

                case SessionUpdateError:
                    yield return new VoiceLiveError();
                    break;
            }
        }
    }

    public Task AppendAudioAsync(byte[] audio, CancellationToken cancellationToken) =>
        _session.SendInputAudioAsync(audio, cancellationToken);

    public Task AddFunctionOutputAsync(string callId, string outputJson, CancellationToken cancellationToken) =>
        _session.AddItemAsync(new FunctionCallOutputItem(callId, outputJson), cancellationToken);

    public Task StartResponseAsync(CancellationToken cancellationToken) =>
        _session.StartResponseAsync(cancellationToken);

    public ValueTask DisposeAsync() => _session.DisposeAsync();
}
