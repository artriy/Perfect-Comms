using VoiceChatPlugin.VoiceChat;
using Xunit;

public sealed class VoiceSettingsLayoutTests
{
    [Fact]
    public void AudioGroupsFitBeforePlaybackAndOnlySiblingsShareDividers()
    {
        var layout = new VoiceSettingsLayout();
        float previousBottom = 0f;
        foreach (var (section, count) in new[] { ("When you join", 2), ("Microphone", 3) })
        {
            for (int i = 0; i < count; i++)
            {
                var row = layout.Place(section, SettingKind.Option, VoiceSettingsPanel.RowHeight, 1152f);
                Assert.Equal(i == 0, row.ShowHeading);
                Assert.Equal(i != 0, row.Divider);
                if (row.ShowHeading)
                    Assert.True(row.Top - VoiceSettingsLayout.HeadingHeight >= previousBottom);
                else
                    Assert.Equal(previousBottom, row.Top);
                previousBottom = row.Top + row.Height;
            }
        }
        Assert.True(previousBottom <= 728f);
        var speaker = layout.Place("Playback", SettingKind.Option, 84f, 1152f);
        Assert.True(speaker.Top - VoiceSettingsLayout.HeadingHeight >= previousBottom);
        Assert.Equal(speaker.Top + speaker.Height - 728f, VoiceSettingsScrollPolicy.MaxScroll(layout.Height, 728f));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HudParentsStaySeparateWhenChildrenCollapse(bool expanded)
    {
        var layout = new VoiceSettingsLayout();
        var controls = layout.Place("", SettingKind.Parent, 97f, 1152f);
        Assert.Equal(0f, controls.Top);
        if (expanded)
        {
            var child = layout.Place("", SettingKind.Child, 84f, 1152f);
            Assert.False(child.StartGroup);
            Assert.False(child.Divider);
            for (int i = 0; i < 7; i++)
                layout.Place("", SettingKind.CompactChild, 59f, 1152f);
        }
        float bottom = layout.Height;
        var bar = layout.Place("", SettingKind.Parent, 97f, 1152f);
        Assert.True(bar.StartGroup);
        Assert.False(bar.Divider);
        Assert.False(bar.ShowHeading);
        Assert.True(bar.Top > bottom);
        Assert.True(bar.Top + bar.Height <= 728f);
    }

    [Fact]
    public void NestedRadioControlsAlignOnTheRightAndIndentationEndsWithTheGroup()
    {
        var layout = new VoiceSettingsLayout();
        var parent = layout.Place("", SettingKind.Parent, 104f, 850f);
        var meetings = layout.Place("", SettingKind.Child, 104f, 850f);
        var tasks = layout.Place("", SettingKind.Grandchild, 104f, 850f);
        Assert.True(meetings.Indent > parent.Indent);
        Assert.True(tasks.Indent > meetings.Indent);
        Assert.Equal(parent.Width, meetings.Width + meetings.Indent);
        Assert.Equal(parent.Width, tasks.Width + tasks.Indent);
        var next = layout.Place("Mod options", SettingKind.Option, 104f, 850f);
        Assert.Equal(0f, next.Indent);
        Assert.False(next.Divider);
        Assert.True(next.Top - VoiceSettingsLayout.HeadingHeight > tasks.Top + tasks.Height);
    }

    [Fact]
    public void MicrophoneTestHeadingStaysCloserToItsMeterThanToTheDevicePickers()
    {
        var layout = new VoiceSettingsLayout();
        var device = layout.Place("Input and output", SettingKind.Option, 120f, 1152f);
        var action = layout.Place(null, SettingKind.ActionHeading, 97f, 1152f);
        var meter = layout.Place("", SettingKind.Option, 120f, 1152f);
        var delay = layout.Place("", SettingKind.Option, 97f, 1152f);
        Assert.True(action.Top - device.Top - device.Height > meter.Top - action.Top - action.Height);
        Assert.False(action.ShowHeading || meter.ShowHeading || action.Divider || meter.Divider);
        Assert.True(delay.Divider);
        Assert.Equal(meter.Top + meter.Height, delay.Top);
    }
}
