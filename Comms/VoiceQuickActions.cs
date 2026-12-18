using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace VoiceChatPlugin.VoiceChat;

internal sealed class VoiceQuickActions
{
    internal readonly RectTransform Root;
    private readonly Canvas _canvas;
    private readonly Image _launcher;
    private readonly Image _icon;
    private readonly Sprite _muted;
    private readonly Sprite _deafened;
    private readonly Image _pausedMic;
    private readonly RectTransform _popup;
    private const int MaxRows = VoiceQuickAction.Settings - VoiceQuickAction.Mute + 1;
    private readonly Image[] _rows = new Image[MaxRows];
    private readonly TextMeshProUGUI[] _labels = new TextMeshProUGUI[MaxRows];
    private VoiceHudLayout _layout;
    private VoiceGamePhase _phase;
    private VoiceQuickGesture _gesture;
    private int _rowCount;
    private bool _joinedVoice;
    private bool _visible;
    private int _releasedFrame = -1;

    internal VoiceHudPoint? DragPosition => _gesture.Dragging ? _gesture.Position : null;
    internal VoiceHudRect Popup => _gesture.Expanded ? _layout.QuickActions(_rowCount) : default;

    internal VoiceQuickActions()
    {
        _muted = VoiceChatHudState.LoadSprite("VoiceChatPlugin.Resources.MicOff.png", true);
        _deafened = VoiceChatHudState.LoadSprite("VoiceChatPlugin.Resources.SpeakerOff.png", true);
        _canvas = VoiceUiKit.Canvas;
        Root = VoiceUiKit.Rect("VC_QuickActions", VoiceUiKit.CanvasRect);
        Root.Anchor(Vector2.zero, Vector2.one, Vector2.one * 0.5f);
        Root.sizeDelta = Vector2.zero;
        _launcher = VoiceUiKit.Panel("Launcher", Root, VoiceUiKit.PanelOuter, soft: true);
        _icon = VoiceUiKit.Rect("Mic", _launcher.transform).gameObject.AddComponent<Image>();
        _icon.rectTransform.Anchor(Vector2.one * 0.12f, Vector2.one * 0.88f, Vector2.one * 0.5f);
        _icon.rectTransform.sizeDelta = Vector2.zero;
        _icon.preserveAspect = true;
        _icon.raycastTarget = false;
        _pausedMic = VoiceUiKit.Rect("PausedMic", _launcher.transform).gameObject.AddComponent<Image>();
        _pausedMic.rectTransform.Anchor(new Vector2(0.02f, 0.25f), new Vector2(0.50f, 0.75f), Vector2.one * 0.5f);
        _pausedMic.rectTransform.sizeDelta = Vector2.zero;
        _pausedMic.preserveAspect = true;
        _pausedMic.raycastTarget = false;
        _pausedMic.sprite = _muted;
        _pausedMic.enabled = false;
        _popup = VoiceUiKit.Panel("Actions", Root, VoiceUiKit.PanelOuter).rectTransform;
        for (int i = 0; i < _rows.Length; i++)
        {
            var action = VoiceQuickAction.Mute + i;
            var row = VoiceUiKit.Panel(action.ToString(), _popup, VoiceUiKit.CardSurface);
            _rows[i] = row;
            var rt = row.rectTransform;
            rt.Anchor(Vector2.zero, Vector2.right, new Vector2(0.5f, 0f));
            rt.sizeDelta = new Vector2(-10f, 80f);
            rt.anchoredPosition = new Vector2(0f, (MaxRows - 1 - i) * 88f + 4f);
            var label = VoiceUiKit.Text("Label", row.transform, "", 27f, VoiceUiKit.TextPrimary,
                TextAlignmentOptions.Left, FontStyles.Bold);
            label.rectTransform.Anchor(Vector2.zero, Vector2.one, Vector2.one * 0.5f);
            label.rectTransform.offsetMin = new Vector2(22f, 0f);
            label.rectTransform.offsetMax = new Vector2(-12f, 0f);
            _labels[i] = label;
            if (action is VoiceQuickAction.Mixer or VoiceQuickAction.Settings)
            {
                var arrow = VoiceUiKit.ChevronIcon(row.rectTransform, false, 26f, VoiceUiKit.TextMuted);
                arrow.rectTransform.anchorMin = arrow.rectTransform.anchorMax = new Vector2(1f, 0.5f);
                arrow.rectTransform.anchoredPosition = new Vector2(-25f, 0f);
            }
        }
        _labels[2].text = "Player volumes";
        _labels[4].text = "Voice settings";
        _popup.gameObject.SetActive(false);
    }

    internal bool BlocksPointer
    {
        get
        {
            if (!_visible) return false;
            if (_gesture.Pressed != VoiceQuickAction.None || _releasedFrame == Time.frameCount) return true;
#if ANDROID
            for (int i = 0; i < Input.touchCount; i++)
            {
                var touch = Input.GetTouch(i);
                if (touch.phase == TouchPhase.Began &&
                    _gesture.Hit(_layout, _rowCount, touch.position.x, touch.position.y) != VoiceQuickAction.None)
                    return true;
            }
#endif
            if (!Input.GetMouseButtonDown(0)) return false;
            var point = Input.mousePosition;
            return _gesture.Hit(_layout, _rowCount, point.x, point.y) != VoiceQuickAction.None;
        }
    }

    internal void Hide()
    {
        _gesture = default;
        if (!_visible) return;
        _visible = false;
        if (Root != null) Root.gameObject.SetActive(false);
    }

    internal void Tick(VoiceHudLayout layout, bool pushToTalk, float opacity)
    {
        var phase = VoiceSceneState.ResolvePhase();
        int count = VoiceQuickGesture.RowCount(VoiceMembership.MediaEnabled, pushToTalk);
        if (_rowCount != count || _joinedVoice != VoiceMembership.JoinedVoice || _phase != phase ||
            _layout.Safe.Width != layout.Safe.Width || _layout.Safe.Height != layout.Safe.Height ||
            _layout.Radio.Width != layout.Radio.Width || Input.GetKeyDown(KeyCode.Escape))
            _gesture = default;
        _phase = phase;
        _rowCount = count;
        _joinedVoice = VoiceMembership.JoinedVoice;
        _layout = layout;
        if (!_visible)
        {
            Root.gameObject.SetActive(true);
            _visible = true;
        }
        ReadPointer();
        if (VoiceUiKit.AnyPanelOpen)
        {
            Hide();
            return;
        }
        if (!_visible) return;
        bool mediaEnabled = VoiceMembership.MediaEnabled;
        Draw(opacity, mediaEnabled && VoiceChatHudState.IsMuted, mediaEnabled && VoiceChatHudState.IsSpeakerMuted);
    }

    private void ReadPointer()
    {
#if ANDROID
        int touches = Input.touchCount;
        if (touches > 0 || (_gesture.Pressed != VoiceQuickAction.None && _gesture.Finger != -1))
        {
            for (int i = 0; i < touches; i++)
            {
                var touch = Input.GetTouch(i);
                var point = touch.position;
                if (_gesture.Pressed == VoiceQuickAction.None && touch.phase == TouchPhase.Began)
                    _gesture.Begin(_layout, _rowCount, touch.fingerId, point.x, point.y);
                if (_gesture.Pressed == VoiceQuickAction.None || touch.fingerId != _gesture.Finger) continue;
                if (touch.phase == TouchPhase.Canceled) _gesture = default;
                else if (touch.phase == TouchPhase.Ended) Release(point);
                else if (touch.phase == TouchPhase.Moved) _gesture.Move(_layout, point.x, point.y);
                return;
            }
            if (_gesture.Pressed != VoiceQuickAction.None) _gesture = default;
            return;
        }
#endif
        Vector2 mouse = Input.mousePosition;
        if (Input.GetMouseButtonDown(0)) _gesture.Begin(_layout, _rowCount, -1, mouse.x, mouse.y);
        if (_gesture.Pressed == VoiceQuickAction.None) return;
        if (Input.GetMouseButtonUp(0)) Release(mouse);
        else if (Input.GetMouseButton(0)) _gesture.Move(_layout, mouse.x, mouse.y);
        else _gesture = default;
    }

    private void Release(Vector2 point)
    {
        _releasedFrame = Time.frameCount;
        switch (_gesture.End(_layout, _rowCount, point.x, point.y))
        {
            case VoiceQuickAction.Move:
                VoiceSettings.Instance?.SaveButtonPosition(_gesture.Position);
                break;
            case VoiceQuickAction.Mute:
                VoiceChatHudState.ToggleMutePublic();
                break;
            case VoiceQuickAction.Deafen:
                VoiceChatHudState.ToggleSpeakerPublic();
                break;
            case VoiceQuickAction.Mixer:
                VoiceUiKit.SwallowClick();
                VoiceVolumeMenu.Show();
                break;
            case VoiceQuickAction.Membership:
                VoiceUiKit.SwallowClick();
                VoiceMembership.SetJoinedVoice(!_joinedVoice);
                break;
            case VoiceQuickAction.Settings:
                VoiceUiKit.SwallowClick();
                VoiceSettingsPanel.Show();
                break;
        }
    }

    private void Draw(float opacity, bool muted, bool deafened)
    {
        float units = 1f / _canvas.scaleFactor;
        var launcher = _layout.Launcher;
        bool held = _gesture.Pressed == VoiceQuickAction.Launcher;
        _launcher.rectTransform.anchoredPosition = Center(launcher);
        _launcher.rectTransform.sizeDelta = Vector2.one * (launcher.Width * units * VoiceHudLayout.FaceScale);
        _launcher.color = new Color(0.09f, 0.09f, 0.09f, held || _gesture.Expanded ? 1f : opacity);
        if (_pausedMic.enabled != deafened)
        {
            _pausedMic.enabled = deafened;
            _icon.rectTransform.anchorMin = deafened ? new Vector2(0.50f, 0.25f) : Vector2.one * 0.12f;
            _icon.rectTransform.anchorMax = deafened ? new Vector2(0.98f, 0.75f) : Vector2.one * 0.88f;
        }
        if (deafened) _pausedMic.color = VoiceChatHudState.MutedMicColor(muted);
        _icon.sprite = deafened ? _deafened : muted ? _muted : VoiceUiBranding.Logo();
        _icon.color = muted || deafened ? new Color(1f, 0.45f, 0.45f) : Color.white;
        if (_popup.gameObject.activeSelf != _gesture.Expanded) _popup.gameObject.SetActive(_gesture.Expanded);
        if (!_gesture.Expanded) return;
        var popup = Popup;
        const float height = 88f;
        _popup.anchoredPosition = Center(popup);
        _popup.sizeDelta = new Vector2(height * 3.55f, height * _rowCount);
        _popup.localScale = Vector3.one * (units * popup.Height / (height * _rowCount));
        _labels[0].text = muted ? "Unmute mic" : "Mute mic";
        _labels[1].text = deafened ? "Undeafen" : "Deafen";
        _labels[3].text = _joinedVoice ? "Leave voice" : "Join voice";
        for (int i = 0; i < MaxRows; i++)
        {
            bool visible = i >= MaxRows - _rowCount;
            if (_rows[i].gameObject.activeSelf != visible) _rows[i].gameObject.SetActive(visible);
            if (visible)
                _rows[i].color = _gesture.Pressed == VoiceQuickAction.Mute + i ? VoiceUiKit.ControlHover : VoiceUiKit.CardSurface;
        }

        Vector2 Center(VoiceHudRect rect) => new Vector2(rect.CenterX, rect.CenterY) * units - Root.rect.size * 0.5f;
    }
}
