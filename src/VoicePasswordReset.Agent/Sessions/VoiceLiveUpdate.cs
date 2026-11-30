namespace VoicePasswordReset.Agent.Sessions;

public abstract record VoiceLiveUpdate;

public sealed record VoiceLiveAudioDelta(byte[] Audio) : VoiceLiveUpdate;
public sealed record VoiceLiveAudioDone : VoiceLiveUpdate;
public sealed record VoiceLiveSpeechStarted : VoiceLiveUpdate;
public sealed record VoiceLiveResponseDone : VoiceLiveUpdate;
public sealed record VoiceLiveFunctionCallDone(
    string CallId,
    string Name,
    string Arguments) : VoiceLiveUpdate;

public sealed record VoiceLiveError : VoiceLiveUpdate;
