using System;
using System.Collections.Generic;

namespace VoiceChatPlugin.VoiceChat;

internal sealed class VoiceStatusSyncTracker(
    Func<int, bool> canExchange,
    Func<int, bool> compatible,
    Func<int, byte[], bool> send)
{
    private const int RefreshMs = 3000;
    private const int ExpiryMs = 10000;
    private const int RetryMs = 500;
    private readonly Dictionary<int, Peer> _peers = new();
    private byte _localPlayerId = byte.MaxValue;
    internal VoiceStatusSession Session { get; private set; }

    internal bool HasPendingRevocations
    {
        get
        {
            foreach (var peer in _peers.Values)
                if (peer.Published.HasValue) return true;
            return false;
        }
    }

    private sealed class Peer(byte playerId)
    {
        internal readonly byte PlayerId = playerId;
        internal bool Live;
        internal VoiceSelfStatus? Received;
        internal long ExpiresAt;
        internal VoiceSelfStatus? Published;
        internal long LastSuccess;
        internal long RefreshAt;
        internal long RetryAt;
    }

    internal void Tick(VoiceStatusSession session, VoiceGameStateSnapshot? snapshot, VoiceSelfStatus? shared, long nowMs)
    {
        if (session != Session)
        {
            _peers.Clear();
            Session = session;
            _localPlayerId = byte.MaxValue;
        }

        foreach (var peer in _peers.Values) peer.Live = false;
        if (snapshot != null && snapshot.LocalClientId == session.Local && snapshot.HostClientId == session.Host &&
            snapshot.Phase != VoiceGamePhase.EndGame && VoiceStatusProjection.HasRoster(snapshot))
        {
            if (_localPlayerId != snapshot.LocalPlayerId)
            {
                _peers.Clear();
                _localPlayerId = snapshot.LocalPlayerId;
            }
            var players = snapshot.Players;
            for (int i = 0; i < players.Count; i++)
            {
                var player = players[i];
                int id = player.ClientId;
                if (id < 0 || id == Session.Local || player.IsLocal) continue;
                if (!IsLive(player) || player.PlayerId == _localPlayerId || !canExchange(id))
                {
                    Forget(id);
                    continue;
                }
                if (_peers.TryGetValue(id, out var peer) && peer.PlayerId != player.PlayerId)
                {
                    Forget(id);
                    peer = null;
                }
                if (!compatible(id)) continue;
                if (peer == null) _peers.Add(id, peer = new Peer(player.PlayerId));
                peer.Live = true;
            }
        }

        byte[]? payload = null;
        foreach (var (id, peer) in _peers)
        {
            if (!peer.Live)
            {
                peer.Received = null;
                if (peer.Published == null || nowMs - peer.LastSuccess >= ExpiryMs || !canExchange(id))
                {
                    Forget(id);
                    continue;
                }
                peer.RefreshAt = nowMs;
                if (shared.HasValue) continue;
            }
            if (nowMs < peer.RetryAt || (shared == peer.Published &&
                (!shared.HasValue || nowMs < peer.RefreshAt))) continue;
            payload ??= VoiceStatusRpc.EncodePayload(_localPlayerId, shared);
            if (!send(id, payload))
            {
                if (!shared.HasValue && nowMs - peer.LastSuccess >= ExpiryMs) peer.Published = null;
                peer.RetryAt = nowMs + RetryMs;
                continue;
            }
            peer.Published = shared;
            peer.LastSuccess = nowMs;
            peer.RefreshAt = nowMs + RefreshMs;
            peer.RetryAt = 0;
        }
    }

    private static bool IsLive(in VoicePlayerSnapshot player) => player.IsAuthenticatedClient &&
        player.PlayerId != byte.MaxValue && !player.Disconnected && !player.IsDummy;

    internal bool IsBound(int clientId, byte playerId) =>
        _peers.TryGetValue(clientId, out var peer) && peer.PlayerId == playerId;

    internal void Receive(int clientId, byte playerId, VoiceSelfStatus? status, long nowMs)
    {
        if (!_peers.TryGetValue(clientId, out var peer) || peer.PlayerId != playerId || !peer.Live) return;
        peer.Received = status;
        peer.ExpiresAt = nowMs + ExpiryMs;
    }

    internal VoiceSelfStatus? Get(int clientId, byte playerId, long nowMs) =>
        _peers.TryGetValue(clientId, out var peer) && peer.PlayerId == playerId && nowMs < peer.ExpiresAt
            ? peer.Received : null;

    internal void Forget(int clientId) => _peers.Remove(clientId);
}
