namespace VoicePasswordReset.Agent.Sessions;

public interface IVoiceLiveSessionFactory
{
    Task<VoiceLiveCallSession> CreateAsync(string callContextId, CancellationToken cancellationToken);
}
