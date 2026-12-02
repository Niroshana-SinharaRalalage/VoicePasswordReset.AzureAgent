namespace VoicePasswordReset.Agent.Tests;

using System.Runtime.CompilerServices;
using Azure.AI.VoiceLive;
using VoicePasswordReset.Agent.Prompts;
using VoicePasswordReset.Agent.Sessions;
using VoicePasswordReset.Agent.Tools;
using VoicePasswordReset.Integrations.Abstractions.Recovery;
using VoicePasswordReset.Integrations.Abstractions.Ticketing;
using VoicePasswordReset.Integrations.Http;
using System.Net;
using System.Text.Json;

public sealed class UnitTest1
{
    [Fact]
    public async Task SyntheticRecoveryStartsOnceAndVerifiesCode()
    {
        var context = CreateContext();
        var start = new FakeSyntheticStart();
        var dispatcher = new VoiceToolDispatcher(CreateStore(context), new FakeRecoveryApi(), new FakeTicketApi(), start);

        var first = await dispatcher.DispatchAsync(context.CallContextId, "begin_recovery",
            """{"username":"EMP1001"}""", "one", CancellationToken.None);
        var second = await dispatcher.DispatchAsync(context.CallContextId, "begin_recovery",
            """{"username":"EMP1001"}""", "two", CancellationToken.None);
        var verify = await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code",
            """{"code":"123456"}""", "three", CancellationToken.None);

        Assert.Contains("accepted", first);
        Assert.Contains("accepted", second);
        Assert.Contains("verified", verify);
        Assert.Equal(1, start.Calls);
        Assert.Equal("EMP1001", start.AccountId);
        Assert.Equal(start.SessionId.ToString("D"), context.RecoveryId);
        Assert.Null(context.TicketId);
        Assert.DoesNotContain(context.RecoveryId!, first);
        Assert.Equal(PasswordResetAgentPrompt.SyntheticText,
            VoiceLiveSessionConfiguration.Create(new VoiceLiveOptions(), context.CallContextId, true).Instructions);
    }

    [Fact]
    public async Task SyntheticFlowKeepsOperationBoundAndReportsOnlyAcceptedRequest()
    {
        var context = CreateContext();
        var api = new FakeSyntheticStart();
        var dispatcher = new VoiceToolDispatcher(CreateStore(context), new FakeRecoveryApi(), new FakeTicketApi(), api);
        await dispatcher.DispatchAsync(context.CallContextId, "begin_recovery", """{"username":"EMP1001"}""", "start", CancellationToken.None);
        await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000123"}""", "verify", CancellationToken.None);

        var link = await dispatcher.DispatchAsync(context.CallContextId, "send_reset_link", "{}", "link", CancellationToken.None);
        var duplicate = await dispatcher.DispatchAsync(context.CallContextId, "send_reset_link", "{}", "link2", CancellationToken.None);
        var status = await dispatcher.DispatchAsync(context.CallContextId, "check_recovery_status", "{}", "status", CancellationToken.None);

        Assert.Contains("link_requested", link);
        Assert.Equal(link, duplicate);
        Assert.Equal(1, api.LinkCalls);
        Assert.Equal(api.SessionId, api.LinkSessionId);
        Assert.Equal(api.OperationId.ToString("D"), context.ResetLinkOperationId);
        Assert.Contains("completion_unknown", status);
        Assert.Equal(api.SessionId, api.StatusSessionId);
        Assert.Equal(RecoveryStatus.LinkRequested, context.RecoveryStatus);
        Assert.DoesNotContain(context.ResetLinkOperationId!, link);
    }

    [Fact]
    public async Task SyntheticStatusConfirmsOnlyAfterTheProviderConfirmsTheBoundSession()
    {
        var context = CreateContext();
        var api = new FakeSyntheticStart();
        var dispatcher = new VoiceToolDispatcher(CreateStore(context), new FakeRecoveryApi(), new FakeTicketApi(), api);
        var before = await dispatcher.DispatchAsync(context.CallContextId, "check_recovery_status", "{}", "before", CancellationToken.None);
        await dispatcher.DispatchAsync(context.CallContextId, "begin_recovery", """{"username":"EMP1001"}""", "start", CancellationToken.None);
        await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000123"}""", "verify", CancellationToken.None);
        await dispatcher.DispatchAsync(context.CallContextId, "send_reset_link", "{}", "link", CancellationToken.None);

        var unknown = await dispatcher.DispatchAsync(context.CallContextId, "check_recovery_status", "{}", "pending", CancellationToken.None);
        api.Status = SyntheticRecoveryStatus.Confirmed;
        var completed = await dispatcher.DispatchAsync(context.CallContextId, "check_recovery_status", "{}", "done", CancellationToken.None);
        var repeat = await dispatcher.DispatchAsync(context.CallContextId, "check_recovery_status", "{}", "again", CancellationToken.None);

        Assert.Contains("not_ready", before);
        Assert.Contains("completion_unknown", unknown);
        Assert.Contains("completed", completed);
        Assert.Equal(completed, repeat);
        Assert.Equal(RecoveryStatus.Completed, context.RecoveryStatus);
        Assert.Equal(api.SessionId, api.StatusSessionId);
        Assert.Equal(2, api.StatusCalls);
        Assert.DoesNotContain(context.RecoveryId!, completed);
    }

    [Fact]
    public async Task SyntheticStatusCanResolveAnUncertainLinkRequestAndHandlesMissingSession()
    {
        var context = CreateContext();
        var api = new FakeSyntheticStart { LinkFails = true, StatusFailsNotFound = true };
        var dispatcher = new VoiceToolDispatcher(CreateStore(context), new FakeRecoveryApi(), new FakeTicketApi(), api);
        await dispatcher.DispatchAsync(context.CallContextId, "begin_recovery", """{"username":"EMP1001"}""", "start", CancellationToken.None);
        await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000123"}""", "verify", CancellationToken.None);
        await dispatcher.DispatchAsync(context.CallContextId, "send_reset_link", "{}", "link", CancellationToken.None);

        var missing = await dispatcher.DispatchAsync(context.CallContextId, "check_recovery_status", "{}", "missing", CancellationToken.None);
        Assert.Contains("completion_unknown", missing);
        Assert.Equal(RecoveryStatus.Verified, context.RecoveryStatus);
        api.StatusFailsNotFound = false;
        api.Status = SyntheticRecoveryStatus.Confirmed;
        var completed = await dispatcher.DispatchAsync(context.CallContextId, "check_recovery_status", "{}", "done", CancellationToken.None);
        Assert.Contains("completed", completed);
        Assert.Equal(RecoveryStatus.Completed, context.RecoveryStatus);
    }

    [Fact]
    public async Task SyntheticVerificationDoesNotRepeatUncertainMutation()
    {
        var context = CreateContext();
        var api = new FakeSyntheticStart { VerifyFails = true };
        var dispatcher = new VoiceToolDispatcher(CreateStore(context), new FakeRecoveryApi(), new FakeTicketApi(), api);
        await dispatcher.DispatchAsync(context.CallContextId, "begin_recovery", """{"username":"EMP1001"}""", "start", CancellationToken.None);

        var first = await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000123"}""", "v1", CancellationToken.None);
        var retry = await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000123"}""", "v2", CancellationToken.None);
        var link = await dispatcher.DispatchAsync(context.CallContextId, "send_reset_link", "{}", "link", CancellationToken.None);

        Assert.Contains("dependency_unavailable", first);
        Assert.Contains("dependency_unavailable", retry);
        Assert.Contains("not_ready", link);
        Assert.Equal(1, api.VerifyCalls);
    }

    [Theory]
    [InlineData("123")]
    [InlineData("12x456")]
    [InlineData("1234567")]
    public async Task SyntheticIncompleteOrInvalidCodeDoesNotConsumeAnAttempt(string code)
    {
        var context = CreateContext();
        var api = new FakeSyntheticStart();
        var dispatcher = new VoiceToolDispatcher(CreateStore(context), new FakeRecoveryApi(), new FakeTicketApi(), api);
        await dispatcher.DispatchAsync(context.CallContextId, "begin_recovery", """{"username":"EMP1001"}""", "start", CancellationToken.None);

        var result = await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code",
            JsonSerializer.Serialize(new { code }), "fragment", CancellationToken.None);

        Assert.Contains("invalid_arguments", result);
        Assert.Equal(0, api.VerifyCalls);
        Assert.Equal(RecoveryStatus.InProgress, context.RecoveryStatus);
    }

    [Fact]
    public async Task SyntheticExpiredCodePreventsFurtherVerificationAndLinkRequests()
    {
        var context = CreateContext();
        var api = new FakeSyntheticStart { VerificationResult = SyntheticVerificationResult.Expired };
        var dispatcher = new VoiceToolDispatcher(CreateStore(context), new FakeRecoveryApi(), new FakeTicketApi(), api);
        await dispatcher.DispatchAsync(context.CallContextId, "begin_recovery", """{"username":"EMP1001"}""", "start", CancellationToken.None);

        var expired = await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000123"}""", "v1", CancellationToken.None);
        var retry = await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000123"}""", "v2", CancellationToken.None);
        var link = await dispatcher.DispatchAsync(context.CallContextId, "send_reset_link", "{}", "link", CancellationToken.None);

        Assert.Contains("expired", expired);
        Assert.Contains("not_ready", retry);
        Assert.Contains("not_ready", link);
        Assert.Equal(RecoveryStatus.Expired, context.RecoveryStatus);
        Assert.Equal(1, api.VerifyCalls);
        Assert.Equal(0, api.LinkCalls);
    }

    [Theory]
    [InlineData(false, "recorded")]
    [InlineData(true, "unconfirmed")]
    public async Task SyntheticExhaustionEscalatesOnceAndReportsItsOutcome(bool escalationFails, string escalation)
    {
        var context = CreateContext();
        var api = new FakeSyntheticStart
        {
            VerificationResult = SyntheticVerificationResult.Exhausted,
            EscalationFails = escalationFails
        };
        var dispatcher = new VoiceToolDispatcher(CreateStore(context), new FakeRecoveryApi(), new FakeTicketApi(), api);
        await dispatcher.DispatchAsync(context.CallContextId, "begin_recovery", """{"username":"EMP1001"}""", "start", CancellationToken.None);

        var exhausted = await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000123"}""", "v1", CancellationToken.None);
        var replay = await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000123"}""", "v1", CancellationToken.None);
        var retry = await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000124"}""", "v2", CancellationToken.None);
        var link = await dispatcher.DispatchAsync(context.CallContextId, "send_reset_link", "{}", "link", CancellationToken.None);

        Assert.Equal($$"""{"status":"exhausted","escalation":"{{escalation}}"}""", exhausted);
        Assert.Equal(exhausted, replay);
        Assert.Contains("not_ready", retry);
        Assert.Contains("not_ready", link);
        Assert.Equal(RecoveryStatus.Exhausted, context.RecoveryStatus);
        Assert.Equal(1, api.VerifyCalls);
        Assert.Equal(1, api.EscalationCalls);
        Assert.Equal("VerificationExhausted", api.Reason);
        Assert.Equal(0, api.LinkCalls);
        if (!escalationFails)
        {
            var assistance = await dispatcher.DispatchAsync(context.CallContextId, "request_human_assistance", "{}", "help", CancellationToken.None);
            Assert.Contains("escalation_recorded", assistance);
            Assert.True(context.CancellationRequested);
            Assert.Equal(1, api.EscalationCalls);
        }
    }

    [Fact]
    public async Task SyntheticMissingVerificationSessionDoesNotClaimExpiryOrRetry()
    {
        var context = CreateContext();
        var api = new FakeSyntheticStart { VerificationResult = SyntheticVerificationResult.Unavailable };
        var dispatcher = new VoiceToolDispatcher(CreateStore(context), new FakeRecoveryApi(), new FakeTicketApi(), api);
        await dispatcher.DispatchAsync(context.CallContextId, "begin_recovery", """{"username":"EMP1001"}""", "start", CancellationToken.None);

        var unavailable = await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000123"}""", "v1", CancellationToken.None);
        var replay = await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000123"}""", "v1", CancellationToken.None);
        var retry = await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000124"}""", "v2", CancellationToken.None);
        var link = await dispatcher.DispatchAsync(context.CallContextId, "send_reset_link", "{}", "link", CancellationToken.None);

        Assert.Equal("""{"status":"verification_unavailable"}""", unavailable);
        Assert.Equal(unavailable, replay);
        Assert.Contains("not_ready", retry);
        Assert.Contains("not_ready", link);
        Assert.Equal(RecoveryStatus.DependencyUnavailable, context.RecoveryStatus);
        Assert.Equal(1, api.VerifyCalls);
        Assert.Equal(0, api.LinkCalls);
    }

    [Fact]
    public async Task SyntheticVerificationTimeoutDoesNotRetryAnUncertainSubmission()
    {
        var context = CreateContext();
        var api = new FakeSyntheticStart { VerifyTimesOut = true };
        var dispatcher = new VoiceToolDispatcher(CreateStore(context), new FakeRecoveryApi(), new FakeTicketApi(), api);
        await dispatcher.DispatchAsync(context.CallContextId, "begin_recovery", """{"username":"EMP1001"}""", "start", CancellationToken.None);

        var first = await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000123"}""", "v1", CancellationToken.None);
        var retry = await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000123"}""", "v2", CancellationToken.None);

        Assert.Contains("dependency_unavailable", first);
        Assert.Contains("dependency_unavailable", retry);
        Assert.Equal(1, api.VerifyCalls);
    }

    [Fact]
    public async Task SyntheticDisconnectDuringVerificationDoesNotRepeatUncertainSubmission()
    {
        var context = CreateContext();
        var completion = new TaskCompletionSource<SyntheticVerificationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var api = new FakeSyntheticStart { VerificationCompletion = completion };
        var dispatcher = new VoiceToolDispatcher(CreateStore(context), new FakeRecoveryApi(), new FakeTicketApi(), api);
        await dispatcher.DispatchAsync(context.CallContextId, "begin_recovery", """{"username":"EMP1001"}""", "start", CancellationToken.None);
        using var cancellation = new CancellationTokenSource();

        var verification = dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000123"}""", "v1", cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => verification);
        var retry = await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000123"}""", "v2", CancellationToken.None);
        var link = await dispatcher.DispatchAsync(context.CallContextId, "send_reset_link", "{}", "link", CancellationToken.None);

        Assert.Contains("dependency_unavailable", retry);
        Assert.Contains("not_ready", link);
        Assert.Equal(1, api.VerifyCalls);
        Assert.Equal(0, api.LinkCalls);
        Assert.Equal(RecoveryStatus.InProgress, context.RecoveryStatus);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SyntheticCancelledOrDisconnectedSessionCannotStartNewMutations(bool cancelled)
    {
        var context = CreateContext();
        var store = CreateStore(context);
        var api = new FakeSyntheticStart();
        var dispatcher = new VoiceToolDispatcher(store, new FakeRecoveryApi(), new FakeTicketApi(), api);
        await dispatcher.DispatchAsync(context.CallContextId, "begin_recovery", """{"username":"EMP1001"}""", "start", CancellationToken.None);
        store.Update(context.CallContextId, current =>
        {
            if (cancelled)
                current.CancellationRequested = true;
            else
                current.LifecycleStatus = CallLifecycleStatus.Terminal;
            return true;
        });

        var result = await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000123"}""", "v1", CancellationToken.None);
        var link = await dispatcher.DispatchAsync(context.CallContextId, "send_reset_link", "{}", "link", CancellationToken.None);

        Assert.Contains("call_inactive", result);
        Assert.Contains("call_inactive", link);
        Assert.Equal(0, api.VerifyCalls);
        Assert.Equal(0, api.LinkCalls);
    }

    [Fact]
    public async Task SyntheticIncorrectCodeReplayDoesNotConsumeAnotherAttempt()
    {
        var context = CreateContext();
        var api = new FakeSyntheticStart { VerificationResult = SyntheticVerificationResult.Incorrect };
        var dispatcher = new VoiceToolDispatcher(CreateStore(context), new FakeRecoveryApi(), new FakeTicketApi(), api);
        await dispatcher.DispatchAsync(context.CallContextId, "begin_recovery", """{"username":"EMP1001"}""", "start", CancellationToken.None);

        var first = await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000123"}""", "v1", CancellationToken.None);
        var retry = await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000123"}""", "v1", CancellationToken.None);
        var second = await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000124"}""", "v2", CancellationToken.None);

        Assert.Contains("incorrect", first);
        Assert.Equal(first, retry);
        Assert.Contains("incorrect", second);
        Assert.Equal(2, api.VerifyCalls);
        Assert.Equal(RecoveryStatus.InProgress, context.RecoveryStatus);
    }

    [Fact]
    public async Task SyntheticOverlappingVerificationSubmissionsDoNotConsumeMultipleAttempts()
    {
        var context = CreateContext();
        var completion = new TaskCompletionSource<SyntheticVerificationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var api = new FakeSyntheticStart { VerificationCompletion = completion };
        var dispatcher = new VoiceToolDispatcher(CreateStore(context), new FakeRecoveryApi(), new FakeTicketApi(), api);
        await dispatcher.DispatchAsync(context.CallContextId, "begin_recovery", """{"username":"EMP1001"}""", "start", CancellationToken.None);

        var first = dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000123"}""", "v1", CancellationToken.None);
        var duplicate = await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000123"}""", "v1", CancellationToken.None);
        var overlapping = await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000124"}""", "v2", CancellationToken.None);

        Assert.Contains("dependency_unavailable", duplicate);
        Assert.Contains("dependency_unavailable", overlapping);
        Assert.Equal(1, api.VerifyCalls);
        completion.SetResult(SyntheticVerificationResult.Incorrect);
        Assert.Contains("incorrect", await first);
        var replay = await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000123"}""", "v1", CancellationToken.None);
        Assert.Contains("incorrect", replay);
        Assert.Equal(1, api.VerifyCalls);
    }

    [Fact]
    public async Task SyntheticRestartRetainsLinkStateButDoesNotResumeOrReconcileSession()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"voice-reset-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var filePath = Path.Combine(directory, "state.json");
            var store = new FileCallContextStore(filePath);
            var context = CreateContext();
            store.Add(context);
            var api = new FakeSyntheticStart();
            var dispatcher = new VoiceToolDispatcher(store, new FakeRecoveryApi(), new FakeTicketApi(), api);
            await dispatcher.DispatchAsync(context.CallContextId, "begin_recovery", """{"username":"EMP1001"}""", "start", CancellationToken.None);
            await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000123"}""", "verify", CancellationToken.None);
            await dispatcher.DispatchAsync(context.CallContextId, "send_reset_link", "{}", "link", CancellationToken.None);

            var restarted = new FileCallContextStore(filePath);
            Assert.True(restarted.TryGetByCallContextId(context.CallContextId, out var recovered));
            Assert.NotNull(recovered);
            Assert.Equal(CallLifecycleStatus.Terminal, recovered.LifecycleStatus);
            Assert.Equal(RecoveryStatus.LinkRequested, recovered.RecoveryStatus);
            Assert.Equal(api.SessionId.ToString("D"), recovered.RecoveryId);
            Assert.Equal(api.OperationId.ToString("D"), recovered.ResetLinkOperationId);

            var restartedDispatcher = new VoiceToolDispatcher(restarted, new FakeRecoveryApi(), new FakeTicketApi(), api);
            var result = await restartedDispatcher.DispatchAsync(context.CallContextId, "check_recovery_status", "{}", "status", CancellationToken.None);
            await restartedDispatcher.ReconcilePendingOperationsAsync(CancellationToken.None);
            Assert.Contains("call_inactive", result);
            Assert.Equal(0, api.StatusCalls);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task SyntheticLinkDoesNotRetryAnUncertainRequest()
    {
        var context = CreateContext();
        var api = new FakeSyntheticStart { LinkFails = true };
        var dispatcher = new VoiceToolDispatcher(CreateStore(context), new FakeRecoveryApi(), new FakeTicketApi(), api);
        await dispatcher.DispatchAsync(context.CallContextId, "begin_recovery", """{"username":"EMP1001"}""", "start", CancellationToken.None);
        await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000123"}""", "verify", CancellationToken.None);

        var first = await dispatcher.DispatchAsync(context.CallContextId, "send_reset_link", "{}", "link1", CancellationToken.None);
        var retry = await dispatcher.DispatchAsync(context.CallContextId, "send_reset_link", "{}", "link2", CancellationToken.None);

        Assert.Contains("dependency_unavailable", first);
        Assert.Contains("dependency_unavailable", retry);
        Assert.Equal(1, api.LinkCalls);
        Assert.Equal(api.OperationId.ToString("D"), context.ResetLinkOperationId);
        Assert.Equal(RecoveryStatus.Verified, context.RecoveryStatus);
    }

    [Fact]
    public async Task SyntheticHumanEscalationRecordsTicketWithoutExposingIt()
    {
        var context = CreateContext();
        var api = new FakeSyntheticStart();
        var dispatcher = new VoiceToolDispatcher(CreateStore(context), new FakeRecoveryApi(), new FakeTicketApi(), api);
        await dispatcher.DispatchAsync(context.CallContextId, "begin_recovery", """{"username":"EMP1001"}""", "start", CancellationToken.None);
        var result = await dispatcher.DispatchAsync(context.CallContextId, "request_human_assistance", "{}", "help", CancellationToken.None);

        Assert.Contains("escalation_recorded", result);
        Assert.Equal("CallerRequestedHuman", api.Reason);
        Assert.Equal(api.TicketId.ToString("D"), context.TicketId);
        Assert.DoesNotContain(context.TicketId!, result);
        Assert.True(context.CancellationRequested);
    }

    [Fact]
    public async Task SyntheticPreviewDoesNotRetryAnUncertainStart()
    {
        var context = CreateContext();
        var start = new FakeSyntheticStart { Fail = true };
        var dispatcher = new VoiceToolDispatcher(CreateStore(context), new FakeRecoveryApi(), new FakeTicketApi(), start);

        var first = await dispatcher.DispatchAsync(context.CallContextId, "begin_recovery",
            """{"username":"EMP1001"}""", "one", CancellationToken.None);
        var retry = await dispatcher.DispatchAsync(context.CallContextId, "begin_recovery",
            """{"username":"EMP1001"}""", "two", CancellationToken.None);

        Assert.Contains("dependency_unavailable", first);
        Assert.Contains("dependency_unavailable", retry);
        Assert.Equal(1, start.Calls);
        Assert.Null(context.RecoveryId);
    }

    private sealed class FakeSyntheticStart : ISyntheticRecoveryApi
    {
        public int Calls { get; private set; }
        public string? AccountId { get; private set; }
        public Guid SessionId { get; } = Guid.NewGuid();
        public bool Fail { get; init; }
        public bool VerifyFails { get; init; }
        public bool VerifyTimesOut { get; init; }
        public bool LinkFails { get; init; }
        public bool EscalationFails { get; init; }
        public TaskCompletionSource<SyntheticVerificationResult>? VerificationCompletion { get; init; }
        public SyntheticVerificationResult VerificationResult { get; init; } = SyntheticVerificationResult.Verified;
        public int VerifyCalls { get; private set; }
        public int LinkCalls { get; private set; }
        public Guid LinkSessionId { get; private set; }
        public Guid OperationId { get; private set; }
        public Guid TicketId { get; } = Guid.NewGuid();
        public string? Reason { get; private set; }
        public int EscalationCalls { get; private set; }
        public SyntheticRecoveryStatus Status { get; set; }
        public bool StatusFailsNotFound { get; set; }
        public Guid StatusSessionId { get; private set; }
        public int StatusCalls { get; private set; }

        public Task<Guid> StartAsync(string accountId, CancellationToken cancellationToken)
        {
            Calls++;
            AccountId = accountId;
            if (Fail)
                throw new HttpRequestException("Synthetic failure");
            return Task.FromResult(SessionId);
        }

        public Task<SyntheticVerificationResult> VerifyAsync(Guid sessionId, string code, CancellationToken cancellationToken)
        {
            VerifyCalls++;
            if (VerifyTimesOut)
                throw new OperationCanceledException("Synthetic timeout");
            if (VerifyFails)
                throw new HttpRequestException("Synthetic failure");
            if (VerificationCompletion is not null)
                return VerificationCompletion.Task.WaitAsync(cancellationToken);
            return Task.FromResult(VerificationResult);
        }

        public Task RequestResetLinkAsync(Guid sessionId, Guid operationId, CancellationToken cancellationToken)
        {
            LinkCalls++;
            LinkSessionId = sessionId;
            OperationId = operationId;
            if (LinkFails)
                throw new HttpRequestException("Synthetic failure");
            return Task.CompletedTask;
        }

        public Task<Guid> EscalateAsync(Guid sessionId, string reason, CancellationToken cancellationToken)
        {
            EscalationCalls++;
            Reason = reason;
            if (EscalationFails)
                throw new HttpRequestException("Synthetic failure");
            return Task.FromResult(TicketId);
        }

        public Task<SyntheticRecoveryStatus> GetStatusAsync(Guid sessionId, CancellationToken cancellationToken)
        {
            StatusCalls++;
            StatusSessionId = sessionId;
            if (StatusFailsNotFound)
                throw new HttpRequestException("Missing session", null, HttpStatusCode.NotFound);
            return Task.FromResult(Status);
        }
    }

    [Fact]
    public void VoiceLiveConfigurationUsesAssessmentPromptAndRestrictedTools()
    {
        var options = VoiceLiveSessionConfiguration.Create(new VoiceLiveOptions(), "call-context-1");

        Assert.Equal("gpt-4o", options.Model);
        Assert.Equal(PasswordResetAgentPrompt.Text, options.Instructions);
        Assert.Equal(InputAudioFormat.Pcm16, options.InputAudioFormat);
        Assert.Equal(OutputAudioFormat.Pcm16, options.OutputAudioFormat);
        Assert.Equal(24000, options.InputAudioSamplingRate);
        var voice = Assert.IsType<AzureStandardVoice>(options.Voice);
        Assert.Equal("en-US-Andrew:DragonHDLatestNeural", voice.Name);
        var turnDetection = Assert.IsType<ServerVadTurnDetection>(options.TurnDetection);
        Assert.Equal(true, turnDetection.CreateResponse);
        Assert.Equal(true, turnDetection.InterruptResponse);
        Assert.Contains(InteractionModality.Text, options.Modalities);
        Assert.Contains(InteractionModality.Audio, options.Modalities);
        Assert.Equal(false, options.AllowParallelToolCalls);
        Assert.Equal(5, options.Tools.Count);
        Assert.Equal("call-context-1", options.Metadata["callContextId"]);
    }

    [Fact]
    public async Task VoiceLiveCallSessionForwardsAudioAndCompletesToolCalls()
    {
        var context = CreateContext();
        var audioDelta = new VoiceLiveAudioDelta(new byte[] { 1, 2, 3 });
        var functionCall = new VoiceLiveFunctionCallDone(
            "invocation-1",
            "request_human_assistance",
            "{}");
        var transport = new FakeVoiceLiveTransport(audioDelta, functionCall, new VoiceLiveResponseDone());
        var dispatcher = new VoiceToolDispatcher(
            CreateStore(context),
            new FakeRecoveryApi(),
            new FakeTicketApi());
        await using var session = new VoiceLiveCallSession(transport, dispatcher, context.CallContextId);
        var receivedAudio = new List<byte>();

        await session.AppendAudioAsync(new byte[] { 4, 5 }, CancellationToken.None);
        await session.RunAsync(
            (audio, _) =>
            {
                receivedAudio.AddRange(audio.ToArray());
                return ValueTask.CompletedTask;
            },
            _ => ValueTask.CompletedTask,
            CancellationToken.None);

        Assert.Equal(new byte[] { 1, 2, 3 }, receivedAudio);
        Assert.Equal(new byte[] { 4, 5 }, transport.AppendedAudio);
        Assert.Equal("invocation-1", transport.FunctionCallId);
        Assert.Contains("not_ready", transport.FunctionOutput);
        Assert.Equal(1, transport.ResponseCount);
    }

    [Fact]
    public async Task VoiceLiveCallSessionStopsQueuedAudioWhenCallerInterrupts()
    {
        var context = CreateContext();
        var transport = new FakeVoiceLiveTransport(
            new VoiceLiveAudioDelta(new byte[] { 1, 2 }),
            new VoiceLiveAudioDone(),
            new VoiceLiveSpeechStarted());
        var dispatcher = new VoiceToolDispatcher(
            CreateStore(context),
            new FakeRecoveryApi(),
            new FakeTicketApi());
        await using var session = new VoiceLiveCallSession(transport, dispatcher, context.CallContextId);
        var stopCount = 0;

        await session.RunAsync(
            (_, _) => ValueTask.CompletedTask,
            _ =>
            {
                stopCount++;
                return ValueTask.CompletedTask;
            },
            CancellationToken.None);

        Assert.Equal(1, stopCount);
    }

    [Fact]
    public async Task SubmitCodeRequiresBoundRecovery()
    {
        var store = new InMemoryCallContextStore();
        var context = new CallContext
        {
            CallContextId = Guid.NewGuid().ToString("N")
        };
        store.Add(context);
        var dispatcher = new VoiceToolDispatcher(store, new FakeRecoveryApi(), new FakeTicketApi());

        var result = await dispatcher.DispatchAsync(
            context.CallContextId,
            "submit_verification_code",
            """{"code":"123456"}""",
            "verification-call-1",
            CancellationToken.None);

        Assert.Contains("\"status\":\"not_ready\"", result);
    }

    [Fact]
    public async Task RejectsUnknownToolAndUnexpectedArguments()
    {
        var store = new InMemoryCallContextStore();
        var context = new CallContext
        {
            CallContextId = Guid.NewGuid().ToString("N")
        };
        store.Add(context);
        var dispatcher = new VoiceToolDispatcher(store, new FakeRecoveryApi(), new FakeTicketApi());

        var unknown = await dispatcher.DispatchAsync(
            context.CallContextId, "delete_account", "{}", "tool-call-1", CancellationToken.None);
        var unexpected = await dispatcher.DispatchAsync(
            context.CallContextId,
            "check_recovery_status",
            """{"recoveryId":"model-id"}""",
            "tool-call-2",
            CancellationToken.None);

        Assert.Contains("unsupported", unknown);
        Assert.Contains("invalid_arguments", unexpected);
    }

    [Fact]
    public async Task VerificationRetriesReuseKeyOnlyForTheSameInvocation()
    {
        var context = CreateContext();
        context.RecoveryId = "recovery-1";
        context.RecoveryStatus = RecoveryStatus.InProgress;
        var recoveryApi = new FakeRecoveryApi { VerifyResponse = new VerifyCodeResponse("verification_failed", 1) };
        var dispatcher = new VoiceToolDispatcher(CreateStore(context), recoveryApi, new FakeTicketApi());

        await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000123"}""", "call-a", CancellationToken.None);
        await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000123"}""", "call-a", CancellationToken.None);
        await dispatcher.DispatchAsync(context.CallContextId, "submit_verification_code", """{"code":"000123"}""", "call-b", CancellationToken.None);

        Assert.Equal(3, recoveryApi.VerificationKeys.Count);
        Assert.Equal(recoveryApi.VerificationKeys[0], recoveryApi.VerificationKeys[1]);
        Assert.NotEqual(recoveryApi.VerificationKeys[0], recoveryApi.VerificationKeys[2]);
    }

    [Fact]
    public async Task RecoveryStartDoesNotRevealWhetherAnAccountExists()
    {
        async Task<string> BeginFor(string username)
        {
            var context = CreateContext();
            var dispatcher = new VoiceToolDispatcher(
                CreateStore(context),
                new FakeRecoveryApi(),
                new FakeTicketApi());

            return await dispatcher.DispatchAsync(
                context.CallContextId,
                "begin_recovery",
                JsonSerializer.Serialize(new { username }),
                $"invocation-{username}",
                CancellationToken.None);
        }

        var knownAccount = await BeginFor("registered-user");
        var unknownAccount = await BeginFor("unregistered-user");

        Assert.Equal("""{"status":"accepted"}""", knownAccount);
        Assert.Equal(knownAccount, unknownAccount);
        Assert.DoesNotContain("registered-user", knownAccount);
        Assert.DoesNotContain("unregistered-user", unknownAccount);
    }

    [Fact]
    public async Task TwoDistinctWrongCodesExhaustRecoveryAndEscalateTicket()
    {
        var context = CreateContext();
        context.RecoveryId = "recovery-1";
        context.RecoveryStatus = RecoveryStatus.InProgress;
        context.TicketId = "ticket-1";
        var recoveryApi = new FakeRecoveryApi();
        recoveryApi.VerificationResponses.Enqueue(new VerifyCodeResponse("verification_failed", 1));
        recoveryApi.VerificationResponses.Enqueue(new VerifyCodeResponse("verification_exhausted", 0));
        var ticketApi = new FakeTicketApi();
        var dispatcher = new VoiceToolDispatcher(CreateStore(context), recoveryApi, ticketApi);

        var firstAttempt = await dispatcher.DispatchAsync(
            context.CallContextId,
            "submit_verification_code",
            """{"code":"000123"}""",
            "wrong-code-attempt-1",
            CancellationToken.None);
        var secondAttempt = await dispatcher.DispatchAsync(
            context.CallContextId,
            "submit_verification_code",
            """{"code":"000123"}""",
            "wrong-code-attempt-2",
            CancellationToken.None);

        Assert.Contains("\"attempts_remaining\":1", firstAttempt);
        Assert.Contains("\"status\":\"exhausted\"", secondAttempt);
        Assert.Equal(RecoveryStatus.Exhausted, context.RecoveryStatus);
        Assert.NotEqual(recoveryApi.VerificationKeys[0], recoveryApi.VerificationKeys[1]);
        var ticketUpdate = Assert.Single(ticketApi.OutcomeUpdates);
        Assert.Equal("escalated", ticketUpdate.Outcome);
        Assert.Equal("verification_exhausted", ticketUpdate.ReasonCode);
    }

    [Fact]
    public async Task SuccessfulVerificationPreservesLeadingZeroesAndAllowsResetLinkRequest()
    {
        var context = CreateContext();
        context.RecoveryId = "recovery-1";
        context.RecoveryStatus = RecoveryStatus.InProgress;
        var recoveryApi = new FakeRecoveryApi();
        var dispatcher = new VoiceToolDispatcher(
            CreateStore(context),
            recoveryApi,
            new FakeTicketApi());

        var verification = await dispatcher.DispatchAsync(
            context.CallContextId,
            "submit_verification_code",
            """{"code":"000123"}""",
            "correct-code-attempt",
            CancellationToken.None);
        Assert.Equal(RecoveryStatus.Verified, context.RecoveryStatus);
        var link = await dispatcher.DispatchAsync(
            context.CallContextId,
            "send_reset_link",
            "{}",
            "send-link-after-verification",
            CancellationToken.None);

        Assert.Equal("""{"status":"verified"}""", verification);
        Assert.Equal("000123", Assert.Single(recoveryApi.VerificationCodes));
        Assert.Equal("""{"status":"link_sent_to_registered_inbox"}""", link);
        Assert.Equal(RecoveryStatus.LinkIssued, context.RecoveryStatus);
    }

    [Fact]
    public async Task RejectsNonStringVerificationCodeWithoutSubmittingIt()
    {
        var context = CreateContext();
        context.RecoveryId = "recovery-1";
        context.RecoveryStatus = RecoveryStatus.InProgress;
        var recoveryApi = new FakeRecoveryApi();
        var dispatcher = new VoiceToolDispatcher(
            CreateStore(context),
            recoveryApi,
            new FakeTicketApi());

        var result = await dispatcher.DispatchAsync(
            context.CallContextId,
            "submit_verification_code",
            """{"code":123456}""",
            "invalid-code-attempt",
            CancellationToken.None);

        Assert.Contains("\"status\":\"invalid_arguments\"", result);
        Assert.Empty(recoveryApi.VerificationKeys);
    }

    [Fact]
    public async Task MapsProviderTimeoutToSafeUnavailableResult()
    {
        var context = CreateContext();
        var dispatcher = new VoiceToolDispatcher(
            CreateStore(context),
            new FakeRecoveryApi { BeginRecoveryException = new OperationCanceledException() },
            new FakeTicketApi());

        var result = await dispatcher.DispatchAsync(
            context.CallContextId,
            "begin_recovery",
            """{"username":"synthetic-user"}""",
            "timeout-attempt",
            CancellationToken.None);

        Assert.Equal("""{"status":"dependency_unavailable"}""", result);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnconfiguredRecoveryOrTicketServiceReturnsUnavailableAndContinuesVoice(bool recoveryMissing)
    {
        var context = CreateContext();
        var transport = new FakeVoiceLiveTransport(
            new VoiceLiveFunctionCallDone("begin-invocation", "begin_recovery", """{"username":"synthetic-user"}"""),
            new VoiceLiveResponseDone());
        IRecoveryApi recovery = recoveryMissing ? new UnconfiguredRecoveryApi() : new FakeRecoveryApi();
        ITicketApi ticket = recoveryMissing ? new FakeTicketApi() : new UnconfiguredTicketApi();
        var dispatcher = new VoiceToolDispatcher(CreateStore(context), recovery, ticket);
        await using var session = new VoiceLiveCallSession(transport, dispatcher, context.CallContextId);

        await session.RunAsync((_, _) => ValueTask.CompletedTask, _ => ValueTask.CompletedTask, CancellationToken.None);

        Assert.Equal("""{"status":"dependency_unavailable"}""", transport.FunctionOutput);
        Assert.Equal("begin-invocation", transport.FunctionCallId);
        Assert.Equal(1, transport.ResponseCount);
    }

    [Fact]
    public async Task VoiceLiveWaitsForResponseCompletionBeforeContinuingAfterTool()
    {
        var context = CreateContext();
        var transport = new FakeVoiceLiveTransport(new VoiceLiveFunctionCallDone(
            "begin-invocation", "begin_recovery", """{"username":"synthetic-user"}"""));
        var dispatcher = new VoiceToolDispatcher(CreateStore(context), new UnconfiguredRecoveryApi(), new UnconfiguredTicketApi());
        await using var session = new VoiceLiveCallSession(transport, dispatcher, context.CallContextId);

        await session.RunAsync((_, _) => ValueTask.CompletedTask, _ => ValueTask.CompletedTask, CancellationToken.None);

        Assert.Equal("""{"status":"dependency_unavailable"}""", transport.FunctionOutput);
        Assert.Equal(0, transport.ResponseCount);
    }

    [Fact]
    public async Task ResetLinkToolDoesNotExposeAUrlOrToken()
    {
        var context = CreateContext();
        context.RecoveryId = "recovery-1";
        context.RecoveryStatus = RecoveryStatus.Verified;
        var dispatcher = new VoiceToolDispatcher(
            CreateStore(context),
            new FakeRecoveryApi(),
            new FakeTicketApi());

        var result = await dispatcher.DispatchAsync(
            context.CallContextId,
            "send_reset_link",
            "{}",
            "send-link-invocation",
            CancellationToken.None);

        Assert.Equal("""{"status":"link_sent_to_registered_inbox"}""", result);
        Assert.DoesNotContain("http", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ResetLinkFailureDoesNotAdvanceStateAndRetryReusesOperationId()
    {
        var context = CreateContext();
        context.RecoveryId = "recovery-1";
        context.RecoveryStatus = RecoveryStatus.Verified;
        var recoveryApi = new FakeRecoveryApi
        {
            LinkResponse = new ResetLinkResponse("dependency_unavailable", DateTimeOffset.UtcNow.AddMinutes(10))
        };
        var dispatcher = new VoiceToolDispatcher(CreateStore(context), recoveryApi, new FakeTicketApi());

        var failed = await dispatcher.DispatchAsync(context.CallContextId, "send_reset_link", "{}", "call-a", CancellationToken.None);
        var firstOperationId = recoveryApi.ResetLinkOperationIds.Single();
        Assert.Contains("dependency_unavailable", failed);
        Assert.Equal(RecoveryStatus.Verified, context.RecoveryStatus);

        recoveryApi.LinkResponse = new ResetLinkResponse("link_issued", DateTimeOffset.UtcNow.AddMinutes(10));
        var sent = await dispatcher.DispatchAsync(context.CallContextId, "send_reset_link", "{}", "call-b", CancellationToken.None);

        Assert.Contains("link_sent_to_registered_inbox", sent);
        Assert.Equal(RecoveryStatus.LinkIssued, context.RecoveryStatus);
        Assert.Equal(new[] { firstOperationId, firstOperationId }, recoveryApi.ResetLinkOperationIds);
    }

    [Fact]
    public async Task HumanRequestWithoutTicketDoesNotClaimEscalation()
    {
        var context = CreateContext();
        var ticketApi = new FakeTicketApi();
        var dispatcher = new VoiceToolDispatcher(CreateStore(context), new FakeRecoveryApi(), ticketApi);

        var result = await dispatcher.DispatchAsync(context.CallContextId, "request_human_assistance", "{}", "call-a", CancellationToken.None);

        Assert.Contains("not_ready", result);
        Assert.False(context.CancellationRequested);
        Assert.Empty(ticketApi.OutcomeUpdates);
    }

    [Fact]
    public async Task BeginRecoveryDoesNotAcceptNonOpenTicket()
    {
        var context = CreateContext();
        var ticketApi = new FakeTicketApi { CreateOutcome = "resolved" };
        var dispatcher = new VoiceToolDispatcher(
            CreateStore(context),
            new FakeRecoveryApi(),
            ticketApi);

        var result = await dispatcher.DispatchAsync(
            context.CallContextId,
            "begin_recovery",
            """{"username":"synthetic-user"}""",
            "call-a",
            CancellationToken.None);

        Assert.Contains("dependency_unavailable", result);
        Assert.False(string.IsNullOrEmpty(context.RecoveryId));
        Assert.Null(context.TicketId);
    }

    [Fact]
    public async Task ResetCompletionRequiresMatchingRecoveryAndAuthoritativeUnlock()
    {
        var context = CreateContext();
        context.RecoveryId = "recovery-1";
        context.TicketId = "ticket-1";
        var recoveryApi = new FakeRecoveryApi
        {
            RecoveryResponse = new RecoveryStatusResponse(
                "recovery-1", "reset_pending", DateTimeOffset.UtcNow.AddMinutes(2), 1, null,
                "operation-1", null, null),
            ResetOperationResponse = new ResetOperationResponse(
                "operation-1", "another-recovery", "succeeded", "receipt-1", "unlocked", null)
        };
        var ticketApi = new FakeTicketApi();
        var dispatcher = new VoiceToolDispatcher(CreateStore(context), recoveryApi, ticketApi);

        var result = await dispatcher.DispatchAsync(context.CallContextId, "check_recovery_status", "{}", "call-a", CancellationToken.None);

        Assert.Contains("completion_unknown", result);
        Assert.Empty(ticketApi.OutcomeUpdates);
    }

    [Fact]
    public async Task MatchingSuccessfulResetResolvesTicketWithIssuerReceipt()
    {
        var context = CreateContext();
        context.RecoveryId = "recovery-1";
        context.TicketId = "ticket-1";
        var recoveryApi = new FakeRecoveryApi
        {
            RecoveryResponse = new RecoveryStatusResponse(
                "recovery-1", "reset_pending", DateTimeOffset.UtcNow.AddMinutes(2), 1, null,
                "operation-1", null, null),
            ResetOperationResponse = new ResetOperationResponse(
                "operation-1", "recovery-1", "succeeded", "receipt-1", "not_required", null)
        };
        var ticketApi = new FakeTicketApi();
        var dispatcher = new VoiceToolDispatcher(CreateStore(context), recoveryApi, ticketApi);

        var result = await dispatcher.DispatchAsync(context.CallContextId, "check_recovery_status", "{}", "call-a", CancellationToken.None);

        Assert.Contains("completed", result);
        var update = Assert.Single(ticketApi.OutcomeUpdates);
        Assert.Equal("resolved", update.Outcome);
        Assert.Equal("receipt-1", update.ResetReceipt);
        Assert.Equal("reset_completed", update.ReasonCode);
    }

    [Fact]
    public async Task MissingOperationDuringStatusCheckRemainsCompletionUnknown()
    {
        var context = CreateContext();
        context.RecoveryId = "recovery-1";
        var recoveryApi = new FakeRecoveryApi
        {
            RecoveryResponse = new RecoveryStatusResponse(
                "recovery-1", "reset_pending", DateTimeOffset.UtcNow.AddMinutes(2), 1, null,
                "operation-1", null, null),
            GetOperationException = new HttpRequestException(
                "Not found",
                null,
                HttpStatusCode.NotFound)
        };
        var dispatcher = new VoiceToolDispatcher(CreateStore(context), recoveryApi, new FakeTicketApi());

        var result = await dispatcher.DispatchAsync(
            context.CallContextId,
            "check_recovery_status",
            "{}",
            "call-a",
            CancellationToken.None);

        Assert.Contains("completion_unknown", result);
    }

    private static CallContext CreateContext()
    {
        var context = new CallContext
        {
            CallContextId = Guid.NewGuid().ToString("N")
        };
        return context;
    }

    private static InMemoryCallContextStore CreateStore(CallContext context)
    {
        var store = new InMemoryCallContextStore();
        store.Add(context);
        return store;
    }

    private sealed class FakeRecoveryApi : IRecoveryApi
    {
        public VerifyCodeResponse VerifyResponse { get; set; } = new("verified", 1);
        public Queue<VerifyCodeResponse> VerificationResponses { get; } = new();
        public Exception? BeginRecoveryException { get; set; }
        public ResetLinkResponse LinkResponse { get; set; } =
            new("link_issued", DateTimeOffset.UtcNow.AddMinutes(10));
        public RecoveryStatusResponse RecoveryResponse { get; set; } =
            new("recovery-1", "verified", DateTimeOffset.UtcNow.AddMinutes(2), 1, null, null, null, null);
        public ResetOperationResponse ResetOperationResponse { get; set; } =
            new("operation-1", "recovery-1", "pending", null, null, null);
        public Exception? GetOperationException { get; set; }
        public List<string> VerificationKeys { get; } = new();
        public List<string> VerificationCodes { get; } = new();
        public List<string> ResetLinkOperationIds { get; } = new();

        public Task<RecoveryReference> BeginRecoveryAsync(BeginRecoveryRequest request, CancellationToken cancellationToken)
            => BeginRecoveryException is null
                ? Task.FromResult(new RecoveryReference(
                    "recovery-1", "awaiting_verification", DateTimeOffset.UtcNow.AddMinutes(2), 2))
                : Task.FromException<RecoveryReference>(BeginRecoveryException);
        public Task<VerifyCodeResponse> VerifyCodeAsync(string recoveryId, VerifyCodeRequest request, string idempotencyKey, CancellationToken cancellationToken)
        {
            VerificationKeys.Add(idempotencyKey);
            VerificationCodes.Add(request.Code);
            return Task.FromResult(
                VerificationResponses.Count > 0
                    ? VerificationResponses.Dequeue()
                    : VerifyResponse);
        }
        public Task<ResetLinkResponse> RequestResetLinkAsync(string recoveryId, ResetLinkRequest request, CancellationToken cancellationToken)
        {
            ResetLinkOperationIds.Add(request.OperationId);
            return Task.FromResult(LinkResponse);
        }
        public Task<RecoveryStatusResponse> GetRecoveryAsync(string recoveryId, CancellationToken cancellationToken)
            => Task.FromResult(RecoveryResponse);
        public Task<ResetOperationResponse> GetResetOperationAsync(string operationId, CancellationToken cancellationToken)
            => GetOperationException is null
                ? Task.FromResult(ResetOperationResponse)
                : Task.FromException<ResetOperationResponse>(GetOperationException);
    }

    private sealed class FakeTicketApi : ITicketApi
    {
        public List<TicketOutcomeRequest> OutcomeUpdates { get; } = new();
        public string CreateOutcome { get; set; } = "open";

        public Task<TicketResponse> CreateAsync(TicketRequest request, CancellationToken cancellationToken)
            => Task.FromResult(new TicketResponse("ticket-1", request.RecoveryId, CreateOutcome));
        public Task<TicketOutcomeResponse> UpdateOutcomeAsync(
            string ticketId,
            TicketOutcomeRequest request,
            CancellationToken cancellationToken)
        {
            OutcomeUpdates.Add(request);
            return Task.FromResult(new TicketOutcomeResponse(
                ticketId,
                "recovery-1",
                request.Outcome,
                request.ResetReceipt,
                request.ReasonCode));
        }
    }

    private sealed class FakeVoiceLiveTransport(params VoiceLiveUpdate[] updates) : IVoiceLiveTransport
    {
        private readonly VoiceLiveUpdate[] _updates = updates;

        public byte[] AppendedAudio { get; private set; } = Array.Empty<byte>();
        public string? FunctionCallId { get; private set; }
        public string FunctionOutput { get; private set; } = string.Empty;
        public int ResponseCount { get; private set; }

        public async IAsyncEnumerable<VoiceLiveUpdate> GetUpdatesAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            foreach (var update in _updates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return update;
                await Task.Yield();
            }
        }

        public Task AppendAudioAsync(byte[] audio, CancellationToken cancellationToken)
        {
            AppendedAudio = audio;
            return Task.CompletedTask;
        }

        public Task AddFunctionOutputAsync(string callId, string outputJson, CancellationToken cancellationToken)
        {
            FunctionCallId = callId;
            FunctionOutput = outputJson;
            return Task.CompletedTask;
        }

        public Task StartResponseAsync(CancellationToken cancellationToken)
        {
            ResponseCount++;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
