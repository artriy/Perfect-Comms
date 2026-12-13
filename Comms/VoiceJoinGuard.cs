using System;
using System.Reflection;
using BepInEx.Unity.IL2CPP.Utils;
using HarmonyLib;
using Hazel;
using InnerNet;

namespace VoiceChatPlugin.VoiceChat;

// Reactor-faithful version gate, standalone (Reactor-absent) path.
//
// This mirrors Reactor's HAAS flow EXACTLY: the joining client injects its Perfect
// Comms version onto the SceneChange message it sends while loading in
// (CoSendSceneChange). The host reads that injected version inside HandleGameDataInner
// BEFORE the player is spawned into the lobby; on mismatch/absence it kicks and
// SWALLOWS the scene-change (returns false) so the player never finishes joining.
//
// Why this shape: the old approach kicked from OnPlayerJoined AFTER the player had
// already spawned in the lobby, and KickPlayer-on-a-spawned-client desynced modded
// servers and dropped the HOST a few seconds later. Rejecting at scene-change is what
// Reactor does and it never disconnects the host.
//
// ponytail: plaintext version, no HMAC (a client-only mod can't keep a secret). The
// only fragile piece is the IL2CPP coroutine patch via Il2CppStateMachineWrapper; it
// is try/catch-guarded at every site, so a future game change disables the guard
// rather than crashing.
internal static class VoiceJoinGuard
{
    // Our marker on the injected payload: 4 magic bytes then the version string.
    // Distinct from Reactor's "reactor" magic so the two never cross-read.
    private const byte M0 = 0x50; // P
    private const byte M1 = 0x43; // C
    private const byte M2 = 0x56; // V
    private const byte M3 = 0x31; // 1

    // GameDataTypes.SceneChangeFlag, stable in the Among Us protocol.
    private const byte SceneChangeFlag = 6;

    // Reactor-style kick-reason packet: a tag-255 GameData submessage flagged
    // SetKickReason. Read in HandleGameDataInner (works before the client has fully
    // spawned, unlike a PlayerControl RPC), so the kicked client gets the reason in
    // time to show it on the disconnect screen.
    private const byte SubmessageTag = byte.MaxValue;
    private const byte FlagSetKickReason = 240; // our flag, distinct from Reactor's enum

    private static string? _pendingKickReason;

    private static bool _loggedActive;

    private static bool _reactorHandlesVersionGate;
    private static bool _patchHealthEvaluated;
    private static bool _criticalPatchPairHealthy;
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
        if (_patchHealthEvaluated && !_criticalPatchPairHealthy)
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
        if (_reactorHandlesVersionGate) return;
        Dbg($"active ver={VoiceChatPluginMain.Version} (scene-change gate)");
    }

    internal static void Initialize(Harmony harmony, bool reactorPresent)
    {
        _reactorHandlesVersionGate = reactorPresent;
        bool inject = !reactorPresent && TryInstallStandalonePrefix(
            harmony, nameof(InnerNetClient.CoSendSceneChange), typeof(CoSendSceneChangePatch));
        bool validate = !reactorPresent && TryInstallStandalonePrefix(
            harmony, nameof(InnerNetClient.HandleGameDataInner), typeof(HandleGameDataInnerPatch));
        bool disconnect = HasOurPrefix(AccessTools.Method(
            typeof(InnerNetClient), nameof(InnerNetClient.DisconnectInternal)));
        bool joined = HasOurPostfix(AccessTools.Method(
            typeof(AmongUsClient), nameof(AmongUsClient.OnGameJoined)));
        bool receive = HasOurPostfix(AccessTools.Method(
            typeof(PlayerControl), nameof(PlayerControl.HandleRpc)));

        _criticalPatchPairHealthy = AreCriticalHooksRegistered(
            joined, disconnect, receive, inject, validate, reactorPresent);
        _patchHealthEvaluated = true;
        _patchHealthReason = $"join={joined} disconnect={disconnect} rpc={receive} inject={inject} validate={validate} reactor={reactorPresent}";

        VoiceDiagnostics.Log(
            "voice.patch-health",
            $"healthy={_criticalPatchPairHealthy} {_patchHealthReason}");
        if (_criticalPatchPairHealthy)
            Dbg($"hooks registered; version gate={(reactorPresent ? "Reactor" : "Perfect Comms")}");
        else
        {
            VoiceChatPluginMain.Logger.LogWarning($"Perfect Comms voice disabled: critical game hooks are unavailable. ({_patchHealthReason})");
            WarnCriticalPatchFailure(force: true);
        }
    }

    private static bool TryInstallStandalonePrefix(Harmony harmony, string coroutine, Type patch)
    {
        try
        {
#if STARLIGHT
            VoiceChatPluginMain.Logger.LogInfo($"[PC-BOOT] Starlight startup: resolving {nameof(InnerNetClient)}.{coroutine}.MoveNext");
#endif
            var target = Il2CppStateMachineWrapper<InnerNetClient>.GetStateMachineMoveNext(coroutine);
            if (target == null) return false;
#if STARLIGHT
            VoiceChatPluginMain.Logger.LogInfo($"[PC-BOOT] Starlight startup: applying coroutine patch {coroutine}.MoveNext");
#endif
            harmony.Patch(target, prefix: new HarmonyMethod(patch, nameof(CoSendSceneChangePatch.Prefix)));
            return HasOurPrefix(target);
        }
        catch (Exception ex)
        {
            VoiceChatPluginMain.Logger.LogWarning($"Could not patch {coroutine}.MoveNext: {ex}");
            return false;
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
        if (!_criticalPatchPairHealthy)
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

    private static bool HasOurPrefix(MethodBase? target)
    {
        if (target == null) return false;
        var patches = Harmony.GetPatchInfo(target)?.Prefixes;
        if (patches == null) return false;
        foreach (var patch in patches)
            if (string.Equals(patch.owner, VoiceChatPluginMain.Id, StringComparison.Ordinal))
                return true;
        return false;
    }

    private static bool HasOurPostfix(MethodBase? target)
    {
        if (target == null) return false;
        var patches = Harmony.GetPatchInfo(target)?.Postfixes;
        if (patches == null) return false;
        foreach (var patch in patches)
            if (string.Equals(patch.owner, VoiceChatPluginMain.Id, StringComparison.Ordinal))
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
            writer.StartMessage((byte) Tags.GameDataTo);
            writer.Write(inc.GameId);
            writer.WritePacked(targetClientId);
            writer.StartMessage(SubmessageTag);
            writer.Write(FlagSetKickReason);
            writer.Write(reason);
            writer.EndMessage();
            writer.EndMessage();
            inc.SendOrDisconnect(writer);
            writer.Recycle();
        }
        catch (Exception ex) { Dbg("send-reason error: " + ex.Message); }
    }

    // ---- Client side: inject our version onto the SceneChange we send while joining ----
    private static class CoSendSceneChangePatch
    {
        public static bool Prefix(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase __instance, ref bool __result)
        {
            if (!_criticalPatchPairHealthy) return true;
            try
            {
                var wrapper = new Il2CppStateMachineWrapper<InnerNetClient>(__instance);
                var inc = wrapper.Instance;
                var sceneName = wrapper.GetParameter<string>("sceneName");

                if (inc.AmHost || inc.connection?.State != ConnectionState.Connected || inc.ClientId < 0)
                    return true;

                var clientData = inc.FindClientById(inc.ClientId);
                if (clientData == null) return true;

                var writer = MessageWriter.Get(SendOption.Reliable);
                writer.StartMessage((byte) Tags.GameData);
                writer.Write(inc.GameId);
                writer.StartMessage(SceneChangeFlag);
                writer.WritePacked(inc.ClientId);
                writer.Write(sceneName);
                // PATCH: inject Perfect Comms version after the scene name.
                writer.Write(M0); writer.Write(M1); writer.Write(M2); writer.Write(M3);
                writer.Write(VoiceChatPluginMain.Version);
                writer.EndMessage();
                writer.EndMessage();
                inc.SendOrDisconnect(writer);
                writer.Recycle();

                inc.StartCoroutine(inc.CoOnPlayerChangedScene(clientData, sceneName));
                wrapper.State = -1;
                __result = false;
                Dbg($"injected version onto scene-change ver={VoiceChatPluginMain.Version}");
                return false;
            }
            catch (Exception ex)
            {
                Dbg("CoSendSceneChange inject failed (guard disabled this join): " + ex.Message);
                return true;
            }
        }
    }

    // ---- Host side: validate the injected version at scene-change, before spawn ----
    private static class HandleGameDataInnerPatch
    {
        public static bool Prefix(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase __instance, ref bool __result)
        {
            if (!_criticalPatchPairHealthy) return true;
            MessageReader? reader = null;
            try
            {
                var wrapper = new Il2CppStateMachineWrapper<InnerNetClient>(__instance);
                if (wrapper.State != 0) return true;

                var inc = wrapper.Instance;
                reader = wrapper.GetParameter<MessageReader>("reader");
                if (reader == null) return true;

                // Client side: our kick-reason packet. Stash it for the disconnect screen.
                if (reader.Tag == SubmessageTag && !inc.AmHost)
                {
                    byte flag = reader.ReadByte();
                    if (flag == FlagSetKickReason)
                    {
                        _pendingKickReason = reader.ReadString();
                        Dbg("received kick reason");
                        reader.Recycle();
                        __result = false;
                        return false;
                    }
                    return true;
                }

                if (reader.Tag != SceneChangeFlag || !inc.AmHost) return true;

                int clientId = reader.ReadPackedInt32();
                var clientData = inc.FindClientById(clientId);
                string sceneName = reader.ReadString();
                if (clientData == null || string.IsNullOrWhiteSpace(sceneName))
                {
                    // Match vanilla's own not-found path: recycle and swallow.
                    reader.Recycle();
                    __result = false;
                    return false;
                }

                // Read our injected version (4 magic bytes + string), if present.
                string? clientVersion = null;
                if (reader.BytesRemaining >= 5
                    && reader.ReadByte() == M0 && reader.ReadByte() == M1
                    && reader.ReadByte() == M2 && reader.ReadByte() == M3)
                {
                    clientVersion = reader.ReadString();
                }

                bool ok = clientVersion != null
                    && string.Equals(clientVersion, VoiceChatPluginMain.Version, StringComparison.Ordinal);

                if (!ok)
                {
                    string reason = clientVersion == null ? MissingMessage() : MismatchMessage(clientVersion);
                    Dbg($"reject id={clientId} theirs={clientVersion ?? "(none)"} ours={VoiceChatPluginMain.Version} -> kick at scene-change");
                    // Reactor-exact: send a tag-255 SetKickReason GameDataTo, THEN kick.
                    SendKickReason(inc, clientId, reason);
                    inc.KickPlayer(clientId, false);
                    reader.Recycle();
                    __result = false;
                    return false; // swallow: player never finishes joining
                }

                // Valid: run the normal scene change ourselves and swallow the original.
                // Do NOT recycle here — like Reactor, the reader is owned by the caller in
                // this path; recycling would double-free.
                Dbg($"cleared id={clientId} ver={clientVersion}");
                inc.StartCoroutine(inc.CoOnPlayerChangedScene(clientData, sceneName));
                __result = false;
                return false;
            }
            catch (Exception ex)
            {
                Dbg("HandleGameDataInner validate failed (passing through): " + ex.Message);
                return true; // let vanilla handle it; never break the host
            }
        }
    }

    // ---- Client side: show the stored reason on the disconnect screen ----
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

            if (_reactorHandlesVersionGate) return;
            if (__0 != DisconnectReasons.Kicked || _pendingKickReason == null) return;
            __0 = DisconnectReasons.Custom;
            __instance.LastCustomDisconnect = _pendingKickReason;
            _pendingKickReason = null;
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
            if (!VoiceChatRoom.IsCurrentSessionEligible(out var ineligibleReason))
            {
                VoiceDiagnostics.Log(
                    "voice.room.start-skipped",
                    $"source=among-us-on-game-joined reason={ineligibleReason} generation={VoiceRoomLifetimeGate.CurrentSessionGeneration}");
                return;
            }
            try
            {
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
