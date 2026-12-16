using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using Object = UnityEngine.Object;

namespace VoiceChatPlugin.VoiceChat;

public static class HostSettingsPanel
{
#if ANDROID
    private const float PanelW = 1460f;
    private const float PanelH = 850f;
    private const float RowH = 104f;
    private const float NoticeSize = 32f;
    private const float EmptySize = 30f;
    private static readonly Dictionary<string, float> _scrollByCategory = new();
#else
    private const float PanelW = SpeakingBarLivePreviewWorkspacePolicy.SettingsWidth;
    private const float PanelH = SpeakingBarLivePreviewWorkspacePolicy.SettingsHeight;
    private const float RowH = 100f;
    private const float NoticeSize = 32f;
    private const float EmptySize = 28f;
#endif

    private static readonly string[] BuiltInCategories =
        { "Proximity", "Lobby", "Voice rules", "Team radio" };

    private static readonly string[] BuiltInIcons =
        { "Proximity", "Lobby", "VoiceRules", "TeamRadio" };

    private static int BuiltInCategoryCount => BuiltInCategories.Length;

    private static readonly (int index, string title)[] RailSections =
        { (BuiltInCategoryCount, "Mod behaviour") };

    // Built-in tabs plus one tab per third-party mod (PerfectComms.Api Primitive 5), appended in
    // registration order under the "Mod behaviour" section that already precedes index 4.
    private static string[] Categories
    {
        get
        {
            var tabs = VoiceModRegistry.Tabs;
            int builtInCount = BuiltInCategoryCount;
            var list = new System.Collections.Generic.List<string>(builtInCount + tabs.Count);
            for (int i = 0; i < builtInCount; i++) list.Add(BuiltInCategories[i]);
            for (int i = 0; i < tabs.Count; i++) list.Add(tabs[i].Label);
            return list.ToArray();
        }
    }

    private static VoiceUiKit.PanelShell? _shell;
    private static VoiceUiKit.CategoryRail? _rail;
    private static readonly List<VoiceUiKit.Row> _rows = new();
    private static VoiceUiKit.Row? _activeRow;
    private static float _scroll;
    private static readonly VoiceSettingsScrollPolicy.SmoothScroller _smoothScroll = new();
    private static float _contentHeight;
    private static float _animT;
    private static bool _hostNotice;
    private static string _requirementHint = string.Empty;
    private static int _visSignature = int.MinValue;
    private static int _categorySignature = int.MinValue;
    private static string? _selectedCategoryKey;
    private static RectTransform? _scrollbarRoot;
    private static RectTransform? _scrollbarThumb;
    private static UnityEngine.UI.Image? _scrollbarThumbImage;
    private static bool _scrollbarDragging;
    private static float _scrollbarDragOffset;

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
        if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return;

        VoiceSettingsPanel.ForceClose();
        VoiceVolumeMenu.ForceClose();
        VoiceLobbyBrowserUi.ForceClose();

        VoiceUiKit.EnsureCanvas();
        VoiceUiKit.EnsureDriver();

        if (!ShellAlive)
        {
            Destroy();
            _shell = new VoiceUiKit.PanelShell("VC_HostPanel", "Host voice settings", PanelW, PanelH,
                () => { VoiceUiKit.SwallowClick(); Hide(); }, hostSettings: true);
        }

        _shell!.Root.SetActive(true);
        _shell.Group.alpha = 1f;
        _shell.Group.interactable = true;
        _shell.Group.blocksRaycasts = true;
#if ANDROID
        _scrollByCategory.Clear();
        _selectedCategoryKey = null;
#endif
        _scroll = 0f;
        _shell.PaneRoot.anchoredPosition = Vector2.zero;
        _animT = 0f;
        ApplyOpenAnim();
        _shown = true;
        VoiceChatPatches.ReleaseHeldTransmitInputs();

        BuildContent();

        VoiceUiKit.RaiseAbove(_shell.RootRect);
    }

    private static void BuildContent(string? keepCategoryKey = null)
    {
        VoiceUiKit.RebindRow.CancelCapture();
        CancelDrag();
        ClearChildren(_shell!.PaneRoot);
        ClearChildren(_shell.RailRoot);
        _rows.Clear();
        _rail = null;
        _visSignature = int.MinValue;

        if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost)
        {
            _hostNotice = true;
            var notice = VoiceUiKit.Text("HostOnly", _shell.PaneRoot,
                "Only the lobby host can change these settings.",
                NoticeSize, VoiceUiKit.TextPrimary, TMPro.TextAlignmentOptions.Center);
            notice.enableWordWrapping = true;
            notice.rectTransform.Anchor(new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f));
            notice.rectTransform.sizeDelta = new Vector2(-60f, 160f);
            notice.rectTransform.anchoredPosition = new Vector2(0f, -_shell.PaneHeight * 0.4f);
            return;
        }

        _hostNotice = false;
        _rail = new VoiceUiKit.CategoryRail();
        _categorySignature = CategorySignature();
        _rail.Build(_shell.RailRoot, _shell.RailWidth, Categories, RailSections, scrollable: true, hostIcons: BuiltInIcons);
        int kept = ResolveCategoryIndex(keepCategoryKey, VoiceModRegistry.Tabs);
        if (kept > 0) _rail.Select(kept);
        _rail.OnSelect = _ => RebuildRows(true);
        if (_scrollbarRoot == null) BuildScrollbar();
        RebuildRows(resetScroll: kept < 0);
    }

    public static void Hide()
    {
        VoiceUiKit.RebindRow.CancelCapture();
        CancelDrag();
        _shown = false;
        _animT = 0f;
        _activeRow = null;
        if (_shell != null && _shell.Root != null)
        {
            _shell.Group.alpha = 0f;
            _shell.Group.interactable = false;
            _shell.Group.blocksRaycasts = false;
            _shell.Root.SetActive(false);
        }
    }

    public static void ForceClose() => Hide();

    internal static void RevokeForHostAuthorityChange(int newHostClientId, int localClientId)
    {
        if (!IsOpen || (newHostClientId >= 0 && newHostClientId == localClientId)) return;
        Hide();
        VoiceChatHudState.ShowCompactStatus("Host voice settings closed: host changed");
        try
        {
            VoiceDiagnostics.Log(
                "voice.ui.host_panel_revoked",
                $"newHost={newHostClientId} localClient={localClientId}");
        }
        catch { }
    }

    private static void Destroy()
    {
        VoiceUiKit.RebindRow.CancelCapture();
        CancelDrag();
        if (_shell != null)
        {
            if (_shell.Root != null)
            {
                _shell.Root.SetActive(false);
                Object.Destroy(_shell.Root);
            }
            _shell = null;
        }
        _rail = null;
        _rows.Clear();
        _activeRow = null;
        _scroll = 0f;
        _hostNotice = false;
        _shown = false;
        _visSignature = int.MinValue;
        _categorySignature = int.MinValue;
        _selectedCategoryKey = null;
        _scrollbarRoot = null;
        _scrollbarThumb = null;
        _scrollbarThumbImage = null;
    }

    private static void ClearChildren(RectTransform parent)
    {
        for (int i = parent.childCount - 1; i >= 0; i--)
        {
            var child = parent.GetChild(i).gameObject;
            child.SetActive(false);
            Object.Destroy(child);
        }
    }

    private static void RebuildRows(bool resetScroll = false)
    {
        if (_shell == null || _rail == null) return;
        if (RefreshCategoriesIfChanged()) return;
        CancelDrag();
        ClearChildren(_shell.PaneRoot);
        _rows.Clear();
        int category = _rail.Selected;
        string categoryKey = CategoryKey(category, VoiceModRegistry.Tabs);
#if ANDROID
        if (resetScroll)
        {
            if (_selectedCategoryKey != null) _scrollByCategory[_selectedCategoryKey] = _scroll;
            _scrollByCategory.TryGetValue(categoryKey, out _scroll);
        }
#else
        if (resetScroll) _scroll = 0f;
#endif
        _selectedCategoryKey = categoryKey;
        var holders = CollectVisible(category);
        float y = 0f;
        if (category == 1)
        {
            _requirementHint = VoiceMembership.RequirementHint;
            var row = new VoiceUiKit.ToggleRow(() => VoiceMembership.RequirePerfectComms,
                required => VoiceMembership.TrySetRequired(required)) { Locked = _requirementHint.Length != 0 }
                .Build(_shell.PaneRoot, "Require Perfect Comms", _shell.PaneWidth, y, RowH,
                    "When off, players without the mod can join and use text chat. Installed versions must still match.");
            if (!row.Locked)
                row.WithReset(() => !VoiceMembership.RequirePerfectComms, () => VoiceMembership.TrySetRequired(true));
            row.ShowDescription(row.Locked ? _requirementHint : "Turn off to let players without the mod join.");
            _rows.Add(row);
            y -= RowH;
            AddDivider(y);
        }
        for (int i = 0; i < holders.Count; i++)
        {
            var holder = holders[i];
            float indent = DependencyIndent(holder);
            var (title, summary) = CaptionFor(holder);
            var row = BuildRow(holder, title, _shell.PaneRoot, _shell.PaneWidth - indent, y);
            if (row != null)
            {
                row.Root.sizeDelta = new Vector2(-indent, RowH);
                row.Root.anchoredPosition = new Vector2(indent * 0.5f, y);
                row.ShowDescription(summary);
                _rows.Add(row);
            }
            y -= RowH;
            if (i != holders.Count - 1) AddDivider(y);
        }

        void AddDivider(float offset)
        {
            var div = VoiceUiKit.Panel("Div", _shell!.PaneRoot, VoiceUiKit.Divider, false);
            div.rectTransform.Anchor(new Vector2(0f, 1f), Vector2.one, new Vector2(0.5f, 1f));
            div.rectTransform.sizeDelta = new Vector2(-2f * VoiceUiKit.Row.EdgePad, 1.5f);
            div.rectTransform.anchoredPosition = new Vector2(0f, offset + 1f);
        }
        if (_rows.Count == 0)
        {
            var empty = VoiceUiKit.Text("NoVisibleRules", _shell.PaneRoot,
                "No rules available\n<size=80%>This category has no visible voice options right now.</size>",
                EmptySize, VoiceUiKit.TextMuted, TMPro.TextAlignmentOptions.Center);
            empty.enableWordWrapping = true;
            empty.rectTransform.Anchor(new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f));
            empty.rectTransform.sizeDelta = new Vector2(-48f, 120f);
            empty.rectTransform.anchoredPosition = new Vector2(-12f, -48f);
            y = -176f;
        }
        _contentHeight = -y;
        _scroll = Mathf.Clamp(_scroll, 0f, MaxScroll());
        _smoothScroll.Cancel(_scroll);
        _shell.PaneRoot.anchoredPosition = new Vector2(0f, _scroll);
        UpdateScrollbarVisual();
        _visSignature = Signature(holders);
    }

    private static VoiceUiKit.Row? BuildRow(OptionHolder holder, string title, RectTransform parent, float paneW, float y)
    {
        switch (holder)
        {
            case ToggleHolder t:
                return new VoiceUiKit.ToggleRow(() => t.Value, v => t.Value = v)
                    .Build(parent, title, paneW, y, RowH, t.HelpText)
                    .WithReset(() => t.Value != t.DefaultValue, () => t.Value = t.DefaultValue);
            case ModToggleHolder mt:
                return new VoiceUiKit.ToggleRow(() => mt.Value, v => mt.Value = v)
                    .Build(parent, title, paneW, y, RowH, mt.HelpText)
                    .WithReset(() => mt.Value != mt.DefaultValue, () => mt.Value = mt.DefaultValue);
            case EnumHolder e:
                return new VoiceUiKit.StepperRow(
                    () => e.Value,
                    i => e.Value = i,
                    () => e.Labels.Length,
                    i => e.Labels[Mathf.Clamp(i, 0, e.Labels.Length - 1)])
                    .Build(parent, title, paneW, y, RowH, e.HelpText)
                    .WithReset(() => e.Value != e.DefaultValue, () => e.Value = e.DefaultValue);
            case ModEnumHolder me:
                return new VoiceUiKit.StepperRow(
                    () => me.Value,
                    i => me.Value = i,
                    () => me.Labels.Length,
                    i => me.Labels[Mathf.Clamp(i, 0, me.Labels.Length - 1)])
                    .Build(parent, title, paneW, y, RowH, me.HelpText)
                    .WithReset(() => me.Value != me.DefaultValue, () => me.Value = me.DefaultValue);
            case NumberHolder n:
                return new VoiceUiKit.SliderRow(
                    () => n.Value, v => n.Value = v, n.Min, n.Max,
                    v => v.ToString(n.Format, CultureInfo.InvariantCulture))
                    .Build(parent, title, paneW, y, RowH, n.HelpText)
                    .WithReset(() => n.Value != n.DefaultValue, () => n.Value = n.DefaultValue);
            case ModNumberHolder mn:
                return new VoiceUiKit.SliderRow(
                    () => mn.Value, v => mn.Value = v, mn.Min, mn.Max,
                    v => v.ToString(mn.Format, CultureInfo.InvariantCulture))
                    .Build(parent, title, paneW, y, RowH, mn.HelpText)
                    .WithReset(() => mn.Value != mn.DefaultValue, () => mn.Value = mn.DefaultValue);
        }
        return null;
    }

    private static float DependencyIndent(OptionHolder holder)
    {
        var g = VoiceChatGameOptions.Instance;
        if (holder == g.TeamRadioInTasks) return 40f;
        return holder == g.GracePeriodSeconds || holder == g.MeetingOnlyImpostorChat ||
            holder == g.OnlyMeetingOrLobbyAffectsGhosts || holder == g.ImpostorsTalkAcrossDeathInMeetings ||
            holder == g.TeamRadioImpostors || holder == g.TeamRadioInMeetings ? 24f : 0f;
    }

    private static (string Title, string? Summary) CaptionFor(OptionHolder holder)
    {
        var g = VoiceChatGameOptions.Instance;
        if (holder == g.PublicVoiceLobby) return ("Public voice lobby", "List this lobby in the Perfect Comms browser.");
        if (holder == g.MaxChatDistance) return ("Max distance", "How far voices travel during tasks.");
        if (holder == g.FalloffMode) return ("Voice falloff", "How voices fade as players move apart.");
        if (holder == g.WallsBlockSound) return ("Walls block audio", "Apply the wall effect to nearby voices.");
        if (holder == g.OcclusionMode) return ("Wall effect", "What you hear through walls and doors.");
        if (holder == g.OnlyHearInSight) return ("Visible players only", "Only hear nearby players you can see.");
        if (holder == g.CameraCanHear) return ("Hear through cameras", "Listen near the camera you're watching.");
        if (holder == g.GracePeriodEnabled) return ("Meeting floor grace period", "Let the caller speak first without interruption.");
        if (holder == g.GracePeriodSeconds) return ("Grace period seconds", "How long the caller speaks alone.");
        if (holder == g.OnlyMeetingOrLobby) return ("Meetings/lobby only", "Mute living players during tasks.");
        if (holder == g.OnlyMeetingOrLobbyAffectsGhosts) return ("Ghosts also meeting/lobby only", "Apply the same restriction to ghosts.");
        if (holder == g.MeetingOnlyImpostorChat) return ("Meeting only - impostor chat", "Impostors can talk during tasks. Ghosts and spectators can listen.");
        if (holder == g.OnlyGhostsCanTalk) return ("Only ghosts can talk/hear", "Limit voice chat to ghosts during tasks.");
        if (holder == g.GhostsHearLivingDuringTasks) return ("Ghosts hear living during tasks", "Ghosts can hear nearby living players even when living chat is off.");
        if (holder == g.GhostsHearEachOtherUnlimited) return ("Ghosts hear each other anywhere", "Remove the distance limit between ghosts.");
        if (holder == g.ImpostorHearGhosts) return ("Impostors hear dead", "Living impostors can hear ghosts who can speak.");
        if (holder == g.ImpostorsTalkAcrossDeath) return ("Impostors talk across death", "Dead impostors can reply in impostor chat and on the radio.");
        if (holder == g.ImpostorsTalkAcrossDeathInMeetings) return ("Impostors talk across death in meetings", "Hold radio for impostor chat. Ghosts and spectators can listen.");
        if (holder == g.HearInVent) return ("Hear impostors in vents", "Hear nearby impostors while they're in a vent.");
        if (holder == g.VentPrivateChat) return ("Private talk in vents", "Only players in vents can hear vented players.");
        if (holder == g.CommsSabDisables) return ("Comms sabotage disables voice", "Mute normal voice chat until Comms is fixed.");
        if (holder == g.TeamRadio) return ("Team radio", "Allow private channels for teams and roles.");
        if (holder == g.TeamRadioImpostors) return ("Impostor radio", "Give impostors a private channel.");
        if (holder == g.TeamRadioInMeetings) return ("Radio in meetings", "Allow team radio during meetings.");
        if (holder == g.TeamRadioInTasks) return ("Radio during tasks", "Allow team radio outside meetings.");
        return (holder.Label, null);
    }

    private static List<OptionHolder> CollectVisible(int cat)
    {
        var all = CategoryHolders(cat);
        var list = new List<OptionHolder>();
        foreach (var h in all)
            if (h != null && h.IsVisible) list.Add(h);
        return list;
    }

    private static List<OptionHolder> CategoryHolders(int cat)
    {
        var g = VoiceChatGameOptions.Instance;
        return cat switch
        {
            0 => new List<OptionHolder>
            {
                g.MaxChatDistance, g.FalloffMode, g.WallsBlockSound, g.OcclusionMode,
                g.OnlyHearInSight, g.CameraCanHear
            },
            1 => new List<OptionHolder>
            {
                g.PublicVoiceLobby
            },
            2 => new List<OptionHolder>
            {
                g.GracePeriodEnabled, g.GracePeriodSeconds,
                g.OnlyMeetingOrLobby, g.MeetingOnlyImpostorChat, g.OnlyMeetingOrLobbyAffectsGhosts,
                g.OnlyGhostsCanTalk, g.GhostsHearLivingDuringTasks, g.GhostsHearEachOtherUnlimited, g.ImpostorHearGhosts,
                g.ImpostorsTalkAcrossDeath, g.ImpostorsTalkAcrossDeathInMeetings,
                g.HearInVent, g.VentPrivateChat, g.CommsSabDisables
            },
            3 => new List<OptionHolder>
            {
                g.TeamRadio, g.TeamRadioImpostors,
                g.TeamRadioInMeetings, g.TeamRadioInTasks
            },
            // Registered mod tabs start immediately after the currently visible built-in tabs.
            _ => VoiceModRegistry.HoldersForTab(cat - BuiltInCategoryCount)
        };
    }

    private static int Signature(List<OptionHolder> holders)
    {
        int sig = holders.Count;
        for (int i = 0; i < holders.Count; i++) sig = sig * 31 + holders[i].Label.GetHashCode();
        return sig;
    }

    public static void Tick()
    {
        if (_shell == null) return;
        if (_shell.Root == null) { Destroy(); return; }
        if (!_shown) return;

        // Host migration can occur without a scene change. Revoke editing immediately instead of
        // leaving a stale host panel capable of mutating local options after authority moved.
        if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost)
        {
            RevokeForHostAuthorityChange(newHostClientId: -1, localClientId: -1);
            return;
        }

        if (!VoiceUiKit.RebindRow.IsCapturing && Input.GetKeyDown(KeyCode.Escape))
        {
            VoiceUiKit.SwallowClick();
            Hide();
            return;
        }

        float dt = Time.unscaledDeltaTime;
        if (_animT < 1f)
            _animT = Mathf.Min(1f, _animT + dt / 0.22f);
        ApplyOpenAnim();

        _shell.TickHeader();
        if (_shell == null || !_shown) return;
        if (_hostNotice) return;

        _rail!.Tick();
        bool pointerConsumed = HandleScroll();
        UpdateSmoothScroll();
        HandleInput(pointerConsumed);
        for (int i = 0; i < _rows.Count; i++) _rows[i].Tick(dt);

        if (Time.frameCount % 20 == 0) RefreshVisibilityIfChanged();
    }

    private static void RefreshVisibilityIfChanged()
    {
        if (_rail == null) return;
        if (RefreshCategoriesIfChanged()) return;
        var holders = CollectVisible(_rail.Selected);
        if (Signature(holders) == _visSignature &&
            (_rail.Selected != 1 || _requirementHint == VoiceMembership.RequirementHint)) return;
        RebuildRows();
    }

    private static bool RefreshCategoriesIfChanged()
    {
        if (CategorySignature() == _categorySignature) return false;
        BuildContent(_selectedCategoryKey);
        return true;
    }

    // Mod tabs are keyed by mod id so a selection survives tabs being added or removed around it.
    internal static string CategoryKey(int index, IReadOnlyList<(string ModId, string Label)> tabs)
        => index < BuiltInCategoryCount
            ? "builtin:" + BuiltInCategories[index]
            : "mod:" + tabs[index - BuiltInCategoryCount].ModId;

    /// <summary>Rail index for <paramref name="key"/>, or -1 when that category no longer exists.</summary>
    internal static int ResolveCategoryIndex(string? key, IReadOnlyList<(string ModId, string Label)> tabs)
    {
        if (key == null) return -1;
        for (int i = 0; i < BuiltInCategoryCount + tabs.Count; i++)
            if (string.Equals(CategoryKey(i, tabs), key, System.StringComparison.Ordinal)) return i;
        return -1;
    }

    private static int CategorySignature()
    {
        var tabs = VoiceModRegistry.Tabs;
        int signature = tabs.Count;
        for (int i = 0; i < tabs.Count; i++)
        {
            signature = signature * 31 + tabs[i].ModId.GetHashCode();
            signature = signature * 31 + tabs[i].Label.GetHashCode();
        }
        return signature;
    }

    private static void ApplyOpenAnim()
    {
        if (_shell == null) return;
#if ANDROID
        float fit = VoiceUiKit.MobileFit(PanelW, PanelH);
#else
        Rect canvas = VoiceUiKit.CanvasRect.rect;
        float fit = Mathf.Min(1f,
            Mathf.Min(Mathf.Max(0f, canvas.width - 64f) / PanelW,
                Mathf.Max(0f, canvas.height - 64f) / PanelH));
#endif
        float scale = fit * Mathf.Min(1f, VoiceUiKit.AppearScale(_animT));
        _shell.RootRect.localScale = new Vector3(scale, scale, 1f);
        _shell.SetLayoutOffset(Vector2.zero);
        _shell.Group.alpha = Mathf.Clamp01(_animT / 0.6f);
    }

    private static float MaxScroll()
        => _shell == null ? 0f : VoiceSettingsScrollPolicy.MaxScroll(_contentHeight, _shell.PaneClip.rect.height);

    private static void BuildScrollbar()
    {
        if (_shell == null) return;
        _scrollbarRoot = VoiceUiKit.Rect("HostScrollbar", _shell.PaneClip);
        _scrollbarRoot.Anchor(new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0.5f, 0.5f));
        _scrollbarRoot.sizeDelta = new Vector2(18f, -16f);
        _scrollbarRoot.anchoredPosition = new Vector2(-9f, 0f);
        var track = VoiceUiKit.Panel("ScrollbarTrack", _scrollbarRoot, VoiceUiKit.ControlBg, true, true);
        track.rectTransform.Anchor(new Vector2(0.5f, 0f), new Vector2(0.5f, 1f), new Vector2(0.5f, 0.5f));
        track.rectTransform.sizeDelta = new Vector2(4f, -4f);
        _scrollbarThumb = VoiceUiKit.Rect("ScrollbarThumbHit", _scrollbarRoot);
        _scrollbarThumb.Anchor(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f));
        _scrollbarThumbImage = VoiceUiKit.Panel("ScrollbarThumb", _scrollbarThumb, VoiceUiKit.TextMuted, true, true);
        _scrollbarThumbImage.rectTransform.Anchor(new Vector2(0.5f, 0f), new Vector2(0.5f, 1f), new Vector2(0.5f, 0.5f));
        _scrollbarThumbImage.rectTransform.sizeDelta = new Vector2(7f, -2f);
        _scrollbarRoot.SetAsLastSibling();
    }

    private static void UpdateScrollbarVisual()
    {
        if (_shell == null || _scrollbarRoot == null || _scrollbarThumb == null) return;
        float maxScroll = MaxScroll();
        bool visible = maxScroll > 0.5f;
        if (_scrollbarRoot.gameObject.activeSelf != visible)
            _scrollbarRoot.gameObject.SetActive(visible);
        if (!visible)
        {
            _scrollbarDragging = false;
            return;
        }
        float trackHeight = Mathf.Max(1f, _scrollbarRoot.rect.height);
        float thumbHeight = VoiceSettingsScrollPolicy.ThumbHeight(trackHeight,
            _shell.PaneClip.rect.height, _contentHeight, 30f);
        _scrollbarThumb.sizeDelta = new Vector2(18f, thumbHeight);
        _scrollbarThumb.anchoredPosition = new Vector2(0f,
            -VoiceSettingsScrollPolicy.ThumbTopFromScroll(_scroll, maxScroll, trackHeight, thumbHeight));
        if (_scrollbarThumbImage != null)
            _scrollbarThumbImage.color = _scrollbarDragging ? VoiceUiKit.Accent
                : VoiceUiKit.Contains(_scrollbarRoot) ? VoiceUiKit.TextPrimary : VoiceUiKit.TextMuted;
    }

    private static bool HandleScroll()
    {
        if (_shell == null || _scrollbarRoot == null || _scrollbarThumb == null) return false;
        bool consumed = false;
        if (!VoiceUiKit.PointerHeld) _scrollbarDragging = false;
#if ANDROID
        if (VoiceUiKit.ScrollTouch(_shell.PaneClip, ref _scroll, MaxScroll()))
        {
            _smoothScroll.Cancel(_scroll);
            return true;
        }
#endif
        if (MaxScroll() > 0f && _activeRow == null)
        {
            if (VoiceUiKit.PointerDown && VoiceUiKit.Contains(_scrollbarRoot) &&
                VoiceUiKit.LocalPoint(_scrollbarRoot, out var down))
            {
                float fromTop = _scrollbarRoot.rect.yMax - down.y;
                _scrollbarDragOffset = VoiceUiKit.Contains(_scrollbarThumb)
                    ? fromTop + _scrollbarThumb.anchoredPosition.y
                    : _scrollbarThumb.rect.height * 0.5f;
                _scrollbarDragging = true;
            }
            if (_scrollbarDragging && VoiceUiKit.LocalPoint(_scrollbarRoot, out var pointer))
            {
                _scroll = VoiceSettingsScrollPolicy.ScrollFromThumbTop(
                    _scrollbarRoot.rect.yMax - pointer.y - _scrollbarDragOffset,
                    MaxScroll(), _scrollbarRoot.rect.height, _scrollbarThumb.rect.height);
                _smoothScroll.Cancel(_scroll);
                consumed = true;
            }
            else if (VoiceUiKit.Contains(_shell.PaneClip))
            {
                if (VoiceUiKit.RowDown) _smoothScroll.Cancel(_scroll);
                else if (Mathf.Abs(Input.mouseScrollDelta.y) > 0.01f)
                    _smoothScroll.Scroll(_scroll, -Input.mouseScrollDelta.y * RowH, MaxScroll());
            }
        }
        return consumed;
    }

    private static void UpdateSmoothScroll()
    {
        if (_shell == null) return;
        _scroll = _smoothScroll.Step(_scroll, MaxScroll(), Time.unscaledDeltaTime);
        _shell.PaneRoot.anchoredPosition = new Vector2(0f, _scroll);
        UpdateScrollbarVisual();
    }

    private static void CancelDrag()
    {
        _shell?.CancelDrag();
        _rail?.CancelDrag();
        _activeRow?.OnMouseUp();
        _activeRow = null;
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
                else if (VoiceUiKit.PointerDown) RefreshVisibilityIfChanged();
                break;
            }
        }
        else if (_activeRow != null)
        {
            _activeRow.OnMouseDrag();
        }
    }
}
