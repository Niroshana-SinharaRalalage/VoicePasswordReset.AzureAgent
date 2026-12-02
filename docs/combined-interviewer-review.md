# Voice-assisted password recovery: combined assessment and presentation

**Review date:** 2 December 2026

**Project:** .NET browser voice preview using Azure Voice Live and a synthetic recovery API

**Code and deployment version checked:** `2e9a4768a90ba3832d86237d78e2ebbddb41dfc8`

This document combines the architecture, evidence, limitations and presentation guidance from the assessment review and interviewer presentation. It is a presentation aid, not a claim that the original assessment is complete or that the solution is production-ready. This document is not included in the code commit above; confirm the submitted document and deployment version before sharing.

# 1. How to explain the situation to the reviewer

> The challenge expected a working sandbox, a toll-free resource path and mock services. Those were not provided to me, so I used my existing Azure subscription and a separately developed synthetic recovery API.
>
> I attempted an Azure Communication Services phone path, but calls returned a busy or disconnected tone. The available evidence did not establish the cause. I proceeded with a browser microphone and speaker, retaining Azure Voice Live, and I understand that browser-only access was agreed as an accommodation.
>
> The resulting application demonstrates a synthetic recovery journey. I am presenting it as a preview, not as a fully compliant or production-ready implementation of the original specification.

The candidate reports that the complete browser journey worked. A full independent recorded journey has not been supplied. Automated tests provide useful evidence for selected behaviors but do not independently prove every live step or failure condition.

## Why the phone path was abandoned

- Calls to the trial number returned a busy or disconnected tone; diagnostics did not establish where they failed.
- A synthetic Event Grid validation request succeeded, but did not prove that a real call reached the application.
- Scale-to-zero cold starts were a possible risk, not a confirmed cause. The candidate chose to proceed with browser voice and retire the application-specific ACS integration.
- The shared ACS resource and number were retained. No working inbound phone path exists in the current app.

**Important:** browser voice and the synthetic API differ from the published challenge. The submission schema still requires a phone number and a registered reset URL; an accommodation does not automatically change the schema.

# 2. Current architecture

```text
Browser microphone and speaker
    | protected WebSocket: /api/browser-voice
    v
ASP.NET Core host and audio bridge
    | audio and conversation events
    v
Azure Voice Live with configured GPT-4o model and Andrew voice
    | proposes allowlisted tool calls
    v
.NET tool dispatcher
    | validates arguments and recovery state; calls over HTTPS
    v
Synthetic recovery API
    |                           |
    | session-level status      +-- separate mock inbox and reset page
    v                                   ^
Voice response                          |
                                 caller uses these separately
```

## Components

| Component | Responsibility |
| --- | --- |
| Browser | Captures microphone audio, plays responses and communicates with the host over a WebSocket. The UI is plain HTML and JavaScript, not React. |
| ASP.NET Core host | Checks the configured access code and exact origin, creates a voice context, and bridges audio to Voice Live. |
| Azure Voice Live | Processes speech and conversation, produces response audio and proposes allowlisted tool calls. The configured model is GPT-4o; the application does not host its own LLM. |
| Tool dispatcher | Validates tool names, argument shape and recovery state before invoking the API. The model cannot authorize a reset by itself. |
| Synthetic recovery API | Starts and verifies recovery, requests links, reports session status and records requested escalation. |
| Mock inbox and reset page | Used separately by the caller. The voice agent does not retrieve the inbox, reset link or password and does not submit the password. |
| Azure Files | Persists selected application state for the single active host instance. |

## Deployment and Azure services

The candidate used an existing Azure subscription. The voice app runs in Azure Container Apps in East US; it is not an App Service application. The separate recovery API runs in another Container App in East US 2, with its own environment, registry and managed identity.

The voice preview uses an image built from a committed Git tree, pushed to Azure Container Registry and deployed by immutable image digest. It uses a user-assigned managed identity for Azure authentication, a Container Apps secret for the browser access code, and Azure Files for selected state. At review time the staging configuration used 0-1 replicas, 0.5 CPU and 1 GiB memory. Scale-to-zero can add cold-start latency; the app allows one active browser session per replica and limits a session to five minutes.

Deployment is manual, not an automated GitHub CI/CD pipeline. On 2 December 2026, `/health`, `/version`, the voice page and the recovery API Swagger page returned HTTP 200, and `/version` matched the public repository's `main` commit at that check. Subsequent documentation changes may advance `main` without changing the deployed application. Health and a configured version are evidence, not proof that all dependencies work or cryptographic proof of provenance.

## Application and source URLs

| Resource | URL |
| --- | --- |
| Voice application source | [VoicePasswordReset.AzureAgent - main](https://github.com/Niroshana-SinharaRalalage/VoicePasswordReset.AzureAgent/tree/main) |
| Synthetic recovery API and mock inbox source | [VoicePasswordReset - main](https://github.com/Niroshana-SinharaRalalage/VoicePasswordReset/tree/main) |
| Browser voice application | [Open the voice page](https://ca-vpr-stg-4b8c2f.livelyrock-f2b384dd.eastus.azurecontainerapps.io/voice.html) |
| Synthetic recovery API and mock inbox | [Open Swagger](https://voice-password-reset-api-e8678a.icyforest-87ad498f.eastus2.azurecontainerapps.io/swagger/index.html) |
| Voice application health | [View health](https://ca-vpr-stg-4b8c2f.livelyrock-f2b384dd.eastus.azurecontainerapps.io/health) |
| Voice application version | [View deployed version](https://ca-vpr-stg-4b8c2f.livelyrock-f2b384dd.eastus.azurecontainerapps.io/version) |

The mock inbox is accessed through the three `GET /api/mock-inbox/` operations in Swagger; it is not a separate inbox website. The reset page is opened from the session-specific `resetUrl` returned by the mock inbox, not from a fixed public reset link.

**Reviewer access placeholders:**

- Browser voice access code: `[SHARE PRIVATELY]`
- Mock inbox `X-Mock-Inbox-Key`: `[SHARE PRIVATELY]`

Provide the values separately through a secure channel. Do not add actual credentials to this document if it may be committed to the public repository or otherwise shared publicly.

## How the web voice connection works

1. The caller opens the voice page, enters the browser access code and permits microphone access.
2. The browser connects to the application-defined `/api/browser-voice` WebSocket. The host checks the origin and access code.
3. The browser streams 24 kHz mono PCM audio, including silence, to the host, which forwards it to Voice Live.
4. Voice Live returns audio and may propose an allowlisted tool call. The backend checks the arguments and state, invokes the recovery API when permitted, and returns the result to Voice Live.
5. Speech-start events stop queued playback for interruption. Disconnect or timeout ends the session and marks its application context terminal.

## How the code connects the pieces

The links below point to the GitHub `main` branch rather than local files. Because `main` can change, compare it with the deployed version when reviewing the application.

1. [voice.js](https://github.com/Niroshana-SinharaRalalage/VoicePasswordReset.AzureAgent/blob/main/src/VoicePasswordReset.Host/wwwroot/voice.js) captures browser audio and communicates with `/api/browser-voice`.
2. [Program.cs](https://github.com/Niroshana-SinharaRalalage/VoicePasswordReset.AzureAgent/blob/main/src/VoicePasswordReset.Host/Program.cs) maps that application-defined route to [BrowserVoiceEndpoint.cs](https://github.com/Niroshana-SinharaRalalage/VoicePasswordReset.AzureAgent/blob/main/src/VoicePasswordReset.Host/BrowserVoiceEndpoint.cs), which checks access and manages the session lifecycle.
3. [BrowserMediaSessionBridge.cs](https://github.com/Niroshana-SinharaRalalage/VoicePasswordReset.AzureAgent/blob/main/src/VoicePasswordReset.Host/Media/BrowserMediaSessionBridge.cs) forwards audio and events between the browser and Voice Live.
4. [VoiceToolDefinitions.cs](https://github.com/Niroshana-SinharaRalalage/VoicePasswordReset.AzureAgent/blob/main/src/VoicePasswordReset.Agent/Tools/VoiceToolDefinitions.cs) defines allowed tools. [VoiceLiveCallSession.cs](https://github.com/Niroshana-SinharaRalalage/VoicePasswordReset.AzureAgent/blob/main/src/VoicePasswordReset.Agent/Sessions/VoiceLiveCallSession.cs) receives proposed calls and returns backend results.
5. [VoiceToolDispatcher.cs](https://github.com/Niroshana-SinharaRalalage/VoicePasswordReset.AzureAgent/blob/main/src/VoicePasswordReset.Agent/Tools/VoiceToolDispatcher.cs) checks arguments and state; [SyntheticRecoveryApiClient.cs](https://github.com/Niroshana-SinharaRalalage/VoicePasswordReset.AzureAgent/blob/main/src/VoicePasswordReset.Integrations.Http/SyntheticRecoveryApiClient.cs) makes the HTTPS requests. Voice Live does not directly call the recovery API or authorize itself.

For example, after hearing an account ID the model can propose `begin_recovery`. The dispatcher starts recovery through the synthetic client and binds the returned session to the voice context. After verification, the dispatcher creates and stores an operation GUID before requesting a link.

# 3. Current end-to-end flow

Use only a synthetic account and synthetic password.

| Step | What happens |
| --- | --- |
| Start | The caller speaks a synthetic account ID; the backend starts recovery and binds the returned session ID to its voice context. |
| Get code | The caller independently accesses the keyed mock inbox and obtains the verification code. |
| Verify | The caller speaks the synthetic code; the backend submits it to the recovery API. |
| Request link | Following successful verification, the backend generates and stores an operation GUID and requests a reset link. |
| Reset | The caller retrieves the link independently and enters a synthetic password on the API's reset page. The agent does not call password completion. |
| Confirm | After the caller reports submission, the backend checks the matching session's status. It reports completion for `RESET_CONFIRMED`; `RESET_NOT_CONFIRMED` is not a failure. |
| Escalate | On caller request or verification exhaustion, the backend requests an escalation and reports whether it was recorded. No live human transfer is claimed. |

## What confirmation means

Session-level confirmation is useful but does not provide the original contract's reset receipt and required unlock evidence. The request-link operation ID is retained, but its correlation with the reset UI's independently generated submission operation ID has not been established. The current successful path does not resolve a receipt-bound ticket.

## Privacy during the demonstration

Do not expose access codes, inbox keys, reset links, passwords, transcripts or raw logs in a recording. Spoken synthetic codes necessarily enter audio/model processing and verification tool arguments. Unsolicited spoken passwords could also enter audio processing before the system reacts; do not promise perfect redaction. The browser access code and shared inbox key are not proof of real-world identity.

# 4. Deviations from the original assessment

| Requirement | Current situation | Assessment |
| --- | --- | --- |
| Inbound US toll-free number | Browser microphone and speaker replace telephone entry. | **Not met** in the current app. |
| Azure/ACS or Teams stack | Uses Azure Voice Live and Azure hosting, without a current ACS or Teams telephony path. | Azure AI and hosting are present; telephony is missing. |
| Provided mock services and contract | A separate synthetic API uses an `/api` contract, not the organizer's `/v1` contract. | Workaround, not the original boundary. |
| Independently authenticated inbox | The caller uses a separate mock inbox with a shared key. | Per-user isolation and equivalent throttling have not been established. |
| Candidate's HTTPS reset form | The active synthetic journey uses the API's own reset page; the repository's original-contract form requires separate configuration. | Different active path. |
| 120-second code and two wrong submissions | The issuer reported a deliberately configured 240-second lifetime. Two wrong submissions exhausted one tested attempt. | Expiry differs; broader issuer policy remains unverified. |
| 10-minute, single-use, session-bound link | The synthetic API issues the link. | Security and replay guarantees have not been independently established. |
| Receipt and required unlock confirmation | The agent checks session-level confirmation. | Partial; receipt and unlock evidence are absent. |
| Truthful ticket outcomes | Caller-requested and verification-exhausted escalation are supported. | No receipt-bound successful ticket resolution or live transfer. |
| Idempotency and restart reconciliation | The app persists selected IDs and avoids automatic retries of uncertain synthetic mutations. | Synthetic issuer state and reconciliation remain limitations. |
| Submission pinned to the deployed commit | The public repository and deployed version matched the checked SHA. | The private draft still lacks required phone and reset URL fields. |

# 5. What we exercise: current evidence and gaps

On 2 December 2026, **83 .NET tests and 2 browser playback tests passed**. The tests cover selected state, API, browser authorization, origin rejection, single-session limits, disconnect cleanup, interruption and bounded audio queues using isolated components, fakes, temporary files and loopback WebSockets. The commands and isolation instructions are in [setup.md on GitHub](https://github.com/Niroshana-SinharaRalalage/VoicePasswordReset.AzureAgent/blob/main/docs/setup.md).

| Scenario | Evidence | Limitation |
| --- | --- | --- |
| Happy path | The candidate reports a successful browser journey. A staging authenticated WebSocket smoke using generated speech returned subsequent audio on 1 December 2026. | Neither the smoke nor isolated tests independently record the complete journey or verify what the assistant said. |
| Wrong, expired and partial codes | Direct synthetic API and dispatcher testing observed exhaustion after two wrong submissions, recorded an escalation and blocked further verification and link requests. The issuer reported a 240-second lifetime; a code worked after 125 seconds and returned HTTP 404 after its reported expiry. In a live Voice Live session with generated speech and a fake API, one partial code caused no verification call; a complete code was submitted correctly, and a second wrong code caused one fake escalation. | The 240-second lifetime differs from the required 120 seconds. HTTP 404 alone does not establish why verification was rejected. Spoken response content, real-microphone behavior and broader ambiguity are unverified. |
| Browser audio | An isolated real-browser test loaded the actual voice page and audio worklet with generated audio and a mock WebSocket. It exercised connection, PCM capture, playback/stop events, access denial, disconnection and media-track cleanup. | It did not use a physical microphone, Voice Live, the recovery API or real speech recognition. |
| Duplicates and timeout | Repeated and overlapping verification invocations and uncertain mutations are tested; the client does not automatically repeat uncertain synthetic mutations. | Durable issuer-side deduplication and recovery of uncertain synthetic mutations are not established. |
| Cancellation and disconnect | Inactive or cancelled contexts reject new actions; WebSocket tests cover close and teardown. A cancelled in-flight verification remains uncertain and is not automatically repeated. | Completion after a drop and truthful cancellation ticket outcomes require isolated live tests. |
| Concurrency | Bridge isolation and rejection of a second session are tested. | The deployed configuration permits one active browser session, not concurrent live callers. |
| Restart | File state reload and original-provider reconciliation are tested with fakes. A synthetic link-request state survives a store reload and the old voice context becomes terminal. | The synthetic reload test confirms no status reconciliation occurs. Synthetic issuer sessions are documented as in-memory, and the browser cannot resume a previous voice session. |
| Phone | Historical trial calls produced busy or disconnected tones. | No successful toll-free call or root cause was established; the current phone path is removed. |

These results do not establish that the original assessment is passed. Real browser accessibility, speech ambiguity, deployed spoken exhaustion responses, isolated live fault/disconnect reconciliation, concurrent callers and synthetic issuer restart remain unverified.

# 6. Security, reliability and operational considerations

- **Trust boundaries:** backend state checks and separate password entry reduce exposure, but the shared inbox key, documented unauthenticated synthetic status endpoint and unverified scoped service credentials need stronger controls for real use.
- **Privacy:** the agent avoids intentionally logging secret payloads, and synthetic HTTP client URL logging is disabled. Azure and service-side data handling and retention still require review.
- **Reliability:** the file store is single-instance; the synthetic issuer is documented as in-memory, and synthetic background reconciliation is not configured. A lost session or uncertain mutation may remain unresolved.
- **Cost and capacity:** scale-to-zero and Voice Live usage affect latency and costs. One-session and five-minute limits do not enforce a monthly spending cap.
- **Incident response:** detect elevated failures, contain them by limiting or pausing new sessions, retain only sanitized correlation information, reconcile uncertain operations against authoritative issuer status, and resume after verification.

# 7. Published scoring: how to present the evidence

The published rubric has four categories worth 25 points each: 15 for observed implementation and 10 for walkthrough reasoning. These are **not predicted scores**.

| Category | Evidence to discuss | Gaps and proposed corrections |
| --- | --- | --- |
| Security and correctness | Backend state checks, a tool allowlist and separate password entry are present. | Add independently authenticated inbox access, scoped service credentials, issuer-owned policy, receipt and required unlock confirmation, and truthful ticket resolution. |
| Conversation quality | Browser speech, interruption and guarded inputs are implemented; escalation is reported honestly. | Test actual microphones, partial codes, corrections, accents, accessibility and phone interaction; do not pretend a human has joined. |
| Reliability | Isolated tests cover selected duplicates, timeouts, disconnects and restart behavior; uncertain synthetic mutations are not automatically retried. | Add durable issuer state, idempotent operations, correlated authoritative receipts, background reconciliation and deliberate multi-session isolation. |
| Engineering quality | The repository separates browser, host, model session, dispatcher and API client; setup and automated tests are documented. | Complete reviewer access, submission and operational evidence; maintain a reviewed commit and matching deployment. |

Development was assisted by GitHub Copilot; the candidate remains responsible for understanding and reviewing the code. Diagnosis and credible proposed corrections earn separate reasoning consideration, but do not erase implementation gaps.

# 8. Private delivery status

- Source: [public GitHub repository - main](https://github.com/Niroshana-SinharaRalalage/VoicePasswordReset.AzureAgent/tree/main). The deployment version checked was `2e9a4768a90ba3832d86237d78e2ebbddb41dfc8`; later documentation-only changes can advance `main` without changing the deployed code. Public source is permitted by the challenge; submission is private.
- The existing private initial-submission draft is **incomplete**: `phone_e164` and `reset_base_url` are missing. Do not substitute a nonworking number or a voice-page URL for the required reset entry URL.
- Share browser and inbox access credentials separately through a secure private channel. They are not included in this document or public source.
- The final stage requires a private reviewer-accessible walkthrough or agreed accessible equivalent after assessment feedback.

# 9. How to execute the demo

## Before starting

1. Open the [voice page](https://ca-vpr-stg-4b8c2f.livelyrock-f2b384dd.eastus.azurecontainerapps.io/voice.html) and the [mock inbox Swagger page](https://voice-password-reset-api-e8678a.icyforest-87ad498f.eastus2.azurecontainerapps.io/swagger/index.html) in separate tabs. Use a browser with a working microphone and speakers.
2. Obtain the browser access code and `X-Mock-Inbox-Key` through the separately agreed private channel. Use the authorized synthetic account `EMP1005` and a synthetic password only.
3. Keep the voice session open during the journey. It is limited to five minutes; the synthetic verification code lifetime was configured to 240 seconds. The application allows one active voice session per replica.
4. Do not show credentials, codes, session IDs, reset links, passwords, transcripts or raw logs in a public recording or share them with the voice agent except for the synthetic verification code when prompted.

## Run the journey

1. **Connect:** on the voice page, enter the browser access code, start the voice session and allow microphone access.
2. **Start recovery:** tell the voice assistant you need a password reset and speak the synthetic account ID `EMP1005`. Wait for it to indicate that recovery has started before checking the inbox.
3. **Find the session:** in Swagger, expand `GET /api/mock-inbox/get-session/{accountId}`. Select **Try it out**, enter `EMP1005` for `accountId` and the privately supplied value for `X-Mock-Inbox-Key`, then select **Execute**. Copy the `sessionId` from the successful response.
4. **Get the code:** expand `GET /api/mock-inbox/get-passcode/{sessionId}`. Select **Try it out**, enter the `sessionId` and the same inbox key, then select **Execute**. Retrieve the synthetic `code` from the response and speak it to the assistant when prompted.
5. **Request the link:** follow the assistant's guidance after verification and wait for confirmation that the reset link was requested.
6. **Open the reset page:** expand `GET /api/mock-inbox/get-reset-link/{sessionId}`. Select **Try it out**, enter the same `sessionId` and inbox key, then select **Execute**. Open the returned `resetUrl` privately. It is a session-specific link and must not be shared with the assistant.
7. **Submit and confirm:** enter a synthetic password on the reset page and submit it. Return to the still-open voice session and tell the assistant you submitted the form. It checks the recovery session status before reporting completion.
8. **Finish:** close the voice session and browser tabs. If a request fails or the session expires, report the observed result rather than claiming success; restart the demonstration with a new recovery session if appropriate.

The caller-reported full journey and the separately exercised automated and generated-speech tests have different evidence levels, as described in section 5. This procedure is a demonstration guide, not proof that every scenario has been independently tested.

References: [challenge and scoring](https://github.com/anujb-msft/voice-ai-interview-challenge), [mock contract](https://github.com/anujb-msft/voice-ai-interview-challenge/blob/main/docs/mock-contract.md), and [submission schema](https://github.com/anujb-msft/voice-ai-interview-challenge/blob/main/contracts/submission.schema.json).
