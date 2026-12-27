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
    private static int _channelGeneration = -1;
    internal static VoiceNetworkMode Mode { get; private set; }
    internal static VoiceNetworkMode WireMode => Mode == VoiceNetworkMode.AwaitingHost ? VoiceNetworkMode.Registered : Mode;
    internal static bool AllClientsRequired => Mode is VoiceNetworkMode.Registered or VoiceNetworkMode.Reactor;

    internal static bool ReactorPresent { get; private set; }
    internal static bool Healthy { get; private set; }

    private static string? _pendingKickReason;

    private static long _pendingKickTime;

    private static bool _patchHealthEvaluated;
    private static string _patchHealthReason = "not-evaluated";
    private static DateTime _nextPatchWarningUtc = DateTime.MinValue;
    private static DateTime _nextGenerationWarningUtc = DateTime.MinValue;

    private static void Dbg(string msg) => VoiceChatPluginMain.Logger.LogMessage("[JoinGuard] " + msg);

    public static void Reset()
    {
        Mode = VoiceNetworkMode.Disabled;
        _channelGeneration = -1;
        VoiceOfficialRegistration.Reset();
        _pendingKickReason = null;
        _nextPatchWarningUtc = DateTime.MinValue;
        _nextGenerationWarningUtc = DateTime.MinValue;
    }

    public static void Tick()
    {
        if (_patchHealthEvaluated && !Healthy)
        {
            WarnCriticalPatchFailure();
            return;
        }
        if (Mode == VoiceNetworkMode.AwaitingHost) VoiceMembership.TickOfficialJoin();
    }

    internal static void Initialize(Harmony harmony, bool reactorPresent, bool reactorRegistered)
    {
        ReactorPresent = reactorPresent;
        _sendScene = reactorPresent ? null : TryInstallStandalonePrefix<string>(
            harmony, nameof(InnerNetClient.CoSendSceneChange), "sceneName", typeof(CoSendSceneChangePatch));
        bool disconnect = HasOurPatch(AccessTools.Method(typeof(InnerNetClient), nameof(InnerNetClient.DisconnectInternal)),
            typeof(DisconnectInternalPatch), prefix: true);
        bool joined = HasOurPatch(AccessTools.Method(typeof(AmongUsClient), nameof(AmongUsClient.OnGameJoined)),
            typeof(OnGameJoinedPatch), prefix: false);
        bool receive = reactorPresent ? reactorRegistered :
            HasOurPatch(AccessTools.Method(typeof(PlayerControl), nameof(PlayerControl.HandleRpc)),
                typeof(VoiceRpc.StandalonePatch), prefix: false);
        bool validate = HasOurPatch(AccessTools.Method(typeof(InnerNetClient), nameof(InnerNetClient.HandleGameDataInner)),
            typeof(HandleGameDataInnerPatch), prefix: true);
        bool left = HasOurPatch(AccessTools.Method(typeof(AmongUsClient), nameof(AmongUsClient.OnPlayerLeft)),
            typeof(PlayerLeftPatch), prefix: false);

        Healthy = AreCriticalHooksRegistered(joined && left, disconnect, receive, _sendScene != null, validate, reactorPresent);
        _patchHealthEvaluated = true;
        _patchHealthReason = $"join={joined} leave={left} disconnect={disconnect} receive={receive} inject={_sendScene != null} validate={validate} reactor={reactorPresent}";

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

    internal static bool HasChannel(int gameId) => Healthy && Mode != VoiceNetworkMode.Disabled &&
        _channelGeneration == VoiceRoomLifetimeGate.CurrentSessionGeneration &&
        VoiceRoomLifetimeGate.IsConfirmedJoinedGame(gameId) &&
        (Mode != VoiceNetworkMode.Reactor || VoiceReactorRpc.ServerSupported);

    private static void BeginChannel(AmongUsClient client)
    {
        int generation = VoiceRoomLifetimeGate.CurrentSessionGeneration;
        if (_channelGeneration == generation) return;
        _channelGeneration = generation;
        Mode = VoiceNetworkMode.Disabled;
        _pendingKickReason = null;
        bool registered = VoiceOfficialRegistration.ConsumeCreation();
        if (!Healthy || client.NetworkMode != NetworkModes.OnlineGame ||
            !VoiceRoomLifetimeGate.IsConfirmedJoinedGame(client.GameId) ||
            VoiceChatRoom.IsLocalVoiceEndpoint(client.networkAddress)) return;

        var region = VoiceNetworkPolicy.CurrentRegion();
        var policy = VoiceNetworkPolicy.Choose(region, ReactorPresent, VoiceReactorRpc.ServerSupported,
            ReactorPresent || VoiceNetworkPolicy.StandaloneChannelAvailable(_sendScene?.MoveNext, region == VoiceRegion.Official),
            client.AmHost && VoiceSettings.Instance?.OfficialVoiceLobbies.Value == true,
            region == VoiceRegion.Official && !ReactorPresent &&
                (!string.IsNullOrEmpty(CurrentModRegistration.ModRegistrationGuidString) ||
                 VoiceNetworkPolicy.ForeignPatch(AccessTools.Method(typeof(CurrentModRegistration), nameof(CurrentModRegistration.TryGetModRegistrationGuid)))),
            client.AmHost, registered);
        Mode = policy.Mode;
        VoiceDiagnostics.Log("voice.channel", $"mode={Mode} region={region} registeredCreation={registered} reason={policy.Reason}");
        if (Mode == VoiceNetworkMode.Disabled)
        {
            if (policy.Reason.Length != 0) VoiceChatHudState.ShowToastThreadSafe(policy.Reason);
            return;
        }
        VoiceMembership.BeginSession();
    }

    internal static void ConfirmOfficialGuest()
    {
        if (Mode == VoiceNetworkMode.AwaitingHost) Mode = VoiceNetworkMode.Registered;
    }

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

        if (!HasChannel(gameId))
        {
            reason = "unsupported-voice-channel";
            return false;
        }
        if (Mode == VoiceNetworkMode.AwaitingHost || (Mode == VoiceNetworkMode.Registered && !VoiceMembership.HasManagedRoster))
        {
            reason = "awaiting-registered-host";
            return false;
        }
        reason = string.Empty;
        return true;
    }

    internal static bool HasOurPatch(MethodBase? target, Type? patchType, bool prefix)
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
                foreach (char symbol in VoiceJoinAdmission.Magic) writer.Write((byte)symbol);
                writer.Write(reason);
                writer.EndMessage();
                writer.EndMessage();
                if (writer.Length <= VoiceRpc.MaxWireBytes) inc.SendOrDisconnect(writer);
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
            if (Mode != VoiceNetworkMode.Standalone || wrapper == null) return true;
            bool committed = false;
            try
            {
                if (!wrapper.IsInitial(__instance)) return true;
                var inc = wrapper.Instance(__instance);
                if (inc.AmHost || !HasChannel(inc.GameId) || inc.connection?.State != ConnectionState.Connected || inc.ClientId < 0)
                    return true;

                var clientData = inc.FindClientById(inc.ClientId);
                if (clientData == null) return true;
                var sceneName = wrapper.Parameter(__instance);
                if (string.IsNullOrWhiteSpace(sceneName) || sceneName.Length > 240) return true;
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
                    if (writer.Length > VoiceRpc.MaxWireBytes) return true;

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

    [HarmonyPatch(typeof(InnerNetClient), nameof(InnerNetClient.HandleGameDataInner))]
    private static class HandleGameDataInnerPatch
    {
        public static void Prefix(InnerNetClient __instance, MessageReader __0)
        {
            if (Mode != VoiceNetworkMode.Standalone) return;
            try
            {
                if (__0 == null || __0.Tag is not (SceneChangeFlag or SubmessageTag) ||
                    !HasChannel(__instance.GameId)) return;
                int length = __0.Length;
                int offset = __0.Offset;
                var buffer = __0.Buffer;
                if (buffer == null || !VoiceRpc.ValidReaderRange(offset, length, __0.Position, buffer.Length,
                    VoiceJoinAdmission.MaxFrameBytes)) return;
                Span<byte> frame = stackalloc byte[length];
                for (int i = 0; i < length; i++) frame[i] = buffer[offset + i];

                if (__0.Tag == SubmessageTag)
                {
                    if (!__instance.AmHost && VoiceJoinAdmission.TryReadKickReason(frame, out var reason))
                    {
                        _pendingKickReason = reason;
                        _pendingKickTime = Environment.TickCount64;
                    }
                    return;
                }

                var admission = VoiceJoinAdmission.ClassifyScene(frame, VoiceChatPluginMain.Version);
                int id = admission.ClientId;
                if (id < 0 || id == __instance.ClientId || __instance.GameState != InnerNetClient.GameStates.Joined)
                    return;
                var remote = __instance.FindClientById(id);
                if (remote == null || remote.InScene || remote.Character != null || VoiceMembership.Roster.Includes(id))
                    return;
                if (!__instance.AmHost || admission.Allowed(VoiceMembership.RequirePerfectComms))
                {
                    VoiceMembership.RecordAdmission(id, admission.Installed);
                    return;
                }
                string rejection = admission.Marker switch
                {
                    VoiceJoinMarker.Absent or VoiceJoinMarker.Foreign => MissingMessage(),
                    VoiceJoinMarker.Mismatch => MismatchMessage(admission.ClientVersion!),
                    _ => $"Unsupported Perfect Comms handshake. Update to {VoiceChatPluginMain.Version} to join."
                };
                Dbg($"reject id={id} marker={admission.Marker} ours={VoiceChatPluginMain.Version}");
                SendKickReason(__instance, id, rejection);
                __instance.KickPlayer(id, false);
            }
            catch (Exception ex)
            {
                VoiceDiagnostics.DebugWarning($"[VC] Could not read voice admission: {ex.GetType().Name}");
            }
        }
    }

    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnPlayerLeft))]
    private static class PlayerLeftPatch
    {
        public static void Postfix(ClientData __0)
        {
            if (Mode != VoiceNetworkMode.Disabled && __0 != null) VoiceMembership.PlayerLeft(__0.Id);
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

            string? reason = Mode == VoiceNetworkMode.Standalone && Environment.TickCount64 - _pendingKickTime <= 5000
                ? _pendingKickReason : null;
            Reset();
            if (__0 != DisconnectReasons.Kicked || reason == null) return;
            __0 = DisconnectReasons.Custom;
            __instance.LastCustomDisconnect = reason;
            Dbg("disconnect swap -> perfect comms reason");
        }
    }

    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnGameJoined))]
    private static class OnGameJoinedPatch
    {
        public static void Postfix(AmongUsClient __instance)
        {
            VoiceRoomLifetimeGate.ConfirmJoinedSession("among-us-on-game-joined");
            try
            {
                BeginChannel(__instance);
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
                Mode = VoiceNetworkMode.Disabled;
                VoiceChatHudState.ShowToastThreadSafe("Voice unavailable: lobby compatibility could not be confirmed.");
                VoiceDiagnostics.DebugError($"[VC] OnGameJoined voice bootstrap failed: {ex.Message}");
            }
        }
    }
}
