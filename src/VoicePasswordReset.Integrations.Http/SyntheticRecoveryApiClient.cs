using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using VoicePasswordReset.Integrations.Abstractions.Recovery;

namespace VoicePasswordReset.Integrations.Http;

public sealed class SyntheticRecoveryApiClient : ISyntheticRecoveryApi
{
    private readonly HttpClient _client;
    private readonly Uri _baseUri;

    public SyntheticRecoveryApiClient(HttpClient client, Uri baseUri)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(baseUri);
        if (!baseUri.IsAbsoluteUri || baseUri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(baseUri.UserInfo) || !string.IsNullOrEmpty(baseUri.Query) ||
            !string.IsNullOrEmpty(baseUri.Fragment))
            throw new ArgumentException("The synthetic API base URL must be an HTTPS URL without credentials, query, or fragment.", nameof(baseUri));

        _client = client;
        _baseUri = new Uri(baseUri.AbsoluteUri.EndsWith("/", StringComparison.Ordinal)
            ? baseUri.AbsoluteUri
            : baseUri.AbsoluteUri + "/");
    }

    public async Task<Guid> StartAsync(string accountId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        using var response = await _client.PostAsJsonAsync(
            new Uri(_baseUri, "api/recovery/start"),
            new StartRequest(accountId),
            cancellationToken);
        if (response.StatusCode != HttpStatusCode.Accepted)
            throw Failure(response.StatusCode);

        var body = await ReadAsync<StartResponse>(response, cancellationToken);
        if (body.SessionId == Guid.Empty)
            throw new HttpRequestException("The synthetic recovery API returned an invalid start response.");
        return body.SessionId;
    }

    public async Task<SyntheticVerificationResult> VerifyAsync(
        Guid sessionId, string code, CancellationToken cancellationToken)
    {
        if (sessionId == Guid.Empty)
            throw new ArgumentException("A recovery session is required.", nameof(sessionId));
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        using var response = await _client.PostAsJsonAsync(
            new Uri(_baseUri, "api/recovery/verify"),
            new VerifyRequest(sessionId, code),
            cancellationToken);
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            var body = await ReadAsync<ErrorResponse>(response, cancellationToken);
            return body.Message switch
            {
                "The verification code is incorrect." => SyntheticVerificationResult.Incorrect,
                "The verification code has expired." => SyntheticVerificationResult.Expired,
                "Verification attempts have been exhausted." => SyntheticVerificationResult.Exhausted,
                _ => throw Failure(response.StatusCode)
            };
        }

        if (response.StatusCode == HttpStatusCode.NotFound)
            return SyntheticVerificationResult.Unavailable;

        if (response.StatusCode == HttpStatusCode.OK)
        {
            var body = await ReadAsync<ErrorResponse>(response, cancellationToken);
            if (!string.IsNullOrWhiteSpace(body.Message))
                return SyntheticVerificationResult.Verified;
        }
        throw Failure(response.StatusCode);
    }

    public async Task RequestResetLinkAsync(Guid sessionId, Guid operationId, CancellationToken cancellationToken)
    {
        if (sessionId == Guid.Empty || operationId == Guid.Empty)
            throw new ArgumentException("Session and operation IDs are required.");
        using var response = await _client.PostAsJsonAsync(
            new Uri(_baseUri, $"api/recovery/{sessionId:D}/request-reset-link"),
            new LinkRequest(operationId), cancellationToken);
        if (response.StatusCode != HttpStatusCode.Accepted)
            throw Failure(response.StatusCode);
        var body = await ReadAsync<ErrorResponse>(response, cancellationToken);
        if (string.IsNullOrWhiteSpace(body.Message))
            throw new HttpRequestException("The synthetic recovery API returned an invalid link response.");
    }

    public async Task<Guid> EscalateAsync(Guid sessionId, string reason, CancellationToken cancellationToken)
    {
        if (sessionId == Guid.Empty)
            throw new ArgumentException("A recovery session is required.", nameof(sessionId));
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        using var response = await _client.PostAsJsonAsync(
            new Uri(_baseUri, $"api/recovery/{sessionId:D}/escalate"),
            new EscalationRequest(reason), cancellationToken);
        if (response.StatusCode != HttpStatusCode.Accepted)
            throw Failure(response.StatusCode);
        var body = await ReadAsync<EscalationResponse>(response, cancellationToken);
        if (body.TicketId == Guid.Empty || !string.Equals(body.Status, "Open", StringComparison.OrdinalIgnoreCase))
            throw new HttpRequestException("The synthetic recovery API returned an invalid escalation response.");
        return body.TicketId;
    }

    public async Task<SyntheticRecoveryStatus> GetStatusAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        if (sessionId == Guid.Empty)
            throw new ArgumentException("A recovery session is required.", nameof(sessionId));
        using var response = await _client.GetAsync(
            new Uri(_baseUri, $"api/recovery/{sessionId:D}/status"), cancellationToken);
        if (response.StatusCode != HttpStatusCode.OK)
            throw Failure(response.StatusCode);

        var body = await ReadAsync<StatusResponse>(response, cancellationToken);
        if (body.SessionId != sessionId)
            throw new HttpRequestException("The synthetic recovery API returned a mismatched session.");
        return body.Code switch
        {
            "RESET_CONFIRMED" => SyntheticRecoveryStatus.Confirmed,
            "RESET_NOT_CONFIRMED" => SyntheticRecoveryStatus.NotConfirmed,
            _ => throw new HttpRequestException("The synthetic recovery API returned an invalid status.")
        };
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(cancellationToken)
                ?? throw new HttpRequestException("The synthetic recovery API returned an empty response.");
        }
        catch (JsonException exception)
        {
            throw new HttpRequestException("The synthetic recovery API returned an invalid response.", exception);
        }
    }

    private static HttpRequestException Failure(HttpStatusCode statusCode) =>
        new("The synthetic recovery API returned an unexpected response.", null, statusCode);

    private sealed record StartRequest([property: JsonPropertyName("accountId")] string AccountId);
    private sealed record StartResponse([property: JsonPropertyName("sessionId")] Guid SessionId);
    private sealed record VerifyRequest(
        [property: JsonPropertyName("sessionId")] Guid SessionId,
        [property: JsonPropertyName("code")] string Code);
    private sealed record ErrorResponse([property: JsonPropertyName("message")] string? Message);
    private sealed record LinkRequest([property: JsonPropertyName("operationId")] Guid OperationId);
    private sealed record StatusResponse(
        [property: JsonPropertyName("sessionId")] Guid SessionId,
        [property: JsonPropertyName("code")] string? Code);
    private sealed record EscalationRequest([property: JsonPropertyName("reason")] string Reason);
    private sealed record EscalationResponse(
        [property: JsonPropertyName("ticketId")] Guid TicketId,
        [property: JsonPropertyName("status")] string? Status);
}
