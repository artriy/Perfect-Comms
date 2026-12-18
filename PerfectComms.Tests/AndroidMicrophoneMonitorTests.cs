#if ANDROID
using System;
using System.Linq;
using Xunit;

namespace VoiceChatPlugin.VoiceChat.Tests;

public sealed class AndroidMicrophoneMonitorTests
{
    [Fact]
    public void ThreeSecondsRecordInSilenceThenPlayOnceAndWaitForOutputDrain()
    {
        var monitor = new AndroidMicrophoneMonitor();
        var test = monitor.Begin(0.25f);
        var input = Enumerable.Repeat(0.8f, 144_000).ToArray();
        var output = new float[1024];
        test.Write(input.AsSpan(0, 143_999));
        test.MixInto(output, 100, 300);
        Assert.All(output, sample => Assert.Equal(0f, sample));
        Assert.True(test.Recording);
        test.Write(input.AsSpan(0, 960));
        Assert.False(test.Recording);
        Assert.True(test.WaitingForCaptureStop);
        var lease = new ExclusiveCaptureLease();
        Assert.True(lease.TryAcquire(1));
        test.MixInto(output, 3_000, 300);
        test.Tick(3_500, captureReleased: !lease.IsHeld);
        test.MixInto(output, 3_501, 300);
        Assert.All(output, sample => Assert.Equal(0f, sample));
        Assert.False(test.Playing);
        Assert.True(lease.Release(1));
        test.Tick(3_502, captureReleased: !lease.IsHeld);
        Assert.True(test.Playing);
        test.Write(Enumerable.Repeat(-1f, 144_000).ToArray());

        int played = 0;
        while (played < 144_000)
        {
            Array.Clear(output);
            test.MixInto(output, 6_000, 300);
            for (int i = 0; i < output.Length; i++)
                Assert.Equal(played + i / 2 < 144_000 ? 0.2f : 0f, output[i]);
            played += output.Length / 2;
        }
        Array.Clear(output);
        test.MixInto(output, 6_100, 300);
        Assert.All(output, sample => Assert.Equal(0f, sample));
        test.Tick(6_299, captureReleased: true);
        Assert.False(test.Ended);
        test.Tick(6_300, captureReleased: true);
        Assert.True(test.Completed);
        Assert.False(test.Playing);
        test.Write(input);
        test.MixInto(output, 7_000, 300);
        Assert.All(output, sample => Assert.Equal(0f, sample));
    }

    [Theory]
    [InlineData(8f, 0.5f)]
    [InlineData(float.NaN, 0.5f)]
    [InlineData(-1f, 0f)]
    public void ReplayCapsGainAndRejectsInvalidSamples(float gain, float expected)
    {
        var test = new AndroidMicrophoneMonitor().Begin(1f);
        var input = new float[144_000];
        input[0] = 2f;
        input[1] = float.NaN;
        input[2] = -1f;
        test.Write(input);
        test.Tick(0, captureReleased: true);
        test.SetGain(gain);
        var stereo = new float[6];
        test.MixInto(stereo, 0, 300);
        Assert.Equal(new[] { expected, expected, 0f, 0f, -expected, -expected }, stereo);
    }

    [Theory]
    [InlineData(1400, false)]
    [InlineData(144_000, false)]
    [InlineData(144_000, true)]
    public void CancelAndRestartCannotResurrectPriorRecording(int count, bool released)
    {
        var monitor = new AndroidMicrophoneMonitor();
        var old = monitor.Begin(1f);
        old.Write(Enumerable.Repeat(1f, count).ToArray());
        old.Tick(0, captureReleased: released);
        old.MixInto(new float[1024], 0, 300);
        monitor.Cancel();
        var fresh = monitor.Begin(1f);
        var captured = Enumerable.Repeat(-0.5f, 144_000).ToArray();
        old.Write(captured);
        old.Tick(499, captureReleased: true);
        var output = new float[512];
        old.MixInto(output, 500, 300);
        fresh.Write(captured.AsSpan(0, 143_999));
        fresh.MixInto(output, 501, 300);
        Assert.All(output, sample => Assert.Equal(0f, sample));
        Assert.True(old.Ended);
        Assert.False(old.Completed);
        fresh.Write(captured.AsSpan(143_999));
        fresh.Tick(502, captureReleased: true);
        fresh.MixInto(output, 502, 300);
        Assert.All(output, sample => Assert.Equal(-0.25f, sample));
    }
}
#endif
