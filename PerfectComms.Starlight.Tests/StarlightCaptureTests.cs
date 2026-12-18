using VoiceChatPlugin.VoiceChat;
using Xunit;

namespace PerfectComms.Starlight.Tests;

public sealed class StarlightCaptureTests
{
    [Theory]
    [InlineData(96_000)]
    [InlineData(44_100)]
    [InlineData(32_000)]
    [InlineData(22_050)]
    [InlineData(16_000)]
    [InlineData(8_000)]
    public void OneSecondAtFallbackRateProducesExactlyOneSecondAt48K(int sourceRate)
    {
        var resampler = new StarlightCaptureResampler(sourceRate);
        var source = new float[sourceRate];
        for (int i = 0; i < source.Length; i++)
            source[i] = 0.75f * MathF.Sin(2f * MathF.PI * 997f * i / sourceRate);

        int totalOutput = 0;
        int offset = 0;
        int[] chunkSizes = [1, 7, 83, 441, 960, 37, 1_333];
        int chunkIndex = 0;
        while (offset < source.Length)
        {
            int count = Math.Min(chunkSizes[chunkIndex++ % chunkSizes.Length], source.Length - offset);
            var output = new float[resampler.GetMaximumOutputSamples(count)];
            int written = resampler.Convert(source.AsSpan(offset, count), output);

            Assert.InRange(written, sourceRate > 48_000 ? 0 : 1, output.Length);
            for (int i = 0; i < written; i++)
            {
                Assert.True(float.IsFinite(output[i]));
                Assert.InRange(output[i], -0.75f, 0.75f);
            }

            totalOutput += written;
            offset += count;
        }

        Assert.Equal(48_000, totalOutput);
    }

    [Theory]
    [InlineData(44_100)]
    [InlineData(48_000)]
    public void AdmissionRejectsInflightAndBufferedMicrophoneReadsUntilTheSourceIsDrained(int rate)
    {
        using var mic = new AndroidMicrophone();
        var resampler = rate == 48_000 ? null : new StarlightCaptureResampler(rate);
        var output = new float[8];
        int before = mic.InputGeneration;
        Assert.True(mic.AcceptRead(before, 3, resampler));
        resampler?.Convert([-1f, -1f, -1f], output);

        mic.DiscardPendingInput();
        Assert.False(mic.InputIsCurrent);
        Assert.False(mic.AcceptRead(before, 3, resampler));
        Assert.False(mic.AcceptRead(mic.InputGeneration, 3, resampler));
        int firstDrain = mic.InputGeneration;
        mic.DiscardPendingInput();
        Assert.False(mic.AcceptRead(firstDrain, 0, resampler));
        Assert.False(mic.InputIsCurrent);
        Assert.False(mic.AcceptRead(mic.InputGeneration, 0, resampler));
        Assert.True(mic.InputIsCurrent);
        Assert.True(mic.AcceptRead(mic.InputGeneration, 3, resampler));
        if (resampler != null)
        {
            int count = resampler.Convert([0.25f, 0.25f, 0.25f], output);
            Assert.Equal(3, count);
            for (int i = 0; i < count; i++) Assert.Equal(0.25f, output[i]);
        }
    }

    [Fact]
    public void ResetDiscardsFractionalPhaseAndPriorSample()
    {
        var resumed = new StarlightCaptureResampler(44_100);
        var interrupted = new float[113];
        Array.Fill(interrupted, -1f);
        resumed.Convert(
            interrupted,
            new float[resumed.GetMaximumOutputSamples(interrupted.Length)]);
        resumed.Reset();

        float[] source = [0.25f, 0.5f, 0.75f, 1f];
        var resumedOutput = new float[resumed.GetMaximumOutputSamples(source.Length)];
        int resumedCount = resumed.Convert(source, resumedOutput);
        var fresh = new StarlightCaptureResampler(44_100);
        var freshOutput = new float[fresh.GetMaximumOutputSamples(source.Length)];
        int freshCount = fresh.Convert(source, freshOutput);

        Assert.Equal(freshCount, resumedCount);
        for (int i = 0; i < freshCount; i++)
            Assert.Equal(freshOutput[i], resumedOutput[i]);
    }

    [Theory]
    [InlineData(44_100)]
    [InlineData(22_050)]
    [InlineData(96_000)]
    public void PartialReadsKeepSameWaveformAsOneContiguousRead(int rate)
    {
        var source = Enumerable.Range(0, rate / 10).Select(i => MathF.Sin(i * 0.05f)).ToArray();
        var resampler = new StarlightCaptureResampler(rate);
        var expected = new float[resampler.GetMaximumOutputSamples(source.Length)];
        int total = resampler.Convert(source, expected);
        resampler.Reset();
        var actual = new float[expected.Length + 1];
        int written = 0;
        for (int i = 0; i < source.Length; i += 73)
            written += resampler.Convert(source.AsSpan(i, Math.Min(73, source.Length - i)), actual.AsSpan(written));
        Assert.Equal(total, written);
        Assert.True(actual.AsSpan(0, written).SequenceEqual(expected));
    }

    [Theory]
    [InlineData(250, 44_100, 5_292, 6_240)]
    [InlineData(250, 16_000, 160, 11_520)]
    [InlineData(10, 48_000, 960, 0)]
    [InlineData(20, 32_000, 640, 0)]
    public void PhysicalRestartExcludesSamplesDeliveredByReplacementInput(
        int elapsedMs, int rate, int delivered, int expected)
    {
        Assert.Equal(expected, AndroidMicrophone.InterruptedSamples(elapsedMs, 1_000, rate, delivered));
    }

    [Theory]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, false, true)]
    [InlineData(false, true, false, false)]
    public void StrongerSuppressionUsesSoftwareWithoutStackingDeviceEffects(
        bool enabled, bool stronger, bool hardwareNoise, bool softwareNoise)
    {
        var requested = new AndroidCaptureEffects(true, enabled, true);
        var device = requested.ForDevice(stronger);
        Assert.Equal(hardwareNoise, device.RequestDeviceNoise);
        Assert.Equal(softwareNoise, device.PreferSoftwareNoise);
        var active = new AndroidCaptureEffects(device.Echo, device.RequestDeviceNoise, device.Gain);
        Assert.Equal(new AndroidCaptureEffects(false, softwareNoise, false), requested.Software(active));
        Assert.Equal(requested, requested.Software(default));
        if (device.PreferSoftwareNoise)
            Assert.False(requested.Software(active with { Noise = true }).Noise);
    }

    [Fact]
    public void OnlyRequestedEffectsMissingFromTheSessionRunInSoftware()
    {
        var requested = new AndroidCaptureEffects(true, true, false);
        Assert.Equal(requested, requested.Software(default));
        Assert.Equal(new AndroidCaptureEffects(false, true, false),
            requested.Software(new AndroidCaptureEffects(true, false, true)));
        Assert.Equal(default(AndroidCaptureEffects), requested.Software(requested));
    }

    [Theory]
    [InlineData(true, true, true, false, 1)]
    [InlineData(false, true, true, false, 2)]
    [InlineData(true, false, false, true, 0)]
    [InlineData(false, true, false, false, 0)]
    [InlineData(true, true, true, true, 0)]
    public void PermissionCompletionOnlyChangesTheLiveUnmutedRoom(
        bool granted,
        bool roomAvailable,
        bool roomIsCurrent,
        bool roomIsMuted,
        int expected)
    {
        Assert.Equal(
            (MicrophonePermissionCompletionAction)expected,
            MicrophonePermissionDecisions.DecideCompletion(
                granted,
                roomAvailable,
                roomIsCurrent,
                roomIsMuted));
    }

    [Fact]
    public void DenialRestoresAStateThatCanRetryAndStartAfterGrant()
    {
        var denial = MicrophonePermissionDecisions.DecideCompletion(
            granted: false,
            roomAvailable: true,
            roomIsCurrent: true,
            roomIsMuted: false);
        Assert.Equal(MicrophonePermissionCompletionAction.RestoreMuted, denial);

        var laterGrant = MicrophonePermissionDecisions.DecideCompletion(
            granted: true,
            roomAvailable: true,
            roomIsCurrent: true,
            roomIsMuted: false);
        Assert.Equal(MicrophonePermissionCompletionAction.StartCapture, laterGrant);
    }

    [Fact]
    public void NonOwnerCannotReleaseOrReplaceAnActiveCaptureLease()
    {
        var lease = new ExclusiveCaptureLease();

        Assert.True(lease.TryAcquire(101));
        Assert.False(lease.TryAcquire(202));
        Assert.False(lease.Release(202));
        Assert.True(lease.IsOwnedBy(101));
    }
}
