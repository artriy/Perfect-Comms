using System;
using System.Collections.Generic;

namespace VoiceChatPlugin.VoiceChat;

internal sealed class VoiceRpcTraffic
{
    private const int MaxPeers = 127;
    private const int MaxPendingPerPeer = 3;
    private const int MaxPendingBytes = 256 * 1024;
    internal const int AssemblyLifetimeMs = 5000;
    private readonly Dictionary<int, Peer> _peers = new();
    private readonly Budget _total = new(true);
    private int _pendingBytes;
    private long _nextPrune;

    private sealed class Peer
    {
        internal readonly Budget Budget = new(false);
        internal readonly Dictionary<uint, Assembly> Pending = new();
        internal uint Sent;
        internal uint SentStatus;
        internal uint LastStatus;
        internal uint Highest;
        internal uint LastRadio;
        internal uint LastSnapshot;
        internal uint LastSessionSignal;
        internal ulong Received;

        internal bool Stale(VoiceRpcPacket packet)
        {
            int distance = unchecked((int)(Highest - packet.Sequence));
            if (Highest != 0 && distance >= 0 && (distance >= 64 || (Received & (1UL << distance)) != 0)) return true;
            uint last = packet.Kind switch
            {
                VoiceRpcKind.Radio => LastRadio,
                VoiceRpcKind.SettingsSnapshot => LastSnapshot,
                _ => 0
            };
            return last != 0 && unchecked((int)(packet.Sequence - last)) <= 0;
        }

        internal void Retire(uint sequence)
        {
            int advance = unchecked((int)(sequence - Highest));
            if (Highest == 0 || advance > 0)
            {
                Received = Highest == 0 || advance >= 64 ? 1 : (Received << advance) | 1;
                Highest = sequence;
            }
            else if (advance > -64) Received |= 1UL << -advance;
        }

        internal void MarkReceived(VoiceRpcPacket packet)
        {
            Retire(packet.Sequence);
            if (packet.Kind == VoiceRpcKind.Radio) LastRadio = packet.Sequence;
            if (packet.Kind == VoiceRpcKind.SettingsSnapshot) LastSnapshot = packet.Sequence;
        }
    }

    private sealed class Assembly(VoiceRpcPacket packet, long now)
    {
        internal readonly VoiceRpcPacket First = packet;
        internal readonly byte[] Bytes = new byte[packet.Length];
        internal readonly long Deadline = now + AssemblyLifetimeMs;
        internal uint Parts;
    }

    private sealed class Budget(bool aggregate)
    {
        private readonly Bucket _signaling = aggregate ? new(192, 128 * 1024) : new(48, 40 * 1024);
        private readonly Bucket _settings = aggregate ? new(160, 144 * 1024) : new(16, 16 * 1024);
        private readonly Bucket _radio = aggregate ? new(160, 112 * 1024) : new(20, 12 * 1024);
        private readonly Bucket _status = aggregate ? new(160, 5120) : new(4, 128);

        internal Bucket For(VoiceRpcKind kind) => kind switch
        {
            VoiceRpcKind.Signal => _signaling,
            VoiceRpcKind.Radio => _radio,
            VoiceRpcKind.Status => _status,
            _ => _settings
        };
    }

    private sealed class Bucket(int packetsPerSecond, int bytesPerSecond)
    {
        private long _last;
        private long _packets = packetsPerSecond * 1000L;
        private long _bytes = bytesPerSecond * 1000L;

        internal bool Available(int packets, int bytes, long now)
        {
            if (now > _last)
            {
                long elapsed = Math.Min(now - _last, 1000);
                _last = now;
                _packets = Math.Min(packetsPerSecond * 1000L, _packets + elapsed * packetsPerSecond);
                _bytes = Math.Min(bytesPerSecond * 1000L, _bytes + elapsed * bytesPerSecond);
            }
            return _packets >= packets * 1000L && _bytes >= bytes * 1000L;
        }

        internal void Spend(int packets, int bytes)
        {
            _packets -= packets * 1000L;
            _bytes -= bytes * 1000L;
        }
    }

    private bool Reserve(int id, VoiceRpcKind kind, int count, int bytes, long now, out Peer peer)
    {
        if (!_peers.TryGetValue(id, out peer!))
        {
            if (id < 0 || _peers.Count >= MaxPeers) return false;
            _peers.Add(id, peer = new Peer());
        }
        var individual = peer.Budget.For(kind);
        var all = _total.For(kind);
        if (!individual.Available(count, bytes, now) || !all.Available(count, bytes, now)) return false;
        individual.Spend(count, bytes);
        all.Spend(count, bytes);
        return true;
    }

    internal bool BeginSend(int target, VoiceRpcKind kind, int length, long now, out uint sequence)
    {
        sequence = 0;
        if (!VoiceRpcPacket.ValidLength(kind, length)) return false;
        int count = VoiceRpcPacket.FragmentCount(length);
        if (!Reserve(target, kind, count, length + count * VoiceRpcPacket.HeaderBytes, now, out var peer)) return false;
        ref uint counter = ref (kind == VoiceRpcKind.Status ? ref peer.SentStatus : ref peer.Sent);
        if (++counter == 0) counter = 1;
        sequence = counter;
        return true;
    }

    internal bool AcceptStatus(VoiceRpcRoute route, ReadOnlySpan<byte> bytes, byte playerId, long now,
        out VoiceSelfStatus? status)
    {
        status = null;
        if (!VoiceRpcPacket.TryRead(bytes, route, out var packet) || packet.Kind != VoiceRpcKind.Status ||
            !Reserve(route.Sender, packet.Kind, 1, bytes.Length, now, out var peer) ||
            (peer.LastStatus != 0 && unchecked((int)(packet.Sequence - peer.LastStatus)) <= 0) ||
            !VoiceStatusRpc.TryDecodePayload(bytes[VoiceRpcPacket.HeaderBytes..], playerId, out status)) return false;
        peer.LastStatus = packet.Sequence;
        return true;
    }

    internal bool AcceptSignal(VoiceRpcRoute route, ReadOnlySpan<byte> bytes, long now,
        out SignalMsgType type, out byte[] payload)
    {
        type = default;
        payload = Array.Empty<byte>();
        if (!TryAssemble(route, bytes, now, out var peer, out var packet, out var frame) ||
            packet.Kind != VoiceRpcKind.Signal || !AmongUsRpcSignaling.TryParse(frame, out type, out payload))
            return false;
        if (type is SignalMsgType.Hello or SignalMsgType.Bye)
        {
            if (peer.LastSessionSignal != 0 && unchecked((int)(packet.Sequence - peer.LastSessionSignal)) <= 0)
                return false;
            if (type == SignalMsgType.Hello
                ? !SignalPayload.TryReadHello(payload, out _, out _, out _)
                : !SignalPayload.TryReadControl(payload, out _, out _)) return false;
            peer.LastSessionSignal = packet.Sequence;
        }
        peer.Retire(packet.Sequence);
        return true;
    }

    internal bool Accept(VoiceRpcRoute route, ReadOnlySpan<byte> bytes, long now, out VoiceRpcKind kind,
        out byte[] body, Guid expectedReply = default)
    {
        kind = default;
        if (!TryAssemble(route, bytes, now, out var peer, out var packet, out body)) return false;
        if (packet.Kind == VoiceRpcKind.SettingsSnapshot &&
            (!VoiceOfficialGuest.TryReadHeader(body, route.Mode, out var reply, out _) ||
             reply != Guid.Empty && reply != expectedReply))
        {
            body = Array.Empty<byte>();
            return false;
        }
        peer.MarkReceived(packet);
        kind = packet.Kind;
        return true;
    }

    private bool TryAssemble(VoiceRpcRoute route, ReadOnlySpan<byte> bytes, long now, out Peer peer,
        out VoiceRpcPacket packet, out byte[] body)
    {
        peer = null!;
        body = Array.Empty<byte>();
        if (!VoiceRpcPacket.TryRead(bytes, route, out packet) || packet.Kind == VoiceRpcKind.Status ||
            !Reserve(route.Sender, packet.Kind, 1, bytes.Length, now, out peer) || peer.Stale(packet)) return false;
        var chunk = bytes[VoiceRpcPacket.HeaderBytes..];
        if (peer.Pending.TryGetValue(packet.Sequence, out var pending))
        {
            if (pending.First.Kind != packet.Kind || pending.First.Length != packet.Length || pending.Deadline <= now)
            {
                Remove(peer, pending);
                return false;
            }
        }
        else if (packet.Count == 1)
        {
            body = chunk.ToArray();
            return true;
        }
        else
        {
            if (now >= _nextPrune)
            {
                _nextPrune = now + 250;
                foreach (var other in _peers.Values)
                    foreach (var part in other.Pending.Values)
                        if (part.Deadline <= now || other.Stale(part.First)) Remove(other, part);
            }
            if (peer.Pending.Count >= MaxPendingPerPeer || _pendingBytes + packet.Length > MaxPendingBytes) return false;
            pending = new Assembly(packet, now);
            peer.Pending.Add(packet.Sequence, pending);
            _pendingBytes += packet.Length;
        }
        uint bit = 1u << packet.Index;
        var destination = pending.Bytes.AsSpan(packet.Offset, packet.BodyBytes);
        if ((pending.Parts & bit) != 0)
        {
            if (!chunk.SequenceEqual(destination)) Remove(peer, pending);
            return false;
        }
        chunk.CopyTo(destination);
        pending.Parts |= bit;
        if (pending.Parts != (1u << packet.Count) - 1) return false;
        Remove(peer, pending, retire: false);
        body = pending.Bytes;
        return true;
    }

    private void Remove(Peer peer, Assembly pending, bool retire = true)
    {
        if (retire) peer.Retire(pending.First.Sequence);
        peer.Pending.Remove(pending.First.Sequence);
        _pendingBytes -= pending.Bytes.Length;
    }

    internal void Forget(int id)
    {
        if (!_peers.Remove(id, out var peer)) return;
        foreach (var pending in peer.Pending.Values) _pendingBytes -= pending.Bytes.Length;
    }
}
