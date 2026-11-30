# VoicePasswordReset.AzureAgent

Independent .NET 10 browser voice implementation of the password-reset assessment using Azure Voice Live.

## Status

- The protected browser voice page connects to Voice Live and the supplied synthetic recovery API.
- The agent starts recovery, verifies a caller-supplied code, requests a reset link, and supports caller-requested or verification-exhausted escalation. It does not read the inbox or submit a password.
- The caller accesses the keyed mock inbox separately. The agent checks session-level reset confirmation after submission. The user reports that the complete browser journey worked; independent recorded evidence is not included.
- The user chose to retire the ACS toll-free path. Browser-only access is a deviation from the original assessment's callable toll-free requirement.
- The original assessment API adapter and separate reset form remain available but require their own configuration.
- Synthetic codes spoken by the caller enter Voice Live processing and verification tool arguments. Passwords must be entered privately, not spoken; unsolicited speech may still reach audio processing. The agent does not retrieve inbox contents or intentionally log codes, passwords, reset tokens, or audio.

## Delivery plan

See the [reviewer guide](docs/assessment-review.md) for architecture, evidence, assessment deviations, and suggested improvements. See [setup](docs/setup.md) for commands, configuration, isolated testing, and cleanup.

## Run

```powershell
dotnet restore
dotnet build
dotnet test
node --test tests\VoicePasswordReset.Browser.Tests\voice-playback.test.js
dotnet run --project src/VoicePasswordReset.Host
```
