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
    internal Dictionary<int, bool>.KeyCollection Installed => _seats.Keys;
    internal int Revision { get; private set; }
    internal bool Required { get; private set; } = true;
    internal int HostId { get; private set; } = -1;
    internal bool Includes(int id) => _seats.ContainsKey(id);
    internal bool Active(int id) => _seats.TryGetValue(id, out bool confirmed) && confirmed;

    internal void Promote(int id, bool reactor)
    {
        HostId = id;
        Required |= reactor;
        _seats[id] = true;
        Revision++;
    }

    internal void Admit(int id, bool installed)
    {
        if (id < 0 || id == HostId) return;
        if (installed ? _seats.Count < MaxSeats && _seats.TryAdd(id, false) : _seats.Remove(id))
            Revision++;
    }

    internal bool Confirm(int id)
    {
        if (!_seats.TryGetValue(id, out bool confirmed)) return false;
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
