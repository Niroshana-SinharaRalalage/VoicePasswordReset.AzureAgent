namespace VoicePasswordReset.Agent.Sessions;

public sealed class VoiceLiveOptions
{
    public const string SectionName = "VoiceLive";
    public string Endpoint { get; init; } = string.Empty;
    public string Model { get; init; } = "gpt-4o";
    public string Voice { get; init; } = "en-US-Andrew:DragonHDLatestNeural";
    public int InputAudioSamplingRate { get; init; } = 24000;
}
