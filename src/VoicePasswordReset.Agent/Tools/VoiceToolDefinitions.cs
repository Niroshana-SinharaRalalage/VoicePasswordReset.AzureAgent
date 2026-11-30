using System.Text.Json;
using Azure;
using Azure.AI.VoiceLive;

namespace VoicePasswordReset.Agent.Tools;

public static class VoiceToolDefinitions
{
    public static string NamespacedToolsJson => JsonSerializer.Serialize(new object[]
    {
        Tool("begin_recovery", "Start recovery for a synthetic username.", new { username = RequiredString("Synthetic account identifier.") }),
        Tool("submit_verification_code", "Submit one complete clarified verification code.", new { code = RequiredString("Six-digit synthetic verification code.") }),
        Tool("send_reset_link", "Request a reset link after server-side verification.", null),
        Tool("check_recovery_status", "Check authoritative recovery and reset status.", null),
        Tool("request_human_assistance", "Record a human assistance escalation.", null)
    });

    public static IReadOnlyList<VoiceLiveFunctionDefinition> CreateVoiceLiveFunctions()
    {
        using var document = JsonDocument.Parse(NamespacedToolsJson);
        return document.RootElement
            .EnumerateArray()
            .Select(tool => new VoiceLiveFunctionDefinition(
                tool.GetProperty("name").GetString()
                    ?? throw new InvalidOperationException("A voice tool is missing its name."))
            {
                Description = tool.GetProperty("description").GetString(),
                Parameters = BinaryData.FromString(tool.GetProperty("parameters").GetRawText())
            })
            .ToArray();
    }

    private static object Tool(string name, string description, object? properties)
    {
        var propertyObject = properties ?? new { };
        var required = properties is null
            ? Array.Empty<string>()
            : properties.GetType().GetProperties().Select(property => property.Name).ToArray();
        return new
        {
            type = "function",
            name,
            description,
            parameters = new
            {
                type = "object",
                properties = propertyObject,
                required,
                additionalProperties = false
            }
        };
    }

    private static object RequiredString(string description) => new { type = "string", description };
}
