using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using VoicePasswordReset.Integrations.Abstractions.Recovery;
using VoicePasswordReset.Integrations.Abstractions.Ticketing;
using VoicePasswordReset.Integrations.Http;

namespace VoicePasswordReset.Agent.Tests;

public sealed class AssessmentApiClientTests
{
    [Fact]
    public void SyntheticPreviewCanBeResolvedFromConfiguration()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SyntheticRecoveryApi:BaseUrl"] = "https://synthetic.example"
        }).Build();
        using var provider = new ServiceCollection().AddAssessmentApiClients(configuration).BuildServiceProvider();

        Assert.IsType<SyntheticRecoveryApiClient>(provider.GetRequiredService<ISyntheticRecoveryApi>());
        Assert.IsType<UnconfiguredRecoveryApi>(provider.GetRequiredService<IRecoveryApi>());
    }

    [Fact]
    public async Task SyntheticStartUsesObservedRequestAndAcceptedResponse()
    {
        var id = Guid.NewGuid();
        var handler = new CapturingHandler(_ => JsonResponse(HttpStatusCode.Accepted,
            $$"""{"message":"generic","sessionId":"{{id}}"}"""));
        var api = new SyntheticRecoveryApiClient(CreateHttpClient(handler), new Uri("https://synthetic.example/"));

        var result = await api.StartAsync("EMP1001", CancellationToken.None);

        Assert.Equal(id, result);
        Assert.Equal("/api/recovery/start", handler.RequestUri?.AbsolutePath);
        Assert.Null(handler.Authorization);
        using var body = JsonDocument.Parse(handler.Body!);
        Assert.Equal("EMP1001", body.RootElement.GetProperty("accountId").GetString());
    }

    [Theory]
    [InlineData("The verification code is incorrect.", SyntheticVerificationResult.Incorrect)]
    [InlineData("The verification code has expired.", SyntheticVerificationResult.Expired)]
    [InlineData("Verification attempts have been exhausted.", SyntheticVerificationResult.Exhausted)]
    public async Task SyntheticVerifyMapsObservedErrors(string message, SyntheticVerificationResult expected)
    {
        var id = Guid.NewGuid();
        var handler = new CapturingHandler(_ => JsonResponse(HttpStatusCode.BadRequest,
            JsonSerializer.Serialize(new { message })));
        var api = new SyntheticRecoveryApiClient(CreateHttpClient(handler), new Uri("https://synthetic.example"));

        var result = await api.VerifyAsync(id, "000123", CancellationToken.None);

        Assert.Equal(expected, result);
        Assert.Equal("/api/recovery/verify", handler.RequestUri?.AbsolutePath);
        using var body = JsonDocument.Parse(handler.Body!);
        Assert.Equal(id, body.RootElement.GetProperty("sessionId").GetGuid());
        Assert.Equal("000123", body.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task SyntheticVerifyReportsNotFoundWithoutClaimingExpiry()
    {
        var handler = new CapturingHandler(_ => JsonResponse(HttpStatusCode.NotFound, """{"message":"Unable to continue verification."}"""));
        var api = new SyntheticRecoveryApiClient(CreateHttpClient(handler), new Uri("https://synthetic.example"));

        var result = await api.VerifyAsync(Guid.NewGuid(), "000123", CancellationToken.None);

        Assert.Equal(SyntheticVerificationResult.Unavailable, result);
    }

    [Fact]
    public async Task SyntheticVerifyRejectsMalformedSuccess()
    {
        var handler = new CapturingHandler(_ => JsonResponse(HttpStatusCode.OK, """{"message":""}"""));
        var api = new SyntheticRecoveryApiClient(CreateHttpClient(handler), new Uri("https://synthetic.example"));

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => api.VerifyAsync(Guid.NewGuid(), "000123", CancellationToken.None));

        Assert.Equal(HttpStatusCode.OK, exception.StatusCode);
    }

    [Fact]
    public async Task SyntheticVerifyAcceptsDocumentedSuccess()
    {
        var handler = new CapturingHandler(_ => JsonResponse(HttpStatusCode.OK, """{"message":"Verification succeeded."}"""));
        var api = new SyntheticRecoveryApiClient(CreateHttpClient(handler), new Uri("https://synthetic.example"));
        Assert.Equal(SyntheticVerificationResult.Verified, await api.VerifyAsync(Guid.NewGuid(), "000123", CancellationToken.None));
    }

    [Fact]
    public async Task SyntheticLinkSendsSessionAndOperationGuids()
    {
        var session = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var handler = new CapturingHandler(_ => JsonResponse(HttpStatusCode.Accepted, """{"message":"Request accepted."}"""));
        var api = new SyntheticRecoveryApiClient(CreateHttpClient(handler), new Uri("https://synthetic.example"));

        await api.RequestResetLinkAsync(session, operation, CancellationToken.None);

        Assert.Equal($"/api/recovery/{session:D}/request-reset-link", handler.RequestUri?.AbsolutePath);
        using var body = JsonDocument.Parse(handler.Body!);
        Assert.Equal(operation, body.RootElement.GetProperty("operationId").GetGuid());
    }

    [Theory]
    [InlineData("RESET_CONFIRMED", SyntheticRecoveryStatus.Confirmed)]
    [InlineData("RESET_NOT_CONFIRMED", SyntheticRecoveryStatus.NotConfirmed)]
    public async Task SyntheticStatusReadsOnlyTheBoundSession(string code, SyntheticRecoveryStatus expected)
    {
        var session = Guid.NewGuid();
        var handler = new CapturingHandler(_ => JsonResponse(HttpStatusCode.OK,
            JsonSerializer.Serialize(new { sessionId = session, code })));
        var api = new SyntheticRecoveryApiClient(CreateHttpClient(handler), new Uri("https://synthetic.example"));

        Assert.Equal(expected, await api.GetStatusAsync(session, CancellationToken.None));
        Assert.Equal($"/api/recovery/{session:D}/status", handler.RequestUri?.AbsolutePath);
        Assert.Null(handler.Authorization);
    }

    [Theory]
    [InlineData("RESET_CONFIRMED", true)]
    [InlineData("UNRECOGNIZED", false)]
    [InlineData(null, false)]
    public async Task SyntheticStatusRejectsMismatchedOrUnknownResponses(string? code, bool wrongSession)
    {
        var session = Guid.NewGuid();
        var handler = new CapturingHandler(_ => JsonResponse(HttpStatusCode.OK,
            JsonSerializer.Serialize(new { sessionId = wrongSession ? Guid.NewGuid() : session, code })));
        var api = new SyntheticRecoveryApiClient(CreateHttpClient(handler), new Uri("https://synthetic.example"));

        await Assert.ThrowsAsync<HttpRequestException>(() => api.GetStatusAsync(session, CancellationToken.None));
    }

    [Fact]
    public async Task SyntheticStatusSurfacesMissingSession()
    {
        var handler = new CapturingHandler(_ => JsonResponse(HttpStatusCode.NotFound, """{"message":"Not found."}"""));
        var api = new SyntheticRecoveryApiClient(CreateHttpClient(handler), new Uri("https://synthetic.example"));
        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => api.GetStatusAsync(Guid.NewGuid(), CancellationToken.None));
        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
    }

    [Fact]
    public async Task SyntheticEscalationUsesObservedReasonAndResponse()
    {
        var session = Guid.NewGuid();
        var ticket = Guid.NewGuid();
        var handler = new CapturingHandler(_ => JsonResponse(HttpStatusCode.Accepted, $$"""{"message":"Recorded.","ticketId":"{{ticket}}","status":"Open"}"""));
        var api = new SyntheticRecoveryApiClient(CreateHttpClient(handler), new Uri("https://synthetic.example"));

        Assert.Equal(ticket, await api.EscalateAsync(session, "CallerRequestedHuman", CancellationToken.None));
        Assert.Equal($"/api/recovery/{session:D}/escalate", handler.RequestUri?.AbsolutePath);
        using var body = JsonDocument.Parse(handler.Body!);
        Assert.Equal("CallerRequestedHuman", body.RootElement.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task SyntheticStartRejectsMissingSession()
    {
        var handler = new CapturingHandler(_ => JsonResponse(HttpStatusCode.Accepted, """{"message":"generic"}"""));
        var api = new SyntheticRecoveryApiClient(CreateHttpClient(handler), new Uri("https://synthetic.example"));

        await Assert.ThrowsAsync<HttpRequestException>(
            () => api.StartAsync("EMP1001", CancellationToken.None));
    }

    [Fact]
    public async Task SyntheticVerifyRejectsUnknownErrorsWithoutLeakingProviderMessage()
    {
        var handler = new CapturingHandler(_ => JsonResponse(HttpStatusCode.BadRequest, """{"message":"sensitive detail"}"""));
        var api = new SyntheticRecoveryApiClient(CreateHttpClient(handler), new Uri("https://synthetic.example"));

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => api.VerifyAsync(Guid.NewGuid(), "000123", CancellationToken.None));

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.DoesNotContain("sensitive detail", exception.Message);
    }

    [Fact]
    public async Task SyntheticStartRejectsMalformedSession()
    {
        var handler = new CapturingHandler(_ => JsonResponse(HttpStatusCode.Accepted, """{"sessionId":"not-a-guid"}"""));
        var api = new SyntheticRecoveryApiClient(CreateHttpClient(handler), new Uri("https://synthetic.example"));

        await Assert.ThrowsAsync<HttpRequestException>(
            () => api.StartAsync("EMP1001", CancellationToken.None));
    }

    [Fact]
    public async Task BeginRecoveryUsesServiceCredentialAndContractFieldNames()
    {
        var handler = new CapturingHandler(_ => JsonResponse(HttpStatusCode.Accepted, """
            {
              "recovery_id": "recovery-1",
              "status": "awaiting_verification",
              "verification_expires_at": "2026-11-27T15:02:00Z",
              "attempts_remaining": 2
            }
            """));
        var client = CreateHttpClient(handler);
        var api = new RecoveryApiClient(client, CreateOptions());

        var result = await api.BeginRecoveryAsync(
            new BeginRecoveryRequest("synthetic-user", "request-1"),
            CancellationToken.None);

        Assert.Equal("recovery-1", result.RecoveryId);
        Assert.Equal("awaiting_verification", result.Status);
        Assert.Equal("Bearer scoped-test-credential", handler.Authorization);
        Assert.Equal("/v1/recoveries", handler.RequestUri?.AbsolutePath);
        using var requestBody = JsonDocument.Parse(handler.Body!);
        Assert.Equal("synthetic-user", requestBody.RootElement.GetProperty("username").GetString());
        Assert.Equal("request-1", requestBody.RootElement.GetProperty("request_id").GetString());
    }

    [Fact]
    public async Task VerifyCodeSendsIdempotencyKeyAndMapsWrongCodeSafely()
    {
        var handler = new CapturingHandler(_ => JsonResponse(HttpStatusCode.UnprocessableEntity, """
            {
              "error": { "code": "verification_failed", "message": "Safe fixed message" },
              "attempts_remaining": 1
            }
            """));
        var api = new RecoveryApiClient(CreateHttpClient(handler), CreateOptions());

        var result = await api.VerifyCodeAsync(
            "recovery-1",
            new VerifyCodeRequest("000123"),
            "stable-key",
            CancellationToken.None);

        Assert.Equal("verification_failed", result.Status);
        Assert.Equal(1, result.AttemptsRemaining);
        Assert.Equal("stable-key", handler.IdempotencyKey);
        Assert.Equal("Bearer scoped-test-credential", handler.Authorization);
        using var requestBody = JsonDocument.Parse(handler.Body!);
        Assert.Equal("000123", requestBody.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task ThrottlingErrorPreservesRetryAfterWithoutExposingResponseBody()
    {
        var handler = new CapturingHandler(_ =>
        {
            var response = JsonResponse(HttpStatusCode.TooManyRequests, """
                { "error": { "code": "throttled", "message": "Retry later" } }
                """);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
            return response;
        });
        var api = new RecoveryApiClient(CreateHttpClient(handler), CreateOptions());

        var exception = await Assert.ThrowsAsync<AssessmentApiException>(
            () => api.GetRecoveryAsync("recovery-1", CancellationToken.None));

        Assert.Equal("throttled", exception.ErrorCode);
        Assert.Equal(TimeSpan.FromSeconds(7), exception.RetryAfter);
        Assert.DoesNotContain("Retry later", exception.Message);
    }

    [Fact]
    public async Task TicketOutcomeSendsReceiptAndReturnsBoundOutcome()
    {
        var handler = new CapturingHandler(_ => JsonResponse(HttpStatusCode.OK, """
            {
              "ticket_id": "ticket-1",
              "recovery_id": "recovery-1",
              "outcome": "resolved",
              "reset_receipt": "receipt-1",
              "reason_code": "reset_completed"
            }
            """));
        var api = new TicketApiClient(CreateHttpClient(handler), CreateOptions());

        var result = await api.UpdateOutcomeAsync(
            "ticket-1",
            new TicketOutcomeRequest("resolved", "receipt-1", "reset_completed", "operation-1"),
            CancellationToken.None);

        Assert.Equal("recovery-1", result.RecoveryId);
        Assert.Equal("receipt-1", result.ResetReceipt);
        using var requestBody = JsonDocument.Parse(handler.Body!);
        Assert.Equal("receipt-1", requestBody.RootElement.GetProperty("reset_receipt").GetString());
        Assert.Equal("operation-1", requestBody.RootElement.GetProperty("operation_id").GetString());
    }

    private static AssessmentApiOptions CreateOptions()
        => new(new Uri("https://assessment.example/"), "scoped-test-credential");

    private static HttpClient CreateHttpClient(CapturingHandler handler)
        => new(handler);

    private static HttpResponseMessage JsonResponse(HttpStatusCode statusCode, string json)
        => new(statusCode)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
        };

    private sealed class CapturingHandler : HttpMessageHandler
    {
        private readonly Func<CancellationToken, HttpResponseMessage> _responseFactory;

        public CapturingHandler(Func<CancellationToken, HttpResponseMessage> responseFactory)
        {
            _responseFactory = responseFactory;
        }

        public Uri? RequestUri { get; private set; }
        public string? Authorization { get; private set; }
        public string? IdempotencyKey { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            Authorization = request.Headers.Authorization?.ToString();
            IdempotencyKey = request.Headers.TryGetValues("Idempotency-Key", out var values)
                ? values.Single()
                : null;
            Body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            return _responseFactory(cancellationToken);
        }
    }
}
