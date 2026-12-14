using UnityEngine;
using VoiceChatPlugin.VoiceChat;
using Xunit;

namespace PerfectComms.Starlight.Tests;

public sealed class AndroidHudLayoutTests
{
    [Theory]
    [InlineData(0f, 0f, false)]
    [InlineData(1f, 0f, true)]
    [InlineData(0f, 1f, true)]
    [InlineData(1f, 1f, false)]
    public void LargeControlsStaySeparatedInsideAsymmetricInsets(float x, float y, bool radio)
    {
        var safe = new VoiceHudRect(118f, 38f, 1920f, 876f);
        foreach (var direction in new[] { VoiceControlsLayout.Horizontal, VoiceControlsLayout.Vertical })
        {
            var buttons = new VoiceHudLayout(safe, x, y, direction, 3f, radio);
            foreach (var rect in new[] { buttons.Mic, buttons.Speaker, buttons.Radio })
            {
                if (rect.Width == 0f) continue;
                const float tolerance = 0.001f;
                Assert.InRange(rect.XMin, safe.XMin - tolerance, safe.XMax);
                Assert.InRange(rect.XMax, safe.XMin, safe.XMax + tolerance);
                Assert.InRange(rect.YMin, safe.YMin - tolerance, safe.YMax);
                Assert.InRange(rect.YMax, safe.YMin, safe.YMax + tolerance);
            }
            Assert.Equal(radio, buttons.Radio.Width > 0f);
            if (direction == VoiceControlsLayout.Vertical)
            {
                Assert.True(buttons.Speaker.YMax < buttons.Mic.YMin);
                if (radio) Assert.True(buttons.Mic.YMax < buttons.Radio.YMin);
            }
            else
            {
                Assert.True(buttons.Mic.XMax < buttons.Speaker.XMin);
                if (radio) Assert.True(buttons.Speaker.XMax < buttons.Radio.XMin);
            }
        }
    }

    [Fact]
    public void TouchBetweenRadioAndMicCannotStartEitherHold()
    {
        var safe = new VoiceHudRect(48f, 0f, 1520f, 720f);
        var buttons = new VoiceHudLayout(safe, 0.99f, 0.1f, VoiceControlsLayout.Vertical, 1.3f, true);
        float x = buttons.Mic.CenterX;
        float y = (buttons.Mic.YMax + buttons.Radio.YMin) * 0.5f;
        Assert.False(VoiceHudLayout.Contains(buttons.Mic, x, y));
        Assert.False(VoiceHudLayout.Contains(buttons.Radio, x, y));
        Assert.True(VoiceHudLayout.Contains(buttons.Mic, x, buttons.Mic.YMax - 1f));
        Assert.True(VoiceHudLayout.Contains(buttons.Radio, x, buttons.Radio.YMin + 1f));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GrabbingSpeakerAtClampedEdgeMovesWholeGroupWithoutJump(bool vertical)
    {
        var direction = vertical ? VoiceControlsLayout.Vertical : VoiceControlsLayout.Horizontal;
        var preview = new VoiceHudRect(-500f, -250f, 1000f, 500f);
        var before = new VoiceHudLayout(preview, 1f, 0f, direction, 1.3f, true);
        float x = before.Speaker.CenterX - 10f;
        float y = before.Speaker.CenterY + 8f;
        var offset = before.GrabOffset(x, y);
        var next = VoiceHudLayout.Drag(preview, x - 120f, y + 95f, offset);
        var screen = new VoiceHudRect(84f, 28f, 2000f, 1000f);
        var after = new VoiceHudLayout(screen, next.X, next.Y, direction, 1.3f, true);
        Assert.Equal((before.Speaker.CenterX - preview.X - 120f) * 2f, after.Speaker.CenterX - screen.X, 3);
        Assert.Equal((before.Radio.CenterY - preview.Y + 95f) * 2f, after.Radio.CenterY - screen.Y, 3);
    }

    [Fact]
    public void DragBeyondPreviewCannotSaveAnOffscreenAnchor()
    {
        var safe = new VoiceHudRect(-500f, -250f, 1000f, 500f);
        var controls = new VoiceHudLayout(safe, 0.6f, 0.5f, VoiceControlsLayout.Horizontal, 1.3f, true);
        var offset = controls.GrabOffset(controls.Radio.CenterX, controls.Radio.CenterY);
        var next = VoiceHudLayout.Drag(safe, -501f, 400f, offset);
        Assert.Equal(0f, next.X);
        Assert.Equal(1f, next.Y);
    }

    [Theory]
    [InlineData(TouchPhase.Ended, false, 0.17f, true)]
    [InlineData(TouchPhase.Canceled, false, 0.17f, false)]
    [InlineData(TouchPhase.Ended, false, 0.18f, false)]
    [InlineData(TouchPhase.Ended, false, 0.45f, false)]
    [InlineData(TouchPhase.Ended, true, 0.17f, false)]
    public void CanceledOrHeldRadioNeverChangesChannel(TouchPhase phase, bool started, float seconds, bool cycle)
    {
        Assert.Equal(cycle, VoiceChatHudState.AndroidShouldCycleRadio(phase, started, seconds));
    }

    [Fact]
    public void LiveBadgeDistinguishesAllTeamsFromImpostors()
    {
        Assert.Equal("A", VoiceChatHudState.AndroidTeamRadioChannelBadge(
            VoiceRadioState.BuiltIn(VoiceTeamRadioChannel.All)));
        Assert.Equal("I", VoiceChatHudState.AndroidTeamRadioChannelBadge(
            VoiceRadioState.BuiltIn(VoiceTeamRadioChannel.Impostors)));
    }
}
