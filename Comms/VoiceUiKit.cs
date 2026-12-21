using System;
using System.Collections.Generic;
#if !STARLIGHT
using Il2CppInterop.Runtime;
#endif
using Il2CppInterop.Runtime.Injection;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace VoiceChatPlugin.VoiceChat;

internal sealed class VoiceUiDriver : MonoBehaviour
{
    private static bool _registered;

    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        ClassInjector.RegisterTypeInIl2Cpp<VoiceUiDriver>();
    }

    public VoiceUiDriver(IntPtr ptr) : base(ptr) { }

    void Update()
    {
        VoiceUiKit.Tick();
    }

#if STARLIGHT
    void LateUpdate()
    {
        VoiceUiKit.FitRoundedImages();
    }
#endif
}

internal static partial class VoiceUiKit
{
    public static readonly Color32 Accent         = new(250, 250, 248, 255);
    public static readonly Color32 AccentMiddle   = new(100, 100, 100, 255);
    public static readonly Color32 AccentSoft     = new(255, 255, 255, 68);
    public static readonly Color32 AccentFaint    = new(255, 255, 255, 26);
    public static readonly Color32 AccentGlow     = new(255, 255, 255, 12);
    public static readonly Color32 PanelOuter     = new(14, 14, 14, 255);
    public static readonly Color32 PanelInner     = new(25, 25, 25, 255);
    public static readonly Color32 PanelShadow    = new(0, 0, 0, 128);
    public static readonly Color32 Divider        = new(68, 68, 68, 255);
    public static readonly Color32 TextPrimary    = Accent;
    public static readonly Color32 TextBright     = Accent;
    public static readonly Color32 TextMuted      = new(212, 212, 210, 255);
    public static readonly Color32 TextFaint      = new(187, 187, 185, 255);
#if ANDROID
    private const float ButtonSize = 25f;
    private const float ButtonMinSize = 19f;
    private const float ValueSize = 26f;
    private const float SliderThickness = 10f;
#else
    private const float ButtonSize = 22f;
    private const float ButtonMinSize = 17f;
    private const float ValueSize = 28f;
    private const float SliderThickness = 6f;
    internal static bool PointerDown => Input.GetMouseButtonDown(0);
    internal static bool RowDown => PointerDown;
    internal static bool PointerHeld => Input.GetMouseButton(0);
    private static bool Pressing => PointerHeld;
    private static Vector2 PointerPosition => Input.mousePosition;
#endif
    public static readonly Color32 TrackBg        = new(113, 113, 113, 255);
    public static readonly Color32 ControlBg      = new(53, 53, 53, 255);
    public static readonly Color32 ControlHover   = new(78, 78, 78, 255);
    public static readonly Color32 RowHover       = new(255, 255, 255, 18);
    public static readonly Color32 ToggleOffTrack = new(64, 64, 64, 255);
    public static readonly Color32 CloseHover     = new(166, 46, 49, 255);
    public static readonly Color32 Danger         = new(255, 129, 129, 255);
    public static readonly Color32 DangerDim      = new(90, 34, 38, 255);
    public static readonly Color32 Clear          = new(0, 0, 0, 0);
    public static readonly Color32 AccentHover    = new(227, 227, 225, 255);
    public static readonly Color32 AccentPressed  = new(199, 199, 197, 255);
    public static readonly Color32 OnAccent       = new(21, 21, 21, 255);
    public static readonly Color32 CardSurface    = new(34, 34, 34, 255);
    public static readonly Color32 SegmentWell    = ControlBg;
    public static readonly Color32 SegmentSelected = Accent;

    public const float RadiusPanel = 9f;
    public const float RadiusCard = 6f;
    public const float RadiusControl = 6f;
    public const float RadiusField = 4f;
    public const float Capsule = float.PositiveInfinity;

    private static readonly Color32 LevelMeterGreen  = new(77, 217, 107, 240);
    private static readonly Color32 LevelMeterYellow = new(242, 214, 64, 240);
    private static readonly Color32 LevelMeterRed    = new(245, 64, 56, 240);
    private const float LevelMeterRelease = 1.6f;

    private static readonly Dictionary<uint, Sprite> _solid = new();
    private static Sprite? _rounded;
    private static Sprite? _roundedSoft;
    private static Sprite? _glow;
    private static TMP_FontAsset? _font;
    private static GameObject? _canvasRoot;
    private static Canvas? _canvas;
    private static RectTransform? _tooltipRoot;
    private static CanvasGroup? _tooltipGroup;
    private static TextMeshProUGUI? _tooltipText;
    private static bool _tooltipRequested;

    public static readonly Color32 Backdrop = new(0, 0, 0, 150);

    public static bool AnyPanelOpen =>
        VoiceFirstRunSetup.IsOpen || VoiceSettingsPanel.IsOpen ||
        HostSettingsPanel.IsOpen || VoiceVolumeMenu.IsOpen || VoiceLobbyBrowserUi.IsOpen;

    internal static void ClosePersistentPanels(string reason, bool preserveHeldTransmitInputs)
    {
        // These panels live on the persistent overlay canvas, so scene destruction cannot close
        // them for us. A modal that was actually open remains a privacy boundary even during a
        // continuous EndGame/lobby handoff; every panel also releases holds when it opens, and this
        // snapshot keeps the close path independently fail-closed.
        bool releaseHeldTransmitInputs =
            global::VoiceChatPlugin.VoiceSceneInputPolicy.ShouldReleaseHeldTransmitInputs(
                preserveHeldTransmitInputs,
                AnyPanelOpen);
        try { VoiceFirstRunSetup.ForceClose(); } catch { }
        try { VoiceSettingsPanel.ForceClose(); } catch { }
        try { HostSettingsPanel.ForceClose(); } catch { }
        try { VoiceVolumeMenu.ForceClose(); } catch { }
        try { VoiceLobbyBrowserUi.ForceClose(); } catch { }
        try
        {
            if (releaseHeldTransmitInputs)
                VoiceChatPatches.ReleaseHeldTransmitInputs();
        }
        catch { }
        try
        {
            VoiceDiagnostics.Log(
                "voice.ui.panels_closed",
                $"reason={reason} transmitHolds={(releaseHeldTransmitInputs ? "released" : "preserved")}");
        }
        catch { }
    }

    private static bool _swallowActive;
    private static bool _swallowSawRelease;
    private static int _swallowFrame = -1000;
    private const int SwallowMaxFrames = 20;
    public static void SwallowClick()
    {
        _swallowActive = true;
        _swallowSawRelease = false;
        _swallowFrame = Time.frameCount;
#if ANDROID
        _pointerConsumed = true;
        _helpOpen = false;
#endif
    }
    private static bool SwallowBlocking => _swallowActive && Time.frameCount - _swallowFrame < SwallowMaxFrames;
    public static bool BlockGameInput => AnyPanelOpen || SwallowBlocking;
    private static void UpdateSwallow()
    {
        if (!_swallowActive) return;
        if (Time.frameCount - _swallowFrame >= SwallowMaxFrames) { _swallowActive = false; return; }
        if (Input.GetMouseButton(0)) return;
        if (_swallowSawRelease) _swallowActive = false;
        else _swallowSawRelease = true;
    }

    private static int _tickFrame = -1;

    public static void Tick()
    {
        int frame = Time.frameCount;
        if (frame == _tickFrame) return;
        _tickFrame = frame;
#if ANDROID
        ReadPanelTouch(frame);
#endif
        UpdateSwallow();
        if (AnyPanelOpen)
        {
            // Modal input capture is authoritative for the whole frame. This also handles a panel
            // opened after KeyboardJoystick.Update, preventing a one-frame PTT/radio leak.
            try { VoiceChatPatches.ReleaseHeldTransmitInputs(); } catch { }
        }
        BeginTooltipFrame();

        try { VoiceOptionsMenuEntry.TickButton(); VoiceHostMenuEntry.TickHostButton(); } catch (Exception e) { VoiceChatPlugin.VoiceChatPluginMain.Logger.LogWarning("[PC-UI] TickButton threw: " + e.Message); }
        try { VoiceFirstRunSetup.Tick(); } catch (Exception e) { VoiceChatPlugin.VoiceChatPluginMain.Logger.LogWarning("[PC-UI] VoiceFirstRunSetup.Tick threw: " + e.Message); }
        try { VoiceSettingsPanel.Tick(); } catch (Exception e) { VoiceChatPlugin.VoiceChatPluginMain.Logger.LogWarning("[PC-UI] VoiceSettingsPanel.Tick threw: " + e.Message); }
        try { HostSettingsPanel.Tick(); } catch (Exception e) { VoiceChatPlugin.VoiceChatPluginMain.Logger.LogWarning("[PC-UI] HostSettingsPanel.Tick threw: " + e.Message); }
        try { VoiceVolumeMenu.Tick(); } catch (Exception e) { VoiceChatPlugin.VoiceChatPluginMain.Logger.LogWarning("[PC-UI] VoiceVolumeMenu.Tick threw: " + e.Message); }
        try { VoiceLobbyBrowserUi.Update(); } catch (Exception e) { VoiceChatPlugin.VoiceChatPluginMain.Logger.LogWarning("[PC-UI] VoiceLobbyBrowserUi.Update threw: " + e.Message); }
        global::VoiceChatPlugin.PerfectCommsUpdateNotifier.TickUi();
#if WINDOWS
        try { VoiceHelperBlockedNotice.TickUi(); } catch (Exception e) { VoiceChatPlugin.VoiceChatPluginMain.Logger.LogWarning("[PC-UI] VoiceHelperBlockedNotice.TickUi threw: " + e.Message); }
#endif
        EndTooltipFrame();
    }

    private static void BeginTooltipFrame()
    {
#if ANDROID
        _tooltipRequested = _helpOpen;
#else
        _tooltipRequested = false;
#endif
    }

    private static void EndTooltipFrame()
    {
        if (_tooltipRoot == null || _tooltipGroup == null) return;
        if (!_tooltipRequested)
        {
            _tooltipGroup.alpha = 0f;
            _tooltipRoot.gameObject.SetActive(false);
            return;
        }

        _tooltipRoot.SetAsLastSibling();
    }

    internal static void RequestTooltip(
        string title,
        string description,
        bool plainTextDescription = false)
    {
        if (string.IsNullOrWhiteSpace(description)) return;
#if ANDROID
        if (!PointerDown) return;
#endif
        EnsureTooltip();
        if (_tooltipRoot == null || _tooltipGroup == null || _tooltipText == null) return;

        _tooltipRequested = true;
        _tooltipRoot.gameObject.SetActive(true);
        _tooltipGroup.alpha = 1f;
        string body = plainTextDescription
            ? $"<noparse>{description}</noparse>"
            : description;
        _tooltipText.text = string.IsNullOrWhiteSpace(title)
            ? body
            : $"<b>{title}</b>\n<size=90%><color=#E2E2E0>{body}</color></size>";

#if ANDROID
        PlaceTouchHelp();
#else
        var canvasRect = CanvasRect.rect;
        float width = Mathf.Min(620f, canvasRect.width - 32f);
        _tooltipRoot.sizeDelta = new Vector2(width, 80f);
        _tooltipText.ForceMeshUpdate();
        float height = Mathf.Clamp(_tooltipText.preferredHeight + 32f, 76f, canvasRect.height - 32f);
        _tooltipRoot.sizeDelta = new Vector2(width, height);

        if (!LocalPoint(CanvasRect, out var mouse)) return;
        float halfW = _tooltipRoot.sizeDelta.x * 0.5f;
        float halfH = _tooltipRoot.sizeDelta.y * 0.5f;
        float x = mouse.x + 22f + halfW;
        if (x + halfW > canvasRect.xMax - 12f)
            x = mouse.x - 22f - halfW;
        float y = mouse.y - 18f - halfH;
        if (y - halfH < canvasRect.yMin + 12f)
            y = mouse.y + 18f + halfH;
        x = Mathf.Clamp(x, canvasRect.xMin + halfW + 12f, canvasRect.xMax - halfW - 12f);
        y = Mathf.Clamp(y, canvasRect.yMin + halfH + 12f, canvasRect.yMax - halfH - 12f);
        _tooltipRoot.anchoredPosition = new Vector2(x, y);
#endif
    }

    private static void EnsureTooltip()
    {
        EnsureCanvas();
        if (_tooltipRoot != null && _tooltipGroup != null && _tooltipText != null) return;

        _tooltipRoot = Rect("PerfectComms_Tooltip", Canvas.transform);
        _tooltipRoot.Anchor(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
        _tooltipRoot.sizeDelta = new Vector2(420f, 80f);

        var shadow = GlowImage("TooltipShadow", _tooltipRoot, new Color32(0, 0, 0, 165));
        shadow.rectTransform.Anchor(Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f));
        shadow.rectTransform.offsetMin = new Vector2(-18f, -22f);
        shadow.rectTransform.offsetMax = new Vector2(18f, 14f);

        var backgroundRt = Rect("TooltipBackground", _tooltipRoot);
        backgroundRt.Anchor(Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f));
        backgroundRt.offsetMin = Vector2.zero;
        backgroundRt.offsetMax = Vector2.zero;
        var background = backgroundRt.gameObject.AddComponent<Image>();
        background.sprite = Rounded();
        background.type = Image.Type.Sliced;
        background.Round(RadiusControl);
        background.color = ControlBg;
        background.raycastTarget = false;

        var accent = Panel("TooltipAccent", _tooltipRoot, Accent, true);
        accent.rectTransform.Anchor(new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0f, 0.5f));
        accent.rectTransform.sizeDelta = new Vector2(3f, -20f);
        accent.rectTransform.anchoredPosition = new Vector2(7f, 0f);

        _tooltipText = Text("TooltipText", _tooltipRoot, "", 26f,
            TextPrimary, TextAlignmentOptions.TopLeft);
        _tooltipText.enableWordWrapping = true;
        _tooltipText.overflowMode = TextOverflowModes.Ellipsis;
        _tooltipText.rectTransform.Anchor(Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f));
        _tooltipText.rectTransform.offsetMin = new Vector2(20f, 14f);
        _tooltipText.rectTransform.offsetMax = new Vector2(-16f, -14f);

        _tooltipGroup = _tooltipRoot.gameObject.AddComponent<CanvasGroup>();
        _tooltipGroup.interactable = false;
        _tooltipGroup.blocksRaycasts = false;
        _tooltipGroup.alpha = 0f;
        _tooltipRoot.gameObject.SetActive(false);
    }

    public static void RaiseAbove(Transform panel, Transform? extra = null)
    {
        panel.SetAsLastSibling();
        if (extra != null) extra.SetAsLastSibling();
    }

    public static Canvas Canvas
    {
        get { EnsureCanvas(); return _canvas!; }
    }

    public static RectTransform CanvasRect
    {
        get { EnsureCanvas(); return _canvas!.GetComponent<RectTransform>(); }
    }

    public static void EnsureCanvas()
    {
        if (_canvasRoot != null && _canvas != null)
        {
            EnsureDriver();
            return;
        }
        _canvas = null;
        _canvasRoot = null;

        _canvasRoot = new GameObject("PerfectComms_UICanvas");
        Object.DontDestroyOnLoad(_canvasRoot);
        _canvasRoot.hideFlags |= HideFlags.DontUnloadUnusedAsset;
        _canvasRoot.layer = LayerMask.NameToLayer("UI");

        _canvas = _canvasRoot.AddComponent<Canvas>();
        _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        _canvas.sortingOrder = 1000;

        var scaler = _canvasRoot.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        scaler.matchWidthOrHeight = 0.5f;

        _canvasRoot.AddComponent<GraphicRaycaster>();
#if !STARLIGHT
        if (!_fitHooked)
        {
            // Runs before UGUI rebuilds meshes, so sizes assigned after a Round() call are fitted
            // in the same frame, including Canvas.ForceUpdateCanvases.
            Canvas.add_preWillRenderCanvases(
                DelegateSupport.ConvertDelegate<Canvas.WillRenderCanvases>(new Action(FitRoundedImages)));
            _fitHooked = true;
        }
#endif
        EnsureDriver();
    }

    public static void EnsureDriver()
    {
        if (_canvasRoot == null) return;
        if (!_canvasRoot.activeSelf) _canvasRoot.SetActive(true);
        VoiceUiDriver.Register();
        var driver = _canvasRoot.GetComponent<VoiceUiDriver>();
        if (driver == null)
            driver = _canvasRoot.AddComponent<VoiceUiDriver>();
        if (!driver.enabled) driver.enabled = true;
    }

    // Unity scales a sliced border that exceeds its rect independently per axis, which turned
    // capsules into ovals and thin tracks into spindles. Every rounded Image declares its radius
    // here and its pixelsPerUnitMultiplier is refitted so the border never exceeds half the short
    // side.
    private static readonly Dictionary<int, (Image image, float radius)> _roundedImages = new();
    private static readonly List<int> _deadRounded = new();
    private const float CanvasReferencePixelsPerUnit = 100f;
#if !STARLIGHT
    private static bool _fitHooked;
#endif

    public static Image Round(this Image image, float radius = Capsule)
    {
        _roundedImages[image.GetInstanceID()] = (image, radius);
        FitRadius(image, radius);
        return image;
    }

    private static void FitRadius(Image image, float radius)
    {
        var sprite = image.sprite;
        if (sprite == null || sprite.border.x <= 0f) return;
        var size = image.rectTransform.rect.size;
        // A bar that starts empty (zero width) still has a known height: fit to that.
        float shortSide = size.x <= 0.01f ? size.y : size.y <= 0.01f ? size.x : Mathf.Min(size.x, size.y);
        float r = Mathf.Min(radius, shortSide * 0.5f);
        if (r <= 0.01f) return;
        float multiplier = sprite.border.x * CanvasReferencePixelsPerUnit / sprite.pixelsPerUnit / r;
        if (Mathf.Abs(image.pixelsPerUnitMultiplier - multiplier) > 0.001f)
            image.pixelsPerUnitMultiplier = multiplier;
    }

    internal static void FitRoundedImages()
    {
        foreach (var entry in _roundedImages)
        {
            var (image, radius) = entry.Value;
            if (image == null) { _deadRounded.Add(entry.Key); continue; }
            if (image.isActiveAndEnabled) FitRadius(image, radius);
        }
        foreach (int id in _deadRounded) _roundedImages.Remove(id);
        _deadRounded.Clear();
    }

    public static Sprite Solid(Color32 c)
    {
        uint key = ((uint)c.r << 24) | ((uint)c.g << 16) | ((uint)c.b << 8) | c.a;
        if (_solid.TryGetValue(key, out var cached) && cached != null) return cached;
        var tex = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
        tex.SetPixel(0, 0, c);
        tex.Apply();
        var sprite = Sprite.Create(tex, new Rect(0, 0, 1, 1), new Vector2(0.5f, 0.5f),
            100f, 0, SpriteMeshType.FullRect);
        sprite.hideFlags |= HideFlags.HideAndDontSave;
        _solid[key] = sprite;
        return sprite;
    }

    public static Sprite Rounded(bool soft = false)
    {
        if (soft && _roundedSoft != null) return _roundedSoft;
        if (!soft && _rounded != null) return _rounded;

        const int s = 64;
        int rad = soft ? 32 : 16;
        var tex = new Texture2D(s, s, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
        for (int y = 0; y < s; y++)
        for (int x = 0; x < s; x++)
        {
            float a = 1f;
            int cx = x < rad ? rad : (x > s - 1 - rad ? s - 1 - rad : x);
            int cy = y < rad ? rad : (y > s - 1 - rad ? s - 1 - rad : y);
            if (cx != x || cy != y)
            {
                float d = Mathf.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                a = Mathf.Clamp01(rad - d + 0.5f);
            }
            tex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
        }
        tex.Apply();
        var sprite = Sprite.Create(tex, new Rect(0, 0, s, s), new Vector2(0.5f, 0.5f), s, 0,
            SpriteMeshType.FullRect, new Vector4(rad, rad, rad, rad));
        sprite.hideFlags |= HideFlags.HideAndDontSave;
        if (soft) _roundedSoft = sprite; else _rounded = sprite;
        return sprite;
    }

    public static Sprite Glow()
    {
        if (_glow != null) return _glow;
        const int s = 64;
        float half = (s - 1) * 0.5f;
        var tex = new Texture2D(s, s, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
        for (int y = 0; y < s; y++)
        for (int x = 0; x < s; x++)
        {
            float dx = Mathf.Abs(x - half) / half;
            float dy = Mathf.Abs(y - half) / half;
            float d = Mathf.Sqrt(dx * dx + dy * dy);
            float a = Mathf.Clamp01(1f - d);
            a = a * a;
            tex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
        }
        tex.Apply();
        var sprite = Sprite.Create(tex, new Rect(0, 0, s, s), new Vector2(0.5f, 0.5f), s, 0,
            SpriteMeshType.FullRect, new Vector4(24, 24, 24, 24));
        sprite.hideFlags |= HideFlags.HideAndDontSave;
        _glow = sprite;
        return sprite;
    }

    public static Image GlowImage(string name, Transform parent, Color32 color)
    {
        var rt = Rect(name, parent);
        var img = rt.gameObject.AddComponent<Image>();
        img.sprite = Glow();
        img.type = Image.Type.Sliced;
        img.color = color;
        img.raycastTarget = false;
        return img;
    }

    public static TMP_FontAsset? GameFont()
    {
        if (_font == null && HudManager.InstanceExists)
        {
            foreach (var t in HudManager.Instance.GetComponentsInChildren<TextMeshPro>(true))
                if (t != null && t.font != null) { _font = t.font; break; }
        }
        if (_font == null)
        {
            foreach (var t in Object.FindObjectsOfType<TextMeshPro>())
                if (t != null && t.font != null) { _font = t.font; break; }
        }
        if (_font == null) _font = TMP_Settings.defaultFontAsset;
        return VoiceUiBranding.Font(_font);
    }

    public static RectTransform Rect(string name, Transform parent)
    {
        var go = new GameObject(name);
        go.layer = LayerMask.NameToLayer("UI");
        var rt = go.AddComponent<RectTransform>();
        rt.SetParent(parent, false);
        return rt;
    }

    public static RectTransform Anchor(this RectTransform rt, Vector2 min, Vector2 max, Vector2 pivot)
    {
        rt.anchorMin = min;
        rt.anchorMax = max;
        rt.pivot = pivot;
        return rt;
    }

    public static Image Panel(string name, Transform parent, Color32 color, bool rounded = true, bool soft = false)
    {
        var rt = Rect(name, parent);
        var img = rt.gameObject.AddComponent<Image>();
        img.sprite = rounded ? Rounded(soft) : Solid(Color.white);
        if (rounded) img.type = Image.Type.Sliced;
        img.color = color;
        img.raycastTarget = false;
        return rounded ? img.Round(soft ? Capsule : RadiusCard) : img;
    }

    public static TextMeshProUGUI Text(string name, Transform parent, string content, float size,
        Color32 color, TextAlignmentOptions align, FontStyles style = FontStyles.Normal)
    {
        var rt = Rect(name, parent);
        var tmp = rt.gameObject.AddComponent<TextMeshProUGUI>();
        var font = GameFont();
        if (font != null) tmp.font = font;
        tmp.text = content;
        tmp.fontSize = size;
        tmp.color = color;
        tmp.alignment = align;
        tmp.fontStyle = style;
        tmp.richText = true;
        tmp.enableWordWrapping = false;
        tmp.raycastTarget = false;
        tmp.overflowMode = TextOverflowModes.Overflow;
        return tmp;
    }

    public static Image ChevronIcon(RectTransform parent, bool pointsLeft, float size, Color32 color)
    {
        var icon = Rect("Chevron", parent).gameObject.AddComponent<Image>();
        icon.sprite = VoiceUiBranding.Chevron();
        icon.preserveAspect = true;
        icon.color = color;
        icon.raycastTarget = false;
        icon.rectTransform.Anchor(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
        icon.rectTransform.sizeDelta = new Vector2(size, size);
        if (pointsLeft) icon.rectTransform.localScale = new Vector3(-1f, 1f, 1f);
        return icon;
    }

    public static bool Contains(RectTransform rt)
    {
        if (rt == null) return false;
#if ANDROID
        return ContainsPointer(rt);
#else
        return RectTransformUtility.RectangleContainsScreenPoint(rt, Input.mousePosition, null);
#endif
    }

    public static bool LocalPoint(RectTransform rt, out Vector2 local)
    {
        return RectTransformUtility.ScreenPointToLocalPointInRectangle(
            rt, PointerPosition, null, out local);
    }

    public static float AppearScale(float t)
    {
        float remaining = 1f - Mathf.Clamp01(t);
        return 1f - 0.05f * remaining * remaining * remaining;
    }

    public static Color32 Lerp(Color32 a, Color32 b, float t)
    {
        t = Mathf.Clamp01(t);
        return new Color32(
            (byte)Mathf.Lerp(a.r, b.r, t),
            (byte)Mathf.Lerp(a.g, b.g, t),
            (byte)Mathf.Lerp(a.b, b.b, t),
            (byte)Mathf.Lerp(a.a, b.a, t));
    }

    public enum ButtonKind
    {
        Primary,
        Secondary,
        Ghost,
    }

    public sealed class ActionButton
    {
        private readonly RectTransform _root;
        private readonly Image _surface;
        private readonly TextMeshProUGUI _label;
        private readonly ButtonKind _kind;
        private readonly Action _click;
        private readonly Func<bool> _enabled;
        private readonly RectTransform? _clip;

        public RectTransform Root => _root;

        public ActionButton(RectTransform parent, string text, float width, float height,
            float x, float y, ButtonKind kind, Action click, Func<bool>? enabled = null,
            float maxLabelSize = ButtonSize)
        {
            _kind = kind;
            _click = click;
            _enabled = enabled ?? (static () => true);
            _root = Rect("ActionButton", parent);
            _root.Anchor(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f));
            _root.sizeDelta = new Vector2(width, height);
            _root.anchoredPosition = new Vector2(x, y);
            for (Transform? ancestor = parent; ancestor != null; ancestor = ancestor.parent)
            {
                if (ancestor.GetComponent<RectMask2D>() == null) continue;
                _clip = ancestor.GetComponent<RectTransform>();
                break;
            }
            _surface = _root.gameObject.AddComponent<Image>();
            _surface.sprite = Rounded(true);
            _surface.type = Image.Type.Sliced;
            _surface.Round(RadiusControl);
            _surface.color = RestColor();
            _surface.raycastTarget = false;
            _label = Text("ButtonLabel", _root, text, maxLabelSize, LabelColor(),
                TextAlignmentOptions.Center, FontStyles.Bold);
            _label.characterSpacing = 0f;
            _label.richText = false;
            _label.enableAutoSizing = true;
            _label.fontSizeMax = maxLabelSize;
            _label.fontSizeMin = Mathf.Min(ButtonMinSize, maxLabelSize);
            _label.rectTransform.Anchor(Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f));
            _label.rectTransform.offsetMin = new Vector2(8f, 0f);
            _label.rectTransform.offsetMax = new Vector2(-8f, 0f);
        }

        public void SetText(string text)
        {
            if (_label.text != text) _label.text = text;
        }

        public bool IsPointerOver => _root != null && _root.gameObject.activeInHierarchy
            && _enabled() && (_clip == null || Contains(_clip)) && Contains(_root);

        public void Tick(float dt, bool allowInput = true)
        {
            if (_root == null || !_root.gameObject.activeInHierarchy) return;
            bool enabled = _enabled();
            bool over = enabled && (_clip == null || Contains(_clip)) && Contains(_root);
            bool down = over && Pressing;
            Color32 target = !enabled ? ToggleOffTrack : down ? PressedColor() : over ? HoverColor() : RestColor();
            _surface.color = Lerp(_surface.color, target, Mathf.Clamp01(dt * 15f));
            _label.color = Lerp(_label.color,
                enabled ? LabelColor() : TextFaint, Mathf.Clamp01(dt * 14f));
            float targetScale = down ? 0.98f : 1f;
            float scale = Mathf.Lerp(_root.localScale.x, targetScale, Mathf.Clamp01(dt * 18f));
            _root.localScale = new Vector3(scale, scale, 1f);
            if (allowInput && over && PointerDown)
            {
                SwallowClick();
                _click();
            }
        }

        private Color32 RestColor() => _kind switch
        {
            ButtonKind.Primary => Accent,
            ButtonKind.Ghost => Clear,
            _ => ControlBg,
        };
        private Color32 HoverColor() => _kind switch
        {
            ButtonKind.Primary => AccentHover,
            ButtonKind.Ghost => AccentFaint,
            _ => ControlHover,
        };
        private Color32 PressedColor() => _kind == ButtonKind.Primary ? AccentPressed : HoverColor();
        private Color32 LabelColor() => _kind == ButtonKind.Primary ? OnAccent : TextPrimary;
    }

    public sealed class PanelShell
    {
        public readonly GameObject Root;
        public readonly RectTransform RootRect;
        public readonly CanvasGroup Group;
        public readonly RectTransform HeaderRect;
        public readonly RectTransform RailRoot;
        public readonly RectTransform PaneRoot;
        public readonly RectTransform PaneClip;
        public readonly float Width;
        public readonly float Height;
        public readonly float RailWidth;
        public readonly float PaneWidth;
        public readonly float PaneHeight;

        private readonly Image _closeImg;
        private readonly RectTransform _closeRt;
        private readonly Image _closeBar1;
        private readonly Image _closeBar2;
        private float _closeScale = 1f;
        private readonly Action _onClose;
#if !ANDROID
        private readonly bool _guided;
        private readonly bool _clampToCanvas;
#endif
#if WINDOWS
        private readonly TextMeshProUGUI? _menuKey;
        private readonly TextMeshProUGUI? _pushToTalkKey;
        private readonly TextMeshProUGUI? _muteKey;
#endif
#if !ANDROID
        private bool _dragging;
        private Vector2 _dragOffset;
        private Vector2 _userPosition;
#endif
        private Vector2 _layoutOffset;

        public PanelShell(
            string objName,
            string title,
            float w,
            float h,
            Action onClose,
            bool rail = true,
            bool backdrop = true,
            bool guided = false,
            bool personalSettings = false,
            bool hostSettings = false,
            string? subtitle = null)
        {
            Width = w; Height = h;
            _onClose = onClose;
#if !ANDROID
            _guided = guided;
            _clampToCanvas = personalSettings || hostSettings || subtitle != null;
#endif
            bool settingsStyle = personalSettings || hostSettings;
            bool branded = settingsStyle || guided || subtitle != null;

            Root = Rect(objName, Canvas.transform).gameObject;
            RootRect = Root.GetComponent<RectTransform>();
            RootRect.Anchor(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
            RootRect.sizeDelta = new Vector2(w, h);
#if !ANDROID
            _userPosition = Vector2.zero;
#endif
            _layoutOffset = Vector2.zero;
            ApplyRootPosition();

            Group = Root.AddComponent<CanvasGroup>();

            if (backdrop)
            {
                var backdropRt = Rect("Backdrop", RootRect);
                backdropRt.Anchor(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
                backdropRt.sizeDelta = new Vector2(8000f, 8000f);
                backdropRt.anchoredPosition = Vector2.zero;
                backdropRt.SetAsFirstSibling();
                var backdropImg = backdropRt.gameObject.AddComponent<Image>();
                backdropImg.sprite = Solid(Color.white);
                backdropImg.color = Backdrop;
                backdropImg.raycastTarget = true;
            }

            var shadow = GlowImage("DropShadow", RootRect,
                guided ? new Color32(0, 0, 0, 112) : PanelShadow);
            shadow.rectTransform.Anchor(Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f));
            shadow.rectTransform.offsetMin = guided
                ? new Vector2(-26f, -30f)
                : new Vector2(-46f, -54f);
            shadow.rectTransform.offsetMax = guided
                ? new Vector2(26f, 22f)
                : new Vector2(46f, 38f);

            var surface = Panel("Surface", RootRect, PanelInner).Round(RadiusPanel);
            surface.rectTransform.Anchor(Vector2.zero, Vector2.one, Vector2.one * 0.5f);
            surface.rectTransform.offsetMin = Vector2.zero;
            surface.rectTransform.offsetMax = Vector2.zero;

            float headerH = branded ? 98f : 76f;
            float inset = 24f;
            if (settingsStyle)
            {
#if ANDROID
                headerH = AndroidPanelBounds.SettingsHeader;
#else
                headerH = 108f;
                inset = 40f;
#endif
            }
            HeaderRect = Rect("Header", RootRect);
            HeaderRect.Anchor(new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f));
            HeaderRect.sizeDelta = new Vector2(0f, headerH);
            HeaderRect.anchoredPosition = Vector2.zero;
            var headerDivider = Panel("HeaderDivider", HeaderRect, Divider, false);
            headerDivider.rectTransform.Anchor(new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f));
            headerDivider.rectTransform.sizeDelta = new Vector2(-2f * inset, 1.5f);
            headerDivider.rectTransform.anchoredPosition = new Vector2(0f, 0f);

            if (branded)
            {
                var logo = Rect("Logo", HeaderRect).gameObject.AddComponent<Image>();
                logo.sprite = VoiceUiBranding.Logo();
                logo.preserveAspect = true;
                logo.raycastTarget = false;
                logo.rectTransform.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f));
                const float logoSize = 52f;
                logo.rectTransform.sizeDelta = new Vector2(logoSize, logoSize);
                logo.rectTransform.anchoredPosition = new Vector2(inset, 0f);

                float textLeft = inset + logoSize + 12f;
                var brand = Text("Title", HeaderRect, "Perfect Comms", settingsStyle ? 34f : 30f,
                    TextBright, TextAlignmentOptions.Left, FontStyles.Bold);
                brand.rectTransform.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f));
                brand.rectTransform.sizeDelta = new Vector2(300f, 48f);
                brand.rectTransform.anchoredPosition = new Vector2(textLeft, settingsStyle ? 0f : 15f);
#if ANDROID
                brand.fontSize = 30f;
#endif
                if (!settingsStyle)
                {
                    var caption = Text("Subtitle", HeaderRect, subtitle ?? "First-time setup",
                        22f, TextMuted, TextAlignmentOptions.Left);
                    caption.rectTransform.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f));
                    caption.rectTransform.sizeDelta = new Vector2(420f, 32f);
                    caption.rectTransform.anchoredPosition = new Vector2(textLeft, -20f);
                }
                if (hostSettings)
                {
                    var scope = Text("Scope", HeaderRect, "Changes apply to everyone immediately.", 25f,
                        TextMuted, TextAlignmentOptions.Right);
                    scope.rectTransform.Anchor(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f));
                    scope.rectTransform.sizeDelta = new Vector2(620f, 42f);
                    scope.rectTransform.anchoredPosition = new Vector2(-inset - 118f, 0f);
                }
#if WINDOWS
                if (personalSettings)
                {
                    _menuKey = Text("MenuShortcut", HeaderRect, "", 24f, TextMuted, TextAlignmentOptions.Right);
                    _menuKey.rectTransform.Anchor(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f));
                    _menuKey.rectTransform.sizeDelta = new Vector2(760f, 42f);
                    _menuKey.rectTransform.anchoredPosition = new Vector2(-inset - 118f, 0f);
                }
#endif
            }
            else
            {
                var titleTmp = Text("Title", HeaderRect, title, 28f, TextBright,
                    TextAlignmentOptions.Left, FontStyles.Bold);
#if ANDROID
                titleTmp.fontSize = 36f;
#endif
                titleTmp.overflowMode = TextOverflowModes.Ellipsis;
                titleTmp.rectTransform.Anchor(new Vector2(0f, 0.5f), new Vector2(1f, 0.5f), new Vector2(0f, 0.5f));
                titleTmp.rectTransform.sizeDelta = new Vector2(-200f, headerH);
                titleTmp.rectTransform.anchoredPosition = new Vector2(38f, 0f);
            }

            _closeRt = Rect("Close", HeaderRect);
            _closeRt.Anchor(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f));
#if ANDROID
            float closeSize = branded ? 80f : 68f;
            _closeRt.sizeDelta = new Vector2(closeSize, closeSize);
#else
            _closeRt.sizeDelta = new Vector2(66f, 66f);
#endif
            _closeRt.anchoredPosition = new Vector2(-inset, 0f);
            _closeImg = _closeRt.gameObject.AddComponent<Image>();
            _closeImg.sprite = Rounded();
            _closeImg.type = Image.Type.Sliced;
            _closeImg.Round(RadiusControl);
            _closeImg.color = Clear;
            _closeImg.raycastTarget = false;
            _closeBar1 = CloseBar(_closeRt, 45f);
            _closeBar2 = CloseBar(_closeRt, -45f);

#if ANDROID
            float pad = hostSettings ? 15f : personalSettings ? AndroidPanelBounds.SettingsPadding : 20f;
            float bottomPad = pad;
            RailWidth = rail && !personalSettings ? 304f : 0f;
#else
            float pad = hostSettings ? 36f : personalSettings ? 22f : 20f;
            float bottomPad = pad;
            RailWidth = rail ? (hostSettings ? 400f : personalSettings ? 360f : Mathf.Round(w * 0.25f)) : 0f;
#endif
            float clipPad = settingsStyle ? 0f : 8f;
            RailRoot = Rect("Rail", RootRect);
            RailRoot.Anchor(new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0f, 0.5f));
            RailRoot.offsetMin = Vector2.zero;
            RailRoot.offsetMax = new Vector2(RailWidth, -headerH);
#if ANDROID
            if (personalSettings)
            {
                RailRoot.Anchor(new Vector2(0f, 1f), Vector2.one, new Vector2(0.5f, 1f));
                RailRoot.offsetMin = new Vector2(332f, -headerH + 4f);
                RailRoot.offsetMax = new Vector2(-116f, -4f);
            }
            else
#endif
            if (rail)
            {
                var railDiv = Panel("RailDivider", RootRect, Divider, false);
                railDiv.rectTransform.Anchor(Vector2.zero, new Vector2(0f, 1f), Vector2.zero);
                railDiv.rectTransform.offsetMin = new Vector2(RailWidth, bottomPad);
                railDiv.rectTransform.offsetMax = new Vector2(RailWidth + 1.5f, -headerH - pad);
                var heading = Text("RailHeading", RootRect, hostSettings ? "Host settings" : "Voice settings",
                    27f, TextFaint, TextAlignmentOptions.Left);
                heading.rectTransform.Anchor(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f));
                heading.rectTransform.sizeDelta = new Vector2(RailWidth - inset - 16f, 46f);
                heading.rectTransform.anchoredPosition = new Vector2(inset + 8f, -headerH - pad);
#if WINDOWS
                if (personalSettings)
                {
                    _pushToTalkKey = Shortcut(RailRoot, "Push to talk", 90f);
                    _muteKey = Shortcut(RailRoot, "Mute mic", 46f);
                }
#endif
            }

            PaneWidth = w - RailWidth - pad * 2f;
            PaneHeight = h - headerH - pad - bottomPad;

            PaneClip = Rect("PaneClip", RootRect);
            PaneClip.Anchor(Vector2.zero, Vector2.one, Vector2.one * 0.5f);
            PaneClip.offsetMin = new Vector2(RailWidth + pad + clipPad, bottomPad + clipPad);
            PaneClip.offsetMax = new Vector2(-pad - clipPad, -headerH - pad - clipPad);
            PaneClip.gameObject.AddComponent<RectMask2D>();

            PaneRoot = Rect("PaneContent", PaneClip);
            PaneRoot.Anchor(new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f));
            PaneRoot.offsetMin = new Vector2(0f, 0f);
            PaneRoot.offsetMax = new Vector2(0f, 0f);
            PaneRoot.sizeDelta = new Vector2(0f, 0f);
            PaneRoot.anchoredPosition = Vector2.zero;
        }

#if WINDOWS
        private static TextMeshProUGUI Shortcut(Transform rail, string title, float y)
        {
            var label = Text("ShortcutLabel", rail, title, 22f, TextMuted, TextAlignmentOptions.Left);
            label.rectTransform.Anchor(Vector2.zero, Vector2.zero, new Vector2(0f, 0.5f));
            label.rectTransform.sizeDelta = new Vector2(136f, 34f);
            label.rectTransform.anchoredPosition = new Vector2(40f, y);
            var key = Text("ShortcutKey", rail, "", 22f, TextPrimary, TextAlignmentOptions.Right, FontStyles.Bold);
            key.enableAutoSizing = true;
            key.fontSizeMin = 17f;
            key.fontSizeMax = 22f;
            key.overflowMode = TextOverflowModes.Ellipsis;
            key.rectTransform.Anchor(new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(1f, 0.5f));
            key.rectTransform.sizeDelta = new Vector2(148f, 34f);
            key.rectTransform.anchoredPosition = new Vector2(-28f, y);
            return key;
        }

        public void RefreshShortcuts()
        {
            if (_menuKey == null) return;
            _menuKey.text = "Voice settings: " + VoiceChatKeybinds.OpenVoiceMenu.Label;
            _pushToTalkKey!.text = VoiceChatKeybinds.PushToTalk.Label;
            _muteKey!.text = VoiceChatKeybinds.ToggleMute.Label;
        }
#endif

        private static Image CloseBar(RectTransform parent, float angle)
        {
            var rt = Rect("CloseBar", parent);
            rt.Anchor(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
#if ANDROID
            rt.sizeDelta = new Vector2(34f, 5f);
#else
            rt.sizeDelta = new Vector2(42f, 3.4f);
#endif
            rt.anchoredPosition = Vector2.zero;
            rt.localRotation = Quaternion.Euler(0f, 0f, angle);
            var img = rt.gameObject.AddComponent<Image>();
            img.sprite = Rounded(true);
            img.type = Image.Type.Sliced;
            img.Round();
            img.color = TextMuted;
            img.raycastTarget = false;
            return img;
        }

        public void TickHeader()
        {
#if WINDOWS
            if (_pushToTalkKey != null && _pushToTalkKey.isTextTruncated && Contains(_pushToTalkKey.rectTransform))
                RequestTooltip("Push to talk", _pushToTalkKey.text);
            if (_muteKey != null && _muteKey.isTextTruncated && Contains(_muteKey.rectTransform))
                RequestTooltip("Mute mic", _muteKey.text);
#endif
            bool overClose = Contains(_closeRt);
            _closeImg.color = Lerp(_closeImg.color, overClose ? CloseHover : Clear, 0.3f);
            var barColor = Lerp(_closeBar1.color, overClose ? TextBright : TextMuted, 0.3f);
            _closeBar1.color = barColor;
            _closeBar2.color = barColor;
            _closeScale = Mathf.Lerp(_closeScale, overClose ? 1.06f : 1f, 0.3f);
            _closeRt.localScale = new Vector3(_closeScale, _closeScale, 1f);

#if ANDROID
            if (overClose && PointerDown) _onClose();
#else
            if (Input.GetMouseButtonDown(0))
            {
                if (overClose) { _onClose(); return; }
                if (!_guided && Contains(HeaderRect) && LocalPoint(CanvasRect, out var lp))
                {
                    _dragging = true;
                    _dragOffset = _userPosition - lp;
                }
            }
            else if (Input.GetMouseButton(0) && _dragging)
            {
                if (LocalPoint(CanvasRect, out var lp))
                {
                    _userPosition = lp + _dragOffset;
                    ApplyRootPosition();
                }
            }
            else
            {
                _dragging = false;
            }
#endif
        }

#if ANDROID
        public void CancelDrag()
        {
            Gesture.Cancel();
            _swipeClip = null;
        }
#else
        public void CancelDrag() => _dragging = false;
#endif

        public void SetLayoutOffset(Vector2 offset)
        {
            _layoutOffset = offset;
            ApplyRootPosition();
        }

        private void ApplyRootPosition()
        {
            if (RootRect != null)
            {
#if ANDROID
                var bounds = MobileBounds;
                RootRect.anchoredPosition = new Vector2(bounds.CenterX, bounds.CenterY) + _layoutOffset;
#else
                if (_clampToCanvas)
                {
                    Rect canvas = CanvasRect.rect;
                    float limitX = Mathf.Max(0f, (canvas.width - Width * RootRect.localScale.x) * 0.5f - Mathf.Abs(_layoutOffset.x) - 24f);
                    float limitY = Mathf.Max(0f, (canvas.height - Height * RootRect.localScale.y) * 0.5f - 24f);
                    _userPosition.x = Mathf.Clamp(_userPosition.x, -limitX, limitX);
                    _userPosition.y = Mathf.Clamp(_userPosition.y, -limitY, limitY);
                }
                RootRect.anchoredPosition = _userPosition + _layoutOffset;
#endif
            }
        }
    }

    public sealed class CategoryRail
    {
        private sealed class Item
        {
            public RectTransform Root = null!;
            public Image Hover = null!;
            public TextMeshProUGUI Label = null!;
            public Image? Icon;
            public Image? Chevron;
            public float Y;

            public void SetForeground(Color color)
            {
                Label.color = color;
                if (Icon != null) Icon.color = color;
            }
        }

        private readonly List<Item> _items = new();
        private int _selected;
        public int Selected => _selected;
        public Action<int>? OnSelect;

        private RectTransform? _scrollView;
        private RectTransform? _scrollContent;
        private RectTransform? _scrollbar;
        private RectTransform? _scrollThumb;
        private Image? _scrollThumbImage;
        private float _contentHeight;
        private float _scroll;
        private readonly VoiceSettingsScrollPolicy.SmoothScroller _smoothScroll = new();
        private bool _scrollbarDragging;
        private float _scrollbarDragOffset;
        private const float RowH = 96f;
#if ANDROID
        private const float Inset = 20f;
        private const float FontSize = 29f;
        private const float CategoryFontSize = 27f;
        private const float IconSize = 28f;
        private const float IconGap = 9f;
        private const float HeadingH = 68f;
#else
        private const float Inset = 28f;
        private const float FontSize = 39f;
        private const float CategoryFontSize = 37f;
        private const float IconSize = 36f;
        private const float IconGap = 12f;
        private const float HeadingH = 90f;
#endif
        private const float ItemH = RowH - 12f;

        public void Build(RectTransform railRoot, float railWidth, string[] labels,
            (int index, string title)[]? sections = null,
            VoiceSettingsCategory[]? categories = null,
            bool scrollable = false,
            string[]? hostIcons = null)
        {
            var parent = railRoot;
#if ANDROID
            bool horizontal = categories != null;
            float tabWidth = horizontal ? railRoot.rect.width / labels.Length : 0f;
#endif
            if (scrollable)
            {
                _scrollView = Rect("RailClip", railRoot);
                _scrollView.Anchor(Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f));
                _scrollView.offsetMin = new Vector2(0f, 8f);
                _scrollView.offsetMax = new Vector2(0f, -HeadingH);
                _scrollView.gameObject.AddComponent<RectMask2D>();
                _scrollContent = Rect("RailContent", _scrollView);
                _scrollContent.Anchor(new Vector2(0f, 1f), Vector2.one, new Vector2(0.5f, 1f));
                _scrollContent.sizeDelta = Vector2.zero;
                parent = _scrollContent;
            }
            float y = scrollable ? -4f : -HeadingH;
            for (int i = 0; i < labels.Length; i++)
            {
                if (sections != null)
                {
                    foreach (var section in sections)
                    {
                        if (section.index != i) continue;
                        BuildSection(parent, section.title, y);
                        y -= 60f;
                        break;
                    }
                }

                var hit = Rect("CategoryHit", parent);
                hit.Anchor(new Vector2(0f, 1f), Vector2.one, new Vector2(0.5f, 1f));
                hit.sizeDelta = new Vector2(-2f * Inset, RowH);
                hit.anchoredPosition = new Vector2(0f, y);
                var hover = Panel("Cat_" + labels[i], hit, Clear);
                var rt = hover.rectTransform;
                rt.Anchor(Vector2.zero, Vector2.one, Vector2.one * 0.5f);
                rt.sizeDelta = new Vector2(0f, ItemH - RowH);
                rt.anchoredPosition = Vector2.zero;

                string caption = categories == null ? labels[i]
                    : categories[i] == VoiceSettingsCategory.Hud ? "HUD" : categories[i].ToString();
                var sprite = categories != null ? VoiceUiBranding.CategoryIcon(categories[i])
                    : hostIcons != null && i < hostIcons.Length ? VoiceUiBranding.CategoryIcon(hostIcons[i]) : null;
                bool hasIcon = sprite is not null;
                float fontSize = hasIcon ? CategoryFontSize : FontSize;
                var label = Text("Label", rt, caption, fontSize, TextMuted, TextAlignmentOptions.Left);
                label.richText = false;
                label.enableWordWrapping = scrollable && !hasIcon;
                label.overflowMode = TextOverflowModes.Ellipsis;
                label.enableAutoSizing = true;
                label.fontSizeMax = fontSize;
                label.fontSizeMin = 21f;
                float left = hasIcon ? 18f : 22f;
                float right = hasIcon ? 48f : 60f;
                Image? chevron = null;
#if ANDROID
                if (horizontal)
                {
                    hit.Anchor(Vector2.zero, Vector2.zero, Vector2.zero);
                    hit.sizeDelta = new Vector2(tabWidth, railRoot.rect.height);
                    hit.anchoredPosition = new Vector2(i * tabWidth, 0f);
                    rt.sizeDelta = new Vector2(-10f, -12f);
                    float contentWidth = IconSize + IconGap + label.GetPreferredValues(caption).x;
                    left = Mathf.Max(10f, (rt.rect.width - contentWidth) * 0.5f);
                    right = 10f;
                }
                else
#endif
                {
                    chevron = ChevronIcon(rt, false, 32f, OnAccent);
                    chevron.rectTransform.Anchor(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), Vector2.one * 0.5f);
                    chevron.rectTransform.anchoredPosition = new Vector2(-34f, 0f);
                }
                Image? icon = null;
                if (hasIcon)
                {
                    icon = Rect("CategoryIcon", rt).gameObject.AddComponent<Image>();
                    icon.sprite = sprite;
                    icon.preserveAspect = true;
                    icon.raycastTarget = false;
                    var centerLeft = new Vector2(0f, 0.5f);
                    icon.rectTransform.Anchor(centerLeft, centerLeft, centerLeft);
                    icon.rectTransform.sizeDelta = new Vector2(IconSize, IconSize);
                    icon.rectTransform.anchoredPosition = new Vector2(left, 0f);
                    left += IconSize + IconGap;
                }
                label.rectTransform.Anchor(Vector2.zero, Vector2.one, Vector2.one * 0.5f);
                label.rectTransform.offsetMin = new Vector2(left, 0f);
                label.rectTransform.offsetMax = new Vector2(-right, 0f);
                _items.Add(new Item { Root = hit, Hover = hover, Label = label, Icon = icon, Chevron = chevron, Y = y });
                y -= RowH;
            }
            _contentHeight = -y + 4f;
            if (scrollable)
            {
                _scrollbar = Rect("RailScrollbar", _scrollView!);
                _scrollbar.Anchor(new Vector2(1f, 0f), Vector2.one, new Vector2(1f, 0.5f));
                _scrollbar.sizeDelta = new Vector2(18f, -8f);
                _scrollbar.anchoredPosition = new Vector2(0f, 0f);
                var track = Panel("Track", _scrollbar, TrackBg, true, true);
                track.rectTransform.Anchor(Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f));
                track.rectTransform.offsetMin = new Vector2(7f, 0f);
                track.rectTransform.offsetMax = new Vector2(-7f, 0f);
                _scrollThumb = Rect("RailScrollThumb", _scrollbar);
                _scrollThumb.Anchor(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f));
                _scrollThumb.sizeDelta = new Vector2(18f, 30f);
                _scrollThumbImage = Panel("Thumb", _scrollThumb, TextMuted, true, true);
                _scrollThumbImage.rectTransform.Anchor(Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f));
                _scrollThumbImage.rectTransform.offsetMin = new Vector2(6f, 0f);
                _scrollThumbImage.rectTransform.offsetMax = new Vector2(-6f, 0f);
                ApplyScroll();
            }
            Apply();
        }

        public void Tick()
        {
            bool scrollbarInput = HandleScroll();
            bool withinClip = _scrollView == null || Contains(_scrollView);
            for (int i = 0; i < _items.Count; i++)
            {
                bool sel = i == _selected;
                var it = _items[i];
                bool over = !scrollbarInput && withinClip && Contains(it.Root);
                if (!sel)
                {
                    it.Hover.color = Lerp(it.Hover.color, over ? RowHover : Clear, 0.25f);
                    it.SetForeground(Lerp(it.Label.color, over ? TextPrimary : TextMuted, 0.25f));
                }
                if (!over) continue;
                if (!sel && PointerDown) Select(i);
                else if (it.Label.isTextTruncated)
                    RequestTooltip("", it.Label.text, plainTextDescription: true);
            }
        }

        public void Select(int idx)
        {
            if (_items.Count == 0) return;
            int selected = Mathf.Clamp(idx, 0, _items.Count - 1);
            if (selected == _selected) return;
            _selected = selected;
            if (_scrollView != null)
            {
                float top = -_items[_selected].Y;
                float bottom = top + RowH;
                if (top < _scroll + 4f) _scroll = top - 4f;
                else if (bottom > _scroll + _scrollView.rect.height - 4f)
                    _scroll = bottom - _scrollView.rect.height + 4f;
                _smoothScroll.Cancel(_scroll);
                ApplyScroll();
            }
            Apply();
            OnSelect?.Invoke(_selected);
        }

        public void CancelDrag()
        {
            _scrollbarDragging = false;
            _scrollbarDragOffset = 0f;
        }

        private float MaxScroll() => _scrollView == null ? 0f
            : VoiceSettingsScrollPolicy.MaxScroll(_contentHeight, _scrollView.rect.height);

        private void ApplyScroll()
        {
            if (_scrollView == null || _scrollContent == null || _scrollbar == null || _scrollThumb == null) return;
            float maxScroll = MaxScroll();
            _scroll = VoiceSettingsScrollPolicy.Clamp(_scroll, maxScroll);
            _scrollContent.anchoredPosition = new Vector2(0f, _scroll);
            bool visible = maxScroll > 0.5f;
            if (_scrollbar.gameObject.activeSelf != visible) _scrollbar.gameObject.SetActive(visible);
            if (!visible)
            {
                _scrollbarDragging = false;
                return;
            }
            float trackHeight = _scrollbar.rect.height;
            float thumbHeight = VoiceSettingsScrollPolicy.ThumbHeight(
                trackHeight, _scrollView.rect.height, _contentHeight, 30f);
            _scrollThumb.sizeDelta = new Vector2(18f, thumbHeight);
            _scrollThumb.anchoredPosition = new Vector2(0f,
                -VoiceSettingsScrollPolicy.ThumbTopFromScroll(_scroll, maxScroll, trackHeight, thumbHeight));
        }

        private void SetScrollFromThumbTop(float top)
        {
            if (_scrollbar == null || _scrollThumb == null) return;
            _scroll = VoiceSettingsScrollPolicy.ScrollFromThumbTop(
                top, MaxScroll(), _scrollbar.rect.height, _scrollThumb.rect.height);
            _smoothScroll.Cancel(_scroll);
            ApplyScroll();
        }

        private bool HandleScroll()
        {
            if (_scrollView == null || _scrollbar == null || _scrollThumb == null) return false;
#if ANDROID
            if (ScrollTouch(_scrollView, ref _scroll, MaxScroll()))
            {
                CancelDrag();
                _smoothScroll.Cancel(_scroll);
                ApplyScroll();
                return true;
            }
#endif
            _scroll = _smoothScroll.Step(_scroll, MaxScroll(), Time.unscaledDeltaTime);
            ApplyScroll();
            if (!_scrollbar.gameObject.activeSelf) return false;
            bool overBar = Contains(_scrollbar);
            bool overThumb = Contains(_scrollThumb);
            if (_scrollThumbImage != null)
                _scrollThumbImage.color = Lerp(_scrollThumbImage.color,
                    _scrollbarDragging ? Accent : overBar ? TextPrimary : TextMuted, 0.24f);
            if (_scrollbarDragging)
            {
                if (!PointerHeld) _scrollbarDragging = false;
                else if (LocalPoint(_scrollbar, out var local))
                    SetScrollFromThumbTop(_scrollbar.rect.yMax - local.y - _scrollbarDragOffset);
                return true;
            }
            if (overBar && PointerDown)
            {
                if (LocalPoint(_scrollbar, out var local))
                {
                    float top = _scrollbar.rect.yMax - local.y;
                    if (overThumb)
                    {
                        _scrollbarDragging = true;
                        _scrollbarDragOffset = top + _scrollThumb.anchoredPosition.y;
                    }
                    else SetScrollFromThumbTop(top - _scrollThumb.rect.height * 0.5f);
                }
                SwallowClick();
                return true;
            }
            if (Contains(_scrollView) && Mathf.Abs(Input.mouseScrollDelta.y) > 0.01f)
                _smoothScroll.Scroll(_scroll, -Input.mouseScrollDelta.y * RowH, MaxScroll());
            return overBar;
        }

        private void Apply()
        {
            for (int i = 0; i < _items.Count; i++)
            {
                var tab = _items[i];
                bool active = i == _selected;
                tab.Hover.color = active ? Accent : Clear;
                tab.SetForeground(active ? OnAccent : TextMuted);
                tab.Label.fontStyle = active ? FontStyles.Bold : FontStyles.Normal;
                if (tab.Chevron != null) tab.Chevron.enabled = active;
            }
        }

        private static void BuildSection(RectTransform railRoot, string title, float y)
        {
            var label = Text("RailSectionLabel", railRoot, title, 23f, TextFaint, TextAlignmentOptions.Left);
            label.rectTransform.Anchor(new Vector2(0f, 1f), Vector2.one, new Vector2(0f, 1f));
            label.rectTransform.sizeDelta = new Vector2(-2f * Inset, 52f);
            label.rectTransform.anchoredPosition = new Vector2(Inset + 8f, y - 4f);
        }
    }

    private static Sprite? _resetIcon;
    private static Sprite ResetIcon =>
        _resetIcon ??= VoiceChatHudState.LoadSprite("VoiceChatPlugin.Resources.VolumeResetIcon.png", highQuality: true);

    public abstract class Row
    {
        public RectTransform Root = null!;
        public Image? Hover;
        public TextMeshProUGUI Title = null!;
        private RectTransform? _helpRt;
        private Image? _helpBadge;
        private TextMeshProUGUI? _helpGlyph;
        private Func<bool>? _modified;
        private Action? _restore;
        private RectTransform? _resetHit;
        private Image? _resetGlyph;
        private bool _resetVisible;
        private RectTransform? _clip;
        private string? _helpText;
        private Color32 _hoverColor = RowHover;
        public float Height = 72f;
        protected float PaneW;
        public virtual void Tick(float dt) { }
        public virtual bool IsDragging => false;
        public virtual void OnMouseDown() { }
        public virtual void OnMouseDrag() { }
        public virtual void OnMouseUp() { }

        public const float EdgePad = 22f;
        public const float ColGap = 24f;
#if ANDROID
        public const float ValueColW = 134f;
        private const float HelpHit = 80f;
        private const float HelpBadge = 36f;
        private const float LabelSize = 28f;
        private const float LabelMinimum = 22f;
#else
        public const float ValueColW = 110f;
        private const float HelpHit = 40f;
        private const float HelpBadge = 27f;
        private const float LabelSize = 29f;
        private const float LabelMinimum = 21f;
#endif

        protected virtual float LabelColW => Mathf.Round(PaneW * 0.52f);
        protected virtual float CaptionHeight => Height;
        protected float ControlLeft => EdgePad + LabelColW + ColGap;
        protected float ControlRight => PaneW - EdgePad - ValueColW - ColGap;
        protected float ControlColW => Mathf.Max(1f, ControlRight - ControlLeft);

        protected bool PointerWithinClip => _clip == null || Contains(_clip);
        protected bool HelpHovered => _helpRt != null
            && _helpRt.gameObject.activeInHierarchy
            && PointerWithinClip
            && Contains(_helpRt)
#if ANDROID
            && Contains(Root)
#endif
            ;

        protected void BuildBase(
            RectTransform pane,
            string label,
            float width,
            float y,
            float height,
            string? helpText = null)
        {
            Height = height;
            PaneW = width;
            // Rows are usually direct children of PaneRoot, but setup groups them inside cards.
            // Resolve the real RectMask2D ancestor instead of assuming the immediate parent is
            // the clip; a zero-height intermediate page root otherwise disables hover/help hit
            // testing for every nested row.
            _clip = null;
            Transform? ancestor = pane;
            while (ancestor != null)
            {
                if (ancestor is RectTransform rt && rt.GetComponent<RectMask2D>() != null)
                {
                    _clip = rt;
                    break;
                }
                ancestor = ancestor.parent;
            }
            Root = Rect("Row", pane);
            Root.Anchor(new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f));
            Root.sizeDelta = new Vector2(0f, height);
            Root.anchoredPosition = new Vector2(0f, y);

            Hover = Panel("Hover", Root, Clear, true);
            Hover.rectTransform.Anchor(Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f));
            Hover.rectTransform.offsetMin = new Vector2(0f, 3f);
            Hover.rectTransform.offsetMax = new Vector2(0f, -3f);

            float size = height < 100f ? 21f : LabelSize;
            var title = Text("RowLabel", Root, label, size, TextPrimary, TextAlignmentOptions.Left, FontStyles.Bold);
            title.overflowMode = TextOverflowModes.Ellipsis;
            title.enableAutoSizing = true;
            title.fontSizeMax = size;
            title.fontSizeMin = height < 100f ? 18f : LabelMinimum;
            title.rectTransform.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f));
            title.rectTransform.sizeDelta = new Vector2(LabelColW, height);
            title.rectTransform.anchoredPosition = new Vector2(EdgePad, 0f);
            Title = title;

            if (!string.IsNullOrWhiteSpace(helpText))
                BuildHelp(helpText);
        }

        internal void PresentSetting(SettingPosition position, SettingKind kind, string? summary)
        {
            if (position.Indent > 0f)
            {
                Root.sizeDelta = new Vector2(-position.Indent, Height);
                Root.anchoredPosition = new Vector2(position.Indent * 0.5f, -position.Top);
            }
            if (kind == SettingKind.Banner) return;
            _hoverColor = kind == SettingKind.ActionHeading ? Clear : new Color32(255, 255, 255, 10);
            if (kind == SettingKind.ActionHeading)
                Root.sizeDelta = new Vector2(2f * EdgePad, Height);
            float size = kind switch
            {
                SettingKind.ActionHeading => 31f,
                SettingKind.Parent => 29f,
                SettingKind.CompactChild or SettingKind.Child or SettingKind.Grandchild => 23f,
                _ => 25f,
            };
#if ANDROID
            size = Mathf.Max(size, 26f);
#endif
            Title.fontSize = size;
            Title.fontSizeMax = size;
            LayoutTitleActions();
            if (summary != null && kind != SettingKind.CompactChild)
                ShowDescription(summary, true);
        }

        public void ShowDescription(string? summary = null, bool setting = false)
        {
            string? content = summary ?? _helpText;
            if (string.IsNullOrWhiteSpace(content)) return;
#if ANDROID
            const float fontSize = 22f;
#else
            float fontSize = setting ? 21f : Height < 100f ? 18f : 23f;
#endif
            float titleHeight = setting ? Title.fontSizeMax + 9f : Height < 100f ? 30f : 39f;
            float available = CaptionHeight - titleHeight;
            var description = Text("Description", Title.rectTransform, content, fontSize, setting ? TextFaint : TextMuted, TextAlignmentOptions.Left);
            description.richText = false;
            description.enableWordWrapping = true;
            description.overflowMode = TextOverflowModes.Ellipsis;
            description.rectTransform.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 1f));
            description.rectTransform.sizeDelta = new Vector2(LabelColW, available);
            float preferredHeight = Mathf.Ceil(description.preferredHeight);
            if (content == _helpText && _helpRt != null && preferredHeight <= available &&
                Title.GetPreferredValues(Title.text).x <= LabelColW)
            {
                _helpRt.gameObject.SetActive(false);
                Title.rectTransform.sizeDelta = new Vector2(LabelColW, titleHeight);
            }
            float descriptionHeight = Mathf.Min(available, preferredHeight + 4f);
            description.rectTransform.sizeDelta = new Vector2(LabelColW, descriptionHeight);
            description.rectTransform.anchoredPosition = new Vector2(0f, -titleHeight * 0.5f);
            Title.rectTransform.sizeDelta = new Vector2(Title.rectTransform.sizeDelta.x, titleHeight);
            float titleY = (Height - CaptionHeight + descriptionHeight) * 0.5f;
            Title.rectTransform.anchoredPosition = new Vector2(EdgePad, titleY);
            if (_helpRt != null && _helpBadge != null)
            {
                float shift = Mathf.Max(0f, titleY - (Height - HelpHit) * 0.5f);
                _helpRt.anchoredPosition = new Vector2(_helpRt.anchoredPosition.x, -shift);
                _helpBadge.rectTransform.anchoredPosition = new Vector2(0f, shift);
            }
        }

        private void BuildHelp(string helpText)
        {
            const float hitD = HelpHit;
            const float badgeD = HelpBadge;
            _helpText = helpText;

            _helpRt = Rect("Help", Title.rectTransform);
            _helpRt.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0.5f, 0.5f));
            _helpRt.sizeDelta = new Vector2(hitD, hitD);
            LayoutTitleActions();

            var badge = Rect("Badge", _helpRt);
            badge.Anchor(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
            badge.sizeDelta = new Vector2(badgeD, badgeD);
            _helpBadge = badge.gameObject.AddComponent<Image>();
            _helpBadge.sprite = Rounded(true);
            _helpBadge.type = Image.Type.Sliced;
            _helpBadge.Round();
            _helpBadge.color = ControlBg;
            _helpBadge.raycastTarget = false;

            _helpGlyph = Text("Glyph", badge, "?", HelpBadge * (2f / 3f), TextFaint,
                TextAlignmentOptions.Center, FontStyles.Bold);
            _helpGlyph.rectTransform.Anchor(Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f));
            _helpGlyph.rectTransform.offsetMin = Vector2.zero;
            _helpGlyph.rectTransform.offsetMax = Vector2.zero;
        }

        internal Row WithReset<T>(BepInEx.Configuration.ConfigEntry<T> entry, Action<T>? apply = null)
        {
            var original = (T)entry.DefaultValue;
            return WithReset(() => !EqualityComparer<T>.Default.Equals(entry.Value, original), () =>
            {
                if (apply != null) apply(original);
                else entry.Value = original;
            });
        }

        internal Row WithReset(Func<bool> modified, Action restore)
        {
            _modified = modified;
            _restore = restore;
            return this;
        }

        private void LayoutTitleActions()
        {
            bool help = _helpRt != null && _helpRt.gameObject.activeSelf;
            int count = (help ? 1 : 0) + (_resetVisible ? 1 : 0);
            const float gap = 6f;
            float width = count == 0 ? LabelColW : Mathf.Max(40f, LabelColW - count * HelpHit - gap);
            var title = Title.rectTransform;
            title.sizeDelta = new Vector2(width, title.sizeDelta.y);
            if (count == 0) return;
            float x = Mathf.Min(Title.GetPreferredValues(Title.text).x, width) + gap + HelpHit * 0.5f;
            if (help)
            {
                _helpRt!.anchoredPosition = new Vector2(x, _helpRt.anchoredPosition.y);
                x += HelpHit;
            }
            if (!_resetVisible) return;
            float shift = Mathf.Max(0f, title.anchoredPosition.y - (Height - HelpHit) * 0.5f);
            _resetHit!.anchoredPosition = new Vector2(x, -shift);
            _resetGlyph!.rectTransform.anchoredPosition = new Vector2(help ? -(HelpHit - HelpBadge) * 0.125f : 0f, shift);
        }

        private void TickReset(bool overRow)
        {
            bool show = _modified!();
            if (show != _resetVisible)
            {
                if (_resetHit == null)
                {
                    _resetHit = Rect("ResetToDefault", Title.rectTransform);
                    _resetHit.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), Vector2.one * 0.5f);
                    _resetHit.sizeDelta = new Vector2(HelpHit, HelpHit);
                    var glyph = Rect("ResetIcon", _resetHit);
                    glyph.Anchor(Vector2.one * 0.5f, Vector2.one * 0.5f, Vector2.one * 0.5f);
                    glyph.sizeDelta = new Vector2(HelpBadge, HelpBadge);
                    _resetGlyph = glyph.gameObject.AddComponent<Image>();
                    _resetGlyph.sprite = ResetIcon;
                    _resetGlyph.raycastTarget = false;
                    _resetGlyph.color = TextMuted;
                }
                _resetVisible = show;
                _resetHit.gameObject.SetActive(show);
                LayoutTitleActions();
            }
            if (!show) return;
            bool over = overRow && _resetHit!.gameObject.activeInHierarchy && Contains(_resetHit);
            _resetGlyph!.color = Lerp(_resetGlyph.color, over ? TextBright : TextMuted, 0.28f);
#if !ANDROID
            if (over) RequestTooltip(Title.text, "Reset to default");
#endif
        }

        internal void Press()
        {
            if (_resetVisible && PointerDown && _resetHit!.gameObject.activeInHierarchy && Contains(_resetHit))
            {
                RebindRow.CancelCaptureForExternalPointer();
                _restore!();
                if (this is StepperRow stepper) stepper.Refresh();
                return;
            }
            OnMouseDown();
        }

        protected void TickHover()
        {
            if (Hover == null) return;
            bool over = PointerWithinClip && Contains(Root);
            Hover.color = Lerp(Hover.color, over ? _hoverColor : Clear, 0.22f);
            TickHelp();
            if (_modified != null) TickReset(over);
        }

        private void TickHelp()
        {
            if (_helpRt == null || !_helpRt.gameObject.activeSelf || _helpBadge == null || _helpGlyph == null
                || string.IsNullOrWhiteSpace(_helpText)) return;
            bool over = HelpHovered;
            _helpBadge.color = Lerp(
                _helpBadge.color,
                over ? AccentFaint : ControlBg,
                0.28f);
            _helpGlyph.color = Lerp(
                _helpGlyph.color,
                over ? Accent : TextFaint,
                0.28f);
            var badge = _helpBadge.rectTransform;
            float scale = Mathf.Lerp(badge.localScale.x, over ? 1.08f : 1f, 0.3f);
            badge.localScale = new Vector3(scale, scale, 1f);
            if (over) RequestTooltip(Title.text, _helpText!);
        }
    }

#if WINDOWS
    public sealed class ObsRecordingStatusRow : Row
    {
        private TextMeshProUGUI _value = null!;
        private TextMeshProUGUI _message = null!;

        public const float RowHeight = 128f;

        public ObsRecordingStatusRow Build(RectTransform pane, float width, float y)
        {
            BuildBase(pane, "OBS recording status", width, y, RowHeight);
            Title.rectTransform.anchoredPosition = new Vector2(EdgePad, 33f);
            Title.rectTransform.sizeDelta = new Vector2(LabelColW, 42f);
            _value = Text("RecordingState", Root, "", 26f, Accent, TextAlignmentOptions.Right);
            _value.richText = false;
            _value.rectTransform.Anchor(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f));
            _value.rectTransform.anchoredPosition = new Vector2(-EdgePad, 33f);
            _value.rectTransform.sizeDelta = new Vector2(width - LabelColW - EdgePad * 2f, 42f);
            _message = Text("RecordingMessage", Root, "", 23f, TextMuted, TextAlignmentOptions.Left);
            _message.richText = false;
            _message.enableWordWrapping = true;
            _message.overflowMode = TextOverflowModes.Ellipsis;
            _message.rectTransform.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f));
            _message.rectTransform.anchoredPosition = new Vector2(EdgePad, -21f);
            _message.rectTransform.sizeDelta = new Vector2(width - EdgePad * 2f, 64f);
            Tick(0f);
            return this;
        }

        public override void Tick(float dt)
        {
            var status = VoiceObsRecording.Status;
            _value.text = status.Label;
            _value.color = status.State == "error" ? Danger : Accent;
            _message.text = status.Message;
        }
    }
#endif

    public sealed class ActionRow : Row
    {
#if ANDROID
        private const float ButtonWidth = 240f;
        private const float ButtonHeight = 72f;
        private const float HitWidth = 316f;
        private const float HitHeight = 86f;
#else
        private const float ButtonWidth = 220f;
        private const float ButtonHeight = 52f;
        private const float HitWidth = 292f;
        private const float HitHeight = 64f;
#endif
        private readonly Action _onClick;
        private readonly Func<bool> _enabled;
        private RectTransform _buttonHit = null!;
        private RectTransform _buttonRt = null!;
        private Image _button = null!;
        private TextMeshProUGUI _buttonLabel = null!;

        public ActionRow(Action onClick, Func<bool>? enabled = null)
        {
            _onClick = onClick ?? throw new ArgumentNullException(nameof(onClick));
            _enabled = enabled ?? (() => true);
        }

        protected override float LabelColW =>
            Mathf.Round(PaneW - EdgePad * 2f - ColGap - HitWidth);

        public ActionRow Build(
            RectTransform pane,
            string label,
            string buttonText,
            float width,
            float y,
            float height,
            string? helpText = null)
        {
            BuildBase(pane, label, width, y, height, helpText);

            _buttonHit = Rect("ActionHit", Root);
            _buttonHit.Anchor(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f));
            _buttonHit.sizeDelta = new Vector2(HitWidth, Mathf.Min(Height, HitHeight));
            _buttonHit.anchoredPosition = new Vector2(-EdgePad, 0f);
            _buttonRt = Rect("ActionButton", _buttonHit);
            _buttonRt.Anchor(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), Vector2.one * 0.5f);
            _buttonRt.sizeDelta = new Vector2(ButtonWidth, ButtonHeight);
            _buttonRt.anchoredPosition = new Vector2(-ButtonWidth * 0.5f, 0f);

            _button = _buttonRt.gameObject.AddComponent<Image>();
            _button.sprite = Rounded();
            _button.type = Image.Type.Sliced;
            _button.Round(RadiusControl);
            _button.color = ControlBg;
            _button.raycastTarget = false;

            _buttonLabel = Text("ActionButtonLabel", _buttonRt, buttonText, ValueSize,
                TextPrimary, TextAlignmentOptions.Center, FontStyles.Bold);
            _buttonLabel.characterSpacing = 0f;
            _buttonLabel.enableAutoSizing = true;
            _buttonLabel.fontSizeMax = ValueSize;
            _buttonLabel.fontSizeMin = 20f;
            _buttonLabel.overflowMode = TextOverflowModes.Ellipsis;
            _buttonLabel.rectTransform.Anchor(Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f));
            _buttonLabel.rectTransform.offsetMin = new Vector2(10f, 0f);
            _buttonLabel.rectTransform.offsetMax = new Vector2(-10f, 0f);
            return this;
        }

        public override void OnMouseDown()
        {
            if (!PointerDown || !_enabled() || !PointerWithinClip || !Contains(_buttonHit)) return;
            RebindRow.CancelCaptureForExternalPointer();
            _onClick();
        }

        public override void Tick(float dt)
        {
            TickHover();
            bool enabled = _enabled();
            bool over = enabled && PointerWithinClip && Contains(_buttonHit);
            bool pressed = over && Pressing;

            _button.color = Lerp(
                _button.color,
                !enabled ? ToggleOffTrack : (over ? ControlHover : ControlBg),
                0.25f);
            _buttonLabel.color = Lerp(
                _buttonLabel.color,
                !enabled ? TextFaint : (over ? TextBright : TextPrimary),
                0.25f);

            float targetScale = pressed ? 0.98f : 1f;
            float scale = Mathf.Lerp(_buttonRt.localScale.x, targetScale, 0.35f);
            _buttonRt.localScale = new Vector3(scale, scale, 1f);
        }
    }

    public abstract class ChoiceRow : Row
    {
        private RectTransform _hit = null!;
        private RectTransform _frame = null!;
        private Image _first = null!;
        private Image _second = null!;
        private TextMeshProUGUI _firstLabel = null!;
        private TextMeshProUGUI _secondLabel = null!;
        private bool _secondSelected;
        internal bool Locked { get; init; }

        protected abstract bool SecondSelected { get; }
        protected abstract void Choose(bool second);

        protected void BuildChoices(string name, string first, string second, float width, float height)
        {
            _hit = Rect("ChoiceHit", Root);
            _hit.Anchor(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f));
            _hit.sizeDelta = new Vector2(width, Mathf.Min(Height, height));
            _hit.anchoredPosition = new Vector2(-EdgePad, 0f);
#if ANDROID
            float visualWidth = Mathf.Min(width, this is ToggleRow ? 208f : 400f);
            const float visualHeight = 72f;
#else
            float visualWidth = Mathf.Min(width, this is ToggleRow ? 182f : 374f);
            float visualHeight = Height < 80f ? 43f : 50f;
#endif
            _frame = Panel(name, _hit, SegmentWell).rectTransform;
            _frame.Anchor(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), Vector2.one * 0.5f);
            _frame.sizeDelta = new Vector2(visualWidth, Mathf.Min(Height - 8f, visualHeight));
            _frame.anchoredPosition = new Vector2(-visualWidth * 0.5f, 0f);
            _first = Choice(first, 0f, out _firstLabel);
            _second = Choice(second, 0.5f, out _secondLabel);
            ApplyChoice(SecondSelected);
        }

        private Image Choice(string caption, float x, out TextMeshProUGUI label)
        {
            var button = Panel(caption.Replace(" ", ""), _frame, Clear).Round(RadiusField);
            button.rectTransform.Anchor(new Vector2(x, 0f), new Vector2(x + 0.5f, 1f), Vector2.one * 0.5f);
            button.rectTransform.offsetMin = new Vector2(4f, 4f);
            button.rectTransform.offsetMax = new Vector2(-4f, -4f);
            label = Text("Label", button.transform, caption, ValueSize - 1f, TextPrimary, TextAlignmentOptions.Center);
            label.rectTransform.Anchor(Vector2.zero, Vector2.one, Vector2.one * 0.5f);
            label.rectTransform.offsetMin = new Vector2(4f, 0f);
            label.rectTransform.offsetMax = new Vector2(-4f, 0f);
            label.enableAutoSizing = true;
            label.fontSizeMax = ValueSize - 1f;
            label.fontSizeMin = 20f;
            label.overflowMode = TextOverflowModes.Ellipsis;
            return button;
        }

        private void ApplyChoice(bool second)
        {
            _secondSelected = second;
            var selected = Locked ? ControlHover : SegmentSelected;
            var text = Locked ? TextPrimary : OnAccent;
            _first.color = second ? Clear : selected;
            _second.color = second ? selected : Clear;
            _firstLabel.color = second ? TextMuted : text;
            _secondLabel.color = second ? text : TextMuted;
            _firstLabel.fontStyle = second ? FontStyles.Normal : FontStyles.Bold;
            _secondLabel.fontStyle = second ? FontStyles.Bold : FontStyles.Normal;
        }

        public override void OnMouseDown()
        {
            if (Locked || !PointerDown || !PointerWithinClip || !Contains(Root) || HelpHovered) return;
            bool second;
            if (Contains(_hit) && LocalPoint(_frame, out var local))
                second = local.x >= 0f;
            else if (this is ToggleRow)
                second = !SecondSelected;
            else return;

            RebindRow.CancelCaptureForExternalPointer();
            if (second != SecondSelected) Choose(second);
        }

        public override void Tick(float dt)
        {
            TickHover();
            bool second = SecondSelected;
            if (second != _secondSelected) ApplyChoice(second);
            if (Locked) return;
            var inactive = second ? _first : _second;
            bool over = PointerWithinClip && Contains(_hit) && LocalPoint(_frame, out var local)
                && (local.x >= 0f) != second;
            inactive.color = Lerp(inactive.color, over ? ControlHover : Clear, 0.25f);
        }
    }

    public sealed class ToggleRow : ChoiceRow
    {
        private readonly Func<bool> _get;
        private readonly Action<bool> _set;
#if ANDROID
        private const float ChoiceWidth = 246f;
        private const float ChoiceHeight = 86f;
#else
        private const float ChoiceWidth = 238f;
        private const float ChoiceHeight = 62f;
#endif

        public ToggleRow(Func<bool> get, Action<bool> set) { _get = get; _set = set; }

        protected override bool SecondSelected => _get();
        protected override void Choose(bool second) => _set(second);
        protected override float LabelColW => PaneW - EdgePad * 2f - ColGap - ChoiceWidth;

        public ToggleRow Build(RectTransform pane, string label, float width, float y, float height,
            string? helpText = null)
        {
            BuildBase(pane, label, width, y, height, helpText);
            BuildChoices("Toggle", "Off", "On", ChoiceWidth, ChoiceHeight);
            return this;
        }
    }

    public sealed class MicModeRow : ChoiceRow
    {
        private readonly Func<VoiceMicMode> _get;
        private readonly Action<VoiceMicMode> _set;

        public MicModeRow(Func<VoiceMicMode> get, Action<VoiceMicMode> set)
        {
            _get = get;
            _set = set;
        }

        protected override bool SecondSelected => _get() == VoiceMicMode.PushToTalk;
        protected override void Choose(bool second) => _set(second ? VoiceMicMode.PushToTalk : VoiceMicMode.OpenMic);

        public MicModeRow Build(RectTransform pane, float width, float y, float height, string helpText)
        {
            BuildBase(pane, "Mic mode", width, y, height, helpText);
#if ANDROID
            const float choiceHeight = 94f;
#else
            const float choiceHeight = 64f;
#endif
            BuildChoices("MicMode", "Open Mic", "Push to Talk", Mathf.Min(480f, PaneW - EdgePad - ControlLeft), choiceHeight);
            return this;
        }
    }

    public sealed class SliderRow : Row
    {
        private readonly Func<float> _get;
        private readonly Action<float> _set;
        private readonly float _min, _max;
        private readonly Func<float, string> _fmt;
        private float _defaultValue;
        private string? _defaultLabel;
        private string? _displayLabel;
        private RectTransform _hitBand = null!;
        private RectTransform _track = null!;
        private RectTransform _fill = null!;
        private RectTransform _knob = null!;
        private TextMeshProUGUI _value = null!;
        private bool _dragging;
        public override bool IsDragging => _dragging;

        public SliderRow(
            Func<float> get,
            Action<float> set,
            float min,
            float max,
            Func<float, string> fmt)
        {
            _get = get;
            _set = set;
            _min = min;
            _max = max;
            _fmt = fmt;
        }

        internal Row WithSliderReset(float original)
        {
            _defaultValue = original;
            _defaultLabel = _fmt(original);
            return WithReset(() => _displayLabel != _defaultLabel, () => _set(original));
        }

        internal static float SnapDefault(float value, float original, string? defaultLabel, string displayLabel)
            => displayLabel == defaultLabel ? original : value;

        public SliderRow Build(
            RectTransform pane,
            string label,
            float width,
            float y,
            float height,
            string? helpText = null)
        {
            BuildBase(pane, label, width, y, height, helpText);

            _value = Text("Value", Root, "", ValueSize, TextPrimary, TextAlignmentOptions.Right, FontStyles.Bold);
            _value.enableAutoSizing = true;
            _value.fontSizeMin = 19f;
            _value.fontSizeMax = ValueSize;
            _value.overflowMode = TextOverflowModes.Ellipsis;
            _value.rectTransform.Anchor(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f));
            _value.rectTransform.sizeDelta = new Vector2(ValueColW, 54f);
            _value.rectTransform.anchoredPosition = new Vector2(-EdgePad, 0f);

            _track = Rect("Track", Root);
            _track.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f));
            float trackW = ControlColW;
            const float trackHeight = SliderThickness;
            _track.sizeDelta = new Vector2(trackW, trackHeight);
            _track.anchoredPosition = new Vector2(ControlLeft, 0f);
            var trackImg = _track.gameObject.AddComponent<Image>();
            trackImg.sprite = Rounded(true);
            trackImg.type = Image.Type.Sliced;
            trackImg.Round();
            trackImg.color = TrackBg;
            trackImg.raycastTarget = false;

            _hitBand = Rect("TrackHitBand", Root);
            _hitBand.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f));
#if ANDROID
            _hitBand.sizeDelta = new Vector2(trackW + 40f, Mathf.Min(100f, height));
            _hitBand.pivot = new Vector2(20f / (trackW + 40f), 0.5f);
#else
            _hitBand.sizeDelta = new Vector2(trackW + 28f, Mathf.Min(Height, 64f));
            _hitBand.pivot = new Vector2(14f / (trackW + 28f), 0.5f);
#endif
            _hitBand.anchoredPosition = _track.anchoredPosition;


            _fill = Rect("Fill", _track);
            _fill.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f));
            _fill.sizeDelta = new Vector2(0f, trackHeight);
            var fillImg = _fill.gameObject.AddComponent<Image>();
            fillImg.sprite = Rounded(true);
            fillImg.type = Image.Type.Sliced;
            fillImg.Round();
            fillImg.color = Accent;
            fillImg.raycastTarget = false;

            _knob = Rect("Knob", _track);
            _knob.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0.5f, 0.5f));
#if ANDROID
            const float knobSize = 40f;
#else
            const float knobSize = 27f;
#endif
            _knob.sizeDelta = new Vector2(knobSize, knobSize);
            var knobShadow = GlowImage("KnobShadow", _knob, new Color32(0, 0, 0, 140));
            knobShadow.rectTransform.Anchor(Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f));
            knobShadow.rectTransform.offsetMin = new Vector2(-5f, -7f);
            knobShadow.rectTransform.offsetMax = new Vector2(5f, 3f);
            var knobImg = Rect("KnobFill", _knob).gameObject.AddComponent<Image>();
            knobImg.rectTransform.Anchor(Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f));
            knobImg.rectTransform.offsetMin = Vector2.zero;
            knobImg.rectTransform.offsetMax = Vector2.zero;
            knobImg.sprite = Rounded(true);
            knobImg.type = Image.Type.Sliced;
            knobImg.Round();
            knobImg.color = TextBright;
            knobImg.raycastTarget = false;

            ApplyVisual(Normalized());
            return this;
        }

        private float Normalized() => Mathf.Approximately(_max, _min) ? 0f : Mathf.Clamp01((_get() - _min) / (_max - _min));

        private float _lastRaw = float.NaN;
        private void ApplyVisual(float t, float? input = null, string? label = null)
        {
            float w = _track.sizeDelta.x;
            _fill.sizeDelta = new Vector2(w * t, SliderThickness);
            _knob.anchoredPosition = new Vector2(w * t, 0f);
            float raw = _get();
            if (raw != _lastRaw)
            {
                _lastRaw = raw;
                string display = raw == input && label != null ? label : _fmt(raw);
                if (_displayLabel != display) _value.text = _displayLabel = display;
            }
        }

        public override void OnMouseDown()
        {
            if (Contains(_hitBand) || Contains(_knob))
            {
                RebindRow.CancelCaptureForExternalPointer();
                _dragging = true;
                ApplyFromMouse();
            }
        }

        public override void OnMouseDrag()
        {
            if (_dragging) ApplyFromMouse();
        }

        public override void OnMouseUp() => _dragging = false;

        private void ApplyFromMouse()
        {
            if (!LocalPoint(_track, out var lp)) return;
            float w = _track.sizeDelta.x;
            float t = Mathf.Clamp01(lp.x / w);
            float raw = _min + t * (_max - _min);
            string label = _fmt(raw);
            float value = SnapDefault(raw, _defaultValue, _defaultLabel, label);
            if (_get() != value) _set(value);
            ApplyVisual(Normalized(), value, label);
        }

        public override void Tick(float dt)
        {
            TickHover();
            if (!_dragging) ApplyVisual(Normalized());
        }
    }

    public sealed class StepperRow : Row
    {
        private readonly Func<int> _getIndex;
        private readonly Action<int> _setIndex;
        private readonly Func<int> _count;
        private readonly Func<int, string> _labelOf;
        private readonly bool _fullWidthValue;
        internal bool DevicePicker { get; init; }
        private Image _left = null!;
        private Image _right = null!;
        private TextMeshProUGUI _value = null!;
        private RectTransform _valuePill = null!;

        public StepperRow(
            Func<int> getIndex,
            Action<int> setIndex,
            Func<int> count,
            Func<int, string> labelOf,
            bool fullWidthValue = false)
        {
            _getIndex = getIndex;
            _setIndex = setIndex;
            _count = count;
            _labelOf = labelOf;
            _fullWidthValue = fullWidthValue;
        }

        protected override float LabelColW => _fullWidthValue ? PaneW - EdgePad * 2f : base.LabelColW;
        protected override float CaptionHeight => _fullWidthValue ? Height - 84f : Height;

        public StepperRow Build(
            RectTransform pane,
            string label,
            float width,
            float y,
            float height,
            string? helpText = null)
        {
            BuildBase(pane, label, width, y, height, helpText);

            float available = PaneW - EdgePad - ControlLeft;
            float groupW = _fullWidthValue ? PaneW - EdgePad * 2f :
                DevicePicker ? Mathf.Min(425f, available) : Mathf.Round(available * 0.8f);
            var group = _fullWidthValue ? Rect("Stepper", Root) : Panel("Stepper", Root, ControlBg).rectTransform;
            group.Anchor(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f));
#if ANDROID
            const float arrowSpace = 100f;
            const float groupHeight = 92f;
#else
            const float arrowSpace = 62f;
            float groupHeight = DevicePicker ? 55f : height < 80f ? 43f : 50f;
#endif
            group.sizeDelta = new Vector2(groupW, _fullWidthValue ? 82f : groupHeight);
            group.anchoredPosition = new Vector2(-EdgePad, _fullWidthValue ? -CaptionHeight * 0.5f : 0f);

            _valuePill = Rect("StepperValue", group);
            _valuePill.Anchor(Vector2.zero, Vector2.one, Vector2.one * 0.5f);
            _valuePill.offsetMin = new Vector2(arrowSpace, 2f);
            _valuePill.offsetMax = new Vector2(-arrowSpace, -2f);

            _value = Text("Value", _valuePill, "", ValueSize, TextPrimary, TextAlignmentOptions.Center);
            _value.overflowMode = TextOverflowModes.Ellipsis;
            _value.fontSizeMax = ValueSize;
            _value.enableAutoSizing = true;
            _value.fontSizeMin = 20f;
            _value.enableWordWrapping = true;
            _value.richText = !_fullWidthValue && !DevicePicker;
            _value.rectTransform.Anchor(Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f));
            _value.rectTransform.offsetMin = new Vector2(8f, 0f);
            _value.rectTransform.offsetMax = new Vector2(-8f, 0f);

            _left = Arrow(group, true, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(2f, 0f));
            _right = Arrow(group, false, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-2f, 0f));

            Refresh();
            return this;
        }

        private Image Arrow(RectTransform parent, bool pointsLeft, Vector2 aMin, Vector2 aMax, Vector2 pos)
        {
            var rt = Rect("Arrow", parent);
            rt.Anchor(aMin, aMax, new Vector2(aMin.x, 0.5f));
#if ANDROID
            rt.sizeDelta = new Vector2(92f, parent.sizeDelta.y - 4f);
#else
            rt.sizeDelta = new Vector2(58f, parent.sizeDelta.y - 4f);
#endif
            rt.anchoredPosition = pos;
            var img = rt.gameObject.AddComponent<Image>();
            img.sprite = Rounded();
            img.type = Image.Type.Sliced;
            img.Round(RadiusField);
            img.color = Clear;
            img.raycastTarget = false;
            ChevronIcon(rt, pointsLeft, 32f, TextPrimary);
            return img;
        }

        public void Refresh()
        {
            int n = _count();
            int i = n > 0 ? Mathf.Clamp(_getIndex(), 0, n - 1) : 0;
            _left.gameObject.SetActive(n > 1);
            _right.gameObject.SetActive(n > 1);
            if (n > 0)
            {
                _value.text = _labelOf(i);
                _value.color = TextPrimary;
            }
            else
            {
                _value.text = _fullWidthValue || DevicePicker ? "No devices found" : "--";
                _value.color = TextFaint;
            }
        }

        public override void OnMouseDown()
        {
            if (!PointerDown || !PointerWithinClip) return;
            int n = _count();
            if (n < 2) return;
            int cur = Mathf.Clamp(_getIndex(), 0, n - 1);
            if (Contains(_left.GetComponent<RectTransform>()))
            {
                RebindRow.CancelCaptureForExternalPointer();
                _setIndex((cur - 1 + n) % n);
                Refresh();
            }
            else if (Contains(_right.GetComponent<RectTransform>()))
            {
                RebindRow.CancelCaptureForExternalPointer();
                _setIndex((cur + 1) % n);
                Refresh();
            }
        }

        public override void Tick(float dt)
        {
            TickHover();
            if (_left.gameObject.activeSelf)
            {
                ArrowTick(_left);
                ArrowTick(_right);
            }
            if ((_fullWidthValue || DevicePicker || _value.isTextTruncated) && PointerWithinClip && Contains(_valuePill))
            {
                int n = _count();
                int i = n > 0 ? Mathf.Clamp(_getIndex(), 0, n - 1) : 0;
                if (n > 0) RequestTooltip(
                    Title.text, _labelOf(i), plainTextDescription: true);
            }
        }

        private void ArrowTick(Image arrow)
        {
            var rt = arrow.rectTransform;
            bool over = PointerWithinClip && Contains(rt);
            bool press = over && Pressing;
            arrow.color = Lerp(arrow.color, over ? ControlHover : Clear, 0.25f);
            float s = Mathf.Lerp(rt.localScale.x, press ? 0.96f : 1f, 0.35f);
            rt.localScale = new Vector3(s, s, 1f);
        }
    }

    public sealed class RebindRow : Row
    {
        private readonly Func<KeyCode> _get;
        private readonly Action<KeyCode, KeyCode, VoiceModifierMatch> _set;
        private readonly Action _clear;
        private readonly Func<KeyCode>? _getMod;
        private readonly Func<VoiceModifierMatch>? _getModMatch;
        private readonly Action? _configure;
        private readonly Func<bool>? _configureActive;
        private readonly Func<bool>? _getAllowWhileChatOpen;
        private readonly Action<bool>? _setAllowWhileChatOpen;
        private readonly bool _showAllowWhileChatOpen;
        private Image _btn = null!;
        private RectTransform _btnRt = null!;
        private TextMeshProUGUI _label = null!;
        private RectTransform? _settingsRt;
        private Image? _settingsBtn;
        private RectTransform? _chatCheckRt;
        private Image? _chatCheckButton;
        private Image? _chatCheckGlow;
        private Image? _chatCheckBox;
        private Image? _chatCheckShort;
        private Image? _chatCheckLong;
        private RectTransform _capRow = null!;
        private Image _clearBtn = null!;
        private Image _cancelBtn = null!;
        private float _normalLeft;
        private float _capLeft;
        private bool _capturing;
        private bool _armed;
        private KeyCode _pendingModifier;
        private static RebindRow? _active;
        private static int _lastConsumedInputFrame = -1;
        private static KeyCode _suppressUntilPrimaryReleased;
        private static KeyCode _suppressUntilModifierReleased;

        private const float CapW = 226f;
        private const float NormalBtnW = 236f;
        private const float CapBtnW = 326f;
        private const float SettingsW = 54f;
        private const float SettingsGap = 10f;
        private const float ChatCheckW = 54f;
        private const string ChatCheckTooltipTitle = "Use While Chat Is Open";
        private const string ChatCheckTooltip =
            "Works only while Among Us chat is open. It does not bypass tasks/minigames, the Friends List, or modals.";

        public RebindRow(
            Func<KeyCode> get,
            Action<KeyCode, KeyCode, VoiceModifierMatch> set,
            Action clear,
            Func<KeyCode>? getMod = null,
            Func<VoiceModifierMatch>? getModMatch = null,
            Action? configure = null,
            Func<bool>? configureActive = null,
            Func<bool>? getAllowWhileChatOpen = null,
            Action<bool>? setAllowWhileChatOpen = null,
            bool showAllowWhileChatOpen = false)
        {
            _get = get;
            _set = set;
            _clear = clear;
            _getMod = getMod;
            _getModMatch = getModMatch;
            _configure = configure;
            _configureActive = configureActive;
            _getAllowWhileChatOpen = getAllowWhileChatOpen;
            _setAllowWhileChatOpen = setAllowWhileChatOpen;
            _showAllowWhileChatOpen = showAllowWhileChatOpen
                && getAllowWhileChatOpen != null
                && setAllowWhileChatOpen != null;
        }

        protected override float LabelColW => Mathf.Round(
            PaneW - EdgePad * 2f - ColGap - NormalBtnW
            - (_configure == null ? 0f : SettingsW + SettingsGap)
            - (_showAllowWhileChatOpen ? ChatCheckW + SettingsGap : 0f));

        public static bool IsCapturing => _active != null;
        public static bool ShouldSuppressKeybinds
        {
            get
            {
                if (_active != null || _lastConsumedInputFrame == Time.frameCount) return true;
                if (_suppressUntilPrimaryReleased == KeyCode.None
                    && _suppressUntilModifierReleased == KeyCode.None) return false;
                if (IsHeld(_suppressUntilPrimaryReleased)
                    || IsHeld(_suppressUntilModifierReleased)) return true;

                _suppressUntilPrimaryReleased = KeyCode.None;
                _suppressUntilModifierReleased = KeyCode.None;
                return false;
            }
        }
        public static void CancelCapture()
        {
            if (_active != null) { _active.EndCapture(); }
        }

        public static void CancelCaptureForExternalPointer()
        {
            if (_active == null) return;
            _active.EndCapture();
            ConsumeCaptureInput(KeyCode.Mouse0);
        }

        public RebindRow Build(
            RectTransform pane,
            string label,
            float width,
            float y,
            float height,
            string? helpText = null)
        {
            BuildBase(pane, label, width, y, height, helpText);

            _normalLeft = (PaneW - EdgePad) - NormalBtnW;
            _capLeft = (PaneW - EdgePad) - (CapBtnW + ColGap + CapW);
            float auxiliaryRight = _normalLeft - SettingsGap;
            _btnRt = Rect("Bind", Root);
            _btnRt.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f));
            _btnRt.sizeDelta = new Vector2(NormalBtnW, 54f);
            _btnRt.anchoredPosition = new Vector2(_normalLeft, 0f);
            _btn = _btnRt.gameObject.AddComponent<Image>();
            _btn.sprite = Rounded();
            _btn.type = Image.Type.Sliced;
            _btn.Round(RadiusControl);
            _btn.color = ControlBg;
            _btn.raycastTarget = false;

            _label = Text("Key", _btnRt, "", 24f, TextPrimary, TextAlignmentOptions.Center, FontStyles.Bold);
            _label.enableAutoSizing = true;
            _label.fontSizeMax = 24f;
            _label.fontSizeMin = 17f;
            _label.overflowMode = TextOverflowModes.Ellipsis;
            _label.rectTransform.Anchor(Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f));
            _label.rectTransform.offsetMin = new Vector2(10f, 0f);
            _label.rectTransform.offsetMax = new Vector2(-10f, 0f);
            if (_showAllowWhileChatOpen)
            {
                _chatCheckRt = Rect("AllowWhileChatOpen", Root);
                _chatCheckRt.Anchor(
                    new Vector2(0f, 0.5f),
                    new Vector2(0f, 0.5f),
                    new Vector2(0f, 0.5f));
                _chatCheckRt.sizeDelta = new Vector2(ChatCheckW, ChatCheckW);
                _chatCheckRt.anchoredPosition =
                    new Vector2(auxiliaryRight - ChatCheckW, 0f);
                _chatCheckButton = _chatCheckRt.gameObject.AddComponent<Image>();
                _chatCheckButton.sprite = Rounded();
                _chatCheckButton.type = Image.Type.Sliced;
                _chatCheckButton.Round(RadiusControl);
                _chatCheckButton.color = ControlBg;
                _chatCheckButton.raycastTarget = false;
                BuildChatCheckmark(_chatCheckRt);
                if (_getAllowWhileChatOpen?.Invoke() == true)
                {
                    _chatCheckButton.color = AccentFaint;
                    _chatCheckGlow!.color = AccentGlow;
                    _chatCheckBox!.color = Accent;
                    _chatCheckShort!.color = PanelInner;
                    _chatCheckLong!.color = PanelInner;
                }
                auxiliaryRight -= ChatCheckW + SettingsGap;
            }

            if (_configure != null)
            {
                _settingsRt = Rect("Configure", Root);
                _settingsRt.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f));
                _settingsRt.sizeDelta = new Vector2(SettingsW, SettingsW);
                _settingsRt.anchoredPosition = new Vector2(auxiliaryRight - SettingsW, 0f);
                _settingsBtn = _settingsRt.gameObject.AddComponent<Image>();
                _settingsBtn.sprite = Rounded();
                _settingsBtn.type = Image.Type.Sliced;
                _settingsBtn.Round(RadiusControl);
                _settingsBtn.color = ControlBg;
                _settingsBtn.raycastTarget = false;
                BuildSettingsGlyph(_settingsRt);
            }

            _capRow = Rect("CapControls", Root);
            _capRow.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f));
            _capRow.sizeDelta = new Vector2(CapW, 54f);
            _capRow.anchoredPosition = new Vector2((PaneW - EdgePad) - CapW * 0.5f, 0f);
            _capRow.pivot = new Vector2(0.5f, 0.5f);
            float captionWidth = _capLeft - EdgePad - ColGap;
            if (captionWidth >= 200f)
            {
                var action = Text("CaptureAction", _capRow, label, 29f, TextPrimary, TextAlignmentOptions.Left, FontStyles.Bold);
                action.enableAutoSizing = true;
                action.fontSizeMin = 21f;
                action.fontSizeMax = 29f;
                action.overflowMode = TextOverflowModes.Ellipsis;
                action.rectTransform.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f));
                action.rectTransform.anchoredPosition = new Vector2(EdgePad - (PaneW - EdgePad - CapW), 0f);
                action.rectTransform.sizeDelta = new Vector2(captionWidth, 54f);
            }

            _clearBtn = CapButton(_capRow, "Clear", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0f), DangerDim);
            _cancelBtn = CapButton(_capRow, "Cancel", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(0f, 0f), ControlBg);
            _capRow.gameObject.SetActive(false);

            RefreshLabel();
            return this;
        }

        private void SetCapLayout(bool cap)
        {
            if (cap)
            {
                _btnRt.anchoredPosition = new Vector2(_capLeft, 0f);
                _btnRt.sizeDelta = new Vector2(CapBtnW, 54f);
                _capRow.gameObject.SetActive(true);
                if (_settingsRt != null) _settingsRt.gameObject.SetActive(false);
                if (_chatCheckRt != null) _chatCheckRt.gameObject.SetActive(false);
                if (Title != null) Title.gameObject.SetActive(false);
            }
            else
            {
                _btnRt.anchoredPosition = new Vector2(_normalLeft, 0f);
                _btnRt.sizeDelta = new Vector2(NormalBtnW, 54f);
                _capRow.gameObject.SetActive(false);
                if (_settingsRt != null) _settingsRt.gameObject.SetActive(true);
                if (_chatCheckRt != null) _chatCheckRt.gameObject.SetActive(true);
                if (Title != null) Title.gameObject.SetActive(true);
            }
        }

        private static void BuildSettingsGlyph(RectTransform parent)
        {
            float[] ys = { 7f, 0f, -7f };
            float[] knobXs = { -5f, 6f, -1f };
            for (int i = 0; i < ys.Length; i++)
            {
                var bar = Rect("TuneBar", parent);
                bar.Anchor(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
                bar.sizeDelta = new Vector2(22f, 2.5f);
                bar.anchoredPosition = new Vector2(0f, ys[i]);
                var barImg = bar.gameObject.AddComponent<Image>();
                barImg.sprite = Rounded(true);
                barImg.type = Image.Type.Sliced;
                barImg.Round();
                barImg.color = TextMuted;
                barImg.raycastTarget = false;

                var knob = Rect("TuneKnob", parent);
                knob.Anchor(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
                knob.sizeDelta = new Vector2(6f, 6f);
                knob.anchoredPosition = new Vector2(knobXs[i], ys[i]);
                var knobImg = knob.gameObject.AddComponent<Image>();
                knobImg.sprite = Rounded(true);
                knobImg.type = Image.Type.Sliced;
                knobImg.Round();
                knobImg.color = TextBright;
                knobImg.raycastTarget = false;
            }
        }

        private void BuildChatCheckmark(RectTransform parent)
        {
            _chatCheckGlow = GlowImage("ChatCheckGlow", parent, Clear);
            _chatCheckGlow.rectTransform.Anchor(
                Vector2.zero,
                Vector2.one,
                new Vector2(0.5f, 0.5f));
            _chatCheckGlow.rectTransform.offsetMin = new Vector2(-8f, -8f);
            _chatCheckGlow.rectTransform.offsetMax = new Vector2(8f, 8f);

            var boxRt = Rect("Checkbox", parent);
            boxRt.Anchor(
                new Vector2(0.5f, 0.5f),
                new Vector2(0.5f, 0.5f),
                new Vector2(0.5f, 0.5f));
            boxRt.sizeDelta = new Vector2(20f, 20f);
            _chatCheckBox = boxRt.gameObject.AddComponent<Image>();
            _chatCheckBox.sprite = Rounded(true);
            _chatCheckBox.type = Image.Type.Sliced;
            _chatCheckBox.Round();
            _chatCheckBox.color = ToggleOffTrack;
            _chatCheckBox.raycastTarget = false;

            _chatCheckShort = Panel("CheckShort", boxRt, Clear, true, true);
            _chatCheckShort.rectTransform.Anchor(
                new Vector2(0.5f, 0.5f),
                new Vector2(0.5f, 0.5f),
                new Vector2(0.5f, 0.5f));
            _chatCheckShort.rectTransform.sizeDelta = new Vector2(8f, 3f);
            _chatCheckShort.rectTransform.anchoredPosition = new Vector2(-3f, -1f);
            _chatCheckShort.rectTransform.localRotation = Quaternion.Euler(0f, 0f, -43f);

            _chatCheckLong = Panel("CheckLong", boxRt, Clear, true, true);
            _chatCheckLong.rectTransform.Anchor(
                new Vector2(0.5f, 0.5f),
                new Vector2(0.5f, 0.5f),
                new Vector2(0.5f, 0.5f));
            _chatCheckLong.rectTransform.sizeDelta = new Vector2(13f, 3f);
            _chatCheckLong.rectTransform.anchoredPosition = new Vector2(3f, -2f);
            _chatCheckLong.rectTransform.localRotation = Quaternion.Euler(0f, 0f, 46f);
        }

        private static Image CapButton(RectTransform parent, string text, Vector2 aMin, Vector2 aMax, Vector2 pos, Color32 col)
        {
            var rt = Rect("Cap_" + text, parent);
            rt.Anchor(aMin, aMax, new Vector2(aMin.x, 0.5f));
            rt.sizeDelta = new Vector2(108f, 54f);
            rt.anchoredPosition = pos;
            var img = rt.gameObject.AddComponent<Image>();
            img.sprite = Rounded();
            img.type = Image.Type.Sliced;
            img.Round(RadiusControl);
            img.color = col;
            img.raycastTarget = false;
            var t = Text("T", rt, text, 22f, TextBright, TextAlignmentOptions.Center, FontStyles.Bold);
            t.rectTransform.Anchor(Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f));
            t.rectTransform.offsetMin = Vector2.zero;
            t.rectTransform.offsetMax = Vector2.zero;
            return img;
        }

        private void RefreshLabel()
        {
            if (_capturing)
            {
                _label.text = !_armed
                    ? "Release to bind..."
                    : _pendingModifier != KeyCode.None
                        ? $"{VoiceKeybind.FormatKey(_pendingModifier)} + key, or release"
                        : "Press any key...";
                return;
            }
            var mod = _getMod?.Invoke() ?? KeyCode.None;
            var key = _get();
            if (key == KeyCode.None)
                _label.text = "<color=#D4D4D2>None</color>";
            else if (mod == KeyCode.None)
                _label.text = VoiceKeybind.FormatKey(key);
            else
                _label.text = VoiceKeybind.FormatModifier(
                    mod,
                    _getModMatch?.Invoke() ?? VoiceModifierMatch.EitherSide)
                    + "+" + VoiceKeybind.FormatKey(key);
        }

        private void EndCapture()
        {
            _capturing = false;
            _armed = false;
            _pendingModifier = KeyCode.None;
            if (_active == this) _active = null;
            SetCapLayout(false);
            RefreshLabel();
        }

        public override void OnMouseDown()
        {
            if (_capturing) return;
            if (_chatCheckRt != null
                && _chatCheckRt.gameObject.activeInHierarchy
                && PointerWithinClip
                && Contains(_chatCheckRt))
            {
                CancelCaptureForExternalPointer();
                bool allowed = _getAllowWhileChatOpen?.Invoke() == true;
                _setAllowWhileChatOpen?.Invoke(!allowed);
                return;
            }
            if (_configure != null && _settingsRt != null
                && PointerWithinClip && Contains(_settingsRt))
            {
                CancelCaptureForExternalPointer();
                _configure();
                return;
            }
            if (PointerWithinClip && Contains(_btnRt))
            {
                CancelCaptureForExternalPointer();
                _capturing = true;
                _armed = false;
                _pendingModifier = KeyCode.None;
                _active = this;
                SetCapLayout(true);
                RefreshLabel();
            }
        }

        public override void Tick(float dt)
        {
            TickHover();
            bool bindingOver = !_capturing && PointerWithinClip && Contains(_btnRt);
            if (bindingOver && _label.isTextTruncated)
                RequestTooltip(Title.text, _label.text);
            _btn.color = Lerp(
                _btn.color,
                _capturing ? AccentFaint : (bindingOver ? ControlHover : ControlBg),
                0.25f);
            TickChatCheck();
            if (_settingsBtn != null && _settingsRt != null)
            {
                bool settingsOver = !_capturing
                    && PointerWithinClip
                    && Contains(_settingsRt);
                bool settingsPressed = settingsOver && Input.GetMouseButton(0);
                if (settingsOver) RequestTooltip(Title.text, "Adjust the living and ghost volumes for this shortcut.");
                bool settingsActive = _configureActive?.Invoke() == true;
                _settingsBtn.color = Lerp(
                    _settingsBtn.color,
                    settingsOver
                        ? (settingsActive ? AccentSoft : ControlHover)
                        : (settingsActive ? AccentFaint : ControlBg),
                    0.25f);
                float settingsScale = Mathf.Lerp(
                    _settingsRt.localScale.x,
                    settingsPressed ? 0.9f : 1f,
                    0.35f);
                _settingsRt.localScale = new Vector3(settingsScale, settingsScale, 1f);
            }

            if (!_capturing) return;

            bool overClear = PointerWithinClip && Contains(_clearBtn.rectTransform);
            bool overCancel = PointerWithinClip && Contains(_cancelBtn.rectTransform);
            _clearBtn.color = Lerp(_clearBtn.color, overClear ? CloseHover : DangerDim, 0.25f);
            _cancelBtn.color = Lerp(_cancelBtn.color, overCancel ? ControlHover : ControlBg, 0.25f);

            if (!_armed)
            {
                if (Input.GetMouseButtonUp(0)) { _armed = true; RefreshLabel(); }
                return;
            }

            if (Input.GetKeyDown(KeyCode.Escape))
            { ConsumeCaptureInput(KeyCode.Escape); EndCapture(); return; }
            if (Input.GetKeyDown(KeyCode.Delete))
            { _clear(); ConsumeCaptureInput(KeyCode.Delete); EndCapture(); return; }
            if (Input.GetKeyDown(KeyCode.Backspace))
            { _clear(); ConsumeCaptureInput(KeyCode.Backspace); EndCapture(); return; }

            for (int m = 0; m <= 6; m++)
            {
                if (!Input.GetMouseButtonDown(m)) continue;
                if (overClear) { _clear(); ConsumeCaptureInput(MouseToKey(m)); EndCapture(); return; }
                if (overCancel) { ConsumeCaptureInput(MouseToKey(m)); EndCapture(); return; }
                Commit(MouseToKey(m), PendingOrHeldModifier());
                return;
            }

            if (_pendingModifier == KeyCode.None)
            {
                var pressedModifier = PressedModifier();
                if (pressedModifier != KeyCode.None)
                {
                    _pendingModifier = pressedModifier;
                    RefreshLabel();
                }
            }

            foreach (var kc in _keyCandidates)
            {
                if (kc == KeyCode.Escape || kc == KeyCode.Delete || kc == KeyCode.Backspace) continue;
                if (IsModifierKey(kc)) continue;
                if (Input.GetKeyDown(kc)) { Commit(kc, PendingOrHeldModifier()); return; }
            }

            if (_pendingModifier != KeyCode.None && Input.GetKeyUp(_pendingModifier))
            {
                Commit(_pendingModifier, KeyCode.None);
            }
        }

        private void TickChatCheck()
        {
            if (_chatCheckRt == null
                || _chatCheckButton == null
                || _chatCheckGlow == null
                || _chatCheckBox == null
                || _chatCheckShort == null
                || _chatCheckLong == null
                || !_chatCheckRt.gameObject.activeInHierarchy)
                return;

            bool allowed = _getAllowWhileChatOpen?.Invoke() == true;
            bool over = !_capturing && PointerWithinClip && Contains(_chatCheckRt);
            bool pressed = over && Input.GetMouseButton(0);
            Color buttonTarget = allowed
                ? (over ? AccentSoft : AccentFaint)
                : (over ? ControlHover : ControlBg);

            _chatCheckButton.color = Lerp(_chatCheckButton.color, buttonTarget, 0.25f);
            _chatCheckGlow.color = Lerp(
                _chatCheckGlow.color,
                allowed || over ? AccentGlow : Clear,
                0.25f);
            _chatCheckBox.color = Lerp(
                _chatCheckBox.color,
                allowed ? Accent : ToggleOffTrack,
                0.25f);
            Color checkColor = allowed ? PanelInner : Clear;
            _chatCheckShort.color = Lerp(_chatCheckShort.color, checkColor, 0.25f);
            _chatCheckLong.color = Lerp(_chatCheckLong.color, checkColor, 0.25f);

            float targetScale = pressed ? 0.9f : 1f;
            float scale = Mathf.Lerp(_chatCheckRt.localScale.x, targetScale, 0.35f);
            _chatCheckRt.localScale = new Vector3(scale, scale, 1f);

            if (over)
                RequestTooltip(ChatCheckTooltipTitle, ChatCheckTooltip);
        }

        private void Commit(KeyCode key, KeyCode modifier)
        {
            _set(key, modifier, VoiceModifierMatch.Exact);
            ConsumeCaptureInput(key, modifier);
            EndCapture();
        }

        private KeyCode PendingOrHeldModifier()
            => _pendingModifier != KeyCode.None ? _pendingModifier : HeldModifier();

        private static void ConsumeCaptureInput(
            KeyCode primary = KeyCode.None,
            KeyCode modifier = KeyCode.None)
        {
            _lastConsumedInputFrame = Time.frameCount;
            _suppressUntilPrimaryReleased = primary;
            _suppressUntilModifierReleased = modifier;
        }

        private static bool IsHeld(KeyCode key)
            => key != KeyCode.None && Input.GetKey(key);

        private static bool IsModifierKey(KeyCode k) => VoiceKeybind.IsModifierKey(k);

        private static KeyCode PressedModifier()
        {
            foreach (var modifier in _modifierCandidates)
                if (Input.GetKeyDown(modifier)) return modifier;
            return KeyCode.None;
        }

        private static KeyCode HeldModifier()
        {
            foreach (var modifier in _modifierCandidates)
                if (Input.GetKey(modifier)) return modifier;
            return KeyCode.None;
        }

        private static readonly KeyCode[] _modifierCandidates =
        {
            KeyCode.LeftShift, KeyCode.RightShift,
            KeyCode.LeftControl, KeyCode.RightControl,
            KeyCode.LeftAlt, KeyCode.RightAlt, KeyCode.AltGr,
            KeyCode.LeftCommand, KeyCode.RightCommand,
            KeyCode.LeftWindows, KeyCode.RightWindows,
        };

        private static KeyCode MouseToKey(int m) => m switch
        {
            0 => KeyCode.Mouse0,
            1 => KeyCode.Mouse1,
            2 => KeyCode.Mouse2,
            3 => KeyCode.Mouse3,
            4 => KeyCode.Mouse4,
            5 => KeyCode.Mouse5,
            6 => KeyCode.Mouse6,
            _ => KeyCode.None
        };

        private static readonly KeyCode[] _keyCandidates = BuildKeyCandidates();
        private static KeyCode[] BuildKeyCandidates()
        {
            var list = new List<KeyCode>();
            foreach (var v in Enum.GetValues(typeof(KeyCode)))
            {
                var kc = (KeyCode)v;
                if ((int)kc >= (int)KeyCode.Mouse0 && (int)kc <= (int)KeyCode.Mouse6) continue;
                list.Add(kc);
            }
            return list.ToArray();
        }
    }

    public sealed class LiveLevelMeter
    {
        private readonly RectTransform _root;
        private readonly RectTransform _fill;
        private readonly Image _fillImage;
        private readonly CanvasGroup? _group;
        private readonly float _width;
        private readonly float _height;
        private readonly bool _hideWhenInactive;
        private float _display;
        private float _target;
        private float _visibility;
        private bool _speaking;

        public LiveLevelMeter(
            RectTransform parent,
            string name,
            float width,
            float height = 6f,
            bool hideWhenInactive = false,
            Color32? trackColor = null)
        {
            _width = Mathf.Max(1f, width);
            _height = Mathf.Max(2f, height);
            _hideWhenInactive = hideWhenInactive;

            _root = Rect(name, parent);
            _root.sizeDelta = new Vector2(_width, _height);
            var trackImage = _root.gameObject.AddComponent<Image>();
            trackImage.sprite = Rounded(true);
            trackImage.type = Image.Type.Sliced;
            trackImage.Round();
            trackImage.color = trackColor ?? TrackBg;
            trackImage.raycastTarget = false;

            _fill = Rect("Fill", _root);
            _fill.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f));
            _fill.sizeDelta = new Vector2(0f, _height);
            _fill.anchoredPosition = Vector2.zero;
            _fillImage = _fill.gameObject.AddComponent<Image>();
            _fillImage.sprite = Rounded(true);
            _fillImage.type = Image.Type.Sliced;
            _fillImage.Round();
            _fillImage.color = LevelMeterGreen;
            _fillImage.raycastTarget = false;

            if (_hideWhenInactive)
            {
                _group = _root.gameObject.AddComponent<CanvasGroup>();
                _group.alpha = 0f;
                _root.gameObject.SetActive(false);
            }
        }

        public RectTransform Root => _root;
        public float DisplayLevel => _display;
        public bool IsSpeaking => _speaking;
        public bool HasVisibleSignal => _speaking || _target > 0.001f || _display > 0.001f;

        public void SetLevel(float level, bool speaking)
        {
            _target = Mathf.Sqrt(Mathf.Clamp01(level));
            _speaking = speaking;
        }

        public void ClearImmediately()
        {
            _target = 0f;
            _display = 0f;
            _speaking = false;
            _visibility = 0f;
            _fill.sizeDelta = new Vector2(0f, _height);
            _fillImage.color = LevelMeterGreen;
            if (_group != null) _group.alpha = 0f;
            if (_hideWhenInactive) _root.gameObject.SetActive(false);
        }

        public void Tick(float dt, bool visible = true)
        {
            dt = Mathf.Max(0f, dt);
            if (!visible)
            {
                _target = 0f;
                _speaking = false;
            }
            else if (_hideWhenInactive && !_root.gameObject.activeSelf)
            {
                _root.gameObject.SetActive(true);
            }

            _display = _target >= _display
                ? _target
                : Mathf.Max(_target, _display - LevelMeterRelease * dt);
            _fill.sizeDelta = new Vector2(_width * _display, _height);
            _fillImage.color = LevelMeterColor(_display);

            if (!_hideWhenInactive) return;
            _visibility = Mathf.MoveTowards(_visibility, visible ? 1f : 0f,
                dt * (visible ? 10f : 7f));
            if (_group != null) _group.alpha = _visibility;
            if (!visible && _visibility <= 0.001f && _display <= 0.001f)
                _root.gameObject.SetActive(false);
        }
    }

    private static Color LevelMeterColor(float t) => t < 0.55f
        ? Color.Lerp(LevelMeterGreen, LevelMeterYellow, t / 0.55f)
        : Color.Lerp(LevelMeterYellow, LevelMeterRed, (t - 0.55f) / 0.45f);

    public sealed class PlayerVolumeRow : Row
    {
        private readonly Func<float> _get;
        private readonly Action<float> _onChange;
        private readonly Action _onCommit;
        private readonly PlayerControl? _pc;
        private readonly float _min, _max;

        public byte PlayerId;

        private RectTransform _track = null!;
        private RectTransform _hitBand = null!;
        private RectTransform _fill = null!;
        private Image _fillImg = null!;
        private RectTransform _knob = null!;
        private LiveLevelMeter _levelMeter = null!;
        private Image _avatarGlow = null!;
        private TextMeshProUGUI _route = null!;
        private string _routeLabel = string.Empty;
        private RectTransform _resetRt = null!;
        private Image _resetImg = null!;
        private TextMeshProUGUI _value = null!;
        private Color _glowColor;
        private float _trackW;
        private bool _dragging;
        private bool _changed;
        public override bool IsDragging => _dragging;

        private static readonly Color32 FillBoost   = new(235, 171, 61, 235);

        public PlayerVolumeRow(Func<float> get, Action<float> onChange, Action onCommit,
            PlayerControl? pc, float min, float max)
        { _get = get; _onChange = onChange; _onCommit = onCommit; _pc = pc; _min = min; _max = max; }

        public PlayerVolumeRow Build(RectTransform pane, string name, float width, float y, float height)
        {
            BuildBase(pane, name, width, y, height);

#if ANDROID
            const float avatarD = 68f;
#else
            const float avatarD = 60f;
#endif
            float avatarCx = EdgePad + avatarD * 0.5f;
            float textLeft = EdgePad + avatarD + 16f;
#if ANDROID
            float textColW = Mathf.Round(PaneW * 0.26f);
#else
            float textColW = Mathf.Round(PaneW * 0.28f);
#endif

            _avatarGlow = GlowImage("AvatarGlow", Root, Clear);
            _avatarGlow.rectTransform.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0.5f, 0.5f));
            _avatarGlow.rectTransform.sizeDelta = new Vector2(avatarD + 22f, avatarD + 22f);
            _avatarGlow.rectTransform.anchoredPosition = new Vector2(avatarCx, 0f);

            _glowColor = CrewmateAvatarRenderer.GetStableIdentityPaletteColor(_pc);

            var avatarRt = Rect("Avatar", Root);
            avatarRt.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0.5f, 0.5f));
            avatarRt.sizeDelta = new Vector2(avatarD, avatarD);
            avatarRt.anchoredPosition = new Vector2(avatarCx, 0f);
            var avatarImg = avatarRt.gameObject.AddComponent<Image>();
            var body = CrewmateAvatarRenderer.GetStableIdentityBodySpriteFor(_pc);
            if (body != null)
            {
                avatarImg.sprite = body;
                avatarImg.preserveAspect = true;
                avatarImg.color = Color.white;
            }
            else
            {
                avatarImg.sprite = Rounded(true);
                avatarImg.type = Image.Type.Sliced;
                avatarImg.Round();
                avatarImg.color = _glowColor;
            }
            avatarImg.raycastTarget = false;

            Title.richText = false;
            Title.rectTransform.sizeDelta = new Vector2(textColW, 42f);
            Title.rectTransform.anchoredPosition = new Vector2(textLeft, 14f);
            const float routeWidth = 112f;
            _route = Text("Route", Root, "", 20f, TextMuted, TextAlignmentOptions.Right);
            _route.richText = false;
            _route.enableWordWrapping = false;
            _route.rectTransform.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(1f, 0.5f));
            _route.rectTransform.sizeDelta = new Vector2(routeWidth, 30f);
            _route.rectTransform.anchoredPosition = new Vector2(textLeft + textColW, -19f);
            _levelMeter = new LiveLevelMeter(Root, "MeterTrack", textColW - routeWidth - 8f, 9f, trackColor: ControlBg);
            _levelMeter.Root.Anchor(
                new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f));
            _levelMeter.Root.anchoredPosition = new Vector2(textLeft, -19f);

#if ANDROID
            const float resetD = 88f;
            const float resetFace = 72f;
            const float pillW = 114f;
            const float gap = 24f;
#else
            const float resetD = 64f;
            const float resetFace = 52f;
            const float pillW = 104f;
            const float gap = 20f;
#endif
            float sliderLeft = textLeft + textColW + ColGap;
            float resetLeft = PaneW - EdgePad - resetD;
            float pillLeft = resetLeft - gap - pillW;
            float sliderRight = pillLeft - gap;
            _trackW = Mathf.Max(1f, sliderRight - sliderLeft);

            _track = Rect("Track", Root);
            _track.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f));
            _track.sizeDelta = new Vector2(_trackW, SliderThickness);
            _track.anchoredPosition = new Vector2(sliderLeft, 0f);
            var trackImg = _track.gameObject.AddComponent<Image>();
            trackImg.sprite = Rounded(true);
            trackImg.type = Image.Type.Sliced;
            trackImg.Round();
            trackImg.color = TrackBg;
            trackImg.raycastTarget = false;
            _hitBand = Rect("TrackHitBand", Root);
            _hitBand.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f));
#if ANDROID
            _hitBand.sizeDelta = new Vector2(_trackW + 40f, Mathf.Min(Height, 104f));
            _hitBand.pivot = new Vector2(20f / (_trackW + 40f), 0.5f);
#else
            _hitBand.sizeDelta = new Vector2(_trackW + 28f, Mathf.Min(Height, 64f));
            _hitBand.pivot = new Vector2(14f / (_trackW + 28f), 0.5f);
#endif
            _hitBand.anchoredPosition = _track.anchoredPosition;

            float midT = Mathf.Approximately(_max, _min) ? 0.5f : (1f - _min) / (_max - _min);
            var mid = Rect("Mid", _track);
            mid.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0.5f, 0.5f));
            mid.sizeDelta = new Vector2(2f, 18f);
            mid.anchoredPosition = new Vector2(_trackW * midT, 0f);
            var midImg = mid.gameObject.AddComponent<Image>();
            midImg.sprite = Solid(Color.white);
            midImg.color = TextFaint;
            midImg.raycastTarget = false;

            _fill = Rect("Fill", _track);
            _fill.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f));
            _fill.sizeDelta = new Vector2(0f, SliderThickness);
            _fillImg = _fill.gameObject.AddComponent<Image>();
            _fillImg.sprite = Rounded(true);
            _fillImg.type = Image.Type.Sliced;
            _fillImg.Round();
            _fillImg.color = Accent;
            _fillImg.raycastTarget = false;

            _knob = Rect("Knob", _track);
            _knob.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0.5f, 0.5f));
#if ANDROID
            _knob.sizeDelta = new Vector2(40f, 40f);
#else
            _knob.sizeDelta = new Vector2(27f, 27f);
#endif
            var knobShadow = GlowImage("KnobShadow", _knob, new Color32(0, 0, 0, 140));
            knobShadow.rectTransform.Anchor(Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f));
            knobShadow.rectTransform.offsetMin = new Vector2(-5f, -7f);
            knobShadow.rectTransform.offsetMax = new Vector2(5f, 3f);
            var knobImg = Rect("KnobFill", _knob).gameObject.AddComponent<Image>();
            knobImg.rectTransform.Anchor(Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f));
            knobImg.rectTransform.offsetMin = Vector2.zero;
            knobImg.rectTransform.offsetMax = Vector2.zero;
            knobImg.sprite = Rounded(true);
            knobImg.type = Image.Type.Sliced;
            knobImg.Round();
            knobImg.color = TextBright;
            knobImg.raycastTarget = false;

            _value = Text("Value", Root, "", ValueSize, TextPrimary, TextAlignmentOptions.Center, FontStyles.Bold);
            _value.rectTransform.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f));
            _value.rectTransform.sizeDelta = new Vector2(pillW, 58f);
            _value.rectTransform.anchoredPosition = new Vector2(pillLeft, 0f);

            _resetRt = Rect("Reset", Root);
            _resetRt.Anchor(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f));
            _resetRt.sizeDelta = new Vector2(resetD, Mathf.Min(Height, resetD));
            _resetRt.anchoredPosition = new Vector2(resetLeft, 0f);
            _resetImg = Panel("ResetSurface", _resetRt, ControlBg).Round(RadiusControl);
            _resetImg.rectTransform.Anchor(Vector2.one * 0.5f, Vector2.one * 0.5f, Vector2.one * 0.5f);
            _resetImg.rectTransform.anchoredPosition = Vector2.zero;
            _resetImg.rectTransform.sizeDelta = new Vector2(resetFace, resetFace);
            var icon = ResetIcon;
            if (icon != null)
            {
                var iconRt = Rect("ResetIcon", _resetRt);
                iconRt.Anchor(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
                iconRt.sizeDelta = new Vector2(resetFace * 0.55f, resetFace * 0.55f);
                var iconImg = iconRt.gameObject.AddComponent<Image>();
                iconImg.sprite = icon;
                iconImg.preserveAspect = true;
                iconImg.color = TextPrimary;
                iconImg.raycastTarget = false;
            }

            ApplyVisual();
            return this;
        }


        private int _lastPct = int.MinValue;
        private void ApplyVisual()
        {
            float v = Mathf.Clamp(_get(), _min, _max);
            float t = Mathf.Approximately(_max, _min) ? 0f : (v - _min) / (_max - _min);
            _fill.sizeDelta = new Vector2(_trackW * t, SliderThickness);
            bool boosted = v > 1.005f;
            _fillImg.color = boosted ? FillBoost : Accent;
            _knob.anchoredPosition = new Vector2(_trackW * t, 0f);
            int pct = Mathf.RoundToInt(v * 100f);
            _value.color = v < 0.005f ? TextMuted : boosted ? FillBoost : TextPrimary;
            if (pct != _lastPct)
            {
                _lastPct = pct;
                _value.text = $"{pct}%";
            }
        }

        internal void SetRoute(string route)
        {
            if (_routeLabel != route) _route.text = _routeLabel = route;
        }

        public void SetLevel(float level, bool speaking)
        {
            _levelMeter.SetLevel(level, speaking);
        }

        public bool HasVisibleMeter => _levelMeter.HasVisibleSignal;

        /// <summary>
        /// Privacy transitions must not use the normal release animation: even a short decaying
        /// meter would identify the speaker that just became concealed or was remapped.
        /// </summary>
        public void ClearLevelImmediately()
        {
            _levelMeter.ClearImmediately();
            var glow = _glowColor;
            glow.a = 0f;
            _avatarGlow.color = glow;
        }

        public override void OnMouseDown()
        {
            if (!PointerWithinClip) return;
            if (PointerDown && Contains(_resetRt))
            {
                RebindRow.CancelCaptureForExternalPointer();
                _onChange(1f);
                _onCommit();
                ApplyVisual();
                return;
            }
            if (Contains(_hitBand) || Contains(_knob))
            {
                RebindRow.CancelCaptureForExternalPointer();
                _dragging = true;
                ApplyFromMouse();
            }
        }

        public override void OnMouseDrag()
        {
            if (_dragging) ApplyFromMouse();
        }

        public override void OnMouseUp()
        {
            if (_dragging && _changed) { _onCommit(); _changed = false; }
            _dragging = false;
        }

        private void ApplyFromMouse()
        {
            if (!LocalPoint(_track, out var lp)) return;
            float t = Mathf.Clamp01(lp.x / _trackW);
            float v = (float)Math.Round(_min + t * (_max - _min), 2);
            if (Mathf.Abs(v - _get()) < 0.0001f) return;
            _onChange(v);
            _changed = true;
            ApplyVisual();
        }

        public override void Tick(float dt)
        {
            TickHover();
            if (!_dragging) ApplyVisual();
            bool overReset = PointerWithinClip && Contains(_resetRt);
            _resetImg.color = Lerp(_resetImg.color, overReset ? ControlHover : ControlBg, 0.25f);
#if !ANDROID
            if (overReset)
                RequestTooltip("Reset volume", "Restore this player's playback volume to 100%.", plainTextDescription: true);
#endif

            _levelMeter.Tick(dt);
            float shown = _levelMeter.DisplayLevel;
            var g = _glowColor; g.a = _levelMeter.IsSpeaking ? 0.30f + 0.45f * shown : 0f;
            _avatarGlow.color = g;
        }
    }
}
