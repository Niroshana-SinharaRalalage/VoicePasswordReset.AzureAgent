using VoicePasswordReset.Integrations.Abstractions;
using VoicePasswordReset.Integrations.Abstractions.Ticketing;

namespace VoicePasswordReset.Integrations.Http;

public sealed class UnconfiguredTicketApi : ITicketApi
{
    public Task<TicketResponse> CreateAsync(TicketRequest request, CancellationToken cancellationToken)
        => throw new AssessmentServiceNotConfiguredException("ticket");

    public Task<TicketOutcomeResponse> UpdateOutcomeAsync(
        string ticketId,
        TicketOutcomeRequest request,
        CancellationToken cancellationToken)
        => throw new AssessmentServiceNotConfiguredException("ticket");
}
