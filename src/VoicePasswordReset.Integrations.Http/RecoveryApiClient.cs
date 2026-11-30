using System.Net;
using System.Text.Json.Serialization;
using VoicePasswordReset.Integrations.Abstractions.Recovery;

namespace VoicePasswordReset.Integrations.Http;

public sealed class RecoveryApiClient : IRecoveryApi
{
    private readonly AssessmentApiTransport _transport;

    public RecoveryApiClient(HttpClient httpClient, AssessmentApiOptions options)
    {
        _transport = new AssessmentApiTransport(httpClient, options);
    }

    public async Task<RecoveryReference> BeginRecoveryAsync(
        BeginRecoveryRequest request,
        CancellationToken cancellationToken)
    {
        using var response = await _transport.SendAsync(
            HttpMethod.Post,
            "v1/recoveries",
            new BeginRecoveryBody(request.Username, request.RequestId),
            null,
            cancellationToken);
        await _transport.EnsureStatusAsync(
            response,
            cancellationToken,
            HttpStatusCode.Accepted);
        var body = await _transport.ReadRequiredAsync<BeginRecoveryResponse>(response, cancellationToken);
        if (string.IsNullOrWhiteSpace(body.RecoveryId) ||
            string.IsNullOrWhiteSpace(body.Status) ||
            body.VerificationExpiresAt == default ||
            body.AttemptsRemaining is < 0 or > 2)
            throw new InvalidDataException("The assessment API returned an invalid recovery response.");

        return new RecoveryReference(
            body.RecoveryId,
            body.Status,
            body.VerificationExpiresAt,
            body.AttemptsRemaining);
    }

    public async Task<VerifyCodeResponse> VerifyCodeAsync(
        string recoveryId,
        VerifyCodeRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        using var response = await _transport.SendAsync(
            HttpMethod.Post,
            $"v1/recoveries/{Uri.EscapeDataString(recoveryId)}/verify",
            new VerifyCodeBody(request.Code),
            idempotencyKey,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var error = await _transport.ReadErrorAsync(response, cancellationToken);
            if (AssessmentApiTransport.IsExpectedVerifyError(response.StatusCode, error.Code))
            {
                if (error.AttemptsRemaining < 0 || error.AttemptsRemaining > 2)
                    throw new InvalidDataException("The assessment API returned an invalid attempt count.");
                return new VerifyCodeResponse(error.Code, error.AttemptsRemaining);
            }

            throw _transport.CreateException(response, error);
        }
        if (response.StatusCode != HttpStatusCode.OK)
            throw new InvalidDataException("The assessment API returned an unexpected verification status.");

        var body = await _transport.ReadRequiredAsync<VerifyCodeResponseBody>(response, cancellationToken);
        if (string.IsNullOrWhiteSpace(body.Status) ||
            !body.Status.Equals("verified", StringComparison.OrdinalIgnoreCase) ||
            body.AttemptsRemaining is < 0 or > 2)
            throw new InvalidDataException("The assessment API returned an invalid verification response.");

        return new VerifyCodeResponse(body.Status, body.AttemptsRemaining);
    }

    public async Task<ResetLinkResponse> RequestResetLinkAsync(
        string recoveryId,
        ResetLinkRequest request,
        CancellationToken cancellationToken)
    {
        using var response = await _transport.SendAsync(
            HttpMethod.Post,
            $"v1/recoveries/{Uri.EscapeDataString(recoveryId)}/reset-link",
            new ResetLinkBody(request.OperationId),
            null,
            cancellationToken);
        await _transport.EnsureStatusAsync(response, cancellationToken, HttpStatusCode.OK);
        var body = await _transport.ReadRequiredAsync<ResetLinkResponseBody>(response, cancellationToken);
        if (string.IsNullOrWhiteSpace(body.Status) ||
            !body.Status.Equals("link_issued", StringComparison.OrdinalIgnoreCase) ||
            body.LinkExpiresAt == default)
            throw new InvalidDataException("The assessment API returned an invalid reset-link response.");

        return new ResetLinkResponse(body.Status, body.LinkExpiresAt);
    }

    public async Task<RecoveryStatusResponse> GetRecoveryAsync(
        string recoveryId,
        CancellationToken cancellationToken)
    {
        using var response = await _transport.SendAsync(
            HttpMethod.Get,
            $"v1/recoveries/{Uri.EscapeDataString(recoveryId)}",
            null,
            null,
            cancellationToken);
        await _transport.EnsureStatusAsync(response, cancellationToken, HttpStatusCode.OK);
        var body = await _transport.ReadRequiredAsync<RecoveryStatusBody>(response, cancellationToken);
        if (string.IsNullOrWhiteSpace(body.RecoveryId) ||
            !body.RecoveryId.Equals(recoveryId, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(body.Status) ||
            body.VerificationExpiresAt == default ||
            body.AttemptsRemaining is < 0 or > 2)
            throw new InvalidDataException("The assessment API returned an invalid recovery status.");

        return new RecoveryStatusResponse(
            body.RecoveryId,
            body.Status,
            body.VerificationExpiresAt,
            body.AttemptsRemaining,
            body.LinkExpiresAt,
            body.ResetOperationId,
            body.ResetReceipt,
            body.UnlockStatus);
    }

    public async Task<ResetOperationResponse> GetResetOperationAsync(
        string operationId,
        CancellationToken cancellationToken)
    {
        using var response = await _transport.SendAsync(
            HttpMethod.Get,
            $"v1/reset-operations/{Uri.EscapeDataString(operationId)}",
            null,
            null,
            cancellationToken);
        await _transport.EnsureStatusAsync(response, cancellationToken, HttpStatusCode.OK);
        var body = await _transport.ReadRequiredAsync<ResetOperationBody>(response, cancellationToken);
        if (string.IsNullOrWhiteSpace(body.OperationId) ||
            !body.OperationId.Equals(operationId, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(body.RecoveryId) ||
            string.IsNullOrWhiteSpace(body.Status))
            throw new InvalidDataException("The assessment API returned an invalid reset-operation response.");

        return new ResetOperationResponse(
            body.OperationId,
            body.RecoveryId,
            body.Status,
            body.ResetReceipt,
            body.UnlockStatus,
            body.ReasonCode);
    }

    private sealed record BeginRecoveryBody(
        [property: JsonPropertyName("username")] string Username,
        [property: JsonPropertyName("request_id")] string RequestId);
    private sealed record BeginRecoveryResponse(
        [property: JsonPropertyName("recovery_id")] string RecoveryId,
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("verification_expires_at")] DateTimeOffset VerificationExpiresAt,
        [property: JsonPropertyName("attempts_remaining")] int AttemptsRemaining);
    private sealed record VerifyCodeBody([property: JsonPropertyName("code")] string Code);
    private sealed record VerifyCodeResponseBody(
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("attempts_remaining")] int AttemptsRemaining);
    private sealed record ResetLinkBody([property: JsonPropertyName("operation_id")] string OperationId);
    private sealed record ResetLinkResponseBody(
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("link_expires_at")] DateTimeOffset LinkExpiresAt);
    private sealed record RecoveryStatusBody(
        [property: JsonPropertyName("recovery_id")] string RecoveryId,
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("verification_expires_at")] DateTimeOffset VerificationExpiresAt,
        [property: JsonPropertyName("attempts_remaining")] int AttemptsRemaining,
        [property: JsonPropertyName("link_expires_at")] DateTimeOffset? LinkExpiresAt,
        [property: JsonPropertyName("reset_operation_id")] string? ResetOperationId,
        [property: JsonPropertyName("reset_receipt")] string? ResetReceipt,
        [property: JsonPropertyName("unlock_status")] string? UnlockStatus);
    private sealed record ResetOperationBody(
        [property: JsonPropertyName("operation_id")] string OperationId,
        [property: JsonPropertyName("recovery_id")] string RecoveryId,
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("reset_receipt")] string? ResetReceipt,
        [property: JsonPropertyName("unlock_status")] string? UnlockStatus,
        [property: JsonPropertyName("reason_code")] string? ReasonCode);
}
