# Setup

This repository is a synthetic assessment preview, not production identity software. The active implementation uses browser voice, not the originally required inbound toll-free endpoint. See the [reviewer guide](assessment-review.md) for limitations and evidence.

## Prerequisites

- .NET 10 SDK and Node.js for the playback tests.
- For a live voice session only: an Azure Voice Live resource, an authorized identity, and a synthetic recovery API with a separate caller-accessible mock inbox and reset page.
- Obtain private service URLs and reviewer credentials through a secure channel. Do not commit credentials, inbox keys, passwords, reset links, audio, or logs.

## Build and isolated automated tests

From the repository root:

```powershell
dotnet build .\VoicePasswordReset.AzureAgent.slnx
dotnet test .\VoicePasswordReset.AzureAgent.slnx
node --test .\tests\VoicePasswordReset.Browser.Tests\voice-playback.test.js
```

Tests use fake recovery APIs, fake Voice Live transports, temporary local files, and loopback WebSockets. They do not require Azure credentials, call the deployed recovery service, or restart a live application. The original-contract and synthetic-provider tests cover different paths; a passing original-contract test does not establish that the synthetic service implements that contract.

## Runtime configuration

Provide settings as environment variables or through a secret store; `__` corresponds to `:` in .NET configuration. Never put actual secret values in tracked files.

| Setting | Purpose |
| --- | --- |
| `VoiceLive__Endpoint` | HTTPS Azure Voice Live endpoint. |
| `VoiceLive__Model`, `VoiceLive__Voice` | Optional model and voice overrides; defaults are `gpt-4o` and `en-US-Andrew:DragonHDLatestNeural`. |
| `BrowserVoice__AllowedOrigin` | Exact browser page origin, without a trailing slash; HTTPS except loopback HTTP. |
| `BrowserVoice__AccessToken` | High-entropy browser access code, generated from at least 32 cryptographically random bytes; supply via a secret store. |
| `SyntheticRecoveryApi__BaseUrl` | HTTPS base URL for the separately hosted synthetic recovery service. |
| `CallState__Path` | Optional private persistent state file. Without it, state is in memory. |
| `Deployment__Revision` | Non-secret deployment identifier returned by `/version`; use the deployed commit SHA for submission. |
| `AZURE_CLIENT_ID` | Optional user-assigned managed identity selection for Azure-hosted deployments. |

The browser endpoint is disabled unless both browser settings are configured. Local setup may use `http://localhost:5150` as its allowed origin and run:

```powershell
dotnet run --no-launch-profile --project .\src\VoicePasswordReset.Host\VoicePasswordReset.Host.csproj --urls http://localhost:5150
```

Open `/voice.html`. For local Azure authentication, sign in with Azure CLI and grant the identity access to the isolated Voice Live resource. The browser code protects access to potentially billable voice sessions; it is not user identity verification or a substitute for the mock inbox credential. Sessions are limited to five minutes and one active browser session per replica.

The original-contract provider is an alternative, not a simultaneous provider: configure `AssessmentApi__BaseUrl` and `AssessmentApi__ServiceCredential` together instead of `SyntheticRecoveryApi__BaseUrl`. `ResetApi__BaseUrl` configures the separate original-contract reset form and requires compatible API CORS; it is not the synthetic API's reset page.

## Synthetic journey and isolation

The caller supplies a synthetic account identifier to the voice agent. Separately, the caller uses the mock inbox's `X-Mock-Inbox-Key` to obtain the verification code, speaks the code, then retrieves and opens the reset link. The API's own reset UI handles password entry. After the caller reports submission, the voice backend checks session-level status. It never retrieves inbox messages or calls password completion.

Only a matching `RESET_CONFIRMED` is reported as a completed password reset; `RESET_NOT_CONFIRMED` does not mean failure, and the status does not establish an unlock or a receipt-bound ticket. Synthetic code speech reaches Voice Live processing and tool arguments. Never speak passwords or share inbox keys, reset URLs, or tokens with the agent; unsolicited speech may still reach audio processing.

When verification attempts are exhausted, the backend requests an escalation and reports whether it was recorded or remains unconfirmed. A verification HTTP 404 is reported as unavailable, not definitively expired. Live synthetic issuer tests reported a 240-second code lifetime, deliberately longer than the assessment's 120 seconds to allow time for inbox access.

For fault or restart testing, use an assessor-controlled isolated host, test account, and service instance. Do not terminate the live application or use another user's shared resource. The synthetic API documents in-memory session storage; app-side file persistence does not make the issuer durable. Synthetic background reconciliation, safe reconnect to a previous session, and multi-replica file-store coordination are not implemented.

## Deployment and cleanup

Use the approved Azure subscription and isolated resources. A user-assigned identity may provide Azure Voice Live and registry access; keep secret values in an appropriate secret store. A private deployment manifest should record the full source commit, image digest, environment, state mount, and `/health` and `/version` results without credentials or raw sensitive data. The version response is evidence of configuration, not cryptographic proof.

Stop only the local process or isolated deployment you started. Remove test accounts, secret-store entries, test state, and resources only with the owner's approval. Do not delete shared resources or release phone numbers as routine cleanup.
