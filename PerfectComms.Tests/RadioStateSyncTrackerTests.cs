using System;
using VoiceChatPlugin.VoiceChat;
using Xunit;

public sealed class RadioStateSyncTrackerTests
{
    [Fact]
    public void FailedReleaseDoesNotAdvanceStateAndRetriesQuickly()
    {
        var tracker = new RadioStateSyncTracker(
            TimeSpan.FromMilliseconds(250),
            TimeSpan.FromSeconds(1));
        var start = DateTime.UtcNow;

        Assert.True(tracker.ShouldAttempt(4, VoiceTeamRadioChannel.Impostors, start));
        tracker.RecordAttempt(4, VoiceTeamRadioChannel.Impostors, start, sent: true);
        Assert.Equal(VoiceTeamRadioChannel.Impostors, tracker.LastChannel);

        var failedRelease = start.AddMilliseconds(251);
        Assert.True(tracker.ShouldAttempt(4, VoiceTeamRadioChannel.None, failedRelease));
        tracker.RecordAttempt(4, VoiceTeamRadioChannel.None, failedRelease, sent: false);
        Assert.Equal(VoiceTeamRadioChannel.Impostors, tracker.LastChannel);

        Assert.False(tracker.ShouldAttempt(
            4, VoiceTeamRadioChannel.None, failedRelease.AddMilliseconds(249)));
        var retry = failedRelease.AddMilliseconds(250);
        Assert.True(tracker.ShouldAttempt(4, VoiceTeamRadioChannel.None, retry));
        tracker.RecordAttempt(4, VoiceTeamRadioChannel.None, retry, sent: true);
        Assert.Equal(VoiceTeamRadioChannel.None, tracker.LastChannel);
    }

    [Fact]
    public void ClockRollbackDoesNotSilenceAnActiveRadioOrBypassTheFailureRetry()
    {
        var tracker = new RadioStateSyncTracker(TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(1));
        var start = new DateTime(2026, 7, 13, 12, 0, 0, DateTimeKind.Utc);
        var channel = VoiceTeamRadioChannel.Impostors;
        tracker.RecordAttempt(4, channel, start, sent: true);
        var earlier = start.AddSeconds(-30);
        Assert.True(tracker.ShouldAttempt(4, channel, earlier));
        tracker.RecordAttempt(4, channel, earlier, sent: false);
        Assert.False(tracker.ShouldAttempt(4, channel, earlier.AddMilliseconds(249)));
        Assert.True(tracker.ShouldAttempt(4, channel, earlier.AddMilliseconds(250)));
        tracker.RecordAttempt(4, channel, earlier.AddMilliseconds(250), sent: true);
        Assert.False(tracker.ShouldAttempt(4, channel, earlier.AddMilliseconds(1249)));
        Assert.True(tracker.ShouldAttempt(4, channel, earlier.AddMilliseconds(1250)));
    }

    [Fact]
    public void InactiveStateIsHeartbeated()
    {
        var tracker = new RadioStateSyncTracker(
            TimeSpan.FromMilliseconds(100),
            TimeSpan.FromSeconds(1));
        var start = DateTime.UtcNow;

        tracker.RecordAttempt(8, VoiceTeamRadioChannel.None, start, sent: true);
        Assert.False(tracker.ShouldAttempt(8, VoiceTeamRadioChannel.None, start.AddMilliseconds(999)));
        Assert.True(tracker.ShouldAttempt(8, VoiceTeamRadioChannel.None, start.AddMilliseconds(1000)));
    }
    [Fact]
    public void ManagedChannelKeyChangeUsesShortStateChangeGate()
    {
        var tracker = new RadioStateSyncTracker(
            TimeSpan.FromMilliseconds(250),
            TimeSpan.FromSeconds(5));
        var start = DateTime.UtcNow;
        var first = VoiceRadioState.Managed("tests.radio\0pair-1");
        var second = VoiceRadioState.Managed("tests.radio\0pair-2");

        Assert.True(tracker.ShouldAttempt(3, first, start));
        tracker.RecordAttempt(3, first, start, sent: true);
        Assert.Equal("tests.radio\0pair-1", tracker.LastManagedKey);
        Assert.False(tracker.ShouldAttempt(3, first, start.AddMilliseconds(1)));
        Assert.False(tracker.ShouldAttempt(3, second, start.AddMilliseconds(249)));
        var changed = start.AddMilliseconds(250);
        Assert.True(tracker.ShouldAttempt(3, second, changed));

        tracker.RecordAttempt(3, second, changed, sent: true);
        Assert.Equal(VoiceTeamRadioChannel.External, tracker.LastChannel);
        Assert.Equal("tests.radio\0pair-2", tracker.LastManagedKey);
    }

}
