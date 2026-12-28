using System.Collections.Concurrent;
using System.Diagnostics;
using PerfectComms.Starlight.Media;
using VoiceChatPlugin.VoiceChat;
using Xunit;

namespace PerfectComms.Starlight.Tests;

public sealed class ManagedVoiceEngineTests
{
    [Fact]
    public void MicDeactivationDiscardsAPartialCaptureFrame()
    {
        using var engine = new ManagedVoiceEngine();
        var capture = new float[ManagedOpusEncoder.FrameSamples];
        FillSignal(capture, 0, 440f, 0.2f);

        Assert.True(engine.Start());
        engine.SetInput(1f, 0f, 0f);
        engine.SetMicActive(true);
        engine.PushMic(capture, ManagedOpusEncoder.FrameSamples / 2, 0);
        Assert.Equal(0L, engine.EncodedFrames);

        engine.SetMicActive(false);
        engine.SetMicActive(true);
        engine.PushMic(capture, ManagedOpusEncoder.FrameSamples / 2, 0);
        Assert.Equal(0L, engine.EncodedFrames);

        engine.PushMic(capture, ManagedOpusEncoder.FrameSamples / 2, 0);
        Assert.Equal(1L, engine.EncodedFrames);
    }

    [Fact]
    public async Task ConcurrentStartAndDisposeCompletesWithTheEngineDisposed()
    {
        var engine = new ManagedVoiceEngine();
        using var ready = new CountdownEvent(2);
        using var release = new ManualResetEventSlim();
        var token = TestContext.Current.CancellationToken;
        Task<bool> start = Task.Factory.StartNew(() =>
        {
            ready.Signal();
            release.Wait(token);
            return engine.Start();
        }, token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Task dispose = Task.Factory.StartNew(() =>
        {
            ready.Signal();
            release.Wait(token);
            engine.Dispose();
        }, token, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        bool tasksReady = ready.Wait(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);
        var elapsed = Stopwatch.StartNew();
        release.Set();
        try
        {
            Assert.True(tasksReady);
            await Task.WhenAll(start, dispose).WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(5));
            Assert.False(engine.IsRunning);
            Assert.False(engine.Start());
        }
        finally
        {
            release.Set();
            engine.Dispose();
        }
    }

    [Fact]
    public async Task MobileClientReapsATimedOutEngineExactlyOnceAfterItsActiveCallReturns()
    {
        var client = new MobileVoiceClient();
        using var acquired = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Task? activeCall = null;
        try
        {
            Assert.True(client.Start());
            activeCall = Task.Run(
                () => Assert.True(client.HoldEngineCallForTest(acquired, release)),
                TestContext.Current.CancellationToken);
            Assert.True(acquired.Wait(
                TimeSpan.FromSeconds(2),
                TestContext.Current.CancellationToken));

            await Task.Run(client.Dispose, TestContext.Current.CancellationToken).WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);
            Assert.False(activeCall.IsCompleted);
            Assert.Equal(0, client.EngineDisposalCountForTest);

            release.Set();
            await activeCall.WaitAsync(
                TimeSpan.FromSeconds(2),
                TestContext.Current.CancellationToken);
            Assert.True(SpinWait.SpinUntil(
                () => client.EngineDisposalCountForTest == 1,
                TimeSpan.FromSeconds(5)));

            client.Dispose();
            Assert.Equal(1, client.EngineDisposalCountForTest);
        }
        finally
        {
            release.Set();
            if (activeCall != null)
            {
                try
                {
                    await activeCall.WaitAsync(
                        TimeSpan.FromSeconds(2),
                        TestContext.Current.CancellationToken);
                }
                catch { }
            }
            client.Dispose();
        }
    }

    [Theory]
    [InlineData(true, false, true, true, false)]
    [InlineData(false, true, true, true, false)]
    [InlineData(false, false, false, true, false)]
    [InlineData(false, false, true, false, false)]
    [InlineData(false, false, true, true, true)]
    public void AndroidMicrophoneDoesNotResumeWhenAnyLifecycleGateRejects(
        bool disposed,
        bool paused,
        bool permitted,
        bool requested,
        bool muted)
    {
        Assert.False(PerfectCommsVoiceBackend.ShouldResumeAndroidMicrophone(
            disposed,
            paused,
            permitted,
            requested,
            muted,
            monitoring: false));
    }

    [Fact]
    public void AndroidMicrophoneResumesOnlyForALivePermittedRequestedUnmutedRoom()
    {
        Assert.True(PerfectCommsVoiceBackend.ShouldResumeAndroidMicrophone(
            disposed: false,
            paused: false,
            permitted: true,
            requested: true,
            muted: false,
            monitoring: false));
    }

    [Theory]
    [InlineData(false, false, true, true)]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, true, false)]
    [InlineData(false, false, false, false)]
    public void ActiveLocalMonitorCanResumeWhileTransmitStaysMuted(
        bool disposed, bool paused, bool permitted, bool expected)
    {
        Assert.Equal(expected, PerfectCommsVoiceBackend.ShouldResumeAndroidMicrophone(
            disposed, paused, permitted, requested: true, muted: true, monitoring: true));
    }

    [Fact]
    public void DeafeningDiscardsAlreadyQueuedPlayback()
    {
        using var engine = new ManagedVoiceEngine();
        var queued = new float[ManagedOpusEncoder.FrameSamples * 2 * 4];
        Array.Fill(queued, 0.5f);
        engine.ConfigureGameState(false, 1f, []);
        engine.QueuePlaybackForTest(queued);
        Assert.Equal(queued.Length, engine.PlaybackDepthSamples);

        engine.ConfigureGameState(true, 1f, []);

        Assert.Equal(0, engine.PlaybackDepthSamples);
        var playback = new float[ManagedOpusEncoder.FrameSamples * 2];
        engine.ReadPlayback(playback, playback.Length);
        Assert.All(playback, sample => Assert.Equal(0f, sample));
    }

    [Fact]
    public void RtpIngressOverflowRetainsNewestPacketsAndCountsDrops()
    {
        var ingress = new ManagedVoiceEngine.RtpIngressRing(4, 8);

        for (ushort sequence = 1; sequence <= 7; sequence++)
        {
            byte[] payload = [(byte)sequence];
            Assert.True(ingress.TryWrite(
                sequence,
                (uint)sequence * (uint)ManagedOpusEncoder.FrameSamples,
                new ArraySegment<byte>(payload),
                sequence * 23L,
                out bool dropped));
            Assert.Equal(sequence > 4, dropped);
        }

        Assert.Equal(3L, ingress.DroppedPackets);
        var output = new byte[8];
        for (ushort sequence = 4; sequence <= 7; sequence++)
        {
            Assert.True(ingress.TryRead(output, out ushort actual, out uint timestamp, out int length, out long arrival));
            Assert.Equal(sequence * 23L, arrival);
            Assert.Equal(sequence, actual);
            Assert.Equal((uint)sequence * (uint)ManagedOpusEncoder.FrameSamples, timestamp);
            Assert.Equal(1, length);
            Assert.Equal((byte)sequence, output[0]);
        }
        Assert.False(ingress.TryRead(output, out _, out _, out _, out _));
    }

    [Fact]
    public void ClockDriftCompressesStereoWithoutSkippingTheQueuedOnset()
    {
        using var engine = new ManagedVoiceEngine();
        const int size = ManagedOpusEncoder.FrameSamples * 2;
        var queued = new float[size * 9];
        for (int i = 0; i < queued.Length; i += 2)
        {
            queued[i] = i + 1;
            queued[i + 1] = -queued[i];
        }
        engine.QueuePlaybackForTest(queued);
        var output = new float[size];
        engine.ReadPlayback(output, size);
        Assert.Equal(1f, output[0]);
        Assert.InRange(output[^2], size + 1f, size * 1.03f);
        for (int i = 0; i < size; i += 2) Assert.Equal(-output[i], output[i + 1]);
        Assert.Equal(0, engine.PlaybackSkippedSamples);
        Assert.InRange(engine.PlaybackDepthSamples, size * 8 - 60, size * 8 - 2);
    }

    [Theory]
    [InlineData(2048)]
    [InlineData(4096)]
    public void LargeCallbacksRecoverBetweenPeriodicMixerStalls(int callbackFrames)
    {
        using var engine = new ManagedVoiceEngine();
        const int rate = ManagedOpusEncoder.SampleRate;
        const int frame = ManagedOpusEncoder.FrameSamples;
        var voice = new float[frame * 2];
        for (int i = 0; i < frame; i++)
        {
            voice[i * 2] = (i + 1) / 1024f;
            voice[i * 2 + 1] = -voice[i * 2];
        }
        var output = new float[callbackFrames * 2];
        int produced = 0, missing = 0, longest = 0, run = 0;
        for (int t = 0; t < rate * 5; t += callbackFrames)
        {
            while ((produced + 1) * frame <= t)
            {
                produced++;
                if (produced % 50 != 0) engine.QueuePlaybackForTest(voice);
            }
            engine.ReadPlayback(output, output.Length);
            if (t < rate) continue;
            for (int i = 0; i < output.Length; i += 2)
            {
                if (output[i] != -output[i + 1]) Assert.Fail("Stereo channels lost alignment.");
                if (output[i] != 0f)
                {
                    run = 0;
                    continue;
                }
                missing++;
                longest = Math.Max(longest, ++run);
            }
        }

        Assert.InRange(missing, 0, frame);
        Assert.InRange(longest, 0, frame / 4);
        Assert.Equal(missing * 2L, engine.PlaybackZeroFilledSamples - engine.PlaybackPrimingZeroFilledSamples);
        Assert.Equal(0, engine.PlaybackSkippedSamples);
        Assert.Equal(0, engine.PlaybackDroppedSamples);
    }

    [Fact]
    public void ShortCallbackStretchesOnlyAvailableStereoAndCountsTheRemainingSilence()
    {
        using var engine = new ManagedVoiceEngine();
        var initial = new float[ManagedVoiceEngine.PlaybackPrimeSamples];
        engine.QueuePlaybackForTest(initial);
        engine.ReadPlayback(initial, initial.Length);
        var voice = new float[ManagedOpusEncoder.FrameSamples * 2];
        for (int i = 0; i < voice.Length; i += 2)
        {
            voice[i] = (i + 2) / 2048f;
            voice[i + 1] = -voice[i];
        }
        engine.QueuePlaybackForTest(voice);
        var output = new float[1024 * 2];
        engine.ReadPlayback(output, output.Length);

        int silence = Array.IndexOf(output, 0f);
        Assert.InRange(silence, voice.Length + 2, voice.Length + 40);
        Assert.Equal(voice[0], output[0]);
        Assert.Equal(voice[^1], output[silence - 1]);
        for (int i = 2; i < silence; i += 2)
        {
            Assert.Equal(output[i], -output[i + 1]);
            Assert.InRange((output[i] - output[i - 2]) * 1024f, 0.979f, 1.001f);
        }
        Assert.All(output[silence..], sample => Assert.Equal(0f, sample));
        Assert.Equal(output.Length - silence, engine.PlaybackZeroFilledSamples);
        Assert.Equal(1, engine.PlaybackUnderruns);
        Assert.Equal(0, engine.PlaybackDepthSamples);
    }

    [Fact]
    public void PlaybackResumesOnFirstFrameAfterUnderrun()
    {
        using var engine = new ManagedVoiceEngine();
        var frames = new float[ManagedVoiceEngine.PlaybackPrimeSamples];
        engine.QueuePlaybackForTest(frames);
        engine.ReadPlayback(frames, frames.Length);
        engine.ReadPlayback(frames, frames.Length);
        Assert.Equal(1, engine.PlaybackUnderruns);
        var fresh = new float[ManagedOpusEncoder.FrameSamples * 2];
        Array.Fill(fresh, 0.3f);
        engine.QueuePlaybackForTest(fresh);
        engine.ReadPlayback(frames, fresh.Length);
        Assert.Equal(0.3f, frames[0]);
        Assert.Equal(0.3f, frames[fresh.Length - 1]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void MutingPeerDiscardsIngressDecoderAndAlreadyMixedSpeech(int mode)
    {
        using var engine = new ManagedVoiceEngine();
        using var encoder = new ManagedOpusEncoder();
        engine.AddPeerForTest("peer");
        var audible = new ManagedPeerRoute("peer", 1f, 0f, mode, false);
        engine.ConfigureGameState(false, 1f, [audible]);
        var samples = new float[ManagedOpusEncoder.FrameSamples];
        FillSignal(samples, 0, 440f, 0.2f);
        var encoded = new byte[ManagedOpusEncoder.MaxPacketBytes];
        var packet = encoded[..encoder.Encode(samples, encoded, out _, out _)];
        for (ushort i = 0; i < 4; i++)
            Assert.True(engine.IngestOpusForTest("peer", 1, 1, i, i * 960u, packet));
        engine.PumpPlaybackFrameForTest();
        Assert.True(engine.PeerDecodedPeakForTest("peer") > 0);
        engine.ConfigureGameState(false, 1f, [audible with { Gain = 0f }]);
        Assert.Equal(0, engine.PlaybackDepthSamples);
        Assert.False(engine.IngestOpusForTest("peer", 1, 1, 4, 3840, packet));
        engine.ConfigureGameState(false, 1f, [audible]);
        var output = new float[ManagedVoiceEngine.PlaybackPrimeSamples];
        for (int i = 0; i < output.Length; i += ManagedOpusEncoder.FrameSamples * 2)
            engine.PumpPlaybackFrameForTest();
        Assert.Equal(0f, engine.PeerDecodedPeakForTest("peer"));
        Assert.Equal(output.Length, engine.PlaybackDepthSamples);
        engine.ReadPlayback(output, output.Length);
        Assert.Equal(0d, Energy(output));
    }

    [Theory]
    [InlineData(false, 1, 0)]
    [InlineData(true, 1, 40000)]
    [InlineData(false, 2, 0)]
    public void RestoringAudioRejectsLateSpeechButAllowsFreshMedia(bool deafen, uint source, ushort first)
    {
        using var engine = new ManagedVoiceEngine();
        using var encoder = new ManagedOpusEncoder();
        engine.AddPeerForTest("peer");
        var audible = new ManagedPeerRoute("peer", 1f, 0f, 0, false);
        engine.ConfigureGameState(false, 1f, [audible]);
        var samples = new float[ManagedOpusEncoder.FrameSamples];
        FillSignal(samples, 0, 440f, 0.2f);
        var encoded = new byte[ManagedOpusEncoder.MaxPacketBytes];
        var packet = encoded[..encoder.Encode(samples, encoded, out _, out _)];
        for (int i = -6; i <= -4; i++)
            Assert.True(engine.IngestOpusForTest("peer", 1, 1, unchecked((ushort)i), unchecked((uint)(i * 960)), packet));
        engine.PumpPlaybackFrameForTest();
        Assert.True(engine.IngestOpusForTest("peer", 1, 1, 65534, uint.MaxValue - 1919, packet));
        engine.ConfigureGameState(deafen, 1f, deafen ? [audible] : []);
        Assert.False(engine.IngestOpusForTest("peer", 1, 1, 65535, uint.MaxValue - 959, packet));
        engine.ConfigureGameState(false, 1f, [audible]);

        engine.IngestOpusForTest("peer", 1, 1, 65533, uint.MaxValue - 2879, packet);
        engine.IngestOpusForTest("peer", 1, 1, 65535, uint.MaxValue - 959, packet);
        var output = new float[ManagedVoiceEngine.PlaybackPrimeSamples];
        for (int i = 0; i < output.Length; i += samples.Length * 2)
            engine.PumpPlaybackFrameForTest();
        engine.ReadPlayback(output, output.Length);
        Assert.Equal(0d, Energy(output));

        for (ushort i = 0; i < 3; i++)
        {
            uint timestamp = source == 1 ? (first + (uint)i) * 960 : unchecked((uint)(i - 10) * 960);
            Assert.True(engine.IngestOpusForTest("peer", 1, source, (ushort)(first + i), timestamp, packet));
        }
        engine.PumpPlaybackFrameForTest();
        Assert.True(engine.PeerDecodedPeakForTest("peer") > 0f);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void SourcesFirstSeenDuringMuteCannotReplaySpeechOrRetireTheCurrentSource(bool deafen, bool active)
    {
        using var engine = new ManagedVoiceEngine();
        using var encoder = new ManagedOpusEncoder();
        engine.AddPeerForTest("peer");
        var route = new ManagedPeerRoute("peer", 1f, 0f, 0, false);
        engine.ConfigureGameState(false, 1f, [route]);
        var samples = new float[ManagedOpusEncoder.FrameSamples];
        FillSignal(samples, 0, 440f, 0.2f);
        var encoded = new byte[ManagedOpusEncoder.MaxPacketBytes];
        var packet = encoded[..encoder.Encode(samples, encoded, out _, out _)];
        bool Receive(uint source, int slot) => engine.IngestOpusForTest(
            "peer", 1, source, unchecked((ushort)slot), unchecked((uint)(slot * 960)), packet);

        if (active) Assert.True(Receive(1, 10));
        engine.ConfigureGameState(deafen, 1f, deafen ? [route] : []);
        Assert.False(Receive(2, -1));
        Assert.False(Receive(3, 103));
        Assert.False(Receive(2, -3));
        engine.ConfigureGameState(false, 1f, [route]);
        for (int slot = 100; slot <= 103; slot++) Assert.False(Receive(3, slot));
        Assert.False(Receive(2, -2));
        Assert.True(Receive(1, 11));
        Assert.True(Receive(2, 0));
        Assert.False(Receive(2, -1));
        Assert.False(Receive(1, 12));
        Assert.True(Receive(2, 1));
        Assert.True(Receive(2, 2));
        engine.PumpPlaybackFrameForTest();
        Assert.True(engine.PeerDecodedPeakForTest("peer") > 0f);
    }

    [Fact]
    public void ReplacingAPeerBetweenDecodeAndMixCannotPrimeEffectsWithRetiredSpeech()
    {
        using var engine = new ManagedVoiceEngine();
        using var encoder = new ManagedOpusEncoder();
        engine.AddPeerForTest("peer");
        var route = new ManagedPeerRoute("peer", 1f, 0f, 1, false);
        engine.ConfigureGameState(false, 1f, [route]);
        var samples = new float[ManagedOpusEncoder.FrameSamples];
        FillSignal(samples, 0, 440f, 0.2f);
        var encoded = new byte[ManagedOpusEncoder.MaxPacketBytes];
        var packet = encoded[..encoder.Encode(samples, encoded, out _, out _)];
        for (ushort i = 0; i < 4; i++)
            Assert.True(engine.IngestOpusForTest("peer", 1, 1, i, i * 960u, packet));

        engine.BeforeMixerWorkForTest = () =>
        {
            Assert.True(engine.PeerDecodedPeakForTest("peer") > 0);
            Assert.True(engine.RemovePeer("peer", 2));
            engine.AddPeerForTest("peer");
            engine.ConfigureGameState(false, 1f, [route]);
        };
        engine.PumpPlaybackFrameForTest();
        engine.BeforeMixerWorkForTest = null;
        Assert.Equal(0, engine.PlaybackDepthSamples);
        var output = new float[ManagedVoiceEngine.PlaybackPrimeSamples];
        for (int i = 0; i < output.Length; i += ManagedOpusEncoder.FrameSamples * 2)
            engine.PumpPlaybackFrameForTest();
        Assert.Equal(output.Length, engine.PlaybackDepthSamples);
        engine.ReadPlayback(output, output.Length);
        Assert.Equal(0d, Energy(output));
    }

    [Fact]
    public void MobileRemovalAcceptsAnAdvancedGenerationButCannotRemoveItsReplacement()
    {
        using var client = new MobileVoiceClient();
        Assert.True(client.Start());
        var gate = new GameStateSendGate();
        var transport = new MobileVoiceTransport(() => client, gate.Reset);
        Assert.True(transport.AddPeer(7, false, 1));
        Assert.True(gate.ShouldSend(1000, 1));
        Assert.False(gate.ShouldSend(1050, 1));
        Assert.True(transport.RemovePeer(7, 2));
        Assert.False(transport.AddIceCandidate(7, 1, ""));
        Assert.True(transport.RemovePeer(7, 2));
        Assert.True(transport.AddPeer(7, false, 2));
        Assert.True(gate.ShouldSend(1050, 1));
        Assert.False(transport.RemovePeer(7, 1));
        Assert.False(transport.AddIceCandidate(7, 1, ""));
        Assert.True(transport.AddIceCandidate(7, 2, ""));
        Assert.True(transport.RemovePeer(7, 2));
    }

    [Fact]
    public void LeavingBeforeTheFirstOfferDoesNotBlockAMobileRejoin()
    {
        using var client = new MobileVoiceClient();
        Assert.True(client.Start());
        var sender = new LocalSignals();
        var transport = new MobileVoiceTransport(() => client, new GameStateSendGate().Reset);
        var manager = new PeerSessionManager(7, transport, sender);
        manager.OnPlayerJoined(3, 1000);
        manager.OnPlayerLeft(3);
        sender.Sent.Clear();
        manager.OnPlayerJoined(3, 2000);
        manager.Tick(3000);
        Assert.Contains(SignalMsgType.Hello, sender.Sent);
        manager.OnSignal(3, SignalMsgType.Hello,
            SignalPayload.Hello(PeerSessionManager.ProtocolVersion, PeerSessionManager.MinCompatibleVersion, 123), 3100);
        Assert.True(manager.TryGetPeerState(3, out var state));
        Assert.Equal(PeerState.Answering, state);
    }

    private sealed class LocalSignals : ISignalingSender
    {
        internal readonly List<SignalMsgType> Sent = new();

        public bool Send(int targetClientId, SignalMsgType type, byte[] payload)
        {
            Sent.Add(type);
            return true;
        }
    }

    [Fact]
    public void PlaybackOverflowRetainsStereoAlignedNewestTailAndCountsDrops()
    {
        using var engine = new ManagedVoiceEngine();
        int stereoFrameSamples = ManagedOpusEncoder.FrameSamples * 2;
        var queued = new float[stereoFrameSamples * 17];
        for (int frame = 0; frame < 17; frame++)
        {
            for (int sample = 0; sample < ManagedOpusEncoder.FrameSamples; sample++)
            {
                queued[frame * stereoFrameSamples + sample * 2] = frame + 1;
                queued[frame * stereoFrameSamples + sample * 2 + 1] = -(frame + 1);
            }
        }

        engine.QueuePlaybackForTest(queued);

        Assert.Equal(stereoFrameSamples * 16, engine.PlaybackDepthSamples);
        Assert.Equal((long)stereoFrameSamples, engine.PlaybackDroppedSamples);
        var playback = new float[stereoFrameSamples];
        int retained = ManagedVoiceEngine.PlaybackPrimeSamples / stereoFrameSamples;
        for (int frame = 18 - retained; frame <= 17; frame++)
        {
            engine.ReadPlayback(playback, playback.Length);
            for (int sample = 0; sample < ManagedOpusEncoder.FrameSamples; sample++)
            {
                Assert.Equal((float)frame, playback[sample * 2]);
                Assert.Equal((float)-frame, playback[sample * 2 + 1]);
            }
        }
        Assert.Equal((long)stereoFrameSamples * (16 - retained), engine.PlaybackSkippedSamples);
    }

    [Fact]
    public async Task PlaybackReadCompletesWhileMixerWorkIsPaused()
    {
        using var engine = new ManagedVoiceEngine();
        using var mixerEntered = new ManualResetEventSlim();
        using var releaseMixer = new ManualResetEventSlim();
        engine.BeforeMixerWorkForTest = () =>
        {
            mixerEntered.Set();
            releaseMixer.Wait(TestContext.Current.CancellationToken);
        };
        Task pump = Task.Run(
            engine.PumpPlaybackFrameForTest,
            TestContext.Current.CancellationToken);

        try
        {
            Assert.True(mixerEntered.Wait(
                TimeSpan.FromSeconds(2),
                TestContext.Current.CancellationToken));
            var playback = new float[ManagedOpusEncoder.FrameSamples * 2];
            await Task.Run(
                () => engine.ReadPlayback(playback, playback.Length),
                TestContext.Current.CancellationToken).WaitAsync(
                    TimeSpan.FromSeconds(2),
                    TestContext.Current.CancellationToken);
            Assert.All(playback, sample => Assert.Equal(0f, sample));
        }
        finally
        {
            releaseMixer.Set();
            await pump.WaitAsync(
                TimeSpan.FromSeconds(2),
                TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task DeafeningDuringPublicationPauseRejectsThePreDeafenMix()
    {
        using var engine = new ManagedVoiceEngine();
        using var mixCompleted = new ManualResetEventSlim();
        using var releasePublication = new ManualResetEventSlim();
        engine.ConfigureGameState(false, 1f, []);
        engine.BeforePlaybackWriteForTest = () =>
        {
            mixCompleted.Set();
            releasePublication.Wait(TestContext.Current.CancellationToken);
        };
        Task pump = Task.Run(
            engine.PumpPlaybackFrameForTest,
            TestContext.Current.CancellationToken);

        try
        {
            Assert.True(mixCompleted.Wait(
                TimeSpan.FromSeconds(2),
                TestContext.Current.CancellationToken));
            engine.ConfigureGameState(true, 1f, []);
            Assert.Equal(0, engine.PlaybackDepthSamples);
        }
        finally
        {
            releasePublication.Set();
            await pump.WaitAsync(
                TimeSpan.FromSeconds(2),
                TestContext.Current.CancellationToken);
        }

        Assert.Equal(0, engine.PlaybackDepthSamples);
    }

    [Fact]
    public void BackloggedSpeechCatchesUpWithoutDroppingWordsOrSurvivingDeafen()
    {
        using var engine = new ManagedVoiceEngine();
        using var encoder = new ManagedOpusEncoder();
        engine.AddPeerForTest("peer");
        var route = new ManagedPeerRoute("peer", 1f, 0f, 0, false);
        engine.ConfigureGameState(false, 1f, [route]);
        var samples = new float[ManagedOpusEncoder.FrameSamples];
        var encoded = new byte[ManagedOpusEncoder.MaxPacketBytes];
        var output = new float[samples.Length * 2];
        var paths = new List<ManagedPeerNetworkStats>();
        for (ushort i = 0; i < 46; i++)
        {
            FillSignal(samples, i * samples.Length, 223f, 0.25f);
            int size = encoder.Encode(samples, encoded, out _, out _);
            Assert.True(engine.IngestOpusForTest("peer", 1, 1, i, i * 960u, encoded[..size]));
            if (i < 11) continue;
            engine.PumpPlaybackFrameForTest();
            if (i < 15) continue;
            engine.ReadPlayback(output, output.Length);
            Assert.True(Energy(output) > 0.01d);
        }
        engine.ReadNetworkStats(paths);
        var peer = Assert.Single(paths);
        Assert.InRange(peer.Depth, 1, 9);
        Assert.Equal(0, peer.Dropped + peer.Lost + peer.Late);
        Assert.Equal(0, engine.PlaybackUnderruns + engine.PlaybackSkippedSamples);

        engine.ConfigureGameState(true, 1f, []);
        engine.ConfigureGameState(false, 1f, [route]);
        for (int i = 0; i < ManagedVoiceEngine.PlaybackPrimeSamples; i += output.Length)
            engine.PumpPlaybackFrameForTest();
        engine.ReadPlayback(output, output.Length);
        Assert.Equal(0d, Energy(output));
    }

    [Fact]
    public void DiscontinuityPacketRendersInTheSamePlaybackPump()
    {
        using var engine = new ManagedVoiceEngine();
        using var encoder = new ManagedOpusEncoder();
        engine.AddPeerForTest("peer");
        engine.ConfigureGameState(
            false,
            1f,
            [new ManagedPeerRoute("peer", 1f, 0f, 0, false)]);
        var samples = new float[ManagedOpusEncoder.FrameSamples];
        FillSignal(samples, 0, 440f, 0.2f);
        var encoded = new byte[ManagedOpusEncoder.MaxPacketBytes];
        int encodedLength = encoder.Encode(samples, encoded, out _, out _);
        byte[] packet = encoded.AsSpan(0, encodedLength).ToArray();

        for (ushort sequence = 1; sequence <= 3; sequence++)
        {
            Assert.True(engine.IngestOpusForTest(
                "peer",
                1,
                1,
                sequence,
                (uint)(sequence - 1) * (uint)ManagedOpusEncoder.FrameSamples,
                packet));
            if (sequence == 3)
            {
                engine.PumpPlaybackFrameForTest();
                engine.PumpPlaybackFrameForTest();
                engine.PumpPlaybackFrameForTest();
            }
        }

        engine.ConfigureGameState(true, 1f, []);
        engine.ConfigureGameState(
            false,
            1f,
            [new ManagedPeerRoute("peer", 1f, 0f, 0, false)]);
        uint discontinuousTimestamp = 9u * (uint)ManagedOpusEncoder.FrameSamples;
        Assert.True(engine.IngestOpusForTest("peer", 1, 1, 4, discontinuousTimestamp, packet));

        engine.PumpPlaybackFrameForTest();

        int stereoFrameSamples = ManagedOpusEncoder.FrameSamples * 2;
        Assert.Equal(stereoFrameSamples, engine.PlaybackDepthSamples);
        engine.QueuePlaybackForTest(new float[ManagedVoiceEngine.PlaybackPrimeSamples - stereoFrameSamples]);
        var playback = new float[stereoFrameSamples];
        engine.ReadPlayback(playback, playback.Length);
        Assert.True(Energy(playback) > 0.001d);
    }

    [Fact]
    public void EventQueueDropsTelemetryAndFailsOnCriticalOverflowAtItsExactCapacity()
    {
        var engine = new ManagedVoiceEngine();
        using var handlerEntered = new ManualResetEventSlim();
        using var releaseHandler = new ManualResetEventSlim();
        engine.LocalLevel += (_, _) =>
        {
            handlerEntered.Set();
            releaseHandler.Wait(TestContext.Current.CancellationToken);
        };

        try
        {
            Assert.True(engine.Start());
            Assert.True(engine.EnqueueLocalLevelForTest());
            Assert.True(handlerEntered.Wait(
                TimeSpan.FromSeconds(2),
                TestContext.Current.CancellationToken));

            for (int i = 0; i < ManagedVoiceEngine.MaximumPendingEvents; i++)
                Assert.True(engine.EnqueueLocalLevelForTest());

            Assert.Equal(ManagedVoiceEngine.MaximumPendingEvents, engine.PendingEventCount);
            Assert.False(engine.EnqueueLocalLevelForTest());
            Assert.Equal(ManagedVoiceEngine.MaximumPendingEvents, engine.PendingEventCount);
            Assert.False(engine.EnqueuePeerStateForTest());
            Assert.False(engine.IsRunning);
            Assert.False(engine.Start());

            releaseHandler.Set();
            Assert.True(SpinWait.SpinUntil(
                () => engine.PendingEventCount == 0,
                TimeSpan.FromSeconds(2)));
        }
        finally
        {
            releaseHandler.Set();
            engine.Dispose();
        }
    }

    [Fact]
    public async Task TwoManagedEnginesNegotiateAndPlayOpusBidirectionally()
    {
        using var engineA = new ManagedVoiceEngine();
        using var engineB = new ManagedVoiceEngine();
        var connectedA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var connectedB = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var signalingFailures = new ConcurrentQueue<string>();
        var states = new ConcurrentQueue<string>();
        var descriptions = new ConcurrentBag<string>();
        int candidatesFromA = 0;
        int candidatesFromB = 0;
        int explicitEndCandidates = 0;

        engineA.LocalSdp += (_, generation, type, sdp) =>
        {
            descriptions.Add(sdp);
            if (!engineB.SetRemoteSdp("a", generation, type, sdp))
                signalingFailures.Enqueue($"B rejected A {type} SDP.");
        };
        engineB.LocalSdp += (_, generation, type, sdp) =>
        {
            descriptions.Add(sdp);
            if (!engineA.SetRemoteSdp("b", generation, type, sdp))
                signalingFailures.Enqueue($"A rejected B {type} SDP.");
        };
        engineA.LocalCandidate += (_, generation, candidate) =>
        {
            Interlocked.Increment(ref candidatesFromA);
            if (candidate.Length == 0)
                Interlocked.Increment(ref explicitEndCandidates);
            if (!engineB.AddIceCandidate("a", generation, candidate))
                signalingFailures.Enqueue("B rejected an A ICE candidate.");
        };
        engineB.LocalCandidate += (_, generation, candidate) =>
        {
            Interlocked.Increment(ref candidatesFromB);
            if (candidate.Length == 0)
                Interlocked.Increment(ref explicitEndCandidates);
            if (!engineA.AddIceCandidate("b", generation, candidate))
                signalingFailures.Enqueue("A rejected a B ICE candidate.");
        };
        engineA.PeerState += (_, _, state) =>
        {
            states.Enqueue($"A:{state}");
            if (state == "connected")
                connectedA.TrySetResult();
        };
        engineB.PeerState += (_, _, state) =>
        {
            states.Enqueue($"B:{state}");
            if (state == "connected")
                connectedB.TrySetResult();
        };

        Assert.True(engineA.Start());
        Assert.True(engineB.Start());
        engineA.ConfigureGameState(false, 1f, [new ManagedPeerRoute("b", 1f, 0f, 0, false)]);
        engineB.ConfigureGameState(false, 1f, [new ManagedPeerRoute("a", 1f, 0f, 0, false)]);
        Assert.True(engineB.AddPeer("a", false, 1));
        Assert.True(engineA.AddPeer("b", true, 1));

        Task connection = Task.WhenAll(connectedA.Task, connectedB.Task);
        Task connectionDeadline = Task.Delay(
            TimeSpan.FromSeconds(12),
            TestContext.Current.CancellationToken);
        Task connectionOutcome = await Task.WhenAny(connection, connectionDeadline);
        Assert.True(
            ReferenceEquals(connectionOutcome, connection),
            $"Connection timed out. States: {string.Join(", ", states)}");
        await connection;

        Assert.Empty(signalingFailures);
        Assert.True(Volatile.Read(ref candidatesFromA) > 0);
        Assert.True(Volatile.Read(ref candidatesFromB) > 0);
        Assert.Equal(0, Volatile.Read(ref explicitEndCandidates));
        Assert.Contains(descriptions, sdp =>
            sdp.Contains("a=rtpmap:111 opus/48000/2", StringComparison.OrdinalIgnoreCase));

        engineA.SetIceServers([new ManagedIceServer("turn:127.0.0.1:9", "user", "credential")]);
        engineA.SetInput(1f, 0f, 0f);
        engineB.SetInput(1f, 0f, 0f);
        engineA.SetMicActive(true);
        engineB.SetMicActive(true);
        var captureA = new float[ManagedOpusEncoder.FrameSamples];
        var captureB = new float[ManagedOpusEncoder.FrameSamples];
        var playbackA = new float[ManagedOpusEncoder.FrameSamples * 2];
        var playbackB = new float[ManagedOpusEncoder.FrameSamples * 2];
        double energyAtA = 0d;
        double energyAtB = 0d;
        int frameIndex = 0;
        var mediaDeadline = Stopwatch.StartNew();

        while (mediaDeadline.Elapsed < TimeSpan.FromSeconds(6) &&
               (energyAtA < 0.1d || energyAtB < 0.1d ||
                engineA.ReceivedPackets < 8 || engineB.ReceivedPackets < 8))
        {
            int offset = frameIndex * ManagedOpusEncoder.FrameSamples;
            FillSignal(captureA, offset, 440f, 0.18f);
            FillSignal(captureB, offset, 659f, 0.16f);
            ulong captureGap = frameIndex switch { 2 => 2ul, 5 => 6ul, _ => 0ul };
            engineA.PushMic(captureA, captureA.Length, captureGap);
            engineB.PushMic(captureB, captureB.Length, 0);
            await Task.Delay(20, TestContext.Current.CancellationToken);
            engineA.ReadPlayback(playbackA, playbackA.Length);
            engineB.ReadPlayback(playbackB, playbackB.Length);
            energyAtA += Energy(playbackA);
            energyAtB += Energy(playbackB);
            frameIndex++;
        }

        engineA.SetMicActive(false);
        engineB.SetMicActive(false);

        Assert.Empty(signalingFailures);
        Assert.True(engineA.SentPackets >= 8, $"A sent {engineA.SentPackets} packets.");
        Assert.True(engineB.SentPackets >= 8, $"B sent {engineB.SentPackets} packets.");
        Assert.True(engineA.SentPackets <= frameIndex, $"A sent {engineA.SentPackets} packets for {frameIndex} captured frames.");
        Assert.True(engineA.ReceivedPackets >= 8, $"A received {engineA.ReceivedPackets} packets.");
        Assert.True(engineB.ReceivedPackets >= 8, $"B received {engineB.ReceivedPackets} packets.");
        Assert.True(energyAtA > 0.1d, $"A playback energy was {energyAtA:F6}.");
        Assert.True(energyAtB > 0.1d, $"B playback energy was {energyAtB:F6}.");
        Assert.DoesNotContain("A:failed", states);
        Assert.False(engineA.RestartIce("b", 1, createOffer: true));
    }

    [Fact]
    public async Task IceServerCredentialRefreshFailsExistingPeersForRecreation()
    {
        using var engine = new ManagedVoiceEngine();
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int failures = 0;
        engine.PeerState += (peerId, generation, state) =>
        {
            if (peerId == "refresh-peer" && generation == 1 && state == "failed")
            {
                Interlocked.Increment(ref failures);
                failed.TrySetResult();
            }
        };

        Assert.True(engine.Start());
        ManagedIceServer initial = new("turn:relay.example.test", "user", "credential-one");
        engine.SetIceServers([initial]);
        Assert.True(engine.AddPeer("refresh-peer", false, 1));

        engine.SetIceServers([initial]);
        Assert.False(failed.Task.IsCompleted);

        engine.SetIceServers([
            new ManagedIceServer("turn:relay.example.test", "user", "credential-two")
        ]);
        await failed.Task.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(1, Volatile.Read(ref failures));
    }

    [Fact]
    public void SsrcReplacementAcceptsTheNewSourceAndRejectsTheRetiredSource()
    {
        using var engine = new ManagedVoiceEngine();
        byte[] opus = [1, 2, 3];

        Assert.True(engine.Start());
        Assert.True(engine.AddPeer("source-peer", false, 1));
        Assert.False(engine.IngestOpusForTest("source-peer", 1, 0x10203040, 30_000, 960, opus));
        engine.ConfigureGameState(false, 1f, [new ManagedPeerRoute("source-peer", 1f, 0f, 0, false)]);
        Assert.True(engine.IngestOpusForTest("source-peer", 1, 0x10203040, 30_000, 960, opus));
        Assert.True(engine.IngestOpusForTest("source-peer", 1, 0x50607080, 1_000, 960, opus));
        Assert.False(engine.IngestOpusForTest("source-peer", 1, 0x10203040, 30_001, 1_920, opus));
    }

    [Fact]
    public async Task SsrcReplacementDefersDecoderResetUntilTheNextPlaybackPump()
    {
        using var engine = new ManagedVoiceEngine();
        using var encoder = new ManagedOpusEncoder();
        using var mixerEntered = new ManualResetEventSlim();
        using var releaseMixer = new ManualResetEventSlim();
        engine.AddPeerForTest("epoch-peer");
        engine.ConfigureGameState(
            false,
            1f,
            [new ManagedPeerRoute("epoch-peer", 1f, 0f, 0, false)]);
        var samples = new float[ManagedOpusEncoder.FrameSamples];
        FillSignal(samples, 0, 440f, 0.2f);
        var encoded = new byte[ManagedOpusEncoder.MaxPacketBytes];
        int encodedLength = encoder.Encode(samples, encoded, out _, out _);
        byte[] packet = encoded.AsSpan(0, encodedLength).ToArray();
        for (ushort sequence = 30_000; sequence < 30_003; sequence++)
        {
            Assert.True(engine.IngestOpusForTest(
                "epoch-peer",
                1,
                0x10203040,
                sequence,
                (uint)(sequence - 30_000) * (uint)ManagedOpusEncoder.FrameSamples,
                packet));
        }
        engine.BeforeMixerWorkForTest = () =>
        {
            mixerEntered.Set();
            releaseMixer.Wait(TestContext.Current.CancellationToken);
        };
        Task oldPump = Task.Run(
            engine.PumpPlaybackFrameForTest,
            TestContext.Current.CancellationToken);

        try
        {
            Assert.True(mixerEntered.Wait(
                TimeSpan.FromSeconds(2),
                TestContext.Current.CancellationToken));
            float oldPeak = engine.PeerDecodedPeakForTest("epoch-peer");
            Assert.True(oldPeak > 0f);
            for (ushort sequence = 1_000; sequence < 1_003; sequence++)
            {
                Assert.True(engine.IngestOpusForTest(
                    "epoch-peer",
                    1,
                    0x50607080,
                    sequence,
                    (uint)(sequence - 1_000) * (uint)ManagedOpusEncoder.FrameSamples,
                    packet));
            }
            Assert.Equal(oldPeak, engine.PeerDecodedPeakForTest("epoch-peer"));
            Assert.Equal(0, engine.PeerSourceEpochForTest("epoch-peer"));
        }
        finally
        {
            engine.BeforeMixerWorkForTest = null;
            releaseMixer.Set();
            await oldPump.WaitAsync(
                TimeSpan.FromSeconds(2),
                TestContext.Current.CancellationToken);
        }

        engine.PumpPlaybackFrameForTest();
        Assert.Equal(1, engine.PeerSourceEpochForTest("epoch-peer"));
        Assert.True(engine.PeerDecodedPeakForTest("epoch-peer") > 0f);
    }

    [Fact]
    public async Task RestartAndRemoteOfferPreserveFifoCandidateOrdering()
    {
        using var offerer = new ManagedWebRtcPeer("offerer", 1, []);
        var offerReady = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var candidateReady = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        offerer.LocalSdp += (type, sdp) =>
        {
            if (type == "offer")
                offerReady.TrySetResult(sdp);
        };
        offerer.LocalCandidate += candidate => candidateReady.TrySetResult(candidate);
        Assert.True(offerer.Start(createOffer: true));
        string offer = await offerReady.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        string candidate = await candidateReady.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        using var peer = new ManagedWebRtcPeer("restart-peer", 1, []);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            peer.SetRemoteDescriptionReadyForTest();
            peer.SetLocalSignalsPublishedForTest();
            await peer.HoldNegotiationForTest(release.Task).WaitAsync(
                TimeSpan.FromSeconds(2),
                TestContext.Current.CancellationToken);

            Assert.True(peer.RestartIce(createOffer: false));
            Assert.Equal(2, peer.LocalSignalStateForTest);
            Assert.True(peer.SetRemoteSdp("offer", offer));
            Assert.True(peer.RemoteDescriptionPendingForTest);
            Assert.True(peer.AddIceCandidate(candidate));
            Assert.Equal(1, peer.PendingRemoteCandidateCountForTest);

            release.TrySetResult();
            await peer.WaitForNegotiationForTest().WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);
            Assert.False(peer.RemoteDescriptionPendingForTest);
            Assert.True(peer.RemoteDescriptionReadyForTest);
            Assert.Equal(0, peer.PendingRemoteCandidateCountForTest);
            Assert.Equal(1, peer.AppliedRemoteCandidateCountForTest);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task SendFailureRecoversOnlyAfterRestartAndReconnect()
    {
        using var peer = new ManagedWebRtcPeer("send-peer", 1, []);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await peer.HoldNegotiationForTest(release.Task).WaitAsync(
                TimeSpan.FromSeconds(2),
                TestContext.Current.CancellationToken);
            int attempts = 0;
            int failures = 0;
            peer.StateChanged += state =>
            {
                if (state == "failed")
                    Interlocked.Increment(ref failures);
            };
            peer.SendAudioForTest = (_, _) =>
            {
                if (Interlocked.Increment(ref attempts) == 1)
                    throw new InvalidOperationException("send failed");
            };
            peer.SetConnectedForTest();
            byte[] packet = [1, 2, 3];

            Assert.False(peer.SendEncodedOpus(packet, packet.Length));
            Assert.False(peer.IsConnected);
            Assert.False(peer.SendEncodedOpus(packet, packet.Length));
            Assert.Equal(1, Volatile.Read(ref attempts));
            Assert.Equal(1, Volatile.Read(ref failures));

            Assert.True(peer.RestartIce(createOffer: false));
            peer.SetConnectedForTest();
            Assert.True(peer.SendEncodedOpus(packet, packet.Length));
            Assert.Equal(2, Volatile.Read(ref attempts));
            Assert.Equal(1, Volatile.Read(ref failures));
        }
        finally
        {
            peer.Dispose();
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task DisposeDiscardsTelemetryQueuedBehindAnActiveCallback()
    {
        var engine = new ManagedVoiceEngine();
        using var callbackEntered = new ManualResetEventSlim();
        using var releaseCallback = new ManualResetEventSlim();
        int callbacks = 0;
        engine.LocalLevel += (_, _) =>
        {
            Interlocked.Increment(ref callbacks);
            callbackEntered.Set();
            releaseCallback.Wait(TestContext.Current.CancellationToken);
        };

        try
        {
            Assert.True(engine.Start());
            Assert.True(engine.EnqueueLocalLevelForTest());
            Assert.True(callbackEntered.Wait(
                TimeSpan.FromSeconds(2),
                TestContext.Current.CancellationToken));
            Assert.True(engine.EnqueueLocalLevelForTest());

            await Task.Run(engine.Dispose, TestContext.Current.CancellationToken).WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);
            Assert.Equal(1, Volatile.Read(ref callbacks));
            releaseCallback.Set();
            Assert.True(SpinWait.SpinUntil(
                () => engine.PendingEventCount == 0,
                TimeSpan.FromSeconds(2)));
            Assert.Equal(1, Volatile.Read(ref callbacks));
        }
        finally
        {
            releaseCallback.Set();
            engine.Dispose();
        }
    }

    [Fact]
    public void DisposeFromCallbackPreventsTheNextQueuedCallback()
    {
        var engine = new ManagedVoiceEngine();
        using var callbackEntered = new ManualResetEventSlim();
        using var allowDispose = new ManualResetEventSlim();
        using var disposeReturned = new ManualResetEventSlim();
        int callbacks = 0;
        engine.LocalLevel += (_, _) =>
        {
            if (Interlocked.Increment(ref callbacks) != 1)
                return;
            callbackEntered.Set();
            allowDispose.Wait(TestContext.Current.CancellationToken);
            engine.Dispose();
            disposeReturned.Set();
        };

        try
        {
            Assert.True(engine.Start());
            Assert.True(engine.EnqueueLocalLevelForTest());
            Assert.True(callbackEntered.Wait(
                TimeSpan.FromSeconds(2),
                TestContext.Current.CancellationToken));
            Assert.True(engine.EnqueueLocalLevelForTest());
            allowDispose.Set();
            Assert.True(disposeReturned.Wait(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken));
            Assert.True(SpinWait.SpinUntil(
                () => engine.PendingEventCount == 0,
                TimeSpan.FromSeconds(2)));
            Assert.Equal(1, Volatile.Read(ref callbacks));
        }
        finally
        {
            allowDispose.Set();
            engine.Dispose();
        }
    }

    private static void FillSignal(float[] samples, int sampleOffset, float frequency, float amplitude)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            double phase = Math.Tau * frequency * (sampleOffset + i) / ManagedOpusEncoder.SampleRate;
            samples[i] = amplitude * (float)Math.Sin(phase);
        }
    }

    private static double Energy(float[] samples)
    {
        double energy = 0d;
        for (int i = 0; i < samples.Length; i++)
        {
            Assert.True(float.IsFinite(samples[i]));
            energy += samples[i] * samples[i];
        }
        return energy;
    }
}
