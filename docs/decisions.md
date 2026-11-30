# Decisions

- Target .NET 10.0.
- Use a custom .NET host and browser voice. The user retired the ACS toll-free integration; this deviates from the original callable-number requirement.
- Use direct model-based Voice Live sessions.
- No separate audio model deployment.
- Use 24 kHz PCM mono for browser audio and Voice Live.
- Keep assessment APIs behind interfaces and do not fabricate endpoints or success results.
