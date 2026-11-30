using System.Text.Json;
using VoicePasswordReset.Agent.Sessions;
using VoicePasswordReset.Agent.Tools;
using VoicePasswordReset.Integrations.Abstractions.Recovery;
using VoicePasswordReset.Integrations.Abstractions.Ticketing;

namespace VoicePasswordReset.Agent.Tests;

public sealed class DurableCallContextStoreTests
{
    [Fact]
    public void PersistsOpaqueRecoveryState()
    {
        var directory = CreateTestDirectory();
        try
        {
            var filePath = Path.Combine(directory, "call-state.json");
            var store = new FileCallContextStore(filePath);
            var context = CreateContext("call-1");
            store.Add(context);
            store.Update(context.CallContextId, current =>
            {
                current.RecoveryId = "recovery-1";
                current.TicketId = "ticket-1";
                current.RecoveryStatus = RecoveryStatus.ResetPending;
                current.VerificationIdempotencyKeys.Add("verification-invocation", "verification-key");
                current.OperationIds.Add("reset-operation", "operation-id");
                return true;
            });

            var restartedStore = new FileCallContextStore(filePath);
            Assert.True(restartedStore.TryGetByCallContextId(context.CallContextId, out var recovered));
            Assert.Equal(CallLifecycleStatus.Terminal, recovered?.LifecycleStatus);
            Assert.Equal(RecoveryStatus.ResetPending, recovered?.RecoveryStatus);
            Assert.Equal("recovery-1", recovered?.RecoveryId);
            Assert.Equal("verification-key", recovered?.VerificationIdempotencyKeys["verification-invocation"]);
            var persistedJson = File.ReadAllText(filePath);
            Assert.DoesNotContain("123456", persistedJson, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void LoadsLegacyPhoneSnapshotAndPreservesRecoveryOperationsAfterRewrite()
    {
        var directory = CreateTestDirectory();
        try
        {
            var filePath = Path.Combine(directory, "call-state.json");
            var now = DateTimeOffset.UtcNow;
            var legacy = new
            {
                SchemaVersion = 1,
                Calls = new[]
                {
                    new
                    {
                        CallContextId = "legacy-call",
                        AcsCallId = "old-call",
                        AcsCallConnectionId = "old-connection",
                        MediaRouteTokenHash = new string('a', 64),
                        RecoveryId = "recovery-1",
                        TicketId = "ticket-1",
                        BeginRequestId = "begin-1",
                        ResetLinkOperationId = "link-operation-1",
                        LastResetOperationId = "reset-operation-1",
                        VerificationIdempotencyKeys = new Dictionary<string, string> { ["verification"] = "key" },
                        OperationIds = new Dictionary<string, string> { ["reset"] = "operation" },
                        RecoveryStatus = RecoveryStatus.LinkRequested,
                        LifecycleStatus = CallLifecycleStatus.Active,
                        CreatedAtUtc = now,
                        LastUpdatedAtUtc = now
                    }
                }
            };
            File.WriteAllText(filePath, JsonSerializer.Serialize(legacy));

            var store = new FileCallContextStore(filePath);
            Assert.True(store.TryGetByCallContextId("legacy-call", out var context));
            Assert.Equal(CallLifecycleStatus.Terminal, context?.LifecycleStatus);
            Assert.Equal(RecoveryStatus.LinkRequested, context?.RecoveryStatus);
            Assert.Equal("recovery-1", context?.RecoveryId);
            Assert.Equal("ticket-1", context?.TicketId);
            Assert.Equal("begin-1", context?.BeginRequestId);
            Assert.Equal("link-operation-1", context?.ResetLinkOperationId);
            Assert.Equal("reset-operation-1", context?.LastResetOperationId);
            Assert.Equal("key", context?.VerificationIdempotencyKeys["verification"]);
            Assert.Equal("operation", context?.OperationIds["reset"]);

            var restarted = new FileCallContextStore(filePath);
            Assert.True(restarted.TryGetByCallContextId("legacy-call", out var reloaded));
            Assert.Equal("link-operation-1", reloaded?.ResetLinkOperationId);
            Assert.Equal("operation", reloaded?.OperationIds["reset"]);
            Assert.DoesNotContain("MediaRouteTokenHash", File.ReadAllText(filePath), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ExpiresStaleTerminalCallsButRetainsUnresolvedOperations()
    {
        var directory = CreateTestDirectory();
        try
        {
            var filePath = Path.Combine(directory, "call-state.json");
            var store = new FileCallContextStore(filePath, TimeSpan.FromDays(1));
            var staleCall = CreateContext("stale-call");
            staleCall = CopyWithCreatedAt(staleCall, DateTimeOffset.UtcNow.AddDays(-2));
            store.Add(staleCall);

            var pendingCall = CopyWithCreatedAt(
                CreateContext("pending-call"),
                DateTimeOffset.UtcNow.AddDays(-2));
            pendingCall.RecoveryId = "recovery-pending";
            pendingCall.RecoveryStatus = RecoveryStatus.ResetPending;
            store.Add(pendingCall);

            var linkCall = CopyWithCreatedAt(
                CreateContext("link-call"),
                DateTimeOffset.UtcNow.AddDays(-2));
            linkCall.RecoveryId = Guid.NewGuid().ToString();
            linkCall.ResetLinkOperationId = Guid.NewGuid().ToString();
            linkCall.RecoveryStatus = RecoveryStatus.LinkRequested;
            store.Add(linkCall);

            var uncertainCall = CopyWithCreatedAt(
                CreateContext("uncertain-call"),
                DateTimeOffset.UtcNow.AddDays(-2));
            uncertainCall.RecoveryId = Guid.NewGuid().ToString();
            uncertainCall.ResetLinkOperationId = Guid.NewGuid().ToString();
            uncertainCall.RecoveryStatus = RecoveryStatus.Verified;
            store.Add(uncertainCall);

            var restartedStore = new FileCallContextStore(filePath, TimeSpan.FromDays(1));

            Assert.False(restartedStore.TryGetByCallContextId("stale-call", out _));
            Assert.True(restartedStore.TryGetByCallContextId("pending-call", out var pending));
            Assert.Equal(CallLifecycleStatus.Terminal, pending?.LifecycleStatus);
            Assert.Equal(RecoveryStatus.ResetPending, pending?.RecoveryStatus);
            Assert.True(restartedStore.TryGetByCallContextId("link-call", out var link));
            Assert.Equal(linkCall.ResetLinkOperationId, link?.ResetLinkOperationId);
            Assert.True(restartedStore.TryGetByCallContextId("uncertain-call", out var uncertain));
            Assert.Equal(uncertainCall.ResetLinkOperationId, uncertain?.ResetLinkOperationId);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ReconcilesAcceptedResetAfterRestartOnlyWithAuthoritativeCompletion()
    {
        var directory = CreateTestDirectory();
        try
        {
            var filePath = Path.Combine(directory, "call-state.json");
            var initialStore = new FileCallContextStore(filePath);
            var context = CreateContext("call-reset");
            context.RecoveryId = "recovery-1";
            context.TicketId = "ticket-1";
            context.RecoveryStatus = RecoveryStatus.ResetPending;
            context.LastResetOperationId = "reset-operation-1";
            initialStore.Add(context);

            var restartedStore = new FileCallContextStore(filePath);
            var recoveryApi = new FakeRecoveryApi
            {
                Recovery = new RecoveryStatusResponse(
                    "recovery-1",
                    "reset_pending",
                    DateTimeOffset.UtcNow.AddMinutes(2),
                    0,
                    null,
                    "reset-operation-1",
                    null,
                    null),
                Operation = new ResetOperationResponse(
                    "reset-operation-1",
                    "recovery-1",
                    "succeeded",
                    "authoritative-receipt",
                    "unlocked",
                    null)
            };
            var ticketApi = new FakeTicketApi();
            var dispatcher = new VoiceToolDispatcher(restartedStore, recoveryApi, ticketApi);

            await dispatcher.ReconcilePendingOperationsAsync(CancellationToken.None);

            Assert.True(restartedStore.TryGetByCallContextId(context.CallContextId, out var reconciled));
            Assert.Equal(RecoveryStatus.Completed, reconciled?.RecoveryStatus);
            Assert.Equal("resolved", Assert.Single(ticketApi.Updates).Outcome);
            Assert.Equal("authoritative-receipt", ticketApi.Updates[0].ResetReceipt);

            var incompleteStore = new FileCallContextStore(Path.Combine(directory, "incomplete.json"));
            var incompleteCall = CreateContext("call-incomplete");
            incompleteCall.RecoveryId = "recovery-2";
            incompleteCall.TicketId = "ticket-2";
            incompleteCall.RecoveryStatus = RecoveryStatus.ResetPending;
            incompleteStore.Add(incompleteCall);

            var incompleteRecoveryApi = new FakeRecoveryApi
            {
                Recovery = new RecoveryStatusResponse(
                    "recovery-2",
                    "reset_pending",
                    DateTimeOffset.UtcNow.AddMinutes(2),
                    0,
                    null,
                    "reset-operation-2",
                    null,
                    null),
                Operation = new ResetOperationResponse(
                    "reset-operation-2",
                    "recovery-2",
                    "succeeded",
                    null,
                    "unlocked",
                    null)
            };
            var incompleteTicketApi = new FakeTicketApi();
            await new VoiceToolDispatcher(incompleteStore, incompleteRecoveryApi, incompleteTicketApi)
                .ReconcilePendingOperationsAsync(CancellationToken.None);

            Assert.True(incompleteStore.TryGetByCallContextId(incompleteCall.CallContextId, out var unresolved));
            Assert.Equal(RecoveryStatus.ResetPending, unresolved?.RecoveryStatus);
            Assert.Empty(incompleteTicketApi.Updates);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static CallContext CreateContext(string callContextId) =>
        new()
        {
            CallContextId = callContextId
        };

    private static CallContext CopyWithCreatedAt(CallContext context, DateTimeOffset createdAtUtc) =>
        new()
        {
            CallContextId = context.CallContextId,
            RecoveryStatus = context.RecoveryStatus,
            LifecycleStatus = context.LifecycleStatus,
            RecoveryId = context.RecoveryId,
            CreatedAtUtc = createdAtUtc,
            LastUpdatedAtUtc = createdAtUtc
        };

    private static string CreateTestDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"vpr-call-state-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private sealed class FakeRecoveryApi : IRecoveryApi
    {
        public RecoveryStatusResponse Recovery { get; set; } =
            new("recovery-1", "reset_pending", DateTimeOffset.UtcNow, 0, null, null, null, null);
        public ResetOperationResponse Operation { get; set; } =
            new("reset-operation-1", "recovery-1", "pending", null, null, null);

        public Task<RecoveryReference> BeginRecoveryAsync(
            BeginRecoveryRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new RecoveryReference(
                "recovery-1", "awaiting_verification", DateTimeOffset.UtcNow.AddMinutes(2), 2));

        public Task<VerifyCodeResponse> VerifyCodeAsync(
            string recoveryId,
            VerifyCodeRequest request,
            string idempotencyKey,
            CancellationToken cancellationToken) =>
            Task.FromResult(new VerifyCodeResponse("verified", 1));

        public Task<ResetLinkResponse> RequestResetLinkAsync(
            string recoveryId,
            ResetLinkRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new ResetLinkResponse("link_issued", DateTimeOffset.UtcNow.AddMinutes(2)));

        public Task<RecoveryStatusResponse> GetRecoveryAsync(
            string recoveryId,
            CancellationToken cancellationToken) =>
            Task.FromResult(Recovery);

        public Task<ResetOperationResponse> GetResetOperationAsync(
            string operationId,
            CancellationToken cancellationToken) =>
            Task.FromResult(Operation);
    }

    private sealed class FakeTicketApi : ITicketApi
    {
        public List<TicketOutcomeRequest> Updates { get; } = new();

        public Task<TicketResponse> CreateAsync(TicketRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new TicketResponse("ticket-1", request.RecoveryId, "open"));

        public Task<TicketOutcomeResponse> UpdateOutcomeAsync(
            string ticketId,
            TicketOutcomeRequest request,
            CancellationToken cancellationToken)
        {
            Updates.Add(request);
            return Task.FromResult(new TicketOutcomeResponse(
                ticketId,
                "recovery-1",
                request.Outcome,
                request.ResetReceipt,
                request.ReasonCode));
        }
    }
}
