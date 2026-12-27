using System;
using System.Reflection;
using HarmonyLib;
using InnerNet;

namespace VoiceChatPlugin.VoiceChat;

internal enum VoiceNetworkMode : byte
{
    Disabled,
    Standalone,
    Reactor,
    Registered,
    AwaitingHost
}

internal enum VoiceRegion
{
    Unknown,
    Official,
    Modded,
    Other
}

internal readonly record struct VoiceNetworkPolicy(VoiceNetworkMode Mode, string Reason)
{
    internal static VoiceNetworkPolicy Choose(VoiceRegion region, bool reactor, bool reactorServer,
        bool rawCompatible, bool hostOptIn, bool foreignRegistration, bool host, bool registeredCreation)
    {
        if (region == VoiceRegion.Unknown)
            return new(VoiceNetworkMode.Disabled, "Voice unavailable: the game server could not be identified.");
        if (reactor)
            return reactorServer && region != VoiceRegion.Official
                ? new(VoiceNetworkMode.Reactor, string.Empty)
                : new(VoiceNetworkMode.Disabled, "Voice unavailable: join a Reactor-compatible server.");
        if (!rawCompatible)
            return new(VoiceNetworkMode.Disabled, "Voice unavailable: another mod owns the join or RPC channel.");
        if (region == VoiceRegion.Modded) return new(VoiceNetworkMode.Standalone, string.Empty);
        if (region != VoiceRegion.Official)
            return new(VoiceNetworkMode.Disabled, "Voice unavailable: this server is not configured for Perfect Comms.");
        if (foreignRegistration)
            return new(VoiceNetworkMode.Disabled, "Voice unavailable: another mod controls official matchmaking.");
        if (!host) return new(VoiceNetworkMode.AwaitingHost, string.Empty);
        if (!hostOptIn) return new(VoiceNetworkMode.Disabled, string.Empty);
        if (!registeredCreation)
            return new(VoiceNetworkMode.Disabled, "Voice unavailable: this lobby was not created with Perfect Comms registration.");
        return new(VoiceNetworkMode.Registered, string.Empty);
    }

    internal static VoiceRegion Classify(string? endpoint, string? customHost)
    {
        if (string.IsNullOrWhiteSpace(endpoint)) return VoiceRegion.Unknown;
        string address = endpoint.Contains("://", StringComparison.Ordinal) ? endpoint : "https://" + endpoint;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") ||
            uri.UserInfo.Length != 0 || uri.Host.Length == 0) return VoiceRegion.Unknown;
        var host = uri.IdnHost.TrimEnd('.');
        if (host == "among.us" || host.EndsWith(".among.us", StringComparison.OrdinalIgnoreCase)) return VoiceRegion.Official;
        if (host is "au-eu.duikbo.at" or "au-as.duikbo.at" or "www.aumods.org" or "www.aumods.us" ||
            host.Equals(customHost?.Trim(), StringComparison.OrdinalIgnoreCase)) return VoiceRegion.Modded;
        return VoiceRegion.Other;
    }

    internal static VoiceRegion CurrentRegion()
    {
        var region = DestroyableSingleton<ServerManager>.Instance?.CurrentRegion;
        var servers = region?.Servers;
        if (region == null || servers == null || servers.Length == 0) return VoiceRegion.Unknown;
        string? configured = VoiceSettings.Instance?.CustomVoiceMatchmaker.Value;
        var selected = Classify(servers[0]?.Ip, configured);
        for (int i = 1; i < servers.Length; i++)
            if (Classify(servers[i]?.Ip, configured) != selected) return VoiceRegion.Unknown;
        if (Classify(region.PingServer, configured) == VoiceRegion.Official && selected != VoiceRegion.Official)
            return VoiceRegion.Unknown;
        return selected;
    }

    internal static bool StandaloneChannelAvailable(MethodBase? sceneWriter, bool official)
    {
        if (Enum.IsDefined(typeof(RpcCalls), VoiceRpc.StandaloneId)) return false;
        if (!official && (sceneWriter == null || ForeignPatch(sceneWriter) ||
            ForeignPatch(AccessTools.Method(typeof(InnerNetClient), nameof(InnerNetClient.CoSendSceneChange))))) return false;
        var info = Harmony.GetPatchInfo(AccessTools.Method(typeof(PlayerControl), nameof(PlayerControl.HandleRpc)));
        if (info == null) return false;
        foreach (var patch in info.Prefixes)
            if (!CompatibleReceiver(patch, official)) return false;
        foreach (var patch in info.Postfixes)
            if (!CompatibleReceiver(patch, official)) return false;
        return info.Transpilers.Count == 0;
    }

    private static bool CompatibleReceiver(Patch patch, bool official)
    {
        if (patch.owner == VoiceChatPluginMain.Id) return true;
        var type = patch.PatchMethod.DeclaringType;
        return CompatibleForeignReceiver(official, type?.FullName, type?.Assembly.GetType("EHR.Modules.CustomRPC"));
    }

    internal static bool CompatibleForeignReceiver(bool official, string? receiver, Type? calls) =>
        !official && receiver == "EHR.Modules.RPCHandlerPatch" && calls?.IsEnum == true &&
        !Enum.IsDefined(calls, Enum.ToObject(calls, VoiceRpc.StandaloneId));

    internal static bool ForeignPatch(MethodBase method)
    {
        var info = Harmony.GetPatchInfo(method);
        if (info == null) return false;
        foreach (string owner in info.Owners)
            if (owner != VoiceChatPluginMain.Id) return true;
        return false;
    }
}
