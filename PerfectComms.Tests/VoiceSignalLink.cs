using System;
using VoiceChatPlugin.VoiceChat;

internal sealed class VoiceSignalLink(int clientId)
{
    private readonly VoiceRpcTraffic _outgoing = new();
    private readonly VoiceRpcTraffic _incoming = new();
    private readonly int _id = clientId;
    internal int LargestPacket { get; private set; }

    internal void Forget(int id)
    {
        _outgoing.Forget(id);
        _incoming.Forget(id);
    }

    internal byte[] Send(VoiceSignalLink other, SignalMsgType type, byte[] payload, long now)
    {
        var route = new VoiceRpcRoute(VoiceNetworkMode.Standalone, -5402, 1, _id, other._id);
        var frame = AmongUsRpcSignaling.Frame(type, payload);
        if (!_outgoing.BeginSend(other._id, VoiceRpcKind.Signal, frame.Length, now, out uint sequence))
            throw new InvalidOperationException("Voice signaling budget exhausted");
        int count = VoiceRpcPacket.FragmentCount(frame.Length);
        for (int i = 0; i < count; i++)
        {
            var bytes = new VoiceRpcPacket(VoiceRpcKind.Signal, sequence, frame.Length, i).Encode(route, frame);
            LargestPacket = Math.Max(LargestPacket, bytes.Length);
            if (!other._incoming.Accept(route, bytes, now, out var kind, out var body)) continue;
            if (i + 1 != count || kind != VoiceRpcKind.Signal || !AmongUsRpcSignaling.TryParse(body, out var parsed, out var value)
                || parsed != type || !payload.AsSpan().SequenceEqual(value)) break;
            return value;
        }
        throw new InvalidOperationException("Invalid voice signaling round trip");
    }
}
