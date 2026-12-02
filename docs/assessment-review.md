# Assessment review: browser voice recovery

## Executive summary

This .NET 10 application is a synthetic, browser-based voice-assisted password recovery preview using Azure Voice Live. The candidate reports a successful full browser journey with the separately developed synthetic recovery API. Automated tests use mocks and do not independently prove every live step or failure condition.

The original [challenge](https://github.com/anujb-msft/voice-ai-interview-challenge) requires an inbound US toll-free number, a minimal HTTPS reset form, and an organizer-provided mock identity/recovery/inbox/ticket boundary. The candidate reports those services and usable sandbox access were not supplied, so a separate synthetic API was created and an existing Azure subscription was used. This workaround is not the original contract and is not production-ready.

An ACS trial-number path was previously attempted. Calls returned a busy or disconnected tone; available diagnostics did not identify the root cause. The candidate chose to retire the app-specific telephony integration and proceed with browser voice. The shared communication resource and number were not deleted. The current app therefore **does not satisfy the callable toll-free requirement**.

## Architecture and trust boundaries

```text
Browser microphone/speaker
   | authenticated WebSocket, 24 kHz mono PCM
   v
ASP.NET Core host + browser media bridge
   | live audio and model events
   v
Azure Voice Live
   | proposed allowlisted tool calls
   v
Backend dispatcher -> synthetic recovery API
                          |
Caller -> separate keyed mock inbox -> separate API reset page
                          |
Backend <- session-level reset confirmation
```

The browser converts microphone input to PCM and streams it, including silence, to the host. The bridge validates messages, bounds audio buffering, and forwards them to one Voice Live session. Voice Live handles conversation and voice activity detection and proposes tool calls. The backend validates tool names, argument shape, and session state before calling the API; the model cannot by itself authorize a reset. Speech-start events stop queued playback to support interruption.

The voice service authenticates to Azure using `DefaultAzureCredential`, normally a managed identity when hosted. Browser voice is protected by a configured access code and exact origin check, limited to one session per replica and five minutes. These controls limit access and cost; they are not caller identity verification.

The caller uses the inbox and reset page separately. The agent does not retrieve the inbox, reset link, or password and does not call password completion. A synthetic verification code spoken by the caller necessarily enters audio/model processing and a verification tool argument. Unsolicited spoken passwords can also enter audio processing before they can be handled; do not promise perfect redaction or use real credentials.

## Current synthetic journey

1. The caller speaks a synthetic account ID. The backend starts recovery and binds the returned session ID to its voice context.
2. The caller uses the separately keyed mock inbox to obtain the verification code and speaks it.
3. The backend verifies the code and, after success, generates and stores a GUID before requesting a reset link.
4. The caller retrieves the link independently and submits a synthetic password on the API's reset page.
5. After the caller reports submission, the backend queries session status. It reports completion only when the matching session returns `RESET_CONFIRMED`; `RESET_NOT_CONFIRMED` is not a failure.
6. On a caller request or verification exhaustion, the backend requests an escalation and reports whether it was recorded. This is not a live human transfer.

The session confirmation does not supply the original contract's receipt and unlock evidence. The request-link operation ID is retained, but correlation with the reset UI's independently generated operation ID has not been established. The current success path does not resolve a receipt-bound ticket.

## Evidence and exercised scenarios

The automated commands and isolated configuration are in [setup.md](setup.md). The suite exercises browser authorization, origin rejection, single-session limits, disconnect cleanup, audio interruption and bounded queues; synthetic verification, invalid and expired code results, repeated and overlapping invocations, timeout/uncertain mutation handling, and session status; and file-state restart with original-contract reconciliation using fakes.

An isolated real-browser test loaded the actual voice page and audio worklet from a loopback server, using a generated audio stream and a mock WebSocket. It exercised connection, PCM capture, playback/stop events, access denial, disconnection, and media-track cleanup. It did not use a physical microphone, Voice Live, the recovery API, or real speech recognition.

An isolated live Voice Live session used generated speech and a fake recovery API. A partial six-digit-code utterance produced response audio without a verification API call; a subsequent complete synthetic code reached the fake API correctly. A second wrong code caused one fake exhaustion escalation. This did not verify what the assistant said, a physical microphone, or other accents and ambiguous phrases.

| Scenario | Evidence | Limitation |
| --- | --- | --- |
| Happy path | Candidate reports a successful browser journey; prior authenticated synthetic-speech smoke received audio. | Automated API tests use mocks; no independent recording of the complete journey is included. |
| Wrong, expired, partial code | Isolated mocks cover incorrect, exhausted and expired results and reject malformed input. A direct backend dispatcher test against the synthetic API observed exhaustion after two wrong submissions, confirmed an escalation, and blocked further verification and link requests. The issuer reported a 240-second lifetime; a valid code succeeded after 125 seconds and was rejected with HTTP 404 after its reported expiry. One generated partial utterance caused no verification API call in a live Voice Live session. | The candidate deliberately chose 240 seconds to allow inbox access; this differs from the required 120 seconds. HTTP 404 does not independently establish the reason for rejection. The exhaustion dispatcher test did not use a voice session; further speech ambiguity requires real-user testing. |
| Duplicate and timeout | Repeated and overlapping verification invocations and uncertain mutations are tested; the client avoids automatically repeating uncertain synthetic mutations. | Durable issuer-side deduplication and recovery of uncertain synthetic mutations are not established. |
| Cancellation and disconnect | Inactive/cancelled contexts reject new actions; WebSocket tests cover close and teardown. A cancelled in-flight verification remains uncertain and is not automatically repeated. | Completion after a drop and truthful cancellation ticket outcomes require additional isolated tests. |
| Concurrency | Bridge isolation and endpoint rejection of a second session are tested. | The deployment permits one active browser session, not concurrent live callers. |
| Restart | File store loads persisted IDs; original-provider reconciliation is tested with fake APIs. A synthetic link-request state survives a store reload and the old voice context becomes terminal. | The synthetic reload test confirms no status reconciliation occurs. Synthetic issuer sessions are documented as in-memory, and a browser cannot resume a previous voice session. |
| Phone | Historical trial calls produced busy/disconnected tones. | No successful toll-free call or root cause was established; current phone path is removed. |

These are not a claim that the original assessment is passed. Real browser accessibility, speech ambiguity, live voice failure injection, and recovery after restart still need controlled assessment.

## Deviations and risks

- **Entry point:** browser voice replaces the required callable US toll-free number.
- **Mock contract:** the synthetic API uses a different `/api` contract, not the organizer's `/v1` contract. The original typed clients and form exist but are not the deployed synthetic journey.
- **Inbox and service authorization:** the synthetic inbox uses a shared key. Per-user inbox isolation, scoped service credentials, and equivalent throttling have not been established. The synthetic session-status endpoint is documented as unauthenticated.
- **Timing and link guarantees:** the user deliberately configured a 240-second code to allow inbox access rather than the required 120 seconds. Two wrong submissions exhausted one tested attempt; broader issuer policy and 10-minute single-use session-bound link guarantees need further validation.
- **Success and tickets:** session confirmation lacks an issuer receipt and unlock result; successful receipt-bound ticket resolution and comprehensive failure escalation are not implemented in the synthetic path.
- **Reliability:** file persistence is single-instance; the synthetic service reports in-memory sessions, and no synthetic background reconciliation is configured. A lost session or uncertain mutation may remain unresolved.
- **Privacy and operations:** the agent avoids intentionally logging secret payloads, and synthetic HTTP client URL logging is disabled. Azure/service-side data handling and retention still require review. The one-session/five-minute limits do not enforce a monthly spending cap.

## Suggested corrections and walkthrough

If strict assessment compliance is required, restore an approved ACS/Teams inbound path and prove a real toll-free call. Obtain the organizer's services or adapt the synthetic service to the published [mock contract](https://github.com/anujb-msft/voice-ai-interview-challenge/blob/main/docs/mock-contract.md), including scoped credentials, independent inbox access, issuer-owned policy, durable idempotency, receipts, unlock state, and truthful ticket outcomes. Validate the remaining failure scenarios in an isolated environment.

The published rubric assigns 15 implementation points and 10 walkthrough-reasoning points to each category, not an automatic score for the following:

- **Security and correctness:** backend state checks and private password entry are present; issuer policy, receipt/unlock evidence, and truthful ticket resolution remain gaps.
- **Conversation quality:** browser speech, interruption, and guarded inputs are implemented; ambiguous real speech, accessibility, and phone interaction need evidence.
- **Reliability:** isolated tests cover selected timeouts, duplicates, disconnects, and restart behavior; live concurrency, synthetic restart reconciliation, and uncertain mutations remain limitations.
- **Engineering quality:** the repository includes setup and automated tests; reviewer access to the pinned preview, a compliant submission, and broader operational evidence are still needed.

Development has been assisted with GitHub Copilot; the candidate remains responsible for understanding and reviewing the submitted code. The voice runtime uses Azure Voice Live, with the configured model and voice described in [setup.md](setup.md). The challenge does not require an AI-use disclosure log.

For a 5-10 minute private walkthrough: explain the missing dependencies and phone attempt; show the architecture and boundaries; demonstrate the synthetic journey without exposing secrets; distinguish user-reported, mocked, and unverified evidence; then discuss failure handling, session isolation, operational costs, incident response, and the corrections above.

The assessment requires a private submission pinned to a full commit SHA and a matching deployment. The schema requires an actual callable toll-free number; do not present the retired number as a working endpoint. A preview image tag, `/version`, or this document alone is not proof of compliance.
