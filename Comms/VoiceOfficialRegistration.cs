using System;
using HarmonyLib;
using Hazel;
using InnerNet;

namespace VoiceChatPlugin.VoiceChat;

internal static class VoiceOfficialRegistration
{
    internal const string Id = "9f9de463-bb69-4d18-901e-b6db0edeb294";
    private const byte HostModdedGame = 25;
    private static readonly byte[] IdBytes = new Guid(Id).ToByteArray();
    private static bool _hosting;
    private static bool _registeredCreation;

    internal static void Reset() => _registeredCreation = false;

    internal static bool ConsumeCreation()
    {
        bool registered = _registeredCreation;
        _registeredCreation = false;
        return registered;
    }

    internal static bool IsHostMessage(ReadOnlySpan<byte> message) =>
        message.Length is >= 22 and <= VoiceRpc.MaxWireBytes && message[0] == (byte)SendOption.Reliable &&
        (message[3] | message[4] << 8) == message.Length - 6 && message[5] == HostModdedGame &&
        message.EndsWith(IdBytes);

    private readonly record struct Registration(bool Owned, string? Previous);

    private static Registration TryRegister()
    {
        try
        {
            if (!VoiceJoinGuard.Healthy || VoiceJoinGuard.ReactorPresent ||
                VoiceSettings.Instance?.OfficialVoiceLobbies.Value != true) return default;
            var previous = CurrentModRegistration.ModRegistrationGuidString;
            if (!string.IsNullOrEmpty(previous) || VoiceNetworkPolicy.CurrentRegion() != VoiceRegion.Official ||
                Tags.HostModdedGame != HostModdedGame ||
                !VoiceNetworkPolicy.StandaloneChannelAvailable(null, official: true) ||
                !VoiceJoinGuard.HasOurPatch(AccessTools.Method(typeof(InnerNetClient), nameof(InnerNetClient.HostGame)),
                    typeof(HostPatch), prefix: true) ||
                !VoiceJoinGuard.HasOurPatch(AccessTools.Method(typeof(CurrentModRegistration), nameof(CurrentModRegistration.UpdateFilterSetWithModRegistrationSettings)),
                    typeof(SearchPatch), prefix: true) ||
                !VoiceJoinGuard.HasOurPatch(AccessTools.Method(typeof(InnerNetClient), nameof(InnerNetClient.SendOrDisconnect)),
                    typeof(ObserveHostPatch), prefix: true) ||
                VoiceNetworkPolicy.ForeignPatch(AccessTools.Method(typeof(InnerNetClient), nameof(InnerNetClient.HostGame))) ||
                VoiceNetworkPolicy.ForeignPatch(AccessTools.Method(typeof(CurrentModRegistration), nameof(CurrentModRegistration.UpdateFilterSetWithModRegistrationSettings))) ||
                VoiceNetworkPolicy.ForeignPatch(AccessTools.Method(typeof(CurrentModRegistration), nameof(CurrentModRegistration.TryGetModRegistrationGuid))))
                return default;
            CurrentModRegistration.ModRegistrationGuidString = Id;
            return new(true, previous);
        }
        catch (Exception ex)
        {
            VoiceDiagnostics.DebugWarning($"[VC] Official voice registration unavailable: {ex.GetType().Name}");
            return default;
        }
    }

    private static void Restore(Registration registration)
    {
        if (registration.Owned && CurrentModRegistration.ModRegistrationGuidString == Id)
            CurrentModRegistration.ModRegistrationGuidString = registration.Previous!;
    }

    [HarmonyPatch(typeof(InnerNetClient), nameof(InnerNetClient.HostGame))]
    private static class HostPatch
    {
        public static void Prefix(InnerNetClient __instance, out Registration __state)
        {
            Reset();
            __state = __instance.NetworkMode == NetworkModes.OnlineGame ? TryRegister() : default;
            _hosting = __state.Owned;
        }

        public static void Finalizer(Registration __state, Exception? __exception)
        {
            _hosting = false;
            if (__exception != null) Reset();
            Restore(__state);
        }
    }

    [HarmonyPatch(typeof(CurrentModRegistration), nameof(CurrentModRegistration.UpdateFilterSetWithModRegistrationSettings))]
    private static class SearchPatch
    {
        public static void Prefix(out Registration __state) => __state = TryRegister();
        public static void Finalizer(Registration __state) => Restore(__state);
    }

    [HarmonyPatch(typeof(InnerNetClient), nameof(InnerNetClient.SendOrDisconnect))]
    private static class ObserveHostPatch
    {
        public static void Prefix(MessageWriter __0)
        {
            if (!_hosting || __0 == null) return;
            try
            {
                int length = __0.Length;
                if (length is < 22 or > VoiceRpc.MaxWireBytes) return;
                var buffer = __0.Buffer;
                if (buffer == null || length > buffer.Length || buffer[5] != HostModdedGame) return;
                Span<byte> message = stackalloc byte[length];
                for (int i = 0; i < length; i++) message[i] = buffer[i];
                _registeredCreation = IsHostMessage(message);
            }
            catch (Exception ex)
            {
                Reset();
                VoiceDiagnostics.DebugWarning($"[VC] Could not verify the host request: {ex.GetType().Name}");
            }
        }
    }

    [HarmonyPatch(typeof(ModManager), nameof(ModManager.LateUpdate))]
    private static class ModStampPatch
    {
        private static ModManager? _shown;

        public static void Postfix(ModManager __instance)
        {
            if (_shown == __instance) return;
            _shown = __instance;
            try { __instance.ShowModStamp(); }
            catch (Exception ex)
            {
                VoiceDiagnostics.DebugWarning($"[VC] Could not show the game mod stamp: {ex.GetType().Name}");
            }
        }
    }
}
