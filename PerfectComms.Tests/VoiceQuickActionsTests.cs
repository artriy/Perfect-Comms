using VoiceChatPlugin.VoiceChat;
using Xunit;

public sealed class VoiceQuickActionsTests
{
    private static readonly VoiceHudRect Safe = new(74, 18, 1568, 706);

    [Fact]
    public void RoutePrivacyHidesAliasSourceAndTargetEvenWhenTargetAlsoPresentsNormally()
    {
        bool[] hidden = new bool[256];
        VoiceVolumeMenu.HidePrivateRoutes(hidden, new(3, VoiceIdentityPrivacyDecision.Alias, 7));
        VoiceVolumeMenu.HidePrivateRoutes(hidden, new(7, VoiceIdentityPrivacyDecision.Normal, 7));
        VoiceVolumeMenu.HidePrivateRoutes(hidden, new(8, VoiceIdentityPrivacyDecision.HideSource, null));
        VoiceVolumeMenu.HidePrivateRoutes(hidden, new(9, VoiceIdentityPrivacyDecision.Normal, 9));
        Assert.True(hidden[3]);
        Assert.True(hidden[7]);
        Assert.True(hidden[8]);
        Assert.False(hidden[9]);
    }

    [Fact]
    public void CompactStatusStaysUnderLauncherWhenSideMenuOpens()
    {
        var safe = new VoiceHudRect(0, 0, 1, 1);
        var launcher = new VoiceHudRect(0.6f, 0.6f, 0.1f, 0.1f);
        var group = new VoiceHudRect(0.6f, 0.6f, 0.34f, 0.1f);
        var menu = new VoiceHudRect(0.15f, 0.25f, 0.33f, 0.6f);
        var closed = VoiceChatHudState.StatusPosition(safe, group, launcher, default, 0.2f, 0.08f);
        var open = VoiceChatHudState.StatusPosition(safe, group, launcher, menu, 0.2f, 0.08f);
        Assert.Equal(launcher.CenterX, open.X + 0.1f, 4);
        Assert.True(open.Y + 0.08f < launcher.YMin);
        Assert.Equal(closed, open);
    }

    [Fact]
    public void CompactStatusClearsBottomEdgeHoldButtonsAndPopup()
    {
        var safe = new VoiceHudRect(0, 0, 1, 1);
        var launcher = new VoiceHudRect(0.9f, 0.13f, 0.1f, 0.1f);
        var group = new VoiceHudRect(0.9f, 0.01f, 0.1f, 0.34f);
        var popup = new VoiceHudRect(0.65f, 0.4f, 0.34f, 0.45f);
        var position = VoiceChatHudState.StatusPosition(safe, group, launcher, popup, 0.28f, 0.09f);
        var status = new VoiceHudRect(position.X, position.Y, 0.28f, 0.09f);
        Assert.False(Overlap(status, group));
        Assert.False(Overlap(status, popup));
        Assert.InRange(status.X, 0f, 0.72f);
        Assert.InRange(status.Y, 0f, 0.91f);
    }

    [Theory]
    [InlineData(0.996f, 1f)]
    [InlineData(1.004f, 1f)]
    [InlineData(1.006f, 1.006f)]
    public void SliderSnapsOnlyWhenDisplayedAsDefault(float raw, float expected)
    {
        Assert.Equal(expected, VoiceUiKit.SliderRow.SnapDefault(raw, 1f, "100%", $"{MathF.Round(raw * 100f)}%"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DefaultControlsStartInThePlatformCorner(bool compact)
    {
        var layout = new VoiceHudLayout(Safe, VoiceHudLayout.DefaultX, VoiceHudLayout.DefaultY,
            VoiceControlsLayout.Vertical, 1.3f, false, compact);
#if ANDROID
        Assert.True(layout.Group.XMax < Safe.X + 245f);
        Assert.True(layout.Group.YMin > Safe.Y + 245f);
        Assert.False(Overlap(layout.Group, new VoiceHudRect(Safe.X + 1280, Safe.Y, 288, 592)));
#else
        Assert.True(layout.Group.XMin > Safe.XMax - 100f);
        Assert.True(layout.Group.YMax < Safe.Y + Safe.Height / 4f);
#endif
    }

    [Theory]
    [InlineData(0.08f, 0.24f)]
    [InlineData(0.94f, 0.24f)]
    [InlineData(0.94f, 0.90f)]
    public void DragAndManualPositionCanCoverGameControls(float x, float y)
    {
        var start = new VoiceHudLayout(Safe, 0.5f, 0.5f, VoiceControlsLayout.Vertical, 1.3f, false, true);
        float targetX = Safe.X + x * Safe.Width, targetY = Safe.Y + y * Safe.Height;
        var gesture = new VoiceQuickGesture();
        int count = VoiceQuickGesture.RowCount(true, false);
        gesture.Begin(start, count, 2, start.Launcher.CenterX, start.Launcher.CenterY);
        Assert.Equal(VoiceQuickAction.Move, gesture.End(start, count, targetX, targetY));
        var moved = new VoiceHudLayout(Safe, gesture.Position.X, gesture.Position.Y,
            VoiceControlsLayout.Vertical, 1.3f, false, true);
        Assert.Equal(targetX, moved.Launcher.CenterX, 3);
        Assert.Equal(targetY, moved.Launcher.CenterY, 3);
#if ANDROID
        var direct = new VoiceHudLayout(Safe, x, y, VoiceControlsLayout.Vertical, 1.3f, false);
        Assert.Equal(targetX, direct.Mic.CenterX, 3);
        Assert.Equal(targetY, direct.Mic.CenterY, 3);
#else
        var direct = new VoiceHudLayout(Safe, x, y, VoiceControlsLayout.Vertical, 28f, 28f, 50f);
        Assert.True(VoiceHudLayout.Contains(direct.Group, targetX, targetY));
#endif
    }

    [Fact]
    public void DrawerAndHoldButtonsStaySeparateAtEdgesAndInTheMiddle()
    {
        foreach (var safe in new[] { Safe, new VoiceHudRect(36f, 4f, 1380f, 1024f), new VoiceHudRect(0, 0, 1366, 768) })
        foreach (var layout in new[] { VoiceControlsLayout.Vertical, VoiceControlsLayout.Horizontal })
        foreach (var scale in new[] { 0.75f, 1.3f, 3f })
        foreach (bool radio in new[] { false, true })
        foreach (bool ptt in new[] { false, true })
        foreach (var (x, y) in new[] { (0f, 0f), (1f, 0f), (1f, 1f), (0f, 1f), (0.5f, 0.5f), (0.25f, 0.6f) })
        {
            var controls = new VoiceHudLayout(safe, x, y, layout, scale, radio, true, ptt);
            var popup = controls.QuickActions(VoiceQuickGesture.RowCount(true, ptt));
            Assert.True(controls.Launcher.Width > 0 && popup.Width > 0);
            Assert.Equal(ptt, controls.Mic.Width > 0);
            Assert.Equal(radio, controls.Radio.Width > 0);
            Assert.False(Overlap(controls.Launcher, controls.Mic));
            Assert.False(Overlap(controls.Launcher, controls.Radio));
            Assert.False(Overlap(controls.Mic, controls.Radio));
            Assert.False(Overlap(popup, controls.Group), $"{safe.Width} {layout} {scale} {radio} {ptt} {x},{y}");
            foreach (var rect in new[] { controls.Group, popup })
            {
                Assert.True(rect.XMin >= safe.XMin && rect.XMax <= safe.XMax);
                Assert.True(rect.YMin >= safe.YMin && rect.YMax <= safe.YMax);
            }
        }
    }

    [Fact]
    public void DragNeverActivatesAButtonAndOutsideTouchClosesMenu()
    {
        var layout = new VoiceHudLayout(Safe, 0.1f, 0.6f, VoiceControlsLayout.Vertical, 1.3f, true, true, true);
        var gesture = new VoiceQuickGesture();
        var mic = layout.Launcher;
        int count = VoiceQuickGesture.RowCount(true, true);
        gesture.Begin(layout, count, 4, mic.CenterX, mic.CenterY);
        gesture.Begin(layout, count, 5, layout.Mic.CenterX, layout.Mic.CenterY);
        Assert.Equal(4, gesture.Finger);
        gesture.Move(layout, layout.Radio.CenterX, layout.Radio.CenterY);
        Assert.True(gesture.Dragging);
        Assert.Equal(VoiceQuickAction.Move, gesture.End(layout, count, Safe.XMax + 200, -20f));
        Assert.False(gesture.Expanded);
        Assert.Equal(1f, gesture.Position.X);
        Assert.Equal(0f, gesture.Position.Y);
        gesture.Begin(layout, count, 3, mic.CenterX, mic.CenterY);
        Assert.Equal(VoiceQuickAction.Launcher, gesture.End(layout, count, mic.CenterX + 1f, mic.CenterY));
        Assert.True(gesture.Expanded);
        gesture.Begin(layout, count, 3, layout.Mic.CenterX, layout.Mic.CenterY);
        Assert.False(gesture.Expanded);
        Assert.Equal(VoiceQuickAction.None, gesture.Pressed);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void OnlyMatchingPressAndReleaseSelectAnAction(bool mediaEnabled, bool pushToTalk)
    {
        var layout = new VoiceHudLayout(Safe, 0.95f, 0.5f, VoiceControlsLayout.Horizontal, 1.3f,
            mediaEnabled, true, mediaEnabled && pushToTalk);
        var actions = !mediaEnabled
            ? new[] { VoiceQuickAction.Membership, VoiceQuickAction.Settings }
            : pushToTalk
                ? new[] { VoiceQuickAction.Deafen, VoiceQuickAction.Mixer, VoiceQuickAction.Membership, VoiceQuickAction.Settings }
                : new[] { VoiceQuickAction.Mute, VoiceQuickAction.Deafen, VoiceQuickAction.Mixer, VoiceQuickAction.Membership, VoiceQuickAction.Settings };
        int count = VoiceQuickGesture.RowCount(mediaEnabled, pushToTalk);
        var popup = layout.QuickActions(count);
        var launcher = layout.Launcher;
        var gesture = new VoiceQuickGesture();
        for (int i = 0; i < actions.Length; i++)
        {
            gesture.Begin(layout, count, -1, launcher.CenterX, launcher.CenterY);
            gesture.End(layout, count, launcher.CenterX, launcher.CenterY);
            float y = popup.YMax - (i + 0.5f) * popup.Height / actions.Length;
            gesture.Begin(layout, count, -1, popup.CenterX, y);
            gesture.Move(layout, popup.XMax + 10f, y);
            Assert.Equal(VoiceQuickAction.None, gesture.End(layout, count, popup.CenterX, y));
            gesture.Begin(layout, count, -1, popup.CenterX, y);
            Assert.Equal(actions[i], gesture.End(layout, count, popup.CenterX, y));
            Assert.False(gesture.Expanded);
        }
    }

    [Theory]
    [InlineData(0f, 1f)]
    [InlineData(1f, 0f)]
    public void InactiveVoiceOnlyOffersMembershipAndSettingsAtSafeAreaEdges(float x, float y)
    {
        var layout = new VoiceHudLayout(Safe, x, y, VoiceControlsLayout.Vertical, 3f, false, true);
        var gesture = new VoiceQuickGesture();
        int count = VoiceQuickGesture.RowCount(false, true);
        var popup = layout.QuickActions(count);
        Assert.False(Overlap(popup, layout.Group));
        Assert.True(popup.XMin >= Safe.XMin && popup.XMax <= Safe.XMax);
        Assert.True(popup.YMin >= Safe.YMin && popup.YMax <= Safe.YMax);
        gesture.Begin(layout, count, 2, layout.Launcher.CenterX, layout.Launcher.CenterY);
        gesture.End(layout, count, layout.Launcher.CenterX, layout.Launcher.CenterY);
        Assert.Equal(VoiceQuickAction.Membership, gesture.Hit(layout, count, popup.CenterX, popup.YMax - 1f));
        Assert.Equal(VoiceQuickAction.Settings, gesture.Hit(layout, count, popup.CenterX, popup.YMin));
        Assert.Equal(VoiceQuickAction.None, gesture.Hit(layout, count, popup.CenterX, popup.YMax));
    }

    private static bool Overlap(VoiceHudRect a, VoiceHudRect b) =>
        a.Width > 0 && b.Width > 0 && a.XMin < b.XMax && b.XMin < a.XMax && a.YMin < b.YMax && b.YMin < a.YMax;
}
