using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace VoiceChatPlugin.VoiceChat;

/// <summary>
/// Revision-gated, staged first-run setup. Fresh installs and upgrades use the exact same clean
/// recommended draft; only Finish applies it, while Use existing settings preserves local values.
/// </summary>
internal static partial class VoiceFirstRunSetup
{
    private const int AudioPage = 0;
    private const int ControlsPage = 1;
    private const int HudPage = 2;
    private const int ReadyPage = 3;
    private const int PageCount = 4;

#if !ANDROID
    private const float PanelWidth = 1304f;
    private const float PanelHeight = 888f;
    private const float FooterHeight = 80f;
    private const float SummaryHeight = 148f;
#endif
    private const float SavedWidth = 856f;
    private const float SavedHeight = 488f;
    private const float ContentTopY = -96f;
    private const float HudPreviewScale = 1.22f;
    private const float ShellClipInset = 16f;
    private const float ContentSideInset = 12f;

    private static readonly Color32 SetupSurfaceRaised = VoiceUiKit.PanelInner;
    private static readonly Color32 SetupBorder = VoiceUiKit.Divider;
    private static readonly Color32 SetupTextSecondary = VoiceUiKit.TextMuted;
    private static readonly Color32 SetupSuccess = new(77, 225, 141, 255);
    private static readonly Color32 SetupWarning = new(245, 184, 68, 255);

    private static readonly string[] StepNames =
        { "Audio", "Controls", "HUD", "Review" };

    private static VoiceUiKit.PanelShell? _shell;
    private static RectTransform? _chromeRoot;
    private static RectTransform? _hudPreviewHost;
    private static RectTransform? _pageRoot;
    private static CanvasGroup? _pageGroup;
    private static RectTransform? _closePrompt;
    private static RectTransform? _closePromptCard;
    private static CanvasGroup? _closePromptGroup;
    private static FirstRunSetupDraft? _draft;
    private static FirstRunAudioPreview? _audioPreview;
    private static SpeakingBarLivePreview? _hudPreview;
    private static VoiceUiKit.LiveLevelMeter? _micLevelMeter;
    private static readonly List<VoiceUiKit.Row> Rows = new();
    private static readonly List<VoiceUiKit.ActionButton> Buttons = new();
    private static readonly List<VoiceUiKit.ActionButton> PromptButtons = new();
    private static readonly List<HudPresetCard> HudCards = new();

    private static TextMeshProUGUI? _microphoneStatus;
    private static TextMeshProUGUI? _outputStatus;
#if ANDROID
    private static TextMeshProUGUI? _micModeHelpText;
#endif
    private static TextMeshProUGUI? _hudDescriptionText;
    private static VoiceUiKit.ActionButton? _micTestButton;
    private static VoiceUiKit.ActionButton? _speakerTestButton;
    private static TextMeshProUGUI? _finishError;
    private static TextMeshProUGUI? _promptMessage;
    private static bool _builtHudSpeakingBarHidden;
    private static bool _returnToReview;

    private static int _page;
    private static int _inputLockedUntilFrame;
#if !ANDROID
    private static readonly List<CanvasGroup> DeviceGroups = new();
    private static int _micListVersion;
    private static int _speakerListVersion;
    private static string? _hoveredHudDescription;
#endif
    private static SpeakingBarPreviewSettings? _hoveredHudSettings;
    private static string _verifiedMicrophoneDevice = string.Empty;
    private static string _verifiedSpeakerDevice = string.Empty;
    private static float _appear;
    private static float _pageAppear;
    private static float _hudReveal;
    private static float _promptAppear;
    private static bool _microphoneSignalDetected;
    private static bool _outputTestCompleted;
    private static bool _shown;
    private static bool _completed;
    private static bool _automaticAttemptedThisSession;

    internal static bool IsOpen => _shown && _shell != null && _shell.Root != null;
    private static float LayoutWidth => _completed ? SavedWidth : PanelWidth;
    private static float ContentWidth => Mathf.Max(1f,
        (_shell?.PaneWidth ?? PanelWidth) - (PanelWidth - LayoutWidth) - ShellClipInset - ContentSideInset * 2f);

    internal static bool ShouldDeferMainMenuPopups
    {
        get
        {
            if (IsOpen) return true;
            return !_automaticAttemptedThisSession &&
                   VoiceSettings.Instance?.NeedsFirstRunSetup == true;
        }
    }

    internal static bool TryShowAutomatic()
    {
        if (IsOpen) return true;
        var settings = VoiceSettings.Instance;
        if (settings == null || !settings.NeedsFirstRunSetup || _automaticAttemptedThisSession)
            return false;
        if (VoiceSettingsPanel.IsOpen || HostSettingsPanel.IsOpen || VoiceVolumeMenu.IsOpen ||
            VoiceLobbyBrowserUi.IsOpen)
            return false;

        bool shown = Show(settings, manual: false);
        if (shown) _automaticAttemptedThisSession = true;
        return shown;
    }

    internal static void ShowManual()
    {
        var settings = VoiceSettings.Instance;
        if (settings == null) return;

        VoiceSettingsPanel.ForceClose();
        HostSettingsPanel.ForceClose();
        VoiceVolumeMenu.ForceClose();
        VoiceLobbyBrowserUi.ForceClose();
        if (Show(settings, manual: true))
            _automaticAttemptedThisSession = true;
    }

    /// <summary>
    /// Session/scene boundaries cannot leave a persistent setup preview holding platform audio.
    /// This bypasses the interactive close confirmation because voice-room privacy and capture
    /// ownership take precedence once gameplay is starting or ending.
    /// </summary>
    internal static void ForceClose()
    {
        if (!_shown && _shell == null && _audioPreview == null && _hudPreview == null) return;
        CloseInternal(destroy: true);
    }

    private static bool Show(VoiceChatLocalSettings settings, bool manual)
    {
        try
        {
            if (IsOpen) CloseInternal(destroy: true);
            VoiceUiKit.EnsureCanvas();
            VoiceChatLocalSettings.MaybeRefreshDeviceLists(resolveSavedIndices: false);

            // Automatic first-run setup starts from the recommended v4 baseline. A manual rerun
            // is an editor for the user's current configuration and must not silently reset every
            // page to defaults before they have chosen a change.
            _draft = manual
                ? FirstRunSetupDraft.CaptureExisting(settings)
                : FirstRunSetupDraft.CreateFresh(settings);
            _completed = false;
            _page = AudioPage;
            _returnToReview = false;
            _appear = 0f;
            _pageAppear = 0f;
            _hudReveal = 0f;
            _promptAppear = 0f;
            _microphoneSignalDetected = false;
            _outputTestCompleted = false;
            _verifiedMicrophoneDevice = string.Empty;
            _verifiedSpeakerDevice = string.Empty;
            _shown = true;
            VoiceChatPatches.ReleaseHeldTransmitInputs();
            _inputLockedUntilFrame = Time.frameCount + 2;

            _shell = new VoiceUiKit.PanelShell(
                "VC_FirstRunSetup",
                "Perfect Comms Setup",
                PanelWidth,
                PanelHeight,
                RequestClose,
                rail: false,
                backdrop: true,
                guided: true);
            var clipMin = _shell.PaneClip.offsetMin;
            _shell.PaneClip.offsetMin = new Vector2(clipMin.x, FooterHeight + 12f);
#if !ANDROID
            EnsureHudPreview();
#endif
            BuildPage();
            VoiceUiKit.RaiseAbove(_shell.RootRect);
            return true;
        }
        catch (Exception ex)
        {
            VoiceChatPlugin.VoiceChatPluginMain.Logger.LogError(
                "[PC-SETUP] Could not open first-run setup: " + ex);
            CloseInternal(destroy: true);
            return false;
        }
    }

    internal static void Tick()
    {
        if (!_shown || _shell == null) return;
        if (_shell.Root == null)
        {
            CloseInternal(destroy: false);
            return;
        }

        float dt = Mathf.Max(0f, Time.unscaledDeltaTime);
        _appear = Mathf.MoveTowards(_appear, 1f, dt / 0.22f);
        _pageAppear = Mathf.MoveTowards(_pageAppear, 1f, dt / 0.20f);
        _hudReveal = Mathf.MoveTowards(
            _hudReveal,
            !_completed && _page == HudPage && _draft?.HideSpeakingBar != true ? 1f : 0f,
            dt / 0.28f);

#if STARLIGHT
        if (!_completed && (_page == AudioPage || _page == ReadyPage))
        {
            VoiceChatLocalSettings.MaybeRefreshDeviceLists(resolveSavedIndices: false);
            if (_micListVersion != VoiceChatLocalSettings.MicDeviceListVersion ||
                _builtInputPicker != ShowInputPicker)
            {
                InvalidateInputTest();
                BuildPage();
            }
        }
#endif
        // Keep local audio cleanup and Android tone completion running even while the close
        // confirmation owns input.
        _audioPreview?.Tick();
        ApplyPresentation();
        bool inputReady = Time.frameCount > _inputLockedUntilFrame;
        if (_closePrompt == null && inputReady) _shell.TickHeader();
        if (!_shown || _shell == null) return;

        if (_closePrompt != null)
        {
            _promptAppear = Mathf.MoveTowards(_promptAppear, 1f, dt / 0.16f);
            if (_closePromptGroup != null) _closePromptGroup.alpha = Smooth(_promptAppear);
            if (_closePromptCard != null)
            {
                float promptScale = Mathf.Lerp(0.96f, 1f, Smooth(_promptAppear));
                _closePromptCard.localScale = new Vector3(promptScale, promptScale, 1f);
            }
            if (inputReady && (Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.Return)
                || Input.GetKeyDown(KeyCode.KeypadEnter)))
                HideClosePrompt();
            TickButtons(PromptButtons, dt);
            TickHudPreview(dt, render: false);
            return;
        }

        if (inputReady && !VoiceUiKit.RebindRow.ShouldSuppressKeybinds)
        {
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                if (_returnToReview) GoTo(ReadyPage);
                else RequestClose();
                return;
            }
            if (!_completed && (_page > AudioPage || _returnToReview) && Input.GetKeyDown(KeyCode.Backspace))
            {
                GoTo(_returnToReview ? ReadyPage : _page - 1);
                return;
            }
            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
            {
                if (_completed) CloseInternal(destroy: true);
                else if (_page == ReadyPage) FinishSetup();
                else GoTo(_returnToReview ? ReadyPage : _page + 1);
                return;
            }
        }

        if (_pageGroup != null && _pageRoot != null)
        {
            float eased = Smooth(_pageAppear);
            _pageGroup.alpha = eased;
            _pageRoot.anchoredPosition = new Vector2((1f - eased) * 14f, 0f);
        }

        if (VoiceUiKit.RebindRow.IsCapturing && VoiceUiKit.PointerDown &&
            PointerOverAnyButton(Buttons))
            VoiceUiKit.RebindRow.CancelCaptureForExternalPointer();

        HandleRows();
        for (int i = 0; i < Rows.Count; i++) Rows[i].Tick(dt);
        TickButtons(Buttons, dt);

        if (_page == AudioPage) TickAudioPage(dt);
#if ANDROID
        else if (_page == ControlsPage && _micModeHelpText != null)
            _micModeHelpText.text = AndroidVoiceUiPolicy.MicModeHelp(_draft?.MicMode == VoiceMicMode.PushToTalk);
#endif
        else if (_page == HudPage) TickHudCards(dt);
#if !ANDROID
        else if (!_completed && _page == ReadyPage)
        {
            VoiceChatLocalSettings.MaybeRefreshDeviceLists(resolveSavedIndices: false);
            if (_micListVersion != VoiceChatLocalSettings.MicDeviceListVersion ||
                _speakerListVersion != VoiceChatLocalSettings.SpkDeviceListVersion)
                BuildPage();
        }
#endif

        TickHudPreview(dt, render: _page == HudPage && !_completed);
    }

    internal static void CloseForSceneChange()
    {
        if (!IsOpen) return;
        CloseInternal(destroy: true);
    }

    private static void BuildPage()
    {
        if (_shell == null || _draft == null) return;

        VoiceUiKit.RebindRow.CancelCapture();
        Rows.Clear();
        Buttons.Clear();
        HudCards.Clear();
        _microphoneStatus = null;
        _outputStatus = null;
#if ANDROID
        _micModeHelpText = null;
#endif
#if STARLIGHT
        _inputStatus = null;
        _micListVersion = VoiceChatLocalSettings.MicDeviceListVersion;
        _builtInputPicker = ShowInputPicker;
#endif
        _hudDescriptionText = null;
        _micLevelMeter = null;
        _micTestButton = null;
        _speakerTestButton = null;
        _finishError = null;
        _hoveredHudSettings = null;
#if !ANDROID
        DeviceGroups.Clear();
        _hoveredHudDescription = null;
#endif

        _shell.RootRect.sizeDelta = new Vector2(LayoutWidth, _completed ? SavedHeight : PanelHeight);
        if (_chromeRoot != null)
        {
            _chromeRoot.gameObject.SetActive(false);
            Object.Destroy(_chromeRoot.gameObject);
        }
        if (_pageRoot != null)
        {
            _pageRoot.gameObject.SetActive(false);
            Object.Destroy(_pageRoot.gameObject);
        }
        _chromeRoot = VoiceUiKit.Rect("SetupChrome", _shell.RootRect);
        _chromeRoot.Anchor(Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f));
        _chromeRoot.offsetMin = Vector2.zero;
        _chromeRoot.offsetMax = Vector2.zero;

        _pageRoot = VoiceUiKit.Rect("SetupPage", _shell.PaneRoot);
        _pageRoot.Anchor(new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f));
        _pageRoot.sizeDelta = new Vector2(-ContentSideInset * 2f, 0f);
        _pageRoot.anchoredPosition = new Vector2(14f, 0f);
        _pageGroup = _pageRoot.gameObject.AddComponent<CanvasGroup>();
        _pageGroup.alpha = 0f;
        _pageAppear = 0f;
        _inputLockedUntilFrame = Time.frameCount + 1;

        if (_completed)
            BuildCompletedPage();
        else
        {
            BuildStepProgress();
            switch (_page)
            {
                case AudioPage: BuildAudioPage(); break;
                case ControlsPage: BuildControlsPage(); break;
                case HudPage: BuildHudPage(); break;
                default: BuildReadyPage(); break;
            }
        }
        BuildFooter();
    }

    private static void BuildStepProgress()
    {
        if (_chromeRoot == null) return;
        var progress = VoiceUiKit.Rect("SetupProgress", _chromeRoot);
        const float progressWidth = 284f, rightInset = 124f, labelSize = 26f, countSize = 22f;
        const float labelHeight = 36f, trackTop = 42f, trackHeight = 5f;
        PlaceTopLeft(progress, PanelWidth - progressWidth - rightInset, -24f, progressWidth, 48f);
        AddText(progress, StepNames[_page], labelSize,
            VoiceUiKit.TextBright, TextAlignmentOptions.Left, FontStyles.Bold,
            Vector2.zero, new Vector2(progressWidth - 66f, labelHeight));
        AddText(progress, $"{_page + 1} / {PageCount}", countSize,
            SetupTextSecondary, TextAlignmentOptions.Right, FontStyles.Normal,
            new Vector2(progressWidth - 64f, 0f), new Vector2(64f, labelHeight));
        const float gap = 6f;
        float width = (progressWidth - gap * (PageCount - 1)) / PageCount;
        for (int i = 0; i < PageCount; i++)
        {
            var color = i <= _page ? VoiceUiKit.Accent : VoiceUiKit.TrackBg;
            var track = VoiceUiKit.Panel("StepTrack", progress, color, rounded: false);
            PlaceTopLeft(track.rectTransform, i * (width + gap), -trackTop, width, trackHeight);
        }
    }


#if !ANDROID
    private static void AddDeviceRow(VoiceUiKit.StepperRow row)
    {
        AddRow(row).ShowDescription();
        DeviceGroups.Add(row.Root.gameObject.AddComponent<CanvasGroup>());
    }

    private static void BuildAudioPage()
    {
        if (_pageRoot == null || _shell == null || _draft == null) return;
        BuildPageHeading("Choose your audio devices", "Tests are optional. Nothing changes until you save.");
        VoiceChatLocalSettings.MaybeRefreshDeviceLists(resolveSavedIndices: false);
        _micListVersion = VoiceChatLocalSettings.MicDeviceListVersion;
        _speakerListVersion = VoiceChatLocalSettings.SpkDeviceListVersion;
        _audioPreview ??= new FirstRunAudioPreview();

        AddDeviceRow(new VoiceUiKit.StepperRow(
                DraftMicrophoneIndexForUi,
                i =>
                {
                    if (_audioPreview?.IsSpeakerTestBusy == true ||
                        i >= VoiceChatLocalSettings.MicDeviceNames.Length) return;
                    _draft?.SetMicrophoneIndex(i);
                    if (_draft == null) return;
                    _microphoneSignalDetected = false;
                    _verifiedMicrophoneDevice = string.Empty;
                    _audioPreview?.InvalidateMicrophoneVerification();
                    _audioPreview?.RestartForDeviceChange(_draft);
                },
                DraftMicrophoneCountForUi, DraftMicrophoneNameForUi)
            .Build(_pageRoot, "Microphone", ContentWidth, ContentTopY, 104f,
                "Choose which mic picks up your voice."));
        _micTestButton = AddButton(_pageRoot, "Test mic", 220f, 52f,
            22f, -222f, VoiceUiKit.ButtonKind.Secondary,
            () =>
            {
                if (_audioPreview == null || _draft == null) return;
                if (_audioPreview.IsMicrophoneTestActive) _audioPreview.StopMicrophone();
                else _audioPreview.StartMicrophone(_draft);
            },
            () => _audioPreview?.IsSpeakerTestBusy != true);
        _micLevelMeter = new VoiceUiKit.LiveLevelMeter(_pageRoot, "MicLiveLevel", 252f, 14f);
        PlaceTopLeft(_micLevelMeter.Root, 266f, -241f, 252f, 14f);
        _microphoneStatus = AddText(_pageRoot, _audioPreview.MicrophoneStatus, 23f, SetupTextSecondary,
            TextAlignmentOptions.Left, FontStyles.Normal, new Vector2(542f, -202f),
            new Vector2(ContentWidth - 564f, 92f), wrap: true);
#if WINDOWS
        AddDeviceRow(new VoiceUiKit.StepperRow(
                DraftSpeakerIndexForUi,
                i =>
                {
                    if (_audioPreview?.IsSpeakerTestBusy == true ||
                        i >= VoiceChatLocalSettings.SpkDeviceNames.Length) return;
                    _draft?.SetSpeakerIndex(i);
                    _outputTestCompleted = false;
                    _verifiedSpeakerDevice = string.Empty;
                    _audioPreview?.InvalidateOutputVerification();
                },
                DraftSpeakerCountForUi, DraftSpeakerNameForUi)
            .Build(_pageRoot, "Speakers or headphones", ContentWidth, -308f, 104f,
                "Choose where you hear other players."));
#else
        AddText(_pageRoot, "Speakers or headphones", 29f, VoiceUiKit.TextBright, TextAlignmentOptions.Left,
            FontStyles.Bold, new Vector2(22f, -308f), new Vector2(ContentWidth - 44f, 104f));
#endif
        _speakerTestButton = AddButton(_pageRoot, "Test output", 220f, 52f,
            22f, -434f, VoiceUiKit.ButtonKind.Secondary,
            () => _audioPreview?.PlayTestSound(_draft),
            () => _audioPreview is { IsSpeakerTestBusy: false, IsMicrophoneTestStarting: false });
        _outputStatus = AddText(_pageRoot, _audioPreview.OutputStatus, 23f, SetupTextSecondary,
            TextAlignmentOptions.Left, FontStyles.Normal, new Vector2(266f, -414f),
            new Vector2(ContentWidth - 288f, 92f), wrap: true);
        AddRow(new VoiceUiKit.SliderRow(
                () => _draft.MasterVolume, v => _draft.MasterVolume = v,
                0.1f, 2f, v => $"{Mathf.RoundToInt(v * 100f)}%")
            .Build(_pageRoot, "Playback volume", ContentWidth, -522f, 112f,
                "Adjust the volume of voices and the test sound."))
            .ShowDescription();
    }

    private static void BuildControlsPage()
    {
        if (_pageRoot == null || _draft == null) return;
#if WINDOWS
        BuildPageHeading("Choose how you talk", "Select a shortcut, then press a key or combination. Backspace clears it.");
#else
        BuildPageHeading("Choose how you talk", "Set your mic mode and how you join each voice room.");
#endif
        AddRow(new VoiceUiKit.MicModeRow(() => _draft.MicMode, mode => _draft.MicMode = mode)
            .Build(_pageRoot, ContentWidth, ContentTopY, 112f,
                "Open Mic detects speech. Click the mic to mute. For Push to Talk, hold your shortcut."))
            .ShowDescription();

        float width = (ContentWidth - 24f) * 0.5f;
        var startup = VoiceUiKit.Rect("Startup", _pageRoot);
        PlaceTopLeft(startup, 0f, -218f, width, 438f);
        AddText(startup, "Voice room defaults", 26f, VoiceUiKit.TextBright,
            TextAlignmentOptions.Left, FontStyles.Bold,
            new Vector2(22f, 0f), new Vector2(width - 44f, 44f));
        AddRow(new VoiceUiKit.ToggleRow(() => _draft.StartMuted, value => _draft.StartMuted = value)
            .Build(startup, "Start muted", width, -48f, 126f,
                "Join muted in Open Mic mode."))
            .ShowDescription();
        AddRow(new VoiceUiKit.ToggleRow(() => _draft.StartDeafened, value => _draft.StartDeafened = value)
            .Build(startup, "Start deafened", width, -174f, 126f,
                "Join with playback and your mic off. Click the speaker to undeafen."))
            .ShowDescription("Join with playback and mic off.");
#if WINDOWS
        AddRow(new VoiceUiKit.ToggleRow(
                () => _draft.AllowKeybindsWhileChatOpen, value => _draft.AllowKeybindsWhileChatOpen = value)
            .Build(startup, "Shortcuts in chat", width, -300f, 126f,
                "Keep shortcuts active while typing. Printable keys can also type into chat."))
            .ShowDescription("Use voice shortcuts while typing in chat.");

        var shortcuts = VoiceUiKit.Rect("Shortcuts", _pageRoot);
        PlaceTopLeft(shortcuts, width + 24f, -218f, width, 438f);
        AddText(shortcuts, "Keyboard shortcuts", 26f, VoiceUiKit.TextBright,
            TextAlignmentOptions.Left, FontStyles.Bold,
            new Vector2(22f, 0f), new Vector2(width - 44f, 44f));
        AddBindingRow(shortcuts, width, -48f, "Mute mic",
            () => _draft.ToggleMute, value => _draft.ToggleMute = value, "Toggle mute in Open Mic mode.");
        AddBindingRow(shortcuts, width, -126f, "Hold to mute",
            () => _draft.PushToMute, value => _draft.PushToMute = value, "Mute only while held.");
        AddBindingRow(shortcuts, width, -204f, "Push to talk",
            () => _draft.PushToTalk, value => _draft.PushToTalk = value, "Required in Push to Talk mode.");
        AddBindingRow(shortcuts, width, -282f, "Deafen",
            () => _draft.ToggleSpeaker, value => _draft.ToggleSpeaker = value, "Pause playback and your mic.");
        AddBindingRow(shortcuts, width, -360f, "Open voice menu",
            () => _draft.OpenVoiceSettings, value => _draft.OpenVoiceSettings = value, "Open your voice settings.");
#endif
    }

    private static void BuildHudPage()
    {
        if (_pageRoot == null || _draft == null) return;
        _builtHudSpeakingBarHidden = _draft.HideSpeakingBar;
        if (_draft.HideSpeakingBar)
        {
            BuildPageHeading("In-game display", "Turn on Speaking bar below to choose and preview a layout.");
            AddText(_pageRoot, "Speaking bar hidden", 30f, VoiceUiKit.TextBright,
                TextAlignmentOptions.Center, FontStyles.Bold,
                new Vector2(22f, -238f), new Vector2(ContentWidth - 44f, 46f));
        }
        else
        {
            EnsureHudPreview();
            _hudDescriptionText = BuildPageHeading("Speaking bar layout", _draft.SelectedHudDescription(), 260f);
            AddButton(_pageRoot, "Use existing layout", 244f, 52f, ContentWidth - 266f, -14f,
                VoiceUiKit.ButtonKind.Secondary, () =>
                {
                    _draft.SelectOriginalHud();
                    BuildPage();
                });
            float pickerX = 22f + SpeakingBarLivePreview.EmbeddedCardSize.x * HudPreviewScale + 32f;
            float cardWidth = (ContentWidth - pickerX - 34f) * 0.5f;
            for (int i = 0; i < FirstRunHudPresets.All.Count; i++)
            {
                var preset = FirstRunHudPresets.All[i];
                var card = new HudPresetCard(i, preset);
                card.Build(_pageRoot, pickerX + i % 2 * (cardWidth + 12f),
                    ContentTopY - i / 2 * 66f, cardWidth, 56f);
                HudCards.Add(card);
            }
        }
        float width = (ContentWidth - 32f) * 0.5f;
        var left = VoiceUiKit.Rect("LeftHudVisibility", _pageRoot);
        PlaceTopLeft(left, 0f, -428f, width, 232f);
        var right = VoiceUiKit.Rect("RightHudVisibility", _pageRoot);
        PlaceTopLeft(right, width + 32f, -428f, width, 232f);
        AddRow(new VoiceUiKit.ToggleRow(
                () => !_draft.HideVoiceControls, value => _draft.HideVoiceControls = !value)
            .Build(left, "Voice controls", width, 0f, 116f,
                "Click the mic to mute Open Mic or the speaker to deafen. Shortcuts still work when buttons are hidden."))
            .ShowDescription("Mic and speaker buttons.");
        AddRow(new VoiceUiKit.ToggleRow(
                () => !_draft.HideSpeakingBar, value => _draft.HideSpeakingBar = !value)
            .Build(left, "Speaking bar", width, -116f, 116f, "Show speaking players and their avatars."))
            .ShowDescription("Show who is speaking.");
        AddRow(new VoiceUiKit.ToggleRow(
                () => !_draft.HideMeetingOverlay, value => _draft.HideMeetingOverlay = !value)
            .Build(right, "Meeting glow", width, 0f, 116f, "Highlight speakers in meetings."))
            .ShowDescription();
        AddRow(new VoiceUiKit.ToggleRow(
                () => !_draft.HideConnectionStatus, value => _draft.HideConnectionStatus = !value)
            .Build(right, "Connection status", width, -116f, 116f, "Lobby connection progress and retry messages."))
            .ShowDescription("Connection and retry messages.");
        if (_hudPreviewHost != null) _hudPreviewHost.SetAsLastSibling();
    }

    private static void BuildReadyPage()
    {
        if (_pageRoot == null || _shell == null || _draft == null) return;
        _micListVersion = VoiceChatLocalSettings.MicDeviceListVersion;
        _speakerListVersion = VoiceChatLocalSettings.SpkDeviceListVersion;
        BuildPageHeading("Review and save", "Select Edit to change your choices before saving.");

        BuildSummaryRow(ContentTopY, VoiceSettingsCategory.Devices, "Audio", new[]
        {
            "Input: " + CompactDevice(_draft.MicrophoneDisplayName()),
#if WINDOWS
            "Output: " + CompactDevice(_draft.SpeakerDisplayName()),
#else
            "Output: Android audio route",
#endif
            $"Playback volume: {Mathf.RoundToInt(_draft.MasterVolume * 100f)}%",
            AudioVerificationSummary(),
        }, () => EditPage(AudioPage));

        string talkMode = _draft.MicMode == VoiceMicMode.OpenMic ? "Open Mic" : "Push to Talk";
        BuildSummaryRow(ContentTopY - SummaryHeight, VoiceSettingsCategory.Keybinds, "Controls", new[]
        {
            "Mode: " + talkMode,
            _draft.MicMode == VoiceMicMode.PushToTalk
                ? "PTT: " + _draft.PushToTalk.Label
                : "Mute toggle: " + _draft.ToggleMute.Label,
            $"Push to Mute: {_draft.PushToMute.Label} / Menu: {_draft.OpenVoiceSettings.Label}",
            $"Start muted: {YesNo(_draft.StartMuted)} / Start deafened: {YesNo(_draft.StartDeafened)}",
        }, () => EditPage(ControlsPage));

        string hudName = _draft.HideSpeakingBar
            ? "Speaking bar hidden"
            : _draft.SelectedHudPreset >= 0
                ? FirstRunHudPresets.All[_draft.SelectedHudPreset].Name
                : "Custom layout";
        BuildSummaryRow(ContentTopY - SummaryHeight * 2f, VoiceSettingsCategory.Hud, "HUD", new[]
        {
            hudName,
            $"Controls {ShownHidden(_draft.HideVoiceControls)} / Connection {ShownHidden(_draft.HideConnectionStatus)}",
            _draft.HideSpeakingBar
                ? $"Meeting glow {ShownHidden(_draft.HideMeetingOverlay)} / Speaking bar hidden"
                : $"Meeting glow {ShownHidden(_draft.HideMeetingOverlay)} / {HudPlacementSummary(_draft.Hud)}",
            _draft.HideSpeakingBar
                ? "Layout can be restored from HUD settings"
                : $"Scale {Mathf.RoundToInt(_draft.Hud.Scale * 100f)}% / Backdrop {(_draft.Hud.Backdrop ? "on" : "off")}",
        }, () => EditPage(HudPage));

        string? issue = SetupValidationIssue();
        _finishError = AddText(_pageRoot,
            issue ?? "Save these choices on this device. You can change them later in Settings.",
            23f, issue == null ? SetupTextSecondary : SetupWarning, TextAlignmentOptions.Left,
            FontStyles.Normal, new Vector2(22f, ContentTopY - SummaryHeight * 3f - 12f),
            new Vector2(ContentWidth - 44f, 86f), wrap: true);
    }
#endif

    private static void BuildCompletedPage()
    {
        if (_pageRoot == null || _shell == null) return;
        float centerY = -_shell.PaneClip.rect.height * 0.5f;
        AddText(_pageRoot, "Setup saved", 42f, VoiceUiKit.TextBright,
            TextAlignmentOptions.Center, FontStyles.Bold,
            new Vector2(22f, centerY + 84f), new Vector2(ContentWidth - 44f, 58f));
        AddText(_pageRoot, "Find Voice settings in the Options menu.", 25f, SetupTextSecondary,
            TextAlignmentOptions.Center, FontStyles.Normal,
            new Vector2(22f, centerY + 8f), new Vector2(ContentWidth - 44f, 38f));
        AddText(_pageRoot, "Join a lobby to start using Perfect Comms.", 25f, SetupTextSecondary,
            TextAlignmentOptions.Center, FontStyles.Normal,
            new Vector2(22f, centerY - 36f), new Vector2(ContentWidth - 44f, 38f));
    }

    private static void BuildFooter()
    {
        if (_chromeRoot == null) return;
        var footer = VoiceUiKit.Panel("SetupFooter", _chromeRoot, VoiceUiKit.PanelInner, rounded: false);
        footer.rectTransform.Anchor(Vector2.zero, new Vector2(1f, 0f), new Vector2(0.5f, 0f));
        footer.rectTransform.sizeDelta = new Vector2(-2f, FooterHeight);
        footer.rectTransform.anchoredPosition = new Vector2(0f, 1f);
        var divider = VoiceUiKit.Panel("FooterDivider", footer.transform, VoiceUiKit.Divider, rounded: false);
        PlaceTopLeft(divider.rectTransform, 28f, 0f, LayoutWidth - 56f, 1f);
#if ANDROID
        const float sideWidth = 204f, backWidth = 148f, nextWidth = 228f, buttonHeight = 72f;
#else
        const float sideWidth = 172f, backWidth = 124f, nextWidth = 204f, buttonHeight = 52f;
#endif
        float nextX = LayoutWidth - nextWidth - 28f;
        const float y = (buttonHeight - FooterHeight) * 0.5f;
        if (_completed)
        {
            AddButton(footer.rectTransform, "Voice settings", sideWidth + 28f, buttonHeight,
                28f, y, VoiceUiKit.ButtonKind.Secondary, () =>
                {
                    CloseInternal(destroy: true);
                    VoiceSettingsPanel.ShowDeferred();
                });
            AddButton(footer.rectTransform, "Done", nextWidth, buttonHeight,
                nextX, y, VoiceUiKit.ButtonKind.Primary, () => CloseInternal(destroy: true));
            return;
        }
        AddButton(footer.rectTransform, "Leave setup", sideWidth, buttonHeight,
            28f, y, VoiceUiKit.ButtonKind.Secondary, RequestClose);
        if (_page > AudioPage && !_returnToReview)
            AddButton(footer.rectTransform, "Back", backWidth, buttonHeight,
                nextX - backWidth - 16f, y, VoiceUiKit.ButtonKind.Secondary, () => GoTo(_page - 1));
        if (_returnToReview)
            AddButton(footer.rectTransform, "Back to review", nextWidth, buttonHeight,
                nextX, y, VoiceUiKit.ButtonKind.Primary, () => GoTo(ReadyPage));
        else if (_page < ReadyPage)
            AddButton(footer.rectTransform, "Continue", nextWidth, buttonHeight,
                nextX, y, VoiceUiKit.ButtonKind.Primary, () => GoTo(_page + 1));
        else
        {
            bool valid = SetupValidationIssue() == null;
            AddButton(footer.rectTransform, "Save & finish", nextWidth, buttonHeight,
                nextX, y, VoiceUiKit.ButtonKind.Primary, FinishSetup, () => valid && VoiceSettings.Instance != null);
        }
    }

    private static void UseExistingSettings()
    {
        try
        {
            VoiceUiKit.RebindRow.CancelCapture();
            VoiceSettings.Instance?.UseExistingSettingsForFirstRunSetup();
            DisposeAudioPreview();
            CloseInternal(destroy: true);
        }
        catch (Exception ex)
        {
            VoiceChatPlugin.VoiceChatPluginMain.Logger.LogError(
                "[PC-SETUP] Could not keep existing settings: " + ex);
            ShowClosePrompt();
            if (_promptMessage != null)
            {
                _promptMessage.color = VoiceUiKit.Danger;
                _promptMessage.text =
                    "Could not save your setup choice. Existing settings are unchanged. Try again.";
            }
        }
    }

    private static void EditPage(int page)
    {
        _returnToReview = true;
        GoTo(page);
    }

    private static void GoTo(int page)
    {
        page = Mathf.Clamp(page, AudioPage, ReadyPage);
        if (page == _page) return;
        if (page == ReadyPage) _returnToReview = false;
        if (_page == AudioPage)
        {
            CaptureAudioCheckResults();
            DisposeAudioPreview();
        }
        if (_page == HudPage) _hudPreview?.Suspend();
        if (_page == HudPage) _hudReveal = 0f;
        VoiceUiKit.RebindRow.CancelCapture();
        _page = page;
        BuildPage();
    }

    private static void FinishSetup()
    {
        if (_draft == null || VoiceSettings.Instance == null) return;
        string? issue = SetupValidationIssue();
        if (issue != null)
        {
            if (_finishError != null)
            {
                _finishError.color = SetupWarning;
                _finishError.text = issue;
            }
            return;
        }
        try
        {
            VoiceUiKit.RebindRow.CancelCapture();
            DisposeAudioPreview();
            VoiceSettings.Instance.CommitFirstRunSetup(_draft);
            _completed = true;
            _page = ReadyPage;
            BuildPage();
        }
        catch (Exception ex)
        {
            VoiceChatPlugin.VoiceChatPluginMain.Logger.LogError(
                "[PC-SETUP] Could not save setup: " + ex);
            if (_finishError != null)
            {
                _finishError.color = VoiceUiKit.Danger;
                _finishError.text = "Could not save your setup. Your previous settings are still active. Try again.";
            }
        }
    }

    private static void RequestClose()
    {
        if (_completed)
        {
            CloseInternal(destroy: true);
            return;
        }
        ShowClosePrompt();
    }

    private static void ShowClosePrompt()
    {
        if (_shell == null || _closePrompt != null) return;
        VoiceUiKit.RebindRow.CancelCapture();
        CaptureAudioCheckResults();
        _audioPreview?.StopAllTests();
        _closePrompt = VoiceUiKit.Rect("SetupClosePrompt", _shell.RootRect);
        _closePrompt.Anchor(Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f));
        _closePrompt.offsetMin = Vector2.zero;
        _closePrompt.offsetMax = Vector2.zero;
        _closePrompt.SetAsLastSibling();

        var shade = _closePrompt.gameObject.AddComponent<Image>();
        shade.sprite = VoiceUiKit.Solid(Color.white);
        shade.color = new Color32(0, 0, 0, 205);
        shade.raycastTarget = true;
        _closePromptGroup = _closePrompt.gameObject.AddComponent<CanvasGroup>();
        _closePromptGroup.alpha = 0f;
        _promptAppear = 0f;

        var card = VoiceUiKit.Panel("PromptCard", _closePrompt, SetupSurfaceRaised, rounded: true);
        card.rectTransform.Anchor(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
#if ANDROID
        const float width = 704f, buttonHeight = 72f;
#else
        const float width = 656f, buttonHeight = 52f;
#endif
        const float titleSize = 34f, messageSize = 24f, hintSize = 22f;
        const float titleHeight = 48f, messageHeight = 94f, hintHeight = 32f;
        const float buttonWidth = (width - 72f) * 0.5f;
        const float buttonY = -226f;
        const float height = -buttonY + buttonHeight + 24f;
        card.rectTransform.sizeDelta = new Vector2(width, height);
        card.rectTransform.anchoredPosition = Vector2.zero;
        _closePromptCard = card.rectTransform;
        AddPanelBorder(card.rectTransform, SetupBorder);

        AddText(card.rectTransform, "Leave setup?", titleSize,
            VoiceUiKit.TextBright, TextAlignmentOptions.Left, FontStyles.Bold,
            new Vector2(28f, -18f), new Vector2(width - 56f, titleHeight));
        _promptMessage = AddText(card.rectTransform,
            "Using existing settings discards the changes you made in setup.",
            messageSize, SetupTextSecondary, TextAlignmentOptions.Left, FontStyles.Normal,
            new Vector2(28f, -70f), new Vector2(width - 56f, messageHeight), wrap: true);
        AddText(card.rectTransform, "You can run setup again from Settings.", hintSize,
            SetupTextSecondary, TextAlignmentOptions.Left, FontStyles.Normal,
            new Vector2(28f, -78f - messageHeight), new Vector2(width - 56f, hintHeight));
        PromptButtons.Clear();
        PromptButtons.Add(new VoiceUiKit.ActionButton(card.rectTransform, "Use existing settings", buttonWidth, buttonHeight,
            28f, buttonY, VoiceUiKit.ButtonKind.Secondary, UseExistingSettings));
        PromptButtons.Add(new VoiceUiKit.ActionButton(card.rectTransform, "Continue setup", buttonWidth, buttonHeight,
            width - buttonWidth - 28f, buttonY, VoiceUiKit.ButtonKind.Primary, HideClosePrompt));
        VoiceUiKit.SwallowClick();
        _inputLockedUntilFrame = Time.frameCount + 1;
    }

    private static void HideClosePrompt()
    {
        VoiceUiKit.SwallowClick();
        if (_closePrompt != null) Object.Destroy(_closePrompt.gameObject);
        _closePrompt = null;
        _closePromptCard = null;
        _closePromptGroup = null;
        _promptMessage = null;
        PromptButtons.Clear();
        _inputLockedUntilFrame = Time.frameCount + 1;
    }

    private static void CloseInternal(bool destroy)
    {
        _shown = false;
        _returnToReview = false;
        VoiceUiKit.RebindRow.CancelCapture();
        DisposeAudioPreview();
        if (_hudPreview != null)
        {
            try { _hudPreview.Dispose(); } catch { }
            _hudPreview = null;
        }
        if (destroy && _shell?.Root != null) Object.Destroy(_shell.Root);
        _shell = null;
        _chromeRoot = null;
        _hudPreviewHost = null;
        _pageRoot = null;
        _pageGroup = null;
        _closePrompt = null;
        _closePromptCard = null;
        _closePromptGroup = null;
        _promptMessage = null;
        _draft = null;
#if !ANDROID
        DeviceGroups.Clear();
#endif
        Rows.Clear();
        Buttons.Clear();
        PromptButtons.Clear();
        HudCards.Clear();
        VoiceUiKit.SwallowClick();
    }

    private static void TickAudioPage(float dt)
    {
        if (_draft == null || _audioPreview == null) return;
#if !ANDROID
        VoiceChatLocalSettings.MaybeRefreshDeviceLists(resolveSavedIndices: false);
#endif
        _audioPreview.RefreshMicrophoneSettings(_draft);
#if STARLIGHT
        if (_inputStatus != null)
        {
            string input = _draft.MicrophoneIndex() < 0
                ? "Reconnect the mic or choose Default."
                : _draft.MicrophoneSelectionChanged && !_audioPreview.IsMicrophoneTestActive
                    ? "Test to check the selected mic."
                    : AndroidMicrophone.InputStatus;
            if (_inputStatus.text != input) _inputStatus.text = input;
        }
#endif
        _micLevelMeter?.SetLevel(_audioPreview.LiveLevel, _audioPreview.IsListening);
        _micLevelMeter?.Tick(dt, _audioPreview.IsMicrophoneTestActive);
        if (_audioPreview.MicrophoneSignalDetected)
        {
            _microphoneSignalDetected = true;
            _verifiedMicrophoneDevice = _draft.MicrophoneDevice;
        }
        if (_audioPreview.OutputTestCompleted)
        {
            _outputTestCompleted = true;
            _verifiedSpeakerDevice = _draft.SpeakerDevice;
        }
        if (_microphoneStatus != null)
        {
            string status = _audioPreview.MicrophoneStatus;
            _microphoneStatus.text = status;
            _microphoneStatus.color = _audioPreview.IsListening && _audioPreview.MicrophoneSignalDetected &&
                _micLevelMeter?.DisplayLevel > 0.01f ? SetupSuccess : SetupTextSecondary;
#if ANDROID
            if (status == MicrophonePermission.DeniedMessage) _microphoneStatus.color = SetupWarning;
#endif
        }
        if (_outputStatus != null)
        {
            _outputStatus.text = _audioPreview.OutputStatus;
            _outputStatus.color = _audioPreview.OutputTestCompleted ? SetupSuccess : SetupTextSecondary;
        }
        _micTestButton?.SetText(_audioPreview.IsMicrophoneTestStarting
            ? "Cancel mic start"
            : _audioPreview.IsMicrophoneTestActive ? "Stop mic test" : "Test mic");
        _speakerTestButton?.SetText(_audioPreview.IsPlayingTone
            ? "Playing..."
            : _audioPreview.IsPreparingTone ? "Opening output..." : "Test output");

#if !ANDROID
        for (int i = 0; i < DeviceGroups.Count; i++)
            DeviceGroups[i].alpha = _audioPreview.IsSpeakerTestBusy ? 0.6f : 1f;
        if (_audioPreview.ConsumeUiRefresh() ||
            (!VoiceUiKit.RebindRow.IsCapturing &&
             (_micListVersion != VoiceChatLocalSettings.MicDeviceListVersion ||
              _speakerListVersion != VoiceChatLocalSettings.SpkDeviceListVersion)))
        {
            BuildPage();
        }
#endif
    }

    private static void TickHudCards(float dt)
    {
        if (_draft != null && _builtHudSpeakingBarHidden != _draft.HideSpeakingBar)
        {
            BuildPage();
            return;
        }
#if ANDROID
        for (int i = 0; i < HudCards.Count; i++) HudCards[i].Tick(dt);
#else
        _hoveredHudSettings = null;
        _hoveredHudDescription = null;
        if (_draft?.HideSpeakingBar == true) return;
        for (int i = 0; i < HudCards.Count; i++) HudCards[i].Tick(dt);
        if (_hudDescriptionText != null)
        {
            _hudDescriptionText.text = _hoveredHudDescription ?? SelectedHudDescription();
            _hudDescriptionText.color = _hoveredHudDescription != null
                ? VoiceUiKit.TextPrimary
                : SetupTextSecondary;
        }
#endif
    }

    private static void EnsureHudPreview()
    {
        if (_hudPreview != null || _shell == null) return;
        try
        {
            _hudPreviewHost = VoiceUiKit.Rect("SetupHudPreviewHost", _shell.PaneRoot);
            Vector2 previewSize = SpeakingBarLivePreview.EmbeddedCardSize;
            PlaceTopLeft(_hudPreviewHost, ContentSideInset + 22f, ContentTopY,
                previewSize.x, previewSize.y);
            _hudPreviewHost.localScale = new Vector3(HudPreviewScale, HudPreviewScale, 1f);
            _hudPreview = new SpeakingBarLivePreview(_hudPreviewHost, Vector2.zero, embedded: true);
        }
        catch (Exception ex)
        {
            VoiceChatPlugin.VoiceChatPluginMain.Logger.LogWarning(
                "[PC-SETUP] HUD live preview is unavailable: " + ex.Message);
            if (_hudPreviewHost != null)
            {
                _hudPreviewHost.gameObject.SetActive(false);
                Object.Destroy(_hudPreviewHost.gameObject);
                _hudPreviewHost = null;
            }
            _hudPreview = null;
        }
    }

    private static void TickHudPreview(float dt, bool render)
    {
        if (_hudPreview == null || _draft == null) return;
        float reveal = render ? Smooth(_hudReveal) : 0f;
        try
        {
            if (_draft.HideSpeakingBar)
            {
                _hudPreview.SetPresentation(0f, shouldRender: false);
                return;
            }
            var settings = _hoveredHudSettings ?? _draft.Hud;
            if (!_hudPreview.IsWarmupReady)
                _hudPreview.Prewarm(settings, dt);
            bool visible = render && reveal > 0.01f;
            _hudPreview.SetPresentation(reveal, visible);
            if (visible)
                _hudPreview.Tick(settings, dt);
        }
        catch (Exception ex)
        {
            VoiceChatPlugin.VoiceChatPluginMain.Logger.LogWarning(
                "[PC-SETUP] HUD preview was disabled: " + ex.Message);
            try { _hudPreview.Dispose(); } catch { }
            _hudPreview = null;
        }
    }

    private static void ApplyPresentation()
    {
        if (_shell == null) return;
#if ANDROID
        float maxScale = VoiceUiKit.MobileFit(PanelWidth, PanelHeight);
#else
        Rect canvas = VoiceUiKit.CanvasRect.rect;
        float availableW = canvas.width > 1f ? canvas.width : 1920f;
        float availableH = canvas.height > 1f ? canvas.height : 1080f;
        float maxScale = Mathf.Min(1f,
            Mathf.Min(availableW / (PanelWidth + 64f), availableH / (PanelHeight + 64f)));
#endif
        float scale = maxScale * Mathf.Lerp(0.96f, 1f, Smooth(_appear));
        _shell.RootRect.localScale = new Vector3(scale, scale, 1f);
        _shell.Group.alpha = Smooth(_appear);
        _shell.SetLayoutOffset(Vector2.zero);
    }

    private static void HandleRows()
    {
        if (Time.frameCount <= _inputLockedUntilFrame) return;
        if (!VoiceUiKit.PointerHeld)
        {
            for (int i = 0; i < Rows.Count; i++) Rows[i].OnMouseUp();
            return;
        }
        if (VoiceUiKit.RowDown)
        {
            for (int i = 0; i < Rows.Count; i++)
            {
                if (Rows[i] is VoiceUiKit.StepperRow && _audioPreview?.IsSpeakerTestBusy == true) continue;
#if STARLIGHT
                Rows[i].Press();
#else
                Rows[i].OnMouseDown();
#endif
            }
        }
        else
        {
            for (int i = 0; i < Rows.Count; i++)
                if (Rows[i].IsDragging) Rows[i].OnMouseDrag();
        }
    }

    private static void TickButtons(List<VoiceUiKit.ActionButton> buttons, float dt)
    {
        for (int i = 0; i < buttons.Count; i++)
            buttons[i].Tick(dt, Time.frameCount > _inputLockedUntilFrame);
    }

    private static bool PointerOverAnyButton(List<VoiceUiKit.ActionButton> buttons)
    {
        for (int i = 0; i < buttons.Count; i++)
            if (buttons[i].IsPointerOver) return true;
        return false;
    }


    private static void DisposeAudioPreview()
    {
        if (_audioPreview == null) return;
        try { _audioPreview.Dispose(); } catch { }
        _audioPreview = null;
    }

    private static void CaptureAudioCheckResults()
    {
        if (_audioPreview == null || _draft == null) return;
        if (_audioPreview.MicrophoneSignalDetected)
        {
            _microphoneSignalDetected = true;
            _verifiedMicrophoneDevice = _draft.MicrophoneDevice;
        }
        if (_audioPreview.OutputTestCompleted)
        {
            _outputTestCompleted = true;
            _verifiedSpeakerDevice = _draft.SpeakerDevice;
        }
    }

    private static TextMeshProUGUI BuildPageHeading(string title, string subtitle, float reservedWidth = 0f)
    {
        float width = ContentWidth - 44f - reservedWidth;
        AddText(_pageRoot!, title, 36f, VoiceUiKit.TextBright, TextAlignmentOptions.Left,
            FontStyles.Bold, new Vector2(22f, 0f), new Vector2(width, 50f));
        return AddText(_pageRoot!, subtitle, 23f, SetupTextSecondary, TextAlignmentOptions.Left,
            FontStyles.Normal, new Vector2(22f, -52f), new Vector2(width, 36f));
    }

    private static void AddPanelBorder(RectTransform panel, Color32 color)
    {
        var outline = panel.gameObject.AddComponent<Outline>();
        outline.effectColor = color;
        outline.effectDistance = new Vector2(1f, -1f);
        outline.useGraphicAlpha = true;
    }

#if !ANDROID
    private static void AddBindingRow(
        RectTransform parent,
        float width,
        float y,
        string label,
        Func<FirstRunSetupBinding> get,
        Action<FirstRunSetupBinding> set,
        string? help)
    {
        AddRow(new VoiceUiKit.RebindRow(
                () => get().Key,
                (key, modifier, match) => set(new FirstRunSetupBinding(key, modifier, match)),
                () => set(new FirstRunSetupBinding(KeyCode.None, KeyCode.None, VoiceModifierMatch.Exact)),
                () => get().Modifier,
                () => get().ModifierMatch)
            .Build(parent, label, width, y, 78f, help))
            .ShowDescription();
    }

    private static void BuildSummaryRow(
        float y, VoiceSettingsCategory category, string title, IReadOnlyList<string> lines, Action edit)
    {
        if (_pageRoot == null) return;
        var row = VoiceUiKit.Rect("Review" + title, _pageRoot);
        PlaceTopLeft(row, 0f, y, ContentWidth, SummaryHeight);
        var icon = VoiceUiKit.Rect("ReviewIcon", row).gameObject.AddComponent<Image>();
        icon.sprite = VoiceUiBranding.CategoryIcon(category);
        icon.preserveAspect = true;
        icon.raycastTarget = false;
        PlaceTopLeft(icon.rectTransform, 22f, -14f, 36f, 36f);
        AddText(row, title, 28f, VoiceUiKit.TextBright, TextAlignmentOptions.Left, FontStyles.Bold,
            new Vector2(74f, -10f), new Vector2(ContentWidth - 246f, 44f));
        AddButton(row, "Edit", 112f, 52f, ContentWidth - 134f, -48f, VoiceUiKit.ButtonKind.Secondary, edit);
        float width = (ContentWidth - 256f) * 0.5f;
        for (int i = 0; i < lines.Count && i < 4; i++)
        {
            var line = AddText(row, lines[i], 23f, SetupTextSecondary, TextAlignmentOptions.Left,
                FontStyles.Normal, new Vector2(74f + i / 2 * (width + 24f), -54f - i % 2 * 38f),
                new Vector2(width, 36f));
            line.richText = false;
            line.enableAutoSizing = true;
            line.fontSizeMax = 23f;
            line.fontSizeMin = 19f;
        }
        var divider = VoiceUiKit.Panel("ReviewDivider", row, VoiceUiKit.Divider, rounded: false);
        PlaceTopLeft(divider.rectTransform, 22f, 1f - SummaryHeight, ContentWidth - 44f, 1f);
    }


#endif
    private static VoiceUiKit.Row AddRow(VoiceUiKit.Row row)
    {
        Rows.Add(row);
        return row;
    }

    private static VoiceUiKit.ActionButton AddButton(
        RectTransform parent,
        string text,
        float width,
        float height,
        float x,
        float y,
        VoiceUiKit.ButtonKind kind,
        Action click,
        Func<bool>? enabled = null)
    {
        var button = new VoiceUiKit.ActionButton(parent, text, width, height, x, y, kind, click, enabled);
        Buttons.Add(button);
        return button;
    }

    private static TextMeshProUGUI AddText(
        Transform parent,
        string text,
        float size,
        Color32 color,
        TextAlignmentOptions alignment,
        FontStyles style,
        Vector2 position,
        Vector2 dimensions,
        bool wrap = false)
    {
        var tmp = VoiceUiKit.Text("SetupText", parent, text, size, color, alignment, style);
        PlaceTopLeft(tmp.rectTransform, position.x, position.y, dimensions.x, dimensions.y);
        tmp.enableWordWrapping = wrap;
        tmp.overflowMode = TextOverflowModes.Ellipsis;
        return tmp;
    }

    private static void PlaceTopLeft(RectTransform rt, float x, float y, float w, float h)
    {
        rt.Anchor(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f));
        rt.sizeDelta = new Vector2(w, h);
        rt.anchoredPosition = new Vector2(x, y);
    }

#if !ANDROID
    private static string DeviceName(IReadOnlyList<string> names, int index)
        => names.Count == 0
            ? "No devices found"
            : names[Mathf.Clamp(index, 0, names.Count - 1)];

    private static int DraftMicrophoneIndexForUi()
    {
        if (_draft == null) return 0;
        int resolved = _draft.MicrophoneIndex();
        return resolved >= 0 ? resolved : VoiceChatLocalSettings.MicDeviceNames.Length;
    }

    private static int DraftMicrophoneCountForUi()
    {
        int count = VoiceChatLocalSettings.MicDeviceNames.Length;
        return _draft != null && !string.IsNullOrEmpty(_draft.MicrophoneDevice) &&
               _draft.MicrophoneIndex() < 0 ? count + 1 : count;
    }

    private static string DraftMicrophoneNameForUi(int index)
        => index < VoiceChatLocalSettings.MicDeviceNames.Length
            ? DeviceName(VoiceChatLocalSettings.MicDeviceNames, index)
            : (_draft?.MicrophoneDisplayName() ?? "Saved device") + " (saved device)";

#if WINDOWS
    private static int DraftSpeakerIndexForUi()
    {
        if (_draft == null) return 0;
        int resolved = _draft.SpeakerIndex();
        return resolved >= 0 ? resolved : VoiceChatLocalSettings.SpkDeviceNames.Length;
    }

    private static int DraftSpeakerCountForUi()
    {
        int count = VoiceChatLocalSettings.SpkDeviceNames.Length;
        return _draft != null && !string.IsNullOrEmpty(_draft.SpeakerDevice) &&
               _draft.SpeakerIndex() < 0 ? count + 1 : count;
    }

    private static string DraftSpeakerNameForUi(int index)
        => index < VoiceChatLocalSettings.SpkDeviceNames.Length
            ? DeviceName(VoiceChatLocalSettings.SpkDeviceNames, index)
            : (_draft?.SpeakerDisplayName() ?? "Saved device") + " (saved device)";
#endif

    private static string CompactDevice(string displayName)
    {
        string value = string.IsNullOrWhiteSpace(displayName) ? "System Default" : displayName;
        return value.Length <= 30 ? value : value.Substring(0, 27) + "...";
    }

#endif
    private static bool OutputVerifiedForCurrentDraft
        => _draft != null && _outputTestCompleted &&
           string.Equals(_verifiedSpeakerDevice, _draft.SpeakerDevice,
               StringComparison.OrdinalIgnoreCase);

    private static bool MicrophoneVerifiedForCurrentDraft
        => _draft != null && _microphoneSignalDetected &&
           string.Equals(_verifiedMicrophoneDevice, _draft.MicrophoneDevice,
               StringComparison.OrdinalIgnoreCase);

    private static string AudioVerificationSummary()
    {
        if (MicrophoneVerifiedForCurrentDraft && OutputVerifiedForCurrentDraft)
            return "Mic and output tested";
        if (MicrophoneVerifiedForCurrentDraft) return "Mic tested / output optional";
        if (OutputVerifiedForCurrentDraft) return "Output tested / mic optional";
        return "Audio tests optional";
    }

    private static string YesNo(bool value) => value ? "Yes" : "No";
    private static string ShownHidden(bool hidden) => hidden ? "hidden" : "shown";

#if !ANDROID
    private static string FriendlyPosition(SpeakingBarPosition position) => position switch
    {
        SpeakingBarPosition.TopLeft => "Top left",
        SpeakingBarPosition.TopMiddle => "Top center",
        SpeakingBarPosition.TopRight => "Top right",
        SpeakingBarPosition.MiddleLeft => "Middle left",
        SpeakingBarPosition.MiddleRight => "Middle right",
        SpeakingBarPosition.BottomLeft => "Bottom left",
        SpeakingBarPosition.BottomMiddle => "Bottom center",
        SpeakingBarPosition.BottomRight => "Bottom right",
        _ => position.ToString(),
    };

    private static string HudPlacementSummary(SpeakingBarPreviewSettings settings)
        => settings.ManualLayout
            ? $"Manual {settings.ManualOrientation.ToString().ToLowerInvariant()} / " +
              $"X {Mathf.RoundToInt(settings.ManualX * 100f)}% / Y {Mathf.RoundToInt(settings.ManualY * 100f)}%"
            : FriendlyPosition(settings.Position);

    private static string SelectedHudDescription()
    {
        if (_draft == null) return "Hover a layout to preview it live. Select one to use it.";
        return _draft.SelectedHudDescription();
    }

#endif
    private static string? SetupValidationIssue()
    {
        if (_draft == null) return "Setup is still loading.";
#if !ANDROID || STARLIGHT
        if (_draft.MicrophoneSelectionChanged &&
            !string.IsNullOrEmpty(_draft.MicrophoneDevice) && _draft.MicrophoneIndex() < 0)
            return "The selected microphone is no longer available. Return to Audio and choose another device or Default.";
#endif
#if WINDOWS
        if (_draft.SpeakerSelectionChanged &&
            !string.IsNullOrEmpty(_draft.SpeakerDevice) && _draft.SpeakerIndex() < 0)
            return "The selected output device is no longer available. Return to Audio and choose another device or Default.";
#endif
#if WINDOWS
        if (_draft.MicMode == VoiceMicMode.PushToTalk && _draft.PushToTalk.Key == KeyCode.None)
            return "Choose a Push to Talk shortcut before saving, or switch to Open Mic.";

        string? bindingIssue = BindingValidationIssue(_draft);
        if (bindingIssue != null) return bindingIssue;
#endif
        return null;
    }

    internal static string? BindingValidationIssue(FirstRunSetupDraft draft)
    {
        var bindings = new (string Name, FirstRunSetupBinding Binding)[]
        {
            ("Mute microphone", draft.ToggleMute),
            ("Push to Mute", draft.PushToMute),
            ("Push to Talk", draft.PushToTalk),
            ("Mute playback", draft.ToggleSpeaker),
            ("Open voice menu", draft.OpenVoiceSettings),
        };
        for (int i = 0; i < bindings.Length; i++)
            for (int j = i + 1; j < bindings.Length; j++)
            {
                if (!BindingsConflict(bindings[i].Binding, bindings[j].Binding)) continue;
                return $"{bindings[i].Name} and {bindings[j].Name} use the same shortcut. Edit Controls before saving.";
            }
        return null;
    }

    private static bool BindingsConflict(FirstRunSetupBinding a, FirstRunSetupBinding b)
        => a.Key != KeyCode.None && a.Key == b.Key && a.Modifier == b.Modifier;

    private static float Smooth(float value)
    {
        value = Mathf.Clamp01(value);
        return value * value * (3f - 2f * value);
    }



    private sealed class HudPresetCard
    {
        private readonly int _index;
        private readonly string _name;
        private readonly string _description;
#if !ANDROID
        private readonly SpeakingBarPreviewSettings _previewSettings;
#endif
        private RectTransform _root = null!;
        private Image _surface = null!;
        private TextMeshProUGUI _title = null!;
        private float _hover;

        internal HudPresetCard(int index, FirstRunHudPreset preset)
        {
            _index = index;
            _name = preset.Name;
            _description = preset.Description;
#if !ANDROID
            _previewSettings = FirstRunHudPresets.Apply(_draft!.Hud, preset);
#endif
        }

        internal void Build(
            RectTransform parent, float x, float y, float width, float height)
        {
            bool selected = _draft?.SelectedHudPreset == _index;
            _surface = VoiceUiKit.Panel("HudPreset", parent,
                selected ? VoiceUiKit.SegmentSelected : VoiceUiKit.ControlBg).Round(VoiceUiKit.RadiusControl);
            _root = _surface.rectTransform;
            PlaceTopLeft(_root, x, y, width, height);
            _title = AddText(_root, _name, 24f,
                selected ? VoiceUiKit.OnAccent : VoiceUiKit.TextPrimary,
                TextAlignmentOptions.Center, FontStyles.Bold,
                new Vector2(8f, 0f), new Vector2(width - 16f, height));
            _title.enableAutoSizing = true;
            _title.fontSizeMax = 24f;
            _title.fontSizeMin = 21f;
        }

        internal void Tick(float dt)
        {
            if (_draft == null || _root == null || _draft.HideSpeakingBar) return;
            bool over = VoiceUiKit.Contains(_root);
            bool selected = _draft.SelectedHudPreset == _index;
#if !ANDROID
            if (over)
            {
                _hoveredHudSettings = _previewSettings;
                _hoveredHudDescription = _description;
            }
#endif
            if (over && Time.frameCount > _inputLockedUntilFrame && VoiceUiKit.PointerDown)
            {
                _draft.SelectHudPreset(_index);
#if ANDROID
                if (_hudDescriptionText != null) _hudDescriptionText.text = _description;
#endif
                selected = true;
                VoiceUiKit.SwallowClick();
            }

            _hover = Mathf.MoveTowards(_hover, over ? 1f : 0f, dt * 10f);
            _surface.color = selected ? VoiceUiKit.SegmentSelected
                : VoiceUiKit.Lerp(VoiceUiKit.ControlBg, VoiceUiKit.ControlHover, _hover);
            _title.color = selected ? VoiceUiKit.OnAccent : VoiceUiKit.TextPrimary;
        }

    }

}
