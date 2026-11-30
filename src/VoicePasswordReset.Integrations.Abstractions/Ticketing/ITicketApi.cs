namespace VoicePasswordReset.Integrations.Abstractions.Ticketing;

public sealed record TicketRequest(string RecoveryId, string OperationId);
public sealed record TicketResponse(string TicketId, string RecoveryId, string Outcome);
public sealed record TicketOutcomeRequest(
    string Outcome,
    string? ResetReceipt,
    string? ReasonCode,
    string OperationId);
public sealed record TicketOutcomeResponse(
    string TicketId,
    string RecoveryId,
    string Outcome,
    string? ResetReceipt,
    string? ReasonCode);

public interface ITicketApi
{
    Task<TicketResponse> CreateAsync(TicketRequest request, CancellationToken cancellationToken);
    Task<TicketOutcomeResponse> UpdateOutcomeAsync(
        string ticketId,
        TicketOutcomeRequest request,
        CancellationToken cancellationToken);
}
