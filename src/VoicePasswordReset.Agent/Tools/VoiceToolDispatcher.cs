using System.Text.Json;
using System.Net;
using VoicePasswordReset.Agent.Sessions;
using VoicePasswordReset.Integrations.Abstractions;
using VoicePasswordReset.Integrations.Abstractions.Recovery;
using VoicePasswordReset.Integrations.Abstractions.Ticketing;

namespace VoicePasswordReset.Agent.Tools;

public sealed class VoiceToolDispatcher
{
    private static readonly HashSet<string> AllowedTools = new(StringComparer.Ordinal)
    {
        "begin_recovery",
        "submit_verification_code",
        "send_reset_link",
        "check_recovery_status",
        "request_human_assistance"
    };

    private readonly ICallContextStore _callContexts;
    private readonly IRecoveryApi _recoveryApi;
    private readonly ITicketApi _ticketApi;
    private readonly ISyntheticRecoveryApi? _syntheticApi;

    public VoiceToolDispatcher(ICallContextStore callContexts, IRecoveryApi recoveryApi, ITicketApi ticketApi,
        ISyntheticRecoveryApi? syntheticApi = null)
    {
        _callContexts = callContexts;
        _recoveryApi = recoveryApi;
        _ticketApi = ticketApi;
        _syntheticApi = syntheticApi;
    }

    public bool IsSyntheticProvider => _syntheticApi is not null;

    public async Task<string> DispatchAsync(
        string callContextId,
        string toolName,
        string argumentsJson,
        string invocationId,
        CancellationToken cancellationToken)
    {
        if (!AllowedTools.Contains(toolName))
            return """{"status":"unsupported"}""";

        if (!_callContexts.TryGetByCallContextId(callContextId, out var context) ||
            context is null ||
            context.LifecycleStatus != CallLifecycleStatus.Active ||
            context.CancellationRequested)
            return """{"status":"call_inactive"}""";

        if (string.IsNullOrWhiteSpace(invocationId))
            return """{"status":"invalid_arguments"}""";

        try
        {
            using var document = JsonDocument.Parse(argumentsJson);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return """{"status":"invalid_arguments"}""";
            if (toolName is "send_reset_link" or "check_recovery_status" or "request_human_assistance" &&
                root.EnumerateObject().Any())
                return """{"status":"invalid_arguments"}""";

            if (IsSyntheticProvider)
                return toolName switch
                {
                    "begin_recovery" => await BeginSyntheticRecoveryAsync(context, root, cancellationToken),
                    "submit_verification_code" => await VerifySyntheticAsync(context, root, invocationId, cancellationToken),
                    "send_reset_link" => await RequestSyntheticLinkAsync(context, cancellationToken),
                    "check_recovery_status" => await CheckSyntheticStatusAsync(context, cancellationToken),
                    "request_human_assistance" => await EscalateSyntheticAsync(context, "CallerRequestedHuman", true, cancellationToken),
                    _ => """{"status":"unsupported"}"""
                };

            return toolName switch
            {
                "begin_recovery" => await BeginRecoveryAsync(context, root, cancellationToken),
                "submit_verification_code" => await SubmitCodeAsync(context, root, invocationId, cancellationToken),
                "send_reset_link" => await SendResetLinkAsync(context, cancellationToken),
                "check_recovery_status" => await CheckStatusAsync(context, cancellationToken),
                "request_human_assistance" => await RequestHumanAsync(context, cancellationToken),
                _ => """{"status":"unsupported"}"""
            };
        }
        catch (JsonException)
        {
            return """{"status":"invalid_arguments"}""";
        }
        catch (HttpRequestException exception) when (
            toolName == "check_recovery_status" &&
            exception.StatusCode == HttpStatusCode.NotFound)
        {
            return """{"status":"completion_unknown"}""";
        }
        catch (HttpRequestException)
        {
            return """{"status":"dependency_unavailable"}""";
        }
        catch (AssessmentServiceNotConfiguredException)
        {
            return """{"status":"dependency_unavailable"}""";
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return """{"status":"dependency_unavailable"}""";
        }
    }

    private async Task<string> BeginSyntheticRecoveryAsync(
        CallContext context, JsonElement root, CancellationToken cancellationToken)
    {
        if (!TryExactString(root, "username", out var accountId) || string.IsNullOrWhiteSpace(accountId))
            return """{"status":"invalid_arguments"}""";

        var claim = _callContexts.Update(context.CallContextId, current =>
        {
            if (current.LifecycleStatus != CallLifecycleStatus.Active || current.CancellationRequested)
                return "inactive";
            if (!string.IsNullOrEmpty(current.RecoveryId))
                return "accepted";
            if (current.BeginRequestId is not null)
                return "unknown";
            current.BeginRequestId = Guid.NewGuid().ToString("N");
            return "start";
        });
        if (claim == "accepted")
            return """{"status":"accepted"}""";
        if (claim == "inactive")
            return """{"status":"call_inactive"}""";
        if (claim != "start")
            return """{"status":"dependency_unavailable"}""";

        var sessionId = await _syntheticApi!.StartAsync(accountId, cancellationToken);
        _callContexts.Update(context.CallContextId, current =>
        {
            current.RecoveryId = sessionId.ToString("D");
            current.RecoveryStatus = RecoveryStatus.InProgress;
            return true;
        });
        return """{"status":"accepted"}""";
    }

    private async Task<string> VerifySyntheticAsync(
        CallContext context, JsonElement root, string invocationId, CancellationToken cancellationToken)
    {
        if (!TryExactString(root, "code", out var code) || code.Length != 6 || !code.All(char.IsDigit))
            return """{"status":"invalid_arguments"}""";
        if (!Guid.TryParse(context.RecoveryId, out var sessionId) || sessionId == Guid.Empty)
            return """{"status":"not_ready"}""";

        var key = $"synthetic:verify:{invocationId}";
        var claim = _callContexts.Update(context.CallContextId, current =>
        {
            if (current.OperationIds.TryGetValue(key, out var previous))
                return previous == "exhausted"
                    ? current.TicketId is null ? "exhausted_unconfirmed" : "exhausted_recorded"
                    : previous;
            if (current.RecoveryStatus != RecoveryStatus.InProgress)
                return "not_ready";
            if (current.OperationIds.Any(entry =>
                entry.Key.StartsWith("synthetic:verify:", StringComparison.Ordinal) && entry.Value == "pending"))
                return "pending";
            current.OperationIds.Add(key, "pending");
            return "start";
        });
        if (claim != "start")
            return claim switch
            {
                "verified" => """{"status":"verified"}""",
                "incorrect" => """{"status":"incorrect"}""",
                "expired" => """{"status":"expired"}""",
                "verification_unavailable" => """{"status":"verification_unavailable"}""",
                "exhausted_recorded" => """{"status":"exhausted","escalation":"recorded"}""",
                "exhausted_unconfirmed" => """{"status":"exhausted","escalation":"unconfirmed"}""",
                "not_ready" => """{"status":"not_ready"}""",
                _ => """{"status":"dependency_unavailable"}"""
            };

        var result = await _syntheticApi!.VerifyAsync(sessionId, code, cancellationToken);
        var status = result switch
        {
            SyntheticVerificationResult.Verified => "verified",
            SyntheticVerificationResult.Incorrect => "incorrect",
            SyntheticVerificationResult.Expired => "expired",
            SyntheticVerificationResult.Exhausted => "exhausted",
            SyntheticVerificationResult.Unavailable => "verification_unavailable",
            _ => throw new InvalidOperationException("The synthetic verification result is invalid.")
        };
        _callContexts.Update(context.CallContextId, current =>
        {
            current.OperationIds[key] = status;
            if (result == SyntheticVerificationResult.Verified)
                current.RecoveryStatus = RecoveryStatus.Verified;
            else if (result == SyntheticVerificationResult.Expired)
                current.RecoveryStatus = RecoveryStatus.Expired;
            else if (result == SyntheticVerificationResult.Exhausted)
                current.RecoveryStatus = RecoveryStatus.Exhausted;
            else if (result == SyntheticVerificationResult.Unavailable)
                current.RecoveryStatus = RecoveryStatus.DependencyUnavailable;
            return true;
        });
        if (result == SyntheticVerificationResult.Exhausted)
        {
            try
            {
                var escalation = await EscalateSyntheticAsync(context, "VerificationExhausted", false, cancellationToken);
                return escalation == """{"status":"escalation_recorded"}"""
                    ? """{"status":"exhausted","escalation":"recorded"}"""
                    : """{"status":"exhausted","escalation":"unconfirmed"}""";
            }
            catch (HttpRequestException)
            {
                return """{"status":"exhausted","escalation":"unconfirmed"}""";
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return """{"status":"exhausted","escalation":"unconfirmed"}""";
            }
        }
        return JsonSerializer.Serialize(new { status });
    }

    private async Task<string> RequestSyntheticLinkAsync(CallContext context, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(context.RecoveryId, out var sessionId) || sessionId == Guid.Empty)
            return """{"status":"not_ready"}""";
        var claim = _callContexts.Update(context.CallContextId, current =>
        {
            if (current.RecoveryStatus == RecoveryStatus.LinkRequested)
                return "accepted";
            if (current.RecoveryStatus != RecoveryStatus.Verified)
                return "not_ready";
            if (current.ResetLinkOperationId is not null)
                return "pending";
            current.ResetLinkOperationId = Guid.NewGuid().ToString("D");
            return "start";
        });
        if (claim == "accepted")
            return """{"status":"link_requested"}""";
        if (claim == "not_ready")
            return """{"status":"not_ready"}""";
        if (claim != "start" || !Guid.TryParse(context.ResetLinkOperationId, out var operationId))
            return """{"status":"dependency_unavailable"}""";

        await _syntheticApi!.RequestResetLinkAsync(sessionId, operationId, cancellationToken);
        _callContexts.Update(context.CallContextId, current =>
        {
            current.RecoveryStatus = RecoveryStatus.LinkRequested;
            return true;
        });
        return """{"status":"link_requested"}""";
    }

    private async Task<string> CheckSyntheticStatusAsync(CallContext context, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(context.RecoveryId, out var sessionId) || sessionId == Guid.Empty)
            return """{"status":"not_ready"}""";
        if (context.RecoveryStatus == RecoveryStatus.Completed)
            return """{"status":"completed"}""";
        if (context.RecoveryStatus != RecoveryStatus.LinkRequested &&
            !(context.RecoveryStatus == RecoveryStatus.Verified && context.ResetLinkOperationId is not null))
            return """{"status":"not_ready"}""";

        var status = await _syntheticApi!.GetStatusAsync(sessionId, cancellationToken);
        if (status == SyntheticRecoveryStatus.NotConfirmed)
            return """{"status":"completion_unknown"}""";
        if (status != SyntheticRecoveryStatus.Confirmed)
            throw new InvalidOperationException("The synthetic recovery status is invalid.");

        return _callContexts.Update(context.CallContextId, current =>
        {
            if (current.LifecycleStatus != CallLifecycleStatus.Active || current.CancellationRequested)
                return """{"status":"call_inactive"}""";
            current.RecoveryStatus = RecoveryStatus.Completed;
            return """{"status":"completed"}""";
        });
    }

    private async Task<string> EscalateSyntheticAsync(
        CallContext context, string reason, bool cancelOnSuccess, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(context.RecoveryId, out var sessionId) || sessionId == Guid.Empty)
            return """{"status":"not_ready"}""";
        var claim = _callContexts.Update(context.CallContextId, current =>
        {
            if (current.LifecycleStatus != CallLifecycleStatus.Active || current.CancellationRequested)
                return "inactive";
            if (current.TicketId is not null)
            {
                if (cancelOnSuccess)
                    current.CancellationRequested = true;
                return "accepted";
            }
            if (current.OperationIds.ContainsKey("synthetic:escalation"))
                return "pending";
            current.OperationIds.Add("synthetic:escalation", "pending");
            return "start";
        });
        if (claim == "accepted")
            return """{"status":"escalation_recorded"}""";
        if (claim == "inactive")
            return """{"status":"call_inactive"}""";
        if (claim != "start")
            return """{"status":"dependency_unavailable"}""";

        var ticketId = await _syntheticApi!.EscalateAsync(sessionId, reason, cancellationToken);
        _callContexts.Update(context.CallContextId, current =>
        {
            current.TicketId = ticketId.ToString("D");
            current.OperationIds["synthetic:escalation"] = "accepted";
            if (cancelOnSuccess)
                current.CancellationRequested = true;
            return true;
        });
        return """{"status":"escalation_recorded"}""";
    }

    private static bool TryExactString(JsonElement root, string field, out string value)
    {
        value = string.Empty;
        var count = root.EnumerateObject().Count();
        if (count != 1 ||
            !root.TryGetProperty(field, out var element) ||
            element.ValueKind != JsonValueKind.String)
            return false;

        value = element.GetString() ?? string.Empty;
        return value.Length > 0;
    }

    private async Task<string> BeginRecoveryAsync(
        CallContext context,
        JsonElement root,
        CancellationToken cancellationToken)
    {
        if (!TryExactString(root, "username", out var username))
            return """{"status":"invalid_arguments"}""";

        if (string.IsNullOrEmpty(context.RecoveryId))
        {
            var beginOperationId = GetOrCreateOperationId(context.CallContextId, "recovery:begin");
            var beginRequestId = _callContexts.Update(context.CallContextId, current =>
            {
                current.BeginRequestId ??= beginOperationId;
                return current.BeginRequestId;
            });
            var recovery = await _recoveryApi.BeginRecoveryAsync(
                new BeginRecoveryRequest(username, beginRequestId),
                cancellationToken);

            if (string.IsNullOrWhiteSpace(recovery.RecoveryId) ||
                !recovery.Status.Equals("awaiting_verification", StringComparison.OrdinalIgnoreCase))
                return """{"status":"dependency_unavailable"}""";

            _callContexts.Update(context.CallContextId, current =>
            {
                current.RecoveryId = recovery.RecoveryId;
                current.RecoveryStatus = RecoveryStatus.InProgress;
                return true;
            });
        }

        var boundRecoveryId = context.RecoveryId;
        if (string.IsNullOrEmpty(boundRecoveryId))
            return """{"status":"dependency_unavailable"}""";

        if (string.IsNullOrEmpty(context.TicketId))
        {
            var operationId = GetOrCreateOperationId(context.CallContextId, "ticket:create");
            var ticket = await _ticketApi.CreateAsync(
                new TicketRequest(boundRecoveryId, operationId),
                cancellationToken);
            if (string.IsNullOrWhiteSpace(ticket.TicketId) ||
                !string.Equals(ticket.RecoveryId, boundRecoveryId, StringComparison.Ordinal) ||
                !string.Equals(ticket.Outcome, "open", StringComparison.OrdinalIgnoreCase))
                return """{"status":"dependency_unavailable"}""";

            _callContexts.Update(context.CallContextId, current =>
            {
                current.TicketId = ticket.TicketId;
                return true;
            });
        }

        return """{"status":"accepted"}""";
    }

    private async Task<string> SubmitCodeAsync(
        CallContext context,
        JsonElement root,
        string invocationId,
        CancellationToken cancellationToken)
    {
        if (!TryExactString(root, "code", out var code))
            return """{"status":"invalid_arguments"}""";
        var idempotencyKey = TryGetVerificationKey(context.CallContextId, invocationId);
        if (string.IsNullOrEmpty(context.RecoveryId) || idempotencyKey is null)
            return """{"status":"not_ready"}""";

        var response = await _recoveryApi.VerifyCodeAsync(
            context.RecoveryId,
            new VerifyCodeRequest(code),
            idempotencyKey,
            cancellationToken);

        if (response.Status.Equals("verified", StringComparison.OrdinalIgnoreCase))
        {
            _callContexts.Update(context.CallContextId, current =>
            {
                current.RecoveryStatus = RecoveryStatus.Verified;
                return true;
            });
            return """{"status":"verified"}""";
        }

        if (response.Status.Equals("verification_exhausted", StringComparison.OrdinalIgnoreCase) ||
            response.Status.Equals("exhausted", StringComparison.OrdinalIgnoreCase))
        {
            _callContexts.Update(context.CallContextId, current =>
            {
                current.RecoveryStatus = RecoveryStatus.Exhausted;
                return true;
            });
            if (!await TryUpdateTicketAsync(
                    context,
                    "escalated",
                    null,
                    "verification_exhausted",
                    cancellationToken))
                return """{"status":"dependency_unavailable"}""";
            return """{"status":"exhausted"}""";
        }

        if (response.Status.Equals("recovery_expired", StringComparison.OrdinalIgnoreCase) ||
            response.Status.Equals("expired", StringComparison.OrdinalIgnoreCase))
        {
            _callContexts.Update(context.CallContextId, current =>
            {
                current.RecoveryStatus = RecoveryStatus.Expired;
                return true;
            });
            if (!await TryUpdateTicketAsync(
                    context,
                    "escalated",
                    null,
                    "verification_expired",
                    cancellationToken))
                return """{"status":"dependency_unavailable"}""";
            return """{"status":"expired"}""";
        }

        if (response.Status.Equals("verification_failed", StringComparison.OrdinalIgnoreCase) ||
            response.Status.Equals("incorrect", StringComparison.OrdinalIgnoreCase))
            return JsonSerializer.Serialize(new
            {
                status = "incorrect",
                attempts_remaining = response.AttemptsRemaining
            });

        if (response.Status.Equals("invalid_state", StringComparison.OrdinalIgnoreCase))
            return """{"status":"not_ready"}""";

        return """{"status":"dependency_unavailable"}""";
    }

    private async Task<string> SendResetLinkAsync(CallContext context, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(context.RecoveryId) ||
            context.RecoveryStatus != RecoveryStatus.Verified)
            return """{"status":"not_ready"}""";

        var resetLinkOperationCandidate = GetOrCreateOperationId(
            context.CallContextId,
            "recovery:reset-link");
        var resetLinkOperationId = _callContexts.Update(context.CallContextId, current =>
        {
            current.ResetLinkOperationId ??= resetLinkOperationCandidate;
            return current.ResetLinkOperationId;
        });
        var response = await _recoveryApi.RequestResetLinkAsync(
            context.RecoveryId,
            new ResetLinkRequest(resetLinkOperationId),
            cancellationToken);

        if (!response.Status.Equals("link_issued", StringComparison.OrdinalIgnoreCase))
            return """{"status":"dependency_unavailable"}""";

        _callContexts.Update(context.CallContextId, current =>
        {
            current.RecoveryStatus = RecoveryStatus.LinkIssued;
            return true;
        });
        return """{"status":"link_sent_to_registered_inbox"}""";
    }

    private async Task<string> CheckStatusAsync(CallContext context, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(context.RecoveryId))
            return """{"status":"awaiting_verification"}""";

        var recovery = await _recoveryApi.GetRecoveryAsync(context.RecoveryId, cancellationToken);
        if (!recovery.RecoveryId.Equals(context.RecoveryId, StringComparison.Ordinal))
            return """{"status":"completion_unknown"}""";

        if (!string.IsNullOrEmpty(recovery.ResetOperationId))
        {
            _callContexts.Update(context.CallContextId, current =>
            {
                current.LastResetOperationId = recovery.ResetOperationId;
                return true;
            });
            var operation = await _recoveryApi.GetResetOperationAsync(
                recovery.ResetOperationId,
                cancellationToken);

            if (!operation.OperationId.Equals(recovery.ResetOperationId, StringComparison.Ordinal) ||
                !operation.RecoveryId.Equals(context.RecoveryId, StringComparison.Ordinal))
                return """{"status":"completion_unknown"}""";

            if (operation.Status.Equals("succeeded", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(operation.ResetReceipt) ||
                    !(operation.UnlockStatus?.Equals("unlocked", StringComparison.OrdinalIgnoreCase) == true ||
                      operation.UnlockStatus?.Equals("not_required", StringComparison.OrdinalIgnoreCase) == true))
                    return """{"status":"completion_unknown"}""";

                if (!await TryUpdateTicketAsync(
                        context,
                        "resolved",
                        operation.ResetReceipt,
                        "reset_completed",
                        cancellationToken))
                    return """{"status":"dependency_unavailable"}""";

                _callContexts.Update(context.CallContextId, current =>
                {
                    current.RecoveryStatus = RecoveryStatus.Completed;
                    return true;
                });
                return """{"status":"completed"}""";
            }

            if (operation.Status.Equals("pending", StringComparison.OrdinalIgnoreCase))
            {
                _callContexts.Update(context.CallContextId, current =>
                {
                    current.RecoveryStatus = RecoveryStatus.ResetPending;
                    return true;
                });
                return """{"status":"reset_pending"}""";
            }

            if (operation.Status.Equals("failed", StringComparison.OrdinalIgnoreCase))
            {
                _callContexts.Update(context.CallContextId, current =>
                {
                    current.RecoveryStatus = RecoveryStatus.ResetFailed;
                    return true;
                });
                if (!await TryUpdateTicketAsync(
                        context,
                        "escalated",
                        null,
                        "dependency_unavailable",
                        cancellationToken))
                    return """{"status":"dependency_unavailable"}""";
                return """{"status":"reset_failed"}""";
            }

            return """{"status":"completion_unknown"}""";
        }

        return recovery.Status switch
        {
            "awaiting_verification" => """{"status":"awaiting_verification"}""",
            "verified" => """{"status":"verified"}""",
            "link_issued" => """{"status":"link_issued"}""",
            "reset_pending" => """{"status":"reset_pending"}""",
            "reset_failed" => """{"status":"reset_failed"}""",
            "exhausted" => """{"status":"exhausted"}""",
            "expired" => """{"status":"expired"}""",
            "completed" => """{"status":"completion_unknown"}""",
            _ => """{"status":"dependency_unavailable"}"""
        };
    }

    public async Task ReconcilePendingOperationsAsync(CancellationToken cancellationToken)
    {
        var contexts = _callContexts.GetAll();
        foreach (var context in contexts)
        {
            if (context.LifecycleStatus == CallLifecycleStatus.Terminal &&
                context.RecoveryId is not null &&
                context.RecoveryStatus is RecoveryStatus.LinkIssued or
                    RecoveryStatus.ResetPending or
                    RecoveryStatus.ResetFailed)
                await CheckStatusAsync(context, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<string> RequestHumanAsync(CallContext context, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(context.TicketId))
            return """{"status":"not_ready"}""";

        if (!await TryUpdateTicketAsync(
                context,
                "escalated",
                null,
                "human_requested",
                cancellationToken))
            return """{"status":"dependency_unavailable"}""";

        _callContexts.Update(context.CallContextId, current =>
        {
            current.CancellationRequested = true;
            return true;
        });
        return """{"status":"escalation_recorded"}""";
    }

    private async Task<bool> TryUpdateTicketAsync(
        CallContext context,
        string outcome,
        string? resetReceipt,
        string reasonCode,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(context.TicketId))
            return false;

        var operationId = GetOrCreateOperationId(
            context.CallContextId,
            $"ticket:update:{outcome}:{reasonCode}");
        var response = await _ticketApi.UpdateOutcomeAsync(
            context.TicketId,
            new TicketOutcomeRequest(outcome, resetReceipt, reasonCode, operationId),
            cancellationToken);
        return response.TicketId.Equals(context.TicketId, StringComparison.Ordinal) &&
               response.RecoveryId.Equals(context.RecoveryId, StringComparison.Ordinal) &&
               response.Outcome.Equals(outcome, StringComparison.Ordinal) &&
               response.ResetReceipt == resetReceipt &&
               response.ReasonCode == reasonCode;
    }

    private string? TryGetVerificationKey(string callContextId, string invocationId) =>
        _callContexts.Update(callContextId, context =>
        {
            if (context.VerificationIdempotencyKeys.TryGetValue(invocationId, out var idempotencyKey))
                return idempotencyKey;

            if (context.RecoveryStatus != RecoveryStatus.InProgress)
                return null;

            idempotencyKey = Guid.NewGuid().ToString("N");
            context.VerificationIdempotencyKeys.Add(invocationId, idempotencyKey);
            return idempotencyKey;
        });

    private string GetOrCreateOperationId(string callContextId, string purpose) =>
        _callContexts.Update(callContextId, context =>
        {
            if (!context.OperationIds.TryGetValue(purpose, out var operationId))
            {
                operationId = Guid.NewGuid().ToString("N");
                context.OperationIds.Add(purpose, operationId);
            }

            return operationId;
        });
}
