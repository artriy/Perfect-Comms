using PerfectComms.Starlight.Media;
using VoiceChatPlugin.VoiceChat;
using Xunit;

namespace PerfectComms.Starlight.Tests;

public sealed class AndroidVoicePlaybackTests
{
    [Theory]
    [InlineData(48000, 512)]
    [InlineData(44100, 1024)]
    [InlineData(96000, 256)]
    public void ContinuousOpusSpeechHasNoMissingMixerBlocks(int rate, int frames)
    {
        using var engine = new ManagedVoiceEngine();
        using var encoder = new ManagedOpusEncoder();
        engine.AddPeerForTest("peer");
        engine.ConfigureGameState(false, 1f, [new ManagedPeerRoute("peer", 1f, 0f, 0, false)]);
        var playback = new AndroidVoicePlayback(new AndroidMicrophoneMonitor(), engine.ReadPlayback);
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
    [InlineData(15, false)]
    [InlineData(30, false)]
    [InlineData(60, false)]
    [InlineData(30, true)]
    public void MonitorStaysContinuousBetweenGameThreadCaptureBatches(int fps, bool delayed)
    {
        var monitor = new AndroidMicrophoneMonitor();
        monitor.Configure(true, delayed, 1f);
        var playback = new AndroidVoicePlayback(monitor);
        var input = Enumerable.Repeat(0.25f, 960).ToArray();
        var output = new float[1024];
        int captured = 0;
        int tick = 48000 / fps;
        int firstSound = -1;
        for (int t = 0; t < 48000 * 3; t += 512)
        {
            while (captured + input.Length <= t / tick * tick)
            {
                monitor.Write(input, input.Length);
                captured += input.Length;
            }
            playback.Render(output, 2, 48000);
            if (firstSound >= 0)
                Assert.True(output.All(sample => sample > 0.24f), $"Gap at frame {t}");
            else if (output[^1] > 0f)
                firstSound = t;
        }
        if (delayed) Assert.InRange(firstSound, 48000, 50400);
        else Assert.InRange(firstSound, 0, 7200);
    }

    [Fact]
    public void DifferentMixerBlockSizesPreserveStereoPhaseAcrossRateConversion()
    {
        int consumed = 0;
        void Ramp(float[] samples, int count)
        {
            for (int i = 0; i < count; i += 2)
            {
                samples[i] = ++consumed / 48000f;
                samples[i + 1] = -samples[i];
            }
        }
        var playback = new AndroidVoicePlayback(new AndroidMicrophoneMonitor(), Ramp);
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
        var voice = new float[1920 * 4];
        for (int i = 0; i < voice.Length; i += 2)
        {
            voice[i] = 0.6f;
            voice[i + 1] = -0.2f;
        }
        engine.QueuePlaybackForTest(voice);
        var playback = new AndroidVoicePlayback(new AndroidMicrophoneMonitor(), engine.ReadPlayback);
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
