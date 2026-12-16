using System;
using VoiceChatPlugin.VoiceChat;
using Xunit;

namespace PerfectComms.Starlight.Tests;

public sealed class AndroidOutputTestTests
{
    [Fact]
    public void MissingAudioHostLeavesOutputIdleWithoutRequestingTheMicrophone()
    {
        var permission = new MicrophonePermission(() => false, () => throw new InvalidOperationException());
        using var preview = new FirstRunAudioPreview(permission);
        var draft = new FirstRunSetupDraft { MasterVolume = 1f };
        preview.PlayTestSound(draft);
        Assert.False(preview.IsSpeakerTestBusy);
        Assert.False(preview.OutputTestCompleted);
        Assert.Contains("Try again", preview.OutputStatus);
        preview.StopAllTests();
        Assert.False(preview.IsMicrophoneTestActive);
    }

    [Theory]
    [InlineData(512, 0.1f)]
    [InlineData(1920, 1f)]
    [InlineData(2048, 1f)]
    [InlineData(65536, 2f)]
    public void PlaybackMatchesTheSetupChimeAndSilencesTheLastBuffer(int blockSize, float volume)
    {
        var playback = new FirstRunToneGenerator.Playback(volume);
        int length = FirstRunToneGenerator.SampleFrames * 2;
        int padded = (length + blockSize - 1) / blockSize * blockSize;
        var output = new float[padded + blockSize];
        Array.Fill(output, float.NaN);
        for (int offset = 0; offset < padded; offset += blockSize)
        {
            Assert.False(playback.Complete);
            playback.Read(output.AsSpan(offset, blockSize));
        }
        Assert.True(playback.Complete);
        playback.Read(output.AsSpan(padded));
        for (int frame = 0; frame < FirstRunToneGenerator.FrameCount; frame++)
        {
            var expected = FirstRunToneGenerator.CreateFrame(frame, volume);
            Assert.True(output.AsSpan(frame * expected.Length, expected.Length).SequenceEqual(expected));
        }
        for (int i = length; i < output.Length; i++) Assert.Equal(0f, output[i]);
    }

    [Fact]
    public void APreviousClipCannotAdvanceAReplay()
    {
        var previous = new FirstRunToneGenerator.Playback(1f);
        var output = new float[SidecarProtocol.AudioOutSamples];
        previous.Read(output);
        var replay = new FirstRunToneGenerator.Playback(0.5f);
        previous.Read(output);
        replay.Read(output);
        Assert.Equal(FirstRunToneGenerator.CreateFrame(0, 0.5f), output);
        Assert.False(replay.Complete);
    }
}
