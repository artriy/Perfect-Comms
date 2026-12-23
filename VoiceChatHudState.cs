using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;
using static UnityEngine.UI.Button;
using Object = UnityEngine.Object;

namespace VoiceChatPlugin.VoiceChat;

internal readonly struct VoiceHudRect
{
    internal VoiceHudRect(float x, float y, float width, float height)
    {
        X = x;
        Y = y;
        Width = width;
        Height = height;
    }

    internal float X { get; }
    internal float Y { get; }
    internal float Width { get; }
    internal float Height { get; }
    internal float XMin => X;
    internal float XMax => X + Width;
    internal float YMin => Y;
    internal float YMax => Y + Height;
    internal float CenterX => X + Width * 0.5f;
    internal float CenterY => Y + Height * 0.5f;
}

internal readonly struct VoiceHudPoint
{
    internal VoiceHudPoint(float x, float y)
    {
        X = x;
        Y = y;
    }

    internal float X { get; }
    internal float Y { get; }
}

public static partial class VoiceChatHudState
{
    internal enum SharedMicTooltipOwner
    {
        None,
        Microphone,
        Radio,
    }

    private static PassiveButton? _micButton;
    private static GameObject? _micButtonObj;
    private static PassiveButton? _spkButton;
    private static GameObject? _spkButtonObj;
    // Cached child SpriteRenderers so the per-frame refresh/sort paths avoid Transform.Find + GetComponent
    // and GetComponentsInChildren (managed array alloc + IL2CPP interop) every frame. Captured when the
    // (one-time) buttons are created; re-acquired automatically if a cache entry is null.
    private static SpriteRenderer? _micIconSr;
    private static SpriteRenderer? _spkIconSr;
    private static SpriteRenderer[]? _micButtonSrs;
    private static SpriteRenderer[]? _spkButtonSrs;
#if !ANDROID
    private const float ButtonScale = 0.35f;
    private static float _buttonCanvasSize;
#endif
    private const int ButtonSortOrder = 32760;
    private const int TooltipSortOrder = 32767;
#if ANDROID
    private const float TooltipHalfWidth = 1.35f;
    private const float TooltipHalfHeight = 1.25f;
    private const float TooltipButtonGap = 0.35f;
    private const float TooltipViewportPadding = 0.02f;
#else
    private static int _tooltipRevision;
    private static VoiceHudRect _hoverBounds;
#endif
    private const float ButtonViewportDepth = 10f;
    private static float _btnX = VoiceHudLayout.DefaultX;
    private static float _btnY = VoiceHudLayout.DefaultY;
    private static VoiceHudLayout _buttonLayout;
    private static bool _compactMode;
    private static float _buttonOpacity = 0.75f;
    private static VoiceQuickActions? _quickActions;
    internal static bool QuickActionsOwnPointer => _quickActions?.BlocksPointer == true;
    private static VoiceControlsLayout _controlsLayout = VoiceControlsLayout.Vertical;
    private static bool _voiceControlsHudEnabled = true;
    private static GameObject? _micTooltip;
    private static GameObject? _spkTooltip;
    private static TextMeshPro? _micTooltipTmp;
    private static TextMeshPro? _spkTooltipTmp;
    private static SharedMicTooltipOwner _sharedMicTooltipOwner;
    // Fix 4-HUD-b: KeepTooltipOnTop ran GetComponentsInChildren<Renderer>(true) AND
    // GetComponentsInChildren<TextMeshPro>(true) for BOTH tooltips EVERY frame (the largest avoidable
    // per-frame managed-array alloc on the HUD path). The tooltip hierarchy is static, so cache each
    // child set once (mirrors the _micButtonSrs pattern) and only re-stamp sorting per frame. Both the
    // Renderer set and the TextMeshPro set must be cached/stamped — the TMP's sortingLayerID is stamped
    // on a separate path from the Renderer's sortingLayerName, so dropping either regresses sorting.
    private static Renderer[]? _micTooltipRenderers;
    private static Renderer[]? _spkTooltipRenderers;
    private static TextMeshPro[]? _micTooltipTmps;
    private static TextMeshPro[]? _spkTooltipTmps;
    private static GameObject? _toastObj;
    private static TextMeshPro? _toastTmp;
    private static Renderer[]? _toastRenderers;
    private static TextMeshPro[]? _toastTmps;
    private static string _toastMessage = "";
    private static float _toastExpiry;
    private const float ToastDurationSeconds = 4f;
    private const float ToastViewportY = 0.84f;
    private static GameObject? _compactStatusObj;
    private static TextMeshPro? _compactStatusTmp;
    private static Renderer[]? _compactStatusRenderers;
    private static TextMeshPro[]? _compactStatusTmps;
    private static string _compactStatusMessage = "";
    private static float _compactStatusExpiry;
    private static string _lastCompactTransient = "";
    private static string _lastCompactWarning = "";
    private static string _lastCompactRendered = "";
    private static bool _lastCompactMicMuted;
    private static bool _lastCompactDeafened;
    private static bool _lastCompactStateEnabled = true;
    private const float CompactStatusDurationSeconds = 2.5f;
    private const float CompactStatusViewportGap = 0.055f;
    private const float CompactStatusViewportPadding = 0.01f;
    private const float CompactStatusFallbackHalfWidthViewport = 0.145f;
    private const float CompactStatusFallbackHalfHeightViewport = 0.065f;
    private static bool _micMuted;
    private static bool _pushToMuteHeld;
    private static bool _teamRadioHeld;
    private static bool _keyboardTeamRadioHeld;
    private static VoiceTeamRadioChannel _teamRadioChannel = VoiceTeamRadioChannel.None;
    private static string _managedTeamRadioKey = string.Empty;
    private static bool _pushToTalkHeld;
    private static bool _keyboardPushToTalkHeld;
    private static bool _speakerMuted;
    private static bool _initialized;
    private static int _audioPolicyRevision;
    private static int _lastAudioPolicyRevision = -1;
    private static int _lastAudioPolicyFrame = -1;
    private static VoiceGameStateSnapshot? _lastAudioPolicySnapshot;
    // Audio policy must survive the short windows where Unity has destroyed/recreated the HUD or
    // LocalPlayer but the authenticated voice room is intentionally kept alive. Keep the last
    // trustworthy local snapshot so role/death policy can be evaluated for the *current* phase
    // without depending on a MapButton (or briefly treating an unresolved player as unrestricted).
    private static VoicePlayerSnapshot? _lastTrustedLocalAudioState;
    private static DateTime _nextAudioPolicyErrorLogUtc = DateTime.MinValue;
    private static float _overlayScale = 1.30f;
    // SafeUpdateHud includes this marker in its throttled failure log. IL2CPP exceptions often lose
    // their managed stack, so recording the operation about to run is the only reliable way to
    // distinguish a not-yet-ready HUD template from role-state or scene-teardown failures.
    private static string _lastUpdateStep = "not-started";

    internal static string LastUpdateStep => _lastUpdateStep;

    internal static void RecoverAfterUpdateFailure()
    {
        // Unity's managed wrapper can remain non-null for one frame after its native GameObject was
        // destroyed. Drop every cached wrapper so the next HUD update clones fresh scene objects.
        _cachedMainCamera = null;
        DestroyButtons();
        DestroyTooltips();
        DestroyCompactStatus();
        DestroyGhostListeningNotice();
        // Preserve the HUD-independent privacy contract even when setup/role/UI work threw before
        // the normal policy point in UpdateHud.
        ApplyAudioPolicy(VoiceChatRoom.Current?.CurrentSnapshot);
    }

    public static bool IsMuted => IsManualMuteActive();
    public static bool IsTeamRadio => IsInTeamRadioMode();
    public static bool IsImpostorRadio => IsTeamRadio;
    public static bool IsSpeakerMuted => _speakerMuted;
    internal static bool IsLocalTransmitBlocked => TryGetLocalTransmitBlockReason(out _);

    internal static void ShowToast(string message)
    {
        _toastMessage = message ?? "";
        _toastExpiry = Time.time + ToastDurationSeconds;
    }

    // Time.time is main-thread-only, so off-thread callers (sidecar supervisor / voice worker
    // threads) stash the message here; UpdateHud drains it into ShowToast on the main thread.
    private static volatile string? _pendingToast;

    internal static void ShowToastThreadSafe(string message)
        => _pendingToast = message ?? "";

    /// <summary>
    /// Shows an existing routine voice notification on the small status surface. Deliberately
    /// separate from ShowToast: helper failures and compatibility notices retain the prominent
    /// banner, while refresh/mode/mix confirmations no longer occupy the center of the screen.
    /// </summary>
    internal static void ShowCompactStatus(string message)
    {
        _compactStatusMessage = message ?? "";
        _compactStatusExpiry = Time.unscaledTime + CompactStatusDurationSeconds;
    }

    internal static void Init()
    {
        if (_initialized) return;
        _initialized = true;

        SceneManager.sceneLoaded +=
            (UnityEngine.Events.UnityAction<Scene, LoadSceneMode>)((_, __) =>
            {
                _lastUpdateStep = "scene-reset";
                _cachedMainCamera = null;
                DestroyButtons();
                DestroyTooltips();
                DestroyToast();
                DestroyCompactStatus();
                DestroyGhostListeningNotice();
            });

        var settings = VoiceSettings.Instance;
        if (settings != null)
        {
            RefreshButtonLayout(settings);
            ApplyOverlayScale(settings.OverlayScale.Value);
            ApplySessionPreferences(settings);
        }
    }

    /// <summary>
    /// Resets process-static HUD/input state for a confirmed new voice session. StartMuted and
    /// StartDeafened are session defaults, not one-time plugin-load defaults; PTT/radio holds must
    /// never carry across lobbies.
    /// </summary>
    internal static void BeginVoiceSession()
    {
        // The setup canvas and its microphone preview are persistent. A newly authenticated room
        // must take capture ownership before any HUD/input state is applied.
        try { VoiceFirstRunSetup.ForceClose(); } catch { }
        _teamRadioHeld = false;
        _keyboardTeamRadioHeld = false;
        _teamRadioChannel = VoiceTeamRadioChannel.None;
        _managedTeamRadioKey = string.Empty;
        _pushToTalkHeld = false;
        _keyboardPushToTalkHeld = false;
        _pushToMuteHeld = false;
#if ANDROID
        ResetAndroidTouchState();
#endif
        _lastTrustedLocalAudioState = null;
        DestroyGhostListeningNotice();

        var settings = VoiceSettings.Instance;
        if (settings != null)
            ApplySessionPreferences(settings);
        else
        {
            // Missing settings during bootstrap is a fail-closed capture state.
            _micMuted = true;
            _speakerMuted = false;
        }
        InvalidateAudioPolicyCache();
    }

    internal static void EndVoiceSession()
    {
        _quickActions?.Hide();
        _teamRadioHeld = false;
        _keyboardTeamRadioHeld = false;
        _teamRadioChannel = VoiceTeamRadioChannel.None;
        _managedTeamRadioKey = string.Empty;
        _pushToTalkHeld = false;
        _keyboardPushToTalkHeld = false;
        _pushToMuteHeld = false;
#if ANDROID
        ResetAndroidTouchState();
#endif
        _lastTrustedLocalAudioState = null;
        DestroyGhostListeningNotice();
        _compactStatusMessage = "";
        _compactStatusExpiry = 0f;
        InvalidateAudioPolicyCache();
    }

    internal static void ReleaseTransmitHoldsFailClosed(bool pushToMuteHeld)
    {
        _quickActions?.Hide();
        bool changed = _teamRadioHeld || _pushToTalkHeld || _pushToMuteHeld != pushToMuteHeld;
        _teamRadioHeld = false;
        _keyboardTeamRadioHeld = false;
        _pushToTalkHeld = false;
        _keyboardPushToTalkHeld = false;
        _pushToMuteHeld = pushToMuteHeld;
#if ANDROID
        ResetAndroidTouchState();
#endif
        if (!changed) return;

        InvalidateAudioPolicyCache();
        // State is already fail-closed even if a Unity wrapper disappears during the best-effort
        // backend/UI refresh below.
        try { ApplyMicState(); } catch { }
        try { RefreshButtonVisuals(); } catch { }
    }

    internal static void ApplySessionPreferences(VoiceChatLocalSettings settings)
    {
        _micMuted = settings.MicMode.Value == VoiceMicMode.PushToTalk
            ? false
            : settings.StartMuted.Value;
        _speakerMuted = settings.StartDeafened.Value;
    }

    internal static void RefreshButtonLayout()
    {
        var settings = VoiceSettings.Instance;
        if (settings == null) return;
        RefreshButtonLayout(settings);
    }

    private static void RefreshButtonLayout(VoiceChatLocalSettings settings)
    {
        _btnX = settings.ButtonPositionX.Value;
        _btnY = settings.ButtonPositionY.Value;
        _controlsLayout = settings.VoiceControlsLayout.Value;
        _compactMode = settings.CompactMode.Value;
        _buttonOpacity = settings.ButtonOpacity.Value;
        if (!_compactMode) _quickActions?.Hide();
        _voiceControlsHudEnabled = VoiceHudFeatureVisibility.Resolve(
            settings.DisableVoiceControlsHud.Value,
            settings.DisableSpeakingBar.Value).VoiceControlsHudVisible;
        if (!_voiceControlsHudEnabled)
        {
            HideVoiceControlsHud();
            return;
        }
        PositionButtons();
    }
    // Camera.main is a FindGameObjectWithTag scan in IL2CPP; cache it and refetch only when null/destroyed (Unity != null detects destroyed).
    private static Camera? _cachedMainCamera;
    private static Camera? MainCamera()
    {
        if (_cachedMainCamera != null) return _cachedMainCamera;
        _cachedMainCamera = Camera.main;
        return _cachedMainCamera;
    }

    private static void PositionButtons()
    {
        if (!_voiceControlsHudEnabled || _micButtonObj == null || _spkButtonObj == null)
            return;

        var cam = MainCamera();
        if (cam == null)
        {
            _buttonLayout = default;
            HideVoiceControlsHud();
            return;
        }
        var drag = _quickActions?.DragPosition;
#if ANDROID
        _buttonLayout = new VoiceHudLayout(VoiceHudLayout.SafePixels(cam), drag?.X ?? _btnX, drag?.Y ?? _btnY,
            _controlsLayout, _overlayScale, AndroidRadioVisible, _compactMode,
            VoiceMembership.MediaEnabled && IsPushToTalkMode());
        PositionAndroidButtons(cam, _micButtonObj, _spkButtonObj);
#else
        if (_compactMode)
        {
            if (_hoverBounds.Width > 0f) HideTooltips();
            _buttonLayout = new VoiceHudLayout(VoiceHudLayout.SafePixels(cam), drag?.X ?? _btnX, drag?.Y ?? _btnY,
                _controlsLayout, _overlayScale, false, compact: true);
            return;
        }
        var mic = _micButtonObj.transform;
        var speaker = _spkButtonObj.transform;
        var scale = mic.lossyScale;
        float worldHeight = 2f * cam.orthographicSize;
        float pixelsX = cam.pixelWidth / (worldHeight * cam.aspect);
        float pixelsY = cam.pixelHeight / worldHeight;
        float spacing = _overlayScale * ButtonScale * 0.8f *
            (_controlsLayout == VoiceControlsLayout.Vertical ? pixelsY : pixelsX);
        _buttonLayout = new VoiceHudLayout(VoiceHudLayout.SafePixels(cam), _btnX, _btnY, _controlsLayout,
            _buttonCanvasSize * Mathf.Abs(scale.x) * pixelsX,
            _buttonCanvasSize * Mathf.Abs(scale.y) * pixelsY, spacing);
        mic.position = WorldPosition(_buttonLayout.Mic);
        speaker.position = WorldPosition(_buttonLayout.Speaker);

        Vector3 WorldPosition(VoiceHudRect button)
        {
            var world = cam.ScreenToWorldPoint(new Vector3(button.CenterX, button.CenterY, ButtonViewportDepth));
            return new Vector3(world.x, world.y, -100f);
        }
#endif
    }

    private static void IncludeViewportPoint(
        Vector3 point,
        ref float minX,
        ref float maxX,
        ref float minY,
        ref float maxY)
    {
        minX = Mathf.Min(minX, point.x);
        maxX = Mathf.Max(maxX, point.x);
        minY = Mathf.Min(minY, point.y);
        maxY = Mathf.Max(maxY, point.y);
    }

    internal static float CalculateViewportShift(float min, float max, float minAllowed, float maxAllowed)
    {
        float allowedSize = maxAllowed - minAllowed;
        float currentSize = max - min;

        if (currentSize > allowedSize)
            return (minAllowed + maxAllowed) * 0.5f - (min + max) * 0.5f;
        if (min < minAllowed)
            return minAllowed - min;
        if (max > maxAllowed)
            return maxAllowed - max;
        return 0f;
    }

    internal static VoiceHudRect NormalizedSafeViewportRect(Camera cam)
    {
        Rect safeArea = Screen.safeArea;
        Rect cameraPixelRect = cam.pixelRect;
        return CameraRelativeSafeViewportRect(
            new VoiceHudRect(safeArea.x, safeArea.y, safeArea.width, safeArea.height),
            new VoiceHudRect(
                cameraPixelRect.x,
                cameraPixelRect.y,
                cameraPixelRect.width,
                cameraPixelRect.height));
    }

    internal static VoiceHudRect CameraRelativeSafeViewportRect(
        VoiceHudRect safeArea,
        VoiceHudRect cameraPixelRect)
    {
        if (!HasPositiveFiniteSize(cameraPixelRect))
            return new VoiceHudRect(0f, 0f, 1f, 1f);
        if (!HasPositiveFiniteSize(safeArea))
            return new VoiceHudRect(0f, 0f, 1f, 1f);

        float xMin = MathF.Max(safeArea.XMin, cameraPixelRect.XMin);
        float xMax = MathF.Min(safeArea.XMax, cameraPixelRect.XMax);
        float yMin = MathF.Max(safeArea.YMin, cameraPixelRect.YMin);
        float yMax = MathF.Min(safeArea.YMax, cameraPixelRect.YMax);
        if (xMax <= xMin || yMax <= yMin)
            return new VoiceHudRect(0f, 0f, 1f, 1f);

        return new VoiceHudRect(
            (xMin - cameraPixelRect.XMin) / cameraPixelRect.Width,
            (yMin - cameraPixelRect.YMin) / cameraPixelRect.Height,
            (xMax - xMin) / cameraPixelRect.Width,
            (yMax - yMin) / cameraPixelRect.Height);
    }

    internal static VoiceHudPoint SafeViewportAnchor(
        VoiceHudRect safeViewport,
        float normalizedX,
        float normalizedY)
        => new(
            safeViewport.XMin + safeViewport.Width * normalizedX,
            safeViewport.YMin + safeViewport.Height * normalizedY);

    internal static VoiceHudPoint CalculateViewportRectShift(
        VoiceHudRect contentBounds,
        VoiceHudRect safeViewport,
        float paddingX = 0f,
        float paddingY = 0f)
        => new(
            CalculateViewportShift(
                contentBounds.XMin,
                contentBounds.XMax,
                safeViewport.XMin + paddingX,
                safeViewport.XMax - paddingX),
            CalculateViewportShift(
                contentBounds.YMin,
                contentBounds.YMax,
                safeViewport.YMin + paddingY,
                safeViewport.YMax - paddingY));

    private static bool HasPositiveFiniteSize(VoiceHudRect rect)
        => rect.Width > 0f
           && rect.Height > 0f
           && !float.IsNaN(rect.X)
           && !float.IsInfinity(rect.X)
           && !float.IsNaN(rect.Y)
           && !float.IsInfinity(rect.Y)
           && !float.IsNaN(rect.Width)
           && !float.IsInfinity(rect.Width)
           && !float.IsNaN(rect.Height)
           && !float.IsInfinity(rect.Height);
    // P1.2: pre-warm the one-time HUD init off the game-entry frame. The first UpdateHud() otherwise lands the
    // ~24 MB / ~177 ms first-init (embedded-PNG sprite decode + HUD button Instantiate + tooltip GameObject
    // creation) on the worst transition frame, next to the engine scene-load freeze and the peer-join wave. This
    // is called from room construction (the same lifecycle slot as WarmOpusCodec) so the work is already done by
    // the time the HUD first renders. It is fully idempotent: it only does work EnsureHudButtons/EnsureTooltips/
    // LoadSprite would have done on first use, so those per-frame paths remain the fallback (they find the work
    // already done) and HUD appearance/behaviour is unchanged. MUST be called on the Unity main thread (Unity
    // object creation), which the room-construction slot already is.
    public static void Prewarm()
    {
        try
        {
            var settings = VoiceSettings.Instance;
            if (settings != null &&
                !VoiceHudFeatureVisibility.Resolve(
                    settings.DisableVoiceControlsHud.Value,
                    settings.DisableSpeakingBar.Value).VoiceControlsHudVisible)
                return;
            // 1) Decode every embedded-PNG sprite now (the dominant first-init cost). HudManager-independent and
            //    cached in _spriteCache, so the later CreateIconChild/LoadSprite calls are free.
            _ = Sprites.MicOn;
            _ = Sprites.MicOff;
            _ = Sprites.SpkOn;
            _ = Sprites.SpkOff;
#if ANDROID
            _ = LoadControlSprite(AndroidRadioSprite);
#endif

            // 2) If the HUD already exists, pre-instantiate both buttons and the tooltip objects
            //    under the real HUD root. If the HUD is not up yet, the per-frame path builds them.
            var hud = PingTrackerPatch.ExistingHud;
            if (hud != null && PingTrackerPatch.HudReady(hud) && hud.MapButton != null)
            {
                // EnsureHudButtons builds at most one button per call.
                EnsureHudButtons(hud);
                EnsureHudButtons(hud);
                EnsureTooltips(hud); // CreateTooltipObject sets each tooltip inactive
            }
        }
        catch (Exception ex)
        {
            // Best-effort: any failure just falls back to the per-frame first-use path; never break room setup.
            VoiceDiagnostics.DebugError("[VC] HUD pre-warm failed: " + ex.Message);
        }
    }

    internal static void UpdateHud()
    {
        _lastUpdateStep = "readiness.hud";
        var hud = PingTrackerPatch.ExistingHud;
        if (hud == null || !PingTrackerPatch.HudReady(hud))
        {
            DestroyGhostListeningNotice();
            HideVoiceControlsHud();
            ApplyAudioPolicy(VoiceChatRoom.Current?.CurrentSnapshot);
            _lastUpdateStep = "waiting.hud";
            return;
        }

        _lastUpdateStep = "readiness.local-player";
        var localPlayer = PlayerControl.LocalPlayer;
        if (localPlayer == null)
        {
            DestroyGhostListeningNotice();
            HideVoiceControlsHud();
            ApplyAudioPolicy(VoiceChatRoom.Current?.CurrentSnapshot);
            _lastUpdateStep = "waiting.local-player";
            return;
        }

        // LocalPlayer becomes non-null a few frames before its GameData and the lobby HUD template
        // are guaranteed to be ready. Do not run role queries or clone MapButton in that window.
        // This was the timing in the observed one-shot early-lobby NullReferenceException.
        _lastUpdateStep = "readiness.local-data";
        if (localPlayer.Data == null)
        {
            DestroyGhostListeningNotice();
            HideVoiceControlsHud();
            ApplyAudioPolicy(VoiceChatRoom.Current?.CurrentSnapshot);
            _lastUpdateStep = "waiting.local-data";
            return;
        }

        _lastUpdateStep = "readiness.map-button";
        if (hud.MapButton == null)
        {
            DestroyGhostListeningNotice();
            HideVoiceControlsHud();
            ApplyAudioPolicy(VoiceChatRoom.Current?.CurrentSnapshot);
            _lastUpdateStep = "waiting.map-button";
            return;
        }

        _lastUpdateStep = "pending-toast";
        var pendingToast = _pendingToast;
        if (pendingToast != null) { _pendingToast = null; ShowToast(pendingToast); }

        _lastUpdateStep = "ensure-buttons";
        long bTicks = VoiceFrameProfiler.Begin();
        EnsureHudButtons(hud);
        VoiceFrameProfiler.End("hud.buttons", bTicks);
        if (_voiceControlsHudEnabled)
        {
            _lastUpdateStep = "ensure-tooltips";
            long tTicks = VoiceFrameProfiler.Begin();
            EnsureTooltips(hud);
            VoiceFrameProfiler.End("hud.tooltips", tTicks);
            _lastUpdateStep = "ensure-parent";
            EnsureHudParent(hud);
        }
        else
        {
            _lastUpdateStep = "controls-hidden";
            HideVoiceControlsHud();
        }
        _lastUpdateStep = "role-state";
        VoiceRoleMuteState.Update();
        // Apply exactly once after role/cache refresh on the ready-HUD path. The room tick later in
        // this frame sees the same snapshot/revision and reuses this result.
        _lastUpdateStep = "apply-mic-state";
        ApplyMicState();
        _lastUpdateStep = "button-visibility";
        UpdateHudButtonsVisibility();
        if (_compactMode && VoiceMembership.MediaEnabled && VoiceChatRoom.Current != null &&
            _voiceControlsHudEnabled && _buttonLayout.Launcher.Width > 0f &&
            _micButtonObj != null && _spkButtonObj != null && !VoiceUiKit.BlockGameInput &&
            !VoiceChatPatches.ShouldSuppressVoiceInput() && Minigame.Instance == null &&
            !VoiceOptionsMenuEntry.MenuOpen && !VoiceHostMenuEntry.MenuOpen)
        {
            _quickActions ??= new VoiceQuickActions();
            _quickActions.Tick(_buttonLayout, IsPushToTalkMode(), _buttonOpacity);
        }
        else _quickActions?.Hide();
#if ANDROID
        _lastUpdateStep = "touch-input";
        if (_voiceControlsHudEnabled && VoiceMembership.MediaEnabled)
            UpdateAndroidTouchInput();
        else
            ReleaseAndroidTouchInput();
#endif
        if (_voiceControlsHudEnabled)
        {
            _lastUpdateStep = "button-visuals";
            long vTicks = VoiceFrameProfiler.Begin();
            RefreshButtonVisuals();
            VoiceFrameProfiler.End("hud.visuals", vTicks);
        }
        _lastUpdateStep = "toast";
        UpdateToast(hud);
        _lastUpdateStep = "compact-status";
        UpdateCompactStatus(hud);
        _lastUpdateStep = "ghost-listening-notice";
        UpdateGhostListeningNotice(hud);
        _lastUpdateStep = "complete";
    }

    internal static bool ShouldApplyMicStateWhileHudUnavailable(VoiceGamePhase phase) => true;

    internal static string DescribeUpdateContext()
    {
        try
        {
            var hud = PingTrackerPatch.ExistingHud;
            var local = PlayerControl.LocalPlayer;
            return $"step={_lastUpdateStep} hud={hud != null} mapButton={hud != null && hud.MapButton != null} " +
                   $"local={local != null} localData={local != null && local.Data != null} " +
                   $"micObj={_micButtonObj != null} speakerObj={_spkButtonObj != null}";
        }
        catch (Exception ex)
        {
            return $"step={_lastUpdateStep} contextProbeFailed={ex.GetType().Name}";
        }
    }

    private static void EnsureHudButtons(HudManager hud)
    {
        if (hud.MapButton == null || !_voiceControlsHudEnabled)
            return;
        _lastUpdateStep = "buttons.resolve-root";
        var root = ResolveHudRoot(hud);

        if (_micButtonObj == null)
        {
            var obj = CreateHudButton(
                hud,
                root,
                "mic",
                "VC_MicButton",
                "VoiceChatPlugin.Resources.MicOn.png",
#if ANDROID
                AndroidMicButtonClick,
#else
                ToggleMutePublic,
#endif
                ShowMicTooltip,
                hideTooltipOnMouseOut: true,
                out var button,
                out var icon,
#if ANDROID
                out _micPlate,
#endif
                out var renderers);
#if !ANDROID
            var canvas = icon.sprite;
            _buttonCanvasSize = canvas.rect.width / canvas.pixelsPerUnit;
#endif
            _micButtonObj = obj;
            _micButton = button;
            _micIconSr = icon;
            _micButtonSrs = renderers;
            return;
        }

        if (_spkButtonObj == null)
        {
            var obj = CreateHudButton(
                hud,
                root,
                "speaker",
                "VC_SpkButton",
                "VoiceChatPlugin.Resources.SpeakerOn.png",
                ToggleSpeakerPublic,
                ShowSpeakerTooltip,
                hideTooltipOnMouseOut: true,
                out var button,
                out var icon,
#if ANDROID
                out _speakerPlate,
#endif
                out var renderers);
            _spkButtonObj = obj;
            _spkButton = button;
            _spkIconSr = icon;
            _spkButtonSrs = renderers;
            return;
        }

#if ANDROID
        EnsureAndroidRadioTouchButton(hud, root);
#endif
    }


    private static GameObject CreateHudButton(
        HudManager hud,
        Transform root,
        string diagnosticName,
        string objectName,
        string iconResource,
        Action onClick,
        Action? onMouseOver,
        bool hideTooltipOnMouseOut,
        out PassiveButton button,
        out SpriteRenderer icon,
#if ANDROID
        out SpriteRenderer plate,
#endif
        out SpriteRenderer[]? renderers)
    {
        GameObject? created = null;
        try
        {
            _lastUpdateStep = $"buttons.{diagnosticName}.template";
            var template = hud.MapButton;
            if (template == null || template.gameObject == null)
                throw new InvalidOperationException($"HUD MapButton template unavailable while creating {diagnosticName}");

            _lastUpdateStep = $"buttons.{diagnosticName}.clone";
            created = Object.Instantiate(template.gameObject, root);
            if (created == null)
                throw new InvalidOperationException($"HUD MapButton clone failed while creating {diagnosticName}");

            created.name = objectName;
#if ANDROID
            created.SetActive(false);
#else
            created.transform.localScale = Vector3.one * (_overlayScale * ButtonScale);
#endif

            _lastUpdateStep = $"buttons.{diagnosticName}.clear-background";
            ClearButtonBG(created);
            _lastUpdateStep = $"buttons.{diagnosticName}.icon";
            icon = CreateIconChild(created, iconResource);

            _lastUpdateStep = $"buttons.{diagnosticName}.component";
            button = created.GetComponent<PassiveButton>();
            if (button == null)
                throw new InvalidOperationException($"HUD MapButton clone has no PassiveButton while creating {diagnosticName}");

            _lastUpdateStep = $"buttons.{diagnosticName}.events";
            button.OnClick = new ButtonClickedEvent();
            button.OnClick.AddListener(onClick);
            button.OnMouseOver = new UnityEvent();
            if (onMouseOver != null)
                button.OnMouseOver.AddListener(onMouseOver);
            button.OnMouseOut = new UnityEvent();
            if (hideTooltipOnMouseOut)
                button.OnMouseOut.AddListener((Action)HideTooltips);

            _lastUpdateStep = $"buttons.{diagnosticName}.sorting";
#if ANDROID
            plate = CreateAndroidTouchSurface(created, button);
#endif
            renderers = null;
            KeepButtonOnTop(created, ref renderers);
            return created;
        }
        catch
        {
            // Publish the static object/button references only after this helper returns. If the
            // source hierarchy is transiently invalid, remove the incomplete clone and retry next
            // frame instead of permanently keeping a button without icons or click handlers.
            if (created != null)
            {
                try { Object.Destroy(created); }
                catch { }
            }
            throw;
        }
    }
    private static void EnsureTooltips(HudManager hud)
    {
        var root = ResolveHudRoot(hud);
        if (_micTooltip == null)
        {
            _micTooltip = CreateTooltipObject(root, out _micTooltipTmp);
            _micTooltipRenderers = null;
            _micTooltipTmps = null;
        }
        if (_spkTooltip == null)
        {
            _spkTooltip = CreateTooltipObject(root, out _spkTooltipTmp);
            _spkTooltipRenderers = null;
            _spkTooltipTmps = null;
        }
        KeepTooltipOnTop(_micTooltip, ref _micTooltipRenderers, ref _micTooltipTmps);
        KeepTooltipOnTop(_spkTooltip, ref _spkTooltipRenderers, ref _spkTooltipTmps);
    }

    private static void EnsureHudParent(HudManager hud)
    {
        var root = ResolveHudRoot(hud);
        ReparentToRoot(_micButtonObj, root);
        ReparentToRoot(_spkButtonObj, root);
#if ANDROID
        ReparentToRoot(_radioTouchButtonObj, root);
#endif
        ReparentToRoot(_micTooltip, root);
        ReparentToRoot(_spkTooltip, root);
    }

    private static Transform ResolveHudRoot(HudManager hud)
    {
        var meeting = MeetingHud.Instance;
        if (meeting != null)
        {
            var meetingParent = meeting.transform.parent;
            if (meetingParent != null && meetingParent.gameObject.activeInHierarchy)
                return meetingParent;
            return meeting.transform;
        }

        return hud.transform.parent != null ? hud.transform.parent : hud.transform;
    }

    private static void ReparentToRoot(GameObject? obj, Transform root)
    {
        if (obj == null || obj.transform.parent == root) return;
        obj.transform.SetParent(root, false);
    }

    private static void HideVoiceControlsHud()
    {
        _quickActions?.Hide();
        if (_micButtonObj != null) _micButtonObj.SetActive(false);
        if (_spkButtonObj != null) _spkButtonObj.SetActive(false);
#if ANDROID
        if (_radioTouchButtonObj != null) _radioTouchButtonObj.SetActive(false);
        ReleaseAndroidTouchInput();
#endif
        HideTooltips();
        if (_compactStatusObj != null && _compactStatusObj.activeSelf)
            _compactStatusObj.SetActive(false);
    }

    private static void UpdateHudButtonsVisibility()
    {
        if (!_voiceControlsHudEnabled)
        {
            HideVoiceControlsHud();
            return;
        }

#if ANDROID
        if (_micButtonObj == null || _spkButtonObj == null)
        {
            HideVoiceControlsHud();
            return;
        }
#endif
        bool showSpeaker = VoiceMembership.MediaEnabled && !_compactMode;
        bool showMic = showSpeaker;
#if ANDROID
        showMic |= VoiceMembership.MediaEnabled && IsPushToTalkMode();
        UpdateAndroidRadioTouchButtonVisibility();
#endif
        if (!VoiceMembership.MediaEnabled && (_sharedMicTooltipOwner != SharedMicTooltipOwner.None ||
            (_spkTooltip != null && _spkTooltip.activeSelf))) HideTooltips();
        if (_micButtonObj != null && _micButtonObj.activeSelf != showMic) _micButtonObj.SetActive(showMic);
        if (_spkButtonObj != null && _spkButtonObj.activeSelf != showSpeaker) _spkButtonObj.SetActive(showSpeaker);
        PositionButtons();
        if (showMic) KeepButtonOnTop(_micButtonObj, ref _micButtonSrs);
        if (showSpeaker) KeepButtonOnTop(_spkButtonObj, ref _spkButtonSrs);
#if ANDROID
        KeepButtonOnTop(_radioTouchButtonObj, ref _radioTouchButtonSrs);
#endif
    }



    private static void RefreshButtonVisuals()
    {
        if (!VoiceMembership.MediaEnabled) return;
#if ANDROID
        bool talking = false;
#endif
        // ── Mic button ────────────────────────────────────────────────────────
        if (_micButtonObj != null)
        {
            var sr = ResolveIconSr(_micButtonObj, ref _micIconSr);

            if (TryGetLocalTransmitBlockReason(out _))
            {
                if (sr != null) { sr.sprite = Sprites.MicOff; sr.color = new Color(1f, 0.65f, 0.15f); }
            }
            else if (_speakerMuted || IsManualMuteActive())
            {
                if (sr != null)
                {
                    sr.sprite = Sprites.MicOff;
                    sr.color = MutedMicColor(IsManualMuteActive());
                }
            }
            else if (IsInTeamRadioMode())
            {
                if (sr != null) { sr.sprite = Sprites.MicOn; sr.color = new Color(1f, 0.55f, 0.1f); }
            }
            else if (IsPushToTalkMode())
            {
#if ANDROID
                talking = _pushToTalkHeld;
#endif
                if (sr != null) { sr.sprite = _pushToTalkHeld ? Sprites.MicOn : Sprites.MicOff; sr.color = _pushToTalkHeld ? Color.white : new Color(0.13f, 0.83f, 0.93f); }
            }
            else
            {
                if (sr != null) { sr.sprite = Sprites.MicOn; sr.color = Color.white; }
            }
        }
        if (_spkButtonObj != null)
        {
            var sr = ResolveIconSr(_spkButtonObj, ref _spkIconSr);

            if (_speakerMuted)
            {
                if (sr != null) { sr.sprite = Sprites.SpkOff; sr.color = new Color(1f, 0.4f, 0.4f); }
            }
            else
            {
                if (sr != null) { sr.sprite = Sprites.SpkOn; sr.color = Color.white; }
            }
        }
#if ANDROID
        RefreshAndroidControlFeedback(talking);
#else
        if (!_compactMode && !_speakerMuted)
        {
            if (_spkIconSr != null) _spkIconSr.color = new Color(1f, 1f, 1f, _buttonOpacity);
            if (_micIconSr != null && !_pushToTalkHeld && !_teamRadioHeld && !IsManualMuteActive())
            {
                var color = _micIconSr.color;
                color.a = _buttonOpacity;
                _micIconSr.color = color;
            }
        }
        if (_tooltipRevision != _audioPolicyRevision)
        {
            _tooltipRevision = _audioPolicyRevision;
            if (_sharedMicTooltipOwner == SharedMicTooltipOwner.Microphone) ShowMicTooltip();
            else if (_spkTooltip != null && _spkTooltip.activeSelf) ShowSpeakerTooltip();
        }
#endif
    }
    internal static void ApplyMicState()
    {
        ApplyAudioPolicy(VoiceChatRoom.Current?.CurrentSnapshot);
    }

    /// <summary>
    /// Applies transmit policy without requiring any HUD object. A valid live PlayerControl remains
    /// the most authoritative source. During scene reconstruction, the room snapshot (or its last
    /// trusted local entry) preserves role/death state while the freshly-resolved phase is applied.
    /// If neither exists in Tasks/Meeting/Exile, fail closed until identity is trustworthy again.
    /// This only mutes capture; speaker playback and peer signaling remain available for listen-only
    /// users, including clients with no microphone or denied microphone permission.
    /// </summary>
    internal static void ApplyAudioPolicy(VoiceGameStateSnapshot? snapshot)
    {
        if (!VoiceMembership.MediaEnabled) return;
        int frame = Time.frameCount;
        int revision = _audioPolicyRevision;
        if (_lastAudioPolicyFrame == frame
            && _lastAudioPolicyRevision == revision
            && ReferenceEquals(_lastAudioPolicySnapshot, snapshot))
            return;

        _lastAudioPolicyFrame = frame;
        _lastAudioPolicyRevision = revision;
        _lastAudioPolicySnapshot = snapshot;
        try
        {
            ApplyAudioPolicyCore(snapshot);
        }
        catch (Exception ex)
        {
            // A mod callback or a Unity object invalidated mid-read must not abort the room update.
            // Fail closed only for gameplay role/policy phases; speaker playback remains untouched.
            var phase = snapshot?.Phase ?? VoiceGamePhase.Unknown;
            var pushToTalkMode = false;
            var pushToTalkMuted = false;
            try
            {
                pushToTalkMode = VoiceSettings.Instance?.MicMode.Value == VoiceMicMode.PushToTalk;
                pushToTalkMuted = pushToTalkMode && !_pushToTalkHeld;
            }
            catch { }
            VoiceChatRoom.Current?.SetMicrophonePolicy(
                CombineTransmitMute(
                    _speakerMuted,
                    _micMuted,
                    _pushToMuteHeld,
                    pushToTalkMuted,
                    ShouldFailClosedWithoutLocalIdentity(phase),
                    policyMuted: false),
#if STARLIGHT
                keepCaptureWarm: false);
#else
                keepCaptureWarm: pushToTalkMode);
#endif
            if (DateTime.UtcNow >= _nextAudioPolicyErrorLogUtc)
            {
                _nextAudioPolicyErrorLogUtc = DateTime.UtcNow.AddSeconds(2);
                try
                {
                    VoiceDiagnostics.Log(
                        "voice.audio-policy.error",
                        $"phase={phase} errorType={ex.GetType().Name} action={(ShouldFailClosedWithoutLocalIdentity(phase) ? "mute-capture" : "preserve-manual-policy")}");
                }
                catch { }
            }
        }
    }

    private static void ApplyAudioPolicyCore(VoiceGameStateSnapshot? snapshot)
    {
        var settings = VoiceSettings.Instance;
        bool radioTransmit = IsInTeamRadioMode();
        bool pushToTalkMode = settings?.MicMode.Value == VoiceMicMode.PushToTalk;
        if (pushToTalkMode && _micMuted) _micMuted = false;
        bool pushToTalkMuted = pushToTalkMode && !_pushToTalkHeld && !radioTransmit;
        var resolvedPhase = VoiceSceneState.ResolvePhase();
        var phase = resolvedPhase == VoiceGamePhase.Unknown && snapshot != null
            ? snapshot.Phase
            : resolvedPhase;

        bool liveLocalReady = false;
        bool roleMuted;
        bool localDead;
        bool localImpostorTeam;
        bool localSpectator;
        PlayerControl? liveLocal = null;
        try
        {
            liveLocal = PlayerControl.LocalPlayer;
            liveLocalReady = liveLocal != null && liveLocal.Data != null;
        }
        catch { liveLocalReady = false; }

        if (liveLocalReady)
        {
            roleMuted = VoiceRoleMuteState.TryGetLocalVoiceBlockReason(
                phase, out _, out localDead, out localSpectator);
            var localData = liveLocal!.Data!;
            localImpostorTeam = localData.Role?.IsImpostor == true;
            if (snapshot != null
                && snapshot.LiveLocalPlayerResolved
                && snapshot.TryGetLocalPlayer(out var currentLocal)
                && currentLocal.IsLocal
                && currentLocal.PlayerId == liveLocal!.PlayerId)
                _lastTrustedLocalAudioState = currentLocal;
        }
        else
        {
            VoicePlayerSnapshot? trusted = null;
            if (snapshot != null
                && (snapshot.LiveLocalPlayerResolved || snapshot.RoutingRosterRetained)
                && snapshot.TryGetLocalPlayer(out var snapshotLocal)
                && snapshotLocal.IsLocal
                && !snapshotLocal.Disconnected)
            {
                trusted = snapshotLocal;
                _lastTrustedLocalAudioState = snapshotLocal;
            }
            else if (_lastTrustedLocalAudioState.HasValue)
            {
                trusted = _lastTrustedLocalAudioState.Value;
            }

            if (trusted.HasValue)
            {
                var local = trusted.Value;
                roleMuted = IsSnapshotRoleVoiceBlocked(local, phase);
                localDead = local.IsDead;
                localImpostorTeam = local.IsImpostorTeam;
                localSpectator = local.IsSpectator;
            }
            else
            {
                // An unresolved gameplay identity must not accidentally clear a role or host-policy
                // mute. Lobby/Intro/EndGame are global voice phases and have no such restriction.
                roleMuted = ShouldFailClosedWithoutLocalIdentity(phase);
                localDead = false;
                localImpostorTeam = false;
                localSpectator = false;
            }
        }

        bool policyMuted = IsLocalRoomPolicyVoiceBlocked(phase, localDead, localImpostorTeam, localSpectator, out _);
        bool keepCaptureWarm = pushToTalkMode;
#if STARLIGHT
        keepCaptureWarm &= !_speakerMuted && !_micMuted && !_pushToMuteHeld && !roleMuted && !policyMuted;
#endif
        VoiceChatRoom.Current?.SetMicrophonePolicy(
            CombineTransmitMute(
                _speakerMuted,
                _micMuted,
                _pushToMuteHeld,
                pushToTalkMuted,
                roleMuted,
                policyMuted),
            keepCaptureWarm);
    }

    private static bool IsSnapshotRoleVoiceBlocked(VoicePlayerSnapshot local, VoiceGamePhase phase)
    {
        if (VoiceModRegistry.TryGetGlobalGate(VoiceModBridge.ToApiPhase(phase), out _))
            return true;
        if (VoiceSceneState.IsMeetingVoicePhase(phase))
            return VoiceRoleMuteState.IsMeetingVoiceBlocked(local, phase);
        if (VoiceSceneState.IsTaskVoicePhase(phase))
            return VoiceRoleMuteState.IsTaskVoiceBlocked(local);
        return false;
    }

    internal static bool ShouldFailClosedWithoutLocalIdentity(VoiceGamePhase phase)
        => VoiceSceneState.IsMeetingVoicePhase(phase) || VoiceSceneState.IsTaskVoicePhase(phase);

    internal static bool CombineTransmitMute(
        bool speakerMuted,
        bool manualMuted,
        bool pushToMuteMuted,
        bool pushToTalkMuted,
        bool roleMuted,
        bool policyMuted)
        => speakerMuted || manualMuted || pushToMuteMuted || pushToTalkMuted || roleMuted || policyMuted;

    internal static void ResetAudioPolicyCache()
    {
        _lastTrustedLocalAudioState = null;
        InvalidateAudioPolicyCache();
    }

    internal static void InvalidateAudioPolicyCache()
    {
        unchecked { _audioPolicyRevision++; }
        _lastAudioPolicyFrame = -1;
        _lastAudioPolicySnapshot = null;
    }

    internal static void ApplySpeakerState()
    {
        var tab = VoiceSettings.Instance;
        VoiceChatRoom.Current?.SetMasterVolume(tab?.MasterVolume.Value ?? 1f);
    }

    internal static float GetEffectiveMasterVolume(float masterVolume)
        => _speakerMuted ? 0f : masterVolume;

    internal static void TrySyncHostRoomSettings() { }

    internal static bool IsPushToTalkMode()
        => VoiceSettings.Instance?.MicMode.Value == VoiceMicMode.PushToTalk;

    internal static void ToggleMicMode()
    {
        if (!VoiceMembership.MediaEnabled) return;
        var settings = VoiceSettings.Instance;
        if (settings == null) return;
        var next = settings.MicMode.Value == VoiceMicMode.PushToTalk ? VoiceMicMode.OpenMic : VoiceMicMode.PushToTalk;
        settings.MicMode.Value = next;
        InvalidateAudioPolicyCache();
        ApplyMicState();
        RefreshButtonVisuals();
        ShowCompactStatus(next == VoiceMicMode.PushToTalk ? "Push To Talk" : "Open Mic");
    }

    internal static Color MutedMicColor(bool manual)
        => manual ? new Color(1f, 0.4f, 0.4f) : new Color(0.72f, 0.74f, 0.77f);

    private static bool IsManualMuteActive()
        => _pushToMuteHeld || (_micMuted && !IsPushToTalkMode());

    internal static void ToggleMutePublic()
    {
        if (!VoiceMembership.MediaEnabled) return;
        if (IsPushToTalkMode()) { SetMuted(false); return; }
        SetMuted(!_micMuted);
    }

    internal static bool KeepMicClosedOnReset(VoiceMicMode previousMode, bool manuallyMuted)
        => manuallyMuted || previousMode == VoiceMicMode.PushToTalk;

    internal static void ApplyResetMicMode(VoiceMicMode previousMode)
        => SetMuted(KeepMicClosedOnReset(previousMode, _micMuted));

    internal static void SetMuted(bool muted)
    {
        _micMuted = muted && !IsPushToTalkMode();
        InvalidateAudioPolicyCache();
        ApplyMicState();
        if (_micMuted) MeetingSpeakingIndicatorPatch.ClearLocalIndicator();
        RefreshButtonVisuals();
    }

    internal static void UpdatePushToMuteHeld(bool held)
    {
        held &= VoiceMembership.MediaEnabled;
        if (_pushToMuteHeld == held) return;
        _pushToMuteHeld = held;
        InvalidateAudioPolicyCache();
        ApplyMicState();
        if (held) MeetingSpeakingIndicatorPatch.ClearLocalIndicator();
        RefreshButtonVisuals();
    }

    internal static void UpdateTeamRadioHold(bool held, bool justPressed, bool justReleased)
    {
        _keyboardTeamRadioHeld = held;
#if ANDROID
        held = _keyboardTeamRadioHeld || _touchTeamRadioHeld;
#endif
        ApplyTeamRadioHold(held);
    }

    private static void ApplyTeamRadioHold(bool held)
    {
        var state = NormalizeTeamRadioState();
        if (!state.IsActive)
        {
            if (_teamRadioHeld)
            {
                _teamRadioHeld = false;
                InvalidateAudioPolicyCache();
                ApplyMicState();
                RefreshButtonVisuals();
            }
            return;
        }

        bool prev = _teamRadioHeld;
        _teamRadioHeld = held;
        if (prev != _teamRadioHeld)
        {
            InvalidateAudioPolicyCache();
            ApplyMicState();
            RefreshButtonVisuals();
        }
    }

    internal static void UpdateImpostorRadioHold(bool held, bool justPressed, bool justReleased)
        => UpdateTeamRadioHold(held, justPressed, justReleased);

    internal static bool IsInTeamRadioMode()
        => _teamRadioHeld
        && VoiceMembership.MediaEnabled
        && NormalizeTeamRadioState().IsActive
        && !_speakerMuted
        && !IsManualMuteActive()
        && !TryGetLocalTransmitBlockReason(out _, allowGhostListening: false)
#if ANDROID
        && AndroidTeamRadioPhaseSupportsPrivateRouting()
#endif
        && !TeamRadioBlockedByMeetingPolicy();

    private static bool TeamRadioBlockedByMeetingPolicy()
    {
        var phase = VoiceSceneState.ResolvePhase();
        var settings = VoiceRoomSettingsState.Current;
        if (settings.TeamRadioInMeetings || !VoiceImpostorPolicy.MeetingRadioEnabled(settings, phase))
            return TeamRadioBlockedByMeetingPolicy(
                settings, phase, VoiceTeamRadioChannel.None, false, false, false);
        var local = PlayerControl.LocalPlayer;
        VoiceRoleMuteState.GetVoiceLifeState(local, phase, out bool voiceDead, out bool voiceSpectator);
        return TeamRadioBlockedByMeetingPolicy(
            settings, phase, NormalizeTeamRadioState().Channel,
            local?.Data?.Role?.IsImpostor == true, voiceDead, voiceSpectator);
    }

    internal static bool TeamRadioBlockedByMeetingPolicy(
        VoiceRoomSettingsSnapshot settings,
        VoiceGamePhase phase,
        VoiceTeamRadioChannel selectedChannel,
        bool actualImpostor,
        bool voiceDead,
        bool voiceSpectator)
    {
        if (!VoiceSceneState.IsTaskVoicePhase(phase) && !VoiceSceneState.IsMeetingVoicePhase(phase))
            return true;
        if (!settings.TeamRadioInMeetings && VoiceSceneState.IsMeetingVoicePhase(phase))
            return !VoiceImpostorPolicy.MeetingRadioEnabled(settings, phase)
                   || !VoiceRoleMuteState.CanUseTeamRadioChannel(
                       settings, phase, actualImpostor, voiceDead, voiceSpectator, selectedChannel);
        if (settings.TeamRadioInMeetings && !settings.TeamRadioInTasks && VoiceSceneState.IsTaskVoicePhase(phase))
            return true;
        return false;
    }

    internal static bool IsInImpostorRadioMode()
        => IsInTeamRadioMode();

    internal static VoiceRadioState ActiveTeamRadioState()
        => IsInTeamRadioMode() ? NormalizeTeamRadioState() : VoiceRadioState.None;

    internal static VoiceTeamRadioChannel ActiveTeamRadioChannel()
        => ActiveTeamRadioState().Channel;

    internal static VoiceTeamRadioChannel GetSelectedTeamRadioChannel()
        => NormalizeTeamRadioState().Channel;

    internal static void CycleTeamRadioChannel()
    {
        if (!VoiceMembership.MediaEnabled) return;
        var current = NormalizeTeamRadioState();
        var choices = BuildTeamRadioChoices();
        var next = VoiceRadioState.None;
        if (choices.Count > 0)
        {
            var currentIndex = choices.IndexOf(current);
            next = choices[(currentIndex + 1 + choices.Count) % choices.Count];
        }
        if (next == current)
        {
#if ANDROID
            ShowCompactStatus(AndroidTeamRadioChannelStatus(next));
#endif
            return;
        }

        SetSelectedTeamRadioState(next);
        InvalidateAudioPolicyCache();
        ApplyMicState();
        RefreshButtonVisuals();
#if ANDROID
        ShowCompactStatus(AndroidTeamRadioChannelStatus(next));
        var tooltipOwner = ResolveSharedMicTooltipRefreshOwner(
            _micTooltip != null && _micTooltip.activeSelf,
            _sharedMicTooltipOwner);
        if (tooltipOwner == SharedMicTooltipOwner.Radio)
            ShowRadioTooltip();
        else if (tooltipOwner == SharedMicTooltipOwner.Microphone)
            ShowMicTooltip();
#endif
    }

    internal static SharedMicTooltipOwner ResolveSharedMicTooltipRefreshOwner(
        bool tooltipActive,
        SharedMicTooltipOwner owner)
        => tooltipActive ? owner : SharedMicTooltipOwner.None;

    private static VoiceTeamRadioChannel NormalizeTeamRadioChannel()
        => NormalizeTeamRadioState().Channel;

    private static VoiceRadioState NormalizeTeamRadioState()
    {
        var settings = VoiceRoomSettingsState.Current;
        var phase = VoiceSceneState.ResolvePhase();
        if (_teamRadioChannel == VoiceTeamRadioChannel.External
            && (settings.TeamRadioInMeetings
                || !VoiceImpostorPolicy.MeetingRadioEnabled(settings, phase)
                || !VoiceRoleMuteState.CanUseTeamRadioChannel(
                    PlayerControl.LocalPlayer, VoiceTeamRadioChannel.Impostors))
            && TryFindLocalManagedRadio(_managedTeamRadioKey, out _))
            return VoiceRadioState.Managed(_managedTeamRadioKey);
        if (VoiceRoleMuteState.CanUseTeamRadioChannel(PlayerControl.LocalPlayer, _teamRadioChannel))
            return VoiceRadioState.BuiltIn(_teamRadioChannel);

        var firstBuiltIn = VoiceRoleMuteState.GetFirstTeamRadioChannel(PlayerControl.LocalPlayer);
        if (firstBuiltIn != VoiceTeamRadioChannel.None)
        {
            SetSelectedTeamRadioState(VoiceRadioState.BuiltIn(firstBuiltIn));
            return VoiceRadioState.BuiltIn(firstBuiltIn);
        }

        if (TryGetLocalManagedRadios(out var managed) && managed.Length > 0)
        {
            var firstManaged = VoiceRadioState.Managed(managed[0].Key);
            SetSelectedTeamRadioState(firstManaged);
            return firstManaged;
        }

        SetSelectedTeamRadioState(VoiceRadioState.None);
        return VoiceRadioState.None;
    }

    private static List<VoiceRadioState> BuildTeamRadioChoices()
    {
        var choices = new List<VoiceRadioState>();
        var local = PlayerControl.LocalPlayer;
        for (var i = 0; i < VoiceTeamRadioChannels.Order.Length; i++)
            if (VoiceRoleMuteState.CanUseTeamRadioChannel(local, VoiceTeamRadioChannels.Order[i]))
                choices.Add(VoiceRadioState.BuiltIn(VoiceTeamRadioChannels.Order[i]));
        if (TryGetLocalManagedRadios(out var managed))
            for (var i = 0; i < managed.Length; i++)
                choices.Add(VoiceRadioState.Managed(managed[i].Key));
        return choices;
    }

    private static void SetSelectedTeamRadioState(VoiceRadioState state)
    {
        state = state.Normalize();
        _teamRadioChannel = state.Channel;
        _managedTeamRadioKey = state.ManagedKey;
    }

    private static bool TryGetLocalManagedRadios(out ExternalVoiceManagedRadioState[] channels)
    {
        channels = Array.Empty<ExternalVoiceManagedRadioState>();
        if (!VoiceRoomSettingsState.Current.TeamRadio) return false;
        if (VoiceRoleMuteState.IsVoiceDead(PlayerControl.LocalPlayer) ||
            VoiceImpostorPolicy.SpecialChatEnabled(VoiceRoomSettingsState.Current, VoiceSceneState.ResolvePhase()))
            return false;
        var snapshot = VoiceChatRoom.Current?.CurrentSnapshot;
        if (snapshot == null || !snapshot.TryGetLocalPlayer(out var local)) return false;
        channels = local.External.ManagedRadioChannels ?? Array.Empty<ExternalVoiceManagedRadioState>();
        return channels.Length > 0;
    }

    private static bool TryFindLocalManagedRadio(
        string key,
        out ExternalVoiceManagedRadioState channel)
    {
        channel = default;
        if (!TryGetLocalManagedRadios(out var channels)) return false;
        for (var i = 0; i < channels.Length; i++)
        {
            if (!string.Equals(channels[i].Key, key, StringComparison.Ordinal)) continue;
            channel = channels[i];
            return true;
        }
        return false;
    }

    internal static string TeamRadioDisplayName(VoiceRadioState state)
        => state.Channel == VoiceTeamRadioChannel.External
           && TryFindLocalManagedRadio(state.ManagedKey, out var managed)
            ? managed.Label
            : VoiceTeamRadioChannels.DisplayName(state.Channel);

    internal static string TeamRadioBadge(VoiceRadioState state)
        => state.Channel == VoiceTeamRadioChannel.External
           && TryFindLocalManagedRadio(state.ManagedKey, out var managed)
            ? managed.Badge
            : VoiceTeamRadioChannels.Normalize(state.Channel) switch
            {
                VoiceTeamRadioChannel.Impostors => "I",
                _ => "R",
            };

    internal static void UpdatePushToTalkHeld(bool held)
    {
        held &= VoiceMembership.MediaEnabled;
        _keyboardPushToTalkHeld = held;
#if ANDROID
        held = _keyboardPushToTalkHeld || _touchPushToTalkHeld;
#endif
        ApplyPushToTalkHeld(held);
    }

    private static void ApplyPushToTalkHeld(bool held)
    {
        if (_pushToTalkHeld == held) return;
        _pushToTalkHeld = held;
        InvalidateAudioPolicyCache();
        ApplyMicState();
        RefreshButtonVisuals();
    }

    internal static void ToggleSpeakerPublic()
    {
        if (VoiceMembership.MediaEnabled) SetSpeakerMuted(!_speakerMuted);
    }


    internal static void SetSpeakerMuted(bool muted)
    {
        _speakerMuted = muted;
        InvalidateAudioPolicyCache();
        ApplyMicState();
        ApplySpeakerState();
        if (_speakerMuted) MeetingSpeakingIndicatorPatch.ClearLocalIndicator();
        RefreshButtonVisuals();
    }

    public static void ApplyOverlayScale(float scale)
    {
        _overlayScale = Mathf.Clamp(scale, 0.75f, 3.0f);
#if !ANDROID
        if (_micButtonObj != null)
            _micButtonObj.transform.localScale = Vector3.one * (_overlayScale * ButtonScale);
        if (_spkButtonObj != null)
            _spkButtonObj.transform.localScale = Vector3.one * (_overlayScale * ButtonScale);
#endif
        PositionButtons();
    }
    private static void DestroyButtons()
    {
        if (_quickActions != null)
        {
            _quickActions.Hide();
            if (_quickActions.Root != null) Object.Destroy(_quickActions.Root.gameObject);
            _quickActions = null;
        }
        _buttonLayout = default;
#if ANDROID
        DestroyAndroidTouchControls();
#endif
        BestEffortDestroy(ref _micButtonObj);
        BestEffortDestroy(ref _spkButtonObj);
        _micButton = null;
        _spkButton = null;
        _micIconSr = null;
        _spkIconSr = null;
        _micButtonSrs = null;
        _spkButtonSrs = null;
    }

    private static void DestroyTooltips()
    {
        BestEffortDestroy(ref _micTooltip);
        BestEffortDestroy(ref _spkTooltip);
        _sharedMicTooltipOwner = SharedMicTooltipOwner.None;
        _micTooltipTmp = null; _spkTooltipTmp = null;
#if !ANDROID
        _hoverBounds = default;
#endif
        // Drop the cached child-component arrays so a re-created tooltip re-caches fresh references.
        _micTooltipRenderers = null; _spkTooltipRenderers = null;
        _micTooltipTmps = null; _spkTooltipTmps = null;
    }

    private static void DestroyCompactStatus()
    {
        BestEffortDestroy(ref _compactStatusObj);
        _compactStatusTmp = null;
        _compactStatusRenderers = null;
        _compactStatusTmps = null;
    }

    private static void BestEffortDestroy(ref GameObject? obj)
    {
        var current = obj;
        obj = null;
        if (current == null) return;
        try { Object.Destroy(current); }
        catch { /* stale IL2CPP wrapper; clearing our reference is the recovery */ }
    }

    // Transient on-screen banner shown on the VC overlay layer (same surface as the mic/speaker
    // icons), so it stays visible above the meeting HUD. Lazily created in the per-frame UpdateHud
    // path, mirroring EnsureHudButtons/EnsureTooltips.
    private static void UpdateToast(HudManager hud)
    {
        bool active = !string.IsNullOrEmpty(_toastMessage) && Time.time < _toastExpiry;
        if (!active)
        {
            if (_toastObj != null && _toastObj.activeSelf) _toastObj.SetActive(false);
            return;
        }

        var root = ResolveHudRoot(hud);
        if (_toastObj == null)
            _toastObj = CreateToastObject(root, out _toastTmp);
        ReparentToRoot(_toastObj, root);

        if (_toastTmp != null && _toastTmp.text != _toastMessage)
            _toastTmp.text = _toastMessage;

        PositionToast();
        KeepTooltipOnTop(_toastObj, ref _toastRenderers, ref _toastTmps);
        if (!_toastObj.activeSelf) _toastObj.SetActive(true);
    }

    private static void PositionToast()
    {
        if (_toastObj == null) return;
        var cam = MainCamera();
        if (cam == null) return;

        VoiceHudRect safe = NormalizedSafeViewportRect(cam);
        VoiceHudPoint anchor = SafeViewportAnchor(safe, 0.5f, ToastViewportY);
        var world = cam.ViewportToWorldPoint(
            new Vector3(anchor.X, anchor.Y, ButtonViewportDepth));
        _toastObj.transform.position = new Vector3(world.x, world.y, world.z - 1f);
        ShiftTextIntoSafeViewport(cam, _toastObj, _toastTmp, safe, 0f, 0f);
    }

    private static GameObject CreateToastObject(Transform root, out TextMeshPro tmp)
    {
        var go = new GameObject("VC_Toast");
        go.transform.SetParent(root, false);
        go.transform.localPosition = new Vector3(0f, 0f, -80f);

        var textGo = new GameObject("Text");
        textGo.transform.SetParent(go.transform, false);
        textGo.transform.localPosition = Vector3.zero;
        tmp = textGo.AddComponent<TextMeshPro>();
        tmp.fontSize = 2.2f;
        tmp.fontStyle = FontStyles.Bold;
        tmp.color = new Color(1f, 0.85f, 0.4f);
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.enableWordWrapping = false;
        tmp.sortingLayerID = SortingLayer.NameToID(VCSorting.Layer);
        tmp.sortingOrder = TooltipSortOrder;
        tmp.rectTransform.sizeDelta = new Vector2(10f, 1.6f);
        go.SetActive(false);
        return go;
    }

    private static void DestroyToast()
    {
        if (_toastObj != null) { Object.Destroy(_toastObj); _toastObj = null; }
        _toastTmp = null;
        _toastRenderers = null;
        _toastTmps = null;
    }

    private static void UpdateCompactStatus(HudManager hud)
    {
        if (!_voiceControlsHudEnabled)
        {
            if (_compactStatusObj != null && _compactStatusObj.activeSelf)
                _compactStatusObj.SetActive(false);
            return;
        }

        string transient = Time.unscaledTime < _compactStatusExpiry ? _compactStatusMessage : string.Empty;
        if (transient.Length == 0 && _compactStatusMessage.Length != 0)
            _compactStatusMessage = "";
#if ANDROID
        if (_androidHoldStatus.Length != 0) transient = _androidHoldStatus;
#endif

        bool mediaEnabled = VoiceMembership.MediaEnabled;
        string warning;
        if (mediaEnabled)
        {
            warning = VoiceHudWarnings.BuildWarning();
            if (warning.Length == 0)
                warning = GhostListeningMicrophoneStatus();
        }
        else
        {
            transient = string.Empty;
            warning = "Voice paused\nWaiting for a host with Perfect Comms";
        }
        bool showManualState = mediaEnabled && (VoiceSettings.Instance?.ShowMuteDeafenStatusAlerts.Value ?? true);
        bool microphoneMuted = mediaEnabled && IsManualMuteActive();
        if (!string.Equals(transient, _lastCompactTransient, StringComparison.Ordinal)
            || !string.Equals(warning, _lastCompactWarning, StringComparison.Ordinal)
            || microphoneMuted != _lastCompactMicMuted
            || _speakerMuted != _lastCompactDeafened
            || showManualState != _lastCompactStateEnabled)
        {
            _lastCompactTransient = transient;
            _lastCompactWarning = warning;
            _lastCompactMicMuted = microphoneMuted;
            _lastCompactDeafened = _speakerMuted;
            _lastCompactStateEnabled = showManualState;
            _lastCompactRendered = VoiceCompactStatusPolicy.Compose(
                transient,
                warning,
                microphoneMuted,
                _speakerMuted,
                showManualState);
        }
        string rendered = _lastCompactRendered;

        if (rendered.Length == 0)
        {
            if (_compactStatusObj != null && _compactStatusObj.activeSelf)
                _compactStatusObj.SetActive(false);
            return;
        }

        var root = ResolveHudRoot(hud);
        if (_compactStatusObj == null)
            _compactStatusObj = CreateCompactStatusObject(root, out _compactStatusTmp);
        ReparentToRoot(_compactStatusObj, root);

        if (_compactStatusTmp != null && _compactStatusTmp.text != rendered)
            _compactStatusTmp.text = rendered;

        // TMP does not publish reliable rendered bounds for an inactive object. Activate before
        // forcing the mesh so PositionCompactStatus can clamp the actual glyph block, including a
        // multi-line grace-period warning, rather than a guessed fixed rectangle.
        if (!_compactStatusObj.activeSelf) _compactStatusObj.SetActive(true);
        PositionCompactStatus();
        KeepTooltipOnTop(_compactStatusObj, ref _compactStatusRenderers, ref _compactStatusTmps);
    }

    private static GameObject CreateCompactStatusObject(Transform root, out TextMeshPro tmp)
    {
        var go = new GameObject("VC_CompactStatus");
        go.transform.SetParent(root, false);
        go.transform.localPosition = new Vector3(0f, 0f, -80f);

        var textGo = new GameObject("Text");
        textGo.transform.SetParent(go.transform, false);
        textGo.transform.localPosition = Vector3.zero;
        tmp = textGo.AddComponent<TextMeshPro>();
#if ANDROID
        tmp.fontSize = 1.6f;
#else
        tmp.fontSize = 1.15f;
#endif
        tmp.fontStyle = FontStyles.Bold;
        tmp.color = Color.white;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.enableWordWrapping = false;
        tmp.richText = true;
        tmp.outlineWidth = 0.22f;
        tmp.outlineColor = new Color32(0, 0, 0, 225);
        tmp.sortingLayerID = SortingLayer.NameToID(VCSorting.Layer);
        tmp.sortingOrder = TooltipSortOrder;
        tmp.rectTransform.sizeDelta = new Vector2(7.5f, 2.2f);
        go.SetActive(false);
        return go;
    }

    private static VoiceHudRect ControlViewportBounds(Camera cam)
    {
        if (!_voiceControlsHudEnabled) return default;
        var group = _buttonLayout.Group;
        var menu = _quickActions?.Popup ?? default;
#if !ANDROID
        if (!_compactMode) menu = _hoverBounds;
#endif
        if (menu.Width > 0f)
        {
            float x = Mathf.Min(group.X, menu.X), y = Mathf.Min(group.Y, menu.Y);
            group = new VoiceHudRect(x, y, Mathf.Max(group.XMax, menu.XMax) - x, Mathf.Max(group.YMax, menu.YMax) - y);
        }
        return ViewportBounds(cam, group);
    }

    private static VoiceHudRect ViewportBounds(Camera cam, VoiceHudRect group)
    {
        var screen = cam.pixelRect;
        if (screen.width <= 0f || screen.height <= 0f) return default;
        return new VoiceHudRect((group.X - screen.x) / screen.width, (group.Y - screen.y) / screen.height,
            group.Width / screen.width, group.Height / screen.height);
    }

    private static void PositionCompactStatus()
    {
        if (_compactStatusObj == null) return;
        var cam = MainCamera();
        if (cam == null) return;

        VoiceHudRect safe = NormalizedSafeViewportRect(cam);
        bool compact = _voiceControlsHudEnabled && _compactMode && _buttonLayout.Launcher.Width > 0f;
        var bounds = compact ? ViewportBounds(cam, _buttonLayout.Group) : ControlViewportBounds(cam);
        if (bounds.Width <= 0f)
        {
            var anchor = SafeViewportAnchor(safe, _btnX, _btnY);
            bounds = new VoiceHudRect(anchor.X, anchor.Y, 0f, 0f);
        }

        float statusMinX;
        float statusMaxX;
        float statusMinY;
        float statusMaxY;
        if (!TryGetCompactStatusViewportBounds(
                cam, out statusMinX, out statusMaxX, out statusMinY, out statusMaxY))
        {
            var center = cam.WorldToViewportPoint(_compactStatusObj.transform.position);
            statusMinX = center.x - CompactStatusFallbackHalfWidthViewport;
            statusMaxX = center.x + CompactStatusFallbackHalfWidthViewport;
            statusMinY = center.y - CompactStatusFallbackHalfHeightViewport;
            statusMaxY = center.y + CompactStatusFallbackHalfHeightViewport;
        }

        var launcher = compact ? ViewportBounds(cam, _buttonLayout.Launcher) : default;
        var popup = compact ? ViewportBounds(cam, _quickActions?.Popup ?? default) : default;
        var position = StatusPosition(safe, bounds, launcher, popup, statusMaxX - statusMinX, statusMaxY - statusMinY);
        var origin = cam.ViewportToWorldPoint(new Vector3(0f, 0f, ButtonViewportDepth));
        var shifted = cam.ViewportToWorldPoint(
            new Vector3(position.X - statusMinX, position.Y - statusMinY, ButtonViewportDepth));
        var delta = shifted - origin;
        delta.z = 0f;
        _compactStatusObj.transform.position += delta;
    }

    internal static VoiceHudPoint StatusPosition(VoiceHudRect safe, VoiceHudRect group, VoiceHudRect launcher,
        VoiceHudRect popup, float width, float height)
    {
        bool compact = launcher.Width > 0f;
        float center = compact ? launcher.CenterX : group.CenterX;
        bool preferAbove = !compact && group.CenterY <= safe.CenterY;
        float paddingX = MathF.Min(CompactStatusViewportPadding, safe.Width * 0.25f);
        float paddingY = MathF.Min(CompactStatusViewportPadding, safe.Height * 0.25f);
        VoiceHudPoint preferred = default;
        for (int side = 0; side < 2; side++)
        {
            bool above = side == 0 ? preferAbove : !preferAbove;
            float y = above ? group.YMax + CompactStatusViewportGap : group.YMin - CompactStatusViewportGap - height;
            var candidate = new VoiceHudRect(center - width * 0.5f, y, width, height);
            var shift = CalculateViewportRectShift(candidate, safe, paddingX, paddingY);
            var placed = new VoiceHudRect(candidate.X + shift.X, y + shift.Y, width, height);
            if (side == 0) preferred = new VoiceHudPoint(placed.X, placed.Y);
            if (!GhostListeningNoticeOverlaps(placed, group, paddingY) &&
                !GhostListeningNoticeOverlaps(placed, popup, paddingY))
                return new VoiceHudPoint(placed.X, placed.Y);
        }
        return TryPlaceGhostListeningNotice(safe, width, height, group, popup, out var free) ? free : preferred;
    }

    private static bool TryGetCompactStatusViewportBounds(
        Camera cam,
        out float minX,
        out float maxX,
        out float minY,
        out float maxY)
        => TryGetTextViewportBounds(
            cam, _compactStatusTmp, out minX, out maxX, out minY, out maxY);

    private static bool TryGetTextViewportBounds(
        Camera cam,
        TextMeshPro? text,
        out float minX,
        out float maxX,
        out float minY,
        out float maxY)
    {
        minX = float.PositiveInfinity;
        maxX = float.NegativeInfinity;
        minY = float.PositiveInfinity;
        maxY = float.NegativeInfinity;
        if (text == null) return false;

        text.ForceMeshUpdate(ignoreActiveState: true, forceTextReparsing: true);
        var bounds = text.textBounds;
        if (bounds.size.x <= 0f || bounds.size.y <= 0f) return false;

        var transform = text.transform;
        IncludeViewportPoint(
            cam.WorldToViewportPoint(transform.TransformPoint(
                new Vector3(bounds.min.x, bounds.min.y, bounds.center.z))),
            ref minX, ref maxX, ref minY, ref maxY);
        IncludeViewportPoint(
            cam.WorldToViewportPoint(transform.TransformPoint(
                new Vector3(bounds.min.x, bounds.max.y, bounds.center.z))),
            ref minX, ref maxX, ref minY, ref maxY);
        IncludeViewportPoint(
            cam.WorldToViewportPoint(transform.TransformPoint(
                new Vector3(bounds.max.x, bounds.min.y, bounds.center.z))),
            ref minX, ref maxX, ref minY, ref maxY);
        IncludeViewportPoint(
            cam.WorldToViewportPoint(transform.TransformPoint(
                new Vector3(bounds.max.x, bounds.max.y, bounds.center.z))),
            ref minX, ref maxX, ref minY, ref maxY);
        return !float.IsInfinity(minX) && !float.IsInfinity(maxX)
            && !float.IsInfinity(minY) && !float.IsInfinity(maxY);
    }

    private static void ShiftTextIntoSafeViewport(
        Camera cam,
        GameObject root,
        TextMeshPro? text,
        VoiceHudRect safe,
        float paddingX,
        float paddingY)
    {
        if (!TryGetTextViewportBounds(
                cam, text, out float minX, out float maxX, out float minY, out float maxY))
            return;

        VoiceHudPoint shift = CalculateViewportRectShift(
            new VoiceHudRect(minX, minY, maxX - minX, maxY - minY),
            safe,
            paddingX,
            paddingY);
        if (Mathf.Approximately(shift.X, 0f) && Mathf.Approximately(shift.Y, 0f))
            return;

        float depth = cam.WorldToViewportPoint(root.transform.position).z;
        var origin = cam.ViewportToWorldPoint(new Vector3(0f, 0f, depth));
        var shifted = cam.ViewportToWorldPoint(new Vector3(shift.X, shift.Y, depth));
        var delta = shifted - origin;
        delta.z = 0f;
        root.transform.position += delta;
    }

    private static GameObject CreateTooltipObject(Transform root, out TextMeshPro tmp)
    {
        var go = new GameObject("VC_Tooltip");
        go.transform.SetParent(root, false);
        go.transform.localPosition = new Vector3(0f, 0f, -80f);

        var textGo = new GameObject("Text");
        textGo.transform.SetParent(go.transform, false);
        textGo.transform.localPosition = new Vector3(0f, 0f, -80f);
        tmp = textGo.AddComponent<TextMeshPro>();
        tmp.fontSize = 1.5f;
        tmp.color = Color.white;
        tmp.sortingLayerID = SortingLayer.NameToID(VCSorting.Layer);
        tmp.sortingOrder = TooltipSortOrder;
#if ANDROID
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.enableWordWrapping = false;
        tmp.rectTransform.sizeDelta = new Vector2(2.4f, 1.8f);
#else
        tmp.alignment = TextAlignmentOptions.Left;
        tmp.enableWordWrapping = true;
        tmp.overflowMode = TextOverflowModes.Ellipsis;
        var panel = go.AddComponent<SpriteRenderer>();
        panel.sprite = VoiceUiKit.Rounded();
        panel.drawMode = SpriteDrawMode.Sliced;
        panel.color = new Color32(25, 25, 26, 232);
        textGo.transform.localScale = Vector3.one * 4f;
#endif
        go.SetActive(false);
        return go;
    }

    private static void ShowMicTooltip()
    {
        if (_micTooltip == null || _micTooltipTmp == null || _micButtonObj == null) return;

        if (_spkTooltip != null) _spkTooltip.SetActive(false);
        _sharedMicTooltipOwner = SharedMicTooltipOwner.Microphone;

        var tab = VoiceSettings.Instance;
        bool pushToTalkMode = tab?.MicMode.Value == VoiceMicMode.PushToTalk;
#if ANDROID
        string status = TryGetLocalTransmitBlockReason(out string transmitBlockReason)
            ? transmitBlockReason
            : _speakerMuted || IsManualMuteActive() ? VoiceCompactStatusPolicy.StateText(IsManualMuteActive(), _speakerMuted)
            : IsInTeamRadioMode() ? $"Team Radio: {TeamRadioDisplayName(NormalizeTeamRadioState())} (held)"
            : GhostListeningMicrophoneStatus() is { Length: > 0 } audienceStatus ? audienceStatus
            : pushToTalkMode ? "Push To Talk"
            : "Active";
        string channel = TeamRadioDisplayName(NormalizeTeamRadioState());
        bool radioVisible = _radioTouchButtonObj?.activeInHierarchy == true;
        _micTooltipTmp.text =
            "<b>Microphone</b>\n" +
            $"Status: {status}\n" +
            (radioVisible ? $"Team Radio Channel: {channel}\n" : string.Empty) +
            $"Volume: {(int)((tab?.MicVolume.Value ?? 1f) * 100f)}%\n" +
            AndroidVoiceUiPolicy.MicrophoneTooltipAction(
                pushToTalkMode,
                radioVisible);
#else
        string title;
        string action;
        if (TryGetLocalTransmitBlockReason(out var reason))
        {
            title = "Mic blocked";
            action = reason;
        }
        else if (_speakerMuted)
        {
            title = IsManualMuteActive() ? "Muted / Deafened" : "Mic paused";
            action = IsManualMuteActive() ? "Undeafening keeps your mic muted" : "Undeafen to use your mic";
        }
        else if (_pushToMuteHeld && !_micMuted)
        {
            title = "Mic muted";
            action = "Release to unmute";
        }
        else if (IsInTeamRadioMode())
        {
            title = "Team radio";
            action = TeamRadioDisplayName(NormalizeTeamRadioState());
        }
        else
        {
            var audience = CurrentGhostMicrophoneAudience();
            if (pushToTalkMode)
            {
                title = _pushToTalkHeld ? "Mic on" : "Push to talk";
                var key = VoiceChatKeybinds.PushToTalk;
                action = key.Value == KeyCode.None ? "No key bound" :
                    _pushToTalkHeld ? "Release to mute" : $"Hold {key.Label} to talk";
            }
            else
            {
                title = _micMuted ? "Mic muted" : "Mic on";
                action = ClickHint(_micMuted ? "Click to unmute" : "Click to mute", VoiceChatKeybinds.ToggleMute);
            }
            if (audience == GhostMicrophoneAudience.GhostsOnly) title = "Mic on: ghosts only";
            if (!_micMuted && CanUseTeamRadioInput() && NormalizeTeamRadioState() is { IsActive: true } radio)
            {
                var hold = VoiceChatKeybinds.TeamRadio;
                var cycle = VoiceChatKeybinds.CycleTeamRadioChannel;
                action += $"\nRadio: {TeamRadioDisplayName(radio)}";
                if (hold.Value != KeyCode.None) action += $"   Hold {hold.Label}";
                if (cycle.Value != KeyCode.None) action += $"   Cycle: {cycle.Label}";
            }
        }
        _micTooltipTmp.text = TooltipText(title, tab?.MicVolume.Value ?? 1f, action);
#endif

        PositionNear(_micTooltip, _micTooltipTmp, _micButtonObj);
        KeepTooltipOnTop(_micTooltip, ref _micTooltipRenderers, ref _micTooltipTmps);
        _micTooltip.SetActive(true);
    }

    private static void ShowSpeakerTooltip()
    {
        if (_spkTooltip == null || _spkTooltipTmp == null || _spkButtonObj == null) return;

        if (_micTooltip != null) _micTooltip.SetActive(false);
        _sharedMicTooltipOwner = SharedMicTooltipOwner.None;

        var tab = VoiceSettings.Instance;
#if ANDROID
        string status = _speakerMuted ? "Deafened" : "Active";
        _spkTooltipTmp.text =
            "<b>Deafen</b>\n" +
            $"Status: {status}\n" +
            $"Volume: {(int)((tab?.MasterVolume.Value ?? 0f) * 100f)}%\n" +
            AndroidVoiceUiPolicy.SpeakerTooltipAction;
#else
        _spkTooltipTmp.text = TooltipText(_speakerMuted ? "Deafened" : "Audio on",
            tab?.MasterVolume.Value ?? 1f,
            ClickHint(_speakerMuted ? "Click to undeafen" : "Mute audio and mic", VoiceChatKeybinds.ToggleSpeaker));
#endif

        PositionNear(_spkTooltip, _spkTooltipTmp, _spkButtonObj);
        KeepTooltipOnTop(_spkTooltip, ref _spkTooltipRenderers, ref _spkTooltipTmps);
        _spkTooltip.SetActive(true);
    }

    private static void HideTooltips()
    {
        if (_micTooltip != null) _micTooltip.SetActive(false);
        if (_spkTooltip != null) _spkTooltip.SetActive(false);
        _sharedMicTooltipOwner = SharedMicTooltipOwner.None;
#if !ANDROID
        _hoverBounds = default;
#endif
    }

#if !ANDROID
    private static string ClickHint(string action, VoiceKeybind key)
        => key.Value == KeyCode.None ? action : $"{action}   [{key.Label}]";

    private static string TooltipText(string title, float volume, string action)
        => $"<b>{title}</b>   <color=#D4D4D2>Vol. {(int)(volume * 100f)}%</color>\n<size=92%><color=#E2E2E0><noparse>{action}</noparse></color></size>";
#endif

    private static void PositionNear(GameObject tooltip, TextMeshPro text, GameObject btn)
    {
        var p = btn.transform.position;
#if ANDROID
        var cam = MainCamera();
        if (cam == null)
        {
            tooltip.transform.position = new Vector3(p.x + TooltipHalfWidth, p.y + TooltipHalfHeight, p.z - 1f);
            return;
        }

        VoiceHudRect safe = NormalizedSafeViewportRect(cam);
        var viewport = cam.WorldToViewportPoint(p);
        float side = viewport.x < safe.CenterX ? 1f : -1f;
        float x = p.x + side * (TooltipHalfWidth + TooltipButtonGap);
        float y = p.y;

        if (viewport.y < safe.YMin + safe.Height * 0.35f)
            y = p.y + TooltipHalfHeight + TooltipButtonGap;
        else if (viewport.y > safe.YMin + safe.Height * 0.65f)
            y = p.y - TooltipHalfHeight - TooltipButtonGap;

        tooltip.transform.position = new Vector3(x, y, p.z - 1f);
        float paddingX = Mathf.Min(TooltipViewportPadding, safe.Width * 0.25f);
        float paddingY = Mathf.Min(TooltipViewportPadding, safe.Height * 0.25f);
        ShiftTextIntoSafeViewport(cam, tooltip, text, safe, paddingX, paddingY);
#else
        var cam = MainCamera();
        if (cam == null || _buttonLayout.Group.Width <= 0f) return;

        var safe = _buttonLayout.Safe;
        float pixelsPerUnit = Mathf.Min(safe.Width, safe.Height) / 7.5f;
        float textScale = text.transform.localScale.x;
        float worldHeight = pixelsPerUnit * 2f * cam.orthographicSize / textScale;
        var parentScale = tooltip.transform.parent.lossyScale;
        tooltip.transform.localScale = new Vector3(
            worldHeight * cam.aspect / (cam.pixelWidth * parentScale.x),
            worldHeight / (cam.pixelHeight * parentScale.y), 1f);
        text.rectTransform.sizeDelta = new Vector2(
            Mathf.Min(3.2f, safe.Width * 0.38f / pixelsPerUnit), safe.Height * 0.75f / pixelsPerUnit);
        tooltip.SetActive(true);
        text.ForceMeshUpdate(ignoreActiveState: true, forceTextReparsing: true);
        var bounds = text.textBounds;
        var size = new Vector2(bounds.size.x + 0.24f, bounds.size.y + 0.16f);
        tooltip.GetComponent<SpriteRenderer>().size = size * textScale;
        text.transform.localPosition = new Vector3(-bounds.center.x * textScale, -bounds.center.y * textScale, -1f);
        var button = btn == _micButtonObj ? _buttonLayout.Mic : _buttonLayout.Speaker;
        _hoverBounds = _buttonLayout.Tooltip(button, size.x * pixelsPerUnit, size.y * pixelsPerUnit);
        var world = cam.ScreenToWorldPoint(new Vector3(_hoverBounds.CenterX, _hoverBounds.CenterY, ButtonViewportDepth));
        tooltip.transform.position = new Vector3(world.x, world.y, p.z - 1f);
#endif
    }

    private static void KeepTooltipOnTop(
        GameObject? tooltip,
        ref Renderer[]? cachedRenderers,
        ref TextMeshPro[]? cachedTmps)
    {
        if (tooltip == null) return;
        tooltip.transform.SetAsLastSibling();
        VCOverlayCamera.EnsureOnTop(tooltip);
        // The tooltip hierarchy is static, so cache the child component arrays once instead of
        // re-allocating them every frame. (Nulled in DestroyTooltips so a re-created tooltip re-caches.)
        cachedTmps ??= tooltip.GetComponentsInChildren<TextMeshPro>(true);
        cachedRenderers ??= tooltip.GetComponentsInChildren<Renderer>(true);
        int layerId = SortingLayer.NameToID(VCSorting.Layer);
        foreach (var tmp in cachedTmps)
        {
            if (tmp == null) continue;
            tmp.sortingLayerID = layerId;
            tmp.sortingOrder = TooltipSortOrder;
        }
        foreach (var renderer in cachedRenderers)
        {
            if (renderer == null) continue;
            renderer.sortingLayerName = VCSorting.Layer;
            renderer.sortingOrder = renderer.gameObject == tooltip ? TooltipSortOrder - 1 : TooltipSortOrder;
        }
    }

    internal static bool CanUseTeamRadioInput()
#if ANDROID
        => AndroidTeamRadioInputAvailable(
            CanUseTeamRadio(),
            AndroidTeamRadioPhaseSupportsPrivateRouting(),
            _speakerMuted,
            IsManualMuteActive(),
            TryGetLocalTransmitBlockReason(out _, allowGhostListening: false),
            TeamRadioBlockedByMeetingPolicy());
#else
        => CanUseTeamRadio()
        && !TryGetLocalTransmitBlockReason(out _, allowGhostListening: false)
        && !TeamRadioBlockedByMeetingPolicy();
#endif

    internal static bool CanUseImpostorRadioInput()
        => CanUseTeamRadioInput();

    private static bool CanUseTeamRadio()
        => VoiceMembership.MediaEnabled
        && PlayerControl.LocalPlayer != null
        && PlayerControl.LocalPlayer.Data != null
        && (VoiceRoleMuteState.CanUseTeamRadio(PlayerControl.LocalPlayer)
            || (!VoiceRoleMuteState.IsVoiceDead(PlayerControl.LocalPlayer) && TryGetLocalManagedRadios(out _)));

    private static bool CanUseImpostorRadio()
        => CanUseTeamRadio();

    internal static bool TryGetLocalTransmitBlockReason(out string reason)
        => TryGetLocalTransmitBlockReason(out reason, allowGhostListening: true);

    private static bool TryGetLocalTransmitBlockReason(out string reason, bool allowGhostListening)
    {
        var phase = VoiceSceneState.ResolvePhase();
        if (VoiceRoleMuteState.TryGetLocalVoiceBlockReason(phase, out reason))
            return true;

        if (IsLocalRoomPolicyVoiceBlocked(phase, out var policyReason, allowGhostListening))
        {
            reason = policyReason;
            return true;
        }

        reason = string.Empty;
        return false;
    }

    internal static bool IsLocalRoomPolicyVoiceBlocked(VoiceGamePhase phase)
        => IsLocalRoomPolicyVoiceBlocked(phase, out _);

    internal static bool IsLocalRoomPolicyVoiceBlocked(
        VoiceGamePhase phase, bool localDead, bool localImpostorTeam, bool localSpectator)
        => IsLocalRoomPolicyVoiceBlocked(phase, localDead, localImpostorTeam, localSpectator, out _);

    private static bool IsLocalRoomPolicyVoiceBlocked(
        VoiceGamePhase phase, out string reason, bool allowGhostListening = true)
    {
        var local = PlayerControl.LocalPlayer;
        VoiceRoleMuteState.GetVoiceLifeState(local, phase, out bool localDead, out bool localSpectator);
        return IsLocalRoomPolicyVoiceBlocked(phase, localDead,
            local?.Data?.Role?.IsImpostor == true, localSpectator, out reason, allowGhostListening);
    }

    private static bool IsLocalRoomPolicyVoiceBlocked(
        VoiceGamePhase phase, bool localDead, bool localImpostorTeam, bool localSpectator,
        out string reason, bool allowGhostListening = true)
    {
        reason = string.Empty;
        var settings = VoiceRoomSettingsState.Current;
        if (allowGhostListening && VoiceGhostListeningPolicy.IsGhostOnlySpeaker(
                settings, phase, localDead, localSpectator, localImpostorTeam))
            return false;
        if (VoiceImpostorPolicy.SpecialChatEnabled(settings, phase))
        {
            if (VoiceImpostorPolicy.CanTransmit(settings, localImpostorTeam, localDead, localSpectator))
                return false;
            reason = "Impostor Chat Only";
            return true;
        }

        if (settings.OnlyMeetingOrLobby &&
            VoiceSceneState.IsTaskVoicePhase(phase) &&
            (settings.OnlyMeetingOrLobbyAffectsGhosts || !localDead))
        {
            reason = "Meetings/Lobby Only";
            return true;
        }

        if (settings.OnlyGhostsCanTalk &&
            !localDead &&
            (VoiceSceneState.IsTaskVoicePhase(phase) || VoiceSceneState.IsMeetingVoicePhase(phase)))
        {
            reason = "Only Ghosts can Talk/Hear";
            return true;
        }

        return false;
    }

    private static void ClearButtonBG(GameObject obj)
    {
        foreach (var sr in obj.GetComponentsInChildren<SpriteRenderer>(true))
        {
            // A source HUD hierarchy can contain a destroyed component during the first lobby
            // frame or scene teardown. Unity preserves a null slot in this component array.
            if (sr == null) continue;
            sr.sprite = null;
            sr.color = Color.clear;
        }
    }

    private static SpriteRenderer CreateIconChild(GameObject parent, string resource)
    {
        var go = new GameObject("VCIcon");
        go.transform.SetParent(parent.transform, false);
        go.transform.localPosition = Vector3.zero;
#if ANDROID
        go.transform.localScale = Vector3.one * VoiceHudLayout.FaceScale;
#endif
        go.layer = parent.layer;
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = LoadControlSprite(resource);
        sr.sortingLayerName = VCSorting.Layer;
        sr.sortingOrder = ButtonSortOrder;
        return sr;
    }

    // Returns the cached "VCIcon" SpriteRenderer for a button, re-acquiring (Transform.Find + GetComponent)
    // only when the cache is empty, so RefreshButtonVisuals does no per-frame interop in the common case.
    private static SpriteRenderer? ResolveIconSr(GameObject button, ref SpriteRenderer? cached)
    {
        if (cached == null)
            cached = button.transform.Find("VCIcon")?.GetComponent<SpriteRenderer>();
        return cached;
    }

    private static void KeepButtonOnTop(GameObject? button, ref SpriteRenderer[]? cachedSrs)
    {
        if (button == null) return;
        button.transform.SetAsLastSibling();
        var pos = button.transform.localPosition;
        button.transform.localPosition = new Vector3(pos.x, pos.y, -100f);
        // GetComponentsInChildren allocates a fresh managed array every call; the button hierarchy is
        // static, so cache it once. (Reset to null at button (re)creation so a new button re-caches.)
        cachedSrs ??= button.GetComponentsInChildren<SpriteRenderer>(true);
        foreach (var sr in cachedSrs)
        {
            if (sr == null) continue;
            sr.sortingLayerName = VCSorting.Layer;
#if ANDROID
            if (sr == _micPlate || sr == _speakerPlate || sr == _radioPlate)
            {
                sr.sortingOrder = ButtonSortOrder - 1;
                continue;
            }
#endif
            sr.sortingOrder = ButtonSortOrder;
        }
    }

    private static readonly Dictionary<string, Sprite> _spriteCache = new();
    private static readonly Dictionary<string, Sprite> _controlSpriteCache = new();

    private static Sprite LoadControlSprite(string path)
    {
        if (_controlSpriteCache.TryGetValue(path, out var cached)) return cached;

        var source = LoadSprite(path, highQuality: true);
        if (source == null) return null!;
        var texture = source.texture;
        texture.filterMode = FilterMode.Trilinear;
#if !STARLIGHT
        texture.mipMapBias = 0f;
#endif
        _controlSpriteCache[path] = source;
        return source;
    }

    public static Sprite LoadSprite(string path, bool highQuality = false)
    {
        var cacheKey = highQuality ? path + "#hq" : path;
        if (_spriteCache.TryGetValue(cacheKey, out var cached) && cached != null) return cached;
        Texture2D? tex = null;
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(path)
                ?? throw new FileNotFoundException("Missing sprite resource", path);
            using var bytes = new MemoryStream(checked((int)stream.Length));
            stream.CopyTo(bytes);
            tex = new Texture2D(2, 2, TextureFormat.RGBA32, highQuality);
            if (!tex.LoadImage(bytes.GetBuffer(), false))
                throw new InvalidDataException("Unity could not decode the sprite");
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
#if !STARLIGHT
            tex.anisoLevel = highQuality ? 16 : 1;
            tex.mipMapBias = highQuality ? -1.15f : 0f;
#endif
            if (highQuality) tex.Apply(true, false);
            var spr = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height),
                new Vector2(0.5f, 0.5f), 900f);
            spr.hideFlags |= HideFlags.HideAndDontSave | HideFlags.DontSaveInEditor;
            _spriteCache[cacheKey] = spr;
            return spr;
        }
        catch (Exception ex)
        {
            if (tex != null) Object.Destroy(tex);
            VoiceDiagnostics.DebugError($"[VC] Sprite load failed: {path}: {ex.Message}");
            return null!;
        }
    }

    private static class Sprites
    {
        public static Sprite MicOn => LoadControlSprite("VoiceChatPlugin.Resources.MicOn.png");
        public static Sprite MicOff => LoadControlSprite("VoiceChatPlugin.Resources.MicOff.png");
        public static Sprite SpkOn => LoadControlSprite("VoiceChatPlugin.Resources.SpeakerOn.png");
        public static Sprite SpkOff => LoadControlSprite("VoiceChatPlugin.Resources.SpeakerOff.png");
    }
}
