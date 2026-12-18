using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace VoiceChatPlugin.VoiceChat;

internal sealed class CommsChipButton
{
#if ANDROID
    private const float Width = 364f;
    private const float Height = 92f;
    private const float LabelSize = 28f;
    private const float EyebrowSize = 21f;
#else
    private const float Width = 340f;
    private const float Height = 80f;
    private const float LabelSize = 25f;
    private const float EyebrowSize = 19f;
#endif

    public GameObject? Root;
    private RectTransform? _rootRt;
    private Image _surface = null!;
    private Image _border = null!;
    private Image _chevron = null!;
    private TextMeshProUGUI _label = null!;
    private TextMeshProUGUI _eyebrow = null!;
    private bool _highlighted;

    private Vector2 _position;
    private float _scale = 1f;
    private float _baseScale = 1f;
    private float _appearT = 1f;
    private bool _pressedLast;
    private int _shownFrame;

    private Action _onClick = static () => { };
    private Func<bool> _menuAlive = static () => true;
    private Func<bool> _gate = static () => true;

    public bool Built => Root != null;
    public bool Visible => Root != null && Root.activeInHierarchy;
    private RectTransform? InputTarget => Visible && _rootRt != null && _menuAlive() && _gate() &&
        !VoiceUiKit.AnyPanelOpen ? _rootRt : null;
    public bool CursorOver => InputTarget is { } target && VoiceUiKit.Contains(target);
#if ANDROID
    internal bool ContainsScreenPoint(Vector2 point)
        => InputTarget is { } target && RectTransformUtility.RectangleContainsScreenPoint(target, point, null);
#endif

    public void Build(string eyebrowText, string labelText,
        Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot, Vector2 pos,
        Action onClick, Func<bool> menuAlive, Func<bool> gate, float baseScale = 1f)
    {
        if (Root != null) return;

        _onClick = onClick;
        _menuAlive = menuAlive;
        _gate = gate;
        _baseScale = baseScale;
        _position = pos;

        var rt = VoiceUiKit.Rect("PerfectComms_Chip", VoiceUiKit.Canvas.transform);
        rt.Anchor(anchorMin, anchorMax, pivot);
        rt.sizeDelta = new Vector2(Width, Height);
        rt.anchoredPosition = pos;
        Root = rt.gameObject;
        _rootRt = rt;

        _border = rt.gameObject.AddComponent<Image>();
        _border.sprite = VoiceUiKit.Rounded();
        _border.type = Image.Type.Sliced;
        _border.Round(VoiceUiKit.RadiusCard);
        _border.color = VoiceUiKit.Divider;
        _border.raycastTarget = false;

        _surface = VoiceUiKit.Panel("Inner", rt, VoiceUiKit.PanelInner).Round(VoiceUiKit.RadiusCard - 1f);
        _surface.rectTransform.Anchor(Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f));
        _surface.rectTransform.offsetMin = Vector2.one;
        _surface.rectTransform.offsetMax = -Vector2.one;

        var logo = VoiceUiKit.Rect("Logo", rt).gameObject.AddComponent<Image>();
        logo.sprite = VoiceUiBranding.Logo();
        logo.preserveAspect = true;
        logo.raycastTarget = false;
        logo.rectTransform.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f));
        logo.rectTransform.sizeDelta = new Vector2(40f, 40f);
        logo.rectTransform.anchoredPosition = new Vector2(12f, 0f);

        _label = VoiceUiKit.Text("Label", rt, labelText, LabelSize,
            VoiceUiKit.TextBright, TextAlignmentOptions.Left, FontStyles.Bold);
        _label.overflowMode = TextOverflowModes.Ellipsis;
        _label.rectTransform.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f));
        _label.enableAutoSizing = true;
        _label.fontSizeMax = LabelSize;
        _label.fontSizeMin = LabelSize - 4f;
        _label.rectTransform.sizeDelta = new Vector2(Width - 92f, 36f);
        _label.rectTransform.anchoredPosition = new Vector2(60f, 14f);

        _eyebrow = VoiceUiKit.Text("Eyebrow", rt, eyebrowText, EyebrowSize,
            VoiceUiKit.TextMuted, TextAlignmentOptions.Left);
        _eyebrow.overflowMode = TextOverflowModes.Ellipsis;
        _eyebrow.rectTransform.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f));
        _eyebrow.enableAutoSizing = true;
        _eyebrow.fontSizeMax = EyebrowSize;
        _eyebrow.fontSizeMin = EyebrowSize - 2f;
        _eyebrow.rectTransform.sizeDelta = new Vector2(Width - 92f, 28f);
        _eyebrow.rectTransform.anchoredPosition = new Vector2(60f, -17f);

        _chevron = VoiceUiKit.ChevronIcon(rt, false, 22f, VoiceUiKit.TextMuted);
        _chevron.rectTransform.Anchor(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(0.5f, 0.5f));
        _chevron.rectTransform.anchoredPosition = new Vector2(-18f, 0f);
        _highlighted = false;

        ApplyLayout();
        Root.SetActive(false);
    }

    public void ShowWithPop()
    {
        if (Root == null || !_menuAlive() || !_gate() || VoiceUiKit.BlockGameInput) return;
        _appearT = 0f;
        _scale = 1f;
        _pressedLast = Input.GetMouseButton(0);
        _shownFrame = Time.frameCount;
        ApplyLayout();
        Root.SetActive(true);
    }

    public void Hide()
    {
        _pressedLast = Input.GetMouseButton(0);
        if (Root != null) Root.SetActive(false);
    }

    public void Tick()
    {
        if (Root == null) return;
        if (!_menuAlive() || !_gate() || VoiceUiKit.BlockGameInput)
        {
            if (Root.activeSelf) Hide();
            return;
        }
        if (!Root.activeSelf) ShowWithPop();
        if (!Root.activeInHierarchy) return;

        bool held = Input.GetMouseButton(0);
        if (_appearT < 1f) _appearT = Mathf.Min(1f, _appearT + Time.unscaledDeltaTime / 0.16f);
        ApplyLayout();
        bool over = CursorOver;
        bool press = over && held;
        float blend = 1f - Mathf.Exp(-20f * Time.unscaledDeltaTime);
        if (_highlighted != over)
        {
            _highlighted = over;
            _surface.color = over ? VoiceUiKit.Accent : VoiceUiKit.PanelInner;
            _border.color = over ? VoiceUiKit.Accent : VoiceUiKit.Divider;
            _label.color = over ? VoiceUiKit.OnAccent : VoiceUiKit.TextBright;
            _eyebrow.color = _chevron.color = over ? VoiceUiKit.OnAccent : VoiceUiKit.TextMuted;
        }
        _scale = Mathf.Lerp(_scale, press ? 0.985f : 1f, blend);

        bool click = VoiceUiKit.PointerDown && over && !_pressedLast && Time.frameCount > _shownFrame;
#if ANDROID
        _pressedLast = _pressedLast && held;
#else
        _pressedLast = held;
#endif
        if (click)
        {
            VoiceUiKit.SwallowClick();
            try { _onClick(); }
            catch (Exception e) { VoiceDiagnostics.DebugWarning($"[PerfectComms] Chip click failed: {e.Message}"); }
        }
    }

    private void ApplyLayout()
    {
        if (_rootRt == null) return;
        Rect canvas = VoiceUiKit.CanvasRect.rect;
        Rect safe = canvas;
        Rect screenSafe = Screen.safeArea;
        if (Screen.width > 0 && Screen.height > 0 && screenSafe.width > 0f && screenSafe.height > 0f)
        {
            safe = Rect.MinMaxRect(
                canvas.xMin + screenSafe.xMin / Screen.width * canvas.width,
                canvas.yMin + screenSafe.yMin / Screen.height * canvas.height,
                canvas.xMin + screenSafe.xMax / Screen.width * canvas.width,
                canvas.yMin + screenSafe.yMax / Screen.height * canvas.height);
        }
        float margin = Mathf.Min(16f, Mathf.Min(safe.width, safe.height) * 0.1f);
        float fit = Mathf.Min(_baseScale,
            Mathf.Min((safe.width - margin * 2f) / Width, (safe.height - margin * 2f) / Height));
        var pivot = _rootRt.pivot;
        float anchorX = canvas.xMin + canvas.width *
            Mathf.Lerp(_rootRt.anchorMin.x, _rootRt.anchorMax.x, pivot.x);
        float anchorY = canvas.yMin + canvas.height *
            Mathf.Lerp(_rootRt.anchorMin.y, _rootRt.anchorMax.y, pivot.y);
        float x = Mathf.Clamp(anchorX + _position.x,
            safe.xMin + margin + Width * fit * pivot.x,
            safe.xMax - margin - Width * fit * (1f - pivot.x));
        float y = Mathf.Clamp(anchorY + _position.y,
            safe.yMin + margin + Height * fit * pivot.y,
            safe.yMax - margin - Height * fit * (1f - pivot.y));
        _rootRt.anchoredPosition = new Vector2(x - anchorX, y - anchorY);
        float appear = 1f - Mathf.Pow(1f - _appearT, 3f);
        float scale = fit * _scale * Mathf.Lerp(0.98f, 1f, appear);
        _rootRt.localScale = new Vector3(scale, scale, 1f);
    }
}
