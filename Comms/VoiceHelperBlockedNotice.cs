#if WINDOWS
using System;
using System.IO;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace VoiceChatPlugin.VoiceChat;

/// <summary>
/// Centered card that explains how to restore the native audio helper after antivirus removed or
/// blocked it. Opens once per <see cref="VoiceHelperBlockState.Episode"/> in the main menu or
/// lobby; Close hides it until the next episode.
/// </summary>
internal static class VoiceHelperBlockedNotice
{
    internal const string GuideUrl =
        "https://artriy.github.io/Perfect-Comms/troubleshooting#antivirus-blocks-voice-chat";

    private const float PanelWidth = 844f;
    private const float Pad = 24f;
    private const float StepTextLeft = 80f;
    private const float StepTextWidth = PanelWidth - StepTextLeft - Pad;
    private const float StepGap = 16f;
    private const float ButtonHeight = 52f;

    private static GameObject? _root;
    private static RectTransform? _rootRect;
    private static CanvasGroup? _group;
    private static VoiceUiKit.ActionButton? _openFolderButton;
    private static VoiceUiKit.ActionButton? _retryButton;
    private static VoiceUiKit.ActionButton? _guideButton;
    private static VoiceUiKit.ActionButton? _closeButton;
    private static float _panelHeight;
    private static float _appear;
    private static int _tickFrame = -1;
    private static int _autoShownEpisode;
    private static VoiceHelperBlockKind _builtKind;
    private static string _builtRoot = string.Empty;

    internal static RectTransform? Root => _rootRect;

    internal static bool CursorOverNotice =>
        _rootRect != null && _rootRect.gameObject.activeInHierarchy && VoiceUiKit.Contains(_rootRect);

    internal static bool CanShowInCurrentPhase =>
        VoiceSceneState.ResolvePhase() is VoiceGamePhase.Menu or VoiceGamePhase.Lobby;

    internal static void Show()
    {
        var kind = VoiceHelperBlockState.Kind;
        if (kind == VoiceHelperBlockKind.None)
            return;
        _autoShownEpisode = VoiceHelperBlockState.Episode;
        if (_root != null && _builtKind == kind && _builtRoot == VoiceHelperBlockState.CacheRoot)
            return;
        Clear();
        Build(kind, VoiceHelperBlockState.CacheRoot);
    }

    internal static void Clear()
    {
        if (_root != null)
        {
            _root.SetActive(false);
            Object.Destroy(_root);
        }
        _root = null;
        _rootRect = null;
        _group = null;
        _openFolderButton = null;
        _retryButton = null;
        _guideButton = null;
        _closeButton = null;
        _appear = 0f;
    }

    internal static void TickUi()
    {
        if (_tickFrame == Time.frameCount) return;
        _tickFrame = Time.frameCount;

        var kind = VoiceHelperBlockState.Kind;
        if (kind == VoiceHelperBlockKind.None)
        {
            if (_root != null) Clear();
            return;
        }

        var phase = VoiceSceneState.ResolvePhase();
        bool phaseAllowed = phase == VoiceGamePhase.Lobby ||
            (phase == VoiceGamePhase.Menu && !VoiceFirstRunSetup.ShouldDeferMainMenuPopups);
        if (_root == null)
        {
            if (phaseAllowed && !VoiceUiKit.BlockGameInput &&
                _autoShownEpisode != VoiceHelperBlockState.Episode)
                Show();
            if (_root == null) return;
        }
        else if (_builtKind != kind || _builtRoot != VoiceHelperBlockState.CacheRoot)
        {
            Clear();
            Build(kind, VoiceHelperBlockState.CacheRoot);
        }

        bool visible = phaseAllowed && !VoiceUiKit.AnyPanelOpen;
        if (_root!.activeSelf != visible) _root.SetActive(visible);
        if (!visible) return;
        _appear = Mathf.MoveTowards(_appear, 1f, Time.unscaledDeltaTime / 0.18f);
        ApplyPresentation();
        bool input = _appear >= 1f && !VoiceUiKit.BlockGameInput;
        if (input && Input.GetKeyDown(KeyCode.Escape))
        {
            VoiceUiKit.SwallowClick();
            Clear();
            return;
        }
        _retryButton?.SetText(CanRetry ? "Retry" : "Wait...");
        _openFolderButton?.Tick(Time.unscaledDeltaTime, input);
        _retryButton?.Tick(Time.unscaledDeltaTime, input);
        _guideButton?.Tick(Time.unscaledDeltaTime, input);
        _closeButton?.Tick(Time.unscaledDeltaTime, input);
    }

    internal static bool CanRetry => !VoiceChatRoom.IsLocalVoiceRefreshCoolingDown;

    internal static void Retry()
    {
        bool hasRoom = VoiceChatRoom.Current != null;
        bool started = hasRoom && VoiceChatRoom.RequestLocalVoiceRefreshFromHelperNotice();
        var outcome = HelperRetryPolicy.Decide(hasRoom, started);
        VoiceDiagnostics.Log(
            "voice.helper_blocked.retry",
            $"outcome={outcome} kind={VoiceHelperBlockState.Kind} episode={VoiceHelperBlockState.Episode}");
        switch (outcome)
        {
            case HelperRetryOutcome.RefreshStarted:
                Clear();
                break;
            case HelperRetryOutcome.ClearedWithoutRoom:
                VoiceHelperBlockState.Clear();
                Clear();
                break;
        }
    }

    internal static void OpenGuide() => Application.OpenURL(GuideUrl);

    internal static void OpenHelperFolder()
    {
        var folder = VoiceHelperBlockState.CacheRoot;
        if (string.IsNullOrWhiteSpace(folder))
            return;
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex)
        {
            VoiceDiagnostics.DebugWarning("[VC] Could not create the helper folder: " + ex.Message);
            folder = Path.GetDirectoryName(folder) ?? folder;
        }
        var explorer = new System.Diagnostics.ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        explorer.ArgumentList.Add(folder);
        try
        {
            System.Diagnostics.Process.Start(explorer)?.Dispose();
        }
        catch (Exception ex)
        {
            VoiceDiagnostics.DebugWarning("[VC] Could not open the helper folder: " + ex.Message);
        }
    }

    private static void Build(VoiceHelperBlockKind kind, string cacheRoot)
    {
        VoiceUiKit.EnsureCanvas();
        VoiceUiKit.EnsureDriver();
        _builtKind = kind;
        _builtRoot = cacheRoot;
        bool confirmed = kind == VoiceHelperBlockKind.Confirmed;

        _rootRect = VoiceUiKit.Rect("PerfectComms_HelperBlockedNotice", VoiceUiKit.Canvas.transform);
        _rootRect.Anchor(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
        _root = _rootRect.gameObject;
        _group = _root.AddComponent<CanvasGroup>();
        _appear = 0f;

        var border = _root.AddComponent<UnityEngine.UI.Image>();
        border.sprite = VoiceUiKit.Rounded();
        border.Round(VoiceUiKit.RadiusCard);
        border.type = UnityEngine.UI.Image.Type.Sliced;
        border.color = VoiceUiKit.Divider;
        border.raycastTarget = false;
        var surface = VoiceUiKit.Panel("Surface", _rootRect, VoiceUiKit.PanelInner).Round(VoiceUiKit.RadiusCard - 1f);
        surface.rectTransform.Anchor(Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f));
        surface.rectTransform.offsetMin = Vector2.one;
        surface.rectTransform.offsetMax = -Vector2.one;

        var logo = VoiceUiKit.Rect("Logo", _rootRect).gameObject.AddComponent<UnityEngine.UI.Image>();
        logo.sprite = VoiceUiBranding.Logo();
        logo.preserveAspect = true;
        logo.raycastTarget = false;
        TopLeft(logo.rectTransform, Pad, -20f, 44f, 44f);

        var title = VoiceUiKit.Text("Title", _rootRect,
            VoiceConnectionStatusPolicy.HelperBlockedTitle(kind),
            30f, VoiceUiKit.TextBright, TextAlignmentOptions.Left, FontStyles.Bold);
        title.richText = false;
        TopLeft(title.rectTransform, StepTextLeft, -20f, StepTextWidth - 150f, 44f);
        var status = VoiceUiKit.Text("Status", _rootRect, "Voice off", 23f,
            VoiceUiKit.Danger, TextAlignmentOptions.Right, FontStyles.Bold);
        TopLeft(status.rectTransform, PanelWidth - Pad - 140f, -20f, 140f, 44f);

        var subtitle = Wrapped("Subtitle", confirmed
                ? "Your antivirus removed or blocked the Perfect Comms audio helper."
                : "The Perfect Comms audio helper keeps stopping before voice can start.",
            23f, VoiceUiKit.TextMuted, StepTextWidth);
        float subtitleHeight = Preferred(subtitle, StepTextWidth);
        TopLeft(subtitle.rectTransform, StepTextLeft, -68f, StepTextWidth, subtitleHeight);

        float y = -84f - subtitleHeight;
        var divider = VoiceUiKit.Panel("Divider", _rootRect, VoiceUiKit.Divider, false);
        TopLeft(divider.rectTransform, Pad, y, PanelWidth - Pad * 2f, 1f);
        y = Step(1, y - 18f,
            "Open <b>Windows Security</b> > Virus & threat protection > <b>Protection history</b>, " +
            "then restore or allow <b>PerfectCommsAudio.exe</b>. " +
            "If you use another antivirus, check its quarantine.");

        y = Step(2, y, "Add this folder as an antivirus exclusion:") + StepGap - 10f;
        const float folderButtonWidth = 156f;
        const float fieldWidth = StepTextWidth - folderButtonWidth - 16f;
        const float pathWidth = fieldWidth - 32f;
        var field = VoiceUiKit.Panel("FolderField", _rootRect, VoiceUiKit.ControlBg).Round(VoiceUiKit.RadiusField);
        var folder = VoiceUiKit.Text("FolderPath", field.rectTransform,
            string.IsNullOrWhiteSpace(cacheRoot) ? "Folder unavailable" : cacheRoot, 21f,
            VoiceUiKit.TextPrimary, TextAlignmentOptions.Left);
        folder.richText = false;
        folder.enableWordWrapping = true;
        float fieldHeight = Mathf.Max(ButtonHeight, Preferred(folder, pathWidth) + 20f);
        TopLeft(field.rectTransform, StepTextLeft, y, fieldWidth, fieldHeight);
        TopLeft(folder.rectTransform, 16f, 0f, pathWidth, fieldHeight);
        _openFolderButton = new VoiceUiKit.ActionButton(_rootRect, "Open folder", folderButtonWidth, ButtonHeight,
            PanelWidth - Pad - folderButtonWidth, y - (fieldHeight - ButtonHeight) * 0.5f,
            VoiceUiKit.ButtonKind.Secondary, OpenHelperFolder,
            () => !string.IsNullOrWhiteSpace(VoiceHelperBlockState.CacheRoot));
        y -= fieldHeight + StepGap;

        y = Step(3, y, "Press <b>Retry</b>. Voice starts as soon as the helper runs.");

        float buttonsY = y - 8f;
        _guideButton = new VoiceUiKit.ActionButton(_rootRect, "Open guide", 156f, ButtonHeight,
            Pad, buttonsY, VoiceUiKit.ButtonKind.Secondary, OpenGuide);
        _closeButton = new VoiceUiKit.ActionButton(_rootRect, "Close", 120f, ButtonHeight,
            PanelWidth - Pad - 264f, buttonsY, VoiceUiKit.ButtonKind.Secondary, Clear);
        _retryButton = new VoiceUiKit.ActionButton(_rootRect, "Retry", 128f, ButtonHeight,
            PanelWidth - Pad - 128f, buttonsY, VoiceUiKit.ButtonKind.Primary, Retry, () => CanRetry);

        _panelHeight = -buttonsY + ButtonHeight + Pad;
        _rootRect.sizeDelta = new Vector2(PanelWidth, _panelHeight);
        ApplyPresentation();
        VoiceUiKit.RaiseAbove(_rootRect);
        VoiceDiagnostics.Log(
            "voice.helper_blocked.notice",
            $"event=shown kind={kind} episode={VoiceHelperBlockState.Episode}");
    }

    private static float Step(int number, float y, string richText)
    {
        var digit = VoiceUiKit.Text("StepNumber" + number, _rootRect!, number + ".", 23f,
            VoiceUiKit.TextMuted, TextAlignmentOptions.TopLeft, FontStyles.Bold);
        TopLeft(digit.rectTransform, Pad, y, StepTextLeft - Pad, 36f);

        var text = Wrapped("StepText" + number, richText, 23f, VoiceUiKit.TextPrimary, StepTextWidth);
        float height = Preferred(text, StepTextWidth);
        TopLeft(text.rectTransform, StepTextLeft, y, StepTextWidth, height);
        return y - height - StepGap;
    }

    private static TextMeshProUGUI Wrapped(string name, string content, float size, Color32 color, float width)
    {
        var text = VoiceUiKit.Text(name, _rootRect!, content, size, color, TextAlignmentOptions.TopLeft);
        text.enableWordWrapping = true;
        text.lineSpacing = 4f;
        text.rectTransform.Anchor(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f));
        text.rectTransform.sizeDelta = new Vector2(width, 0f);
        return text;
    }

    private static float Preferred(TextMeshProUGUI text, float width)
        => Mathf.Ceil(text.GetPreferredValues(text.text, width, 0f).y);

    private static void TopLeft(RectTransform rect, float x, float y, float width, float height)
    {
        rect.Anchor(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f));
        rect.sizeDelta = new Vector2(width, height);
        rect.anchoredPosition = new Vector2(x, y);
    }

    private static void ApplyPresentation()
    {
        if (_rootRect == null || _group == null) return;
        Rect canvas = VoiceUiKit.CanvasRect.rect;
        Rect safe = canvas;
        Rect screenSafe = Screen.safeArea;
        if (Screen.width > 0 && Screen.height > 0 && screenSafe.width > 0f && screenSafe.height > 0f)
            safe = Rect.MinMaxRect(
                canvas.xMin + screenSafe.xMin / Screen.width * canvas.width,
                canvas.yMin + screenSafe.yMin / Screen.height * canvas.height,
                canvas.xMin + screenSafe.xMax / Screen.width * canvas.width,
                canvas.yMin + screenSafe.yMax / Screen.height * canvas.height);
        float fit = Mathf.Min(1f,
            Mathf.Min(Mathf.Max(0f, safe.width - 48f) / PanelWidth,
                Mathf.Max(0f, safe.height - 48f) / Mathf.Max(1f, _panelHeight)));
        float eased = 1f - Mathf.Pow(1f - _appear, 3f);
        float scale = fit * Mathf.Lerp(0.98f, 1f, eased);
        _rootRect.localScale = new Vector3(scale, scale, 1f);
        _rootRect.anchoredPosition = new Vector2(
            safe.center.x - canvas.center.x, safe.center.y - canvas.center.y);
        _group.alpha = eased;
    }
}

/// <summary>Voice Settings row shown at the top of every tab while the helper is blocked.</summary>
internal sealed class HelperBlockedBannerRow : VoiceUiKit.Row
{
    internal const float RowHeight = 124f;
    private const float RetryWidth = 104f;
    private const float HowToFixWidth = 144f;
    private const float ButtonHeight = 52f;

    private VoiceUiKit.ActionButton _howToFix = null!;
    private VoiceUiKit.ActionButton _retry = null!;

    internal HelperBlockedBannerRow Build(RectTransform pane, float width, float y)
    {
        var kind = VoiceHelperBlockState.Kind;
        BuildBase(pane, VoiceConnectionStatusPolicy.HelperBlockedTitle(kind), width, y, RowHeight);

        float textWidth = width - 2f * EdgePad - HowToFixWidth - RetryWidth - 36f;
        Title.fontSize = 28f;
        Title.fontSizeMax = 28f;
        Title.fontSizeMin = 23f;
        Title.fontStyle = FontStyles.Bold;
        Title.color = VoiceUiKit.Danger;
        Title.richText = false;
        Title.rectTransform.Anchor(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f));
        Title.rectTransform.sizeDelta = new Vector2(textWidth, 38f);
        Title.rectTransform.anchoredPosition = new Vector2(EdgePad, -12f);

        var detail = VoiceUiKit.Text("BannerDetail", Root,
            "Restore or allow PerfectCommsAudio.exe in your antivirus, then press Retry.",
            22f, VoiceUiKit.TextMuted, TextAlignmentOptions.TopLeft);
        detail.richText = false;
        detail.enableWordWrapping = true;
        detail.rectTransform.Anchor(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f));
        detail.rectTransform.sizeDelta = new Vector2(textWidth, 62f);
        detail.rectTransform.anchoredPosition = new Vector2(EdgePad, -52f);

        float buttonY = -(RowHeight - ButtonHeight) * 0.5f;
        float retryX = width - EdgePad - RetryWidth;
        _retry = new VoiceUiKit.ActionButton(Root, "Retry", RetryWidth, ButtonHeight,
            retryX, buttonY, VoiceUiKit.ButtonKind.Primary, VoiceHelperBlockedNotice.Retry,
            () => VoiceHelperBlockedNotice.CanRetry);
        _howToFix = new VoiceUiKit.ActionButton(Root, "How to fix", HowToFixWidth, ButtonHeight,
            retryX - 10f - HowToFixWidth, buttonY, VoiceUiKit.ButtonKind.Secondary, HowToFix);
        return this;
    }

    private static void HowToFix()
    {
        if (!VoiceHelperBlockedNotice.CanShowInCurrentPhase)
        {
            VoiceHelperBlockedNotice.OpenGuide();
            return;
        }
        VoiceSettingsPanel.ForceClose();
        VoiceHelperBlockedNotice.Show();
    }

    public override void OnMouseDown()
    {
        if (_howToFix.IsPointerOver)
        {
            VoiceUiKit.RebindRow.CancelCaptureForExternalPointer();
            HowToFix();
        }
        else if (_retry.IsPointerOver)
        {
            VoiceUiKit.RebindRow.CancelCaptureForExternalPointer();
            VoiceHelperBlockedNotice.Retry();
        }
    }

    public override void Tick(float dt)
    {
        var kind = VoiceHelperBlockState.Kind;
        if (kind != VoiceHelperBlockKind.None)
        {
            var title = VoiceConnectionStatusPolicy.HelperBlockedTitle(kind);
            if (Title.text != title) Title.text = title;
        }
        _retry.SetText(VoiceHelperBlockedNotice.CanRetry ? "Retry" : "Wait...");
        _howToFix.Tick(dt, allowInput: false);
        _retry.Tick(dt, allowInput: false);
    }
}
#endif
