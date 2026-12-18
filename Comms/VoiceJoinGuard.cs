using System;
using System.Reflection;
using BepInEx.Unity.IL2CPP.Utils;
using HarmonyLib;
using Hazel;
using InnerNet;

namespace VoiceChatPlugin.VoiceChat;

internal static class VoiceJoinGuard
{
    private const byte SceneChangeFlag = 6;
    private const byte SubmessageTag = byte.MaxValue;

    private static Il2CppStateMachineWrapper<InnerNetClient, string>? _sendScene;
    private static Il2CppStateMachineWrapper<InnerNetClient, MessageReader>? _receiveData;

    internal static bool ReactorPresent { get; private set; }
    internal static bool Healthy { get; private set; }

    private static string? _pendingKickReason;

    private static bool _loggedActive;

    private static bool _patchHealthEvaluated;
    private static string _patchHealthReason = "not-evaluated";
    private static DateTime _nextPatchWarningUtc = DateTime.MinValue;
    private static DateTime _nextGenerationWarningUtc = DateTime.MinValue;

    private static void Dbg(string msg) => VoiceChatPluginMain.Logger.LogMessage("[JoinGuard] " + msg);

    // Kept for VCManager's existing call sites; nothing to reset in the new model.
    public static void Reset()
    {
        _loggedActive = false;
        _pendingKickReason = null;
        _nextPatchWarningUtc = DateTime.MinValue;
        _nextGenerationWarningUtc = DateTime.MinValue;
    }

    // Kept for VCManager's per-frame call; the new model is event-driven via patches.
    public static void Tick()
    {
        if (_patchHealthEvaluated && !Healthy)
        {
            WarnCriticalPatchFailure();
            return;
        }
        if (_loggedActive) return;
        if (AmongUsClient.Instance == null) return;
        try
        {
            var client = AmongUsClient.Instance;
            if (client.GameState == InnerNetClient.GameStates.Joined
                && client.GameId != 0
                && !VoiceRoomLifetimeGate.IsConfirmedJoinedGame(client.GameId))
            {
                WarnUnconfirmedGeneration();
                return;
            }
        }
        catch { }
        _loggedActive = true;
        if (ReactorPresent) return;
        Dbg($"active ver={VoiceChatPluginMain.Version} (scene-change gate)");
    }

    internal static void Initialize(Harmony harmony, bool reactorPresent)
    {
        ReactorPresent = reactorPresent;
        _sendScene = reactorPresent ? null : TryInstallStandalonePrefix<string>(
            harmony, nameof(InnerNetClient.CoSendSceneChange), "sceneName", typeof(CoSendSceneChangePatch));
        _receiveData = reactorPresent ? null : TryInstallStandalonePrefix<MessageReader>(
            harmony, nameof(InnerNetClient.HandleGameDataInner), "reader", typeof(HandleGameDataInnerPatch));
        bool disconnect = HasOurPatch(AccessTools.Method(typeof(InnerNetClient), nameof(InnerNetClient.DisconnectInternal)),
            typeof(DisconnectInternalPatch), prefix: true);
        bool joined = HasOurPatch(AccessTools.Method(typeof(AmongUsClient), nameof(AmongUsClient.OnGameJoined)),
            typeof(OnGameJoinedPatch), prefix: false);
        var handleRpc = AccessTools.Method(typeof(PlayerControl), nameof(PlayerControl.HandleRpc));
        bool signaling = HasOurPatch(handleRpc,
            typeof(AmongUsRpcSignaling).GetNestedType("PlayerControlHandleRpcPatch", BindingFlags.NonPublic), prefix: false);
        bool settings = HasOurPatch(handleRpc,
            typeof(VoiceRoomSettingsRpc).GetNestedType("PlayerControlHandleRpcPatch", BindingFlags.NonPublic), prefix: false);

        Healthy = AreCriticalHooksRegistered(
            joined, disconnect, signaling && settings, _sendScene != null, _receiveData != null, reactorPresent);
        _patchHealthEvaluated = true;
        _patchHealthReason = $"join={joined} disconnect={disconnect} signaling={signaling} settings={settings} inject={_sendScene != null} validate={_receiveData != null} reactor={reactorPresent}";

        VoiceDiagnostics.Log(
            "voice.patch-health",
            $"healthy={Healthy} {_patchHealthReason}");
        if (Healthy)
            Dbg($"hooks registered; version gate={(reactorPresent ? "Reactor" : "Perfect Comms")}");
        else
        {
            VoiceChatPluginMain.Logger.LogWarning($"Perfect Comms voice disabled: critical game hooks are unavailable. ({_patchHealthReason})");
            WarnCriticalPatchFailure(force: true);
        }
    }

    private static Il2CppStateMachineWrapper<InnerNetClient, TParameter>? TryInstallStandalonePrefix<TParameter>(
        Harmony harmony, string coroutine, string parameter, Type patch)
    {
        try
        {
            var wrapper = new Il2CppStateMachineWrapper<InnerNetClient, TParameter>(coroutine, parameter);
            harmony.Patch(wrapper.MoveNext, prefix: new HarmonyMethod(patch, nameof(CoSendSceneChangePatch.Prefix)));
            return HasOurPatch(wrapper.MoveNext, patch, prefix: true) ? wrapper : null;
        }
        catch (Exception ex)
        {
            VoiceChatPluginMain.Logger.LogWarning($"Could not patch {coroutine}.MoveNext: {ex}");
            return null;
        }
    }

    internal static bool AreCriticalHooksRegistered(
        bool joinedPatch,
        bool disconnectPatch,
        bool receivePatch,
        bool versionInjectPatch,
        bool versionValidatePatch,
        bool reactorHandlesVersionGate)
        => joinedPatch
           && disconnectPatch
           && receivePatch
           && (reactorHandlesVersionGate || (versionInjectPatch && versionValidatePatch));

    internal static bool CanStartVoiceForCurrentSession(int gameId, out string reason)
    {
        if (!_patchHealthEvaluated)
        {
            reason = "patch-health-not-evaluated";
            return false;
        }
        if (!Healthy)
        {
            reason = "critical-patch-pair-unhealthy";
            WarnCriticalPatchFailure();
            return false;
        }
        if (!VoiceRoomLifetimeGate.IsConfirmedJoinedGame(gameId))
        {
            reason = "join-generation-unconfirmed";
            WarnUnconfirmedGeneration();
            return false;
        }

        reason = string.Empty;
        return true;
    }

    private static bool HasOurPatch(MethodBase? target, Type? patchType, bool prefix)
    {
        if (target == null || patchType == null) return false;
        var info = Harmony.GetPatchInfo(target);
        if (info == null) return false;
        string method = prefix ? nameof(CoSendSceneChangePatch.Prefix) : nameof(OnGameJoinedPatch.Postfix);
        foreach (var patch in prefix ? info.Prefixes : info.Postfixes)
            if (patch.owner == VoiceChatPluginMain.Id && patch.PatchMethod.DeclaringType == patchType
                && patch.PatchMethod.Name == method)
                return true;
        return false;
    }

    private static void WarnCriticalPatchFailure(bool force = false)
    {
        var now = DateTime.UtcNow;
        if (!force && now < _nextPatchWarningUtc) return;
        _nextPatchWarningUtc = now.AddSeconds(30);
        const string warning = "Perfect Comms voice disabled: critical game hooks are unavailable. Update the mod or game.";
        VoiceChatHudState.ShowToastThreadSafe(warning);
        VoiceDiagnostics.DebugError($"[VC] {warning} ({_patchHealthReason})");
    }

    private static void WarnUnconfirmedGeneration()
    {
        var now = DateTime.UtcNow;
        if (now < _nextGenerationWarningUtc) return;
        _nextGenerationWarningUtc = now.AddSeconds(30);
        const string warning = "Perfect Comms voice is waiting for a confirmed lobby join. Leave and rejoin this lobby.";
        VoiceChatHudState.ShowToastThreadSafe(warning);
        VoiceDiagnostics.DebugWarning($"[VC] {warning}");
    }

    private static string MismatchMessage(string clientVersion) =>
        "Perfect Comms version mismatch.\n\n" +
        $"This lobby is running Perfect Comms {VoiceChatPluginMain.Version}.\n" +
        $"You have {clientVersion}.\n\n" +
        "Update Perfect Comms to join this lobby.";

    private static string MissingMessage() =>
        $"This lobby requires Perfect Comms {VoiceChatPluginMain.Version}.\n\n" +
        "Install or enable Perfect Comms to join this lobby.";

    // Host -> target client: tag-255 GameDataTo carrying the kick reason. Same shape
    // Reactor uses in KickWithReason; the host emitting this does not disconnect it.
    private static void SendKickReason(InnerNetClient inc, int targetClientId, string reason)
    {
        try
        {
            var writer = MessageWriter.Get(SendOption.Reliable);
            try
            {
                writer.StartMessage((byte) Tags.GameDataTo);
                writer.Write(inc.GameId);
                writer.WritePacked(targetClientId);
                writer.StartMessage(SubmessageTag);
                writer.Write(VoiceJoinAdmission.KickReasonFlag);
                writer.Write(reason);
                writer.EndMessage();
                writer.EndMessage();
                inc.SendOrDisconnect(writer);
            }
            finally { writer.Recycle(); }
        }
        catch (Exception ex) { Dbg("send-reason error: " + ex.Message); }
    }

    // ---- Client side: inject our version onto the SceneChange we send while joining ----
    private static class CoSendSceneChangePatch
    {
        public static bool Prefix(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase __instance, ref bool __result)
        {
            var wrapper = _sendScene;
            if (!Healthy || wrapper == null) return true;
            bool committed = false;
            try
            {
                if (!wrapper.IsInitial(__instance)) return true;
                var inc = wrapper.Instance(__instance);
                if (inc.AmHost || inc.connection?.State != ConnectionState.Connected || inc.ClientId < 0)
                    return true;

                var clientData = inc.FindClientById(inc.ClientId);
                if (clientData == null) return true;
                var sceneName = wrapper.Parameter(__instance);
                var writer = MessageWriter.Get(SendOption.Reliable);
                try
                {
                    writer.StartMessage((byte) Tags.GameData);
                    writer.Write(inc.GameId);
                    writer.StartMessage(SceneChangeFlag);
                    writer.WritePacked(inc.ClientId);
                    writer.Write(sceneName);
                    foreach (char symbol in VoiceJoinAdmission.Magic) writer.Write((byte)symbol);
                    writer.Write(VoiceChatPluginMain.Version);
                    writer.EndMessage();
                    writer.EndMessage();

                    wrapper.Complete(__instance);
                    __result = false;
                    committed = true;
                    inc.SendOrDisconnect(writer);
                    inc.StartCoroutine(inc.CoOnPlayerChangedScene(clientData, sceneName));
                }
                finally { writer.Recycle(); }
                Dbg($"injected version onto scene-change ver={VoiceChatPluginMain.Version}");
                return false;
            }
            catch (Exception ex)
            {
                Dbg($"CoSendSceneChange injection failed committed={committed}: {ex.Message}");
                return !committed;
            }
        }
    }

    // ---- Host side: validate the injected version at scene-change, before spawn ----
    private static class HandleGameDataInnerPatch
    {
        public static bool Prefix(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase __instance, ref bool __result)
        {
            var wrapper = _receiveData;
            if (!Healthy || wrapper == null) return true;
            MessageReader? reader = null;
            bool hostScene = false;
            try
            {
                if (!wrapper.IsInitial(__instance)) return true;
                reader = wrapper.Parameter(__instance);
                if (reader == null || reader.Tag is not (SceneChangeFlag or SubmessageTag)) return true;

                var inc = wrapper.Instance(__instance);
                hostScene = reader.Tag == SceneChangeFlag;
                if (hostScene != inc.AmHost || ShouldPassToGame(inc, reader, hostScene)) return true;
            }
            catch (Exception ex)
            {
                Dbg("HandleGameDataInner validation failed: " + ex.Message);
                if (!hostScene) return true;
            }

            __result = false;
            try { wrapper.Complete(__instance); }
            catch (Exception ex) { Dbg("Could not finish rejected message: " + ex.Message); }
            try { reader!.Recycle(); }
            catch (Exception ex) { Dbg("Could not recycle intercepted message: " + ex.Message); }
            return false;
        }

        private static bool ShouldPassToGame(InnerNetClient inc, MessageReader reader, bool hostScene)
        {
            int length = reader.BytesRemaining;
            if (reader.Position != 0 || length is <= 0 or > VoiceJoinAdmission.MaxFrameBytes)
                return !hostScene;

            var buffer = reader.Buffer;
            int offset = reader.Offset;
            if (!hostScene && buffer[offset] != VoiceJoinAdmission.KickReasonFlag) return true;
            Span<byte> frame = stackalloc byte[length];
            for (int i = 0; i < length; i++) frame[i] = buffer[offset + i];

            if (!hostScene)
            {
                if (!VoiceJoinAdmission.TryReadKickReason(frame, out var reason)) return true;
                _pendingKickReason = reason;
                return false;
            }

            var admission = VoiceJoinAdmission.ClassifyScene(frame, VoiceChatPluginMain.Version);
            int id = admission.ClientId;
            if (id < 0 || id == inc.ClientId || inc.FindClientById(id) == null) return false;
            if (admission.Allowed(VoiceMembership.RequirePerfectComms))
            {
                VoiceMembership.RecordAdmission(id, admission.Installed);
                return true;
            }

            string rejection = admission.Marker switch
            {
                VoiceJoinMarker.Absent => MissingMessage(),
                VoiceJoinMarker.Mismatch => MismatchMessage(admission.ClientVersion!),
                _ => $"Unsupported Perfect Comms handshake. Update to {VoiceChatPluginMain.Version} to join."
            };
            Dbg($"reject id={id} marker={admission.Marker} ours={VoiceChatPluginMain.Version}");
            SendKickReason(inc, id, rejection);
            inc.KickPlayer(id, false);
            return false;
        }
    }

    [HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.HandleRpc))]
    private static class RoleRpcFailurePatch
    {
        [HarmonyFinalizer]
        private static void Finalizer(PlayerControl __instance, byte __0, Exception? __exception)
        {
            if (__exception == null) return;
            try
            {
                if (!__exception.Message.Contains("PlayerControl.HandleRoleRpc", StringComparison.Ordinal)
                    && __exception.StackTrace?.Contains("PlayerControl.HandleRoleRpc", StringComparison.Ordinal) != true)
                    return;
                var data = __instance == null ? null : __instance.Data;
                var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
                VoiceChatPluginMain.Logger.LogWarning(
                    $"[VC] PlayerControl.HandleRoleRpc failed: rpc={__0} dataReady={data != null} roleReady={data != null && data.Role != null} scene={scene}");
            }
            catch (Exception)
            {
                VoiceChatPluginMain.Logger.LogWarning($"[VC] PlayerControl.HandleRpc failed: rpc={__0} readiness unavailable");
            }
        }
    }

    [HarmonyPatch(typeof(InnerNetClient), nameof(InnerNetClient.DisconnectInternal))]
    private static class DisconnectInternalPatch
    {
        public static void Prefix(InnerNetClient __instance, ref DisconnectReasons __0)
        {
            // DisconnectInternal is the earliest deterministic local-lobby exit boundary. Release
            // the voice session here (capture, peers, routing, and the helper process). EndGame ->
            // lobby transitions do not disconnect and therefore retain the same uninterrupted lease.
            var lifetimeReason = $"innernet-disconnect:{__0}";
            VoiceRoomLifetimeGate.MarkExplicitDisconnect(lifetimeReason);
            try { VoiceMembership.EndSession(); }
            catch (Exception ex) { VoiceDiagnostics.DebugError($"[VC] Voice membership cleanup failed: {ex.Message}"); }
            try { VoiceLobbyRegistryPublisher.ClearLocalListing(); }
            catch { /* registry cleanup must never interfere with vanilla disconnect */ }
            try { VoiceChatRoom.CloseCurrentRoom(lifetimeReason); }
            catch (Exception ex)
            {
                // Never let plugin cleanup prevent the game's own disconnect. The latch stays set,
                // so the driver still cannot recreate voice from lingering EndGame scene objects.
                try { VoiceDiagnostics.Log("voice.room.lifetime", $"event=disconnect-cleanup-failed errorType={ex.GetType().Name}"); }
                catch { }
            }

            string? reason = _pendingKickReason;
            _pendingKickReason = null;
            if (ReactorPresent || __0 != DisconnectReasons.Kicked || reason == null) return;
            __0 = DisconnectReasons.Custom;
            __instance.LastCustomDisconnect = reason;
            Dbg("disconnect swap -> perfect comms reason");
        }
    }

    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnGameJoined))]
    private static class OnGameJoinedPatch
    {
        public static void Postfix()
        {
            // This is a confirmed new network session, unlike stale Joined/scene state that can
            // remain visible while DisconnectInternal is still transitioning away from EndGame.
            VoiceRoomLifetimeGate.ConfirmJoinedSession("among-us-on-game-joined");
            try
            {
                VoiceMembership.BeginSession();
                if (!VoiceChatRoom.IsCurrentSessionEligible(out var ineligibleReason))
                {
                    VoiceDiagnostics.Log(
                        "voice.room.start-skipped",
                        $"source=among-us-on-game-joined reason={ineligibleReason} generation={VoiceRoomLifetimeGate.CurrentSessionGeneration}");
                    return;
                }
                // Begin helper launch and device setup from the authoritative join callback instead
                // of waiting for the next scene/driver poll and a fully-built PlayerControl roster.
                VoiceChatRoom.EnsureStartedForJoinedSession();
            }
            catch (Exception ex)
            {
                VoiceDiagnostics.DebugError($"[VC] OnGameJoined voice bootstrap failed: {ex.Message}");
            }
        }
    }
}
