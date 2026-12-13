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
    private const float ButtonScale = 0.42f;
    private const int ButtonSortOrder = 32760;
    private const int TooltipSortOrder = 32767;
    private const float TooltipHalfWidth = 1.35f;
    private const float TooltipHalfHeight = 1.25f;
    private const float TooltipButtonGap = 0.35f;
    private const float TooltipViewportPadding = 0.02f;
    private const float ButtonViewportDepth = 10f;
    private static float _btnX = 0.99f;
    private static float _btnY = 0.10f;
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

    private static void ApplySessionPreferences(VoiceChatLocalSettings settings)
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
            return;
        VoiceHudRect safe = NormalizedSafeViewportRect(cam);
        VoiceHudPoint buttonAnchor = SafeViewportAnchor(safe, _btnX, _btnY);
        var worldPt = cam.ViewportToWorldPoint(
            new Vector3(buttonAnchor.X, buttonAnchor.Y, ButtonViewportDepth));

        float scale = _overlayScale * ButtonScale;
        float spacing = scale * 0.8f;
        Vector3 micPos;
        Vector3 spkPos;
#if ANDROID
        Vector3 radioPos;
        bool radioInLayout = _radioTouchButtonObj != null && _radioTouchButtonObj.activeSelf;
#endif
        if (_controlsLayout == VoiceControlsLayout.Vertical)
        {
            micPos = new Vector3(worldPt.x, worldPt.y, -100f);
            spkPos = new Vector3(worldPt.x, worldPt.y - spacing, -100f);
#if ANDROID
            radioPos = radioInLayout
                ? new Vector3(worldPt.x, worldPt.y + spacing, -100f)
                : micPos;
#endif
        }
        else
        {
            micPos = new Vector3(worldPt.x, worldPt.y, -100f);
            spkPos = new Vector3(worldPt.x + spacing, worldPt.y, -100f);
#if ANDROID
            radioPos = radioInLayout
                ? new Vector3(worldPt.x + spacing * 2f, worldPt.y, -100f)
                : micPos;
#endif
        }

#if ANDROID
        ClampVoiceButtonViewportPositions(cam, ref micPos, ref spkPos, ref radioPos);
#else
        ClampVoiceButtonViewportPositions(cam, ref micPos, ref spkPos);
#endif

        var parent = _micButtonObj.transform.parent;
        if (parent != null)
        {
            _micButtonObj.transform.localPosition = parent.InverseTransformPoint(micPos);
            _spkButtonObj.transform.localPosition = parent.InverseTransformPoint(spkPos);
#if ANDROID
            if (_radioTouchButtonObj != null)
                _radioTouchButtonObj.transform.localPosition = parent.InverseTransformPoint(radioPos);
#endif
        }
        else
        {
            _micButtonObj.transform.position = micPos;
            _spkButtonObj.transform.position = spkPos;
#if ANDROID
            if (_radioTouchButtonObj != null)
                _radioTouchButtonObj.transform.position = radioPos;
#endif
        }
    }


    private static void ClampVoiceButtonViewportPositions(
        Camera cam,
        ref Vector3 micPos,
        ref Vector3 spkPos)
    {
        float minX = float.PositiveInfinity;
        float maxX = float.NegativeInfinity;
        float minY = float.PositiveInfinity;
        float maxY = float.NegativeInfinity;
        IncludeProposedButtonViewportBounds(
            cam, _micButtonObj, _micButtonSrs, micPos, ref minX, ref maxX, ref minY, ref maxY);
        IncludeProposedButtonViewportBounds(
            cam, _spkButtonObj, _spkButtonSrs, spkPos, ref minX, ref maxX, ref minY, ref maxY);

        var delta = ButtonGroupClampDelta(cam, minX, maxX, minY, maxY);
        micPos += delta;
        spkPos += delta;
    }

    private static void IncludeProposedButtonViewportBounds(
        Camera cam,
        GameObject? button,
        SpriteRenderer[]? renderers,
        Vector3 proposedPosition,
        ref float minX,
        ref float maxX,
        ref float minY,
        ref float maxY)
    {
        bool includedRenderer = false;
        if (button != null && renderers != null)
        {
            var currentPosition = button.transform.position;
            foreach (var renderer in renderers)
            {
                if (renderer == null || renderer.sprite == null) continue;
                var bounds = renderer.bounds;
                if (bounds.size.x <= 0f || bounds.size.y <= 0f) continue;

                float worldMinX = proposedPosition.x + bounds.min.x - currentPosition.x;
                float worldMaxX = proposedPosition.x + bounds.max.x - currentPosition.x;
                float worldMinY = proposedPosition.y + bounds.min.y - currentPosition.y;
                float worldMaxY = proposedPosition.y + bounds.max.y - currentPosition.y;
                IncludeWorldRectViewportBounds(
                    cam,
                    worldMinX,
                    worldMaxX,
                    worldMinY,
                    worldMaxY,
                    proposedPosition.z,
                    ref minX,
                    ref maxX,
                    ref minY,
                    ref maxY);
                includedRenderer = true;
            }
        }

        if (!includedRenderer)
        {
            var viewport = cam.WorldToViewportPoint(proposedPosition);
            IncludeViewportPoint(viewport, ref minX, ref maxX, ref minY, ref maxY);
        }
    }

    private static void IncludeWorldRectViewportBounds(
        Camera cam,
        float worldMinX,
        float worldMaxX,
        float worldMinY,
        float worldMaxY,
        float worldZ,
        ref float minX,
        ref float maxX,
        ref float minY,
        ref float maxY)
    {
        IncludeViewportPoint(
            cam.WorldToViewportPoint(new Vector3(worldMinX, worldMinY, worldZ)),
            ref minX, ref maxX, ref minY, ref maxY);
        IncludeViewportPoint(
            cam.WorldToViewportPoint(new Vector3(worldMinX, worldMaxY, worldZ)),
            ref minX, ref maxX, ref minY, ref maxY);
        IncludeViewportPoint(
            cam.WorldToViewportPoint(new Vector3(worldMaxX, worldMinY, worldZ)),
            ref minX, ref maxX, ref minY, ref maxY);
        IncludeViewportPoint(
            cam.WorldToViewportPoint(new Vector3(worldMaxX, worldMaxY, worldZ)),
            ref minX, ref maxX, ref minY, ref maxY);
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

    private static Vector3 ButtonGroupClampDelta(
        Camera cam,
        float minX,
        float maxX,
        float minY,
        float maxY)
    {
        if (float.IsInfinity(minX) || float.IsInfinity(maxX)
            || float.IsInfinity(minY) || float.IsInfinity(maxY))
            return Vector3.zero;

        VoiceHudRect safe = NormalizedSafeViewportRect(cam);
        VoiceHudPoint shift = CalculateViewportRectShift(
            new VoiceHudRect(minX, minY, maxX - minX, maxY - minY), safe);
        float shiftX = shift.X;
        float shiftY = shift.Y;
        if (Mathf.Approximately(shiftX, 0f) && Mathf.Approximately(shiftY, 0f))
            return Vector3.zero;

        var origin = cam.ViewportToWorldPoint(new Vector3(0f, 0f, ButtonViewportDepth));
        var shifted = cam.ViewportToWorldPoint(new Vector3(shiftX, shiftY, ButtonViewportDepth));
        var delta = shifted - origin;
        delta.z = 0f;
        return delta;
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

            // 2) If the HUD already exists, pre-instantiate both buttons and the tooltip objects
            //    under the real HUD root. If the HUD is not up yet, the per-frame path builds them.
            var hud = HudManager.Instance;
            if (hud != null && hud.MapButton != null)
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
        var hud = HudManager.Instance;
        if (hud == null)
        {
            DestroyGhostListeningNotice();
#if ANDROID
            ReleaseAndroidTouchInput();
#endif
            ApplyAudioPolicy(VoiceChatRoom.Current?.CurrentSnapshot);
            _lastUpdateStep = "waiting.hud";
            return;
        }

        _lastUpdateStep = "readiness.local-player";
        var localPlayer = PlayerControl.LocalPlayer;
        if (localPlayer == null)
        {
            DestroyGhostListeningNotice();
#if ANDROID
            ReleaseAndroidTouchInput();
#endif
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
#if ANDROID
            ReleaseAndroidTouchInput();
#endif
            ApplyAudioPolicy(VoiceChatRoom.Current?.CurrentSnapshot);
            _lastUpdateStep = "waiting.local-data";
            return;
        }

        _lastUpdateStep = "readiness.map-button";
        if (hud.MapButton == null)
        {
            DestroyGhostListeningNotice();
#if ANDROID
            ReleaseAndroidTouchInput();
#endif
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
#if ANDROID
        _lastUpdateStep = "touch-input";
        if (_voiceControlsHudEnabled)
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
            var hud = HudManager.Instance;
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
                out var renderers);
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
            created.transform.localScale = Vector3.one * (_overlayScale * ButtonScale);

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
            _micTooltip = CreateTooltipObject(root, out _micTooltipTmp);
        if (_spkTooltip == null)
            _spkTooltip = CreateTooltipObject(root, out _spkTooltipTmp);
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
        _micButtonObj?.SetActive(false);
        _spkButtonObj?.SetActive(false);
#if ANDROID
        _radioTouchButtonObj?.SetActive(false);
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

        _micButtonObj?.SetActive(true);
        _spkButtonObj?.SetActive(true);
#if ANDROID
        UpdateAndroidRadioTouchButtonVisibility();
#endif
        PositionButtons();
        KeepButtonOnTop(_micButtonObj, ref _micButtonSrs);
        KeepButtonOnTop(_spkButtonObj, ref _spkButtonSrs);
#if ANDROID
        KeepButtonOnTop(_radioTouchButtonObj, ref _radioTouchButtonSrs);
#endif
    }



    private static void RefreshButtonVisuals()
    {
        // ── Mic button ────────────────────────────────────────────────────────
        if (_micButtonObj != null)
        {
            var sr = ResolveIconSr(_micButtonObj, ref _micIconSr);

            if (TryGetLocalTransmitBlockReason(out _))
            {
                if (sr != null) { sr.sprite = Sprites.MicOff; sr.color = new Color(1f, 0.65f, 0.15f); }
            }
            else if (_speakerMuted)
            {
                if (sr != null) { sr.sprite = Sprites.MicOff; sr.color = new Color(1f, 0.4f, 0.4f); }
            }
            else if (IsManualMuteActive())
            {
                if (sr != null) { sr.sprite = Sprites.MicOff; sr.color = new Color(1f, 0.4f, 0.4f); }
            }
            else if (IsInTeamRadioMode())
            {
                if (sr != null) { sr.sprite = Sprites.MicOn; sr.color = new Color(1f, 0.55f, 0.1f); }
            }
            else if (IsPushToTalkMode())
            {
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
        RefreshAndroidRadioTouchButtonVisuals();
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
                keepCaptureWarm: pushToTalkMode);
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
        VoiceChatRoom.Current?.SetMicrophonePolicy(
            CombineTransmitMute(
                _speakerMuted,
                _micMuted,
                _pushToMuteHeld,
                pushToTalkMuted,
                roleMuted,
                policyMuted),
            keepCaptureWarm: pushToTalkMode);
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
        var settings = VoiceSettings.Instance;
        if (settings == null) return;
        var next = settings.MicMode.Value == VoiceMicMode.PushToTalk ? VoiceMicMode.OpenMic : VoiceMicMode.PushToTalk;
        settings.MicMode.Value = next;
        InvalidateAudioPolicyCache();
        ApplyMicState();
        RefreshButtonVisuals();
        ShowCompactStatus(next == VoiceMicMode.PushToTalk ? "Push To Talk" : "Open Mic");
    }

    private static bool IsManualMuteActive()
        => _pushToMuteHeld || (_micMuted && !IsPushToTalkMode());

    internal static void ToggleMutePublic()
    {
        if (IsPushToTalkMode()) { SetMuted(false); return; }
        SetMuted(!_micMuted);
    }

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
#endif
        var tooltipOwner = ResolveSharedMicTooltipRefreshOwner(
            _micTooltip?.activeSelf == true,
            _sharedMicTooltipOwner);
#if ANDROID
        if (tooltipOwner == SharedMicTooltipOwner.Radio)
            ShowRadioTooltip();
        else
#endif
        if (tooltipOwner == SharedMicTooltipOwner.Microphone)
            ShowMicTooltip();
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

    internal static void ToggleSpeakerPublic() => SetSpeakerMuted(!_speakerMuted);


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
        if (_micButtonObj != null)
            _micButtonObj.transform.localScale = Vector3.one * (_overlayScale * ButtonScale);
        if (_spkButtonObj != null)
            _spkButtonObj.transform.localScale = Vector3.one * (_overlayScale * ButtonScale);
#if ANDROID
        ApplyAndroidRadioOverlayScale();
#endif
        PositionButtons();
    }
    private static void DestroyButtons()
    {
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

        string warning = VoiceHudWarnings.BuildWarning();
        if (warning.Length == 0)
            warning = GhostListeningMicrophoneStatus();
        bool showManualState = VoiceSettings.Instance?.ShowMuteDeafenStatusAlerts.Value ?? true;
        bool microphoneMuted = IsManualMuteActive();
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
        tmp.fontSize = 1.15f;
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

    private static void PositionCompactStatus()
    {
        if (_compactStatusObj == null) return;
        var cam = MainCamera();
        if (cam == null) return;

        float minX = float.PositiveInfinity;
        float maxX = float.NegativeInfinity;
        float minY = float.PositiveInfinity;
        float maxY = float.NegativeInfinity;
        VoiceHudRect safe = NormalizedSafeViewportRect(cam);
        VoiceHudPoint fallbackAnchor = SafeViewportAnchor(safe, _btnX, _btnY);
        var fallback = cam.ViewportToWorldPoint(
            new Vector3(fallbackAnchor.X, fallbackAnchor.Y, ButtonViewportDepth));
        IncludeProposedButtonViewportBounds(
            cam,
            _micButtonObj,
            _micButtonSrs,
            _micButtonObj != null ? _micButtonObj.transform.position : fallback,
            ref minX,
            ref maxX,
            ref minY,
            ref maxY);
        IncludeProposedButtonViewportBounds(
            cam,
            _spkButtonObj,
            _spkButtonSrs,
            _spkButtonObj != null ? _spkButtonObj.transform.position : fallback,
            ref minX,
            ref maxX,
            ref minY,
            ref maxY);
#if ANDROID
        if (_radioTouchButtonObj != null && _radioTouchButtonObj.activeInHierarchy)
            IncludeProposedButtonViewportBounds(
                cam,
                _radioTouchButtonObj,
                _radioTouchButtonSrs,
                _radioTouchButtonObj.transform.position,
                ref minX,
                ref maxX,
                ref minY,
                ref maxY);
#endif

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

        float alignX = (minX + maxX - statusMinX - statusMaxX) * 0.5f;
        bool placeAbove = (minY + maxY) * 0.5f <= safe.CenterY;
        float alignY = placeAbove
            ? maxY + CompactStatusViewportGap - statusMinY
            : minY - CompactStatusViewportGap - statusMaxY;

        float shiftedMinX = statusMinX + alignX;
        float shiftedMaxX = statusMaxX + alignX;
        float shiftedMinY = statusMinY + alignY;
        float shiftedMaxY = statusMaxY + alignY;
        float paddingX = Mathf.Min(CompactStatusViewportPadding, safe.Width * 0.25f);
        float paddingY = Mathf.Min(CompactStatusViewportPadding, safe.Height * 0.25f);
        VoiceHudPoint clamp = CalculateViewportRectShift(
            new VoiceHudRect(
                shiftedMinX,
                shiftedMinY,
                shiftedMaxX - shiftedMinX,
                shiftedMaxY - shiftedMinY),
            safe,
            paddingX,
            paddingY);
        float clampX = clamp.X;
        float clampY = clamp.Y;

        var origin = cam.ViewportToWorldPoint(new Vector3(0f, 0f, ButtonViewportDepth));
        var shifted = cam.ViewportToWorldPoint(
            new Vector3(alignX + clampX, alignY + clampY, ButtonViewportDepth));
        var delta = shifted - origin;
        delta.z = 0f;
        _compactStatusObj.transform.position += delta;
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
        tmp.fontSize = 1.5f; tmp.color = Color.white;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.enableWordWrapping = false;
        tmp.sortingLayerID = SortingLayer.NameToID(VCSorting.Layer);
        tmp.sortingOrder = TooltipSortOrder;
        tmp.rectTransform.sizeDelta = new Vector2(2.4f, 1.8f);
        // Sorting is stamped by the EnsureTooltips KeepTooltipOnTop calls immediately after creation,
        // which also populate the per-tooltip component caches; no need to stamp the unparented local here.
        go.SetActive(false);
        return go;
    }

    private static void ShowMicTooltip()
    {
        if (_micTooltip == null || _micTooltipTmp == null || _micButtonObj == null) return;

        _sharedMicTooltipOwner = SharedMicTooltipOwner.Microphone;

        var tab = VoiceSettings.Instance;
        bool pushToTalkMode = tab?.MicMode.Value == VoiceMicMode.PushToTalk;
        string status = TryGetLocalTransmitBlockReason(out string transmitBlockReason)
            ? transmitBlockReason
            : _speakerMuted ? "Deafened"
            : IsManualMuteActive() ? "Muted"
            : IsInTeamRadioMode() ? $"Team Radio: {TeamRadioDisplayName(NormalizeTeamRadioState())} (held)"
            : GhostListeningMicrophoneStatus() is { Length: > 0 } audienceStatus ? audienceStatus
            : pushToTalkMode ? "Push To Talk"
            : "Active";
        string channel = TeamRadioDisplayName(NormalizeTeamRadioState());

#if ANDROID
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
        string muteKey = VoiceChatKeybinds.ToggleMute.Label;
        string radioKey = VoiceChatKeybinds.TeamRadio.Label;
        string cycleKey = VoiceChatKeybinds.CycleTeamRadioChannel.Label;
        _micTooltipTmp.text =
            "<b>Microphone</b>\n" +
            $"Status: {status}\n" +
            $"Team Radio Channel: {channel}\n" +
            $"Volume: {(int)((tab?.MicVolume.Value ?? 1f) * 100f)}%\n" +
            (pushToTalkMode
                ? $"Push To Talk active  |  Team Radio: {radioKey} (hold)  |  Cycle: {cycleKey}"
                : $"Mute: {muteKey}  |  Team Radio: {radioKey} (hold)  |  Cycle: {cycleKey}");
#endif

        PositionNear(_micTooltip, _micTooltipTmp, _micButtonObj);
        KeepTooltipOnTop(_micTooltip, ref _micTooltipRenderers, ref _micTooltipTmps);
        _micTooltip.SetActive(true);
    }

    private static void ShowSpeakerTooltip()
    {
        if (_spkTooltip == null || _spkTooltipTmp == null || _spkButtonObj == null) return;

        string status = _speakerMuted ? "Deafened" : "Active";
        var tab = VoiceSettings.Instance;
#if ANDROID
        _spkTooltipTmp.text =
            "<b>Deafen</b>\n" +
            $"Status: {status}\n" +
            $"Volume: {(int)((tab?.MasterVolume.Value ?? 0f) * 100f)}%\n" +
            AndroidVoiceUiPolicy.SpeakerTooltipAction;
#else
        string hotkey = VoiceChatKeybinds.ToggleSpeaker.Label;
        _spkTooltipTmp.text =
            "<b>Deafen</b>\n" +
            $"Status: {status}\n" +
            $"Volume: {(int)((tab?.MasterVolume.Value ?? 0f) * 100f)}%\n" +
            $"Hotkey: {hotkey}\n" +
            "Mutes playback and pauses microphone transmission.";
#endif

        PositionNear(_spkTooltip, _spkTooltipTmp, _spkButtonObj);
        KeepTooltipOnTop(_spkTooltip, ref _spkTooltipRenderers, ref _spkTooltipTmps);
        _spkTooltip.SetActive(true);
    }

    private static void HideTooltips()
    {
        _micTooltip?.SetActive(false);
        _spkTooltip?.SetActive(false);
        _sharedMicTooltipOwner = SharedMicTooltipOwner.None;
    }

    private static void PositionNear(GameObject tooltip, TextMeshPro text, GameObject btn)
    {
        var p = btn.transform.position;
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
            renderer.sortingOrder = TooltipSortOrder;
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
        => PlayerControl.LocalPlayer != null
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
        try
        {
            var texture = source.texture;
            texture.filterMode = FilterMode.Trilinear;
#if !STARLIGHT
            texture.mipMapBias = 0f;
#endif
            var pixels = texture.GetPixels32();
            int minX = texture.width;
            int minY = texture.height;
            int maxX = -1;
            int maxY = -1;
            for (int y = 0; y < texture.height; y++)
            {
                int row = y * texture.width;
                for (int x = 0; x < texture.width; x++)
                {
                    if (pixels[row + x].a == 0) continue;
                    minX = Math.Min(minX, x);
                    minY = Math.Min(minY, y);
                    maxX = Math.Max(maxX, x);
                    maxY = Math.Max(maxY, y);
                }
            }

            if (maxX < minX || maxY < minY)
            {
                _controlSpriteCache[path] = source;
                return source;
            }

            // Keep one transparent texel for bilinear filtering, while excluding the large
            // decorative canvas margins from the edge-clamping footprint.
            minX = Math.Max(0, minX - 1);
            minY = Math.Max(0, minY - 1);
            maxX = Math.Min(texture.width - 1, maxX + 1);
            maxY = Math.Min(texture.height - 1, maxY + 1);
            float width = maxX - minX + 1;
            float height = maxY - minY + 1;
            var rect = new Rect(minX, minY, width, height);
            var originalPivot = source.rect.position + source.pivot;
            var pivot = new Vector2(
                (originalPivot.x - minX) / width,
                (originalPivot.y - minY) / height);
            var tight = Sprite.Create(texture, rect, pivot, source.pixelsPerUnit);
            tight.hideFlags |= HideFlags.HideAndDontSave | HideFlags.DontSaveInEditor;
            _controlSpriteCache[path] = tight;
            return tight;
        }
        catch
        {
            // A non-readable replacement texture is still usable; it simply retains its full
            // sprite rectangle for clamping.
            _controlSpriteCache[path] = source;
            return source;
        }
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
