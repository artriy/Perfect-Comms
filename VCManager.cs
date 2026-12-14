using Il2CppInterop.Runtime.Injection;
using UnityEngine;
using UnityEngine.SceneManagement;
using VoiceChatPlugin.VoiceChat;

namespace VoiceChatPlugin;

internal static class VoiceSceneInputPolicy
{
    private static bool IsContinuousVoiceScene(string sceneName)
        => sceneName is "OnlineGame" or "EndGame";

    internal static bool ShouldPreserveHeldTransmitInputs(
        string previousSceneName,
        string nextSceneName)
        => IsContinuousVoiceScene(previousSceneName) && IsContinuousVoiceScene(nextSceneName);

    internal static string ResolvePreviousSceneName(
        string eventPreviousSceneName,
        string nextSceneName,
        string cachedActiveSceneName,
        string sceneNameBeforeLoad)
    {
        if (!string.IsNullOrEmpty(eventPreviousSceneName))
            return eventPreviousSceneName;
        if (!string.IsNullOrEmpty(cachedActiveSceneName) &&
            cachedActiveSceneName != nextSceneName)
            return cachedActiveSceneName;
        if (!string.IsNullOrEmpty(sceneNameBeforeLoad) &&
            sceneNameBeforeLoad != nextSceneName)
            return sceneNameBeforeLoad;
        return "";
    }

    internal static bool ShouldReleaseHeldTransmitInputs(
        bool preserveHeldTransmitInputs,
        bool panelWasOpen)
        => !preserveHeldTransmitInputs || panelWasOpen;
}

internal class VCManager : MonoBehaviour
{
    private static bool _sceneHookRegistered;
    private static GameObject? _managerObject;
#if STARLIGHT
    private static MainMenuManager? _mainMenu;
    private static StarlightMainMenuStartup _mainMenuStartup;
#endif

    // Cached active scene name. Reading SceneManager.GetActiveScene().name marshals a fresh managed
    // string across the IL2CPP boundary on every access; doing that per-frame in Update() was a steady
    // GC contributor. We update this only on scene load / active-scene change instead.
    private static string _activeSceneName = "";
    // sceneLoaded can precede activeSceneChanged. Preserve the old cache until the latter decides
    // whether the transition is a privacy boundary.
    private static string _sceneNameBeforeLoad = "";


    static VCManager()
    {
        ClassInjector.RegisterTypeInIl2Cpp<VCManager>();
    }

    internal static void RegisterSceneHook()
    {
        if (_sceneHookRegistered) return;
        _sceneHookRegistered = true;

        var scene = SceneManager.GetActiveScene();
        _activeSceneName = scene.name;
#if STARLIGHT
        ObserveMainMenuScene(scene);
#endif
        VoiceSceneState.SetEndGameSceneHint(_activeSceneName == "EndGame");
        VoiceChatRoom.NotifyScenePhaseBoundary();
        SceneManager.sceneLoaded +=
            (UnityEngine.Events.UnityAction<Scene, LoadSceneMode>)OnSceneLoaded;
        SceneManager.activeSceneChanged +=
            (UnityEngine.Events.UnityAction<Scene, Scene>)OnActiveSceneChanged;
#if STARLIGHT
        if (_mainMenuStartup.SceneHandle.HasValue)
            EnsureManagerObject();
#endif
    }

    private static void OnActiveSceneChanged(Scene previous, Scene next)
    {
        string previousSceneName = VoiceSceneInputPolicy.ResolvePreviousSceneName(
            previous.name,
            next.name,
            _activeSceneName,
            _sceneNameBeforeLoad);
        _sceneNameBeforeLoad = "";
        _activeSceneName = next.name;
#if STARLIGHT
        ObserveMainMenuScene(next);
#endif
        VoiceSceneState.SetEndGameSceneHint(_activeSceneName == "EndGame");
        VoiceChatRoom.NotifyScenePhaseBoundary();
        VoiceUiKit.ClosePersistentPanels(
            $"active-scene:{previousSceneName}->{next.name}",
            preserveHeldTransmitInputs:
                VoiceSceneInputPolicy.ShouldPreserveHeldTransmitInputs(
                    previousSceneName,
                    next.name));
    }

    private static void OnSceneLoaded(Scene scene, LoadSceneMode _)
    {
        // Among Us transitions are single-mode loads, so the loaded scene becomes the active one.
        // Refresh the cache here too in case activeSceneChanged ordering differs across the boundary.
        if (_activeSceneName != scene.name)
            _sceneNameBeforeLoad = _activeSceneName;
        _activeSceneName = scene.name;
#if STARLIGHT
        ObserveMainMenuScene(scene);
#endif
        VoiceSceneState.SetEndGameSceneHint(_activeSceneName == "EndGame");
        VoiceChatRoom.NotifyScenePhaseBoundary();
        // activeSceneChanged owns the privacy-boundary decision. This callback may run before or
        // after it, so it closes persistent UI without turning the second notification into a
        // spurious held-key release. Session creation/closure independently releases every hold.
        VoiceUiKit.ClosePersistentPanels(
            $"scene-loaded:{scene.name}",
            preserveHeldTransmitInputs: true);
        VoiceFirstRunSetup.CloseForSceneChange();
        EnsureManagerObject();
        switch (scene.name)
        {
            case "MainMenu":
            case "MatchMaking":
                VoiceJoinGuard.Reset();
                VoiceMembership.EndSession();
                VoiceLobbyRegistryPublisher.ClearLocalListing();
                VoiceChatRoom.CloseCurrentRoom($"scene-loaded:{scene.name}");
                VoiceLobbyBrowserUi.Clear();
                break;
        }
    }

    private static void EnsureManagerObject()
    {
        if (_managerObject != null) return;

        _managerObject = new GameObject("VC_Manager");
        GameObject.DontDestroyOnLoad(_managerObject);
        _managerObject.hideFlags |= HideFlags.DontUnloadUnusedAsset | HideFlags.HideAndDontSave;
        _managerObject.AddComponent<VCManager>();
    }

    private static float _lastUpdateErrorLogTime = -999f;
    private static string _lastUpdateErrorStep = "";

    // Unity calls this on its main thread before native/managed teardown. Release the active
    // session and synchronously terminate the process-lifetime helper here; AppDomain hooks are
    // the last-resort fallback.
    void OnApplicationQuit()
    {
        VoiceChatPluginMain.ShutdownVoiceRuntime("application-quit");
    }

    void OnApplicationPause(bool paused)
    {
#if ANDROID
        AndroidMicrophone.Permission.SetPaused(paused, System.Environment.TickCount64);
#endif
        if (paused)
        {
            try { VoiceChatPatches.ReleaseHeldTransmitInputs(); } catch { }
        }
#if ANDROID
        VoiceChatRoom.Current?.SetApplicationPaused(paused);
#endif
    }

    void OnApplicationFocus(bool hasFocus)
    {
#if ANDROID
        AndroidMicrophone.Permission.SetFocused(hasFocus, System.Environment.TickCount64);
#endif
        if (hasFocus) return;
        // KeyboardJoystick.Update is not guaranteed to run after Windows/Android focus is lost.
        // Release transmit holds from Unity's authoritative focus callback as well.
        try { VoiceChatPatches.ReleaseHeldTransmitInputs(); } catch { }
    }

    void Update()
    {
        switch (_activeSceneName)
        {
            case "OnlineGame":
            case "EndGame":
                VoiceJoinGuard.Tick();
                VoiceFrameProfiler.Tick();
                long vcTicks = VoiceFrameProfiler.Begin();
                VoiceChatPatches.UpdateKeybindsFromFrameDriver();
                VoiceSettingsPanelTriggers.UpdatePanelHotkeysFromFrameDriver();
                long hudTicks = VoiceFrameProfiler.Begin();
                SafeUpdateHud();
                VoiceFrameProfiler.End("hud", hudTicks);
                VoiceChatRoomDriver.Update();
                PingTrackerPatch.RenderEndGameOverlay();
                long pubTicks = VoiceFrameProfiler.Begin();
                VoiceLobbyRegistryPublisher.Update();
                VoiceFrameProfiler.End("publisher", pubTicks);
                VoiceFrameProfiler.End("vc.tick", vcTicks);
                break;
            default:
                // Left the profiled scenes: flush the final frame + open window so they aren't stranded.
                // No-ops when profiling is disabled or nothing is pending.
                VoiceFrameProfiler.Flush();
                break;
        }
#if ANDROID
        AndroidMicrophone.Permission.Tick(System.Environment.TickCount64);
#endif
    }

#if STARLIGHT
    private static void ObserveMainMenuScene(Scene scene)
    {
        if (!_mainMenuStartup.ObserveScene(_activeSceneName == "MainMenu" ? scene.handle : null))
            return;

        _mainMenu = null;
        PerfectCommsUpdateNotifier.Clear();
    }

    void LateUpdate()
    {
        if (_mainMenuStartup.SceneHandle is not int sceneHandle)
            return;

        var menu = _mainMenu;
        int? menuId = _mainMenuStartup.MenuInstanceId;
        if (menu == null)
        {
            menu = _mainMenu = FindMainMenuInScene(sceneHandle);
            menuId = menu != null ? menu.GetInstanceID() : null;
            if (menuId.HasValue)
                VoiceChatPluginMain.Logger.LogInfo("[PC-BOOT] Starlight main menu: waiting for game startup");
        }

        bool active = menu != null && menu.isActiveAndEnabled;
        bool finished = active && menu!.finishStartup;
        switch (_mainMenuStartup.Tick(menuId, active, finished, finished ? Time.frameCount : 0))
        {
            case StarlightMainMenuStep.Begin:
                VoiceChatPluginMain.Logger.LogInfo("[PC-BOOT] Starlight main menu: game startup finished");
                VoiceFirstRunSetupMainMenuLifecycle.OnMainMenuStarted(menu!);
                break;
            case StarlightMainMenuStep.FirstUpdate:
                VoiceChatPluginMain.Logger.LogInfo("[PC-BOOT] Starlight main menu: checking first-run setup");
                VoiceFirstRunSetupMainMenuLifecycle.UpdateMainMenu(menu!);
                VoiceChatPluginMain.Logger.LogInfo("[PC-BOOT] Starlight main menu: first-run check finished");
                break;
            case StarlightMainMenuStep.Update:
                VoiceFirstRunSetupMainMenuLifecycle.UpdateMainMenu(menu!);
                break;
        }
    }

    private static MainMenuManager? FindMainMenuInScene(int sceneHandle)
    {
        var menu = UnityEngine.Object.FindObjectOfType<MainMenuManager>();
        if (menu == null || (menu.gameObject.scene.handle == sceneHandle && menu.isActiveAndEnabled))
            return menu;

        foreach (var candidate in UnityEngine.Object.FindObjectsOfType<MainMenuManager>())
            if (candidate.gameObject.scene.handle == sceneHandle && candidate.isActiveAndEnabled)
                return candidate;

        return null;
    }
#endif

    // IL2CPP scene transitions can invalidate AllPlayerControls mid-walk; swallow the throw so
    // Update isn't aborted, which would strand the player in their last (possibly wrong) mute state.
    private static void SafeUpdateHud()
    {
        try
        {
            VoiceChatHudState.UpdateHud();
        }
        catch (System.Exception ex)
        {
            string step = VoiceChatHudState.LastUpdateStep;
            string context = VoiceChatHudState.DescribeUpdateContext();
            VoiceChatHudState.RecoverAfterUpdateFailure();
            // Keep repeated failures quiet, but do not hide a second failure in a different
            // initialization step (for example mic clone then speaker clone) behind the timer.
            if (step == _lastUpdateErrorStep && Time.time - _lastUpdateErrorLogTime < 5f) return;
            _lastUpdateErrorLogTime = Time.time;
            _lastUpdateErrorStep = step;
            VoiceDiagnostics.DebugError(
                $"[VC] HUD update failed scene={_activeSceneName} frame={Time.frameCount} " +
                $"{context}: {ex.GetType().Name}: {ex.Message}");
        }
    }

}
