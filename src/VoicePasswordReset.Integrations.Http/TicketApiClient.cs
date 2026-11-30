using System.Text.Json.Serialization;
using VoicePasswordReset.Integrations.Abstractions.Ticketing;

namespace VoicePasswordReset.Integrations.Http;

public sealed class TicketApiClient : ITicketApi
{
    private readonly AssessmentApiTransport _transport;

    public TicketApiClient(HttpClient httpClient, AssessmentApiOptions options)
    {
        _transport = new AssessmentApiTransport(httpClient, options);
    }

    public async Task<TicketResponse> CreateAsync(
        TicketRequest request,
        CancellationToken cancellationToken)
    {
        using var response = await _transport.SendAsync(
            HttpMethod.Post,
            "v1/tickets",
            new CreateTicketBody(request.RecoveryId, request.OperationId),
            null,
            cancellationToken);
        await _transport.EnsureStatusAsync(
            response,
            cancellationToken,
            System.Net.HttpStatusCode.Created,
            System.Net.HttpStatusCode.OK);
        var body = await _transport.ReadRequiredAsync<TicketResponseBody>(response, cancellationToken);
        if (string.IsNullOrWhiteSpace(body.TicketId) ||
            string.IsNullOrWhiteSpace(body.RecoveryId) ||
            !body.RecoveryId.Equals(request.RecoveryId, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(body.Outcome))
            throw new InvalidDataException("The assessment API returned an invalid ticket response.");

        return new TicketResponse(body.TicketId, body.RecoveryId, body.Outcome);
    }

    public async Task<TicketOutcomeResponse> UpdateOutcomeAsync(
        string ticketId,
        TicketOutcomeRequest request,
        CancellationToken cancellationToken)
    {
        using var response = await _transport.SendAsync(
            HttpMethod.Post,
            $"v1/tickets/{Uri.EscapeDataString(ticketId)}/outcome",
            new TicketOutcomeBody(
                request.Outcome,
                request.ResetReceipt,
                request.ReasonCode,
                request.OperationId),
            null,
            cancellationToken);
        await _transport.EnsureStatusAsync(
            response,
            cancellationToken,
            System.Net.HttpStatusCode.OK);
        var body = await _transport.ReadRequiredAsync<TicketOutcomeResponseBody>(response, cancellationToken);
        if (string.IsNullOrWhiteSpace(body.TicketId) ||
            !body.TicketId.Equals(ticketId, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(body.RecoveryId) ||
            string.IsNullOrWhiteSpace(body.Outcome) ||
            !body.Outcome.Equals(request.Outcome, StringComparison.Ordinal) ||
            body.ResetReceipt != request.ResetReceipt ||
            body.ReasonCode != request.ReasonCode)
            throw new InvalidDataException("The assessment API returned an invalid ticket outcome.");

        return new TicketOutcomeResponse(
            body.TicketId,
            body.RecoveryId,
            body.Outcome,
            body.ResetReceipt,
            body.ReasonCode);
    }

    private sealed record CreateTicketBody(
        [property: JsonPropertyName("recovery_id")] string RecoveryId,
        [property: JsonPropertyName("operation_id")] string OperationId);
    private sealed record TicketResponseBody(
        [property: JsonPropertyName("ticket_id")] string TicketId,
        [property: JsonPropertyName("recovery_id")] string RecoveryId,
        [property: JsonPropertyName("outcome")] string Outcome);
    private sealed record TicketOutcomeBody(
        [property: JsonPropertyName("outcome")] string Outcome,
        [property: JsonPropertyName("reset_receipt")] string? ResetReceipt,
        [property: JsonPropertyName("reason_code")] string? ReasonCode,
        [property: JsonPropertyName("operation_id")] string OperationId);
    private sealed record TicketOutcomeResponseBody(
        [property: JsonPropertyName("ticket_id")] string TicketId,
        [property: JsonPropertyName("recovery_id")] string RecoveryId,
        [property: JsonPropertyName("outcome")] string Outcome,
        [property: JsonPropertyName("reset_receipt")] string? ResetReceipt,
        [property: JsonPropertyName("reason_code")] string? ReasonCode);
}
