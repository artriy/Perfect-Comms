using System;

namespace VoiceChatPlugin.VoiceChat;

internal readonly record struct VoiceStatusSession(int GameId, int Generation, int Host, int Local);

internal static class VoiceStatusRpc
{
    internal const int PayloadBytes = 2;
    private const byte Muted = 1;
    private const byte Deafened = 2;
    private const byte Shared = 4;
    private static VoiceStatusSyncTracker? _sync;

    internal static bool HasPendingRevocations => _sync?.HasPendingRevocations == true;

    internal static byte[] EncodePayload(byte playerId, VoiceSelfStatus? status) =>
        [playerId, status is { } value ? (byte)(Shared | (value.Muted ? Muted : 0) | (value.Deafened ? Deafened : 0)) : (byte)0];

    internal static bool TryDecodePayload(ReadOnlySpan<byte> payload, byte playerId, out VoiceSelfStatus? status)
    {
        status = null;
        if (playerId == byte.MaxValue || payload.Length != PayloadBytes || payload[0] != playerId) return false;
        byte flags = payload[1];
        if (flags == 0) return true;
        if ((flags & Shared) == 0 || (flags & ~(Shared | Muted | Deafened)) != 0) return false;
        status = new VoiceSelfStatus((flags & Muted) != 0, (flags & Deafened) != 0);
        return true;
    }

    internal static void Tick(VoiceGameStateSnapshot? snapshot, VoiceSelfStatus? shared, long nowMs)
    {
        var session = VoiceMembership.StatusSession;
        if (session.GameId == 0 || !VoiceJoinGuard.HasChannel(session.GameId))
        {
            Reset();
            return;
        }
        if (VoiceChatRoom.Current?.SnapshotGameId != session.GameId) snapshot = null;
        if (_sync == null && snapshot == null) return;
        var sync = _sync ??= new(VoiceMembership.CanExchangeVoice,
            static id => VoiceChatRoom.Current?.IsCompatibleVoicePeer(id) == true,
            static (id, body) => VoiceRpc.Send(id, VoiceRpcKind.Status, body));
        sync.Tick(session, snapshot, shared, nowMs);
    }

    internal static bool CanSend(VoiceRpcRoute route, PlayerControl player, PlayerControl target, byte[] payload)
    {
        var sync = _sync;
        if (sync == null || sync.Session != VoiceMembership.StatusSession || sync.Session.Host != route.Host ||
            player.Data == null || player.Data.Disconnected || player.Data.ClientId != route.Sender ||
            target.OwnerId != route.Target || target.Data == null || target.Data.Disconnected ||
            target.Data.ClientId != route.Target || target.isDummy || target.notRealPlayer) return false;
        return sync.IsBound(route.Target, target.PlayerId) && player.PlayerId == payload[0];
    }

    internal static void Receive(VoiceRpcRoute route, byte playerId, VoiceSelfStatus? status, long nowMs)
    {
        var sync = _sync;
        if (sync != null && sync.Session == VoiceMembership.StatusSession && sync.Session.Host == route.Host)
            sync.Receive(route.Sender, playerId, status, nowMs);
    }

    internal static VoiceSelfStatus? Get(int clientId, byte playerId, long nowMs)
    {
        var sync = _sync;
        return sync != null && sync.Session == VoiceMembership.StatusSession
            ? sync.Get(clientId, playerId, nowMs) : null;
    }

    internal static void Forget(int clientId) => _sync?.Forget(clientId);

    internal static void Reset() => _sync = null;
}
