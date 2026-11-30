namespace VoicePasswordReset.Integrations.Abstractions;

public sealed class AssessmentServiceNotConfiguredException(string service)
    : InvalidOperationException($"Assessment {service} API is not configured.");
