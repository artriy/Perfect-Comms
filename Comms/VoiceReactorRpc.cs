using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Hazel;
using InnerNet;

namespace VoiceChatPlugin.VoiceChat;

internal static class VoiceReactorRpc
{
    private const uint ModRpcId = 0;
    private delegate void SendRpc(InnerNetObject player, object data, bool immediately, int targetClientId, Action? ackCallback);
    private sealed record Channel(object Rpc, SendRpc Send, Func<bool> ConnectedToServer);
    private static Channel? _channel;
    private static bool _attempted;

    internal static bool Register(VoiceChatPluginMain plugin)
    {
        if (_attempted) return _channel != null;
        if (!IL2CPPChainloader.Instance.Plugins.TryGetValue("gg.reactor.api", out var reactor) || reactor.Instance == null)
            return false;

        _attempted = true;
        try
        {
            var reactorType = reactor.Instance.GetType();
            Type NetworkType(string name) => reactorType.Assembly.GetType("Reactor.Networking." + name, true)!;
            static MethodInfo LocalMethod(string name) => typeof(VoiceReactorRpc).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!;

            var manager = reactorType.GetProperty("CustomRpcManager")?.GetValue(reactor.Instance)
                ?? throw new MissingMemberException(reactorType.FullName, "CustomRpcManager");
            var rpcBase = NetworkType("Rpc.UnsafeCustomRpc");
            var rpcType = NetworkType("Rpc.MethodRpc");
            var handling = NetworkType("Rpc.RpcLocalHandling");
            var register = manager.GetType().GetMethod("Register", new[] { rpcBase })
                ?? throw new MissingMethodException(manager.GetType().FullName, "Register");
            var server = (Func<bool>)LocalMethod(nameof(BindServerProbe))
                .MakeGenericMethod(NetworkType("Patches.ReactorConnection"), NetworkType("Patches.Syncer"))
                .Invoke(null, null)!;
            const BindingFlags codec = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.Instance;
            var read = rpcType.GetMethod("UnsafeRead", codec, null, new[] { typeof(MessageReader) }, null)
                ?? throw new MissingMethodException(rpcType.FullName, "UnsafeRead");
            var write = rpcType.GetMethod("UnsafeWrite", codec, null, new[] { typeof(MessageWriter), typeof(object) }, null)
                ?? throw new MissingMethodException(rpcType.FullName, "UnsafeWrite");
            var rpc = Activator.CreateInstance(rpcType, plugin, LocalMethod(nameof(Receive)), ModRpcId,
                SendOption.Reliable, Enum.Parse(handling, "None"))!;
            var send = rpcBase.GetMethod("UnsafeSend", new[] { typeof(InnerNetObject), typeof(object), typeof(bool), typeof(int), typeof(Action) })
                ?? throw new MissingMethodException(rpcBase.FullName, "UnsafeSend");
            var channel = new Channel(rpc, send.CreateDelegate<SendRpc>(rpc), server);
            var readPrefix = LocalMethod(nameof(ReadBody));
            var writePrefix = LocalMethod(nameof(WriteBody));
            try
            {
                if (plugin.Harmony.Patch(read, prefix: new HarmonyMethod(readPrefix)) == null ||
                    plugin.Harmony.Patch(write, prefix: new HarmonyMethod(writePrefix)) == null)
                    throw new InvalidOperationException("Reactor RPC codec unavailable.");
                register.Invoke(manager, new[] { rpc });
                _channel = channel;
                return true;
            }
            catch
            {
                plugin.Harmony.Unpatch(read, readPrefix);
                plugin.Harmony.Unpatch(write, writePrefix);
                throw;
            }
        }
        catch (Exception ex)
        {
            VoiceChatPluginMain.Logger.LogWarning("[VC] Reactor voice RPC registration failed: " + (ex.InnerException ?? ex).Message);
            return false;
        }
    }

    private static Func<bool> BindServerProbe<TConnection, TSyncer>() where TConnection : class where TSyncer : struct, Enum
    {
        var current = typeof(TConnection).GetProperty("Instance")!.GetMethod!.CreateDelegate<Func<TConnection?>>();
        var syncer = typeof(TConnection).GetProperty("Syncer")!.GetMethod!.CreateDelegate<Func<TConnection, TSyncer?>>();
        var server = Enum.Parse<TSyncer>("Server");
        return () => current() is { } connection && syncer(connection) is { } mode &&
            EqualityComparer<TSyncer>.Default.Equals(mode, server) &&
            AmongUsClient.Instance?.connection?.State == ConnectionState.Connected;
    }

    internal static bool ServerSupported
    {
        get
        {
            try { return _channel?.ConnectedToServer() == true; }
            catch (Exception ex)
            {
                VoiceDiagnostics.Log("voice.reactor.server-error", $"errorType={ex.GetType().Name}");
                return false;
            }
        }
    }

    internal static bool TrySend(PlayerControl player, int targetClientId, byte[] packet)
    {
        var channel = _channel;
        if (channel == null || targetClientId < 0 || !VoiceRpc.FitsEnvelope(packet.Length, 0) || !ServerSupported) return false;
        try
        {
            if (player == null) return false;
            channel.Send(player, packet, true, targetClientId, null);
            return true;
        }
        catch (Exception ex)
        {
            VoiceDiagnostics.Log("voice.reactor.send-error", $"errorType={ex.GetType().Name}");
            return false;
        }
    }

    private static bool WriteBody(object __instance, MessageWriter __0, object __1)
    {
        if (!ReferenceEquals(__instance, _channel?.Rpc)) return true;
        try
        {
            if (__1 is not byte[] packet || !VoiceRpc.FitsEnvelope(packet.Length, __0.Length))
                throw new InvalidDataException("Invalid Reactor voice packet size.");
            __0.Write(packet);
            if (VoiceDiagnostics.IsEnabled)
                VoiceDiagnostics.Log("voice.reactor.tx", $"packetBytes={packet.Length} wireBytes={__0.Length}");
            return false;
        }
        catch
        {
            __0.Recycle();
            throw;
        }
    }

    private static bool ReadBody(object __instance, MessageReader __0, ref object __result)
    {
        if (!ReferenceEquals(__instance, _channel?.Rpc)) return true;
        __result = new object[] { __0 };
        return false;
    }

    private static void Receive(PlayerControl player, MessageReader reader)
    {
        try
        {
            if (reader is not { Tag: 0, Position: 0 } || !ServerSupported) return;
            var parent = reader.Parent;
            if (parent != null && (parent.BytesRemaining != 0 ||
                !VoiceRpc.FitsEnvelope(reader.Length, parent.Length - reader.Length))) return;
            VoiceRpc.ReceiveReactor(player, reader);
        }
        catch (Exception ex)
        {
            VoiceDiagnostics.Log("voice.reactor.receive-error", $"errorType={ex.GetType().Name}");
        }
    }
}
