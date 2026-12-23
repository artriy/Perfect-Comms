using PerfectComms.Starlight.Media;
using VoiceChatPlugin.VoiceChat;
using Xunit;

namespace PerfectComms.Starlight.Tests;

public sealed class AndroidVoicePlaybackTests
{
    [Theory]
    [InlineData(48000, 512)]
    [InlineData(48000, 4096)]
    [InlineData(24000, 2048)]
    [InlineData(24000, 4096)]
    [InlineData(16000, 2048)]
    [InlineData(16000, 4096)]
    [InlineData(22050, 4096)]
    [InlineData(11025, 2048)]
    [InlineData(8000, 2048)]
    [InlineData(44100, 8192)]
    [InlineData(44100, 4096)]
    [InlineData(44100, 1024)]
    [InlineData(96000, 256)]
    public void ContinuousOpusSpeechHasNoMissingMixerBlocks(int rate, int frames)
    {
        using var engine = new ManagedVoiceEngine();
        using var encoder = new ManagedOpusEncoder();
        engine.AddPeerForTest("peer");
        engine.ConfigureGameState(false, 1f, [new ManagedPeerRoute("peer", 1f, 0f, 0, false)]);
        var playback = new AndroidVoicePlayback(new AndroidMicrophoneMonitor(), engine.ReadPlayback, () => engine.PlaybackVersion);
        var mic = new float[ManagedOpusEncoder.FrameSamples];
        var encoded = new byte[ManagedOpusEncoder.MaxPacketBytes];
        var output = new float[frames * 2];
        ushort sent = 0;
        for (int t = 0; t < rate * 2; t += frames)
        {
            while ((sent + 1) * rate <= t * 50)
            {
                uint timestamp = (uint)(sent * mic.Length);
                for (int i = 0; i < mic.Length; i++)
                    mic[i] = 0.3f * MathF.Sin((timestamp + i) * MathF.Tau * 270f / 48000);
                int size = encoder.Encode(mic, encoded, out _, out _);
                Assert.True(engine.IngestOpusForTest("peer", 1, 1, ++sent, timestamp, encoded[..size]));
                engine.PumpPlaybackFrameForTest();
            }
            playback.Render(output, 2, rate);
            if (t >= rate / 4)
                Assert.True(output.Any(sample => MathF.Abs(sample) > 0.01f), $"Missing audio at frame {t}");
        }
        Assert.Equal(engine.PlaybackPrimingZeroFilledSamples, engine.PlaybackZeroFilledSamples);
        Assert.Equal(0, engine.PlaybackSkippedSamples);
        Assert.Equal(0, engine.PlaybackDroppedSamples);
    }

    [Theory]
    [InlineData(48000, 4096)]
    [InlineData(24000, 2048)]
    [InlineData(24000, 4096)]
    [InlineData(16000, 4096)]
    [InlineData(22050, 4096)]
    public void RecoveringFromAFullQueueKeepsEnoughStereoForTheDeviceCallback(int rate, int frames)
    {
        using var engine = new ManagedVoiceEngine();
        var playback = new AndroidVoicePlayback(new AndroidMicrophoneMonitor(), engine.ReadPlayback, () => engine.PlaybackVersion);
        var queued = new float[1920 * 16];
        for (int i = 0; i < queued.Length; i += 2)
        {
            queued[i] = i / (float)queued.Length;
            queued[i + 1] = -queued[i];
        }
        engine.QueuePlaybackForTest(queued);
        var output = new float[frames * 2];
        playback.Render(output, 2, rate);
        Assert.Equal(0, engine.PlaybackUnderruns);
        Assert.Equal(0, engine.PlaybackZeroFilledSamples);
        Assert.Equal(1920, engine.PlaybackDepthSamples);
        float onset = 1f - (frames * 96_000 / rate + 1920) / (float)queued.Length;
        Assert.InRange(output[0], onset, onset + 0.001f);
        Assert.InRange(output[^2], 0.937f, 0.938f);
        for (int i = 0; i < output.Length; i += 2)
            Assert.Equal(-output[i], output[i + 1]);

        var block = queued[^1920..];
        int produced = 0;
        for (int callback = 1; callback <= 15; callback++)
        {
            while ((produced + 1) * rate <= callback * frames * 50)
            {
                engine.QueuePlaybackForTest(block);
                produced++;
            }
            playback.Render(output, 2, rate);
            Assert.Equal(0, engine.PlaybackUnderruns);
            Assert.True(output[^2] > 0.93f);
        }
    }

    [Theory]
    [InlineData(24_000, 96)]
    [InlineData(16_000, 200)]
    public void RateConversionCanRecoverAFullCallbackAcrossMultipleMixerBlocks(int rate, int deficit)
    {
        using var engine = new ManagedVoiceEngine();
        var playback = new AndroidVoicePlayback(new AndroidMicrophoneMonitor(), engine.ReadPlayback, () => engine.PlaybackVersion);
        var prime = new float[ManagedVoiceEngine.PlaybackPrimeSamples];
        engine.QueuePlaybackForTest(prime);
        engine.ReadPlayback(prime, prime.Length);
        const int frames = 4096;
        int input = frames * 48_000 / rate - deficit;
        var voice = new float[input * 2];
        for (int i = 0; i < input; i++)
        {
            voice[2 * i] = (float)(i + 1) / input;
            voice[2 * i + 1] = -voice[2 * i];
        }
        engine.QueuePlaybackForTest(voice);
        var output = new float[frames * 2];
        playback.Render(output, 2, rate);
        Assert.Equal(0, engine.PlaybackUnderruns);
        Assert.Equal(0, engine.PlaybackZeroFilledSamples);
        Assert.InRange(output[^2], 0.999f, 1f);
        for (int i = 0; i < output.Length; i += 2)
        {
            Assert.Equal(-output[i], output[i + 1]);
            if (i > 0) Assert.True(output[i] > output[i - 2]);
        }
    }

    [Theory]
    [InlineData(15)]
    [InlineData(30)]
    [InlineData(60)]
    public void SenderPacesBatchedMicrophoneReadsAndRecoversAfterAUiStall(int fps)
    {
        var clock = new AndroidSendClock();
        long frequency = System.Diagnostics.Stopwatch.Frequency;
        var queued = new Queue<long>();
        var sent = new List<int>();
        int tick = 0;
        int produced = 0;
        for (int ms = 0; ms < 2400; ms++)
        {
            long now = ms * frequency / 1000;
            if (ms * fps >= tick * 1000 && ms is < 800 or >= 940)
            {
                tick = ms * fps / 1000 + 1;
                while (produced < 100 && (produced + 1) * 20 <= ms)
                {
                    queued.Enqueue(now);
                    produced++;
                }
            }
            if (queued.Count == 0 || clock.WaitMilliseconds(now) > 0) continue;
            Assert.False(AndroidSendClock.Expired(now, queued.Dequeue()));
            if (sent.Count > 0) Assert.True(ms - sent[^1] >= 15);
            sent.Add(ms);
            clock.Sent(now, queued.Count);
        }
        Assert.Equal(100, sent.Count);
        Assert.InRange(sent[^1], 2000, 2050);
        Assert.Contains(sent.Zip(sent.Skip(1), (a, b) => b - a), distance => distance is >= 15 and < 20);
    }

    [Fact]
    public void ASecondQueuedFrameDoesNotLeaveTheSenderOneFrameBehind()
    {
        var clock = new AndroidSendClock();
        long frame = System.Diagnostics.Stopwatch.Frequency / 50;
        long now = 3 * frame;
        clock.Sent(now, 1);
        for (int i = 0; i < 4; i++)
        {
            now += frame * 3 / 4;
            Assert.Equal(0, clock.WaitMilliseconds(now));
            clock.Sent(now, i < 3 ? 1 : 0);
        }
        Assert.Equal(20, clock.WaitMilliseconds(now));
    }

    [Fact]
    public void SenderDoesNotAccumulateClockDriftOrSendExpiredFrames()
    {
        var clock = new AndroidSendClock();
        long frame = System.Diagnostics.Stopwatch.Frequency / 50;
        clock.Sent(0, 0);
        for (int i = 0; i < 200; i++)
        {
            long now = frame * (i + 1);
            Assert.Equal(0, clock.WaitMilliseconds(now));
            clock.Sent(now + frame / 20, 0);
            Assert.InRange(clock.WaitMilliseconds(now + frame / 20), 19, 20);
        }
        Assert.False(AndroidSendClock.Expired(10 * frame, 0));
        Assert.True(AndroidSendClock.Expired(10 * frame + 1, 0));
    }

    [Theory]
    [InlineData(44100, 2)]
    [InlineData(48000, 2)]
    [InlineData(48000, 1)]
    [InlineData(96000, 2)]
    public void DeafeningSilencesTheFirstFrameWithoutChangingTheOutputFormat(int rate, int channels)
    {
        using var engine = new ManagedVoiceEngine();
        var playback = new AndroidVoicePlayback(new AndroidMicrophoneMonitor(), engine.ReadPlayback, () => engine.PlaybackVersion);
        var voice = Enumerable.Repeat(0.5f, ManagedVoiceEngine.PlaybackPrimeSamples).ToArray();
        var output = new float[512 * channels];
        engine.QueuePlaybackForTest(voice);
        playback.Render(output, channels, rate);
        Assert.Equal(0.5f, output[^1]);

        engine.ConfigureGameState(true, 1f, []);
        playback.Render(output, channels, rate);
        Assert.All(output, sample => Assert.Equal(0f, sample));

        engine.ConfigureGameState(false, 1f, []);
        engine.QueuePlaybackForTest(voice);
        playback.Render(output, channels, rate);
        Assert.Equal(0.5f, output[^1]);
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(96000)]
    public void DeafeningAfterReadDiscardsTheInFlightBlockAndItsHistory(int rate)
    {
        using var engine = new ManagedVoiceEngine();
        engine.QueuePlaybackForTest(Enumerable.Repeat(0.5f, ManagedVoiceEngine.PlaybackPrimeSamples).ToArray());
        void ReadAndDeafen(float[] samples, int count, int samplesLeft, bool firstBlock)
        {
            engine.ReadPlayback(samples, count, samplesLeft, firstBlock);
            engine.ConfigureGameState(true, 1f, []);
        }

        var playback = new AndroidVoicePlayback(new AndroidMicrophoneMonitor(), ReadAndDeafen, () => engine.PlaybackVersion);
        var output = new float[1024];
        playback.Render(output, 2, rate);
        Assert.All(output, sample => Assert.Equal(0f, sample));
        playback.Render(output, 2, rate);
        Assert.All(output, sample => Assert.Equal(0f, sample));
    }

    [Fact]
    public void MutingAPeerThenRestoringItBetweenCallbacksCannotReplayOldVoice()
    {
        using var engine = new ManagedVoiceEngine();
        engine.AddPeerForTest("peer");
        var audible = new ManagedPeerRoute("peer", 1f, 0f, 0, false);
        engine.ConfigureGameState(false, 1f, [audible]);
        var playback = new AndroidVoicePlayback(new AndroidMicrophoneMonitor(), engine.ReadPlayback, () => engine.PlaybackVersion);
        var output = new float[1024];
        engine.QueuePlaybackForTest(Enumerable.Repeat(0.5f, ManagedVoiceEngine.PlaybackPrimeSamples).ToArray());
        playback.Render(output, 2, 96000);
        Assert.Equal(0.5f, output[^1]);

        engine.ConfigureGameState(false, 1f, []);
        engine.ConfigureGameState(false, 1f, [audible]);
        engine.QueuePlaybackForTest(Enumerable.Repeat(-0.5f, ManagedVoiceEngine.PlaybackPrimeSamples).ToArray());
        playback.Render(output, 2, 96000);
        Assert.All(output, sample => Assert.True(sample <= 0f));
        Assert.Equal(-0.5f, output[^1]);
    }

    [Fact]
    public void CancellingPreviewClearsRateConverterHistoryBeforeNextRender()
    {
        var monitor = new AndroidMicrophoneMonitor();
        var test = monitor.Begin(1f);
        var playback = new AndroidVoicePlayback(monitor);
        var captured = Enumerable.Repeat(0.8f, 144_000).ToArray();
        test.Write(captured.AsSpan(0, 143_999));
        var output = new float[1024];
        playback.Render(output, 2, 44100);
        Assert.All(output, sample => Assert.Equal(0f, sample));
        test.Write(captured.AsSpan(143_999));
        playback.Render(output, 2, 44100);
        Assert.All(output, sample => Assert.Equal(0f, sample));
        test.Tick(3_000, captureReleased: true);
        playback.Render(output, 2, 44100);
        Assert.Contains(output, sample => sample > 0.3f);
        monitor.Cancel();
        playback.Render(output, 2, 44100);
        Assert.All(output, sample => Assert.Equal(0f, sample));
    }

    [Fact]
    public void DifferentMixerBlockSizesPreserveStereoPhaseAcrossRateConversion()
    {
        int consumed = 0;
        void Ramp(float[] samples, int count, int samplesLeft, bool firstBlock)
        {
            for (int i = 0; i < count; i += 2)
            {
                samples[i] = ++consumed / 48000f;
                samples[i + 1] = -samples[i];
            }
        }
        var playback = new AndroidVoicePlayback(new AndroidMicrophoneMonitor(), Ramp, static () => 0);
        int rendered = 0;
        foreach (int frames in new[] { 512, 256, 1024, 441, 8192 })
        {
            var output = new float[frames * 2];
            playback.Render(output, 2, 44100);
            for (int i = 0; i < frames; i++)
            {
                float expected = (rendered + i + 1) / 44100f - 1f / 48000;
                Assert.Equal(expected, output[i * 2], 0.000001f);
                Assert.Equal(-expected, output[i * 2 + 1], 0.000001f);
            }
            rendered += frames;
        }
        Assert.Equal(rendered * 48000 / 44100, consumed);
    }

    [Fact]
    public void SwitchingToMonoCombinesBothChannelsAndReturnsToStereoWithoutStaleAudio()
    {
        using var engine = new ManagedVoiceEngine();
        var voice = new float[ManagedVoiceEngine.PlaybackPrimeSamples];
        for (int i = 0; i < voice.Length; i += 2)
        {
            voice[i] = 0.6f;
            voice[i + 1] = -0.2f;
        }
        engine.QueuePlaybackForTest(voice);
        var playback = new AndroidVoicePlayback(new AndroidMicrophoneMonitor(), engine.ReadPlayback, () => engine.PlaybackVersion);
        var output = new float[512];
        playback.Render(output, 2, 48000);
        Assert.Equal(0.6f, output[0]);
        Assert.Equal(-0.2f, output[1]);
        playback.Render(output, 1, 24000);
        Assert.All(output, sample => Assert.Equal(0.2f, sample, 0.00001f));
        engine.ConfigureGameState(true, 1f, []);
        playback.Render(output, 2, 48000);
        Assert.All(output, sample => Assert.Equal(0f, sample));
    }
}
