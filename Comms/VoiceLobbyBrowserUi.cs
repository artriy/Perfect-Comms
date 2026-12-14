using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using InnerNet;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using static UnityEngine.UI.Button;
using Object = UnityEngine.Object;

namespace VoiceChatPlugin.VoiceChat;

internal static class VoiceLobbyBrowserUi
{
    private const int SortBase = 32740;
#if ANDROID
    private const float PanelWidth = 1400f;
    private const float PanelHeight = 850f;
    private const float ButtonHeight = 72f;
    private const float JoinWidth = 200f;
    private const float FieldHeight = 80f;
    private const float ScrollbarWidth = 44f;
    private const string EditorHint = "Tap a field to edit it.";
    private static TouchScreenKeyboard? _editorKeyboard;
#else
    private const float PanelWidth = 1232f;
    private const float PanelHeight = 832f;
    private const float ButtonHeight = 52f;
    private const float JoinWidth = 180f;
    private const float FieldHeight = 64f;
    private const float ScrollbarWidth = 28f;
    private const string EditorHint = "Tab: switch field     Enter: save     Esc: cancel";
#endif
    private const float RowHeight = 132f;
    private const float ListTop = 62f;
    private const float FooterHeight = ButtonHeight + 20f;
    private const int TitleLimit = 40;
    private const int LanguageLimit = 16;
    private const float PanelAnimationSeconds = 0.18f;
    private static VoiceUiKit.PanelShell? _shell;
    private static RectTransform? _directoryRoot;
    private static RectTransform? _editorRoot;
    private static RectTransform? _listClip;
    private static RectTransform? _rowsRoot;
    private static RectTransform? _scrollbar;
    private static RectTransform? _scrollThumb;
    private static Image? _scrollThumbImage;
    private static TextMeshProUGUI? _statusText;
    private static TextMeshProUGUI? _emptyTitle;
    private static TextMeshProUGUI? _emptyDescription;
    private static TextMeshProUGUI? _titleValue;
    private static TextMeshProUGUI? _languageValue;
    private static TextMeshProUGUI? _titleCount;
    private static TextMeshProUGUI? _languageCount;
    private static Image? _titleFocus;
    private static Image? _languageFocus;
    private static RectTransform? _titleField;
    private static RectTransform? _languageField;
    private static VoiceUiKit.ActionButton? _refreshButton;
    private static VoiceUiKit.ActionButton? _infoButton;
    private static VoiceUiKit.ActionButton? _saveButton;
    private static VoiceUiKit.ActionButton? _cancelButton;
    private static MainMenuManager? _menu;
    private static GameObject? _buttonObj;
#if !STARLIGHT
    private static GameObject? _buttonVisualObj;
    private static bool _buttonInputCached;
    private static bool _buttonVisualsPrepared;
    private static Sprite? _voiceButtonSprite;
#endif
    private static readonly List<ListingRow> _rows = new();
    private static readonly Dictionary<string, ListingRow> _rowByIdentity = new(StringComparer.OrdinalIgnoreCase);
    private static bool _panelVisible;
    private static bool _panelClosing;
    private static float _panelAnimation;
    private static bool _editorOpen;
    private static bool _editingLanguage;
    private static ListingRow? _focusedLobby;
    private static string _editTitle = "";
    private static string _editLanguage = "";
    private static DateTime _nextLiveAgeTickUtc = DateTime.MinValue;
    private static float _scroll;
    private static readonly VoiceSettingsScrollPolicy.SmoothScroller _smoothScroll = new();
    private static bool _scrollDragging;
    private static float _scrollDragOffset;
    private static int _lastUpdateFrame = -1;
    private static int _openedFrame = -1;

    internal static bool IsOpen => _shell != null && _shell.Root != null && (_panelVisible || _panelClosing);

#if STARLIGHT
    internal static void EnsureMainMenuButton(MainMenuManager menu)
    {
        var play = menu.PlayOnlineButton;
        if (play == null || !play.isActiveAndEnabled || VoiceUiKit.AnyPanelOpen) return;

        if (_menu != menu)
        {
            if (_buttonObj != null) Object.Destroy(_buttonObj);
            _buttonObj = null;
            _menu = menu;
            VoiceChatPluginMain.Logger.LogInfo("[PC-BOOT] Starlight menu: creating lobby browser button");
            var sprite = VoiceChatHudState.LoadSprite("VoiceChatPlugin.Resources.LobbyBrowserButton.png", highQuality: true);
            if (sprite == null)
            {
                VoiceChatPluginMain.Logger.LogWarning("[PC-BOOT] Starlight menu: lobby browser artwork unavailable");
                return;
            }

            var root = new GameObject("VC_LobbyBrowserButton");
            root.SetActive(false);
            root.layer = play.gameObject.layer;
            root.transform.SetParent(play.transform.parent, false);
            root.transform.localScale = new Vector3(5.4f, 5.4f, 1f);
            var renderer = root.AddComponent<SpriteRenderer>();
            renderer.sprite = sprite;
            renderer.sortingLayerName = "UI";
            renderer.sortingOrder = SortBase + 7;

            var collider = root.AddComponent<BoxCollider2D>();
            collider.size = sprite.bounds.size;
            var button = root.AddComponent<PassiveButton>();
            button.Colliders = new Il2CppReferenceArray<Collider2D>(new Collider2D[] { collider });
            button.OnClick = new ButtonClickedEvent();
            button.OnClick.AddListener((Action)TogglePanel);
            button.OnMouseOver = new UnityEngine.Events.UnityEvent();
            button.OnMouseOut = new UnityEngine.Events.UnityEvent();
            _buttonObj = root;
        }

        if (_buttonObj == null) return;
        _buttonObj.transform.localPosition = play.transform.localPosition + new Vector3(1.62f, 0.175f, -60.5f);
        UpdateMainMenuButtonVisibility();
    }
#else
    internal static void EnsureMainMenuButton(MainMenuManager menu)
    {
        if (menu.PlayOnlineButton == null) return;
        _menu = menu;
        if (_buttonObj == null)
        {
            _buttonObj = Object.Instantiate(menu.PlayOnlineButton.gameObject, menu.PlayOnlineButton.transform.parent);
            _buttonObj.name = "VC_LobbyBrowserButton";
            foreach (var text in _buttonObj.GetComponentsInChildren<TextMeshPro>(true))
                text.text = "";
            HideButtonRenderers(_buttonObj);
            _buttonVisualsPrepared = false;
            _buttonInputCached = false;
            var button = _buttonObj.GetComponent<PassiveButton>();
            button.OnClick = new ButtonClickedEvent();
            button.OnClick.AddListener((Action)TogglePanel);
        }

        _buttonObj.transform.SetParent(menu.PlayOnlineButton.transform.parent, false);
        _buttonObj.transform.localPosition = menu.PlayOnlineButton.transform.localPosition + new Vector3(1.62f, 0f, -60f);
        _buttonObj.transform.localScale = new Vector3(
            menu.PlayOnlineButton.transform.localScale.x * 0.28f,
            menu.PlayOnlineButton.transform.localScale.y,
            menu.PlayOnlineButton.transform.localScale.z);
        var passive = _buttonObj.GetComponent<PassiveButton>();
        if (!_buttonInputCached)
        {
            var colliders = _buttonObj.GetComponentsInChildren<Collider2D>(true);
            if (colliders.Length > 0)
            {
                var colliderArray = new Il2CppReferenceArray<Collider2D>(colliders.Length);
                for (int i = 0; i < colliders.Length; i++) colliderArray[i] = colliders[i];
                passive.ClickMask = colliders[0];
                passive.Colliders = colliderArray;
            }
            _buttonInputCached = true;
        }
        passive.enabled = true;
        passive.SetButtonEnableState(true);
        HideButtonRenderers(_buttonObj);
        if (!_buttonVisualsPrepared)
        {
            foreach (var renderer in _buttonObj.GetComponentsInChildren<SpriteRenderer>(true))
            {
                renderer.sortingLayerName = "UI";
                renderer.sortingOrder = SortBase + 5;
            }
            foreach (var text in _buttonObj.GetComponentsInChildren<TextMeshPro>(true))
            {
                text.sortingLayerID = SortingLayer.NameToID("UI");
                text.sortingOrder = SortBase + 6;
            }
            _buttonVisualsPrepared = true;
        }
        EnsureButtonArtVisual(menu);
        UpdateMainMenuButtonVisibility();
    }

    private static void HideButtonRenderers(GameObject button)
    {
        foreach (var renderer in button.GetComponentsInChildren<Renderer>(true))
            renderer.enabled = false;
        foreach (var renderer in button.GetComponentsInChildren<SpriteRenderer>(true))
            renderer.color = Color.clear;
    }

    private static void EnsureButtonArtVisual(MainMenuManager menu)
    {
        if (_buttonObj == null) return;
        if (_buttonVisualObj == null)
        {
            if (_voiceButtonSprite == null)
                _voiceButtonSprite = VoiceChatHudState.LoadSprite("VoiceChatPlugin.Resources.LobbyBrowserButton.png", highQuality: true);
            if (_voiceButtonSprite == null) return;
            _buttonVisualObj = new GameObject("VC_LobbyBrowserButtonArt");
            var renderer = _buttonVisualObj.AddComponent<SpriteRenderer>();
            renderer.sprite = _voiceButtonSprite;
            renderer.sortingLayerName = "UI";
            renderer.sortingOrder = SortBase + 7;
        }
        _buttonVisualObj.transform.SetParent(menu.PlayOnlineButton.transform.parent, false);
        _buttonVisualObj.transform.localScale = new Vector3(5.4f, 5.4f, 1f);
        _buttonVisualObj.transform.localPosition = _buttonObj.transform.localPosition + new Vector3(0f, 0.175f, -0.5f);
    }
#endif

    private static void UpdateMainMenuButtonVisibility()
    {
        if (_buttonObj == null) return;
        bool visible = _menu != null && _menu.PlayOnlineButton != null &&
#if STARLIGHT
            _menu.PlayOnlineButton.isActiveAndEnabled &&
#else
            _menu.PlayOnlineButton.gameObject.activeInHierarchy &&
#endif
            !VoiceUiKit.AnyPanelOpen && !VoiceFirstRunSetup.ShouldDeferMainMenuPopups;
        if (_buttonObj.activeSelf != visible) _buttonObj.SetActive(visible);
#if !STARLIGHT
        if (_buttonVisualObj != null) _buttonVisualObj.SetActive(visible);
#endif
    }

    internal static void Clear()
    {
        ForceClose();
        if (_buttonObj != null) Object.Destroy(_buttonObj);
        if (_shell != null && _shell.Root != null) Object.Destroy(_shell.Root);
        _buttonObj = null;
#if !STARLIGHT
        if (_buttonVisualObj != null) Object.Destroy(_buttonVisualObj);
        _buttonVisualObj = null;
        _buttonInputCached = false;
        _buttonVisualsPrepared = false;
#endif
        _menu = null;
        _shell = null;
        _directoryRoot = null;
        _editorRoot = null;
        _listClip = null;
        _rowsRoot = null;
        _scrollbar = null;
        _scrollThumb = null;
        _scrollThumbImage = null;
        _statusText = null;
        _emptyTitle = null;
        _emptyDescription = null;
        _titleValue = null;
        _languageValue = null;
        _titleCount = null;
        _languageCount = null;
        _titleFocus = null;
        _languageFocus = null;
        _titleField = null;
        _languageField = null;
        _refreshButton = null;
        _infoButton = null;
        _saveButton = null;
        _cancelButton = null;
        _rows.Clear();
        _rowByIdentity.Clear();
    }

    internal static void ForceClose()
    {
#if ANDROID
        CloseEditorKeyboard();
#endif
        _panelVisible = false;
        _panelClosing = false;
        _panelAnimation = 0f;
        _editorOpen = false;
        _scrollDragging = false;
        _editTitle = "";
        _editLanguage = "";
        VoiceLobbyLiveBrowserClient.Disconnect();
        ClearRows();
        if (_shell != null && _shell.Root != null)
        {
            _shell.CancelDrag();
            _shell.Group.alpha = 0f;
            _shell.Group.interactable = false;
            _shell.Group.blocksRaycasts = false;
            _shell.Root.SetActive(false);
        }
    }

    internal static void OpenInfoEditor()
    {
        if (VoiceFirstRunSetup.ShouldDeferMainMenuPopups) return;
#if ANDROID
        CloseEditorKeyboard();
#endif
        var settings = VoiceSettings.Instance;
        _editTitle = LimitText(settings?.LobbyBrowserTitle.Value ?? "Perfect Comms", TitleLimit);
        _editLanguage = LimitText(settings?.LobbyBrowserLanguage.Value ?? "English", LanguageLimit);
        _editingLanguage = false;
        _editorOpen = true;
        VoiceLobbyLiveBrowserClient.Disconnect();
        ShowPanelForContent();
        RenderEditor();
    }

    internal static void Update()
    {
        if (_lastUpdateFrame == Time.frameCount) return;
        _lastUpdateFrame = Time.frameCount;
        if (_shell != null && _shell.Root == null) Clear();
        if (_buttonObj != null && _menu == null)
        {
            Clear();
            return;
        }
        UpdateMainMenuButtonVisibility();
        float dt = Mathf.Max(0f, Time.unscaledDeltaTime);
        if (!IsOpen) return;
        if (VoiceFirstRunSetup.IsOpen)
        {
            ForceClose();
            return;
        }
        if (_panelVisible && !_editorOpen)
        {
            EnsureLiveDirectory();
            if (VoiceLobbyLiveBrowserClient.TryConsumeSnapshot(out var listings, out var status))
            {
                _nextLiveAgeTickUtc = DateTime.UtcNow.AddSeconds(1);
                RenderListings(VisibleListings(listings));
                bool connecting = status.StartsWith("Connecting", StringComparison.Ordinal)
                                  || status.StartsWith("Reconnecting", StringComparison.Ordinal);
                bool unavailable = status.StartsWith("Live directory", StringComparison.Ordinal);
                if (connecting || unavailable)
                {
                    if (_rows.Count == 0)
                        SetEmptyState(connecting ? "Connecting to directory" : "Directory unavailable", status);
                    else SetStatus(status);
                }
            }
            else if (_rows.Count > 0 && DateTime.UtcNow >= _nextLiveAgeTickUtc)
            {
                _nextLiveAgeTickUtc = DateTime.UtcNow.AddSeconds(1);
                for (int i = 0; i < _rows.Count; i++) _rows[i].UpdateAge();
            }
        }
        AnimatePanel(dt);
        if (!_panelVisible || _shell == null || Time.frameCount <= _openedFrame) return;
#if ANDROID
        if (_editorKeyboard != null)
        {
            UpdateEditorKeyboard();
            UpdateEditorPresentation();
            return;
        }
#endif
        if (Input.GetKeyDown(KeyCode.Escape))
        {
            VoiceUiKit.SwallowClick();
            if (_editorOpen) CancelEditor();
            else ClosePanel();
            return;
        }
        _shell.TickHeader();
        if (!_panelVisible) return;
        if (_editorOpen)
        {
            if (VoiceUiKit.PointerDown)
            {
#if ANDROID
                bool language = _languageField != null && VoiceUiKit.Contains(_languageField);
                if (language || (_titleField != null && VoiceUiKit.Contains(_titleField)))
                {
                    _editingLanguage = language;
                    VoiceUiKit.SwallowClick();
                    if (TouchScreenKeyboard.isSupported)
                    {
                        _editorKeyboard = TouchScreenKeyboard.Open(language ? _editLanguage : _editTitle,
                            TouchScreenKeyboardType.Default, false, false, false, false,
                            language ? "Language" : "Lobby title", language ? LanguageLimit : TitleLimit);
                        UpdateEditorPresentation();
                        return;
                    }
                }
#else
                if (_titleField != null && VoiceUiKit.Contains(_titleField)) _editingLanguage = false;
                else if (_languageField != null && VoiceUiKit.Contains(_languageField)) _editingLanguage = true;
#endif
            }
            UpdateEditorInput();
            if (!_editorOpen) return;
            UpdateEditorPresentation();
            _saveButton?.Tick(dt);
            if (_editorOpen) _cancelButton?.Tick(dt);
        }
        else
        {
            bool scrollConsumed = UpdateScroll();
            if (scrollConsumed || VoiceUiKit.PointerDown || Input.mouseScrollDelta.y != 0f)
                FocusLobby(null);
            else if (Input.GetKeyDown(KeyCode.DownArrow)) MoveFocus(1);
            else if (Input.GetKeyDown(KeyCode.UpArrow)) MoveFocus(-1);
            else if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
            {
                _focusedLobby?.Join();
                if (!_panelVisible) return;
            }
            _refreshButton?.Tick(dt);
            if (!_panelVisible || _editorOpen) return;
            _infoButton?.Tick(dt);
            if (!_panelVisible || _editorOpen) return;
            for (int i = 0; i < _rows.Count && _panelVisible; i++)
                _rows[i].Tick(dt, !scrollConsumed);
        }
    }

    private static void TogglePanel()
    {
        if (IsOpen) { ClosePanel(); return; }
        if (VoiceFirstRunSetup.ShouldDeferMainMenuPopups) return;
        _editorOpen = false;
        OpenPanel(refresh: true);
    }

    private static void OpenPanel(bool refresh)
    {
        ShowPanelForContent();
        if (refresh) Refresh();
    }

    private static void ShowPanelForContent()
    {
        VoiceSettingsPanel.ForceClose();
        HostSettingsPanel.ForceClose();
        VoiceVolumeMenu.ForceClose();
        VoiceUiKit.EnsureCanvas();
        VoiceUiKit.EnsureDriver();
        EnsurePanel();
        _panelVisible = true;
        _panelClosing = false;
        _openedFrame = Time.frameCount;
        _shell!.Root.SetActive(true);
        _shell.Group.interactable = true;
        _shell.Group.blocksRaycasts = true;
        VoiceUiKit.RaiseAbove(_shell.RootRect);
        VoiceChatPatches.ReleaseHeldTransmitInputs();
        VoiceUiKit.SwallowClick();
        ApplyPanelTransform();
        UpdateMainMenuButtonVisibility();
    }

    private static void ClosePanel()
    {
        VoiceUiKit.SwallowClick();
#if ANDROID
        CloseEditorKeyboard();
#endif
        _panelVisible = false;
        _editorOpen = false;
        _editTitle = "";
        _editLanguage = "";
        _scrollDragging = false;
        VoiceLobbyLiveBrowserClient.Disconnect();
        _panelClosing = _shell != null && _shell.Root != null;
        if (_shell != null && _shell.Root != null)
        {
            _shell.CancelDrag();
            _shell.Group.interactable = false;
        }
    }

    private static void AnimatePanel(float dt)
    {
        if (_shell == null) return;
        _panelAnimation = Mathf.MoveTowards(_panelAnimation, _panelVisible ? 1f : 0f, dt / PanelAnimationSeconds);
        ApplyPanelTransform();
        if (!_panelVisible && _panelAnimation <= 0f && !VoiceUiKit.PointerHeld && !Input.GetKey(KeyCode.Escape))
            ForceClose();
    }

    private static void ApplyPanelTransform()
    {
        if (_shell == null) return;
#if ANDROID
        float fit = VoiceUiKit.MobileFit(PanelWidth, PanelHeight);
#else
        Rect canvas = VoiceUiKit.CanvasRect.rect;
        float fit = Mathf.Min(1f, Mathf.Min(canvas.width / (PanelWidth + 64f), canvas.height / (PanelHeight + 64f)));
#endif
        float eased = 1f - Mathf.Pow(1f - Mathf.Clamp01(_panelAnimation), 3f);
        float scale = fit * Mathf.Lerp(0.97f, 1f, eased);
        _shell.RootRect.localScale = new Vector3(scale, scale, 1f);
        _shell.Group.alpha = eased;
        _shell.SetLayoutOffset(Vector2.zero);
    }

    private static void EnsurePanel()
    {
        if (_shell != null && _shell.Root != null) return;
        _shell = new VoiceUiKit.PanelShell("VC_LobbyBrowserPanel", "Voice lobbies", PanelWidth, PanelHeight,
            ClosePanel, rail: false, subtitle: "Voice lobbies");
        float w = _shell.PaneClip.rect.width;
        float h = _shell.PaneClip.rect.height;
        float listHeight = h - ListTop - FooterHeight - 8f;
        _directoryRoot = VoiceUiKit.Rect("Directory", _shell.PaneRoot);
        Place(_directoryRoot, 0f, 0f, w, h);
        Label("LobbyColumn", _directoryRoot, "Public directory", 30f, VoiceUiKit.TextBright,
            8f, 0f, 300f, 56f, FontStyles.Bold);
        _statusText = Label("DirectoryStatus", _directoryRoot, "", 23f,
            VoiceUiKit.TextMuted, 324f, 0f, w - 332f, 56f);
        _statusText.alignment = TextAlignmentOptions.Right;
        _statusText.overflowMode = TextOverflowModes.Ellipsis;
        _statusText.enableWordWrapping = true;
        _listClip = VoiceUiKit.Rect("LobbyViewport", _directoryRoot);
        Place(_listClip, 0f, ListTop, w, listHeight);
        _listClip.gameObject.AddComponent<RectMask2D>();
        _rowsRoot = VoiceUiKit.Rect("LobbyRows", _listClip);
        Place(_rowsRoot, 0f, 0f, w - ScrollbarWidth, 0f);
        _emptyTitle = Label("EmptyTitle", _listClip, "", 32f, VoiceUiKit.TextPrimary,
            32f, listHeight * 0.5f - 64f, w - 64f, 48f, FontStyles.Bold);
        _emptyDescription = Label("EmptyDescription", _listClip, "", 24f,
            VoiceUiKit.TextMuted, 80f, listHeight * 0.5f, w - 160f, 128f);
        _emptyDescription.overflowMode = TextOverflowModes.Ellipsis;
        _emptyTitle.alignment = TextAlignmentOptions.Center;
        _emptyDescription.alignment = TextAlignmentOptions.Top;
        _emptyDescription.enableWordWrapping = true;
        _scrollbar = VoiceUiKit.Rect("DirectoryScrollbar", _listClip);
        Place(_scrollbar, w - ScrollbarWidth, 0f, ScrollbarWidth, listHeight);
        var track = VoiceUiKit.Panel("Track", _scrollbar, VoiceUiKit.TrackBg);
        Place(track.rectTransform, ScrollbarWidth * 0.5f - 2f, 0f, 4f, listHeight);
        _scrollThumb = VoiceUiKit.Rect("ThumbHit", _scrollbar);
        Place(_scrollThumb, 0f, 0f, ScrollbarWidth, ButtonHeight);
        _scrollThumbImage = VoiceUiKit.Panel("Thumb", _scrollThumb, VoiceUiKit.TextMuted);
        _scrollThumbImage.rectTransform.Anchor(new Vector2(0.5f, 0f), new Vector2(0.5f, 1f), new Vector2(0.5f, 0.5f));
        _scrollThumbImage.rectTransform.sizeDelta = new Vector2(8f, -4f);
        var footerLine = VoiceUiKit.Panel("DirectoryFooterDivider", _directoryRoot, VoiceUiKit.Divider, false);
        Place(footerLine.rectTransform, 0f, h - FooterHeight, w, 1f);
        float buttonY = -h + ButtonHeight + 8f;
        _refreshButton = new VoiceUiKit.ActionButton(_directoryRoot, "Refresh", 156f, ButtonHeight, 8f, buttonY,
            VoiceUiKit.ButtonKind.Secondary, () => Refresh());
        _infoButton = new VoiceUiKit.ActionButton(_directoryRoot, "Edit lobby info", 220f, ButtonHeight, w - 228f, buttonY,
            VoiceUiKit.ButtonKind.Secondary, OpenInfoEditor, () => VoiceSettings.Instance != null);
        var note = Label("DirectoryNote", _directoryRoot, "Hosts can enable Public Voice Lobby to appear here.", 23f,
            VoiceUiKit.TextMuted, 180f, -buttonY, w - 424f, ButtonHeight);
        note.alignment = TextAlignmentOptions.Center;
        note.enableWordWrapping = true;
        BuildEditor(w, h);
        _shell.Root.SetActive(false);
        UpdateScrollVisual();
    }

    private static void BuildEditor(float w, float h)
    {
        _editorRoot = VoiceUiKit.Rect("LobbyInfoEditor", _shell!.PaneRoot);
        Place(_editorRoot, 0f, 0f, w, h);
        Label("EditorHeading", _editorRoot, "Lobby info", 32f, VoiceUiKit.TextBright, 8f, 0f, w - 16f, 52f, FontStyles.Bold);
        var explanation = Label("PublishingScope", _editorRoot,
            "These details appear in the directory when you host a lobby and enable Public Voice Lobby.",
            24f, VoiceUiKit.TextMuted, 8f, 56f, w - 16f, 72f);
        explanation.enableWordWrapping = true;
        const float titleY = 140f;
        const float languageY = titleY + 48f + FieldHeight + 28f;
        Label("TitleLabel", _editorRoot, "Lobby title", 27f, VoiceUiKit.TextPrimary, 8f, titleY, w - 160f, 40f, FontStyles.Bold);
        _titleCount = Label("TitleCount", _editorRoot, "", 23f, VoiceUiKit.TextMuted, w - 128f, titleY, 120f, 40f);
        _titleCount.alignment = TextAlignmentOptions.Right;
        _titleField = BuildEditorField("LobbyTitle", titleY + 48f, w, out _titleFocus, out _titleValue);
        Label("LanguageLabel", _editorRoot, "Language", 27f, VoiceUiKit.TextPrimary, 8f, languageY, w - 160f, 40f, FontStyles.Bold);
        _languageCount = Label("LanguageCount", _editorRoot, "", 23f, VoiceUiKit.TextMuted, w - 128f, languageY, 120f, 40f);
        _languageCount.alignment = TextAlignmentOptions.Right;
        _languageField = BuildEditorField("LobbyLanguage", languageY + 48f, w, out _languageFocus, out _languageValue);
        Label("EditorKeyboardHint", _editorRoot, EditorHint, 23f, VoiceUiKit.TextMuted,
            8f, languageY + FieldHeight + 64f, w - 16f, 40f);
        var line = VoiceUiKit.Panel("EditorFooterDivider", _editorRoot, VoiceUiKit.Divider, false);
        Place(line.rectTransform, 0f, h - FooterHeight, w, 1f);
        float buttonY = -h + ButtonHeight + 8f;
        Label("EditorSaveScope", _editorRoot, "Blank fields use Perfect Comms and English.", 23f, VoiceUiKit.TextMuted,
            8f, -buttonY, w - 384f, ButtonHeight);
        _cancelButton = new VoiceUiKit.ActionButton(_editorRoot, "Cancel", 164f, ButtonHeight, w - 352f, buttonY,
            VoiceUiKit.ButtonKind.Secondary, CancelEditor);
        _saveButton = new VoiceUiKit.ActionButton(_editorRoot, "Save", 164f, ButtonHeight, w - 172f, buttonY,
            VoiceUiKit.ButtonKind.Primary, SaveEditor, () => VoiceSettings.Instance != null);
        _editorRoot.gameObject.SetActive(false);
    }

    private static RectTransform BuildEditorField(string name, float y, float w, out Image focus, out TextMeshProUGUI value)
    {
        focus = VoiceUiKit.Panel(name + "Focus", _editorRoot!, VoiceUiKit.ControlBg).Round(VoiceUiKit.RadiusField);
        Place(focus.rectTransform, 8f, y, w - 16f, FieldHeight);
        value = Label(name + "Value", focus.rectTransform, "", 28f, VoiceUiKit.TextPrimary,
            20f, 0f, w - 56f, FieldHeight);
        value.enableAutoSizing = true;
        value.fontSizeMin = 22f;
        value.fontSizeMax = 28f;
        value.overflowMode = TextOverflowModes.Ellipsis;
        return focus.rectTransform;
    }

    private static void Refresh(bool showLoading = true)
    {
        EnsurePanel();
        _editorOpen = false;
        _directoryRoot!.gameObject.SetActive(true);
        _editorRoot!.gameObject.SetActive(false);
        if (showLoading)
        {
            ClearRows();
            SetEmptyState("Connecting to directory", "Waiting for the live lobby list.");
            SetStatus("");
        }
        EnsureLiveDirectory();
        VoiceLobbyLiveBrowserClient.RequestSnapshot();
    }

    private static void EnsureLiveDirectory()
    {
        var registryUrl = VoiceSettings.Instance?.LobbyRegistryUrl.Value
                          ?? VoiceLobbyRegistryEndpoint.DefaultRegistryUrl;
        VoiceLobbyLiveBrowserClient.EnsureConnected(registryUrl);
    }

    private static void RenderListings(IReadOnlyList<VoiceLobbyListing> listings)
    {
        if (_rowsRoot == null) return;
        var retained = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _rows.Clear();
        for (int i = 0; i < listings.Count; i++)
        {
            var listing = listings[i];
            string identity = ListingIdentity(listing);
            retained.Add(identity);
            if (!_rowByIdentity.TryGetValue(identity, out var row))
            {
                row = new ListingRow(_rowsRoot, _rowsRoot.rect.width);
                _rowByIdentity.Add(identity, row);
            }
            row.Bind(listing, i);
            _rows.Add(row);
        }
        var removed = new List<string>();
        foreach (var entry in _rowByIdentity)
        {
            if (retained.Contains(entry.Key)) continue;
            entry.Value.Root.gameObject.SetActive(false);
            Object.Destroy(entry.Value.Root.gameObject);
            removed.Add(entry.Key);
        }
        foreach (string identity in removed) _rowByIdentity.Remove(identity);
        if (_focusedLobby != null)
        {
            int index = _rows.IndexOf(_focusedLobby);
            if (!_focusedLobby.JoinEnabled || index < 0 || index * RowHeight < _scroll
                || (index + 1) * RowHeight > _scroll + _listClip!.rect.height)
                FocusLobby(null);
        }
        _rowsRoot.sizeDelta = new Vector2(_rowsRoot.sizeDelta.x, ContentHeight);
        if (listings.Count == 0)
        {
            SetEmptyState("No public voice lobbies", "New lobbies appear here as hosts list them.");
            SetStatus("");
        }
        else
        {
            _emptyTitle!.gameObject.SetActive(false);
            _emptyDescription!.gameObject.SetActive(false);
            SetStatus($"{listings.Count} public voice {(listings.Count == 1 ? "lobby" : "lobbies")}");
        }
        UpdateScrollVisual();
    }

    private static float ContentHeight => _rows.Count * RowHeight;
    private static float MaxScroll => Mathf.Max(0f, ContentHeight - (_listClip?.rect.height ?? 0f));

    private static void FocusLobby(ListingRow? row)
    {
        if (_focusedLobby == row) return;
        _focusedLobby?.SetFocus(false);
        _focusedLobby = row;
        row?.SetFocus(true);
    }

    private static void MoveFocus(int direction)
    {
        if (_listClip == null || _rows.Count == 0) return;
        float height = _listClip.rect.height;
        int index = _focusedLobby == null
            ? Mathf.Min(_rows.Count - 1, Mathf.FloorToInt((direction > 0 ? _scroll : _scroll + height - 1f) / RowHeight))
            : _rows.IndexOf(_focusedLobby) + direction;
        for (; index >= 0 && index < _rows.Count; index += direction)
        {
            if (!_rows[index].JoinEnabled) continue;
            FocusLobby(_rows[index]);
            _scroll = Mathf.Clamp(_scroll, (index + 1) * RowHeight - height, index * RowHeight);
            UpdateScrollVisual();
            return;
        }
    }

    private static bool UpdateScroll()
    {
        if (_listClip == null || _scrollbar == null || _scrollThumb == null) return false;
        bool consumed = _scrollDragging;
        if (!VoiceUiKit.PointerHeld) _scrollDragging = false;
#if ANDROID
        if (VoiceUiKit.ScrollTouch(_listClip, ref _scroll, MaxScroll))
        {
            _smoothScroll.Cancel(_scroll);
            UpdateScrollVisual();
            return true;
        }
#endif
        if (MaxScroll > 0f && VoiceUiKit.PointerDown && VoiceUiKit.Contains(_scrollbar))
        {
            consumed = true;
            if (VoiceUiKit.LocalPoint(_scrollbar, out var local))
            {
                float pointer = _scrollbar.rect.yMax - local.y;
                float thumbTop = -_scrollThumb.anchoredPosition.y;
                _scrollDragOffset = VoiceUiKit.Contains(_scrollThumb) ? pointer - thumbTop : _scrollThumb.rect.height * 0.5f;
                _scrollDragging = true;
            }
        }
        if (_scrollDragging && VoiceUiKit.LocalPoint(_scrollbar, out var point))
        {
            float top = _scrollbar.rect.yMax - point.y - _scrollDragOffset;
            float travel = Mathf.Max(1f, _scrollbar.rect.height - _scrollThumb.rect.height);
            _scroll = Mathf.Clamp01(top / travel) * MaxScroll;
            consumed = true;
        }
        if (!_scrollDragging)
        {
            float delta = VoiceUiKit.Contains(_listClip) ? -Input.mouseScrollDelta.y * RowHeight * 0.5f : 0f;
            if (Input.GetKeyDown(KeyCode.Home)) delta = -MaxScroll;
            else if (Input.GetKeyDown(KeyCode.End)) delta = MaxScroll;
            else if (Input.GetKeyDown(KeyCode.PageUp)) delta = -_listClip.rect.height;
            else if (Input.GetKeyDown(KeyCode.PageDown)) delta = _listClip.rect.height;
            if (delta != 0f)
            {
                _smoothScroll.Scroll(_scroll, delta, MaxScroll);
                consumed = true;
            }
        }
        _scroll = _smoothScroll.Step(_scroll, MaxScroll, Time.unscaledDeltaTime);
        UpdateScrollVisual();
        return consumed;
    }

    private static void UpdateScrollVisual()
    {
        if (_rowsRoot == null || _listClip == null || _scrollbar == null || _scrollThumb == null) return;
        _scroll = Mathf.Clamp(_scroll, 0f, MaxScroll);
        _rowsRoot.anchoredPosition = new Vector2(0f, _scroll);
        bool visible = MaxScroll > 0.5f;
        _scrollbar.gameObject.SetActive(visible);
        if (!visible) { _scrollDragging = false; return; }
        float track = _scrollbar.rect.height;
        float thumb = Mathf.Clamp(track * _listClip.rect.height / ContentHeight, ButtonHeight, track);
        _scrollThumb.sizeDelta = new Vector2(ScrollbarWidth, thumb);
        _scrollThumb.anchoredPosition = new Vector2(0f, -(track - thumb) * _scroll / MaxScroll);
        if (_scrollThumbImage != null)
            _scrollThumbImage.color = _scrollDragging ? VoiceUiKit.Accent
                : VoiceUiKit.Contains(_scrollbar) ? VoiceUiKit.TextPrimary : VoiceUiKit.TextMuted;
    }

    private sealed class ListingRow
    {
        internal readonly RectTransform Root;
        private readonly TextMeshProUGUI _title;
        private readonly TextMeshProUGUI _host;
        private readonly TextMeshProUGUI _region;
        private readonly TextMeshProUGUI _slots;
        private readonly TextMeshProUGUI _requirement;
        private readonly TextMeshProUGUI _age;
        private readonly VoiceUiKit.ActionButton _join;
        private VoiceLobbyListing _listing = null!;
        internal bool JoinEnabled { get; private set; }

        internal ListingRow(RectTransform parent, float width)
        {
            Root = VoiceUiKit.Rect("LobbyRow", parent);
            Place(Root, 0f, 0f, width, RowHeight);
            var divider = VoiceUiKit.Panel("Divider", Root, VoiceUiKit.Divider, false);
            Place(divider.rectTransform, 8f, 0f, width - 16f, 1f);

            const float playersWidth = 180f;
            float joinX = width - JoinWidth - 8f;
            float playersX = joinX - playersWidth - 12f;
            float textWidth = playersX - 20f;
            _title = Label("LobbyTitle", Root, "", 30f, VoiceUiKit.TextBright, 8f, 8f, textWidth, 44f, FontStyles.Bold);
            _host = Label("HostLanguage", Root, "", 23f, VoiceUiKit.TextMuted, 8f, 50f, textWidth, 36f);
            _region = Label("RegionCode", Root, "", 23f, VoiceUiKit.TextMuted, 8f, 86f, textWidth, 36f);
            FitListingText(_title);
            FitListingText(_host);
            FitListingText(_region);

            _slots = Label("PlayerSlots", Root, "", 30f, VoiceUiKit.TextPrimary, playersX, 8f, playersWidth, 44f, FontStyles.Bold);
            _slots.alignment = TextAlignmentOptions.Center;
            _slots.overflowMode = TextOverflowModes.Ellipsis;
            _requirement = Label("VoiceRequirement", Root, "", 22f, VoiceUiKit.TextMuted, playersX, 50f, playersWidth, 36f);
            _requirement.alignment = TextAlignmentOptions.Center;
            FitListingText(_requirement);
            _age = Label("LobbyStateAge", Root, "", 22f, VoiceUiKit.TextMuted, playersX, 86f, playersWidth, 36f);
            _age.alignment = TextAlignmentOptions.Center;
            FitListingText(_age);
            _join = new VoiceUiKit.ActionButton(Root, "Join", JoinWidth, ButtonHeight, joinX, (ButtonHeight - RowHeight) * 0.5f,
                VoiceUiKit.ButtonKind.Primary, Join, () => JoinEnabled);
        }

        private static void FitListingText(TextMeshProUGUI label)
        {
            label.fontSizeMax = label.fontSize;
            label.fontSizeMin = 20f;
            label.enableAutoSizing = true;
            label.overflowMode = TextOverflowModes.Ellipsis;
        }

        internal void Bind(VoiceLobbyListing listing, int index)
        {
            _listing = listing;
            Root.anchoredPosition = new Vector2(0f, -index * RowHeight);
            Root.SetSiblingIndex(index);
            _title.text = string.IsNullOrWhiteSpace(listing.Title) ? "?" : listing.Title.Trim();
            string host = string.IsNullOrWhiteSpace(listing.Host) ? "Unknown" : listing.Host.Trim();
            _host.text = string.IsNullOrWhiteSpace(listing.Language) ? "Host: " + host
                : $"Host: {host}  /  {listing.Language.Trim()}";
            string region = listing.Region?.Trim() ?? "";
            string code = listing.Code?.Trim() ?? "";
            _region.text = region.Length == 0 ? code : code.Length == 0 ? region : $"{region}  /  {code}";
            _slots.text = $"{listing.Players}/{listing.MaxPlayers}";
            _requirement.text = listing.RequirePerfectComms ? "Mod required" : "Mod optional";
            string status = JoinStatus(listing);
            JoinEnabled = status == "JOIN";
            if (JoinEnabled) SetFocus(_focusedLobby == this);
            else _join.SetText(JoinStatusText(status));
            UpdateAge();
            _join.Tick(1f, allowInput: false);
        }

        internal void Join()
        {
            if (JoinEnabled) JoinListing(_listing);
        }

        internal void SetFocus(bool focused)
        {
            if (JoinEnabled) _join.SetText(focused ? "Join (Enter)" : "Join");
        }

        internal void UpdateAge() => _age.text = StateWithDuration(_listing);
        internal void Tick(float dt, bool allowInput) => _join.Tick(dt, allowInput);
    }

    private static string JoinStatusText(string status) => status switch
    {
        "FULL" => "Full",
        "VERSION" => "Wrong version",
        "IN GAME" => "In game",
        "NO CODE" => "No code",
        "NO REGION" => "No region",
        _ => "Unavailable",
    };

    private static string JoinStatus(VoiceLobbyListing listing)
    {
        var state = listing.State ?? "";
        if (listing.ProtocolVersion != VoiceProtocol.ProtocolVersion ||
            (!string.IsNullOrEmpty(listing.ModVersion) && listing.ModVersion != "unknown" &&
             listing.ModVersion != VoiceChatPluginMain.Version)) return "VERSION";
        if (string.Equals(state, "InGame", StringComparison.OrdinalIgnoreCase)) return "IN GAME";
        if (!string.Equals(state, "Lobby", StringComparison.OrdinalIgnoreCase)) return "UNKNOWN";
        if (listing.Players >= listing.MaxPlayers) return "FULL";
        if (string.IsNullOrWhiteSpace(listing.Code)) return "NO CODE";
        if (string.IsNullOrWhiteSpace(listing.Region)) return "NO REGION";
        return "JOIN";
    }

    private static string StateWithDuration(VoiceLobbyListing listing)
    {
        var label = string.Equals(listing.State, "InGame", StringComparison.OrdinalIgnoreCase) ? "In game"
            : string.Equals(listing.State, "Lobby", StringComparison.OrdinalIgnoreCase) ? "Lobby" : "Unknown";
        var since = listing.StateChangedAt > 0 ? listing.StateChangedAt : listing.UpdatedAt;
        if (since <= 0) return label;
        var seconds = Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - since);
        return $"{label} {FormatAge(seconds)}";
    }

    private static string FormatAge(long seconds)
    {
        if (seconds < 60) return seconds + "s";
        var minutes = seconds / 60;
        if (minutes < 60) return minutes + "m";
        var hours = minutes / 60;
        var rem = minutes % 60;
        return rem == 0 ? hours + "h" : hours + "h " + rem + "m";
    }

    private static IReadOnlyList<VoiceLobbyListing> VisibleListings(IReadOnlyList<VoiceLobbyListing> listings)
    {
        var byKey = new Dictionary<string, VoiceLobbyListing>(StringComparer.OrdinalIgnoreCase);
        foreach (var listing in listings)
        {
            var key = ListingIdentity(listing);
            if (string.IsNullOrEmpty(key)) continue;
            if (!byKey.TryGetValue(key, out var existing) || listing.UpdatedAt >= existing.UpdatedAt)
                byKey[key] = listing;
        }
        var result = new List<VoiceLobbyListing>(byKey.Values);
        result.Sort((a, b) =>
        {
            var lobbyOrder = Convert.ToInt32(string.Equals(b.State, "Lobby", StringComparison.OrdinalIgnoreCase))
                             - Convert.ToInt32(string.Equals(a.State, "Lobby", StringComparison.OrdinalIgnoreCase));
            return lobbyOrder != 0 ? lobbyOrder : b.UpdatedAt.CompareTo(a.UpdatedAt);
        });
        return result;
    }

    private static string ListingIdentity(VoiceLobbyListing listing)
    {
        var id = (listing.Id ?? "").Trim();
        if (!string.IsNullOrEmpty(id)) return "id:" + id;
        var code = (listing.Code ?? "").Trim();
        return string.IsNullOrEmpty(code) ? "" : "code:" + code;
    }

    private static bool TrySelectRegion(string regionName, out string error)
    {
        error = "";
        try
        {
            var manager = DestroyableSingleton<ServerManager>.Instance;
            if (manager == null)
            {
                error = "Among Us region manager is not available";
                return false;
            }
            var wanted = NormalizeRegionName(regionName);
            IRegionInfo? match = null;
            foreach (var region in manager.AvailableRegions)
            {
                if (region == null) continue;
                if (string.Equals(region.Name, regionName, StringComparison.OrdinalIgnoreCase)
                    || NormalizeRegionName(region.Name) == wanted)
                {
                    match = region;
                    break;
                }
            }
            if (match == null)
            {
                error = $"Required region is not installed: {regionName}. Install/enable that region, then retry.";
                return false;
            }
            if (!string.Equals(manager.CurrentRegion?.Name, match.Name, StringComparison.OrdinalIgnoreCase))
                manager.SetRegion(match);
            return true;
        }
        catch (Exception ex)
        {
            error = "Could not select region " + regionName + ": " + ex.Message;
            return false;
        }
    }

    private static string NormalizeRegionName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var source = value.AsSpan();
        Span<char> buffer = stackalloc char[Math.Min(source.Length, 64)];
        var count = 0;
        foreach (var character in source)
        {
            if (!char.IsLetterOrDigit(character) || count >= buffer.Length) continue;
            buffer[count++] = char.ToLowerInvariant(character);
        }
        return new string(buffer[..count]);
    }

    private static void JoinListing(VoiceLobbyListing listing)
    {
        if (JoinStatus(listing) != "JOIN") return;
        if (!TrySelectRegion(listing.Region.Trim(), out var regionError))
        {
            SetStatus("Join failed: " + regionError);
            return;
        }
        try
        {
            int gameId = GameCode.GameNameToInt(listing.Code.Trim());
            AmongUsClient.Instance.StartCoroutine(AmongUsClient.Instance.CoFindGameInfoFromCodeAndJoin(gameId));
            ClosePanel();
        }
        catch (Exception ex)
        {
            SetStatus("Join failed: " + ex.Message);
        }
    }

    private static void RenderEditor()
    {
        EnsurePanel();
        FocusLobby(null);
        _directoryRoot!.gameObject.SetActive(false);
        _editorRoot!.gameObject.SetActive(true);
        _scrollDragging = false;
        UpdateEditorPresentation();
    }

#if ANDROID
    private static void CloseEditorKeyboard()
    {
        if (_editorKeyboard == null) return;
        _editorKeyboard.active = false;
        _editorKeyboard = null;
    }

    private static void UpdateEditorKeyboard()
    {
        var status = _editorKeyboard!.status;
        if (status == TouchScreenKeyboard.Status.Visible)
        {
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                VoiceUiKit.SwallowClick();
                CloseEditorKeyboard();
            }
            return;
        }
        if (status == TouchScreenKeyboard.Status.Done)
        {
            if (_editingLanguage) _editLanguage = LimitText(_editorKeyboard.text, LanguageLimit);
            else _editTitle = LimitText(_editorKeyboard.text, TitleLimit);
        }
        _editorKeyboard = null;
        VoiceUiKit.SwallowClick();
    }
#endif

    private static string LimitText(string input, int limit)
    {
        Span<char> text = stackalloc char[limit];
        int count = 0;
        foreach (char c in input)
        {
            if (count == limit) break;
            if (!char.IsControl(c)) text[count++] = c;
        }
        if (count > 0 && char.IsHighSurrogate(text[count - 1])) count--;
        return new string(text[..count]);
    }

    private static void UpdateEditorPresentation()
    {
        string title = _editTitle;
        string language = _editLanguage;
#if ANDROID
        if (_editorKeyboard != null)
        {
            if (_editingLanguage) language = _editorKeyboard.text;
            else title = _editorKeyboard.text;
        }
#endif
        bool caret = Mathf.Repeat(Time.unscaledTime, 1f) < 0.6f;
        _titleValue!.text = !_editingLanguage && caret ? title + "|" : title;
        _languageValue!.text = _editingLanguage && caret ? language + "|" : language;
        _titleFocus!.color = _editingLanguage ? VoiceUiKit.ControlBg : VoiceUiKit.Accent;
        _titleValue.color = _editingLanguage ? VoiceUiKit.TextBright : VoiceUiKit.OnAccent;
        _languageFocus!.color = _editingLanguage ? VoiceUiKit.Accent : VoiceUiKit.ControlBg;
        _languageValue.color = _editingLanguage ? VoiceUiKit.OnAccent : VoiceUiKit.TextBright;
        _titleCount!.text = $"{title.Length}/{TitleLimit}";
        _languageCount!.text = $"{language.Length}/{LanguageLimit}";
    }

    private static void UpdateEditorInput()
    {
        string input = Input.inputString ?? "";
        foreach (char c in input)
        {
            if (c == '\b')
            {
                if (_editingLanguage && _editLanguage.Length > 0)
                    _editLanguage = LimitText(_editLanguage, _editLanguage.Length - 1);
                else if (!_editingLanguage && _editTitle.Length > 0)
                    _editTitle = LimitText(_editTitle, _editTitle.Length - 1);
            }
            else if (c is '\n' or '\r')
            {
                SaveEditor();
                return;
            }
            else if (!char.IsControl(c))
            {
                if (_editingLanguage && _editLanguage.Length < LanguageLimit) _editLanguage += c;
                else if (!_editingLanguage && _editTitle.Length < TitleLimit) _editTitle += c;
            }
        }
        if (Input.GetKeyDown(KeyCode.Tab)) _editingLanguage = !_editingLanguage;
    }

    private static void CancelEditor()
    {
        _editorOpen = false;
        _editTitle = "";
        _editLanguage = "";
        _openedFrame = Time.frameCount;
        VoiceUiKit.SwallowClick();
        Refresh();
    }

    private static void SaveEditor()
    {
        var settings = VoiceSettings.Instance;
        if (settings == null) return;
        string title = LimitText(_editTitle, TitleLimit).Trim();
        string language = LimitText(_editLanguage, LanguageLimit).Trim();
        settings.LobbyBrowserTitle.Value = title.Length == 0 ? "Perfect Comms" : title;
        settings.LobbyBrowserLanguage.Value = language.Length == 0 ? "English" : language;
        _editorOpen = false;
        _editTitle = "";
        _editLanguage = "";
        _openedFrame = Time.frameCount;
        VoiceUiKit.SwallowClick();
        Refresh();
    }

    private static void ClearRows()
    {
        _focusedLobby = null;
        foreach (var row in _rows)
        {
            if (row.Root == null) continue;
            row.Root.gameObject.SetActive(false);
            Object.Destroy(row.Root.gameObject);
        }
        _rows.Clear();
        _rowByIdentity.Clear();
        _scroll = 0f;
#if ANDROID
        _smoothScroll.Cancel(_scroll);
#endif
        _scrollDragging = false;
        if (_rowsRoot != null) _rowsRoot.sizeDelta = new Vector2(_rowsRoot.sizeDelta.x, 0f);
        UpdateScrollVisual();
    }

    private static void SetEmptyState(string title, string description)
    {
        if (_emptyTitle == null || _emptyDescription == null) return;
        _emptyTitle.text = title;
        _emptyDescription.text = description;
        _emptyTitle.gameObject.SetActive(true);
        _emptyDescription.gameObject.SetActive(true);
    }

    private static void SetStatus(string text)
    {
        if (_statusText != null) _statusText.text = text;
    }

    private static TextMeshProUGUI Label(string name, RectTransform parent, string text, float size, Color32 color,
        float x, float y, float width, float height, FontStyles style = FontStyles.Normal)
    {
        var label = VoiceUiKit.Text(name, parent, text, size, color, TextAlignmentOptions.Left, style);
        label.richText = false;
        Place(label.rectTransform, x, y, width, height);
        return label;
    }

    private static void Place(RectTransform rect, float x, float y, float width, float height)
    {
        rect.Anchor(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f));
        rect.sizeDelta = new Vector2(width, height);
        rect.anchoredPosition = new Vector2(x, -y);
    }
}
