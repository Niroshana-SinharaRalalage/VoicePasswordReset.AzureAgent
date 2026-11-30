using Azure.AI.VoiceLive;
using VoicePasswordReset.Agent.Prompts;
using VoicePasswordReset.Agent.Tools;

namespace VoicePasswordReset.Agent.Sessions;

public static class VoiceLiveSessionConfiguration
{
    public static VoiceLiveSessionOptions Create(VoiceLiveOptions options, string callContextId, bool syntheticProvider = false)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(callContextId);

        if (string.IsNullOrWhiteSpace(options.Model))
            throw new InvalidOperationException("VoiceLive:Model must be configured.");
        if (string.IsNullOrWhiteSpace(options.Voice))
            throw new InvalidOperationException("VoiceLive:Voice must be configured.");
        if (options.InputAudioSamplingRate is not (8000 or 16000 or 24000))
            throw new InvalidOperationException("VoiceLive:InputAudioSamplingRate must be 8000, 16000, or 24000 Hz.");

        var sessionOptions = new VoiceLiveSessionOptions
        {
            Model = options.Model,
            Instructions = syntheticProvider ? PasswordResetAgentPrompt.SyntheticText : PasswordResetAgentPrompt.Text,
            Voice = new AzureStandardVoice(options.Voice),
            InputAudioFormat = InputAudioFormat.Pcm16,
            OutputAudioFormat = OutputAudioFormat.Pcm16,
            InputAudioSamplingRate = options.InputAudioSamplingRate,
            TurnDetection = new ServerVadTurnDetection
            {
                CreateResponse = true,
                InterruptResponse = true,
                AutoTruncate = true
            },
            AllowParallelToolCalls = false
        };

        sessionOptions.Modalities.Clear();
        sessionOptions.Modalities.Add(InteractionModality.Text);
        sessionOptions.Modalities.Add(InteractionModality.Audio);
        sessionOptions.Metadata.Add("callContextId", callContextId);
        foreach (var function in VoiceToolDefinitions.CreateVoiceLiveFunctions())
            sessionOptions.Tools.Add(function);

        return sessionOptions;
    }
}
