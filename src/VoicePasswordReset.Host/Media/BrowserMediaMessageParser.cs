using System.Text.Json;

namespace VoicePasswordReset.Host.Media;

public sealed record BrowserAudioMetadata(string Encoding, int SampleRate, int Channels, int? Length);
public sealed record BrowserAudioData(byte[] Data, bool Silent);

public static class BrowserMediaMessageParser
{
    public static BrowserAudioMetadata? ParseMetadata(JsonElement root)
    {
        if (!TryGetKind(root, out var kind) || kind != "AudioMetadata")
            return null;

        if (!root.TryGetProperty("audioMetadata", out var metadata) ||
            metadata.ValueKind != JsonValueKind.Object)
            throw new JsonException("Browser audio metadata is missing or invalid.");

        if (!metadata.TryGetProperty("encoding", out var encodingElement) ||
            encodingElement.ValueKind != JsonValueKind.String ||
            !metadata.TryGetProperty("sampleRate", out var sampleRateElement) ||
            sampleRateElement.ValueKind != JsonValueKind.Number ||
            !sampleRateElement.TryGetInt32(out var sampleRate) ||
            !metadata.TryGetProperty("channels", out var channelsElement) ||
            channelsElement.ValueKind != JsonValueKind.Number ||
            !channelsElement.TryGetInt32(out var channels))
            throw new JsonException("Browser audio metadata fields are invalid.");

        int? length = null;
        if (metadata.TryGetProperty("length", out var lengthElement))
        {
            if (lengthElement.ValueKind != JsonValueKind.Number ||
                !lengthElement.TryGetInt32(out var parsedLength) ||
                parsedLength < 0)
                throw new JsonException("Browser audio metadata length is invalid.");
            length = parsedLength;
        }

        return new BrowserAudioMetadata(encodingElement.GetString()!, sampleRate, channels, length);
    }

    public static BrowserAudioData? ParseAudioData(JsonElement root)
    {
        if (!TryGetKind(root, out var kind) || kind != "AudioData")
            return null;
        if (!root.TryGetProperty("audioData", out var audio) ||
            audio.ValueKind != JsonValueKind.Object ||
            !audio.TryGetProperty("data", out var dataElement) ||
            dataElement.ValueKind != JsonValueKind.String)
            throw new JsonException("Browser audio data is missing or invalid.");

        byte[] data;
        try
        {
            data = Convert.FromBase64String(dataElement.GetString()!);
        }
        catch (FormatException exception)
        {
            throw new JsonException("Browser audio data is not valid base64.", exception);
        }

        if (data.Length > 1024 * 1024 || data.Length % 2 != 0)
            throw new JsonException("Browser PCM audio data has an invalid size.");

        var silent = false;
        if (audio.TryGetProperty("silent", out var silentElement))
        {
            if (silentElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new JsonException("Browser audio silence flag is invalid.");
            silent = silentElement.GetBoolean();
        }

        return new BrowserAudioData(data, silent);
    }

    public static bool TryGetKind(JsonElement root, out string kind)
    {
        kind = string.Empty;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("kind", out var kindElement) ||
            kindElement.ValueKind != JsonValueKind.String)
            return false;

        kind = kindElement.GetString()!;
        return true;
    }
}
