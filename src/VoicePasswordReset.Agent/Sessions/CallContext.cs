namespace VoicePasswordReset.Agent.Sessions;

public enum CallLifecycleStatus
{
    Active,
    Closing,
    Terminal
}

public enum RecoveryStatus
{
    None,
    InProgress,
    Verified,
    LinkIssued,
    ResetPending,
    ResetFailed,
    Completed,
    Exhausted,
    Expired,
    DependencyUnavailable,
    LinkRequested
}

public sealed class CallContext
{
    public required string CallContextId { get; init; }
    public string? RecoveryId { get; set; }
    public string? TicketId { get; set; }
    public string? BeginRequestId { get; set; }
    public string? ResetLinkOperationId { get; set; }
    public string? LastResetOperationId { get; set; }
    public Dictionary<string, string> VerificationIdempotencyKeys { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> OperationIds { get; } = new(StringComparer.Ordinal);
    public RecoveryStatus RecoveryStatus { get; set; } = RecoveryStatus.None;
    public CallLifecycleStatus LifecycleStatus { get; set; } = CallLifecycleStatus.Active;
    public bool CancellationRequested { get; set; }
    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastUpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

}
