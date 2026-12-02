# Voice-assisted password recovery: interviewer presentation

**Review date:** 2 December 2026  
**Project:** .NET browser voice preview using Azure Voice Live and a synthetic recovery API  
**Code and deployed version checked:** `2e9a4768a90ba3832d86237d78e2ebbddb41dfc8`

This document is a presentation aid, not a claim that the original assessment is complete or that the solution is production-ready. It is separate from the code commit above; confirm the submitted document and deployment version before sharing.

# 1. How to explain the situation to the reviewer

> The challenge expected a working sandbox, a toll-free resource path, and mock services. Those were not provided to me, so I used my existing Azure subscription and a separately developed synthetic recovery API.
>
> I attempted an Azure Communication Services phone path, but calls returned a busy or disconnected tone. The available evidence did not establish the cause. I proceeded with a browser microphone and speaker, retaining Azure Voice Live, and I understand that browser-only access was agreed as an accommodation.
>
> The resulting application demonstrates a synthetic recovery journey. I am presenting it as a preview, not as a fully compliant or production-ready implementation of the original specification.

The candidate reports that the complete browser journey worked. A full independent recorded journey has not been supplied.

## Why the phone path was abandoned

- Calls to the trial number returned a busy or disconnected tone; diagnostics did not establish where they failed.
- A synthetic Event Grid validation request succeeded, but did not prove that a real call reached the application.
- Scale-to-zero cold starts were a possible risk, not a confirmed cause. The candidate chose to proceed with browser voice and retire the application-specific ACS integration.
- The shared ACS resource and number were retained. No working inbound phone path exists in the current app.

**Important:** the published submission schema still requires a phone number and a registered reset URL; an accommodation does not automatically change the schema.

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

- **Browser and host:** capture and play audio, enforce an access code and exact origin, and bridge the application-defined WebSocket to Voice Live. The hosted preview is limited to one active voice session per replica and five minutes per session.
- **Azure Voice Live:** processes speech and conversation and proposes actions. The configured model is GPT-4o; the application does not host its own LLM.
- **Backend:** validates tool names, inputs and recovery state before invoking the API. The model cannot authorize a reset by itself.
- **Synthetic recovery API:** owns the synthetic verification and reset flow. The caller accesses its keyed mock inbox and reset page separately; the voice agent does not retrieve the inbox, reset link or password and does not submit the password.
- **Azure hosting:** the voice service runs in Azure Container Apps, uses a managed identity for Azure authentication and Azure Files for selected application state. The separate recovery API runs in another Container App.

Code entry points: [browser endpoint](../src/VoicePasswordReset.Host/BrowserVoiceEndpoint.cs), [audio bridge](../src/VoicePasswordReset.Host/Media/BrowserMediaSessionBridge.cs), [tool dispatcher](../src/VoicePasswordReset.Agent/Tools/VoiceToolDispatcher.cs), and [synthetic API client](../src/VoicePasswordReset.Integrations.Http/SyntheticRecoveryApiClient.cs).

## How the web voice connection works

1. The caller opens the voice page, enters the browser access code and permits microphone access.
2. The browser connects to the application-defined `/api/browser-voice` WebSocket. The host checks the origin and access code.
3. The browser streams 24 kHz mono PCM audio, including silence, to the host, which forwards it to Voice Live.
4. Voice Live returns audio and may propose an allowlisted tool call. The backend checks the arguments and state, invokes the recovery API when permitted, and returns the result to Voice Live.
5. Speech-start events stop queued playback for interruption. Disconnect or timeout ends the session and marks its application context terminal.

# 3. Current end-to-end flow

Use only a synthetic account and synthetic password.

1. Open the protected browser voice page, provide the access code privately, and permit microphone use.
2. Speak the synthetic account identifier. The backend starts a recovery session.
3. Use the separate mock inbox to obtain the verification code, then speak that code to the agent.
4. Once verification succeeds, the backend requests a reset link. Retrieve it through the separate inbox and enter the synthetic password on the API's reset page, not in the voice conversation.
5. Tell the agent the form was submitted. The backend checks the matching session's status and reports completion only when the API returns `RESET_CONFIRMED`.
6. If verification is exhausted or the caller requests assistance, the backend requests an escalation and reports whether it was recorded. No human transfer is claimed.

Do not expose access codes, inbox keys, reset links, passwords, transcripts or raw logs in a recording. Spoken synthetic codes necessarily enter audio/model processing; unsolicited spoken secrets could also reach audio processing before the system reacts. The shared inbox key and browser access code are not proof of real-world identity.

# 4. Deviations from the original assessment

| Requirement | Current situation | Assessment |
| --- | --- | --- |
| Inbound US toll-free number | Browser microphone and speaker replace telephone entry. | **Not met** in the current application. |
| Azure/ACS or Teams stack | Uses Azure Voice Live and Azure hosting, without a current ACS or Teams telephony path. | Azure AI and hosting are present; telephony is missing. |
| Provided mock services and contract | A separate synthetic API uses a different contract. | Workaround, not the original boundary. |
| Independently authenticated inbox | The caller uses a separate mock inbox with a shared key. | Per-user isolation has not been established. |
| Candidate's HTTPS reset form | The active synthetic journey uses the API's own reset page. | Different active path. |
| 120-second code and two wrong submissions | The issuer reported a deliberate 240-second lifetime. Two wrong submissions exhausted one tested attempt. | Expiry differs; broader issuer policy remains unverified. |
| 10-minute, single-use, session-bound link | The synthetic API issues the link. | Security and replay guarantees have not been independently established. |
| Receipt and required unlock confirmation | The agent checks session-level confirmation. | Partial; receipt and unlock evidence are absent. |
| Truthful ticket outcomes | Caller-requested and verification-exhausted escalation are supported. | No receipt-bound successful ticket resolution or live transfer. |
| Idempotency and restart reconciliation | The app persists selected IDs and avoids automatic retries of uncertain synthetic mutations. | Synthetic issuer state and reconciliation remain limitations. |
| Submission pinned to the deployed commit | The public repository and deployed version matched the checked SHA. | The private draft still lacks required phone and reset URL fields. |

# 5. What we exercise: current evidence and gaps

| Evidence | What it shows | What it does not prove |
| --- | --- | --- |
| Candidate-reported browser journey | A full synthetic reset was reported to work. | Independent recorded evidence or all failure cases. |
| 83 .NET tests and 2 browser playback tests, 2 December 2026 | Isolated coverage of selected state, API, WebSocket and playback behaviors. | A complete live call or all issuer guarantees. |
| Direct synthetic API and dispatcher tests | Two wrong submissions exhausted one tested attempt; the dispatcher requested escalation and prevented further verification and link requests. | The exact words spoken in a live exhaustion conversation or all retry scenarios. |
| Live Voice Live with generated speech and fake API | One partial code caused no verification call; a complete code was submitted correctly; a second wrong code caused one fake escalation. | The spoken response content, physical-microphone behavior, or general speech recognition accuracy. |
| Staging generated-speech smoke, 1 December 2026 | An authenticated voice WebSocket accepted synthetic account speech and returned subsequent audio. | A full reset or what the assistant said. |
| Health, version and voice page, 2 December 2026 | All returned HTTP 200; deployed version and public repository `main` matched the code SHA above. | Dependency health, complete functional correctness, or cryptographic deployment provenance. |

The test and configuration instructions are in [setup.md](setup.md); detailed evidence is in [assessment-review.md](assessment-review.md).

## Additional risks

1. **Telephone entry:** no working inbound toll-free endpoint exists in the current app. The failed trial calls were not diagnosed; do not attribute them definitively to Azure, a carrier, or cold starts.
2. **Recovery contract:** the separate synthetic API uses a different contract. The active flow uses the API's own reset page rather than the repository's original-contract form. Per-user inbox isolation, scoped service credentials, and full issuer-side link and retry guarantees remain unverified.
3. **Policy:** the synthetic code lifetime was deliberately set to 240 seconds to allow inbox access, rather than the specified 120 seconds. Ten-minute, single-use, session-bound link guarantees have not been independently established.
4. **Authoritative outcome:** session-level `RESET_CONFIRMED` is not the challenge's receipt plus any required unlock evidence. Successful receipt-bound ticket resolution is not implemented in the synthetic path.
5. **Reliability:** one active session is allowed per replica and the staging configuration has at most one replica. The synthetic issuer is documented as storing sessions in memory; synthetic background reconciliation and resuming a disconnected voice session are not implemented. An uncertain mutation can remain unresolved.
6. **Further validation:** real-microphone ambiguity, deployed spoken exhaustion responses, isolated live fault/disconnect reconciliation, concurrent live callers, and synthetic issuer restart remain unverified. Existing fake-based restart tests do not establish synthetic issuer recovery.
7. **Security and operations:** the shared inbox key and documented unauthenticated synthetic status endpoint need stronger access controls for real use. Data retention, accessibility and monthly cost controls require review; session limits alone do not impose a spending cap.

# 6. Published scoring: how to present the evidence

The published rubric has four categories worth 25 points each: 15 for observed implementation and 10 for walkthrough reasoning. These are **not predicted scores**.

- **Security and correctness:** use independently authenticated inbox access and scoped service credentials; enforce issuer-owned expiry, attempt limits and link binding; confirm a receipt and any required unlock before recording a resolved ticket. Avoid sending passwords to the model or logs.
- **Conversation quality:** test actual microphones, accents, partial codes, corrections, interruption and accessibility. Explain uncertainty and escalation honestly without pretending a human has joined.
- **Reliability:** use durable issuer state, idempotent operations, correlated authoritative receipts, and background reconciliation for uncertain outcomes. Add isolated session state and deliberate scaling/backpressure before enabling concurrent callers.
- **Engineering and operations:** keep deployments pinned to reviewed commits and immutable images, validate dependencies separately from health checks, and monitor latency and failures. Cost drivers include Voice Live usage, Container Apps, storage and registry; no monthly budget enforcement is currently established.
- **Incident response:** detect elevated failures, contain by limiting or pausing new sessions, retain only sanitized correlation information, reconcile uncertain operations against authoritative issuer status, and resume after verification.

# 7. Private delivery status

- Source: [public GitHub repository](https://github.com/Niroshana-SinharaRalalage/VoicePasswordReset.AzureAgent), commit `2e9a4768a90ba3832d86237d78e2ebbddb41dfc8`.
- The existing private initial-submission draft is **incomplete**: `phone_e164` and `reset_base_url` are missing. Do not substitute a nonworking number or a voice-page URL for the required reset entry URL.
- Share the browser and inbox access credentials separately through a secure private channel. They are not included in this document or public source.
- The final stage requires a private reviewer-accessible walkthrough or agreed accessible equivalent after assessment feedback.

# 8. Recommended next steps

1. Confirm how the interviewer wants a browser-only submission handled, since the published schema requires a phone number and reset URL.
2. Provide the reviewer with the pinned code, setup notes and access credentials through the agreed private channels.
3. Demonstrate the synthetic journey and distinguish user-reported results, isolated tests, generated-speech tests and unverified scenarios.
4. If strict compliance is required, restore and test an approved inbound phone path and align the synthetic boundary with the published mock contract.
5. Address authoritative receipts and unlock state, ticket outcomes, issuer-side idempotency, durable state and reconciliation; test remaining scenarios in isolation.
6. Incorporate the interviewer's sanitized findings into the final walkthrough.

## Suggested 5-10 minute walkthrough

1. **Context and tradeoffs:** summarize the supplied-resource constraint, attempted phone path and browser-only deviation.
2. **Architecture:** show the diagram and explain model proposals versus backend authorization.
3. **Journey:** demonstrate or describe the synthetic flow without displaying credentials or secrets.
4. **Evidence:** distinguish the candidate-reported end-to-end journey, isolated tests, generated-speech results and unverified scenarios.
5. **Gaps and fixes:** cover the phone and contract differences, 240-second expiry, receipt/unlock/ticket evidence, reconciliation and concurrency.
6. **Operations and ownership:** discuss security boundaries, incident response, cost drivers and the matching code/deployment version. Development was assisted by GitHub Copilot; the candidate remains responsible for the code and explanation.
7. **Interviewer findings:** after receiving assessment feedback, explain the observed findings and proposed corrections in the final walkthrough; do not claim feedback has already been received.

# 9. What changed since the earlier review

| Earlier finding | Current assessment |
| --- | --- |
| Browser recovery worked according to the candidate. | Still candidate-reported; independent recorded evidence has not been supplied. |
| The workspace was not a Git repository, and the deployment was not tied to a commit. | Outdated. Public repository `main` matched the deployed `/version` on 2 December 2026. The version setting is evidence, not cryptographic proof. |
| Documentation incorrectly stated that spoken verification codes did not reach the model. | Corrected: spoken synthetic codes enter Voice Live processing and verification tool arguments. |
| Two-attempt and expiry behavior had not been established. | Direct synthetic API testing observed exhaustion after two wrong submissions. A code worked after 125 seconds and returned HTTP 404 after its issuer-reported 240-second expiry; 404 alone does not establish the reason. |
| Escalation was only described for a caller request. | Verification exhaustion now also requests escalation and distinguishes recorded from unconfirmed escalation. |
| Tests passed at the time of the earlier review. | On 2 December 2026, **83 .NET tests and 2 browser playback tests passed**, mostly against isolated components and mocks. |
| The phone, contract, receipt, unlock, ticket, restart and concurrency gaps remained. | These remain material limitations. |
| A private, schema-valid submission was not ready. | The repository is public by choice, which the challenge permits. The private draft still lacks the phone and reset URL; reviewer credentials have not been shared. |

References: [challenge and scoring](https://github.com/anujb-msft/voice-ai-interview-challenge), [mock contract](https://github.com/anujb-msft/voice-ai-interview-challenge/blob/main/docs/mock-contract.md), and [submission schema](https://github.com/anujb-msft/voice-ai-interview-challenge/blob/main/contracts/submission.schema.json).
