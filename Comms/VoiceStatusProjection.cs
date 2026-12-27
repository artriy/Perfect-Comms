using System;
using System.Collections.Generic;

namespace VoiceChatPlugin.VoiceChat;

internal readonly record struct VoiceStatusPeer(VoiceSelfStatus? Shared, float PlaybackLevel);

internal sealed class VoiceStatusProjection(
    Func<int, byte, long, VoiceStatusPeer?> peerStatus,
    Func<byte, VoiceGamePhase, VoiceIdentityPrivacyResolution> resolveIdentity)
{
    private sealed class Participant(VoicePlayerSnapshot player)
    {
        internal readonly int ClientId = player.ClientId;
        internal readonly string Name = player.PlayerName;
        internal readonly string DisplayName = VoiceObsRecordingIdentity.PlainName(player.PlayerName);
        internal readonly string Id = Guid.NewGuid().ToString("N");
        internal VoiceStatusPlayer State;
        internal bool CanPresentSpeech;
        internal long NextLevelMs;
    }

    private readonly Dictionary<byte, Participant> _participants = new();
    private VoiceStatusPlayer[] _published = [];
    private int _session;

    internal static bool HasRoster(VoiceGameStateSnapshot snapshot)
    {
        if (snapshot.Phase is VoiceGamePhase.Menu or VoiceGamePhase.Unknown) return false;
        if (snapshot.Phase != VoiceGamePhase.EndGame && (!snapshot.AuthenticatedRosterAvailable ||
            !snapshot.LiveLocalPlayerResolved || !snapshot.PlayerEnumerationCompleted || snapshot.RoutingRosterRetained))
            return false;
        for (int i = 0; i < snapshot.Players.Count; i++)
        {
            var player = snapshot.Players[i];
            if (player.PlayerId == snapshot.LocalPlayerId)
                return player.IsLocal && player.ClientId == snapshot.LocalClientId && IsParticipant(player);
        }
        return false;
    }

    private static bool IsParticipant(in VoicePlayerSnapshot player)
        => player.IsAuthenticatedClient && player.PlayerId != byte.MaxValue && player.ClientId >= 0 &&
           !player.Disconnected && !player.IsDummy;

    internal VoiceStatusPlayer[] Project(int session, VoiceGameStateSnapshot snapshot, VoiceLocalOverlayState local,
        IReadOnlyList<VoiceRemoteOverlayState> remotes, bool hiddenViewer, long nowMs)
    {
        if (session == 0 || hiddenViewer || !HasRoster(snapshot)) return Clear();
        if (_session != session)
        {
            Clear();
            _session = session;
        }

        Span<bool> active = stackalloc bool[256];
        active.Clear();
        if (!local.IsDeafened && local.SpeakerAvailable)
        {
            for (int i = 0; i < remotes.Count; i++)
            {
                var remote = remotes[i];
                if (remote.IsSpeaking && remote.IsAudible) active[remote.PlayerId] = true;
            }
        }

        Span<VoiceSelfStatus?> statuses = stackalloc VoiceSelfStatus?[256];
        Span<float> levels = stackalloc float[256];
        Span<bool> present = stackalloc bool[256];
        levels.Clear();
        present.Clear();
        int count = 0;
        var players = snapshot.Players;
        for (int i = 0; i < players.Count; i++)
        {
            var player = players[i];
            if (!IsParticipant(player)) continue;
            byte id = player.PlayerId;
            VoiceSelfStatus? status;
            float level = 0f;
            if (player.IsLocal)
            {
                if (id != snapshot.LocalPlayerId) return Clear();
                status = new VoiceSelfStatus(local.IsMuted, local.IsDeafened);
                if (local.IsSpeaking && local.MicrophoneAvailable && !local.IsMuted && !local.IsDeafened)
                    level = local.Level;
            }
            else
            {
                if (peerStatus(player.ClientId, id, nowMs) is not { } peer) continue;
                status = peer.Shared;
                if (active[id]) level = peer.PlaybackLevel;
            }

            var identity = resolveIdentity(id, snapshot.Phase);
            if (identity.Decision is VoiceIdentityPrivacyDecision.HideAllForViewer or VoiceIdentityPrivacyDecision.DimAll)
                return Clear();
            if (identity.HasConcretePresentation && identity.PresentationPlayerId is byte target &&
                float.IsFinite(level) && level > 0f && !VoiceProximityCalculator.IsUnavailableTarget(player))
                levels[target] = Math.Max(levels[target], Math.Min(1f, level));

            bool visible = identity.Decision == VoiceIdentityPrivacyDecision.Normal && identity.PresentationPlayerId == id &&
                           (player.IsVisible || snapshot.Phase == VoiceGamePhase.EndGame);
            if (!visible && snapshot.Phase != VoiceGamePhase.Tasks) continue;
            if (!_participants.TryGetValue(id, out var participant) || participant.ClientId != player.ClientId ||
                (visible && participant.Name != player.PlayerName))
            {
                if (!visible) continue;
                _participants[id] = participant = new Participant(player);
            }
            if (present[id]) return Clear();
            present[id] = true;
            statuses[id] = status;
            participant.CanPresentSpeech = visible;
            count++;
        }

        if (_participants.Count != count)
            foreach (byte id in _participants.Keys)
                if (!present[id]) _participants.Remove(id);

        bool changed = _published.Length != count;
        foreach (var (id, participant) in _participants)
        {
            var status = statuses[id];
            float level = participant.CanPresentSpeech ? levels[id] : 0f;
            bool speaking = level > 0f;
            if (speaking && participant.State.Speaking && nowMs < participant.NextLevelMs)
                level = participant.State.Level;
            else if (speaking)
                participant.NextLevelMs = nowMs + 100;
            var state = new VoiceStatusPlayer(participant.Id, participant.DisplayName, id == snapshot.LocalPlayerId,
                status?.Muted, status?.Deafened, speaking, level, speaking);
            changed |= state != participant.State;
            participant.State = state;
        }
        if (!changed) return _published;
        var next = new VoiceStatusPlayer[count];
        int index = 0;
        foreach (var participant in _participants.Values) next[index++] = participant.State;
        return _published = next;
    }

    internal VoiceStatusPlayer[] Clear()
    {
        _participants.Clear();
        return _published = [];
    }
}
