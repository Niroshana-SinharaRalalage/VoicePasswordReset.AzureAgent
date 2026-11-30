using System.Text.Json;
using VoicePasswordReset.Host.Media;

namespace VoicePasswordReset.Browser.Tests;

public sealed class BrowserMediaMessageTests
{
    [Fact]
    public void ParsesAndWritesAudioEnvelope()
    {
        using var metadata = JsonDocument.Parse("""
            {"kind":"AudioMetadata","audioMetadata":{"encoding":"PCM","sampleRate":24000,"channels":1}}
            """);
        var parsedMetadata = BrowserMediaMessageParser.ParseMetadata(metadata.RootElement);
        Assert.Equal(24000, parsedMetadata?.SampleRate);

        var bytes = new byte[] { 1, 2, 3, 4 };
        using var audio = JsonDocument.Parse(BrowserMediaMessageWriter.WriteAudioData(bytes));
        Assert.Equal("AudioData", audio.RootElement.GetProperty("kind").GetString());
        Assert.Equal(Convert.ToBase64String(bytes), audio.RootElement.GetProperty("audioData").GetProperty("data").GetString());
    }

    [Fact]
    public void RejectsMalformedAudioMetadataAndOddPcmPayloads()
    {
        using var malformedMetadata = JsonDocument.Parse("""
            {"kind":"AudioMetadata","audioMetadata":{"encoding":"PCM","sampleRate":"24000","channels":1}}
            """);
        using var malformedAudio = JsonDocument.Parse("""
            {"kind":"AudioData","audioData":{"data":"AQ==","silent":false}}
            """);

        Assert.Throws<JsonException>(() => BrowserMediaMessageParser.ParseMetadata(malformedMetadata.RootElement));
        Assert.Throws<JsonException>(() => BrowserMediaMessageParser.ParseAudioData(malformedAudio.RootElement));
    }
}
