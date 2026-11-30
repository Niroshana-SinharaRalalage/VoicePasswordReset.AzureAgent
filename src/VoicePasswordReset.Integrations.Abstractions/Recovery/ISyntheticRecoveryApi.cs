namespace VoicePasswordReset.Integrations.Abstractions.Recovery;

public interface ISyntheticRecoveryApi
{
    Task<Guid> StartAsync(string accountId, CancellationToken cancellationToken);
    Task<SyntheticVerificationResult> VerifyAsync(Guid sessionId, string code, CancellationToken cancellationToken);
    Task RequestResetLinkAsync(Guid sessionId, Guid operationId, CancellationToken cancellationToken);
    Task<SyntheticRecoveryStatus> GetStatusAsync(Guid sessionId, CancellationToken cancellationToken);
    Task<Guid> EscalateAsync(Guid sessionId, string reason, CancellationToken cancellationToken);
}

public enum SyntheticRecoveryStatus
{
    NotConfirmed,
    Confirmed
}

public enum SyntheticVerificationResult
{
    Verified,
    Incorrect,
    Expired,
    Exhausted,
    Unavailable
}
