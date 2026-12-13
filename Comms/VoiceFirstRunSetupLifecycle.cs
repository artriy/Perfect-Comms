#if !STARLIGHT
using HarmonyLib;
#endif
using UnityEngine;

namespace VoiceChatPlugin.VoiceChat;

internal static class VoiceFirstRunSetupMainMenuLifecycle
{
    private static int _menuInstanceId = int.MinValue;
    private static MainMenuAutomaticSetup _automaticSetup;

    internal static void OnMainMenuStarted(MainMenuManager menu)
    {
        _menuInstanceId = menu.GetInstanceID();
        _automaticSetup.Arm(Time.frameCount);
        PerfectCommsUpdateNotifier.OnMainMenuLoaded();
    }

    internal static void UpdateMainMenu(MainMenuManager menu)
    {
#if STARLIGHT
        if (_automaticSetup.Pending)
        {
            AdvanceAutomaticSetup(menu);
            return;
        }
        if (VoiceFirstRunSetup.IsOpen) return;
#else
        AdvanceAutomaticSetup(menu);
#endif
        VoiceLobbyBrowserUi.EnsureMainMenuButton(menu);
        VoiceLobbyBrowserUi.Update();
        PerfectCommsUpdateNotifier.Update(menu);
    }

    private static void AdvanceAutomaticSetup(MainMenuManager menu)
    {
        if (!_automaticSetup.Pending || menu.GetInstanceID() != _menuInstanceId)
            return;

        int frame = Time.frameCount;
        if (!_automaticSetup.ShouldAttempt(frame))
            return;

        bool shown = VoiceFirstRunSetup.TryShowAutomatic();
        _automaticSetup.RecordAttempt(frame, shown, !shown && VoiceFirstRunSetup.ShouldDeferMainMenuPopups);
    }
}

internal struct MainMenuAutomaticSetup
{
    private int _waitThroughFrame;

    internal bool Pending { get; private set; }

    internal void Arm(int frame)
    {
        _waitThroughFrame = frame;
        Pending = true;
    }

    internal bool ShouldAttempt(int frame)
        => Pending && frame > _waitThroughFrame;

    internal void RecordAttempt(int frame, bool shown, bool shouldDefer)
    {
        Pending = !shown && shouldDefer;
        if (Pending)
            _waitThroughFrame = frame + 30;
    }
}

#if STARLIGHT
internal enum StarlightMainMenuStep
{
    None,
    Begin,
    FirstUpdate,
    Update
}

internal struct StarlightMainMenuStartup
{
    private int? _lastMenuFrame;
    private bool _updated;

    internal int? SceneHandle { get; private set; }
    internal int? MenuInstanceId { get; private set; }

    internal bool ObserveScene(int? sceneHandle)
    {
        if (SceneHandle == sceneHandle)
            return false;

        SceneHandle = sceneHandle;
        ObserveMenu(null);
        return true;
    }

    internal StarlightMainMenuStep Tick(int? menuInstanceId, bool active, bool startupFinished, int frame)
    {
        if (!SceneHandle.HasValue)
            return StarlightMainMenuStep.None;

        ObserveMenu(menuInstanceId);
        if (!menuInstanceId.HasValue || !active || !startupFinished || _lastMenuFrame == frame)
            return StarlightMainMenuStep.None;

        bool firstReadyFrame = !_lastMenuFrame.HasValue;
        _lastMenuFrame = frame;
        if (firstReadyFrame)
            return StarlightMainMenuStep.Begin;

        if (_updated)
            return StarlightMainMenuStep.Update;

        _updated = true;
        return StarlightMainMenuStep.FirstUpdate;
    }

    private void ObserveMenu(int? menuInstanceId)
    {
        if (MenuInstanceId == menuInstanceId)
            return;

        MenuInstanceId = menuInstanceId;
        _lastMenuFrame = null;
        _updated = false;
    }
}
#endif

#if !STARLIGHT
[HarmonyPatch(typeof(MainMenuManager), nameof(MainMenuManager.Start))]
internal static class VoiceMainMenuStartPatch
{
    private static void Postfix(MainMenuManager __instance)
        => VoiceFirstRunSetupMainMenuLifecycle.OnMainMenuStarted(__instance);
}

[HarmonyPatch(typeof(MainMenuManager), "LateUpdate")]
internal static class VoiceMainMenuLateUpdatePatch
{
    private static void Postfix(MainMenuManager __instance)
        => VoiceFirstRunSetupMainMenuLifecycle.UpdateMainMenu(__instance);
}
#endif
