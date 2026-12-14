using System;
using VoiceChatPlugin.VoiceChat;
using Xunit;

namespace PerfectComms.Starlight.Tests;

public sealed class AndroidPanelPolicyTests
{
    [Theory]
    [InlineData(2400, 1080, 128, 30, 2350, 1080)]
    [InlineData(1280, 720, 0, 0, 1280, 720)]
    [InlineData(2048, 1536, 0, 40, 2048, 1480)]
    [InlineData(2048, 1536, 0, 0, 2048, 1536)]
    [InlineData(2960, 1080, 0, 0, 2832, 1080)]
    public void SettingsAndPreviewFitBetweenPhysicalInsets(int width, int height, int left, int bottom, int right, int top)
    {
        float factor = MathF.Sqrt(width / 1920f * (height / 1080f));
        var safe = AndroidPanelBounds.FromScreen(width / factor, height / factor, width, height, left, bottom, right, top);
        float x = width * 0.5f + safe.CenterX * factor;
        float y = height * 0.5f + safe.CenterY * factor;
        Assert.Equal((left + right) * 0.5f, x, 2);
        Assert.Equal((bottom + top) * 0.5f, y, 2);
        var panel = safe.SettingsSize();
        Assert.True(panel.Width >= 1240f && panel.Height >= 740f);
        float content = panel.Height - AndroidPanelBounds.SettingsHeader - 2f * AndroidPanelBounds.SettingsPadding;
        Assert.Equal(0f, content % VoiceSettingsPanel.RowHeight);
        foreach (float extra in new[] { 0f, SpeakingBarLivePreviewWorkspacePolicy.Gap + SpeakingBarLivePreviewWorkspacePolicy.PreviewWidth })
        {
            float previous = 0f;
            foreach (var size in new[] { AndroidMenuSize.Compact, AndroidMenuSize.Standard, AndroidMenuSize.Large })
            {
                float scale = factor * safe.Fit(panel.Width + extra, panel.Height, size);
                Assert.True(scale > previous);
                previous = scale;
                float panelX = x - extra * scale * 0.5f;
                Assert.True(panelX - panel.Width * scale * 0.5f > left);
                Assert.True(panelX + (panel.Width * 0.5f + extra) * scale < right);
                Assert.True(y - panel.Height * scale * 0.5f > bottom);
                Assert.True(y + panel.Height * scale * 0.5f < top);
            }
        }
    }

    [Fact]
    public void MissingSafeAreaUsesTheWholeCanvas()
    {
        var bounds = AndroidPanelBounds.FromScreen(1920, 1080, 1280, 720, 0, 0, 0, 0);
        Assert.Equal(new AndroidPanelBounds(0, 0, 1920, 1080), bounds);
    }

    [Fact]
    public void JitterIsOneTapOnlyOnReleaseAndCancellationNeverClicks()
    {
        var touch = new AndroidPanelGesture();
        touch.Begin(120, 220, 1080, false);
        touch.Move(126, 224, false);
        Assert.False(touch.RowDown);
        touch.Move(126, 224, true);
        Assert.True(touch.Tap && touch.RowDown && touch.Held);
        touch.NextFrame();
        Assert.False(touch.Tap || touch.RowDown || touch.Held);
        touch.Begin(120, 220, 1080, false);
        touch.Cancel();
        touch.Move(120, 220, true);
        Assert.False(touch.RowDown || touch.Held);
    }

    [Fact]
    public void HorizontalDragStartsOnceAndKeepsOwnershipAcrossRows()
    {
        var touch = new AndroidPanelGesture();
        touch.Begin(120, 220, 1080, false);
        touch.Move(163, 225, false);
        Assert.True(touch.RowDown && touch.Held);
        Assert.False(touch.Tap);
        touch.NextFrame();
        touch.Move(170, 360, true);
        Assert.True(touch.Held);
        Assert.False(touch.RowDown);
        Assert.Equal(80f, touch.Scroll(80f, 500f, 360f, 1f, 0.016f));
        touch.NextFrame();
        Assert.False(touch.Held);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SwipeLocksDirectionAndOnlyBrakesTapsInTheMovingList(bool insideList)
    {
        var touch = new AndroidPanelGesture();
        touch.Begin(200, 300, 720, false);
        touch.Move(210, 360, false);
        Assert.False(touch.Held || touch.RowDown);
        float scroll = touch.Scroll(0, 600, 360, 0.5f, 0.016f);
        Assert.Equal(30f, scroll);
        touch.Move(420, 370, true);
        Assert.False(touch.RowDown);
        scroll = touch.Scroll(scroll, 600, 370, 0.5f, 0.016f);
        touch.NextFrame();
        float coasting = touch.Scroll(scroll, 600, 370, 0.5f, 0.016f);
        Assert.True(coasting > scroll);
        touch.Begin(230, 280, 720, insideList);
        touch.Move(230, 280, true);
        Assert.Equal(!insideList, touch.Tap);
        Assert.Equal(coasting, touch.Scroll(coasting, 600, 280, 0.5f, 0.016f));
    }

    [Theory]
    [InlineData(100f, 0f)]
    [InlineData(700f, 200f)]
    public void FlickAtEitherLimitCannotBounceOrActivateARow(float releaseY, float limit)
    {
        var touch = new AndroidPanelGesture();
        touch.Begin(150, 400, 720, false);
        touch.Move(150, releaseY, true);
        Assert.Equal(limit, touch.Scroll(100f, 200f, releaseY, 1f, 0.016f));
        Assert.False(touch.RowDown);
        touch.NextFrame();
        Assert.Equal(AndroidPanelMotion.Idle, touch.Motion);
    }
}
