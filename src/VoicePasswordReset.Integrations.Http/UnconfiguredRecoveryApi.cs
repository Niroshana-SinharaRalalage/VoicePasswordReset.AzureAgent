using VoicePasswordReset.Integrations.Abstractions;
using VoicePasswordReset.Integrations.Abstractions.Recovery;

namespace VoicePasswordReset.Integrations.Http;

public sealed class UnconfiguredRecoveryApi : IRecoveryApi
{
    public Task<RecoveryReference> BeginRecoveryAsync(BeginRecoveryRequest request, CancellationToken cancellationToken)
        => throw new AssessmentServiceNotConfiguredException("recovery");

    public Task<VerifyCodeResponse> VerifyCodeAsync(string recoveryId, VerifyCodeRequest request, string idempotencyKey, CancellationToken cancellationToken)
        => throw new AssessmentServiceNotConfiguredException("recovery");

    public Task<ResetLinkResponse> RequestResetLinkAsync(string recoveryId, ResetLinkRequest request, CancellationToken cancellationToken)
        => throw new AssessmentServiceNotConfiguredException("recovery");

    public Task<RecoveryStatusResponse> GetRecoveryAsync(string recoveryId, CancellationToken cancellationToken)
        => throw new AssessmentServiceNotConfiguredException("recovery");

    public Task<ResetOperationResponse> GetResetOperationAsync(string operationId, CancellationToken cancellationToken)
        => throw new AssessmentServiceNotConfiguredException("recovery");
}
