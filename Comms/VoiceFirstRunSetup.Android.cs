#if ANDROID
using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace VoiceChatPlugin.VoiceChat;

internal static partial class VoiceFirstRunSetup
{
    private const float PanelWidth = 1280f;
    private const float PanelHeight = 768f;
    private const float FooterHeight = 96f;
    private const float SetupRowHeight = 112f;

#if STARLIGHT
    private static TextMeshProUGUI? _inputStatus;
    private static int _micListVersion;
    private static bool _builtInputPicker;
    private static bool ShowInputPicker =>
        AndroidMicrophone.ShowInputPicker || !string.IsNullOrEmpty(_draft?.MicrophoneDevice);

    private static int AvailableInputCount()
    {
        int count = VoiceChatLocalSettings.MicDeviceNames.Length;
        return count > 0 && !VoiceChatLocalSettings.MicDevices[count - 1].IsAvailable ? count - 1 : count;
    }

    private static void InvalidateInputTest()
    {
        _audioPreview?.StopMicrophone();
        _audioPreview?.InvalidateMicrophoneVerification();
        _microphoneSignalDetected = false;
        _verifiedMicrophoneDevice = string.Empty;
    }

    private static void SelectInput(int index)
    {
        if (_draft == null || !FirstRunSetupDraft.CanSelectDeviceIndex(index, VoiceChatLocalSettings.MicDevices)) return;
        InvalidateInputTest();
        _draft.SetMicrophoneIndex(index);
    }

    private static void BuildInputPicker(FirstRunSetupDraft draft)
    {
        AddRow(new VoiceUiKit.StepperRow(
                () =>
                {
                    int index = draft.MicrophoneIndex();
                    return index >= 0 ? index : AvailableInputCount();
                },
                SelectInput,
                () => AvailableInputCount() + (draft.MicrophoneIndex() < 0 ? 1 : 0),
                i => i < AvailableInputCount()
                    ? VoiceChatLocalSettings.MicDeviceNames[i]
                    : "Disconnected: " + draft.MicrophoneDisplayName(),
                fullWidthValue: true)
            .Build(_pageRoot!, "Microphone", ContentWidth, 0f, 168f)
            .WithReset(() => !string.IsNullOrEmpty(draft.MicrophoneDevice), () => SelectInput(0)))
            .ShowDescription("Default lets Android choose. Tests are optional. Allow mic access if asked.");
    }
#endif

    private static void BuildAudioPage()
    {
        if (_pageRoot == null || _draft == null) return;
        float top = ContentTopY, titleY = -14f, testY = -68f, statusY = -150f, statusHeight = 108f;
#if STARLIGHT
        bool picker = _builtInputPicker;
#else
        bool picker = false;
#endif
        if (picker)
        {
#if STARLIGHT
            BuildInputPicker(_draft);
#endif
            top = -168f;
            titleY = 0f;
            testY = -44f;
            statusY = -120f;
            statusHeight = 102f;
        }
        else
        {
            BuildPageHeading("Test your audio (optional)",
                "Android chooses your audio devices. Allow Starlight to use your mic if asked.");
        }
        _audioPreview ??= new FirstRunAudioPreview();

        float width = (ContentWidth - 24f) * 0.5f;
        var input = VoiceUiKit.Rect("InputChannel", _pageRoot);
        float channelHeight = statusHeight - statusY;
        PlaceTopLeft(input, 0f, top, width, channelHeight);
        if (picker)
        {
#if STARLIGHT
            _inputStatus = AddText(input, AndroidMicrophone.InputStatus, 23f, VoiceUiKit.TextPrimary,
                TextAlignmentOptions.Left, FontStyles.Normal, new Vector2(22f, titleY),
                new Vector2(width - 44f, 40f));
            _inputStatus.richText = false;
            _inputStatus.enableAutoSizing = true;
            _inputStatus.fontSizeMin = 19f;
            _inputStatus.fontSizeMax = 23f;
#endif
        }
        else
        {
            AddText(input, "Microphone", 28f, VoiceUiKit.TextBright, TextAlignmentOptions.Left,
                FontStyles.Bold, new Vector2(22f, titleY), new Vector2(width - 44f, 40f));
        }
        _micTestButton = AddButton(input, "Test mic", 240f, 72f, 22f, testY,
            VoiceUiKit.ButtonKind.Secondary, () =>
            {
                if (_audioPreview == null || _draft == null) return;
                if (_audioPreview.IsMicrophoneTestActive) _audioPreview.StopMicrophone();
                else _audioPreview.StartMicrophone(_draft);
            }, () => _audioPreview?.IsSpeakerTestBusy != true);
        _micLevelMeter = new VoiceUiKit.LiveLevelMeter(input, "MicLiveLevel", width - 308f, 18f);
        PlaceTopLeft(_micLevelMeter.Root, 286f, testY - 27f, width - 308f, 18f);
        _microphoneStatus = AddText(input, _audioPreview.MicrophoneStatus, 23f, SetupTextSecondary,
            TextAlignmentOptions.Left, FontStyles.Normal, new Vector2(22f, statusY),
            new Vector2(width - 44f, statusHeight), wrap: true);

        var divider = VoiceUiKit.Panel("AudioDivider", _pageRoot, VoiceUiKit.Divider, rounded: false);
        PlaceTopLeft(divider.rectTransform, ContentWidth * 0.5f, top + titleY, 1f, titleY + channelHeight);
        var output = VoiceUiKit.Rect("OutputChannel", _pageRoot);
        PlaceTopLeft(output, width + 24f, top, width, channelHeight);
        AddText(output, "Speakers or headphones", 28f, VoiceUiKit.TextBright, TextAlignmentOptions.Left,
            FontStyles.Bold, new Vector2(22f, titleY), new Vector2(width - 44f, 40f));
        _speakerTestButton = AddButton(output, "Test output", 240f, 72f, 22f, testY,
            VoiceUiKit.ButtonKind.Secondary, () => _audioPreview?.PlayTestSound(_draft),
            () => _audioPreview is { IsSpeakerTestBusy: false, IsMicrophoneTestStarting: false });
        _outputStatus = AddText(output, _audioPreview.OutputStatus, 23f, SetupTextSecondary,
            TextAlignmentOptions.Left, FontStyles.Normal, new Vector2(22f, statusY),
            new Vector2(width - 44f, statusHeight), wrap: true);

        AddRow(new VoiceUiKit.SliderRow(
                () => _draft.MasterVolume, v => _draft.MasterVolume = v,
                0.1f, 2f, v => $"{Mathf.RoundToInt(v * 100f)}%")
            .Build(_pageRoot, "Playback volume", ContentWidth, -390f, SetupRowHeight,
                "Adjust how loud other players and the test sound are."))
            .ShowDescription("Other players and the test sound.");
    }

    private static void BuildControlsPage()
    {
        if (_pageRoot == null || _draft == null) return;
        BuildPageHeading("Choose how you talk", "Use the mic and speaker buttons on the HUD. You can move them in HUD settings.");
        AddRow(new VoiceUiKit.MicModeRow(() => _draft.MicMode, mode => _draft.MicMode = mode)
            .Build(_pageRoot, ContentWidth, ContentTopY, SetupRowHeight, AndroidVoiceUiPolicy.MicrophoneControlHelp))
            .ShowDescription();
        float width = (ContentWidth - 16f) * 0.5f;
        var muted = VoiceUiKit.Rect("StartMuted", _pageRoot);
        PlaceTopLeft(muted, 0f, ContentTopY - SetupRowHeight, width, SetupRowHeight);
        AddRow(new VoiceUiKit.ToggleRow(() => _draft.StartMuted, value => _draft.StartMuted = value)
            .Build(muted, "Start muted", width, 0f, SetupRowHeight, "Join muted in Open Mic mode."))
            .ShowDescription("Mute on join in Open Mic.");
        var deafened = VoiceUiKit.Rect("StartDeafened", _pageRoot);
        PlaceTopLeft(deafened, width + 16f, ContentTopY - SetupRowHeight, width, SetupRowHeight);
        AddRow(new VoiceUiKit.ToggleRow(() => _draft.StartDeafened, value => _draft.StartDeafened = value)
            .Build(deafened, "Start deafened", width, 0f, SetupRowHeight,
                "Join with playback and your mic off until you undeafen."))
            .ShowDescription("Audio and mic off on join.");

        float guideWidth = (ContentWidth - 32f) / 3f;
        _micModeHelpText = BuildTouchGuide(0f, guideWidth, "VoiceChatPlugin.Resources.MicOn.png", "Microphone",
            AndroidVoiceUiPolicy.MicModeHelp(_draft.MicMode == VoiceMicMode.PushToTalk));
        BuildTouchGuide(guideWidth + 16f, guideWidth, VoiceChatHudState.AndroidRadioSprite,
            "Team Radio", AndroidVoiceUiPolicy.TeamRadioControlHelp);
        BuildTouchGuide((guideWidth + 16f) * 2f, guideWidth, "VoiceChatPlugin.Resources.SpeakerOn.png",
            "Deafen", "Tap the speaker to pause playback and your mic. Tap again to resume.");
    }

    private static TextMeshProUGUI BuildTouchGuide(float x, float width, string resource, string title, string description)
    {
        var guide = VoiceUiKit.Rect("TouchGuide", _pageRoot!);
        PlaceTopLeft(guide, x, -338f, width, 170f);
        var icon = VoiceUiKit.Rect("ControlIcon", guide).gameObject.AddComponent<Image>();
        icon.sprite = VoiceChatHudState.LoadSprite(resource, highQuality: true);
        icon.enabled = icon.sprite != null;
        icon.preserveAspect = true;
        icon.raycastTarget = false;
        PlaceTopLeft(icon.rectTransform, 22f, 0f, 36f, 36f);
        AddText(guide, title, 26f, VoiceUiKit.TextBright, TextAlignmentOptions.Left, FontStyles.Bold,
            new Vector2(70f, 0f), new Vector2(width - 92f, 36f));
        return AddText(guide, description, 22f, SetupTextSecondary, TextAlignmentOptions.TopLeft, FontStyles.Normal,
            new Vector2(22f, -44f), new Vector2(width - 44f, 126f), wrap: true);
    }

    private static void BuildHudPage()
    {
        if (_pageRoot == null || _draft == null) return;
        _builtHudSpeakingBarHidden = _draft.HideSpeakingBar;
        if (_draft.HideSpeakingBar)
        {
            BuildPageHeading("In-game display", "Choose which voice controls and indicators to show.");
            AddText(_pageRoot, "Speaking bar hidden", 30f, VoiceUiKit.TextBright,
                TextAlignmentOptions.Center, FontStyles.Bold,
                new Vector2(22f, -134f), new Vector2(ContentWidth - 44f, 42f));
            AddText(_pageRoot, "Turn on Speaking bar below to choose a layout.", 23f, SetupTextSecondary,
                TextAlignmentOptions.Center, FontStyles.Normal,
                new Vector2(22f, -186f), new Vector2(ContentWidth - 44f, 36f));
        }
        else
        {
            _hudDescriptionText = BuildPageHeading("Speaking bar layout", _draft.SelectedHudDescription(), 282f);
            AddButton(_pageRoot, "Use existing layout", 266f, 72f, ContentWidth - 288f, -6f,
                VoiceUiKit.ButtonKind.Secondary, () =>
                {
                    _draft.SelectOriginalHud();
                    BuildPage();
                });
            const int columns = 5;
            const float gap = 12f;
            float cardWidth = (ContentWidth - 44f - gap * (columns - 1)) / columns;
            for (int i = 0; i < FirstRunHudPresets.All.Count; i++)
            {
                var preset = FirstRunHudPresets.All[i];
                var card = new HudPresetCard(i, preset);
                card.Build(_pageRoot, 22f + i % columns * (cardWidth + gap),
                    ContentTopY - i / columns * (72f + gap), cardWidth, 72f);
                HudCards.Add(card);
            }
        }

        float width = (ContentWidth - 16f) * 0.5f;
        var left = VoiceUiKit.Rect("LeftHudVisibility", _pageRoot);
        PlaceTopLeft(left, 0f, -280f, width, SetupRowHeight * 2f);
        var right = VoiceUiKit.Rect("RightHudVisibility", _pageRoot);
        PlaceTopLeft(right, width + 16f, -280f, width, SetupRowHeight * 2f);
        AddRow(new VoiceUiKit.ToggleRow(
                () => !_draft.HideVoiceControls, value => _draft.HideVoiceControls = !value)
            .Build(left, "Voice controls", width, 0f, SetupRowHeight,
                "Show the mic, speaker and radio buttons. Push to Talk by touch needs the mic button."))
            .ShowDescription("Mic, speaker and radio.");
        AddRow(new VoiceUiKit.ToggleRow(
                () => !_draft.HideSpeakingBar, value => _draft.HideSpeakingBar = !value)
            .Build(left, "Speaking bar", width, -SetupRowHeight, SetupRowHeight,
                "Show players and avatars as they speak."))
            .ShowDescription("Show who is speaking.");
        AddRow(new VoiceUiKit.ToggleRow(
                () => !_draft.HideMeetingOverlay, value => _draft.HideMeetingOverlay = !value)
            .Build(right, "Meeting glow", width, 0f, SetupRowHeight, "Highlight speakers in meetings."))
            .ShowDescription("Highlight speakers.");
        AddRow(new VoiceUiKit.ToggleRow(
                () => !_draft.HideConnectionStatus, value => _draft.HideConnectionStatus = !value)
            .Build(right, "Connection", width, -SetupRowHeight, SetupRowHeight,
                "Show connection progress and retry messages in the lobby."))
            .ShowDescription("Lobby status and retries.");
    }

    private static void BuildReadyPage()
    {
        if (_pageRoot == null || _draft == null) return;
        AddText(_pageRoot, "Review and save", 36f, VoiceUiKit.TextBright, TextAlignmentOptions.Left,
            FontStyles.Bold, new Vector2(22f, 0f), new Vector2(ContentWidth - 44f, 50f));
        string audio = "Android mic and output";
#if STARLIGHT
        if (_builtInputPicker)
            audio = _draft.MicrophoneIndex() < 0 ? "Mic disconnected" : "Mic: " + _draft.MicrophoneDisplayName();
#endif
        BuildSummaryRow(-56f, VoiceSettingsCategory.Devices, "Audio",
            $"{audio}\n{AudioVerificationSummary()}",
            $"Playback volume: {Mathf.RoundToInt(_draft.MasterVolume * 100f)}%",
            () => EditPage(AudioPage));
        bool pushToTalk = _draft.MicMode == VoiceMicMode.PushToTalk;
        BuildSummaryRow(-168f, VoiceSettingsCategory.Audio, "Controls",
            pushToTalk ? "Push to Talk\nHold the mic to talk" : "Open Mic\nTap the mic to mute",
            $"Start muted: {YesNo(_draft.StartMuted)}\nStart deafened: {YesNo(_draft.StartDeafened)}",
            () => EditPage(ControlsPage));
        string layout = _draft.HideSpeakingBar ? "hidden" : _draft.SelectedHudPreset >= 0
            ? FirstRunHudPresets.All[_draft.SelectedHudPreset].Name : "Custom";
        BuildSummaryRow(-280f, VoiceSettingsCategory.Hud, "HUD",
            $"Speaking bar: {layout}\nVoice controls {ShownHidden(_draft.HideVoiceControls)}",
            $"Meeting glow {ShownHidden(_draft.HideMeetingOverlay)}\nConnection status {ShownHidden(_draft.HideConnectionStatus)}",
            () => EditPage(HudPage));
        bool hiddenMic = pushToTalk && _draft.HideVoiceControls;
        _finishError = AddText(_pageRoot,
            hiddenMic ? "To use Push to Talk by touch, edit HUD and turn on Voice controls."
                : "Save these choices on this device. You can change them later in Settings.",
            23f, hiddenMic ? SetupWarning : SetupTextSecondary, TextAlignmentOptions.Left,
            FontStyles.Normal, new Vector2(22f, -410f), new Vector2(ContentWidth - 44f, 92f), wrap: true);
    }

    private static void BuildSummaryRow(float y, VoiceSettingsCategory category, string title,
        string left, string right, Action edit)
    {
        var row = VoiceUiKit.Rect("Review" + title, _pageRoot!);
        PlaceTopLeft(row, 0f, y, ContentWidth, SetupRowHeight);
        var icon = VoiceUiKit.Rect("ReviewIcon", row).gameObject.AddComponent<Image>();
        icon.sprite = VoiceUiBranding.CategoryIcon(category);
        icon.preserveAspect = true;
        icon.raycastTarget = false;
        PlaceTopLeft(icon.rectTransform, 22f, -36f, 40f, 40f);
        AddText(row, title, 27f, VoiceUiKit.TextBright, TextAlignmentOptions.Left, FontStyles.Bold,
            new Vector2(76f, -36f), new Vector2(150f, 40f));
        float width = (ContentWidth - 428f) * 0.5f;
        AddText(row, left, 23f, SetupTextSecondary, TextAlignmentOptions.Left, FontStyles.Normal,
            new Vector2(238f, -16f), new Vector2(width, 80f)).richText = false;
        AddText(row, right, 23f, SetupTextSecondary, TextAlignmentOptions.Left, FontStyles.Normal,
            new Vector2(254f + width, -16f), new Vector2(width, 80f));
        AddButton(row, "Edit", 136f, 72f, ContentWidth - 158f, -20f, VoiceUiKit.ButtonKind.Secondary, edit);
        var divider = VoiceUiKit.Panel("ReviewDivider", row, VoiceUiKit.Divider, rounded: false);
        PlaceTopLeft(divider.rectTransform, 22f, -111f, ContentWidth - 44f, 1f);
    }
}
#endif
