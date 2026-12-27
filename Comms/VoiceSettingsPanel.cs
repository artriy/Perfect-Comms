using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace VoiceChatPlugin.VoiceChat;

public static class VoiceSettingsPanel
{
    private enum MixSettingsExpansion
    {
        None,
        AliveFocus,
        DeadFocus,
    }

#if ANDROID
    private static readonly float[] CategoryScroll = new float[AndroidVoiceUiPolicy.SettingsCategories.Length];
    private static int _currentCategory;
#else
    private const float PanelW = SpeakingBarLivePreviewWorkspacePolicy.SettingsWidth;
    private const float PanelH = SpeakingBarLivePreviewWorkspacePolicy.SettingsHeight;
    private const float PanelScale = SpeakingBarLivePreviewWorkspacePolicy.NormalScale;
#endif
#if ANDROID
    private const float DeviceRowH = 168f;
    private const bool StackedDevices = true;
    internal const float RowHeight = 104f;
    private const float DenseHeight = RowHeight;
#else
    private const float DeviceRowH = 120f;
    private const bool StackedDevices = false;
    internal const float RowHeight = 97f;
    private const float DenseHeight = 84f;
#endif
    private const float ScrollbarMinThumbHeight = 30f;

    private static readonly string[] Categories =
#if ANDROID
        AndroidVoiceUiPolicy.SettingsCategories;
#else
        { "AUDIO", "DEVICES", "KEYBINDS", "HUD", "ADVANCED" };
#endif

    private static readonly VoiceSettingsCategory[] CategoryOrder =
#if ANDROID
        AndroidVoiceUiPolicy.SettingsCategoryOrder;
#else
    {
        VoiceSettingsCategory.Audio,
        VoiceSettingsCategory.Devices,
        VoiceSettingsCategory.Keybinds,
        VoiceSettingsCategory.Hud,
        VoiceSettingsCategory.Advanced,
    };
#endif

    internal static int CategoryCountForCurrentPlatform => Categories.Length;
    internal static string CategoryNameForCurrentPlatform(int index) => Categories[index];
    internal static VoiceSettingsCategory CategoryForCurrentPlatform(int index) => CategoryOrder[index];

    private static VoiceUiKit.PanelShell? _shell;
    private static VoiceUiKit.CategoryRail? _rail;
    private static readonly List<VoiceUiKit.Row> _rows = new();
    private static VoiceUiKit.Row? _activeRow;
    private static float _scroll;
    private static float _scrollTarget;
    private static float _scrollVelocity;
    private static float _contentHeight;
    private static float _animT;
    private static int _visSignature = int.MinValue;
    private static MixSettingsExpansion _expandedMixSettings;
    private static bool _chatKeybindEditorExpanded;
    private static bool _rebuildRequested;
    private static bool _revealExpandedMix;
    private static RectTransform? _scrollbarRoot;
    private static RectTransform? _scrollbarThumb;
    private static Image? _scrollbarTrackImage;
    private static Image? _scrollbarThumbImage;
    private static bool _scrollbarDragging;
    private static float _scrollbarDragOffset;
    private static SpeakingBarLivePreview? _livePreview;
    private static bool _livePreviewUnavailable;
    private static bool _lastLivePreviewEnabled;
    private static float _livePreviewProgress;
    private static VoiceUiKit.LiveLevelMeter? _micMeter;
    private static TMPro.TextMeshProUGUI? _micStatus;
#if STARLIGHT
    private static TMPro.TextMeshProUGUI? _inputStatus;
    private static int _micListVersion;
#endif
    private static FirstRunAudioPreview? _microphoneTest;
    private readonly record struct ResetReview(VoiceRoster? HostLobby);
    private static ResetReview? _resetReview;
#if ANDROID
    private static bool _micTestButtonActive;
#else
    private static bool _microphoneTestDelayed;
#endif
    private static int _deferredShowFrame = -1;

    private static bool ShellAlive => _shell != null && _shell.Root != null;
    private static bool _shown;
    public static bool IsOpen => ShellAlive && _shown;

    public static void Toggle()
    {
        if (_shown) Hide();
        else Show();
    }

    public static void Show()
    {
        if (VoiceSettings.Instance == null) return;

        HostSettingsPanel.ForceClose();
        VoiceVolumeMenu.ForceClose();
        VoiceLobbyBrowserUi.ForceClose();

        VoiceUiKit.EnsureCanvas();
        VoiceUiKit.EnsureDriver();

#if ANDROID
        var size = VoiceUiKit.MobileBounds.SettingsSize();
        if (ShellAlive && (!Mathf.Approximately(_shell!.Width, size.Width) ||
                           !Mathf.Approximately(_shell.Height, size.Height)))
            Destroy();
        Array.Clear(CategoryScroll);
        VoiceUiKit.SwallowClick();
#endif
        bool rebuilt = false;
        if (!ShellAlive)
        {
            Destroy();
            Build();
            rebuilt = true;
        }

        _shell!.Root.SetActive(true);
        _shell.Group.alpha = 1f;
        _shell.Group.interactable = true;
        _shell.Group.blocksRaycasts = true;
        _scroll = 0f;
        _scrollTarget = 0f;
        _scrollVelocity = 0f;
        CancelScrollbarDrag();
        _shell.PaneRoot.anchoredPosition = Vector2.zero;
        _animT = 0f;
        _shown = true;
        VoiceChatPatches.ReleaseHeldTransmitInputs();

        bool speakingBarEnabled = VoiceHudFeatureVisibility.Resolve(
            VoiceSettings.Instance.DisableVoiceControlsHud.Value,
            VoiceSettings.Instance.DisableSpeakingBar.Value).SpeakingBarVisible;
        bool previewEnabled = speakingBarEnabled &&
                              VoiceSettings.Instance.SpeakingBarLivePreview.Value;
        _lastLivePreviewEnabled = previewEnabled;
        _livePreviewProgress = previewEnabled ? 1f : 0f;
        _livePreviewUnavailable = false;
#if !ANDROID
        if (speakingBarEnabled) EnsureLivePreview();
#endif
        ApplyPanelPresentation();
        UpdateLivePreview(0f);

        if (!rebuilt) RebuildRows(true);

        VoiceUiKit.RaiseAbove(_shell.RootRect);
    }

    internal static void ShowDeferred()
    {
        _deferredShowFrame = Time.frameCount + 1;
    }

    private static void Build()
    {
#if ANDROID
        var (width, height) = VoiceUiKit.MobileBounds.SettingsSize();
        _currentCategory = 0;
#else
        const float width = PanelW;
        const float height = PanelH;
#endif
        _shell = new VoiceUiKit.PanelShell("VC_SettingsPanel", "Perfect Comms", width, height,
            HeaderClose, personalSettings: true);
        _rail = new VoiceUiKit.CategoryRail();
        _rail.Build(_shell.RailRoot, _shell.RailWidth, Categories, categories: CategoryOrder);
        _rail.OnSelect = selectedIndex =>
        {
            _resetReview = null;
            if (SpeakingBarLivePreviewLifecyclePolicy.ShouldDisableForCategory(
                    CategoryOrder[selectedIndex]))
            {
                DisableLivePreview();
                ApplyPanelPresentation();
            }
            if (MicrophoneTestLifecyclePolicy.ShouldDisableForCategory(CategoryOrder[selectedIndex]))
                DisableMicrophoneTest();
            _expandedMixSettings = MixSettingsExpansion.None;
            _chatKeybindEditorExpanded = false;
            _rebuildRequested = false;
            _revealExpandedMix = false;
#if ANDROID
            CategoryScroll[_currentCategory] = _scroll;
            _currentCategory = selectedIndex;
            _scroll = _scrollTarget = CategoryScroll[selectedIndex];
            _scrollVelocity = 0f;
            RebuildRows(false);
#else
            RebuildRows(true);
#endif
        };
        BuildScrollbar();
        RebuildRows(true);
    }

    private static void BuildScrollbar()
    {
        if (_shell == null) return;

        _scrollbarRoot = VoiceUiKit.Rect("SettingsScrollbar", _shell.PaneClip);
        _scrollbarRoot.Anchor(new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0.5f, 0.5f));
        _scrollbarRoot.sizeDelta = new Vector2(18f, -16f);
        _scrollbarRoot.anchoredPosition = new Vector2(-9f, 0f);

        _scrollbarTrackImage = VoiceUiKit.Panel(
            "ScrollbarTrack",
            _scrollbarRoot,
            VoiceUiKit.ControlBg,
            rounded: true,
            soft: true);
        _scrollbarTrackImage.rectTransform.Anchor(
            new Vector2(0.5f, 0f),
            new Vector2(0.5f, 1f),
            new Vector2(0.5f, 0.5f));
        _scrollbarTrackImage.rectTransform.sizeDelta = new Vector2(4f, -4f);
        _scrollbarTrackImage.rectTransform.anchoredPosition = Vector2.zero;

        _scrollbarThumb = VoiceUiKit.Rect("ScrollbarThumbHit", _scrollbarRoot);
        _scrollbarThumb.Anchor(
            new Vector2(0.5f, 1f),
            new Vector2(0.5f, 1f),
            new Vector2(0.5f, 1f));
        _scrollbarThumb.sizeDelta = new Vector2(18f, ScrollbarMinThumbHeight);
        _scrollbarThumb.anchoredPosition = Vector2.zero;

        _scrollbarThumbImage = VoiceUiKit.Panel(
            "ScrollbarThumb",
            _scrollbarThumb,
            VoiceUiKit.TextMuted,
            rounded: true,
            soft: true);
        _scrollbarThumbImage.rectTransform.Anchor(
            new Vector2(0.5f, 0f),
            new Vector2(0.5f, 1f),
            new Vector2(0.5f, 0.5f));
        _scrollbarThumbImage.rectTransform.sizeDelta = new Vector2(7f, -2f);
        _scrollbarThumbImage.rectTransform.anchoredPosition = Vector2.zero;

        _scrollbarRoot.SetAsLastSibling();
        UpdateScrollbarVisual();
    }

    public static void Hide()
    {
        _resetReview = null;
#if ANDROID
        AndroidHudPlacement.Close();
        _shell?.CancelDrag();
#endif
        VoiceUiKit.RebindRow.CancelCapture();
        _expandedMixSettings = MixSettingsExpansion.None;
        _chatKeybindEditorExpanded = false;
        _rebuildRequested = false;
        _revealExpandedMix = false;
        CancelScrollbarDrag();
        _shown = false;
        _animT = 0f;
        _activeRow = null;
        DisableLivePreview();
        DisableMicrophoneTest();
        if (_shell != null && _shell.Root != null)
        {
            _shell.Group.alpha = 0f;
            _shell.Group.interactable = false;
            _shell.Group.blocksRaycasts = false;
            _shell.Root.SetActive(false);
        }
    }

    private static void HeaderClose()
    {
        VoiceUiKit.SwallowClick();
        if (_resetReview != null)
        {
            CancelReset();
            return;
        }
        Hide();
    }

    public static void ForceClose()
    {
        Hide();
    }

    private static void Destroy()
    {
        _resetReview = null;
#if ANDROID
        AndroidHudPlacement.Close();
#endif
#if STARLIGHT
        _inputStatus = null;
#endif
        _micMeter = null;
        _micStatus = null;
        VoiceUiKit.RebindRow.CancelCapture();
        CancelScrollbarDrag();
        _shown = false;
        DisableLivePreview();
        DisableMicrophoneTest();
        try { _microphoneTest?.Dispose(); } catch { }
        _microphoneTest = null;
        if (_livePreview != null)
        {
            _livePreview.Dispose();
            _livePreview = null;
        }
        if (_shell != null)
        {
            if (_shell.Root != null) Object.Destroy(_shell.Root);
            _shell = null;
        }
        _rail = null;
        _rows.Clear();
        _activeRow = null;
        _scroll = 0f;
        _scrollTarget = 0f;
        _scrollVelocity = 0f;
        _contentHeight = 0f;
        _visSignature = int.MinValue;
        _expandedMixSettings = MixSettingsExpansion.None;
        _chatKeybindEditorExpanded = false;
        _rebuildRequested = false;
        _revealExpandedMix = false;
        _scrollbarRoot = null;
        _scrollbarThumb = null;
        _scrollbarTrackImage = null;
        _scrollbarThumbImage = null;
        _livePreviewUnavailable = false;
        _livePreviewProgress = 0f;
        _lastLivePreviewEnabled = false;
#if !ANDROID
        _microphoneTestDelayed = false;
#endif
    }

    private static void DisableLivePreview()
    {
        var settings = VoiceSettings.Instance;
        if (settings?.SpeakingBarLivePreview.Value == true)
            settings.SpeakingBarLivePreview.Value = false;

        _lastLivePreviewEnabled = false;
        _livePreviewProgress = 0f;
        _livePreview?.Suspend();
    }

    private static void DisableMicrophoneTest()
    {
        try { _microphoneTest?.StopMicrophone(); }
        catch (Exception ex)
        {
            global::VoiceChatPlugin.VoiceChatPluginMain.Logger.LogWarning(
                "[PC-UI] Could not stop microphone test: " + ex.Message);
        }
    }

    private static void RebuildRows(bool resetScroll)
    {
        if (_shell == null) return;
        VoiceUiKit.RebindRow.CancelCapture();
        CancelScrollbarDrag();
#if WINDOWS
        _shell.RefreshShortcuts();
#endif
        _micStatus = null;
        _micMeter = null;
#if STARLIGHT
        _inputStatus = null;
#endif
        for (int i = _shell.PaneRoot.childCount - 1; i >= 0; i--)
        {
            var child = _shell.PaneRoot.GetChild(i).gameObject;
            child.SetActive(false);
            Object.Destroy(child);
        }
        _rows.Clear();
        _activeRow = null;

        var visible = CollectVisible(_rail!.Selected);
        float? revealBottom = null;

        var list = new VoiceUiKit.SettingsList(_shell);
        foreach (var e in visible)
        {
            var position = list.Add(e.Section, e.Height, e.Kind);
            var row = e.Build(list.Root, position.Width, -position.Top, position.Height);
            if (row != null)
            {
                row.PresentSetting(position, e.Kind, e.Summary);
                _rows.Add(row);
            }
            if (_revealExpandedMix
                && ((_expandedMixSettings == MixSettingsExpansion.AliveFocus
                        && e.Key == "AliveFocus.DeadPlayers")
                    || (_expandedMixSettings == MixSettingsExpansion.DeadFocus
                        && e.Key == "DeadFocus.DeadPlayers")))
                revealBottom = -list.Height;
        }
        _contentHeight = list.Height;
        _visSignature = Signature(visible);

        ApplyScroll(resetScroll);
        if (_revealExpandedMix && revealBottom.HasValue)
            RevealContentBottom(revealBottom.Value);
        _revealExpandedMix = false;

        if (visible.Count == 0)
        {
            var empty = VoiceUiKit.Text("Empty", _shell.PaneRoot, "No options", 26f,
                VoiceUiKit.TextMuted, TMPro.TextAlignmentOptions.Center);
            empty.rectTransform.Anchor(new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f));
            empty.rectTransform.sizeDelta = new Vector2(0f, 40f);
            empty.rectTransform.anchoredPosition = new Vector2(0f, -30f);
        }
    }

    private sealed class Entry
    {
        public string Key = "";
        public float Height;
        public string? Section;
        public SettingKind Kind;
        public string? Summary;
        public Func<bool> Visible = Always;
        public Func<RectTransform, float, float, float, VoiceUiKit.Row?> Build = null!;
    }

    private sealed class Options
    {
        internal readonly List<Entry> Rows = new();
        private string? _section;
        private float _height = RowHeight;
        internal SettingKind Kind;

        internal void Group(string? title, float height = RowHeight, SettingKind kind = SettingKind.Option)
        {
            _section = title;
            _height = height;
            Kind = kind;
        }

        internal void Add(Entry entry)
        {
            if (!entry.Visible()) return;
            entry.Section = _section;
            entry.Kind = Kind;
#if ANDROID
            if (entry.Kind == SettingKind.CompactChild) entry.Kind = SettingKind.Child;
#endif
            if (entry.Height == 0f)
                entry.Height = entry.Kind == SettingKind.CompactChild ? 59f : _height;
            Rows.Add(entry);
        }
    }

    private static readonly Func<bool> Always = () => true;

    private static List<Entry> CollectVisible(int cat)
    {
        var defs = new Options();
        var s = VoiceSettings.Instance!;
        if ((uint)cat >= (uint)CategoryOrder.Length)
            return defs.Rows;

#if WINDOWS
        defs.Group(null, kind: SettingKind.Banner);
        defs.Add(new Entry
        {
            Key = "Helper Blocked Banner",
            Height = HelperBlockedBannerRow.RowHeight,
            Visible = () => VoiceHelperBlockState.IsBlocked,
            Build = (pane, paneW, y, height) => new HelperBlockedBannerRow().Build(pane, paneW, y),
        });
#endif
        switch (CategoryOrder[cat])
        {
            case VoiceSettingsCategory.Audio: BuildAudio(defs, s); break;
            case VoiceSettingsCategory.Devices: BuildDevices(defs, s); break;
            case VoiceSettingsCategory.Keybinds: BuildKeybinds(defs, s); break;
            case VoiceSettingsCategory.Hud: BuildHud(defs, s); break;
            case VoiceSettingsCategory.Advanced: BuildAdvanced(defs, s); break;
        }
        return defs.Rows;
    }

    private static int Signature(List<Entry> entries)
    {
        int sig = entries.Count;
        for (int i = 0; i < entries.Count; i++)
            sig = sig * 31 + entries[i].Key.GetHashCode();
        sig = sig * 31 + VoiceChatLocalSettings.MicDeviceListVersion;
        sig = sig * 31 + VoiceChatLocalSettings.SpkDeviceListVersion;
        return sig;
    }

    private static void ApplyScroll(bool reset)
    {
        float maxScroll = MaxScroll();
        if (reset)
        {
            _scroll = 0f;
            _scrollTarget = 0f;
            _scrollVelocity = 0f;
        }
        else
        {
            _scroll = Mathf.Clamp(_scroll, 0f, maxScroll);
            _scrollTarget = Mathf.Clamp(_scrollTarget, 0f, maxScroll);
        }
        _shell!.PaneRoot.anchoredPosition = new Vector2(0f, _scroll);
        UpdateScrollbarVisual();
    }

    private static void RevealContentBottom(float contentBottom)
    {
        if (_shell == null) return;
        float maxScroll = MaxScroll();
        float requiredScroll = -ViewHeight() + 12f - contentBottom;
        _scrollTarget = Mathf.Clamp(Mathf.Max(_scrollTarget, requiredScroll), 0f, maxScroll);
        _scroll = Mathf.Clamp(_scroll, 0f, maxScroll);
        UpdateScrollbarVisual();
    }

    private static Func<float, string> Pct => v => $"{Mathf.RoundToInt(v * 100f)}%";
    private static Func<float, string> VolumePct => v => v <= 0.005f
        ? "None"
        : Pct(v);
    private static Func<float, string> Num2 => v => v.ToString("0.00", CultureInfo.InvariantCulture);

    private static void Slider(Options defs, string label, string summary,
        BepInEx.Configuration.ConfigEntry<float> entry, Func<float, string> fmt,
        Func<bool>? visible = null, string? key = null)
    {
        var range = GetRange(entry);
        defs.Add(new Entry
        {
            Key = key ?? label,
            Summary = summary,
            Visible = visible ?? Always,
            Build = (pane, paneW, y, height) => new VoiceUiKit.SliderRow(
                () => entry.Value, v => entry.Value = v, range.x, range.y, fmt)
                .Build(pane, label, paneW, y, height, SettingHelp(entry))
                .WithSliderReset((float)entry.DefaultValue)
        });
    }

    private static void Toggle(Options defs, string label, string summary,
        BepInEx.Configuration.ConfigEntry<bool> entry, Func<bool>? visible = null)
    {
        defs.Add(new Entry
        {
            Key = label,
            Summary = summary,
            Visible = visible ?? Always,
            Build = (pane, paneW, y, height) => new VoiceUiKit.ToggleRow(() => entry.Value, v => entry.Value = v)
                .Build(pane, label, paneW, y, height, SettingHelp(entry))
                .WithReset(entry)
        });
    }

    private static void Toggle(Options defs, string label, string summary,
        Func<bool> get, Action<bool> set, bool defaultValue, string help, Func<bool>? visible = null)
    {
        defs.Add(new Entry
        {
            Key = label,
            Summary = summary,
            Visible = visible ?? Always,
            Build = (pane, paneW, y, height) => new VoiceUiKit.ToggleRow(get, set)
                .Build(pane, label, paneW, y, height, help)
                .WithReset(() => get() != defaultValue, () => set(defaultValue))
        });
    }

    private static void EnumStep<TEnum>(Options defs, string label, string summary,
        BepInEx.Configuration.ConfigEntry<TEnum> entry, string[] labels, Func<bool>? visible = null)
        where TEnum : struct, Enum
    {
        defs.Add(new Entry
        {
            Key = label,
            Summary = summary,
            Visible = visible ?? Always,
            Build = (pane, paneW, y, height) => new VoiceUiKit.StepperRow(
                () => Convert.ToInt32(entry.Value),
                i => entry.Value = (TEnum)Enum.ToObject(typeof(TEnum), i),
                () => labels.Length,
                i => labels[Mathf.Clamp(i, 0, labels.Length - 1)])
                .Build(pane, label, paneW, y, height, SettingHelp(entry))
                .WithReset(entry)
        });
    }

    private static void BuildAudio(Options defs, VoiceChatLocalSettings s)
    {
        defs.Group("When you join");
        Toggle(defs, "Start muted", "Keep your mic off until you unmute.", s.StartMuted);
        Toggle(defs, "Start deafened", "Start with your mic and voice playback off.", s.StartDeafened);

        defs.Group("Microphone");
        defs.Add(new Entry
        {
            Key = "Mic Mode",
#if ANDROID
            Summary = AndroidVoiceUiPolicy.MicrophoneControlHelp,
#else
            Summary = "Speak freely or hold a key to talk.",
#endif
            Build = (pane, paneW, y, height) => new VoiceUiKit.MicModeRow(
                    () => s.MicMode.Value, value => s.MicMode.Value = value)
#if ANDROID
                .Build(pane, paneW, y, height, AndroidVoiceUiPolicy.MicrophoneControlHelp)
#else
                .Build(pane, paneW, y, height, SettingHelp(s.MicMode))
#endif
                .WithReset(s.MicMode)
        });
        Slider(defs, "Mic volume", "How loud you sound to other players.", s.MicVolume, Pct);
        Slider(defs, "Mic sensitivity", "Raise this to pick up quieter speech.", s.MicSensitivity, Num2);

        defs.Group("Playback", DenseHeight);
        Slider(defs, "Speaker volume", "How loud other players sound to you.", s.MasterVolume, Pct);
#if ANDROID
        Action(defs, "Player volumes", "Adjust each player separately.", "Open mixer", () =>
        {
            VoiceUiKit.SwallowClick();
            VoiceVolumeMenu.Show();
        }, "Adjust each player's volume for yourself. Tap reset to return to 100%.",
            () => VoiceMembership.MediaEnabled && VoiceChatRoom.Current != null);
#endif
        EnumStep(defs, "Meeting spatial audio", "Spread meeting voices across left and right.",
            s.MeetingSpatial, new[] { "Off", "Low", "Full" });
        Slider(defs, "Voice falloff softness", "How gently voices fade at the edge of earshot.",
            s.VoiceFalloffSoftness, Pct);

        defs.Group("Audio processing", DenseHeight);
        Toggle(defs, "Noise gate", "Cut room noise between phrases.", s.NoiseGateEnabled);
        Toggle(defs, "Noise suppression", "Reduce background noise as you speak.", s.NoiseSuppressionEnabled);
        defs.Kind = SettingKind.Child;
        Toggle(defs, "Stronger noise suppression", "Filter more noise at the cost of quieter speech.",
            s.StrongerNoiseSuppressionEnabled, () => s.NoiseSuppressionEnabled.Value);
        defs.Kind = SettingKind.Option;
        Toggle(defs, "Echo cancellation", "Reduce speaker audio picked up by your mic.", s.EchoCancellationEnabled);
#if ANDROID
        Toggle(defs, "Automatic mic gain", "Even out quiet and loud speech.", s.AutomaticMicGainEnabled);
#endif
#if WINDOWS
        if (SidecarVoiceHost.SupportsObsCompatibilityMode)
        {
            defs.Group("Recording and OBS");
            Toggle(defs, "OBS compatibility mode", "Add an audio window for OBS to capture.", s.ObsCompatibilityMode);
            Toggle(defs, "OBS recording integration", "Save other players' voices with the OBS plugin.",
                s.ObsRecordingIntegration);
            defs.Kind = SettingKind.Child;
            EnumStep(defs, "Separate voice files", "How to split audio in your next recording.",
                s.ObsRecordingMode, new[] { "Per player", "Alive / dead" }, () => s.ObsRecordingIntegration.Value);
            defs.Add(new Entry
            {
                Key = "OBS Recording Status",
                Height = VoiceUiKit.ObsRecordingStatusRow.RowHeight,
                Visible = () => s.ObsRecordingIntegration.Value,
                Build = (pane, paneW, y, height) => new VoiceUiKit.ObsRecordingStatusRow().Build(pane, paneW, y),
            });
            defs.Kind = SettingKind.Option;
            Action(defs, "OBS recording setup", "How to install the plugin and add a source.", "Open guide",
                () => Application.OpenURL("https://artriy.github.io/Perfect-Comms/obs#obs-recording-integration"),
                "Install the plugin once, then add a Perfect Comms audio source.");
        }
#endif
    }

#if !ANDROID || STARLIGHT
    private static void AddMicrophonePicker(Options defs, VoiceChatLocalSettings s)
    {
        defs.Add(new Entry
        {
            Key = "Microphone",
#if STARLIGHT
            Summary = "Default lets Android choose the mic.",
#else
            Summary = "Default follows your system input.",
#endif
            Height = DeviceRowH,
            Build = (pane, paneW, y, height) => new VoiceUiKit.StepperRow(
                () => (int)s.MicrophoneDeviceIndex.Value,
                i => SetMicrophoneDeviceIndex(s, i),
                () => VoiceChatLocalSettings.MicDeviceNames.Length,
                i => DeviceName(VoiceChatLocalSettings.MicDeviceNames, i),
                fullWidthValue: StackedDevices) { DevicePicker = true }
                .Build(pane, "Microphone", paneW, y, height,
#if STARLIGHT
                    "Try Built-in mic to use your phone while wearing a headset. If Android cannot use that mic, select Default to resume voice.")
#else
                    SettingHelp(s.MicrophoneDeviceIndex))
#endif
                .WithReset(s.MicrophoneDeviceIndex, device => SetMicrophoneDeviceIndex(s, (int)device))
        });
    }
#endif

    private static void BuildDevices(Options defs, VoiceChatLocalSettings s)
    {
#if STARLIGHT
        defs.Group("Input device");
        VoiceChatLocalSettings.MaybeRefreshDeviceLists();
        if (AndroidMicrophone.ShowInputPicker)
        {
            AddMicrophonePicker(defs, s);
            defs.Add(new Entry
            {
                Key = "Active microphone",
                Height = 48f,
                Build = (pane, paneW, y, height) =>
                {
                    _inputStatus = VoiceUiKit.Text("InputStatus", pane, AndroidMicrophone.InputStatus,
                        23f, VoiceUiKit.TextPrimary, TMPro.TextAlignmentOptions.Left);
                    _inputStatus.richText = false;
                    _inputStatus.overflowMode = TMPro.TextOverflowModes.Ellipsis;
                    var rect = _inputStatus.rectTransform;
                    rect.Anchor(new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f));
                    rect.sizeDelta = new Vector2(-44f, 48f);
                    rect.anchoredPosition = new Vector2(0f, y);
                    return null;
                }
            });
        }
#elif !ANDROID
        defs.Group("Input and output");
        VoiceChatLocalSettings.MaybeRefreshDeviceLists();
        AddMicrophonePicker(defs, s);

#if WINDOWS
        defs.Add(new Entry
        {
            Key = "Speaker",
            Summary = "Default follows your system output.",
            Height = DeviceRowH,
            Build = (pane, paneW, y, height) => new VoiceUiKit.StepperRow(
                () => (int)s.SpeakerDeviceIndex.Value,
                i => SetSpeakerDeviceIndex(s, i),
                () => VoiceChatLocalSettings.SpkDeviceNames.Length,
                i => DeviceName(VoiceChatLocalSettings.SpkDeviceNames, i)) { DevicePicker = true }
                .Build(pane, "Speaker", paneW, y, height,
                    SettingHelp(s.SpeakerDeviceIndex))
                .WithReset(s.SpeakerDeviceIndex, device => SetSpeakerDeviceIndex(s, (int)device))
        });
#endif

#endif
#if ANDROID
        _micTestButtonActive = _microphoneTest?.IsMicrophoneTestActive == true;
#endif
        defs.Group(null, kind: SettingKind.ActionHeading);
        defs.Add(new Entry
        {
            Key = "Microphone test",
#if ANDROID
            Summary = "Record for 3 seconds, then hear one replay.",
#else
            Summary = "Listen to your mic. Use headphones to avoid feedback.",
#endif
            Build = (pane, paneW, y, height) => new VoiceUiKit.ActionRow(ToggleMicrophoneTest)
                .Build(
                    pane,
                    "Microphone test",
#if ANDROID
                    _micTestButtonActive ? "Stop test" : "Start test",
#else
                    _microphoneTest?.IsMicrophoneTestStarting == true
                        ? "Cancel start"
                        : _microphoneTest?.IsMicrophoneTestActive == true ? "Stop test" : "Start test",
#endif
                    paneW + VoiceUiKit.Row.EdgePad * 2f,
                    y,
                    height,
#if ANDROID
                    "Allow microphone access when asked. Speak for 3 seconds. Recording stops before playback starts. Start another test to try again.")
#else
                    "Plays the selected microphone through the selected speaker so you can check how it sounds. Headphones are recommended to prevent feedback.")
#endif
        });
        defs.Group("");
        defs.Add(new Entry
        {
            Key = "Mic level",
            Height = 120f,
            Build = (pane, paneW, y, height) =>
            {
#if STARLIGHT
                _micListVersion = VoiceChatLocalSettings.MicDeviceListVersion;
#endif
                var label = VoiceUiKit.Text("MicLevelTitle", pane, "Input level", 25f, VoiceUiKit.TextPrimary,
                    TMPro.TextAlignmentOptions.Left, TMPro.FontStyles.Bold).rectTransform;
                label.Anchor(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f));
                label.sizeDelta = new Vector2(160f, 64f);
                label.anchoredPosition = new Vector2(22f, y - 8f);
                _micStatus = VoiceUiKit.Text("MicStatus", pane, "", 21f, VoiceUiKit.TextMuted,
                    TMPro.TextAlignmentOptions.Right);
                _micStatus.richText = false;
                _micStatus.enableWordWrapping = true;
                _micStatus.overflowMode = TMPro.TextOverflowModes.Ellipsis;
                var status = _micStatus.rectTransform;
                status.Anchor(new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f));
                status.sizeDelta = new Vector2(paneW - 220f, 64f);
                status.anchoredPosition = new Vector2(-22f, y - 8f);
                _micMeter = new VoiceUiKit.LiveLevelMeter(pane, "MicLevel", paneW - 44f, 16f);
                _micMeter.Root.Anchor(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f));
                _micMeter.Root.anchoredPosition = new Vector2(22f, y - 78f);
                return null;
            }
        });
#if !ANDROID
        Toggle(
            defs,
            "Delayed playback",
            "Hear your voice one second later.",
            () => _microphoneTestDelayed,
            SetMicrophoneTestDelayed,
            false,
            "Adds a one-second delay, making it easier to speak first and then listen to the captured result.");
#endif
    }

#if !ANDROID || STARLIGHT
    private static void SetMicrophoneDeviceIndex(VoiceChatLocalSettings settings, int index)
    {
#if STARLIGHT
        if (!FirstRunSetupDraft.CanSelectDeviceIndex(index, VoiceChatLocalSettings.MicDevices)) return;
        DisableMicrophoneTest();
        settings.MicrophoneDeviceIndex.Value = (MicDeviceEnum)index;
        _rebuildRequested = true;
#else
        bool restart = _microphoneTest?.IsMicrophoneTestActive == true;
        if (restart) DisableMicrophoneTest();
        settings.MicrophoneDeviceIndex.Value = (MicDeviceEnum)index;
        if (restart) StartMicrophoneTest();
#endif
    }
#endif

#if WINDOWS
    private static void SetSpeakerDeviceIndex(VoiceChatLocalSettings settings, int index)
    {
        bool restart = _microphoneTest?.IsMicrophoneTestActive == true;
        if (restart) DisableMicrophoneTest();
        settings.SpeakerDeviceIndex.Value = (SpkDeviceEnum)index;
        if (restart) StartMicrophoneTest();
    }
#endif

    private static void ToggleMicrophoneTest()
    {
        if (_microphoneTest?.IsMicrophoneTestActive == true)
            DisableMicrophoneTest();
        else
            StartMicrophoneTest();
        _rebuildRequested = true;
    }

    private static void StartMicrophoneTest()
    {
        var settings = VoiceSettings.Instance;
        if (settings == null) return;
        _microphoneTest ??= new FirstRunAudioPreview();
        var draft = FirstRunSetupDraft.CaptureExisting(settings);
        _microphoneTest.StartMicrophone(
            draft,
            monitorPlayback: true,
#if ANDROID
            delayedPlayback: false);
#else
            delayedPlayback: _microphoneTestDelayed);
#endif
        if (!_microphoneTest.IsMicrophoneTestActive)
            VoiceChatHudState.ShowToastThreadSafe(_microphoneTest.MicrophoneStatus);
    }

#if !ANDROID
    private static void SetMicrophoneTestDelayed(bool delayed)
    {
        if (_microphoneTestDelayed == delayed) return;
        bool restart = _microphoneTest?.IsMicrophoneTestActive == true;
        if (restart) DisableMicrophoneTest();
        _microphoneTestDelayed = delayed;
        if (restart) StartMicrophoneTest();
    }
#endif

#if !ANDROID || STARLIGHT
    private static string DeviceName(string[] names, int i)
    {
        if (names.Length == 0) return "No devices found";
        return names[Mathf.Clamp(i, 0, names.Length - 1)];
    }
#endif

    private static void Rebind(
        Options defs,
        VoiceKeybind bind,
        string summary,
        Action? configure = null,
        Func<bool>? configureActive = null)
    {
        defs.Add(new Entry
        {
            Key = bind.DisplayName,
            Summary = summary,
            Build = (pane, paneW, y, height) => new VoiceUiKit.RebindRow(
                () => bind.CurrentKey,
                (key, modifier, match) =>
                {
                    bind.SetBinding(key, modifier, match);
#if WINDOWS
                    _shell!.RefreshShortcuts();
#endif
                },
                () =>
                {
                    bind.Clear();
#if WINDOWS
                    _shell!.RefreshShortcuts();
#endif
                },
                () => bind.Modifier,
                () => bind.ModifierMatch,
                configure,
                configureActive,
                () => bind.AllowWhileChatOpen,
                value => bind.SetAllowWhileChatOpen(value),
                _chatKeybindEditorExpanded)
                .Build(pane, bind.DisplayName, paneW, y, height, bind.HelpText)
                .WithReset(() => bind.IsModified, () =>
                {
                    bind.RestoreDefault();
#if WINDOWS
                    _shell!.RefreshShortcuts();
#endif
                    _rebuildRequested = true;
                })
        });
    }

    private static void Action(
        Options defs,
        string label,
        string summary,
        string buttonText,
        System.Action onClick,
        string help,
        Func<bool>? visible = null)
    {
        defs.Add(new Entry
        {
            Key = label,
            Summary = summary,
            Visible = visible ?? Always,
            Build = (pane, paneW, y, height) => new VoiceUiKit.ActionRow(onClick)
                .Build(pane, label, buttonText, paneW, y, height, help)
        });
    }

    private static void SpeakingBarNamePositionStep(
        Options defs,
        VoiceChatLocalSettings settings,
        Func<bool>? visible = null)
    {
        // Auto was appended to the persisted enum to preserve the legacy 0-3 values,
        // but it belongs first in the user-facing stepper because it is the v4 default.
        var order = new[]
        {
            SpeakingBarNamePosition.Auto,
            SpeakingBarNamePosition.Bottom,
            SpeakingBarNamePosition.Top,
            SpeakingBarNamePosition.Left,
            SpeakingBarNamePosition.Right,
        };
        var labels = new[] { "Auto", "Bottom", "Top", "Left", "Right" };

        defs.Add(new Entry
        {
            Key = "Name position",
            Summary = "Where names appear beside speaking bar icons.",
            Visible = visible ?? Always,
            Build = (pane, paneW, y, height) => new VoiceUiKit.StepperRow(
                () => Array.IndexOf(order, settings.SpeakingBarNamePosition.Value) switch
                {
                    < 0 => 0,
                    var index => index,
                },
                i => settings.SpeakingBarNamePosition.Value = order[Mathf.Clamp(i, 0, order.Length - 1)],
                () => order.Length,
                i => labels[Mathf.Clamp(i, 0, labels.Length - 1)])
                .Build(pane, "Name position", paneW, y, height,
                    SettingHelp(settings.SpeakingBarNamePosition))
                .WithReset(settings.SpeakingBarNamePosition)
        });
    }

    private static void ToggleMixSettings(MixSettingsExpansion expansion)
    {
        bool opening = _expandedMixSettings != expansion;
        _expandedMixSettings = opening
            ? expansion
            : MixSettingsExpansion.None;
        _revealExpandedMix = opening;
        _rebuildRequested = true;
    }

    private static void ToggleChatKeybindEditor()
    {
        _chatKeybindEditorExpanded = !_chatKeybindEditorExpanded;
        _rebuildRequested = true;
    }

    private static void BuildKeybinds(Options defs, VoiceChatLocalSettings s)
    {
        defs.Group("Chat behavior");
        if (s.AllowKeybindsWhileChatOpen.Value)
            _chatKeybindEditorExpanded = false;
        Toggle(
            defs,
            "Allow all shortcuts in chat",
            "Typing a message can also trigger shortcuts.",
            () => s.AllowKeybindsWhileChatOpen.Value,
            value =>
            {
                s.AllowKeybindsWhileChatOpen.Value = value;
                if (value) _chatKeybindEditorExpanded = false;
                _rebuildRequested = true;
            },
            (bool)s.AllowKeybindsWhileChatOpen.DefaultValue,
            SettingHelp(s.AllowKeybindsWhileChatOpen));
        Action(
            defs,
            "Chat shortcuts",
            "Choose which shortcuts work while typing.",
            _chatKeybindEditorExpanded ? "Done" : "Choose shortcuts",
            ToggleChatKeybindEditor,
            "Choose the individual bindings that may work while the Among Us chat is open. Tasks/minigames, the Friends List, and modals still block them.",
            () => !s.AllowKeybindsWhileChatOpen.Value);

        defs.Group("Menus");
        Rebind(defs, VoiceChatKeybinds.OpenVoiceMenu, "Open or close your voice settings.");
        Rebind(defs, VoiceChatKeybinds.OpenHostVoiceSettings, "Edit lobby voice rules as host.");
        Rebind(defs, VoiceChatKeybinds.VolumeMenu, "Adjust how loud each player sounds to you.");

        defs.Group("Voice controls");
        Rebind(defs, VoiceChatKeybinds.ToggleMute, "Turn your microphone on or off.");
        Rebind(defs, VoiceChatKeybinds.PushToTalk, "Hold to speak in Push to Talk mode.");
        Rebind(defs, VoiceChatKeybinds.ToggleSpeaker, "Pause or resume voice playback and your mic.");
        Rebind(defs, VoiceChatKeybinds.PushToMute, "Mute until you release the key.");
        Rebind(defs, VoiceChatKeybinds.ToggleMicMode, "Switch between automatic and manual speech.");
        Rebind(defs, VoiceChatKeybinds.LocalVoiceRefresh, "Reconnect your voice chat once every 10 seconds.");

        defs.Group("Radio");
        Rebind(defs, VoiceChatKeybinds.TeamRadio, "Speak on your private channel when allowed.");
        Rebind(defs, VoiceChatKeybinds.CycleTeamRadioChannel, "Switch to the next available channel.");

        defs.Group("Volume mixing");
        Rebind(defs, VoiceChatKeybinds.AliveLouderDeadQuieter, "Hold to use your living player mix.",
            () => ToggleMixSettings(MixSettingsExpansion.AliveFocus),
            () => _expandedMixSettings == MixSettingsExpansion.AliveFocus);
        if (_expandedMixSettings == MixSettingsExpansion.AliveFocus)
        {
            defs.Kind = SettingKind.Child;
            Slider(defs, "Alive players", "Living voices while you hold this key.",
                s.AliveFocusAliveVolume, VolumePct, key: "AliveFocus.AlivePlayers");
            Slider(defs, "Dead players", "Ghost voices while you hold this key.",
                s.AliveFocusDeadVolume, VolumePct, key: "AliveFocus.DeadPlayers");
        }
        defs.Kind = SettingKind.Option;
        Rebind(defs, VoiceChatKeybinds.AliveQuieterDeadLouder, "Hold to use your ghost mix.",
            () => ToggleMixSettings(MixSettingsExpansion.DeadFocus),
            () => _expandedMixSettings == MixSettingsExpansion.DeadFocus);
        if (_expandedMixSettings == MixSettingsExpansion.DeadFocus)
        {
            defs.Kind = SettingKind.Child;
            Slider(defs, "Alive players", "Living voices while you hold this key.",
                s.DeadFocusAliveVolume, VolumePct, key: "DeadFocus.AlivePlayers");
            Slider(defs, "Dead players", "Ghost voices while you hold this key.",
                s.DeadFocusDeadVolume, VolumePct, key: "DeadFocus.DeadPlayers");
        }
    }

    private static void BuildHud(Options defs, VoiceChatLocalSettings s)
    {
        Func<VoiceHudFeatureVisibility> visibility = () => VoiceHudFeatureVisibility.Resolve(
            s.DisableVoiceControlsHud.Value,
            s.DisableSpeakingBar.Value);
        Func<bool> showVoiceControls = () => visibility().VoiceControlsHudVisible;
        Func<bool> showSpeakingBar = () => visibility().SpeakingBarVisible;

        defs.Group("", kind: SettingKind.Parent);
        Toggle(
            defs,
            "Voice controls",
#if ANDROID
            "Keep the buttons on for Push to Talk and Team Radio.",
#else
            "Show the mic and speaker buttons in game.",
#endif
            showVoiceControls,
            value =>
            {
                s.DisableVoiceControlsHud.Value = !value;
                _rebuildRequested = true;
            },
            !(bool)s.DisableVoiceControlsHud.DefaultValue,
#if ANDROID
            "Show the mic, speaker and radio buttons. Keep them visible to use Push to Talk or Team Radio on the touchscreen.");
#else
            "Show the microphone and speaker buttons. Keyboard shortcuts still work when the buttons are hidden.");
#endif
        defs.Group("", DenseHeight, SettingKind.Child);
        Toggle(defs, "Compact mode",
#if ANDROID
            "Tap the icon to expand it. Drag to move it.",
#else
            "Click the icon to expand it. Drag to move it.",
#endif
            () => s.CompactMode.Value,
            value =>
            {
                s.CompactMode.Value = value;
                _rebuildRequested = true;
            },
            (bool)s.CompactMode.DefaultValue,
#if ANDROID
            "Tap the icon to expand the voice controls. Drag it to move them. Push to Talk and Team Radio stay available in compact mode.",
#else
            "Click the icon to expand the voice controls. Drag it to move them. Keyboard shortcuts still work in compact mode.",
#endif
            showVoiceControls);
        defs.Kind = SettingKind.CompactChild;
#if ANDROID
        defs.Add(new Entry
        {
            Key = "Button position",
            Summary = "Drag the buttons to a new spot.",
            Visible = showVoiceControls,
            Build = (pane, paneW, y, height) => new VoiceUiKit.ActionRow(AndroidHudPlacement.Open)
                .Build(pane, "Button position", "Move controls", paneW, y, height,
                    "Drag the buttons or tap a new position in the preview. Save to apply it.")
                .WithReset(() => s.ButtonPositionX.Value != VoiceHudLayout.DefaultX ||
                                 s.ButtonPositionY.Value != VoiceHudLayout.DefaultY,
                    () => s.SaveButtonPosition(new VoiceHudPoint(VoiceHudLayout.DefaultX, VoiceHudLayout.DefaultY)))
        });
#else
        Slider(defs, "Button position X", "Move the buttons from left to right.",
            s.ButtonPositionX, Pct, showVoiceControls);
        Slider(defs, "Button position Y", "Move the buttons from bottom to top.",
            s.ButtonPositionY, Pct, showVoiceControls);
#endif
        Slider(defs, "Button opacity", "Adjust how transparent the voice buttons are.",
            s.ButtonOpacity, Pct, showVoiceControls);
        Slider(defs, "Button scale", "Resize the voice buttons.", s.OverlayScale, Num2, showVoiceControls);
        EnumStep(defs, "Controls layout", "Arrange the buttons in a row or column.",
            s.VoiceControlsLayout, new[] { "Vertical", "Horizontal" },
#if ANDROID
            showVoiceControls);
#else
            () => showVoiceControls() && !s.CompactMode.Value);
#endif
        Toggle(defs, "Mute and deafen reminder", "Show when your mic or playback is off.",
            s.ShowMuteDeafenStatusAlerts, showVoiceControls);
        Toggle(defs, "Connection status", "Show voice connection progress and retries.",
            s.ShowVoiceConnectionStatus, showVoiceControls);

        defs.Group("", kind: SettingKind.Parent);
        Toggle(
            defs,
            "Speaking bar",
            "Show the names and icons of players who talk.",
            showSpeakingBar,
            value =>
            {
                s.DisableSpeakingBar.Value = !value;
                _rebuildRequested = true;
            },
            !(bool)s.DisableSpeakingBar.DefaultValue,
            "Show speaking players in a bar on your screen. Turning it off hides the bar and its layout settings.");
        defs.Kind = SettingKind.CompactChild;
        Toggle(defs, "Show all players", "Keep everyone on the bar, even when silent.",
            s.SpeakingBarFixedAllPlayers, showSpeakingBar);
        Toggle(defs, "Live preview", "See the bar with 15 sample players as you edit.",
            s.SpeakingBarLivePreview, showSpeakingBar);
        Toggle(defs, "Manual layout", "Place the bar yourself instead of using a preset.",
            s.SpeakingBarManualLayout, showSpeakingBar);
        EnumStep(defs, "Speaking bar position", "Where the bar sits when manual layout is off.",
            s.SpeakingBarPosition, new[]
            {
                "Top left", "Top middle", "Top right", "Bottom left", "Bottom middle", "Bottom right",
                "Middle left", "Middle right"
            }, () => showSpeakingBar() && !s.SpeakingBarManualLayout.Value);
        EnumStep(defs, "Side layout", "Keep one column or wrap into more.",
            s.SpeakingBarSideLayout, new[] { "Single lane", "Wrapped" },
            () => showSpeakingBar() &&
                  !s.SpeakingBarManualLayout.Value &&
                  SpeakingBarLayoutPolicy.IsSidePreset(s.SpeakingBarPosition.Value));
        EnumStep(defs, "Speaking bar layout", "Arrange players in a row or column.",
            s.SpeakingBarLayout, new[] { "Vertical", "Horizontal" },
            () => showSpeakingBar() && s.SpeakingBarManualLayout.Value);
        EnumStep(defs, "Avatar facing", "Which way players face on the bar.",
            s.SpeakingBarAvatarFacing, new[] { "Right", "Left" },
            () => showSpeakingBar() && s.SpeakingBarManualLayout.Value);
        Slider(defs, "Speaking bar X", "Move the bar from left to right.", s.SpeakingBarX, Pct,
            () => showSpeakingBar() && s.SpeakingBarManualLayout.Value);
        Slider(defs, "Speaking bar Y", "Move the bar from bottom to top.", s.SpeakingBarY, Pct,
            () => showSpeakingBar() && s.SpeakingBarManualLayout.Value);
        SpeakingBarNamePositionStep(defs, s, showSpeakingBar);
        Slider(defs, "Speaking bar scale", "Resize names and icons together.",
            s.SpeakingBarScale, Pct, showSpeakingBar);
        Toggle(defs, "Speaking bar backdrop", "Add a dark background behind the bar.",
            s.SpeakingBarBackdrop, showSpeakingBar);

        defs.Group("Meetings");
        Toggle(defs, "Meeting glow", "Highlight the meeting cards of players who talk.",
            s.MeetingSpeakingOverlay);
    }

    private static void BuildAdvanced(Options defs, VoiceChatLocalSettings s)
    {
        if (_resetReview is { } review)
        {
            defs.Group(review.HostLobby == null ? "Reset personal settings" : "Reset host settings");
            Action(defs, review.HostLobby == null ? "Keep my settings" : "Keep host settings",
                "Return without changes.", "Cancel", CancelReset, "Keep current settings and return to Advanced.");
            if (review.HostLobby != null)
                Action(defs, "Reset host settings?", "Turns off public listing and requires the mod when allowed.",
                    "Confirm reset", () => ConfirmReset(review, s),
                    "Resets all lobby voice rules and mod options, including hidden ones. The mod stays optional if players are joining or don't have it. Personal settings are kept.");
            else
                Action(defs, "Reset personal settings?", "This cannot be undone. Push to talk resets to muted open mic.",
                    "Confirm reset", () => ConfirmReset(review, s),
                    "Resets audio, devices, shortcuts, HUD and advanced preferences. Removes the API token. Keeps lobby rules, OBS recording and player volumes.");
            return;
        }
        defs.Group("Setup");
#if ANDROID
        EnumStep(defs, "Menu size", "Resize voice menus without moving the HUD.",
            s.MenuSize, new[] { "Compact", "Standard", "Large" });
#endif
        Action(defs, "First-time setup", "Review your audio, controls and HUD.", "Run setup again", ShowFirstRunSetup,
            "Reopens the guided audio, controls, and HUD setup. Your current settings are kept unless you finish with changes.");

        Toggle(defs, "Host official voice lobbies", "Experimental. Guests need the same mod version, not this setting.",
            s.OfficialVoiceLobbies, () => !VoiceJoinGuard.ReactorPresent);
        var api = s.StatusApi;
        defs.Group("External Voice API");
        Toggle(defs, "Enable External Voice API", "Let local apps read player names and voice status.", api.Enabled);
        if (api.Enabled.Value)
        {
            defs.Kind = SettingKind.Child;
            if (api.Running)
            {
                Action(defs, $"Connected apps: {api.ClientCount}", api.Address, "Copy token",
                    () => CopyVoiceAccess(api, false), "Give this token only to trusted local apps. It grants read-only access to voice status.");
                Action(defs, "OBS browser source", "Private URL includes your token.", "Copy URL",
                    () => CopyVoiceAccess(api, true), "Paste the URL into a Browser Source on this device. Keep it out of screenshots and shared scenes.");
                Action(defs, "Replace access token", "Disconnect apps and invalidate the old URL.", "Replace token",
                    () =>
                    {
                        api.ReplaceToken();
                        VoiceChatHudState.ShowToastThreadSafe("Token replaced. Copy new credentials for your apps.");
                    }, "All connected apps will need the new token. Copy the new URL into OBS.");
            }
            else
                Action(defs, "Voice API unavailable", $"Could not start {api.Address}", "Retry", api.Configure,
                    "Check whether another app or game instance is using the port, then retry.");
            defs.Kind = SettingKind.Option;
        }
        Toggle(defs, "Share my mute/deafen status", "Send both flags to voice players, even out of range.", api.Share);

        defs.Group("Troubleshooting");
        Toggle(defs, "Show 15 sample players", "Test the in-game speaking bar until you restart.",
            s.ShowFake15Players, () => !s.DisableSpeakingBar.Value);
        Toggle(defs, "Diagnostics", "Log voice and mic levels for troubleshooting.",
            () => s.DebugVoiceStats.Value || s.MicCalibrationDiagnostics.Value,
            v => s.ApplyDiagnosticsToggle(v),
            false,
            "Writes detailed voice logs and microphone calibration data for troubleshooting. Leave this off unless you are diagnosing an issue.");

        defs.Group("Reset");
        Action(defs, "Reset personal settings", "Restore defaults for audio, devices, shortcuts and HUD.",
            "Review reset", () => ReviewReset(null),
            "Removes the API token. Lobby rules, OBS recording and player volumes are kept.");
        if (VoiceMembership.HostedLobby is { } lobby)
            Action(defs, "Reset host settings", "Restore lobby voice rules and mod options for everyone.",
                "Review reset", () => ReviewReset(lobby),
                "Review before resetting all Host voice settings. Your personal settings and player volumes are kept.");
    }

    private static void CopyVoiceAccess(VoiceStatusApi api, bool overlay)
    {
        if (!api.Running) return;
        try
        {
            GUIUtility.systemCopyBuffer = overlay ? api.OverlayUrl : api.Token.Value;
            VoiceChatHudState.ShowToastThreadSafe(overlay ? "Private OBS URL copied" : "Voice API token copied");
        }
        catch (Exception)
        {
            VoiceChatHudState.ShowToastThreadSafe("Could not copy to the clipboard");
        }
    }

    private static void ReviewReset(VoiceRoster? hostLobby)
    {
        _resetReview = new ResetReview(hostLobby);
        _scroll = _scrollTarget = 0f;
        _rebuildRequested = true;
        VoiceUiKit.SwallowClick();
    }

    private static void CancelReset()
    {
        _resetReview = null;
        _rebuildRequested = true;
        VoiceUiKit.SwallowClick();
    }

    private static void ConfirmReset(ResetReview review, VoiceChatLocalSettings settings)
    {
        if (_resetReview != review) return;
        CancelReset();
        if (review.HostLobby is { } lobby)
        {
            if (lobby != VoiceMembership.HostedLobby) return;
            bool required = VoiceMembership.RequirePerfectComms || VoiceMembership.TrySetRequired(true);
            bool saved = VoiceChatGameOptions.Instance.ResetHostSettings();
            VoiceChatHudState.ShowToastThreadSafe(!saved ? "Host settings reset but could not be saved."
                : required ? "Host settings reset"
                : $"Rules reset. Mod still optional: {VoiceMembership.RequirementHint}");
            return;
        }

        DisableMicrophoneTest();
        DisableLivePreview();
#if !ANDROID
        _microphoneTestDelayed = false;
#endif
        settings.ResetPersonalSettings();
        VoiceChatHudState.ShowToastThreadSafe("Personal settings reset");
    }

    private static void ShowFirstRunSetup()
    {
        Hide();
        VoiceUiKit.SwallowClick();
        VoiceFirstRunSetup.ShowManual();
    }

    private static Vector2 GetRange(BepInEx.Configuration.ConfigEntryBase entry)
    {
        var desc = entry.Description;
        if (desc?.AcceptableValues is BepInEx.Configuration.AcceptableValueRange<float> r)
            return new Vector2((float)r.MinValue, (float)r.MaxValue);
        return new Vector2(0f, 1f);
    }

    private static string SettingHelp(BepInEx.Configuration.ConfigEntryBase entry)
        => entry.Description?.Description ?? string.Empty;

    public static void Tick()
    {
        if (_deferredShowFrame >= 0 && Time.frameCount >= _deferredShowFrame)
        {
            _deferredShowFrame = -1;
            Show();
        }
        if (_shell == null) return;
        if (_shell.Root == null) { Destroy(); return; }
        if (!_shown) return;

        if (_resetReview?.HostLobby is { } lobby && lobby != VoiceMembership.HostedLobby)
        {
            CancelReset();
            VoiceChatHudState.ShowToastThreadSafe("Reset canceled: no longer hosting this lobby.");
        }

#if ANDROID
        if (AndroidHudPlacement.IsOpen)
        {
            AndroidHudPlacement.Tick();
            return;
        }
#endif
        if (!VoiceUiKit.RebindRow.IsCapturing && Input.GetKeyDown(KeyCode.Escape))
        {
            HeaderClose();
            return;
        }

        float dt = Mathf.Max(0f, Time.unscaledDeltaTime);
#if STARLIGHT
        if (_micMeter != null)
        {
            VoiceChatLocalSettings.MaybeRefreshDeviceLists();
            if (_micListVersion != VoiceChatLocalSettings.MicDeviceListVersion ||
                (_inputStatus != null) != AndroidMicrophone.ShowInputPicker)
            {
                DisableMicrophoneTest();
                RebuildRows(false);
            }
            if (_inputStatus != null)
            {
                string input = AndroidMicrophone.InputStatus;
                if (_inputStatus.text != input) _inputStatus.text = input;
            }
        }
#endif
        _microphoneTest?.Tick();
        if (_microphoneTest?.ConsumeUiRefresh() == true)
        {
            _rebuildRequested = true;
            if (!_microphoneTest.IsMicrophoneTestActive &&
                !string.Equals(
                    _microphoneTest.MicrophoneStatus,
                    "Mic check is off",
                    StringComparison.Ordinal))
                VoiceChatHudState.ShowToastThreadSafe(_microphoneTest.MicrophoneStatus);
        }
        if (_micMeter != null && _micStatus != null)
        {
#if ANDROID
            if (_micTestButtonActive != (_microphoneTest?.IsMicrophoneTestActive == true))
                _rebuildRequested = true;
#endif
            string status = _microphoneTest?.MicrophoneStatus ?? "Mic check is off";
            if (_micStatus.text != status)
            {
                _micStatus.text = status;
#if ANDROID
                _micStatus.color = status == MicrophonePermission.DeniedMessage ? VoiceUiKit.Danger : VoiceUiKit.TextMuted;
#endif
            }
            _micMeter.SetLevel(_microphoneTest?.LiveLevel ?? 0f, _microphoneTest?.IsListening == true);
            _micMeter.Tick(dt, _microphoneTest?.IsMicrophoneTestActive == true);
        }
        UpdateLivePreview(dt);
        if (_animT < 1f)
            _animT = Mathf.Min(1f, _animT + dt / 0.22f);
        ApplyPanelPresentation();

        if (VoiceUiKit.RebindRow.IsCapturing && VoiceUiKit.PointerDown &&
            (!VoiceUiKit.Contains(_shell.PaneClip) ||
             (_scrollbarRoot != null && _scrollbarRoot.gameObject.activeSelf && VoiceUiKit.Contains(_scrollbarRoot))))
            VoiceUiKit.RebindRow.CancelCaptureForExternalPointer();
        _shell.TickHeader();
        if (_shell == null || !_shown) return;
        _rail!.Tick();
        bool scrollbarOwnsPointer = HandleScrollInput();
        UpdateSmoothScroll(dt);
        HandleInput(scrollbarOwnsPointer);
#if ANDROID
        if (!_shown || AndroidHudPlacement.IsOpen) return;
#endif
        for (int i = 0; i < _rows.Count; i++) _rows[i].Tick(dt);

        if (_rebuildRequested)
        {
            _rebuildRequested = false;
            RebuildRows(false);
            return;
        }

        if (Time.frameCount % 20 == 0 ||
            (VoiceUiKit.PointerDown && CategoryOrder[_rail.Selected] == VoiceSettingsCategory.Hud))
            RefreshVisibilityIfChanged();
    }

    private static void RefreshVisibilityIfChanged()
    {
        if (_rail == null) return;
        var visible = CollectVisible(_rail.Selected);
        if (Signature(visible) == _visSignature) return;
        RebuildRows(false);
    }

    private static void EnsureLivePreview()
    {
        if (_livePreview != null || _livePreviewUnavailable || _shell == null) return;
        try
        {
#if ANDROID
            _livePreview = new SpeakingBarLivePreview(_shell.RootRect,
                _shell.Width * 0.5f + SpeakingBarLivePreviewWorkspacePolicy.Gap +
                SpeakingBarLivePreviewWorkspacePolicy.PreviewWidth * 0.5f);
#else
            _livePreview = new SpeakingBarLivePreview(_shell.RootRect);
#endif
        }
        catch (Exception ex)
        {
            // A constructor that fails midway cannot return an instance for Dispose(). Roll
            // back any partially-created card directly from the shell hierarchy.
            for (int i = _shell.RootRect.childCount - 1; i >= 0; i--)
            {
                var child = _shell.RootRect.GetChild(i);
                if (child.name == "VC_SpeakingBarLivePreview")
                {
                    child.gameObject.SetActive(false);
                    Object.Destroy(child.gameObject);
                }
            }
            _livePreviewUnavailable = true;
            global::VoiceChatPlugin.VoiceChatPluginMain.Logger.LogWarning(
                "[PC-UI] Could not build speaking-bar live preview: " + ex.Message);
        }
    }

    private static void UpdateLivePreview(float unscaledDeltaTime)
    {
        var settings = VoiceSettings.Instance;
        if (settings == null) return;

        bool speakingBarEnabled = VoiceHudFeatureVisibility.Resolve(
            settings.DisableVoiceControlsHud.Value,
            settings.DisableSpeakingBar.Value).SpeakingBarVisible;
        bool enabled = speakingBarEnabled && settings.SpeakingBarLivePreview.Value;
        if (enabled != _lastLivePreviewEnabled && _livePreviewUnavailable)
            _livePreviewUnavailable = false;
        _lastLivePreviewEnabled = enabled;
        _livePreviewProgress = speakingBarEnabled
            ? SpeakingBarLivePreviewTransitionPolicy.Advance(
                _livePreviewProgress,
                enabled,
                unscaledDeltaTime)
            : 0f;

        bool shouldRender = speakingBarEnabled && _shown &&
                            (enabled || _livePreviewProgress > 0.001f);
#if ANDROID
        if (shouldRender) EnsureLivePreview();
        else if (_livePreview == null) return;
#else
        if (_shown && speakingBarEnabled) EnsureLivePreview();
#endif
        if (_livePreview == null)
        {
            if (_livePreviewUnavailable) _livePreviewProgress = 0f;
            return;
        }
        var preview = _livePreview;

        if (!speakingBarEnabled)
        {
            preview.SetPresentation(0f, false);
            return;
        }

        try
        {
            if (!preview.IsWarmupReady)
                preview.Prewarm(settings, unscaledDeltaTime);
            var transition = SpeakingBarLivePreviewTransitionPolicy.Resolve(_livePreviewProgress);
            preview.SetPresentation(transition.Reveal, shouldRender);
            if (shouldRender && preview.IsWarmupReady)
                preview.Tick(settings, unscaledDeltaTime);
            if (preview.IsUnavailable)
            {
                preview.Dispose();
                _livePreview = null;
                _livePreviewUnavailable = true;
                _livePreviewProgress = 0f;
            }
        }
        catch (Exception ex)
        {
            // The preview is optional editor UI. A broken scene asset or graphics resource
            // must not trap the user in a frame-by-frame exception before they can turn it off.
            global::VoiceChatPlugin.VoiceChatPluginMain.Logger.LogWarning(
                "[PC-UI] Speaking-bar live preview was disabled after an error: " + ex.Message);
            try { preview.Dispose(); }
            catch
            {
                try { preview.Suspend(); }
                catch { }
            }
            _livePreview = null;
            _livePreviewUnavailable = true;
            _livePreviewProgress = 0f;
        }
    }

    private static void ApplyPanelPresentation()
    {
        if (_shell == null) return;

        float move = SpeakingBarLivePreviewTransitionPolicy.Resolve(_livePreviewProgress).Move;
        const float addedWidth = SpeakingBarLivePreviewWorkspacePolicy.Gap +
            SpeakingBarLivePreviewWorkspacePolicy.PreviewWidth;
#if ANDROID
        float targetScale = VoiceUiKit.MobileFit(_shell.Width + addedWidth * move, _shell.Height);
#else
        var workspace = CurrentPreviewWorkspace();
        Rect canvas = VoiceUiKit.CanvasRect.rect;
        const float margins = 2f * SpeakingBarLivePreviewWorkspacePolicy.SafeMargin;
        float normalScale = Mathf.Min(PanelScale,
            Mathf.Min((canvas.width - margins) / PanelW, (canvas.height - margins) / PanelH));
        float targetScale = Mathf.Lerp(normalScale, workspace.Scale, move);
#endif
        float appearScale = VoiceUiKit.AppearScale(_animT);
        if (move > 0.001f)
            appearScale = Mathf.Min(1f, appearScale);
        float actualScale = targetScale * appearScale;
        _shell.RootRect.localScale = new Vector3(actualScale, actualScale, 1f);
        _shell.Group.alpha = Mathf.Clamp01(_animT / 0.6f);

        float desiredOffset = -addedWidth * 0.5f * actualScale * move;
        _shell.SetLayoutOffset(new Vector2(desiredOffset, 0f));
    }

#if !ANDROID
    private static SpeakingBarPreviewWorkspace CurrentPreviewWorkspace()
    {
        Rect rect = VoiceUiKit.CanvasRect.rect;
        float width = rect.width > 1f ? rect.width : Mathf.Max(1f, Screen.width);
        float height = rect.height > 1f ? rect.height : Mathf.Max(1f, Screen.height);
        return SpeakingBarLivePreviewWorkspacePolicy.Compute(width, height);
    }
#endif

    private static float ViewHeight()
        => _shell?.PaneHeight ?? 0f;

    private static float MaxScroll()
        => VoiceSettingsScrollPolicy.MaxScroll(_contentHeight, ViewHeight());

    private static bool HandleScrollInput()
    {
        if (_shell == null || _scrollbarRoot == null || !_scrollbarRoot.gameObject.activeSelf)
        {
            CancelScrollbarDrag();
            return false;
        }

#if ANDROID
        if (VoiceUiKit.ScrollTouch(_shell.PaneClip, ref _scroll, MaxScroll()))
        {
            CancelScrollbarDrag();
            _scrollTarget = _scroll;
            _scrollVelocity = 0f;
            return true;
        }
#endif
        if (_scrollbarDragging)
        {
            if (!VoiceUiKit.PointerHeld)
            {
                CancelScrollbarDrag();
                return false;
            }
            if (TryGetScrollbarPointerFromTop(out float pointerFromTop))
                SetScrollFromThumbTop(pointerFromTop - _scrollbarDragOffset, snap: true);
            return true;
        }

        bool inputBusy = _activeRow != null || VoiceUiKit.RebindRow.IsCapturing;
        if (inputBusy)
        {
            _scrollTarget = _scroll;
            _scrollVelocity = 0f;
        }
        if (!inputBusy && VoiceUiKit.PointerDown && VoiceUiKit.Contains(_scrollbarRoot))
        {
            if (!TryGetScrollbarPointerFromTop(out float pointerFromTop)) return true;
            float thumbTop = _scrollbarThumb != null ? -_scrollbarThumb.anchoredPosition.y : 0f;
            if (_scrollbarThumb != null && VoiceUiKit.Contains(_scrollbarThumb))
            {
                _scrollbarDragging = true;
                _scrollbarDragOffset = pointerFromTop - thumbTop;
            }
            else
            {
                float thumbHeight = _scrollbarThumb != null
                    ? _scrollbarThumb.rect.height
                    : ScrollbarMinThumbHeight;
                SetScrollFromThumbTop(pointerFromTop - thumbHeight * 0.5f, snap: false);
            }
            return true;
        }

        if (!inputBusy && VoiceUiKit.Contains(_shell.PaneClip))
        {
            if (VoiceUiKit.PointerDown)
            {
                _scrollTarget = _scroll;
                _scrollVelocity = 0f;
            }
            float delta = Input.mouseScrollDelta.y;
            if (Mathf.Abs(delta) > 0.01f)
                _scrollTarget = Mathf.Clamp(_scrollTarget - delta * RowHeight, 0f, MaxScroll());
        }
        return false;
    }

    private static bool TryGetScrollbarPointerFromTop(out float pointerFromTop)
    {
        pointerFromTop = 0f;
        if (_scrollbarRoot == null || !VoiceUiKit.LocalPoint(_scrollbarRoot, out var local))
            return false;
        pointerFromTop = _scrollbarRoot.rect.yMax - local.y;
        return true;
    }

    private static void SetScrollFromThumbTop(float thumbTop, bool snap)
    {
        if (_scrollbarRoot == null || _scrollbarThumb == null) return;
        _scrollTarget = VoiceSettingsScrollPolicy.ScrollFromThumbTop(
            thumbTop,
            MaxScroll(),
            _scrollbarRoot.rect.height,
            _scrollbarThumb.rect.height);
        if (!snap) return;
        _scroll = _scrollTarget;
        _scrollVelocity = 0f;
        if (_shell != null)
            _shell.PaneRoot.anchoredPosition = new Vector2(0f, _scroll);
        UpdateScrollbarVisual();
    }

    private static void UpdateSmoothScroll(float unscaledDeltaTime)
    {
        if (_shell == null) return;
        float maxScroll = MaxScroll();
        _scrollTarget = VoiceSettingsScrollPolicy.Clamp(_scrollTarget, maxScroll);
        _scroll = VoiceSettingsScrollPolicy.Clamp(_scroll, maxScroll);

        if (!_scrollbarDragging)
        {
            float next = VoiceSettingsScrollPolicy.Follow(_scroll, ref _scrollVelocity, _scrollTarget, unscaledDeltaTime);
            _scroll = VoiceSettingsScrollPolicy.Clamp(next, maxScroll);
            if (_scroll != next) _scrollVelocity = 0f;
        }

        _shell.PaneRoot.anchoredPosition = new Vector2(0f, _scroll);
        UpdateScrollbarVisual();
    }

    private static void UpdateScrollbarVisual()
    {
        if (_scrollbarRoot == null || _scrollbarThumb == null) return;
        float maxScroll = MaxScroll();
        bool visible = maxScroll > 0.5f;
        if (_scrollbarRoot.gameObject.activeSelf != visible)
            _scrollbarRoot.gameObject.SetActive(visible);
        if (!visible)
        {
            CancelScrollbarDrag();
            return;
        }

        float trackHeight = Mathf.Max(1f, _scrollbarRoot.rect.height);
        float viewHeight = Mathf.Max(1f, ViewHeight());
        float thumbHeight = VoiceSettingsScrollPolicy.ThumbHeight(
            trackHeight,
            viewHeight,
            _contentHeight,
            ScrollbarMinThumbHeight);
        _scrollbarThumb.sizeDelta = new Vector2(18f, thumbHeight);
        float thumbTop = VoiceSettingsScrollPolicy.ThumbTopFromScroll(
            _scroll,
            maxScroll,
            trackHeight,
            thumbHeight);
        _scrollbarThumb.anchoredPosition = new Vector2(0f, -thumbTop);

        bool hover = VoiceUiKit.Contains(_scrollbarThumb) || VoiceUiKit.Contains(_scrollbarRoot);
        if (_scrollbarThumbImage != null)
        {
            Color target = _scrollbarDragging
                ? VoiceUiKit.Accent
                : hover ? VoiceUiKit.TextPrimary : VoiceUiKit.TextMuted;
            _scrollbarThumbImage.color = Color.Lerp(_scrollbarThumbImage.color, target, 0.24f);
        }
        if (_scrollbarTrackImage != null)
        {
            Color target = hover ? VoiceUiKit.Divider : VoiceUiKit.ControlBg;
            _scrollbarTrackImage.color = Color.Lerp(_scrollbarTrackImage.color, target, 0.20f);
        }
    }

    private static void CancelScrollbarDrag()
    {
        _scrollbarDragging = false;
        _scrollbarDragOffset = 0f;
    }

    private static void HandleInput(bool pointerConsumed)
    {
        if (!VoiceUiKit.PointerHeld)
        {
            if (_activeRow != null) { _activeRow.OnMouseUp(); _activeRow = null; }
            return;
        }
        if (VoiceUiKit.RowDown)
        {
            if (pointerConsumed) return;
            if (_shell == null || !VoiceUiKit.Contains(_shell.PaneClip)) return;
            for (int i = 0; i < _rows.Count; i++)
            {
                var row = _rows[i];
                if (!VoiceUiKit.Contains(row.Root)) continue;
                row.Press();
                if (row.IsDragging) _activeRow = row;
                if (row is VoiceUiKit.RebindRow && VoiceUiKit.RebindRow.IsCapturing)
                {
                    float top = -row.Root.anchoredPosition.y;
                    _scrollTarget = _scroll = Mathf.Clamp(_scroll, top + row.Height - ViewHeight(), top);
                    _scrollVelocity = 0f;
                    _shell.PaneRoot.anchoredPosition = new Vector2(0f, _scroll);
                    UpdateScrollbarVisual();
                }
                break;
            }
        }
        else if (_activeRow != null)
        {
            _activeRow.OnMouseDrag();
        }
    }
}
