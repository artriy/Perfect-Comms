namespace VoiceChatPlugin.VoiceChat;

internal struct VoiceStatusPlayback
{
    private byte? _routed;
    private bool _sampled;

    internal void SetRoute(byte playerId, bool audible)
    {
        if (!audible || _routed != playerId) _sampled = false;
        _routed = audible ? playerId : null;
    }

    internal void ObserveLevel() => _sampled = _routed.HasValue;

    internal readonly bool HasLevel(byte playerId) => _sampled && _routed == playerId;
}
