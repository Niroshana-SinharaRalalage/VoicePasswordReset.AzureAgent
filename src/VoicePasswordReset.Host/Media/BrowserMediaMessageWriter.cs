using System.Text.Json;

namespace VoicePasswordReset.Host.Media;

public static class BrowserMediaMessageWriter
{
    public static string WriteAudioData(byte[] pcm, string? timestamp = null)
    {
        ArgumentNullException.ThrowIfNull(pcm);
        if (pcm.Length == 0 || pcm.Length % 2 != 0)
            throw new ArgumentException("PCM audio must contain complete 16-bit samples.", nameof(pcm));

        var envelope = new Dictionary<string, object?>
        {
            ["kind"] = "AudioData",
            ["audioData"] = new
            {
                timestamp = timestamp ?? DateTimeOffset.UtcNow.ToString("O"),
                data = Convert.ToBase64String(pcm),
                silent = false
            }
        };
        return JsonSerializer.Serialize(envelope);
    }

    public static string WriteStopAudio() =>
        JsonSerializer.Serialize(new { kind = "StopAudio" });
}
