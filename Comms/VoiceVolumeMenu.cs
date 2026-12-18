using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using Object = UnityEngine.Object;

namespace VoiceChatPlugin.VoiceChat;

public static class VoiceVolumeMenu
{
#if ANDROID
    private const float PanelW = 1280f;
    private const float PanelH = 764f;
    private const float RowH = 112f;
    private const float ScrollbarWidth = 44f;
    private const string DragHint = "Drag to adjust. Tap the reset arrow for 100%.";
#else
    private const float PanelW = 1032f;
    private const float PanelH = 804f;
    private const float RowH = 100f;
    private const float ScrollbarWidth = 28f;
    private const string DragHint = "Drag or use arrow keys. Click the reset arrow for 100%.";
#endif
    private const float TopPad = 8f;
    private const float RosterWidth = PanelW - 56f - ScrollbarWidth;
    private const string KeyHint = "Up/down: player     Left/right: volume     Backspace: reset";
    private const float VMin = 0f;
    private const float VMax = 2f;

    private static VoiceUiKit.PanelShell? _shell;
    private static readonly List<VoiceUiKit.PlayerVolumeRow> _rows = new();
    private static VoiceUiKit.PlayerVolumeRow? _activeRow;
    private static List<PlayerEntry>? _players;
    private static TMPro.TextMeshProUGUI? _description;
    private static TMPro.TextMeshProUGUI? _range;
    private static int _focusedIndex = -1;
    private static float _scroll;
    private static readonly VoiceSettingsScrollPolicy.SmoothScroller _smoothScroll = new();
    private static float _contentHeight;
    private static float _animT;
    private static int _rosterSignature;
    private static int _openedFrame;
    private static bool _shown;
    private static RectTransform? _scrollbarRoot;
    private static RectTransform? _scrollbarThumb;
    private static UnityEngine.UI.Image? _scrollbarThumbImage;
    private static bool _scrollbarDragging;
    private static float _scrollbarDragOffset;

    private static readonly Dictionary<string, float> _savedVolumes = new(StringComparer.OrdinalIgnoreCase);
    private static bool _savedVolumesLoaded;

    private static bool ShellAlive => _shell != null && _shell.Root != null;
    public static bool IsOpen => ShellAlive && _shown;

    public static void Toggle()
    {
        if (_shown) Hide();
        else Show();
    }

    public static void Show()
    {
        var privacyPhase = VoiceSceneState.ResolvePhase();
        var privacy = VoiceIdentityPrivacyRuntime.Current(
            VoiceOverlayState.Current(VoiceChatRoom.Current),
            privacyPhase);
        if (privacy.HideAllForViewer || privacy.DimAll)
            return;

        VoiceSettingsPanel.ForceClose();
        HostSettingsPanel.ForceClose();
        VoiceLobbyBrowserUi.ForceClose();
        CancelDrag();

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
#if ANDROID
        _smoothScroll.Cancel(_scroll);
#endif
        _shell.PaneRoot.anchoredPosition = Vector2.zero;
        _animT = 0f;
        ApplyOpenAnim();
        _shown = true;
        _openedFrame = Time.frameCount;
        VoiceChatPatches.ReleaseHeldTransmitInputs();

        if (!rebuilt) RebuildRows();

        VoiceUiKit.RaiseAbove(_shell.RootRect);
    }

    public static void Hide()
    {
        _shown = false;
        _animT = 0f;
        CancelDrag();
        if (_shell != null && _shell.Root != null)
        {
            _shell.Group.alpha = 0f;
            _shell.Group.interactable = false;
            _shell.Group.blocksRaycasts = false;
            _shell.Root.SetActive(false);
        }
    }

    public static void ForceClose() => Hide();

    private static void HeaderClose()
    {
        VoiceUiKit.SwallowClick();
        Hide();
    }

    private static void Build()
    {
        _shell = new VoiceUiKit.PanelShell("VC_VolumeMenu", "Player volumes", PanelW, PanelH,
            HeaderClose, rail: false, backdrop: false, subtitle: "Player volumes");

        var scope = VoiceUiKit.Text("PersonalMixScope", _shell.HeaderRect, "Only changes what you hear", 24f,
            VoiceUiKit.TextMuted, TMPro.TextAlignmentOptions.Right);
        scope.rectTransform.Anchor(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f));
        scope.rectTransform.sizeDelta = new Vector2(380f, 44f);
        scope.rectTransform.anchoredPosition = new Vector2(-120f, 0f);

        _description = VoiceUiKit.Text("MixDescription", _shell.RootRect, DragHint, 24f,
            VoiceUiKit.TextPrimary, TMPro.TextAlignmentOptions.Left);
        _description.rectTransform.Anchor(new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 1f));
        _description.rectTransform.sizeDelta = new Vector2(-260f, 44f);
        _description.rectTransform.anchoredPosition = new Vector2(32f, -106f);
        _range = VoiceUiKit.Text("VolumeRange", _shell.RootRect, "0% to 200%", 23f,
            VoiceUiKit.TextMuted, TMPro.TextAlignmentOptions.Right);
        _range.rectTransform.Anchor(new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f));
        _range.rectTransform.sizeDelta = new Vector2(172f, 44f);
        _range.rectTransform.anchoredPosition = new Vector2(-32f, -106f);
        _shell.PaneClip.offsetMin = new Vector2(28f, 24f);
        _shell.PaneClip.offsetMax = new Vector2(-28f, -160f);
        _shell.PaneRoot.Anchor(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f));
        _shell.PaneRoot.sizeDelta = new Vector2(RosterWidth, 0f);
        BuildScrollbar();
        RebuildRows();
    }

    private static void Destroy()
    {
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
        _rows.Clear();
        _players = null;
        _description = null;
        _range = null;
        _focusedIndex = -1;
        _scrollbarRoot = null;
        _scrollbarThumb = null;
        _scrollbarThumbImage = null;
        _scroll = 0f;
        _shown = false;
        _rosterSignature = 0;
    }

    private static void RebuildRows(List<PlayerEntry>? players = null)
    {
        if (_shell == null) return;
        int anchorIndex = _rows.Count == 0 ? -1
            : Mathf.Clamp(Mathf.FloorToInt(Mathf.Max(0f, _scroll - TopPad) / RowH), 0, _rows.Count - 1);
        byte anchorPlayerId = anchorIndex < 0 ? byte.MaxValue : _rows[anchorIndex].PlayerId;
        float anchorOffset = anchorIndex < 0 ? 0f : _scroll - anchorIndex * RowH;
        CancelDrag();
        for (int i = _shell.PaneRoot.childCount - 1; i >= 0; i--)
        {
            var child = _shell.PaneRoot.GetChild(i).gameObject;
            child.SetActive(false);
            Object.Destroy(child);
        }
        _rows.Clear();

        players ??= CollectPlayers();
        _players = players;
        _focusedIndex = -1;
        _rosterSignature = ComputeRosterSignature(players);
        if (_range != null) _range.gameObject.SetActive(players.Count > 0);
        if (_description != null)
        {
            _description.gameObject.SetActive(players.Count > 0);
            _description.text = DragHint;
        }

        float y = -TopPad;
        for (int i = 0; i < players.Count; i++)
        {
            var entry = players[i];
            entry.Volume = GetSavedVolume(entry);
            var pc = FindPlayerControl(entry.PlayerId);
            entry.ClientId = pc?.Data?.ClientId ?? -1;

            var row = new VoiceUiKit.PlayerVolumeRow(
                () => entry.Volume,
                v => entry.Volume = ApplyVolume(entry, v, persist: false),
                () => SaveVolume(entry, entry.Volume),
                pc, VMin, VMax)
                .Build(_shell.PaneRoot, entry.Name, RosterWidth, y, RowH);
            row.PlayerId = entry.PlayerId;
            _rows.Add(row);
            if (entry.PlayerId == anchorPlayerId)
                _scroll = i * RowH + anchorOffset;
            y -= RowH;
        }

        _contentHeight = players.Count == 0 ? 0f : -y + TopPad;
        ApplyScroll();

        if (players.Count == 0)
        {
            float emptyTop = _shell.PaneClip.rect.height * 0.5f - 74f;
            var empty = VoiceUiKit.Text("Empty", _shell.PaneRoot, "No other players yet", 30f,
                VoiceUiKit.TextPrimary, TMPro.TextAlignmentOptions.Center, TMPro.FontStyles.Bold);
            empty.rectTransform.Anchor(new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f));
            empty.rectTransform.sizeDelta = new Vector2(0f, 40f);
            empty.rectTransform.anchoredPosition = new Vector2(0f, -emptyTop);
            var emptyNote = VoiceUiKit.Text("EmptyNote", _shell.PaneRoot,
                "Volume controls appear here when someone joins.", 24f,
                VoiceUiKit.TextMuted, TMPro.TextAlignmentOptions.Center);
            emptyNote.rectTransform.Anchor(new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f));
            emptyNote.rectTransform.sizeDelta = new Vector2(0f, 40f);
            emptyNote.rectTransform.anchoredPosition = new Vector2(0f, -emptyTop - 48f);
        }
    }

    public static void Tick()
    {
        if (_shell == null) return;
        if (_shell.Root == null) { Destroy(); return; }
        if (!_shown) return;

        var privacyPhase = VoiceSceneState.ResolvePhase();
        var privacy = VoiceIdentityPrivacyRuntime.Current(
            VoiceOverlayState.Current(VoiceChatRoom.Current),
            privacyPhase);
        if (privacy.HideAllForViewer || privacy.DimAll)
        {
            FeedMeters(privacy, privacyPhase);
            Hide();
            return;
        }
        if (Time.frameCount == _openedFrame) return;

        if (Input.GetKeyDown(KeyCode.Escape))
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
        bool pointerConsumed = HandleScroll();
        _scroll = _smoothScroll.Step(_scroll, MaxScroll(), dt);
        if (pointerConsumed || VoiceUiKit.RowDown || _activeRow != null || Input.mouseScrollDelta.y != 0f)
        {
            if (_focusedIndex >= 0 && _description != null) _description.text = DragHint;
            _focusedIndex = -1;
        }
        else HandleKeyboard();
        ApplyScroll();
        HandleInput(pointerConsumed);

        FeedMeters(privacy, privacyPhase);
        for (int i = 0; i < _rows.Count; i++) _rows[i].Tick(dt);
        if (_focusedIndex >= 0 && _rows[_focusedIndex].Hover is { } highlight)
            highlight.color = VoiceUiKit.AccentFaint;

        if (Time.frameCount % 30 == 0) RefreshRosterIfChanged();
    }

    internal static void HidePrivateRoutes(Span<bool> hidden, VoiceIdentityPrivacyResolution identity)
    {
        if (identity.Decision == VoiceIdentityPrivacyDecision.Normal &&
            identity.PresentationPlayerId == identity.SourcePlayerId) return;
        hidden[identity.SourcePlayerId] = true;
        if (identity.PresentationPlayerId is byte target) hidden[target] = true;
    }

    private static void FeedMeters(
        VoiceIdentityPrivacyFrame privacy,
        VoiceGamePhase privacyPhase)
    {
        if (_rows.Count == 0) return;
        if (privacy.HideAllForViewer || privacy.DimAll)
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                _rows[i].SetRoute(string.Empty);
                _rows[i].ClearLevelImmediately();
            }
            return;
        }

        var speakers = privacy.Speakers;
        var snapshot = VoiceChatRoom.Current?.CurrentSnapshot;
        Span<bool> hidden = stackalloc bool[256];
        hidden.Clear();
        foreach (var row in _rows)
            HidePrivateRoutes(hidden, VoiceIdentityPrivacyRuntime.Peek(row.PlayerId, privacyPhase));
        for (int i = 0; i < speakers.Count; i++)
        {
            var speaker = speakers[i];
            if (speaker.SourcePlayerId == speaker.PresentationPlayerId) continue;
            hidden[speaker.SourcePlayerId] = hidden[speaker.PresentationPlayerId] = true;
        }
        for (int i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            var entry = _players![i];
            int clientId = entry.ClientId;
            bool snapForPrivacy = VoiceIdentityPrivacyRuntime.ShouldSnapPresentation(row.PlayerId);
            bool showRoute = !hidden[row.PlayerId] && !snapForPrivacy && clientId >= 0
                && snapshot != null && !snapshot.RoutingRosterRetained
                && snapshot.TryGetPlayer(row.PlayerId, out var player)
                && !player.Disconnected && !player.IsDummy && !player.IsLocal
                && player.ClientId == clientId && player.PlayerName == entry.Name
                && VoiceMembership.CanExchangeVoice(clientId);
            row.SetRoute(showRoute ? VoicePeerPaths.Label(clientId) : string.Empty);
            float level = 0f;
            bool speaking = false;
            for (int j = 0; j < speakers.Count; j++)
            {
                var speaker = speakers[j];
                if (speaker.PresentationPlayerId == row.PlayerId)
                {
                    level = speaker.Level;
                    speaking = true;
                    break;
                }
            }
            if (speaking)
            {
                row.SetLevel(level, true);
                continue;
            }

            // Preserve the ordinary release animation when a speaker merely stops talking. If a
            // visible identity became concealed or was remapped, snap the stale meter off instead.
            // A currently active alias collision is protected by the speaking branch above.
            if (snapForPrivacy || hidden[row.PlayerId])
                row.ClearLevelImmediately();
            else
                row.SetLevel(0f, false);
        }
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
        float scale = fit * Mathf.Lerp(0.96f, 1f, 1f - Mathf.Pow(1f - _animT, 3f));
        _shell.RootRect.localScale = new Vector3(scale, scale, 1f);
        _shell.SetLayoutOffset(Vector2.zero);
        _shell.Group.alpha = Mathf.Clamp01(_animT / 0.6f);
    }

    private static float MaxScroll()
        => _shell == null ? 0f
            : VoiceSettingsScrollPolicy.MaxScroll(_contentHeight, _shell.PaneClip.rect.height);

    private static void ApplyScroll()
    {
        if (_shell == null) return;
        _scroll = Mathf.Clamp(_scroll, 0f, MaxScroll());
        _shell.PaneRoot.anchoredPosition = new Vector2(0f, _scroll);
        UpdateScrollbarVisual();
    }

    private static void BuildScrollbar()
    {
        if (_shell == null) return;
        _scrollbarRoot = VoiceUiKit.Rect("MixerScrollbar", _shell.PaneClip);
        _scrollbarRoot.Anchor(new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0.5f, 0.5f));
        _scrollbarRoot.sizeDelta = new Vector2(ScrollbarWidth, -16f);
        _scrollbarRoot.anchoredPosition = new Vector2(-ScrollbarWidth * 0.5f, 0f);
        var track = VoiceUiKit.Panel("ScrollbarTrack", _scrollbarRoot, VoiceUiKit.TrackBg, true, true);
        track.rectTransform.Anchor(new Vector2(0.5f, 0f), new Vector2(0.5f, 1f), new Vector2(0.5f, 0.5f));
        track.rectTransform.sizeDelta = new Vector2(4f, -4f);
        _scrollbarThumb = VoiceUiKit.Rect("ScrollbarThumbHit", _scrollbarRoot);
        _scrollbarThumb.Anchor(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f));
        _scrollbarThumbImage = VoiceUiKit.Panel("ScrollbarThumb", _scrollbarThumb, VoiceUiKit.TextMuted, true, true);
        _scrollbarThumbImage.rectTransform.Anchor(new Vector2(0.5f, 0f), new Vector2(0.5f, 1f), new Vector2(0.5f, 0.5f));
        _scrollbarThumbImage.rectTransform.sizeDelta = new Vector2(8f, -2f);
        _scrollbarRoot.SetAsLastSibling();
    }

    private static void UpdateScrollbarVisual()
    {
        if (_shell == null || _scrollbarRoot == null || _scrollbarThumb == null) return;
        float maxScroll = MaxScroll();
        bool visible = maxScroll > 0.5f;
        _scrollbarRoot.gameObject.SetActive(visible);
        if (!visible)
        {
            _scrollbarDragging = false;
            return;
        }
        float trackHeight = Mathf.Max(1f, _scrollbarRoot.rect.height);
        float thumbHeight = VoiceSettingsScrollPolicy.ThumbHeight(
            trackHeight, _shell.PaneClip.rect.height, _contentHeight, 72f);
        _scrollbarThumb.sizeDelta = new Vector2(ScrollbarWidth, thumbHeight);
        _scrollbarThumb.anchoredPosition = new Vector2(0f,
            -VoiceSettingsScrollPolicy.ThumbTopFromScroll(_scroll, maxScroll, trackHeight, thumbHeight));
        if (_scrollbarThumbImage != null)
            _scrollbarThumbImage.color = _scrollbarDragging ? VoiceUiKit.Accent
                : VoiceUiKit.Contains(_shell.PaneClip) && VoiceUiKit.Contains(_scrollbarRoot)
                    ? VoiceUiKit.TextPrimary : VoiceUiKit.TextMuted;
    }

    private static bool HandleScroll()
    {
        if (_shell == null || _scrollbarRoot == null || _scrollbarThumb == null) return false;
        if (!VoiceUiKit.PointerHeld) _scrollbarDragging = false;
#if ANDROID
        if (VoiceUiKit.ScrollTouch(_shell.PaneClip, ref _scroll, MaxScroll()))
        {
            _smoothScroll.Cancel(_scroll);
            return true;
        }
#endif
        bool consumed = _scrollbarDragging;
        bool insideClip = VoiceUiKit.Contains(_shell.PaneClip);
        if (MaxScroll() > 0f && _activeRow == null && PointerReachesList(insideClip, _scrollbarDragging))
        {
            if (insideClip && VoiceUiKit.PointerDown && VoiceUiKit.Contains(_scrollbarRoot)
                && VoiceUiKit.LocalPoint(_scrollbarRoot, out var down))
            {
                float fromTop = _scrollbarRoot.rect.yMax - down.y;
                _scrollbarDragOffset = VoiceUiKit.Contains(_scrollbarThumb)
                    ? fromTop + _scrollbarThumb.anchoredPosition.y
                    : _scrollbarThumb.rect.height * 0.5f;
                _scrollbarDragging = true;
                VoiceUiKit.RebindRow.CancelCaptureForExternalPointer();
                VoiceUiKit.SwallowClick();
            }
            if (_scrollbarDragging && VoiceUiKit.LocalPoint(_scrollbarRoot, out var pointer))
            {
                _scroll = VoiceSettingsScrollPolicy.ScrollFromThumbTop(
                    _scrollbarRoot.rect.yMax - pointer.y - _scrollbarDragOffset,
                    MaxScroll(), _scrollbarRoot.rect.height, _scrollbarThumb.rect.height);
                consumed = true;
            }
            else if (insideClip)
                _smoothScroll.Scroll(_scroll, -Input.mouseScrollDelta.y * RowH, MaxScroll());
        }
        return consumed;
    }

    private static void CancelDrag()
    {
        _shell?.CancelDrag();
        _activeRow?.OnMouseUp();
        _activeRow = null;
        _scrollbarDragging = false;
        _scrollbarDragOffset = 0f;
    }

    private static void HandleKeyboard()
    {
        if (_shell == null || _players == null || _players.Count == 0) return;
        float height = _shell.PaneClip.rect.height;
        int page = Mathf.Max(1, Mathf.FloorToInt((height - 2f * TopPad) / RowH));
        int first = Mathf.CeilToInt(_scroll / RowH);
        int index;
        if (Input.GetKeyDown(KeyCode.Home)) index = 0;
        else if (Input.GetKeyDown(KeyCode.End)) index = _players.Count - 1;
        else if (Input.GetKeyDown(KeyCode.DownArrow)) index = _focusedIndex < 0 ? first : _focusedIndex + 1;
        else if (Input.GetKeyDown(KeyCode.UpArrow)) index = _focusedIndex < 0 ? first + page - 1 : _focusedIndex - 1;
        else if (Input.GetKeyDown(KeyCode.PageDown)) index = (_focusedIndex < 0 ? first : _focusedIndex) + page;
        else if (Input.GetKeyDown(KeyCode.PageUp)) index = (_focusedIndex < 0 ? first : _focusedIndex) - page;
        else
        {
            if (_focusedIndex < 0) return;
            var player = _players[_focusedIndex];
            float volume;
            if (Input.GetKeyDown(KeyCode.RightArrow)) volume = Mathf.Min(VMax, player.Volume + 0.05f);
            else if (Input.GetKeyDown(KeyCode.LeftArrow)) volume = Mathf.Max(VMin, player.Volume - 0.05f);
            else if (Input.GetKeyDown(KeyCode.Backspace)) volume = 1f;
            else return;
            if (!Mathf.Approximately(volume, player.Volume))
                player.Volume = ApplyVolume(player, volume, persist: true);
            return;
        }

        _focusedIndex = Mathf.Clamp(index, 0, _players.Count - 1);
        if (_description != null) _description.text = KeyHint;
        float top = _focusedIndex * RowH;
        _scroll = Mathf.Clamp(_scroll, top + RowH + 2f * TopPad - height, top);
    }

    private static void HandleInput(bool pointerConsumed)
    {
        if (!VoiceUiKit.PointerHeld)
        {
            if (_activeRow != null) { _activeRow.OnMouseUp(); _activeRow = null; }
            return;
        }
        if (_shell == null) return;
        if (VoiceUiKit.RowDown)
        {
            if (pointerConsumed || !PointerReachesList(VoiceUiKit.Contains(_shell.PaneClip), dragActive: false)) return;
            for (int i = 0; i < _rows.Count; i++) _rows[i].OnMouseDown();
            _activeRow = FindDragging();
        }
        else if (_activeRow != null)
        {
            _activeRow.OnMouseDrag();
        }
    }

    // New presses and wheel input need the pointer over the list; a drag already in progress
    // follows the pointer anywhere until the button is released.
    internal static bool PointerReachesList(bool insideClip, bool dragActive)
        => insideClip || dragActive;

    private static VoiceUiKit.PlayerVolumeRow? FindDragging()
    {
        for (int i = 0; i < _rows.Count; i++)
            if (_rows[i].IsDragging) return _rows[i];
        return null;
    }

    private static void RefreshRosterIfChanged()
    {
        var players = CollectPlayers();
        if (ComputeRosterSignature(players) != _rosterSignature)
            RebuildRows(players);
        else if (_players != null)
            foreach (var entry in _players)
                entry.ClientId = FindPlayerControl(entry.PlayerId)?.Data?.ClientId ?? -1;
    }

    private static int ComputeRosterSignature(List<PlayerEntry> players)
    {
        int h = players.Count;
        for (int i = 0; i < players.Count; i++)
        {
            h = h * 31 + players[i].PlayerId;
            h = h * 31 + (players[i].Name?.GetHashCode() ?? 0);
        }
        return h;
    }

    private static float ApplyVolume(PlayerEntry entry, float v, bool persist)
    {
        v = Mathf.Clamp(v, VMin, VMax);
        if (persist) SaveVolume(entry, v);
        VoiceChatRoom.Current?.TrySetRemoteVolume(entry.PlayerId, entry.Name, v);
        return v;
    }

    private record PlayerEntry(byte PlayerId, string Name)
    {
        internal int ClientId;
        internal float Volume;
    }

    private static float GetSavedVolume(PlayerEntry entry)
        => TryGetSavedVolume(entry.Name, out float volume) ? volume : 1f;

    internal static bool TryGetSavedVolume(string playerName, out float volume)
    {
        EnsureSavedVolumesLoaded();
        string key = GetVolumeKey(playerName);
        if (key.Length > 0 && _savedVolumes.TryGetValue(key, out volume))
        {
            volume = Mathf.Clamp(volume, VMin, VMax);
            return true;
        }

        volume = 1f;
        return false;
    }

    private static void SaveVolume(PlayerEntry entry, float volume)
    {
        EnsureSavedVolumesLoaded();
        string key = GetVolumeKey(entry.Name);
        if (key.Length == 0) return;

        if (Mathf.Abs(volume - 1f) < 0.005f)
            _savedVolumes.Remove(key);
        else
            _savedVolumes[key] = Mathf.Clamp(volume, VMin, VMax);

        PersistSavedVolumes();
    }

    private static void EnsureSavedVolumesLoaded()
    {
        if (_savedVolumesLoaded) return;
        var settings = VoiceSettings.Instance;
        if (settings == null) return;

        _savedVolumesLoaded = true;
        _savedVolumes.Clear();

        string raw = settings.PerPlayerVolumes.Value;
        foreach (string part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int idx = part.LastIndexOf('=');
            if (idx <= 0 || idx >= part.Length - 1) continue;

            string key = Uri.UnescapeDataString(part[..idx]);
            if (float.TryParse(part[(idx + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out float value))
                _savedVolumes[GetVolumeKey(key)] = Mathf.Clamp(value, VMin, VMax);
        }
    }

    private static void PersistSavedVolumes()
    {
        var settings = VoiceSettings.Instance;
        if (settings == null) return;

        var parts = new List<string>();
        foreach (var kv in _savedVolumes)
        {
            string key = GetVolumeKey(kv.Key);
            if (key.Length == 0) continue;
            parts.Add($"{Uri.EscapeDataString(key)}={kv.Value.ToString("0.00", CultureInfo.InvariantCulture)}");
        }

        settings.PerPlayerVolumes.Value = string.Join(";", parts);
    }

    private static string GetVolumeKey(string name)
        => string.IsNullOrWhiteSpace(name) ? "" : name.Trim();

    private static List<PlayerEntry> CollectPlayers()
    {
        var list = new List<PlayerEntry>();
        if (AmongUsClient.Instance == null || !VoiceMembership.MediaEnabled) return list;

        var seen = new HashSet<byte>();
        if (VoiceChatRoom.Current != null)
            foreach (var c in VoiceChatRoom.Current.RemoteOverlayStates)
            {
                if (c.PlayerId == byte.MaxValue) continue;
                if (!seen.Add(c.PlayerId)) continue;
                list.Add(new PlayerEntry(c.PlayerId, c.PlayerName));
            }

        foreach (var pc in PlayerControl.AllPlayerControls)
        {
            if (pc == null || pc.Data == null) continue;
            if (pc == PlayerControl.LocalPlayer || !VoiceMembership.CanExchangeVoice(pc.Data.ClientId)) continue;
            if (!seen.Add(pc.PlayerId)) continue;
            list.Add(new PlayerEntry(pc.PlayerId, pc.Data.PlayerName));
        }

        var snapshot = VoiceChatRoom.Current?.CurrentSnapshot;
        if (snapshot != null)
            list.RemoveAll(e => !VoiceOverlayState.IsLiveRemoteSpeaker(e.PlayerId, snapshot));

        return list;
    }

    private static PlayerControl? FindPlayerControl(byte playerId)
    {
        foreach (var pc in PlayerControl.AllPlayerControls)
        {
            if (pc != null && pc.PlayerId == playerId) return pc;
        }
        return null;
    }
}
