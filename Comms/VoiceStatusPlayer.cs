namespace VoiceChatPlugin.VoiceChat;

internal readonly record struct VoiceSelfStatus(bool Muted, bool Deafened);

internal readonly record struct VoiceStatusPlayer(
    string Id,
    string Name,
    bool Local,
    bool? Muted,
    bool? Deafened,
    bool Speaking,
    float Level,
    bool Audible);
