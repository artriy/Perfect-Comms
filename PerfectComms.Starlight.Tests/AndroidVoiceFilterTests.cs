using PerfectComms.Starlight.Media;
using VoiceChatPlugin.VoiceChat;
using Xunit;

namespace PerfectComms.Starlight.Tests;

public sealed class AndroidVoiceFilterTests
{
    private const int Frame = ManagedOpusEncoder.FrameSamples;

    [Theory]
    [InlineData(0, 0.36f, 1f)]
    [InlineData(3777, -0.36f, 1f)]
    [InlineData(14009, 0.36f, 1f)]
    [InlineData(3777, 0.36f, 0.3f)]
    public void DelayedSpeakerEchoAndReflectionAreRemovedWithoutDuckingLocalSpeech(
        int delay, float directGain, float localVolume)
    {
        var canceller = new AndroidEchoCanceller();
        var random = new Random(188);
        var remote = new float[100 * Frame];
        var stereo = new float[Frame * 2];
        var mic = new float[Frame];
        double echoPower = 0, residualPower = 0, speechPower = 0, speechError = 0;
        for (int block = 0; block < 100; block++)
        {
            for (int i = 0; i < Frame; i++)
            {
                int t = block * Frame + i;
                float sample = (random.NextSingle() - 0.5f) * 0.24f;
                if (t > 0) sample += 0.8f * remote[t - 1];
                remote[t] = sample;
                stereo[2 * i] = 1.5f * sample;
                stereo[2 * i + 1] = 0.5f * sample;
                int source = t - delay;
                float echo = source < 0 ? 0f : directGain * remote[source];
                if (source >= 31) echo += 0.10f * remote[source - 31];
                mic[i] = echo + (block >= 80 ? localVolume * Speech(t) : 0f);
                if (block is >= 50 and < 80) echoPower += echo * echo;
            }
            canceller.WritePlayback(stereo.AsSpan(0, 514));
            canceller.WritePlayback(stereo.AsSpan(514));
            canceller.Cancel(mic);
            if (block < 50) continue;
            for (int i = 0; i < Frame; i++)
            {
                if (block < 80) residualPower += mic[i] * mic[i];
                else
                {
                    float speech = localVolume * Speech(block * Frame + i);
                    float error = mic[i] - speech;
                    speechPower += speech * speech;
                    speechError += error * error;
                }
            }
        }
        Assert.InRange(residualPower / echoPower, 0, 0.03);
        Assert.InRange(speechError / speechPower, 0, 0.10);
    }

    [Fact]
    public void DelayReacquiresAfterOutputRouteChangeWithoutSuppressingUnrelatedFrames()
    {
        var canceller = new AndroidEchoCanceller();
        var random = new Random(7);
        var stereo = new float[Frame * 2];
        var mic = new float[Frame];
        var remote = new float[Frame * 60];
        for (int t = 0; t < remote.Length; t++) remote[t] = random.NextSingle() - 0.5f;
        double before = 0, after = 0;
        for (int block = 0; block < 60; block++)
        {
            int delay = block < 25 ? 256 : 6183;
            for (int i = 0; i < Frame; i++)
            {
                int t = block * Frame + i;
                stereo[2 * i] = stereo[2 * i + 1] = remote[t];
                mic[i] = t < delay ? 0 : 0.22f * remote[t - delay];
            }
            canceller.WritePlayback(stereo);
            if (block is >= 25 and < 31)
            {
                for (int i = 0; i < Frame; i++) mic[i] = Speech(block * Frame + i);
                var clean = mic.ToArray();
                canceller.Cancel(mic);
                Assert.Equal(clean, mic);
                continue;
            }
            bool measure = block is >= 12 and < 25 or >= 45;
            if (measure) before += Power(mic);
            canceller.Cancel(mic);
            if (measure) after += Power(mic);
        }
        Assert.InRange(after / before, 0, 0.01);
    }

    [Fact]
    public void InvalidSamplesDoNotPoisonTheNextCapture()
    {
        var filter = new AndroidVoiceFilter();
        var mic = new float[Frame];
        mic[32] = float.NaN;
        mic[81] = float.NegativeInfinity;
        filter.Process(mic, true, false, true);
        Assert.Equal(0d, Power(mic));
        for (int i = 0; i < Frame; i++) mic[i] = Speech(i);
        filter.Process(mic, true, false, true);
        Assert.InRange(Power(mic), 0.5, 2);
    }

    [Fact]
    public void UnrelatedPlaybackAndSilenceNeverReplaceTheMicrophone()
    {
        var canceller = new AndroidEchoCanceller();
        var random = new Random(67);
        var stereo = new float[Frame * 2];
        var mic = new float[Frame];
        var original = new float[Frame];
        for (int frame = 0; frame < 32; frame++)
        {
            for (int i = 0; i < stereo.Length; i++) stereo[i] = random.NextSingle() - 0.5f;
            for (int i = 0; i < Frame; i++) original[i] = frame % 2 == 0 ? Speech(frame * Frame + i) : 0f;
            original.CopyTo(mic, 0);
            canceller.WritePlayback(stereo);
            canceller.Cancel(mic);
            Assert.Equal(original, mic);
        }
    }

    [Fact]
    public void CaptureResetCannotUseAudioFromThePreviousSession()
    {
        var canceller = new AndroidEchoCanceller();
        var random = new Random(22);
        var stereo = new float[Frame * 8];
        var mic = new float[Frame];
        for (int i = 0; i < stereo.Length / 2; i++)
            stereo[2 * i] = stereo[2 * i + 1] = random.NextSingle() - 0.5f;
        canceller.WritePlayback(stereo);
        for (int frame = 0; frame < 4; frame++)
        {
            if (frame == 2) canceller.Reset();
            for (int i = 0; i < Frame; i++) mic[i] = stereo[(frame * Frame + i) * 2] * 0.3f;
            float[] original = mic.ToArray();
            canceller.Cancel(mic);
            if (frame == 1) Assert.InRange(Power(mic) / Power(original), 0, 0.01);
            else Assert.Equal(original, mic);
        }
    }

    [Fact]
    public void StrongerSuppressionReducesSteadyNoiseFurtherAndPreservesSpeechOnset()
    {
        var normal = new AndroidVoiceFilter();
        var strong = new AndroidVoiceFilter();
        var random = new Random(57);
        var a = new float[Frame];
        var b = new float[Frame];
        double input = 0, normalPower = 0, strongPower = 0;
        for (int frame = 0; frame < 100; frame++)
        {
            for (int i = 0; i < Frame; i++) a[i] = (random.NextSingle() - 0.5f) * 0.018f;
            a.CopyTo(b, 0);
            if (frame >= 75) input += Power(a);
            normal.Process(a, true, false, true);
            strong.Process(b, true, true, true);
            if (frame < 75) continue;
            normalPower += Power(a);
            strongPower += Power(b);
        }
        Assert.InRange(normalPower / input, 0, 0.25);
        Assert.InRange(strongPower / normalPower, 0, 0.50);
        for (int i = 0; i < Frame; i++) b[i] = Speech(i);
        double speech = Power(b);
        strong.Process(b, true, true, true);
        Assert.InRange(Power(b) / speech, 0.6, 1.3);
    }

    [Fact]
    public void GainLiftsQuietSpeechBeforeManualVolumeButDoesNotBoostNoiseOrClipASuddenPeak()
    {
        var filter = new AndroidVoiceFilter();
        var mic = new float[Frame];
        var random = new Random(145);
        for (int i = 0; i < Frame; i++) mic[i] = (random.NextSingle() - 0.5f) * 0.03f;
        float[] noise = mic.ToArray();
        for (int frame = 0; frame < 30; frame++) filter.Process(mic, false, true, true);
        Assert.Equal(noise, mic);

        using var encoder = new ManagedOpusEncoder();
        encoder.Configure(0.5f, 0.012f, 0f);
        var packet = new byte[ManagedOpusEncoder.MaxPacketBytes];
        for (int frame = 0; frame < 60; frame++)
        {
            for (int i = 0; i < Frame; i++) mic[i] = Speech(frame * Frame + i) * 0.25f;
            filter.Process(mic, false, false, true);
        }
        encoder.Encode(mic, packet, out float peak, out bool speaking);
        Assert.True(speaking);
        Assert.InRange(peak, 0.018f, 0.025f);
        mic[0] = 1f;
        filter.Process(mic, false, false, true);
        Assert.InRange(mic[0], 0.85f, 0.91f);
        for (int frame = 0; frame < 20; frame++)
        {
            for (int i = 0; i < Frame; i++) mic[i] = Speech(frame * Frame + i) * 10f;
            filter.Process(mic, false, false, true);
        }
        Assert.InRange(Math.Sqrt(Power(mic) / Frame), 0.10, 0.18);
    }

    [Fact]
    public void FilterResetAndLiveBypassDiscardPriorAudioAndLearnedGain()
    {
        var filter = new AndroidVoiceFilter();
        var input = new float[Frame];
        for (int i = 0; i < Frame; i++) input[i] = Speech(i) * 0.25f;
        var mic = new float[Frame];
        for (int i = 0; i < 32; i++)
        {
            input.CopyTo(mic, 0);
            filter.Process(mic, true, true, true);
        }
        Assert.True(Power(mic) > Power(input) * 3);
        input.CopyTo(mic, 0);
        filter.Process(mic, false, true, false);
        Assert.Equal(input, mic);
        filter.Process(mic, true, true, true);
        filter.Reset();
        Array.Clear(mic);
        filter.Process(mic, true, true, true);
        Assert.Equal(0d, Power(mic));
        input.CopyTo(mic, 0);
        filter.Process(mic, true, true, true);
        Assert.InRange(Power(mic) / Power(input), 0.7, 1.4);
    }

    [Fact]
    public void LatePeakDoesNotCutGainAtTheBeginningOfTheFrame()
    {
        var filter = new AndroidVoiceFilter();
        var mic = new float[Frame];
        for (int frame = 0; frame < 60; frame++)
        {
            for (int i = 0; i < Frame; i++) mic[i] = Speech(frame * Frame + i) * 0.25f;
            filter.Process(mic, false, false, true);
        }
        float previousGain = mic[^1] / (Speech(60 * Frame - 1) * 0.25f);
        for (int i = 0; i < Frame; i++) mic[i] = Speech(60 * Frame + i) * 0.25f;
        float first = mic[0];
        mic[Frame / 2] = 0.5f;
        mic[^1] = 1f;
        filter.Process(mic, false, false, true);
        Assert.InRange(mic[0] / first, previousGain * 0.99f, previousGain * 1.01f);
        Assert.InRange(mic.Max(MathF.Abs), 0.85f, 0.91f);
        Assert.InRange(mic[^1], 0.85f, 0.91f);
    }

    [Fact]
    public void SuppressionSettlesToDigitalSilenceAfterSpeech()
    {
        var filter = new AndroidVoiceFilter();
        var mic = new float[Frame];
        for (int i = 0; i < Frame; i++) mic[i] = Speech(i);
        filter.Process(mic, true, false, true);
        for (int frame = 0; frame < 25; frame++)
        {
            Array.Clear(mic);
            filter.Process(mic, true, false, true);
        }
        Assert.Equal(0f, mic.Max(MathF.Abs));
    }

    [Fact]
    public void StreamingPlaybackAndMicrophoneProcessingDoNotAllocatePerFrame()
    {
        var filter = new AndroidVoiceFilter();
        var echo = new AndroidEchoCanceller();
        var stereo = new float[Frame * 2];
        var mic = new float[Frame];
        var random = new Random(20);
        long before = 0;
        for (int frame = 0; frame < 60; frame++)
        {
            if (frame == 10) before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < Frame; i++)
            {
                float sample = random.NextSingle() - 0.5f;
                stereo[2 * i] = stereo[2 * i + 1] = sample;
                mic[i] = 0.4f * sample + Speech(i);
            }
            echo.WritePlayback(stereo);
            echo.Cancel(mic);
            filter.Process(mic, true, false, true);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0L, allocated);
    }

    private static float Speech(int t)
    {
        float phase = 2f * MathF.PI * 211f * t / 48000f;
        return 0.045f * MathF.Sin(phase) + 0.018f * MathF.Sin(phase * 2f) + 0.008f * MathF.Sin(phase * 5f);
    }

    private static double Power(float[] samples)
    {
        double energy = 0;
        foreach (float value in samples) energy += value * value;
        return energy;
    }
}
