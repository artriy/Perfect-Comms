#if ANDROID
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace VoiceChatPlugin.VoiceChat;

internal sealed class AndroidHudPlacement
{
    private const float Width = 1360f;
    private const float Height = 820f;
    private static AndroidHudPlacement? _editor;
    private readonly VoiceChatLocalSettings _settings;
    private readonly VoiceUiKit.PanelShell _shell;
    private readonly VoiceUiKit.ActionButton _cancel;
    private readonly VoiceUiKit.ActionButton _save;
    private readonly RectTransform _frame;
    private readonly RectTransform _preview;
    private VoiceHudRect _safe;
    private readonly Image _selection;
    private readonly RectTransform _mic;
    private readonly RectTransform _speaker;
    private readonly RectTransform _radio;
    private VoiceHudLayout _layout;
    private readonly RectTransform _launcher;
    private VoiceHudPoint _position;
    private VoiceHudPoint _beforeDrag;
    private VoiceHudPoint _offset;
    private bool _dragging;
    private bool _waitForRelease;
    private int _finger = -1;

    internal static bool IsOpen => _editor != null;

    internal static void Open()
    {
        if (_editor != null || VoiceSettings.Instance is not { } settings) return;
        _editor = new AndroidHudPlacement(settings);
    }

    internal static void Tick() => _editor?.Update();

    internal static void Close()
    {
        if (_editor == null) return;
        var root = _editor._shell.Root;
        _editor = null;
        VoiceUiKit.SwallowClick();
        if (root == null) return;
        root.SetActive(false);
        Object.Destroy(root);
    }

    private AndroidHudPlacement(VoiceChatLocalSettings settings)
    {
        _settings = settings;
        _position = new VoiceHudPoint(settings.ButtonPositionX.Value, settings.ButtonPositionY.Value);
        _shell = new VoiceUiKit.PanelShell("VC_HudPlacement", "Position voice controls",
            Width, Height, Close, rail: false);
        _frame = VoiceUiKit.Panel("Screen", _shell.RootRect, VoiceUiKit.TrackBg).rectTransform;
        _frame.anchoredPosition = new Vector2(0f, 20f);
        _preview = VoiceUiKit.Panel("SafeArea", _frame, VoiceUiKit.CardSurface).rectTransform;
        _preview.anchoredPosition = Vector2.zero;
        for (int i = 1; i <= 3; i++)
        {
            float at = i * 0.25f;
            var col = VoiceUiKit.Panel("Column", _preview, VoiceUiKit.Divider, false).rectTransform;
            col.Anchor(new Vector2(at, 0f), new Vector2(at, 1f), Vector2.one * 0.5f);
            col.sizeDelta = new Vector2(1.5f, 0f);
            col.anchoredPosition = Vector2.zero;
            var row = VoiceUiKit.Panel("Row", _preview, VoiceUiKit.Divider, false).rectTransform;
            row.Anchor(new Vector2(0f, at), new Vector2(1f, at), Vector2.one * 0.5f);
            row.sizeDelta = new Vector2(0f, 1.5f);
            row.anchoredPosition = Vector2.zero;
        }
        _selection = VoiceUiKit.Panel("Controls", _preview, VoiceUiKit.AccentSoft, soft: true);
        _launcher = CreateButton("Compact", "VoiceChatPlugin.Resources.miclogo.png", Color.white);
        _mic = CreateButton("Microphone", "VoiceChatPlugin.Resources.MicOn.png", VoiceUiKit.TextPrimary);
        _speaker = CreateButton("Speaker", "VoiceChatPlugin.Resources.SpeakerOn.png", VoiceUiKit.TextPrimary);
        _radio = CreateButton("Radio", VoiceChatHudState.AndroidRadioSprite, new Color32(255, 207, 82, 255));
        var hint = VoiceUiKit.Text("Hint", _shell.RootRect, "Drag the controls or tap anywhere to place them.",
            26f, VoiceUiKit.TextMuted, TextAlignmentOptions.Left);
        hint.rectTransform.Anchor(Vector2.zero, Vector2.zero, Vector2.zero);
        hint.rectTransform.sizeDelta = new Vector2(780f, 98f);
        hint.rectTransform.anchoredPosition = new Vector2(44f, 26f);
        _cancel = new VoiceUiKit.ActionButton(_shell.RootRect, "Cancel", 180f, 98f,
            Width - 460f, 124f - Height, VoiceUiKit.ButtonKind.Secondary, Close, maxLabelSize: 28f);
        _save = new VoiceUiKit.ActionButton(_shell.RootRect, "Save position", 220f, 98f,
            Width - 264f, 124f - Height, VoiceUiKit.ButtonKind.Primary, Save, maxLabelSize: 28f);
        LayoutPreview();
    }

    private RectTransform CreateButton(string name, string path, Color32 tint)
    {
        var button = VoiceUiKit.Panel(name, _preview, VoiceUiKit.PanelOuter, soft: true).rectTransform;
        var icon = VoiceUiKit.Rect("Icon", button).gameObject.AddComponent<Image>();
        icon.sprite = VoiceChatHudState.LoadSprite(path, highQuality: true);
        icon.raycastTarget = false;
        icon.color = tint;
        icon.preserveAspect = true;
        icon.rectTransform.Anchor(Vector2.one * 0.13f, Vector2.one * 0.87f, Vector2.one * 0.5f);
        icon.rectTransform.sizeDelta = Vector2.zero;
        icon.rectTransform.anchoredPosition = Vector2.zero;
        return button;
    }

    private void Save()
    {
        _settings.SaveButtonPosition(_position);
        Close();
    }

    private void LayoutPreview()
    {
        _shell.RootRect.localScale = Vector3.one * VoiceUiKit.MobileFit(Width, Height);
        _shell.SetLayoutOffset(Vector2.zero);
        var safe = VoiceChatHudState.AndroidPreviewSafePixels;
        if (safe.Width <= 0f || safe.Height <= 0f) return;
        float fit = Mathf.Min((Width - 88f) / safe.Width, (Height - 244f) / safe.Height);
        var size = new Vector2(safe.Width * fit, safe.Height * fit);
        if (_safe.Width == size.x && _safe.Height == size.y &&
            _radio.gameObject.activeSelf == VoiceChatHudState.AndroidRadioVisible) return;
        _safe = new VoiceHudRect(-size.x / 2f, -size.y / 2f, size.x, size.y);
        _preview.sizeDelta = size;
        _frame.sizeDelta = size + Vector2.one * 6f;
        UpdateControls();
    }

    private void UpdateControls()
    {
        bool radio = VoiceChatHudState.AndroidRadioVisible;
        _layout = new VoiceHudLayout(_safe, _position.X, _position.Y,
            _settings.VoiceControlsLayout.Value, _settings.OverlayScale.Value, radio,
            _settings.CompactMode.Value, _settings.MicMode.Value == VoiceMicMode.PushToTalk);
        Place(_launcher, _layout.Launcher);
        Place(_mic, _layout.Mic);
        Place(_speaker, _layout.Speaker);
        Place(_radio, _layout.Radio);
        Place(_selection.rectTransform, _layout.Group, 12f);
        _selection.color = _dragging ? VoiceUiKit.Accent : VoiceUiKit.AccentMiddle;

        static void Place(RectTransform control, VoiceHudRect rect, float extra = 0f)
        {
            control.gameObject.SetActive(rect.Width > 0f);
            if (rect.Width <= 0f) return;
            control.anchoredPosition = new Vector2(rect.CenterX, rect.CenterY);
            float scale = extra > 0f ? 1f : VoiceHudLayout.FaceScale;
            control.sizeDelta = new Vector2(rect.Width * scale + extra, rect.Height * scale + extra);
        }
    }

    private void Update()
    {
        if (_shell.Root == null || Input.GetKeyDown(KeyCode.Escape))
        {
            Close();
            return;
        }
        LayoutPreview();
        if (DragPreview()) return;
        _shell.TickHeader();
        if (!IsOpen) return;
        _cancel.Tick(Time.unscaledDeltaTime);
        if (IsOpen) _save.Tick(Time.unscaledDeltaTime);
    }

    private bool DragPreview()
    {
        int count = Input.touchCount;
        if (count > 1 || !Application.isFocused) _waitForRelease = true;
        if (_waitForRelease || (_dragging && _finger >= 0 && count == 0))
        {
            if (_dragging)
            {
                _position = _beforeDrag;
                _dragging = false;
                UpdateControls();
            }
            _waitForRelease = count != 0;
            return true;
        }

        var touch = count == 1 ? Input.GetTouch(0) : default;
        bool began = count == 1 ? touch.phase == TouchPhase.Began : VoiceUiKit.PointerDown;
        if (!_dragging && !began) return false;
        int finger = count == 1 ? touch.fingerId : -1;
        if (_dragging && finger == _finger && count == 1 && touch.phase == TouchPhase.Stationary) return true;
        Vector2 screen = count == 1 ? touch.position : (Vector2)Input.mousePosition;
        bool located = RectTransformUtility.ScreenPointToLocalPointInRectangle(_preview, screen, null, out var point);
        if (!_dragging)
        {
            if (!located || !VoiceHudLayout.Contains(_safe, point.x, point.y)) return false;
            _dragging = true;
            _finger = finger;
            _beforeDrag = _position;
            _offset = _layout.GrabOffset(point.x, point.y);
        }
        if (!located || finger != _finger || (count == 1 && touch.phase == TouchPhase.Canceled))
        {
            _dragging = false;
            _position = _beforeDrag;
            _waitForRelease = count != 0;
        }
        else
        {
            _dragging = count == 1 ? touch.phase != TouchPhase.Ended : VoiceUiKit.PointerHeld;
            _position = VoiceHudLayout.Drag(_safe, point.x, point.y, _offset);
        }
        UpdateControls();
        return true;
    }
}
#endif
