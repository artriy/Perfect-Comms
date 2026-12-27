using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace VoiceChatPlugin.VoiceChat;

internal sealed class VoiceRoster
{
    private const byte Schema = 2;
    private const int HeaderBytes = 15;
    private const int SeatBytes = 5;
    private const int MaxSeats = 127;
    internal const int MaxBytes = HeaderBytes + SeatBytes * MaxSeats;
    private readonly Dictionary<int, bool> _seats = new();
    private HashSet<int>? _handoffCandidates;
    private HashSet<int>? _admissionsDuringHandoff;
    private byte[]? _broadcastSnapshot;
    private readonly HashSet<int> _delivered = new();
    internal bool NeedsFullSnapshot { get; private set; }
    internal Dictionary<int, bool>.KeyCollection Installed => _seats.Keys;
    internal int Revision { get; private set; }
    internal bool Required { get; private set; } = true;
    internal int HostId { get; private set; } = -1;
    internal bool Includes(int id) => _seats.ContainsKey(id);
    internal bool Active(int id) => _seats.TryGetValue(id, out bool confirmed) && confirmed;
    internal bool CanConfirm(int id) => Includes(id) || _handoffCandidates?.Contains(id) == true;
    internal bool HasPending => _seats.ContainsValue(false);

    internal bool CanRequestFrom(VoiceNetworkMode mode, int host, int local, bool observed) =>
        host >= 0 && local >= 0 && host != local && mode switch
        {
            VoiceNetworkMode.Reactor => true,
            VoiceNetworkMode.Registered => Active(host),
            VoiceNetworkMode.Standalone => Active(host) || observed,
            _ => false
        };

    internal bool CanUseLocalRules(VoiceNetworkMode mode, bool hadHostSettings) =>
        mode == VoiceNetworkMode.Standalone && HostId < 0 && !hadHostSettings;

    internal void NoteTargetedSnapshot(int id, ReadOnlySpan<byte> body)
    {
        if (_broadcastSnapshot == null || body.SequenceEqual(_broadcastSnapshot)) return;
        _delivered.Remove(id);
        NeedsFullSnapshot = true;
    }

    internal bool DeliverSnapshot(byte[] payload, bool pendingOnly, Func<int, byte[], bool> send)
    {
        if (_delivered.Count != 0 && !payload.AsSpan().SequenceEqual(_broadcastSnapshot))
            _delivered.Clear();

        bool complete = true;
        foreach (int id in Installed)
        {
            if (id == HostId || (pendingOnly && Active(id)) || _delivered.Contains(id)) continue;
            if (send(id, payload)) _delivered.Add(id);
            else complete = false;
        }
        _broadcastSnapshot = payload;
        NeedsFullSnapshot = !complete && !pendingOnly;
        if (complete) _delivered.Clear();
        return complete;
    }

    internal void RemoveDeparted(int id)
    {
        _handoffCandidates?.Remove(id);
        _admissionsDuringHandoff?.Remove(id);
        if (_seats.Remove(id)) Revision++;
    }

    internal bool CanReplace(VoiceRoster previous)
    {
        if (HostId != previous.HostId || Revision > previous.Revision) return true;
        if (Revision < previous.Revision || Required != previous.Required || _seats.Count != previous._seats.Count)
            return false;
        foreach (var (id, active) in _seats)
            if (!previous._seats.TryGetValue(id, out bool prior) || active != prior) return false;
        return true;
    }

    internal void Promote(int id, bool reactor, bool wasGuest)
    {
        _handoffCandidates?.Clear();
        _admissionsDuringHandoff = wasGuest && !reactor && (HostId < 0 || !Required) ? new() : null;
        HostId = id;
        Required |= reactor;
        _seats[id] = true;
        Revision++;
    }

    internal void ReconcileClients(HashSet<int> present, bool inLobby)
    {
        if (!present.Contains(HostId)) return;
        if (_admissionsDuringHandoff != null)
        {
            foreach (int id in present)
                if (!Includes(id) && !_admissionsDuringHandoff.Contains(id))
                    (_handoffCandidates ??= new()).Add(id);
            _admissionsDuringHandoff = null;
        }
        else if (inLobby) _handoffCandidates?.IntersectWith(present);

        if (!inLobby) return;
        foreach (int id in Installed)
            if (!present.Contains(id)) Admit(id, false);
    }

    internal void Admit(int id, bool installed)
    {
        if (id < 0 || id == HostId) return;
        _admissionsDuringHandoff?.Add(id);
        _handoffCandidates?.Remove(id);
        if (installed ? _seats.Count < MaxSeats && _seats.TryAdd(id, false) : _seats.Remove(id))
            Revision++;
    }

    internal bool Confirm(int id)
    {
        if (!_seats.TryGetValue(id, out bool confirmed) &&
            (_seats.Count >= MaxSeats || _handoffCandidates?.Remove(id) != true)) return false;
        if (confirmed) return true;
        _seats[id] = true;
        Revision++;
        return true;
    }

    internal bool SetRequired(bool required, bool reactor, int unconfirmed)
    {
        if (reactor || unconfirmed != 0 || Required == required) return false;
        Required = required;
        Revision++;
        return true;
    }

    internal byte[] Encode(int gameId)
    {
        var bytes = new byte[HeaderBytes + SeatBytes * _seats.Count];
        bytes[0] = Schema;
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(1), gameId);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(5), HostId);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(9), Revision);
        bytes[13] = Required ? (byte)1 : (byte)0;
        bytes[14] = (byte)_seats.Count;
        var offset = HeaderBytes;
        foreach (var (id, confirmed) in _seats)
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), id);
            bytes[offset + 4] = confirmed ? (byte)1 : (byte)0;
            offset += SeatBytes;
        }
        return bytes;
    }

    internal static bool TryDecode(ReadOnlySpan<byte> bytes, int gameId, int hostId, int localId, bool reactor,
        out VoiceRoster roster)
    {
        roster = null!;
        if (bytes.Length < HeaderBytes || bytes.Length > MaxBytes || bytes[0] != Schema ||
            BinaryPrimitives.ReadInt32LittleEndian(bytes[1..]) != gameId ||
            BinaryPrimitives.ReadInt32LittleEndian(bytes[5..]) != hostId ||
            bytes[13] > 1 || (reactor && bytes[13] == 0) || bytes.Length != HeaderBytes + SeatBytes * bytes[14])
            return false;

        var next = new VoiceRoster
        {
            HostId = hostId,
            Revision = BinaryPrimitives.ReadInt32LittleEndian(bytes[9..]),
            Required = bytes[13] == 1
        };
        if (next.Revision <= 0) return false;
        for (int offset = HeaderBytes; offset < bytes.Length; offset += SeatBytes)
        {
            var id = BinaryPrimitives.ReadInt32LittleEndian(bytes[offset..]);
            var confirmed = bytes[offset + 4];
            if (id < 0 || confirmed > 1 || !next._seats.TryAdd(id, confirmed == 1)) return false;
        }
        if (!next.Active(hostId) || !next.Includes(localId)) return false;
        roster = next;
        return true;
    }
}
