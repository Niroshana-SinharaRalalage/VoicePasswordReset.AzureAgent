using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VoicePasswordReset.Integrations.Http;

internal sealed class AssessmentApiTransport
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    private readonly HttpClient _httpClient;
    private readonly string _serviceCredential;

    public AssessmentApiTransport(HttpClient httpClient, AssessmentApiOptions options)
    {
        _httpClient = httpClient;
        _httpClient.BaseAddress = options.BaseUrl;
        _serviceCredential = options.ServiceCredential;
    }

    public async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        object? body,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _serviceCredential);
        if (!string.IsNullOrEmpty(idempotencyKey))
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        if (body is not null)
        {
            var json = JsonSerializer.Serialize(body, body.GetType(), JsonOptions);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
    }

    public async Task<T> ReadRequiredAsync<T>(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            var value = await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken);
            return value ?? throw new InvalidDataException("The assessment API returned an empty response.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The assessment API returned an invalid response.", exception);
        }
    }

    public async Task<AssessmentApiError> ReadErrorAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = document.RootElement;
            var error = root.TryGetProperty("error", out var errorElement)
                ? errorElement
                : default;
            var code = error.ValueKind == JsonValueKind.Object &&
                       error.TryGetProperty("code", out var codeElement) &&
                       codeElement.ValueKind == JsonValueKind.String
                ? NormalizeErrorCode(codeElement.GetString())
                : "unknown_error";
            var attemptsRemaining = root.TryGetProperty("attempts_remaining", out var attemptsElement) &&
                                    attemptsElement.TryGetInt32(out var attempts)
                ? attempts
                : 0;
            var status = root.TryGetProperty("status", out var statusElement) &&
                         statusElement.ValueKind == JsonValueKind.String
                ? NormalizeErrorCode(statusElement.GetString())
                : null;
            return new AssessmentApiError(code, status, attemptsRemaining);
        }
        catch (JsonException)
        {
            return new AssessmentApiError("unknown_error", null, 0);
        }
    }

    public AssessmentApiException CreateException(
        HttpResponseMessage response,
        AssessmentApiError error)
    {
        var retryAfter = response.Headers.RetryAfter?.Delta;
        if (retryAfter is null && response.Headers.RetryAfter?.Date is { } retryDate)
            retryAfter = retryDate - DateTimeOffset.UtcNow;

        return new AssessmentApiException(
            response.StatusCode,
            error.Code,
            retryAfter is { } value && value > TimeSpan.Zero ? value : null);
    }

    public async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
            return;

        var error = await ReadErrorAsync(response, cancellationToken);
        throw CreateException(response, error);
    }

    public async Task EnsureStatusAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken,
        params HttpStatusCode[] allowedStatuses)
    {
        if (allowedStatuses.Contains(response.StatusCode))
            return;

        if (response.IsSuccessStatusCode)
            throw new InvalidDataException("The assessment API returned an unexpected HTTP status.");

        await EnsureSuccessAsync(response, cancellationToken);
    }

    public static bool IsExpectedVerifyError(HttpStatusCode statusCode, string code)
        => (statusCode, code) switch
        {
            (HttpStatusCode.UnprocessableEntity, "verification_failed") => true,
            (HttpStatusCode.Conflict, "verification_exhausted" or "invalid_state") => true,
            (HttpStatusCode.Gone, "recovery_expired") => true,
            _ => false
        };

    private static string NormalizeErrorCode(string? code)
    {
        if (string.IsNullOrEmpty(code) ||
            code.Length > 64 ||
            code.Any(character =>
                !char.IsAsciiLetterOrDigit(character) &&
                character is not '_' and not '-'))
            return "unknown_error";

        return code;
    }
}

internal sealed record AssessmentApiError(string Code, string? Status, int AttemptsRemaining);
