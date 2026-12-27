using System;
using System.Buffers.Binary;

namespace VoiceChatPlugin.VoiceChat;

internal enum VoiceRpcKind : byte
{
    SettingsRequest = 1,
    SettingsSnapshot = 2,
    Radio = 3,
    Signal = 4,
    Status = 5
}

internal readonly record struct VoiceRpcRoute(VoiceNetworkMode Mode, int GameId, int Host, int Sender, int Target)
{
    internal bool Allows(VoiceRpcKind kind) =>
        Mode is VoiceNetworkMode.Standalone or VoiceNetworkMode.Reactor or VoiceNetworkMode.Registered && GameId != 0 && Host >= 0 &&
        Sender >= 0 && Target >= 0 && Sender != Target && kind switch
        {
            VoiceRpcKind.SettingsRequest => Target == Host,
            VoiceRpcKind.SettingsSnapshot => Sender == Host,
            VoiceRpcKind.Radio or VoiceRpcKind.Signal or VoiceRpcKind.Status => true,
            _ => false
        };
}

internal readonly record struct VoiceRpcPacket(VoiceRpcKind Kind, uint Sequence, int Length, int Index)
{
    internal const int HeaderBytes = 30;
    internal const int ChunkBytes = VoiceRpc.MaxPacketBytes - HeaderBytes;
    internal int Count => FragmentCount(Length);
    internal int Offset => Index * ChunkBytes;
    internal int BodyBytes => Math.Min(Length - Offset, ChunkBytes);
    internal static int FragmentCount(int length) => (length + ChunkBytes - 1) / ChunkBytes;

    internal static bool ValidLength(VoiceRpcKind kind, int length) => length > 0 && kind switch
    {
        VoiceRpcKind.SettingsRequest => length <= 128,
        VoiceRpcKind.SettingsSnapshot => length <= 4096,
        VoiceRpcKind.Radio => length <= 1200,
        VoiceRpcKind.Signal => length <= AmongUsRpcSignaling.MaxFrameBytes,
        VoiceRpcKind.Status => length == VoiceStatusRpc.PayloadBytes,
        _ => false
    };

    internal byte[] Encode(VoiceRpcRoute route, ReadOnlySpan<byte> body)
    {
        if (!route.Allows(Kind) || !ValidLength(Kind, Length) || body.Length != Length ||
            Sequence == 0 || Index < 0 || Index >= Count)
            throw new ArgumentException("Invalid voice packet");

        var packet = new byte[HeaderBytes + BodyBytes];
        "PCVC"u8.CopyTo(packet);
        packet[4] = VoiceProtocol.ProtocolVersion;
        packet[5] = (byte)route.Mode;
        packet[6] = (byte)Kind;
        packet[7] = (byte)Index;
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(8), route.GameId);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(12), route.Host);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(16), route.Sender);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(20), route.Target);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(24), Sequence);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(28), (ushort)Length);
        body.Slice(Offset, BodyBytes).CopyTo(packet.AsSpan(HeaderBytes));
        return packet;
    }

    internal static bool HasSignature(ReadOnlySpan<byte> bytes) => bytes.Length is > HeaderBytes and <= VoiceRpc.MaxPacketBytes &&
        bytes.StartsWith("PCVC"u8) && bytes[4] == VoiceProtocol.ProtocolVersion;

    internal static bool TryRead(ReadOnlySpan<byte> bytes, VoiceRpcRoute route, out VoiceRpcPacket packet)
    {
        packet = default;
        if (!HasSignature(bytes) || bytes[5] != (byte)route.Mode ||
            BinaryPrimitives.ReadInt32LittleEndian(bytes[8..]) != route.GameId ||
            BinaryPrimitives.ReadInt32LittleEndian(bytes[12..]) != route.Host ||
            BinaryPrimitives.ReadInt32LittleEndian(bytes[16..]) != route.Sender ||
            BinaryPrimitives.ReadInt32LittleEndian(bytes[20..]) != route.Target) return false;
        var kind = (VoiceRpcKind)bytes[6];
        var sequence = BinaryPrimitives.ReadUInt32LittleEndian(bytes[24..]);
        int length = BinaryPrimitives.ReadUInt16LittleEndian(bytes[28..]);
        if (!route.Allows(kind) || !ValidLength(kind, length) || sequence == 0 || bytes[7] >= FragmentCount(length))
            return false;
        packet = new VoiceRpcPacket(kind, sequence, length, bytes[7]);
        return bytes.Length == HeaderBytes + packet.BodyBytes;
    }
}
