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

    private const float PanelW = SpeakingBarLivePreviewWorkspacePolicy.SettingsWidth;
    private const float PanelH = SpeakingBarLivePreviewWorkspacePolicy.SettingsHeight;
    private const float PanelScale = SpeakingBarLivePreviewWorkspacePolicy.NormalScale;
    private const float RowH = 70f;
    private const float DeviceRowH = 142f;
    private const float HeaderH = 30f;
    private const float TopPad = 0f;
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
    private static FirstRunAudioPreview? _microphoneTest;
    private static bool _microphoneTestDelayed;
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
        // Build the light-weight preview card up front and warm its render world over the
        // next few frames. Toggling Live Preview later should only reveal already-ready
        // objects, never construct fifteen avatars and a render texture on the click frame.
        _livePreviewUnavailable = false;
        if (speakingBarEnabled) EnsureLivePreview();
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
        _shell = new VoiceUiKit.PanelShell("VC_SettingsPanel", "Perfect Comms", PanelW, PanelH,
            HeaderClose, personalSettings: true);
        _rail = new VoiceUiKit.CategoryRail();
        _rail.Build(_shell.RailRoot, _shell.RailWidth, Categories, categories: CategoryOrder);
        _rail.OnSelect = selectedIndex =>
        {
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
            RebuildRows(true);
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
            new Color32(26, 39, 55, 205),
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
        Hide();
    }

    public static void ForceClose()
    {
        Hide();
    }

    private static void Destroy()
    {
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
        _microphoneTestDelayed = false;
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
        _shell.SetPage(CategoryOrder[_rail!.Selected]);
        for (int i = _shell.PaneRoot.childCount - 1; i >= 0; i--)
            Object.Destroy(_shell.PaneRoot.GetChild(i).gameObject);
        _rows.Clear();
        _activeRow = null;

        var visible = CollectVisible(_rail!.Selected);
        float? revealBottom = null;

        float y = -TopPad;
        for (int i = 0; i < visible.Count; i++)
        {
            var e = visible[i];
            if (e.IsHeader)
            {
                if (i > 0) y -= 20f;
                float groupHeight = 0f;
                for (int next = i + 1; next < visible.Count && !visible[next].IsHeader; next++)
                    groupHeight += visible[next].Height;
                if (groupHeight > 0f)
                {
                    var frame = VoiceUiKit.Panel("SettingsGroup", _shell.PaneRoot, VoiceUiKit.Divider);
                    frame.rectTransform.Anchor(new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f));
                    frame.rectTransform.sizeDelta = new Vector2(0f, groupHeight);
                    frame.rectTransform.anchoredPosition = new Vector2(0f, y - e.Height);
                    frame.rectTransform.SetAsFirstSibling();
                    var fill = VoiceUiKit.Panel("Fill", frame.transform, VoiceUiKit.PanelInner);
                    fill.rectTransform.Anchor(Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f));
                    fill.rectTransform.offsetMin = Vector2.one;
                    fill.rectTransform.offsetMax = -Vector2.one;
                }
            }
            var row = e.Build(_shell.PaneRoot, _shell.PaneWidth, y);
            if (row != null)
            {
                row.ShowDescription(e.Key switch
                {
                    "Mic Volume" => "How loud other players hear you.",
                    "Mic Sensitivity" => "How easily your mic detects speech.",
                    "Speaker Volume" => "The voice audio you hear.",
                    "Meeting Spatial Audio" => "Directional voices during meetings.",
                    "Mic Mode" => "Choose when your microphone transmits.",
                    "Noise Gate" => "Gate residual room noise between phrases.",
                    "Noise Suppression" => "Reduce background noise while preserving speech.",
                    "Stronger Noise Suppression" => "More reduction, with a tradeoff for quieter speech.",
                    "Echo Cancellation" => "Reduce speaker audio picked up by your mic.",
                    _ => null,
                });
                _rows.Add(row);
            }
            bool nextIsRow = i < visible.Count - 1 && !visible[i + 1].IsHeader;
            if (!e.IsHeader && nextIsRow)
            {
                var div = VoiceUiKit.Panel("Div", _shell.PaneRoot, VoiceUiKit.Divider, false);
                div.rectTransform.Anchor(new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f));
                div.rectTransform.sizeDelta = new Vector2(-44f, 1f);
                div.rectTransform.anchoredPosition = new Vector2(0f, y - e.Height + 1f);
            }
            if (_revealExpandedMix
                && ((_expandedMixSettings == MixSettingsExpansion.AliveFocus
                        && e.Key == "AliveFocus.DeadPlayers")
                    || (_expandedMixSettings == MixSettingsExpansion.DeadFocus
                        && e.Key == "DeadFocus.DeadPlayers")))
                revealBottom = y - e.Height;
            y -= e.Height;
        }
        _contentHeight = -y;
        _visSignature = Signature(visible);

        ApplyScroll(resetScroll);
        if (_revealExpandedMix && revealBottom.HasValue)
            RevealContentBottom(revealBottom.Value);
        _revealExpandedMix = false;

        if (visible.Count == 0)
        {
            var empty = VoiceUiKit.Text("Empty", _shell.PaneRoot, "No options", 16f,
                VoiceUiKit.TextMuted, TMPro.TextAlignmentOptions.Center);
            empty.rectTransform.Anchor(new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f));
            empty.rectTransform.sizeDelta = new Vector2(0f, 40f);
            empty.rectTransform.anchoredPosition = new Vector2(0f, -30f);
        }
    }

    private sealed class Entry
    {
        public string Key = "";
        public float Height = RowH;
        public bool IsHeader;
        public Func<bool> Visible = () => true;
        public Func<RectTransform, float, float, VoiceUiKit.Row?> Build = (_, _, _) => null;
    }

    private static readonly Func<bool> Always = () => true;

    private static List<Entry> BuildCategory(int cat)
    {
        var defs = new List<Entry>();
        var s = VoiceSettings.Instance!;
        if ((uint)cat >= (uint)CategoryOrder.Length)
            return defs;

#if WINDOWS
        defs.Add(new Entry
        {
            Key = "Helper Blocked Banner",
            Height = HelperBlockedBannerRow.RowHeight,
            Visible = () => VoiceHelperBlockState.IsBlocked,
            Build = (pane, paneW, y) => new HelperBlockedBannerRow().Build(pane, paneW, y),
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
        return defs;
    }

    private static List<Entry> CollectVisible(int cat)
    {
        var all = BuildCategory(cat);
        var list = new List<Entry>();
        for (int i = 0; i < all.Count; i++)
        {
            var e = all[i];
            if (!e.IsHeader && !e.Visible()) continue;
            list.Add(e);
        }
        for (int i = list.Count - 1; i >= 0; i--)
        {
            if (!list[i].IsHeader) break;
            list.RemoveAt(i);
        }
        return list;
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

    private static void Section(List<Entry> defs, string title)
    {
        defs.Add(new Entry
        {
            Key = "##" + title,
            Height = HeaderH,
            IsHeader = true,
            Visible = Always,
            Build = (pane, paneW, y) =>
            {
                VoiceUiKit.SectionHeader(title, pane, title, paneW, y, HeaderH);
                return null;
            }
        });
    }

    private static void Slider(List<Entry> defs, string label,
        BepInEx.Configuration.ConfigEntry<float> entry, Func<float, string> fmt,
        Func<bool>? visible = null, string? key = null)
    {
        var range = GetRange(entry);
        defs.Add(new Entry
        {
            Key = key ?? label,
            Visible = visible ?? Always,
            Build = (pane, paneW, y) => new VoiceUiKit.SliderRow(
                () => entry.Value, v => entry.Value = v, range.x, range.y, fmt)
                .Build(pane, label, paneW, y, RowH, SettingHelp(entry))
        });
    }

    private static void Toggle(List<Entry> defs, string label,
        BepInEx.Configuration.ConfigEntry<bool> entry, Func<bool>? visible = null)
    {
        defs.Add(new Entry
        {
            Key = label,
            Visible = visible ?? Always,
            Build = (pane, paneW, y) => new VoiceUiKit.ToggleRow(() => entry.Value, v => entry.Value = v)
                .Build(pane, label, paneW, y, RowH, SettingHelp(entry))
        });
    }

    private static void Toggle(List<Entry> defs, string label,
        Func<bool> get, Action<bool> set, string help, Func<bool>? visible = null)
    {
        defs.Add(new Entry
        {
            Key = label,
            Visible = visible ?? Always,
            Build = (pane, paneW, y) => new VoiceUiKit.ToggleRow(get, set)
                .Build(pane, label, paneW, y, RowH, help)
        });
    }

    private static void EnumStep<TEnum>(List<Entry> defs, string label,
        BepInEx.Configuration.ConfigEntry<TEnum> entry, string[] labels, Func<bool>? visible = null)
        where TEnum : struct, Enum
    {
        defs.Add(new Entry
        {
            Key = label,
            Visible = visible ?? Always,
            Build = (pane, paneW, y) => new VoiceUiKit.StepperRow(
                () => Convert.ToInt32(entry.Value),
                i => entry.Value = (TEnum)Enum.ToObject(typeof(TEnum), i),
                () => labels.Length,
                i => labels[Mathf.Clamp(i, 0, labels.Length - 1)])
                .Build(pane, label, paneW, y, RowH, SettingHelp(entry))
        });
    }

    private static void BuildAudio(List<Entry> defs, VoiceChatLocalSettings s)
    {
        Section(defs, "Levels");
        Slider(defs, "Mic Volume", s.MicVolume, Pct);
        Slider(defs, "Mic Sensitivity", s.MicSensitivity, Num2);
        Slider(defs, "Speaker Volume", s.MasterVolume, Pct);
        EnumStep(defs, "Meeting Spatial Audio", s.MeetingSpatial, new[] { "Off", "Low", "Full" });
        Section(defs, "Processing");
        defs.Add(new Entry
        {
            Key = "Mic Mode",
            Build = (pane, paneW, y) => new VoiceUiKit.MicModeRow(
                    () => s.MicMode.Value, value => s.MicMode.Value = value)
                .Build(pane, paneW, y, RowH, SettingHelp(s.MicMode)),
        });
        Toggle(defs, "Noise Gate", s.NoiseGateEnabled);
        Toggle(defs, "Noise Suppression", s.NoiseSuppressionEnabled);
        Toggle(defs, "Stronger Noise Suppression", s.StrongerNoiseSuppressionEnabled);
        Toggle(defs, "Echo Cancellation", s.EchoCancellationEnabled);
#if ANDROID
        Toggle(defs, "Automatic Mic Gain", s.AutomaticMicGainEnabled);
#endif
        Slider(defs, "Voice Falloff Softness", s.VoiceFalloffSoftness, Pct);
        Section(defs, "Startup");
        Toggle(defs, "Start Muted", s.StartMuted);
        Toggle(defs, "Start Deafened", s.StartDeafened);
#if WINDOWS
        if (SidecarVoiceHost.SupportsObsCompatibilityMode)
        {
            Section(defs, "Streaming");
            Toggle(defs, "OBS Compatibility Mode", s.ObsCompatibilityMode);
            Toggle(defs, "OBS Recording Integration", s.ObsRecordingIntegration);
            EnumStep(defs, "Separate Voice Files", s.ObsRecordingMode,
                new[] { "Per player", "Alive / dead" }, () => s.ObsRecordingIntegration.Value);
            defs.Add(new Entry
            {
                Key = "OBS Recording Status",
                Height = 104f,
                Visible = () => s.ObsRecordingIntegration.Value,
                Build = (pane, paneW, y) => new VoiceUiKit.ObsRecordingStatusRow().Build(pane, paneW, y),
            });
            Action(defs, "OBS Recording Setup", "Open Guide",
                () => Application.OpenURL("https://artriy.github.io/Perfect-Comms/obs#obs-recording-integration"),
                "Install the plugin once, then add a Perfect Comms audio source.");
        }
#endif
    }

    private static void BuildDevices(List<Entry> defs, VoiceChatLocalSettings s)
    {
        VoiceChatLocalSettings.MaybeRefreshDeviceLists();

        defs.Add(new Entry
        {
            Key = "Microphone",
            Height = DeviceRowH,
            Visible = Always,
            Build = (pane, paneW, y) => new VoiceUiKit.StepperRow(
                () => (int)s.MicrophoneDeviceIndex.Value,
                i => SetMicrophoneDeviceIndex(s, i),
                () => VoiceChatLocalSettings.MicDeviceNames.Length,
                i => DeviceName(VoiceChatLocalSettings.MicDeviceNames, i),
                fullWidthValue: true)
                .Build(pane, "Microphone", paneW, y, DeviceRowH,
                    SettingHelp(s.MicrophoneDeviceIndex))
        });

#if WINDOWS
        defs.Add(new Entry
        {
            Key = "Speaker",
            Height = DeviceRowH,
            Visible = Always,
            Build = (pane, paneW, y) => new VoiceUiKit.StepperRow(
                () => (int)s.SpeakerDeviceIndex.Value,
                i => SetSpeakerDeviceIndex(s, i),
                () => VoiceChatLocalSettings.SpkDeviceNames.Length,
                i => DeviceName(VoiceChatLocalSettings.SpkDeviceNames, i),
                fullWidthValue: true)
                .Build(pane, "Speaker", paneW, y, DeviceRowH,
                    SettingHelp(s.SpeakerDeviceIndex))
        });
#endif

        Section(defs, "Microphone test");
        defs.Add(new Entry
        {
            Key = "Microphone Test",
            Visible = Always,
            Build = (pane, paneW, y) => new VoiceUiKit.ActionRow(ToggleMicrophoneTest)
                .Build(
                    pane,
                    "Hear Your Microphone",
                    _microphoneTest?.IsMicrophoneTestStarting == true
                        ? "Cancel Start"
                        : _microphoneTest?.IsMicrophoneTestActive == true ? "Stop Test" : "Start Test",
                    paneW,
                    y,
                    RowH,
                    "Plays the selected microphone through the selected speaker so you can check how it sounds. Headphones are recommended to prevent feedback.")
        });
        Toggle(
            defs,
            "Delayed Playback",
            () => _microphoneTestDelayed,
            SetMicrophoneTestDelayed,
            "Adds a one-second delay, making it easier to speak first and then listen to the captured result.");
    }

    private static void SetMicrophoneDeviceIndex(VoiceChatLocalSettings settings, int index)
    {
        bool restart = _microphoneTest?.IsMicrophoneTestActive == true;
        if (restart) DisableMicrophoneTest();
        settings.MicrophoneDeviceIndex.Value = (MicDeviceEnum)index;
        if (restart) StartMicrophoneTest();
    }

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
            delayedPlayback: _microphoneTestDelayed);
        if (!_microphoneTest.IsMicrophoneTestActive)
            VoiceChatHudState.ShowToastThreadSafe(_microphoneTest.MicrophoneStatus);
    }

    private static void SetMicrophoneTestDelayed(bool delayed)
    {
        if (_microphoneTestDelayed == delayed) return;
        bool restart = _microphoneTest?.IsMicrophoneTestActive == true;
        if (restart) DisableMicrophoneTest();
        _microphoneTestDelayed = delayed;
        if (restart) StartMicrophoneTest();
    }

    private static string DeviceName(string[] names, int i)
    {
        if (names.Length == 0) return "<color=#607282>No devices found</color>";
        return names[Mathf.Clamp(i, 0, names.Length - 1)];
    }

    private static void Rebind(
        List<Entry> defs,
        VoiceKeybind bind,
        Action? configure = null,
        Func<bool>? configureActive = null)
    {
        defs.Add(new Entry
        {
            Key = bind.DisplayName,
            Visible = Always,
            Build = (pane, paneW, y) => new VoiceUiKit.RebindRow(
                () => bind.CurrentKey,
                (key, modifier, match) =>
                {
                    bind.SetBinding(key, modifier, match);
                    _shell!.SetPage(CategoryOrder[_rail!.Selected]);
                },
                () =>
                {
                    bind.Clear();
                    _shell!.SetPage(CategoryOrder[_rail!.Selected]);
                },
                () => bind.Modifier,
                () => bind.ModifierMatch,
                configure,
                configureActive,
                () => bind.AllowWhileChatOpen,
                value => bind.SetAllowWhileChatOpen(value),
                _chatKeybindEditorExpanded)
                .Build(pane, bind.DisplayName, paneW, y, RowH, bind.HelpText)
        });
    }

    private static void Action(
        List<Entry> defs,
        string label,
        string buttonText,
        System.Action onClick,
        string help,
        Func<bool>? visible = null)
    {
        defs.Add(new Entry
        {
            Key = label,
            Visible = visible ?? Always,
            Build = (pane, paneW, y) => new VoiceUiKit.ActionRow(onClick)
                .Build(pane, label, buttonText, paneW, y, RowH, help)
        });
    }

    private static void SpeakingBarNamePositionStep(
        List<Entry> defs,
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
            Key = "Speaking Bar Name Position",
            Visible = visible ?? Always,
            Build = (pane, paneW, y) => new VoiceUiKit.StepperRow(
                () => Array.IndexOf(order, settings.SpeakingBarNamePosition.Value) switch
                {
                    < 0 => 0,
                    var index => index,
                },
                i => settings.SpeakingBarNamePosition.Value = order[Mathf.Clamp(i, 0, order.Length - 1)],
                () => order.Length,
                i => labels[Mathf.Clamp(i, 0, labels.Length - 1)])
                .Build(pane, "Speaking Bar Name Position", paneW, y, RowH,
                    SettingHelp(settings.SpeakingBarNamePosition))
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

    private static void BuildKeybinds(List<Entry> defs, VoiceChatLocalSettings s)
    {
        if (s.AllowKeybindsWhileChatOpen.Value)
            _chatKeybindEditorExpanded = false;
        Toggle(
            defs,
            "Allow Keybinds While Chat Is Open",
            () => s.AllowKeybindsWhileChatOpen.Value,
            value =>
            {
                s.AllowKeybindsWhileChatOpen.Value = value;
                if (value) _chatKeybindEditorExpanded = false;
                _rebuildRequested = true;
            },
            SettingHelp(s.AllowKeybindsWhileChatOpen));
        Action(
            defs,
            "Chat Keybinds",
            _chatKeybindEditorExpanded ? "Done" : "Choose Chat Keybinds",
            ToggleChatKeybindEditor,
            "Choose the individual bindings that may work while the Among Us chat is open. Tasks/minigames, the Friends List, and modals still block them.",
            () => !s.AllowKeybindsWhileChatOpen.Value);
        Rebind(defs, VoiceChatKeybinds.OpenVoiceMenu);
        Rebind(defs, VoiceChatKeybinds.OpenHostVoiceSettings);
        Rebind(defs, VoiceChatKeybinds.ToggleMute);
        Rebind(defs, VoiceChatKeybinds.PushToMute);
        Rebind(defs, VoiceChatKeybinds.PushToTalk);
        Rebind(defs, VoiceChatKeybinds.TeamRadio);
        Rebind(defs, VoiceChatKeybinds.CycleTeamRadioChannel);
        Rebind(defs, VoiceChatKeybinds.ToggleMicMode);
        Rebind(defs, VoiceChatKeybinds.ToggleSpeaker);
        Rebind(defs, VoiceChatKeybinds.VolumeMenu);
        Rebind(defs, VoiceChatKeybinds.AliveLouderDeadQuieter,
            () => ToggleMixSettings(MixSettingsExpansion.AliveFocus),
            () => _expandedMixSettings == MixSettingsExpansion.AliveFocus);
        if (_expandedMixSettings == MixSettingsExpansion.AliveFocus)
        {
            Slider(defs, "Alive Players", s.AliveFocusAliveVolume, VolumePct,
                key: "AliveFocus.AlivePlayers");
            Slider(defs, "Dead Players", s.AliveFocusDeadVolume, VolumePct,
                key: "AliveFocus.DeadPlayers");
        }
        Rebind(defs, VoiceChatKeybinds.AliveQuieterDeadLouder,
            () => ToggleMixSettings(MixSettingsExpansion.DeadFocus),
            () => _expandedMixSettings == MixSettingsExpansion.DeadFocus);
        if (_expandedMixSettings == MixSettingsExpansion.DeadFocus)
        {
            Slider(defs, "Alive Players", s.DeadFocusAliveVolume, VolumePct,
                key: "DeadFocus.AlivePlayers");
            Slider(defs, "Dead Players", s.DeadFocusDeadVolume, VolumePct,
                key: "DeadFocus.DeadPlayers");
        }
        Rebind(defs, VoiceChatKeybinds.LocalVoiceRefresh);
    }

    private static void BuildHud(List<Entry> defs, VoiceChatLocalSettings s)
    {
        Func<VoiceHudFeatureVisibility> visibility = () => VoiceHudFeatureVisibility.Resolve(
            s.DisableVoiceControlsHud.Value,
            s.DisableSpeakingBar.Value);
        Func<bool> showVoiceControls = () => visibility().VoiceControlsHudVisible;
        Func<bool> showSpeakingBar = () => visibility().SpeakingBarVisible;

        Section(defs, "Voice controls");
        Toggle(
            defs,
            "Disable Voice Controls HUD",
            () => s.DisableVoiceControlsHud.Value,
            value =>
            {
                s.DisableVoiceControlsHud.Value = value;
                _rebuildRequested = true;
            },
            SettingHelp(s.DisableVoiceControlsHud));
        EnumStep(defs, "Controls Layout", s.VoiceControlsLayout,
            new[] { "Vertical", "Horizontal" }, showVoiceControls);
        Slider(defs, "Button Position X", s.ButtonPositionX, Pct, showVoiceControls);
        Slider(defs, "Button Position Y", s.ButtonPositionY, Pct, showVoiceControls);
        Slider(defs, "Button Scale", s.OverlayScale, Num2, showVoiceControls);
        Toggle(defs, "Mute / Deafen Status Reminder", s.ShowMuteDeafenStatusAlerts,
            showVoiceControls);
        Toggle(defs, "Voice Connection Status", s.ShowVoiceConnectionStatus,
            showVoiceControls);

        Section(defs, "Speaking bar");
        Toggle(
            defs,
            "Disable Speaking Bar",
            () => s.DisableSpeakingBar.Value,
            value =>
            {
                s.DisableSpeakingBar.Value = value;
                _rebuildRequested = true;
            },
            SettingHelp(s.DisableSpeakingBar));
        Toggle(defs, "Show All Players", s.SpeakingBarFixedAllPlayers, showSpeakingBar);
        Toggle(defs, "Live Preview", s.SpeakingBarLivePreview, showSpeakingBar);
        EnumStep(defs, "Speaking Bar Position", s.SpeakingBarPosition, new[]
        {
            "Top Left", "Top Middle", "Top Right", "Bottom Left", "Bottom Middle", "Bottom Right",
            "Middle Left", "Middle Right"
        }, showSpeakingBar);
        EnumStep(defs, "Side Layout", s.SpeakingBarSideLayout, new[] { "Single Lane", "Wrapped" },
            () => showSpeakingBar() &&
                  !s.SpeakingBarManualLayout.Value &&
                  SpeakingBarLayoutPolicy.IsSidePreset(s.SpeakingBarPosition.Value));
        SpeakingBarNamePositionStep(defs, s, showSpeakingBar);
        Slider(defs, "Speaking Bar Scale", s.SpeakingBarScale, Pct, showSpeakingBar);
        Toggle(defs, "Speaking Bar Backdrop", s.SpeakingBarBackdrop, showSpeakingBar);
        Toggle(defs, "Speaking Bar Manual Layout", s.SpeakingBarManualLayout, showSpeakingBar);
        EnumStep(defs, "Speaking Bar Layout", s.SpeakingBarLayout, new[] { "Vertical", "Horizontal" },
            () => showSpeakingBar() && s.SpeakingBarManualLayout.Value);
        EnumStep(defs, "Avatar Facing", s.SpeakingBarAvatarFacing, new[] { "Right", "Left" },
            () => showSpeakingBar() && s.SpeakingBarManualLayout.Value);
        Slider(defs, "Speaking Bar X", s.SpeakingBarX, Pct,
            () => showSpeakingBar() && s.SpeakingBarManualLayout.Value);
        Slider(defs, "Speaking Bar Y", s.SpeakingBarY, Pct,
            () => showSpeakingBar() && s.SpeakingBarManualLayout.Value);

        Section(defs, "Meeting overlay");
        Toggle(defs, "Meeting Speaking Overlay", s.MeetingSpeakingOverlay);

        Section(defs, "Other");
    }

    private static void BuildAdvanced(List<Entry> defs, VoiceChatLocalSettings s)
    {
        Section(defs, "Setup");
        Action(defs, "First-Time Setup", "Run setup again", ShowFirstRunSetup,
            "Reopens the guided audio, controls, and HUD setup. Your current settings are kept unless you finish with changes.");

        Section(defs, "Troubleshooting");
        Toggle(defs, "Show Fake 15 Players", s.ShowFake15Players,
            () => !s.DisableSpeakingBar.Value);
        Toggle(defs, "Diagnostics",
            () => s.DebugVoiceStats.Value || s.MicCalibrationDiagnostics.Value,
            v => s.ApplyDiagnosticsToggle(v),
            "Writes detailed voice logs and microphone calibration data for troubleshooting. Leave this off unless you are diagnosing an issue.");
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

        if (!VoiceUiKit.RebindRow.IsCapturing && Input.GetKeyDown(KeyCode.Escape))
        {
            VoiceUiKit.SwallowClick();
            Hide();
            return;
        }

        float dt = Mathf.Max(0f, Time.unscaledDeltaTime);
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
        UpdateLivePreview(dt);
        if (_animT < 1f)
            _animT = Mathf.Min(1f, _animT + dt / 0.22f);
        ApplyPanelPresentation();

        _shell.TickHeader();
        if (_shell == null || !_shown) return;
        _rail!.Tick();
        bool scrollbarOwnsPointer = HandleScrollInput();
        UpdateSmoothScroll(dt);
        HandleInput(scrollbarOwnsPointer);
        for (int i = 0; i < _rows.Count; i++) _rows[i].Tick(dt);

        if (_rebuildRequested)
        {
            _rebuildRequested = false;
            RebuildRows(false);
            return;
        }

        if (Time.frameCount % 20 == 0) RefreshVisibilityIfChanged();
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
            _livePreview = new SpeakingBarLivePreview(_shell.RootRect);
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
        if (_shown && speakingBarEnabled) EnsureLivePreview();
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
                return;
            }
            preview.SetPresentation(transition.Reveal, shouldRender);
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

        var workspace = CurrentPreviewWorkspace();
        float move = SpeakingBarLivePreviewTransitionPolicy.Resolve(_livePreviewProgress).Move;
        Rect canvas = VoiceUiKit.CanvasRect.rect;
        float normalScale = Mathf.Min(PanelScale,
            Mathf.Min((canvas.width - 64f) / PanelW, (canvas.height - 64f) / PanelH));
        float targetScale = Mathf.Lerp(normalScale, workspace.Scale, move);
        float appearScale = VoiceUiKit.AppearScale(_animT);
        if (move > 0.001f)
            appearScale = Mathf.Min(1f, appearScale);
        float actualScale = targetScale * appearScale;
        _shell.RootRect.localScale = new Vector3(actualScale, actualScale, 1f);
        _shell.Group.alpha = Mathf.Clamp01(_animT / 0.6f);

        float addedWidth = SpeakingBarLivePreviewWorkspacePolicy.Gap +
            SpeakingBarLivePreviewWorkspacePolicy.PreviewWidth;
        float desiredOffset = -addedWidth * 0.5f * actualScale * move;
        _shell.SetLayoutOffset(new Vector2(desiredOffset, 0f));
    }

    private static SpeakingBarPreviewWorkspace CurrentPreviewWorkspace()
    {
        Rect rect = VoiceUiKit.CanvasRect.rect;
        float width = rect.width > 1f ? rect.width : Mathf.Max(1f, Screen.width);
        float height = rect.height > 1f ? rect.height : Mathf.Max(1f, Screen.height);
        return SpeakingBarLivePreviewWorkspacePolicy.Compute(width, height);
    }

    private static float ViewHeight()
        => _shell != null ? _shell.PaneHeight - 24f : 0f;

    private static float MaxScroll()
        => VoiceSettingsScrollPolicy.MaxScroll(_contentHeight, ViewHeight());

    private static bool HandleScrollInput()
    {
        if (_shell == null || _scrollbarRoot == null || !_scrollbarRoot.gameObject.activeSelf)
        {
            CancelScrollbarDrag();
            return false;
        }

        if (_scrollbarDragging)
        {
            if (!Input.GetMouseButton(0))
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
        if (!inputBusy && Input.GetMouseButtonDown(0) && VoiceUiKit.Contains(_scrollbarRoot))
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
            if (Input.GetMouseButtonDown(0))
            {
                _scrollTarget = _scroll;
                _scrollVelocity = 0f;
            }
            float delta = Input.mouseScrollDelta.y;
            if (Mathf.Abs(delta) > 0.01f)
                _scrollTarget = Mathf.Clamp(_scrollTarget - delta * RowH, 0f, MaxScroll());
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
            Color target = hover
                ? new Color32(38, 58, 78, 225)
                : new Color32(26, 39, 55, 205);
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
        if (!Input.GetMouseButton(0))
        {
            if (_activeRow != null) { _activeRow.OnMouseUp(); _activeRow = null; }
            return;
        }
        if (Input.GetMouseButtonDown(0))
        {
            if (pointerConsumed) return;
            if (_shell == null || !VoiceUiKit.Contains(_shell.PaneClip)) return;
            for (int i = 0; i < _rows.Count; i++) _rows[i].OnMouseDown();
            _activeRow = FindDragging();
        }
        else if (_activeRow != null)
        {
            _activeRow.OnMouseDrag();
        }
    }

    private static VoiceUiKit.Row? FindDragging()
    {
        for (int i = 0; i < _rows.Count; i++)
            if (_rows[i].IsDragging) return _rows[i];
        return null;
    }
}
