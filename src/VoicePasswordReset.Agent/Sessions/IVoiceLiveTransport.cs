namespace VoicePasswordReset.Agent.Sessions;

public interface IVoiceLiveTransport : IAsyncDisposable
{
    IAsyncEnumerable<VoiceLiveUpdate> GetUpdatesAsync(CancellationToken cancellationToken);
    Task AppendAudioAsync(byte[] audio, CancellationToken cancellationToken);
    Task AddFunctionOutputAsync(string callId, string outputJson, CancellationToken cancellationToken);
    Task StartResponseAsync(CancellationToken cancellationToken);
}
