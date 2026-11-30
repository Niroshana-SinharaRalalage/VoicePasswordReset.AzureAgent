# Architecture

The host provides a protected browser WebSocket that bridges bidirectional 24 kHz mono PCM audio with one isolated Voice Live session per browser session. The existing JSON audio envelopes remain unchanged for the browser client. The ACS toll-free path has been retired; this is a deviation from the original assessment's callable-number requirement.

Trust boundaries:

- Voice Live receives speech and allow-listed tool calls only.
- The tool dispatcher uses a server-bound call context for recovery and ticket operations.
- The selected synthetic recovery API starts and verifies recovery, requests reset links, and accepts caller-requested escalations. The original assessment API adapter remains separately configurable.
- The caller accesses the keyed mock inbox and the synthetic API's reset UI separately; the agent does not retrieve inbox content or submit passwords.
- File-backed session state retains opaque operation IDs when `CallState:Path` is configured; it supports one active host instance. Synthetic reset confirmation uses the recovery session status endpoint, without an unlock assertion or background reconciliation.
- The application avoids intentionally logging passwords, reset URLs/tokens, verification codes, and service credentials. Service-side logging and retention require separate review.
