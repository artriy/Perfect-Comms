#if ANDROID
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using TMPro;
using UnityEngine;

namespace VoiceChatPlugin.VoiceChat;

/// <summary>
/// Android touch ownership, radio feedback, and mobile-only HUD behavior. The desktop build
/// preprocesses this file to nothing, so mobile gestures cannot alter Windows input behavior.
/// </summary>
public static partial class VoiceChatHudState
{
    private static PassiveButton? _radioTouchButton;
    private static GameObject? _radioTouchButtonObj;
    private static SpriteRenderer? _radioTouchIconSr;
    private static SpriteRenderer[]? _radioTouchButtonSrs;
    private static TextMeshPro? _radioTouchLabelTmp;
    internal const string AndroidRadioSprite = "VoiceChatPlugin.Resources.Radio.png";
    private const float TouchSurfaceSize = 0.60f;
    private static Color IdlePlate => new(0.09f, 0.09f, 0.09f, _buttonOpacity);
    private static SpriteRenderer? _micPlate;
    private static SpriteRenderer? _speakerPlate;
    private static SpriteRenderer? _radioPlate;
    private static string _androidHoldStatus = "";
    private static string _heldChannel = "";
    internal static bool AndroidRadioVisible => _radioTouchButtonObj != null && _radioTouchButtonObj.activeSelf;
    internal static VoiceHudRect AndroidPreviewSafePixels => VoiceHudLayout.SafePixels(MainCamera());
    private static int _micTouchFingerId = -1;
    private static int _radioTouchFingerId = -1;
    private static float _radioTouchStartTime;
    private static bool _radioTouchTransmitStarted;
    private static bool _touchPushToTalkHeld;
    private static bool _touchTeamRadioHeld;
    private static float _suppressMicClickUntilUnscaledTime;

    private const float RadioTouchHoldThresholdSeconds = 0.18f;
    private const float HandledTouchClickSuppressionSeconds = 0.35f;

    private static void EnsureAndroidRadioTouchButton(HudManager hud, Transform root)
    {
        if (_radioTouchButtonObj != null) return;

        var obj = CreateHudButton(
            hud,
            root,
            "radio-touch",
            "VC_RadioTouchButton",
            AndroidRadioSprite,
            AndroidRadioButtonClickNoOp,
            ShowRadioTooltip,
            hideTooltipOnMouseOut: true,
            out var button,
            out var icon,
            out _radioPlate,
            out var renderers);
        _radioTouchButtonObj = obj;
        _radioTouchButton = button;
        _radioTouchIconSr = icon;
        _radioTouchButtonSrs = renderers;
        CreateRadioTouchLabel(obj);
    }

    private static void UpdateAndroidRadioTouchButtonVisibility()
    {
        if (_radioTouchButtonObj == null) return;

        bool wasVisible = _radioTouchButtonObj.activeSelf;
        bool shouldShow = AndroidShouldShowTeamRadioButton(
            CanUseTeamRadio(),
            AndroidTeamRadioPhaseSupportsPrivateRouting(),
            TeamRadioBlockedByMeetingPolicy());
        _radioTouchButtonObj.SetActive(shouldShow);

        // Deactivating a touch button does not guarantee a mouse-out callback. Avoid leaving
        // its shared tooltip floating after a phase or eligibility transition hides the button.
        if (wasVisible && !shouldShow && _sharedMicTooltipOwner == SharedMicTooltipOwner.Radio)
            HideTooltips();
    }

    internal static bool AndroidShouldShowTeamRadioButton(
        bool eligible,
        bool routingSupported,
        bool blockedByPhasePolicy)
        => eligible && routingSupported && !blockedByPhasePolicy;

    internal static bool AndroidTeamRadioInputAvailable(
        bool eligible,
        bool routingSupported,
        bool speakerMuted,
        bool microphoneMuted,
        bool transmitBlocked,
        bool blockedByPhasePolicy)
        => eligible
        && routingSupported
        && !speakerMuted
        && !microphoneMuted
        && !transmitBlocked
        && !blockedByPhasePolicy;

    private static SpriteRenderer CreateAndroidTouchSurface(GameObject root, PassiveButton button)
    {
        foreach (var inherited in root.GetComponentsInChildren<Collider2D>(true))
            if (inherited != null) inherited.enabled = false;
        var hit = root.AddComponent<BoxCollider2D>();
        hit.size = Vector2.one * TouchSurfaceSize;
        button.Colliders = new Il2CppReferenceArray<Collider2D>(new Collider2D[] { hit });

        var plate = new GameObject("TouchSurface");
        plate.layer = root.layer;
        plate.transform.SetParent(root.transform, false);
        plate.transform.localScale = Vector3.one * (TouchSurfaceSize * VoiceHudLayout.FaceScale);
        var renderer = plate.AddComponent<SpriteRenderer>();
        renderer.sprite = VoiceUiKit.Rounded(soft: true);
        renderer.color = IdlePlate;
        return renderer;
    }

    private static void RefreshAndroidControlFeedback(bool talking)
    {
        if (_micPlate != null) _micPlate.color = talking ? (Color)VoiceUiKit.AccentMiddle : IdlePlate;
        if (_speakerPlate != null) _speakerPlate.color = _speakerMuted ? (Color)VoiceUiKit.DangerDim : IdlePlate;

        bool transmitting = IsInTeamRadioMode();
        var state = transmitting || AndroidRadioVisible ? NormalizeTeamRadioState() : VoiceRadioState.None;
        if (transmitting)
        {
            string channel = TeamRadioDisplayName(state);
            if (_heldChannel != channel)
            {
                _heldChannel = channel;
                _androidHoldStatus = $"Radio held: {channel}";
            }
        }
        else
        {
            _heldChannel = "";
            _androidHoldStatus = talking ? "Mic held" : "";
        }
        if (!AndroidRadioVisible) return;

        Color radioColor = transmitting ? Color.white
            : CanUseTeamRadioInput() ? new Color(1f, 0.81f, 0.32f) : new Color(0.62f, 0.56f, 0.48f);
        if (_radioPlate != null)
            _radioPlate.color = transmitting ? new Color(0.94f, 0.42f, 0.08f)
                : _radioTouchFingerId >= 0 ? new Color(0.47f, 0.26f, 0.07f) : IdlePlate;
        if (_radioTouchIconSr != null) _radioTouchIconSr.color = radioColor;
        if (_radioTouchLabelTmp == null) return;
        string badge = AndroidTeamRadioChannelBadge(state);
        if (_radioTouchLabelTmp.text != badge)
            _radioTouchLabelTmp.text = badge;
        _radioTouchLabelTmp.color = radioColor;
    }

    private static void DestroyAndroidTouchControls()
    {
        // A scene teardown can destroy a touch target without producing TouchPhase.Ended.
        // Close every transmit source before discarding finger ownership so capture cannot latch.
        if (_touchPushToTalkHeld || _touchTeamRadioHeld
            || _micTouchFingerId >= 0 || _radioTouchFingerId >= 0)
            ReleaseTransmitHoldsFailClosed(pushToMuteHeld: false);

        BestEffortDestroy(ref _radioTouchButtonObj);
        _radioTouchButton = null;
        _radioTouchIconSr = null;
        _radioTouchButtonSrs = null;
        _radioTouchLabelTmp = null;
        _micPlate = _speakerPlate = _radioPlate = null;
        _heldChannel = _androidHoldStatus = "";
        ResetAndroidTouchState();
    }

    private static void PositionAndroidButtons(Camera camera, GameObject mic, GameObject speaker)
    {
        if (!mic.activeSelf && !speaker.activeSelf && !AndroidRadioVisible) return;
        float size = _buttonLayout.Anchor.Width;
        var origin = camera.ScreenToWorldPoint(new Vector3(0f, 0f, ButtonViewportDepth));
        var extent = camera.ScreenToWorldPoint(new Vector3(size, size, ButtonViewportDepth)) - origin;
        var parent = mic.transform.parent;
        var parentScale = parent != null ? parent.lossyScale : Vector3.one;
        var scale = new Vector3(
            Mathf.Abs(extent.x) / (TouchSurfaceSize * Mathf.Max(0.0001f, Mathf.Abs(parentScale.x))),
            Mathf.Abs(extent.y) / (TouchSurfaceSize * Mathf.Max(0.0001f, Mathf.Abs(parentScale.y))), 1f);
        if (mic.activeSelf) Place(mic.transform, _buttonLayout.Mic);
        if (speaker.activeSelf) Place(speaker.transform, _buttonLayout.Speaker);
        if (_radioTouchButtonObj != null && AndroidRadioVisible)
            Place(_radioTouchButtonObj.transform, _buttonLayout.Radio);

        void Place(Transform button, VoiceHudRect target)
        {
            var world = camera.ScreenToWorldPoint(new Vector3(target.CenterX, target.CenterY, ButtonViewportDepth));
            button.position = new Vector3(world.x, world.y, -100f);
            button.localScale = scale;
        }
    }

    private static void AndroidMicButtonClick()
    {
        if (ShouldSuppressHandledTouchClick(
                _micTouchFingerId >= 0,
                Time.unscaledTime,
                _suppressMicClickUntilUnscaledTime))
        {
            _suppressMicClickUntilUnscaledTime = 0f;
            return;
        }

        ToggleMutePublic();
    }

    internal static bool ShouldSuppressHandledTouchClick(
        bool touchStillTracked,
        float unscaledTime,
        float suppressUntilUnscaledTime)
        => touchStillTracked
        || suppressUntilUnscaledTime > 0f && unscaledTime <= suppressUntilUnscaledTime;

    private static void AndroidRadioButtonClickNoOp()
    {
        // Touch down/up is handled explicitly below so a short tap can cycle channels while a
        // sustained press transmits. PassiveButton still owns the visual hit surface.
    }

    private static void CreateRadioTouchLabel(GameObject button)
    {
        var labelObject = new GameObject("RadioLabel");
        labelObject.layer = button.layer;
        var label = labelObject.AddComponent<TextMeshPro>();
        labelObject.transform.SetParent(button.transform, false);
        labelObject.transform.localPosition = new Vector3(0.116f, -0.072f, -1f);
        label.text = "R";
        label.fontSize = 1.65f;
        label.enableAutoSizing = true;
        label.fontSizeMax = 1.65f;
        label.fontSizeMin = 0.8f;
        label.overflowMode = TextOverflowModes.Ellipsis;
        label.richText = false;
        label.outlineWidth = 0.22f;
        label.outlineColor = new Color32(9, 11, 18, 255);
        label.fontStyle = FontStyles.Bold;
        label.color = new Color(1f, 0.88f, 0.28f);
        label.alignment = TextAlignmentOptions.Center;
        label.enableWordWrapping = false;
        label.sortingLayerID = SortingLayer.NameToID(VCSorting.Layer);
        label.sortingOrder = ButtonSortOrder + 1;
        label.rectTransform.sizeDelta = new Vector2(0.18f, 0.24f);
        _radioTouchLabelTmp = label;
    }

    internal static string AndroidTeamRadioChannelBadge(VoiceTeamRadioChannel channel)
        => VoiceTeamRadioChannels.Normalize(channel) switch
        {
            VoiceTeamRadioChannel.Impostors => "I",
            VoiceTeamRadioChannel.All => "A",
            _ => "R",
        };

    internal static string AndroidTeamRadioChannelBadge(VoiceRadioState state)
        => state.Channel == VoiceTeamRadioChannel.External
            ? TeamRadioBadge(state)
            : AndroidTeamRadioChannelBadge(state.Channel);

    internal static string AndroidTeamRadioChannelStatus(VoiceTeamRadioChannel channel)
    {
        channel = VoiceTeamRadioChannels.Normalize(channel);
        return VoiceTeamRadioChannels.IsActive(channel)
            ? $"Team Radio: {VoiceTeamRadioChannels.DisplayName(channel)}"
            : "Team Radio unavailable";
    }

    internal static string AndroidTeamRadioChannelStatus(VoiceRadioState state)
        => state.IsActive
            ? $"Team Radio: {TeamRadioDisplayName(state)}"
            : "Team Radio unavailable";

    internal static bool AndroidTeamRadioPhaseSupportsPrivateRouting(VoiceGamePhase phase)
        => VoiceSceneState.IsTaskVoicePhase(phase) || VoiceSceneState.IsMeetingVoicePhase(phase);

    private static bool AndroidTeamRadioPhaseSupportsPrivateRouting()
        => AndroidTeamRadioPhaseSupportsPrivateRouting(VoiceSceneState.ResolvePhase());

    private static void UpdateAndroidTouchInput()
    {
        if (VoiceUiKit.BlockGameInput || VoiceChatPatches.ShouldSuppressVoiceInput())
        {
            ReleaseAndroidTouchInput();
            return;
        }

        UpdateAndroidPushToTalkTouch();
        UpdateAndroidRadioTouch();
    }

    private static void UpdateAndroidPushToTalkTouch()
    {
        if (!IsPushToTalkMode() || _micButtonObj == null || !_micButtonObj.activeInHierarchy)
        {
            ReleaseAndroidPushToTalkTouch();
            return;
        }

        if (_micTouchFingerId >= 0)
        {
            if (!TryFindTouch(_micTouchFingerId, out var tracked)
                || tracked.phase is TouchPhase.Ended or TouchPhase.Canceled)
                ReleaseAndroidPushToTalkTouch();
            return;
        }

        for (int i = 0; i < Input.touchCount; i++)
        {
            var touch = Input.GetTouch(i);
            if (!StartsVoiceHold(touch, _radioTouchFingerId, _buttonLayout.Mic)) continue;

            _micTouchFingerId = touch.fingerId;
            _touchPushToTalkHeld = true;
            ApplyPushToTalkHeld(_keyboardPushToTalkHeld || _touchPushToTalkHeld);
            break;
        }
    }

    private static void UpdateAndroidRadioTouch()
    {
        if (_radioTouchButtonObj == null
            || !_radioTouchButtonObj.activeInHierarchy
            || !CanUseTeamRadioInput())
        {
            ReleaseAndroidRadioTouch();
            return;
        }

        if (_radioTouchFingerId >= 0)
        {
            if (!TryFindTouch(_radioTouchFingerId, out var tracked))
            {
                ReleaseAndroidRadioTouch();
                return;
            }

            if (tracked.phase is TouchPhase.Ended or TouchPhase.Canceled)
            {
                bool cycle = AndroidShouldCycleRadio(tracked.phase, _radioTouchTransmitStarted,
                    Time.unscaledTime - _radioTouchStartTime);
                ReleaseAndroidRadioTouch();
                if (cycle && CanUseTeamRadioInput()) CycleTeamRadioChannel();
                return;
            }

            if (!_radioTouchTransmitStarted
                && Time.unscaledTime - _radioTouchStartTime >= RadioTouchHoldThresholdSeconds)
            {
                _radioTouchTransmitStarted = true;
                _touchTeamRadioHeld = true;
                ApplyTeamRadioHold(_keyboardTeamRadioHeld || _touchTeamRadioHeld);
            }
            return;
        }

        for (int i = 0; i < Input.touchCount; i++)
        {
            var touch = Input.GetTouch(i);
            if (!StartsVoiceHold(touch, _micTouchFingerId, _buttonLayout.Radio)) continue;

            _radioTouchFingerId = touch.fingerId;
            _radioTouchStartTime = Time.unscaledTime;
            _radioTouchTransmitStarted = false;
            break;
        }
    }

    private static bool StartsVoiceHold(Touch touch, int otherFinger, VoiceHudRect control)
    {
        if (touch.phase != TouchPhase.Began || touch.fingerId == otherFinger) return false;
        var point = touch.position;
        return VoiceHudLayout.Contains(control, point.x, point.y)
            && !VoiceOptionsMenuEntry.ContainsChip(point) && !VoiceHostMenuEntry.ContainsChip(point);
    }

    private static bool TryFindTouch(int fingerId, out Touch touch)
    {
        for (int i = 0; i < Input.touchCount; i++)
        {
            var candidate = Input.GetTouch(i);
            if (candidate.fingerId != fingerId) continue;
            touch = candidate;
            return true;
        }
        touch = default;
        return false;
    }

    internal static bool AndroidShouldCycleRadio(TouchPhase phase, bool started, float seconds)
        => phase == TouchPhase.Ended && !started && seconds < RadioTouchHoldThresholdSeconds;

    private static void ReleaseAndroidPushToTalkTouch()
    {
        bool handledTouch = _micTouchFingerId >= 0;
        _micTouchFingerId = -1;
        if (handledTouch)
            _suppressMicClickUntilUnscaledTime =
                Time.unscaledTime + HandledTouchClickSuppressionSeconds;
        if (!_touchPushToTalkHeld) return;
        _touchPushToTalkHeld = false;
        ApplyPushToTalkHeld(_keyboardPushToTalkHeld);
    }

    private static void ReleaseAndroidRadioTouch()
    {
        _radioTouchFingerId = -1;
        _radioTouchStartTime = 0f;
        _radioTouchTransmitStarted = false;
        if (!_touchTeamRadioHeld) return;
        _touchTeamRadioHeld = false;
        ApplyTeamRadioHold(_keyboardTeamRadioHeld);
    }

    private static void ReleaseAndroidTouchInput()
    {
        ReleaseAndroidPushToTalkTouch();
        ReleaseAndroidRadioTouch();
    }

    private static void ResetAndroidTouchState()
    {
        _micTouchFingerId = -1;
        _radioTouchFingerId = -1;
        _radioTouchStartTime = 0f;
        _radioTouchTransmitStarted = false;
        _touchPushToTalkHeld = false;
        _touchTeamRadioHeld = false;
        _suppressMicClickUntilUnscaledTime = 0f;
    }

    private static void ShowRadioTooltip()
    {
        if (_micTooltip == null || _micTooltipTmp == null || _radioTouchButtonObj == null) return;

        _sharedMicTooltipOwner = SharedMicTooltipOwner.Radio;

        string channel = TeamRadioDisplayName(NormalizeTeamRadioState());
        string status = TryGetLocalTransmitBlockReason(out string transmitBlockReason, allowGhostListening: false)
            ? transmitBlockReason
            : _speakerMuted ? "Deafened"
            : IsManualMuteActive() ? "Microphone muted"
            : TeamRadioBlockedByMeetingPolicy() ? "Unavailable in this phase"
            : IsInTeamRadioMode() ? "Transmitting"
            : CanUseTeamRadioInput() ? "Ready"
            : "Unavailable";
        _micTooltipTmp.text =
            "<b>Team Radio</b>\n" +
            $"Status: {status}\n" +
            $"Channel: {channel}\n" +
            "Tap: change channel  |  Hold: transmit";

        PositionNear(_micTooltip, _micTooltipTmp, _radioTouchButtonObj);
        KeepTooltipOnTop(_micTooltip, ref _micTooltipRenderers, ref _micTooltipTmps);
        _micTooltip.SetActive(true);
    }
}
#endif
