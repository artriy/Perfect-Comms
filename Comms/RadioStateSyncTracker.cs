using System;
using System.Collections.Generic;

namespace VoiceChatPlugin.VoiceChat;

internal sealed class RemoteRadioStates
{
    private const int LifetimeMs = 3 * VoiceRadioStateRpc.HeartbeatMs;
    private readonly Dictionary<int, (byte PlayerId, VoiceRadioState State, long ExpiresAt)> _active = new();

    internal void Receive(int clientId, byte playerId, VoiceRadioState state, long nowMs)
    {
        if (state.IsActive) _active[clientId] = (playerId, state, nowMs + LifetimeMs);
        else _active.Remove(clientId);
    }

    internal VoiceRadioState Get(int clientId, byte playerId, long nowMs)
    {
        if (!_active.TryGetValue(clientId, out var radio)) return VoiceRadioState.None;
        if (radio.PlayerId == playerId && nowMs < radio.ExpiresAt) return radio.State;
        _active.Remove(clientId);
        return VoiceRadioState.None;
    }

    internal void Forget(int clientId) => _active.Remove(clientId);
    internal void Clear() => _active.Clear();
}

internal sealed class RadioStateSyncTracker
{
    private readonly SuccessfulSendGate _sendGate;
    private byte _lastPlayerId = byte.MaxValue;
    private VoiceRadioState _lastState = VoiceRadioState.None;

    internal RadioStateSyncTracker(TimeSpan failedRetry, TimeSpan heartbeatInterval)
        => _sendGate = new SuccessfulSendGate(failedRetry, heartbeatInterval);

    internal byte LastPlayerId => _lastPlayerId;
    internal VoiceTeamRadioChannel LastChannel => _lastState.Channel;
    internal string LastManagedKey => _lastState.ManagedKey;
    internal VoiceRadioState LastState => _lastState;

    internal bool ShouldAttempt(
        byte playerId,
        VoiceTeamRadioChannel channel,
        DateTime nowUtc)
        => ShouldAttempt(playerId, VoiceRadioState.BuiltIn(channel), nowUtc);

    internal bool ShouldAttempt(
        byte playerId,
        VoiceRadioState state,
        DateTime nowUtc)
    {
        state = state.Normalize();
        var changed = playerId != _lastPlayerId || state != _lastState;
        return _sendGate.CanAttempt(nowUtc, force: changed);
    }

    internal void RecordAttempt(
        byte playerId,
        VoiceTeamRadioChannel channel,
        DateTime nowUtc,
        bool sent)
        => RecordAttempt(playerId, VoiceRadioState.BuiltIn(channel), nowUtc, sent);

    internal void RecordAttempt(
        byte playerId,
        VoiceRadioState state,
        DateTime nowUtc,
        bool sent)
    {
        _sendGate.RecordAttempt(nowUtc, sent);
        if (!sent) return;

        _lastPlayerId = playerId;
        _lastState = state.Normalize();
    }

    internal void Reset()
    {
        _lastPlayerId = byte.MaxValue;
        _lastState = VoiceRadioState.None;
        _sendGate.Reset();
    }
}
