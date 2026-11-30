namespace VoicePasswordReset.Integrations.Abstractions.Recovery;

public sealed record BeginRecoveryRequest(string Username, string RequestId);
public sealed record RecoveryReference(
    string RecoveryId,
    string Status,
    DateTimeOffset VerificationExpiresAt,
    int AttemptsRemaining);
public sealed record VerifyCodeRequest(string Code);
public sealed record VerifyCodeResponse(string Status, int AttemptsRemaining);
public sealed record ResetLinkRequest(string OperationId);
public sealed record ResetLinkResponse(string Status, DateTimeOffset LinkExpiresAt);
public sealed record RecoveryStatusResponse(
    string RecoveryId,
    string Status,
    DateTimeOffset VerificationExpiresAt,
    int AttemptsRemaining,
    DateTimeOffset? LinkExpiresAt,
    string? ResetOperationId,
    string? ResetReceipt,
    string? UnlockStatus);
public sealed record ResetOperationResponse(
    string OperationId,
    string RecoveryId,
    string Status,
    string? ResetReceipt,
    string? UnlockStatus,
    string? ReasonCode);

public interface IRecoveryApi
{
    Task<RecoveryReference> BeginRecoveryAsync(BeginRecoveryRequest request, CancellationToken cancellationToken);
    Task<VerifyCodeResponse> VerifyCodeAsync(string recoveryId, VerifyCodeRequest request, string idempotencyKey, CancellationToken cancellationToken);
    Task<ResetLinkResponse> RequestResetLinkAsync(string recoveryId, ResetLinkRequest request, CancellationToken cancellationToken);
    Task<RecoveryStatusResponse> GetRecoveryAsync(string recoveryId, CancellationToken cancellationToken);
    Task<ResetOperationResponse> GetResetOperationAsync(string operationId, CancellationToken cancellationToken);
}
