using System;
#if STARLIGHT
using UnityEngine.Networking;
#else
using System.Threading.Tasks;
#endif
using TMPro;
using UnityEngine;
using VoiceChatPlugin.VoiceChat;
using Object = UnityEngine.Object;

namespace VoiceChatPlugin;

internal static class PerfectCommsUpdateNotifier
{
#if ANDROID
    private const float PanelWidth = 508f;
    private const float TitleSize = 28f;
    private const float ButtonHeight = 76f;
    private const float DownloadWidth = 244f;
#else
    private const float PanelWidth = 456f;
    private const float TitleSize = 26f;
    private const float ButtonHeight = 52f;
    private const float DownloadWidth = 216f;
#endif
    private const float Pad = 18f;
    private const float DownloadX = PanelWidth - Pad - DownloadWidth;
    private const float DismissWidth = DownloadX - 14f - Pad;

    private static GameObject? _root;
    private static RectTransform? _rootRect;
    private static CanvasGroup? _group;
    private static MainMenuManager? _owner;
    private static VoiceUiKit.ActionButton? _downloadButton;
    private static VoiceUiKit.ActionButton? _dismissButton;
    private static float _appear;
    private static int _tickFrame = -1;
#if STARLIGHT
    private static UnityWebRequest? _checkRequest;
#else
    private static Task<PerfectCommsUpdateInfo?>? _checkTask;
#endif
    private static int _mainMenuLoadId;
    private static int _shownLoadId;

    internal static bool CursorOverNotice =>
        _rootRect != null && _rootRect.gameObject.activeInHierarchy && VoiceUiKit.Contains(_rootRect);

    internal static void OnMainMenuLoaded()
    {
        _mainMenuLoadId++;
        _shownLoadId = -1;
        Clear();
        var settings = VoiceSettings.Instance;
        if (settings?.UpdateNotificationsEnabled.Value == false)
        {
            _shownLoadId = _mainMenuLoadId;
            return;
        }
#if !STARLIGHT
        _checkTask = PerfectCommsUpdateClient.GetLatestAsync(settings?.UpdateNotificationUrl.Value ?? "");
#endif
    }

    internal static void Update(MainMenuManager menu)
    {
        TickUi();
        if (ShouldDefer || VoiceUiKit.BlockGameInput) return;
        if (_root != null) return;
        if (_shownLoadId == _mainMenuLoadId) return;
        PerfectCommsUpdateInfo? info;
        try
        {
#if STARLIGHT
            if (_checkRequest == null)
            {
                VoiceChatPluginMain.Logger.LogInfo("[PC-BOOT] Starlight main menu: checking for updates");
                string url = PerfectCommsUpdateClient.BuildUrl(VoiceSettings.Instance?.UpdateNotificationUrl.Value ?? "");
                _checkRequest = UnityWebRequest.Get(url);
                _checkRequest.timeout = 5;
                _checkRequest.SetRequestHeader("Accept", "application/vnd.github+json");
                _checkRequest.SetRequestHeader("User-Agent", $"PerfectComms/{VoiceChatPluginMain.Version}");
                _checkRequest.SendWebRequest();
                return;
            }

            if (!_checkRequest.isDone) return;
            if (_checkRequest.result != UnityWebRequest.Result.Success)
                throw new InvalidOperationException(_checkRequest.error);
            info = PerfectCommsUpdateClient.ParseUpdateInfo(_checkRequest.downloadHandler.text);
            VoiceChatPluginMain.Logger.LogInfo("[PC-BOOT] Starlight main menu: update check finished");
#else
            if (_checkTask == null || !_checkTask.IsCompleted) return;
            info = _checkTask.Result;
#endif
        }
        catch (Exception ex)
        {
#if STARLIGHT
            VoiceChatPluginMain.Logger.LogWarning("[PC-BOOT] Starlight main menu: update check failed: " + ex.Message);
#else
            VoiceDiagnostics.DebugWarning("[VC] Update notification check failed: " + ex.Message);
#endif
            info = null;
        }

        _shownLoadId = _mainMenuLoadId;
#if STARLIGHT
        DisposeRequest();
#endif
        if (!ShouldShow(info)) return;
        Show(menu, info!);
    }

#if STARLIGHT
    private static void DisposeRequest()
    {
        _checkRequest?.Dispose();
        _checkRequest = null;
    }
#endif

    internal static void Clear()
    {
#if STARLIGHT
        DisposeRequest();
#else
        _checkTask = null;
#endif
        if (_root != null)
        {
            _root.SetActive(false);
            Object.Destroy(_root);
        }
        _root = null;
        _rootRect = null;
        _group = null;
        _owner = null;
        _downloadButton = null;
        _dismissButton = null;
        _appear = 0f;
    }

    private static bool ShouldDefer
    {
        get
        {
#if WINDOWS
            if (VoiceHelperBlockedNotice.Root != null) return true;
#endif
            return VoiceFirstRunSetup.ShouldDeferMainMenuPopups || VoiceUiKit.AnyPanelOpen;
        }
    }

    private static bool ShouldShow(PerfectCommsUpdateInfo? info)
    {
        if (info == null || !info.Enabled) return false;

        if (info.ShowEveryMainMenu) return true;
        return PerfectCommsUpdateClient.IsNewerThanCurrent(info.LatestVersion);
    }

    private static void Show(MainMenuManager menu, PerfectCommsUpdateInfo info)
    {
#if STARLIGHT
        VoiceChatPluginMain.Logger.LogInfo("[PC-BOOT] Starlight main menu: showing update notice");
#endif
        VoiceUiKit.EnsureCanvas();
        _owner = menu;
        _rootRect = VoiceUiKit.Rect("PerfectComms_UpdateNotification", VoiceUiKit.Canvas.transform);
        _rootRect.Anchor(new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(1f, 0f));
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
        logo.rectTransform.Anchor(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f));
        logo.rectTransform.sizeDelta = new Vector2(44f, 44f);
        logo.rectTransform.anchoredPosition = new Vector2(Pad, -18f);
        const float textLeft = Pad + 56f;
        const float textWidth = PanelWidth - textLeft - Pad;
        var title = VoiceUiKit.Text("Title", _rootRect,
            string.IsNullOrWhiteSpace(info.Title) ? "Update available" : info.Title.Trim(),
            TitleSize, VoiceUiKit.TextBright, TextAlignmentOptions.Left, FontStyles.Bold);
        title.richText = false;
        title.enableWordWrapping = true;
        title.overflowMode = TextOverflowModes.Ellipsis;
        title.rectTransform.Anchor(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f));
        float titleHeight = Mathf.Clamp(Mathf.Ceil(title.GetPreferredValues(title.text, textWidth, 0f).y), 40f, 80f);
        title.rectTransform.sizeDelta = new Vector2(textWidth, titleHeight);
        title.rectTransform.anchoredPosition = new Vector2(textLeft, -14f);
        string releaseUrl = info.ReleaseUrl;
        bool hasRelease = !string.IsNullOrWhiteSpace(releaseUrl);
        var version = VoiceUiKit.Text("Version", _rootRect,
            !string.IsNullOrWhiteSpace(info.LatestVersion) ? "Version " + info.LatestVersion.Trim()
                : hasRelease ? "View the latest release." : "Release link unavailable.",
            23f, VoiceUiKit.TextMuted, TextAlignmentOptions.Left);
        version.richText = false;
        version.overflowMode = TextOverflowModes.Ellipsis;
        version.rectTransform.Anchor(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f));
        version.rectTransform.sizeDelta = new Vector2(textWidth, 34f);
        version.rectTransform.anchoredPosition = new Vector2(textLeft, -14f - titleHeight);
        float buttonY = -64f - titleHeight;
        _rootRect.sizeDelta = new Vector2(PanelWidth, -buttonY + ButtonHeight + Pad);

        _dismissButton = new VoiceUiKit.ActionButton(_rootRect, "Dismiss", hasRelease ? DismissWidth : DownloadWidth,
            ButtonHeight, hasRelease ? Pad : DownloadX, buttonY,
            hasRelease ? VoiceUiKit.ButtonKind.Secondary : VoiceUiKit.ButtonKind.Primary, Clear);
        if (hasRelease)
            _downloadButton = new VoiceUiKit.ActionButton(_rootRect, "View release", DownloadWidth, ButtonHeight,
                DownloadX, buttonY, VoiceUiKit.ButtonKind.Primary, () =>
                {
                    Application.OpenURL(releaseUrl);
                    Clear();
                });
        ApplyPresentation();
        VoiceDiagnostics.DebugInfo($"[VC] Showing update notification: {info.Title}");
    }

    internal static void TickUi()
    {
        if (_tickFrame == Time.frameCount) return;
        _tickFrame = Time.frameCount;
        if (_root == null) return;
        if (_owner == null)
        {
            Clear();
            return;
        }
        bool visible = _owner.gameObject.activeInHierarchy && !ShouldDefer;
        if (_root.activeSelf != visible) _root.SetActive(visible);
        if (!visible) return;
        _appear = Mathf.MoveTowards(_appear, 1f, Time.unscaledDeltaTime / 0.18f);
        ApplyPresentation();
        bool input = _appear >= 1f && !VoiceUiKit.BlockGameInput;
        _downloadButton?.Tick(Time.unscaledDeltaTime, input);
        _dismissButton?.Tick(Time.unscaledDeltaTime, input);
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
                Mathf.Max(0f, safe.height - 48f) / _rootRect.sizeDelta.y));
        float eased = 1f - Mathf.Pow(1f - _appear, 3f);
        float scale = fit * Mathf.Lerp(0.98f, 1f, eased);
        _rootRect.localScale = new Vector3(scale, scale, 1f);
        _rootRect.anchoredPosition = new Vector2(
            safe.xMax - canvas.xMax - 24f, safe.yMin - canvas.yMin + 24f);
        _group.alpha = eased;
    }

}
