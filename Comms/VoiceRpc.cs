using System;
using HarmonyLib;
using Hazel;

namespace VoiceChatPlugin.VoiceChat;

internal static class VoiceRpc
{
    internal const byte StandaloneId = 249;
    internal const int MaxWireBytes = 1200;
    internal const int MaxPacketBytes = 1024;
    private static VoiceRpcTraffic? _outgoing;
    private static VoiceRpcTraffic? _incoming;
    private static int _host = -1;

    internal static void Reset()
    {
        _outgoing = _incoming = null;
        _host = -1;
        VoiceStatusRpc.Reset();
    }

    internal static void Forget(int id)
    {
        _outgoing?.Forget(id);
        _incoming?.Forget(id);
        VoiceStatusRpc.Forget(id);
    }

    private static bool TryRoute(AmongUsClient client, int sender, int target, out VoiceRpcRoute route)
    {
        int host = client.AmHost ? client.ClientId : VoiceHostAuthority.ResolveLiveHostClientId();
        route = new VoiceRpcRoute(VoiceJoinGuard.WireMode, client.GameId, host, sender, target);
        if (host < 0 || !VoiceJoinGuard.HasChannel(client.GameId) || !client.AmConnected ||
            !VoiceMembership.IsCurrent(client.GameId, client.ClientId)) return false;
        if (host != _host)
        {
            if (_host >= 0) AmongUsRpcSignaling.ClearDeferredHellos("host-changed");
            Reset();
            _host = host;
        }
        return true;
    }

    internal static bool Send(int targetClientId, VoiceRpcKind kind, byte[] payload)
    {
        try
        {
            var client = AmongUsClient.Instance;
            if (client == null || !TryRoute(client, client.ClientId, targetClientId, out var route) ||
                !route.Allows(kind) || !VoiceMembership.CanSend(kind, targetClientId)) return false;
            var target = client.FindClientById(targetClientId)?.Character;
            var player = PlayerControl.LocalPlayer;
            if (target == null || player == null || player.OwnerId != route.Sender || client.GetClientFromCharacter(player)?.Id != route.Sender ||
                (kind == VoiceRpcKind.Status && !VoiceStatusRpc.CanSend(route, player, target, payload)) ||
                !(_outgoing ??= new()).BeginSend(targetClientId, kind, payload.Length, Environment.TickCount64, out var sequence))
                return false;

            int count = VoiceRpcPacket.FragmentCount(payload.Length);
            for (int i = 0; i < count; i++)
            {
                var packet = new VoiceRpcPacket(kind, sequence, payload.Length, i).Encode(route, payload);
                if (route.Mode == VoiceNetworkMode.Reactor)
                {
                    if (!VoiceReactorRpc.TrySend(player, targetClientId, packet)) return false;
                }
                else if (!SendStandalone(client, player, targetClientId, packet)) return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            VoiceDiagnostics.Log("voice.rpc.send-failed", $"kind={kind} target={targetClientId} errorType={ex.GetType().Name}");
            return false;
        }
    }

    internal static bool FitsEnvelope(int packetBytes, int headerBytes) =>
        packetBytes is > VoiceRpcPacket.HeaderBytes and <= MaxPacketBytes &&
        headerBytes >= 0 && headerBytes <= MaxWireBytes - packetBytes;

    private static bool SendStandalone(AmongUsClient client, PlayerControl player, int target, byte[] packet)
    {
        var writer = client.StartRpcImmediately(player.NetId, StandaloneId, SendOption.Reliable, target);
        bool submitted = false;
        try
        {
            if (!FitsEnvelope(packet.Length, writer.Length)) return false;
            writer.Write(packet);
            if (writer.Length > MaxWireBytes) return false;
            if (VoiceDiagnostics.IsEnabled)
                VoiceDiagnostics.Log("voice.rpc.tx", $"target={target} packetBytes={packet.Length} wireBytes={writer.Length}");
            submitted = true;
            client.FinishRpcImmediately(writer);
            return true;
        }
        finally
        {
            if (!submitted) writer.Recycle();
        }
    }

    [HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.HandleRpc))]
    internal static class StandalonePatch
    {
        public static void Postfix(PlayerControl __instance, byte __0, MessageReader __1)
        {
            if (__0 == StandaloneId && VoiceJoinGuard.WireMode is VoiceNetworkMode.Standalone or VoiceNetworkMode.Registered)
                Receive(__instance, __1);
        }
    }

    internal static void ReceiveReactor(PlayerControl player, MessageReader reader)
    {
        if (VoiceJoinGuard.Mode == VoiceNetworkMode.Reactor) Receive(player, reader);
    }

    internal static bool ValidReaderRange(int offset, int length, int position, int capacity, int limit) =>
        offset >= 0 && length > 0 && length <= limit && position >= 0 && position <= length &&
        capacity >= length && offset <= capacity - length;

    internal static bool TryGetPacketRange(int offset, int length, int position, int capacity,
        out int start, out int size)
    {
        start = size = 0;
        if (!ValidReaderRange(offset, length, position, capacity, MaxWireBytes) ||
            !FitsEnvelope(length - position, position)) return false;
        start = offset + position;
        size = length - position;
        return true;
    }

    private static void Receive(PlayerControl player, MessageReader reader)
    {
        try
        {
            if (reader == null || player == null) return;
            var buffer = reader.Buffer;
            if (buffer == null || !TryGetPacketRange(reader.Offset, reader.Length, reader.Position, buffer.Length,
                out int offset, out int length) || buffer[offset] != 'P') return;
            Span<byte> bytes = stackalloc byte[length];
            for (int i = 0; i < length; i++) bytes[i] = buffer[offset + i];
            if (!VoiceRpcPacket.HasSignature(bytes)) return;
            var client = AmongUsClient.Instance;
            if (client == null) return;
            int sender = player.OwnerId;
            if (sender < 0 || sender == client.ClientId || client.GetClientFromCharacter(player)?.Id != sender ||
                client.FindClientById(sender)?.Character != player || player.Data == null || player.Data.Disconnected ||
                player.Data.ClientId != sender || !TryRoute(client, sender, client.ClientId, out var route) ||
                !VoiceMembership.CanReceive((VoiceRpcKind)bytes[6], sender, bytes[VoiceRpcPacket.HeaderBytes..])) return;

            var incoming = _incoming ??= new();
            long now = Environment.TickCount64;
            if ((VoiceRpcKind)bytes[6] == VoiceRpcKind.Status)
            {
                if (incoming.AcceptStatus(route, bytes, player.PlayerId, now, out var status))
                    VoiceStatusRpc.Receive(route, player.PlayerId, status, now);
                return;
            }
            if ((VoiceRpcKind)bytes[6] == VoiceRpcKind.Signal)
            {
                if (!incoming.AcceptSignal(route, bytes, now, out var type, out var signal)) return;
                if (type == SignalMsgType.Hello && !VoiceMembership.CanExchangeVoice(sender))
                    VoiceMembership.ObserveHello(sender, signal);
                if (VoiceMembership.CanExchangeVoice(sender)) AmongUsRpcSignaling.Receive(player, sender, type, signal);
                return;
            }
            if (!incoming.Accept(route, bytes, now, out var kind, out var payload, VoiceMembership.PendingOfficialReply)) return;

            switch (kind)
            {
                case VoiceRpcKind.SettingsRequest:
                case VoiceRpcKind.SettingsSnapshot:
                    VoiceRoomSettingsRpc.Receive(player, kind, payload);
                    break;
                case VoiceRpcKind.Radio:
                    VoiceRadioStateRpc.Receive(sender, player.PlayerId, payload);
                    break;
            }
        }
        catch (Exception ex)
        {
            VoiceDiagnostics.Log("voice.rpc.receive-failed", $"errorType={ex.GetType().Name}");
        }
    }
}
