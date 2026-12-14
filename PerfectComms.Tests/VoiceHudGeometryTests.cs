using VoiceChatPlugin.VoiceChat;
using Xunit;

namespace PerfectComms.Tests;

public sealed class VoiceHudGeometryTests
{
    [Theory]
    [InlineData(VoiceControlsLayout.Vertical)]
    [InlineData(VoiceControlsLayout.Horizontal)]
    public void EveryPercentMovesBothButtonsAcrossTheFullAvailableRange(VoiceControlsLayout direction)
    {
        var safe = new VoiceHudRect(74, 18, 1568, 706);
        VoiceHudLayout At(int percent) => new(safe, 1f - percent / 100f, percent / 100f, direction, 32f, 32f, 56f);

        var previous = At(0);
        Assert.Equal(safe.XMax, previous.Group.XMax);
        Assert.Equal(safe.YMin, previous.Group.YMin);
        for (int percent = 1; percent <= 100; percent++)
        {
            var current = At(percent);
            Assert.True(current.Mic.CenterX < previous.Mic.CenterX);
            Assert.True(current.Mic.CenterY > previous.Mic.CenterY);
            Assert.True(current.Speaker.CenterX < previous.Speaker.CenterX);
            Assert.True(current.Speaker.CenterY > previous.Speaker.CenterY);
            previous = current;
        }
        Assert.Equal(safe.XMin, previous.Group.XMin);
        Assert.Equal(safe.YMax, previous.Group.YMax);
    }

    [Theory]
    [InlineData(VoiceControlsLayout.Vertical)]
    [InlineData(VoiceControlsLayout.Horizontal)]
    public void HoverStaysInsideTheScreenAndClearOfBothIcons(VoiceControlsLayout direction)
    {
        var safe = new VoiceHudRect(64f, 14f, 960f, 720f);
        foreach (float x in new[] { 0f, 0.5f, 0.98f, 0.99f, 1f })
        foreach (float y in new[] { 0f, 0.08f, 0.09f, 0.5f, 1f })
        foreach (float width in new[] { 156f, 396f })
        {
            var layout = new VoiceHudLayout(safe, x, y, direction, 72f, 72f, 126f);
            foreach (var button in new[] { layout.Mic, layout.Speaker })
            {
                var tip = layout.Tooltip(button, width, 64f);
                Assert.True(tip.XMin >= safe.XMin && tip.XMax <= safe.XMax);
                Assert.True(tip.YMin >= safe.YMin && tip.YMax <= safe.YMax);
                var group = layout.Group;
                Assert.True(tip.XMax < group.XMin || tip.XMin > group.XMax ||
                            tip.YMax < group.YMin || tip.YMin > group.YMax);
                if (x == 1f) Assert.InRange(group.XMin - tip.XMax, 1f, 12f);
            }
        }
    }

    [Fact]
    public void CompactDragFromBottomRightPreservesGrabOffsetAndSliderPosition()
    {
        var safe = new VoiceHudRect(31, 10, 1366, 768);
        VoiceHudLayout At(float x, float y) => new(safe, x, y, VoiceControlsLayout.Vertical, 1.3f, false, true);
        var start = At(1f, 0f);
        var target = At(0.99f, 0.01f);
        var gesture = new VoiceQuickGesture();
        int count = VoiceQuickGesture.RowCount(true, false);
        gesture.Begin(start, count, -1, start.Launcher.CenterX - 6, start.Launcher.CenterY + 4);
        Assert.Equal(VoiceQuickAction.Move,
            gesture.End(start, count, target.Launcher.CenterX - 6, target.Launcher.CenterY + 4));
        Assert.Equal(0.99f, gesture.Position.X, 5);
        Assert.Equal(0.01f, gesture.Position.Y, 5);
    }

    [Theory]
    [InlineData(0.20f, 0.70f, 0.10f, 0.90f, 0f)]
    [InlineData(0.02f, 0.40f, 0.10f, 0.90f, 0.08f)]
    [InlineData(0.60f, 0.98f, 0.10f, 0.90f, -0.08f)]
    [InlineData(-0.20f, 1.40f, 0.10f, 0.90f, -0.10f)]
    public void BoundsShiftStaysInsideSafeIntervalOrCentersOversizeContent(
        float min,
        float max,
        float safeMin,
        float safeMax,
        float expected)
    {
        Assert.Equal(
            expected,
            VoiceChatHudState.CalculateViewportShift(min, max, safeMin, safeMax),
            precision: 4);
    }
}
