using PerfectComms.Starlight.Media;
using Xunit;

namespace PerfectComms.Starlight.Tests;

public sealed class RtpJitterBufferTests
{
    [Fact]
    public void ReorderingThenLossUsesFollowingPacketOnceForFecAndOnceForAudio()
    {
        var jitter = new RtpJitterBuffer();
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];
        Assert.True(jitter.Push(1, 960, [1], 0));
        Assert.True(jitter.Push(3, 2880, [3], 20));
        Assert.True(jitter.Push(2, 1920, [2], 22));
        Assert.True(jitter.Push(5, 4800, [5], 72));
        for (int i = 1; i <= 3; i++)
        {
            Assert.Equal(RtpJitterDecisionKind.Packet, jitter.GetDecision(60 + i * 20, output).Kind);
            Assert.Equal((byte)i, output[0]);
        }
        Assert.Equal(RtpJitterDecisionKind.Fec, jitter.GetDecision(140, output).Kind);
        Assert.Equal((byte)5, output[0]);
        Assert.False(jitter.Push(4, 3840, [4], 141));
        Assert.Equal(RtpJitterDecisionKind.Packet, jitter.GetDecision(160, output).Kind);
        Assert.Equal((byte)5, output[0]);
        Assert.Equal(1, jitter.LateDrops);
        Assert.Equal(1, jitter.LostPackets);
    }

    [Fact]
    public void ActiveUnderrunConcealsOnlyTwoFramesAndIdleResumeDoesNotReplayLoss()
    {
        var jitter = new RtpJitterBuffer();
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];
        for (ushort i = 0; i < 3; i++)
            Assert.True(jitter.Push(i, i * 960u, [1], i * 20));
        for (int i = 0; i < 3; i++)
            Assert.Equal(RtpJitterDecisionKind.Packet, jitter.GetDecision(40 + i * 20, output).Kind);
        Assert.Equal(RtpJitterDecisionKind.Plc, jitter.GetDecision(99, output).Kind);
        Assert.False(jitter.Push(2, 1920, [2], 101));
        Assert.Equal(RtpJitterDecisionKind.Plc, jitter.GetDecision(120, output).Kind);
        Assert.Equal(RtpJitterDecisionKind.Wait, jitter.GetDecision(140, output).Kind);
        Assert.Equal(RtpJitterDecisionKind.Wait, jitter.GetDecision(2000, output).Kind);
        Assert.Equal(2, jitter.StarvedFrames);
        Assert.True(jitter.TargetPackets > 3);
        Assert.True(jitter.Push(5, 96000, [3], 2010));
        Assert.Equal(RtpJitterDecisionKind.Wait, jitter.GetDecision(2010, output).Kind);
        Assert.Equal(RtpJitterDecisionKind.Discontinuity, jitter.GetDecision(2120, output).Kind);
        Assert.Equal(RtpJitterDecisionKind.Packet, jitter.GetDecision(2120, output).Kind);
        Assert.Equal((byte)3, output[0]);
    }

    [Theory]
    [InlineData(180)]
    [InlineData(500)]
    public void PausedSenderCanResumeWithoutAdvancingItsMediaClock(int resumeTime)
    {
        var jitter = new RtpJitterBuffer();
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];
        for (ushort i = 0; i < 3; i++)
            Assert.True(jitter.Push(i, i * 960u, [1], i * 20));
        for (int i = 0; i < 5; i++) jitter.GetDecision(40 + i * 20, output);
        Assert.Equal(RtpJitterDecisionKind.Wait, jitter.GetDecision(resumeTime, output).Kind);
        Assert.False(jitter.Push(2, 1920, [1], resumeTime + 1));
        Assert.True(jitter.Push(3, 2880, [2], resumeTime + 2));
        Assert.Equal(RtpJitterDecisionKind.Discontinuity, jitter.GetDecision(resumeTime + 100, output).Kind);
        var resumed = jitter.GetDecision(resumeTime + 100, output);
        Assert.Equal(RtpJitterDecisionKind.Packet, resumed.Kind);
        Assert.Equal(3, resumed.ExtendedSequence);
        Assert.Equal((byte)2, output[0]);
    }

    [Fact]
    public void ResumedPacketsBeforeTheFirstIdlePollRetainTheStartOfSpeech()
    {
        var jitter = new RtpJitterBuffer();
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];
        for (ushort i = 0; i < 3; i++) jitter.Push(i, i * 960u, [1], i * 20);
        for (int i = 0; i < 6; i++) jitter.GetDecision(40 + i * 20, output);
        Assert.True(jitter.Push(3, 2880, [3], 150));
        Assert.False(jitter.Push(2, 1920, [2], 151));
        Assert.True(jitter.Push(4, 3840, [4], 151));
        Assert.Equal(RtpJitterDecisionKind.Discontinuity, jitter.GetDecision(260, output).Kind);
        Assert.Equal(RtpJitterDecisionKind.Packet, jitter.GetDecision(260, output).Kind);
        Assert.Equal((byte)3, output[0]);
        Assert.Equal(RtpJitterDecisionKind.Packet, jitter.GetDecision(280, output).Kind);
        Assert.Equal((byte)4, output[0]);
    }

    [Fact]
    public void OnTimePacketPairsPlayContinuouslyAsTheJitterEstimateRises()
    {
        var jitter = new RtpJitterBuffer();
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];
        Assert.True(jitter.Push(0, 0, [0], 0));
        for (ushort tick = 2; tick < 60; tick++)
        {
            int now = tick * 20;
            if (tick % 2 == 0)
            {
                Assert.True(jitter.Push((ushort)(tick - 1), (tick - 1u) * 960, [(byte)(tick - 1)], now));
                Assert.True(jitter.Push(tick, tick * 960u, [(byte)tick], now));
            }
            var decision = jitter.GetDecision(now, output);
            Assert.Equal(RtpJitterDecisionKind.Packet, decision.Kind);
            Assert.Equal((tick - 2u) * 960, decision.Timestamp);
            Assert.Equal((byte)(tick - 2), output[0]);
        }
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(55, 0)]
    [InlineData(75, 0)]
    [InlineData(95, 0)]
    [InlineData(55, -1)]
    [InlineData(75, 3)]
    [InlineData(95, -9)]
    public void SustainedReorderingBeyondTheInitialCushionStopsCausingLateLoss(int alternatingDelay, int evenTickOffset)
    {
        var jitter = new RtpJitterBuffer();
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];
        int Delay(int i) => alternatingDelay == 0 ? i * 17 % 55 : i % 2 == 0 ? alternatingDelay : 0;
        var arrivals = Enumerable.Range(0, 150)
            .Select(i => (Sequence: (ushort)i, Arrival: i * 20 + (i < 20 ? 0 : Delay(i))))
            .OrderBy(packet => packet.Arrival).ToArray();
        int next = 0;
        long previous = -1;
        for (int tick = 0; tick < arrivals.Length; tick++)
        {
            int now = tick * 20 + (tick >= 20 && tick % 2 == 0 ? evenTickOffset : 0);
            while (next < arrivals.Length && arrivals[next].Arrival <= now)
            {
                var packet = arrivals[next++];
                jitter.Push(packet.Sequence, packet.Sequence * 960u, [(byte)packet.Sequence], packet.Arrival);
            }
            var decision = jitter.GetDecision(now, output);
            if (tick < 80) continue;
            Assert.Equal(RtpJitterDecisionKind.Packet, decision.Kind);
            if (previous >= 0) Assert.Equal(previous + 1, decision.ExtendedSequence);
            Assert.Equal((byte)decision.ExtendedSequence, output[0]);
            previous = decision.ExtendedSequence;
        }
    }

    [Fact]
    public void ADelayedSyllableCanStillPlayAfterTheNextPacketArrives()
    {
        var jitter = new RtpJitterBuffer();
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];
        for (ushort i = 0; i < 3; i++) jitter.Push(i, i * 960u, [(byte)i], i * 20);
        for (int t = 40; t <= 80; t += 20) jitter.GetDecision(t, output);

        Assert.True(jitter.Push(4, 3840, [4], 80));
        Assert.True(jitter.Push(5, 4800, [5], 100));
        Assert.Equal(RtpJitterDecisionKind.Plc, jitter.GetDecision(100, output).Kind);
        Assert.True(jitter.Push(3, 2880, [3], 120));
        for (int i = 3; i <= 5; i++)
        {
            Assert.Equal(RtpJitterDecisionKind.Packet, jitter.GetDecision(120 + (i - 3) * 20, output).Kind);
            Assert.Equal((byte)i, output[0]);
        }
        Assert.Equal(0, jitter.LostPackets);
        Assert.Equal(0, jitter.LateDrops);
    }

    [Fact]
    public void LateDuplicatesDoNotExpandContinuousPlayback()
    {
        var jitter = new RtpJitterBuffer();
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];
        for (ushort i = 0; i < 50; i++)
        {
            int now = i * 20;
            Assert.True(jitter.Push(i, i * 960u, [(byte)i], now));
            if (i >= 5) Assert.False(jitter.Push((ushort)(i - 5), (i - 5u) * 960, [0], now));
            var decision = jitter.GetDecision(now, output);
            if (i < 2) continue;
            Assert.Equal(RtpJitterDecisionKind.Packet, decision.Kind);
            Assert.Equal((byte)(i - 2), output[0]);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void ExcessCombinedNetworkAndCaptureLossRebasesBeforeDroppingFreshAudio(int starvedFrames)
    {
        var jitter = new RtpJitterBuffer();
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];
        for (ushort i = 0; i < 3; i++)
            Assert.True(jitter.Push(i, i * 960u, [1], i * 20));
        for (int i = 0; i < 3; i++)
            Assert.Equal(RtpJitterDecisionKind.Packet, jitter.GetDecision(40 + i * 20, output).Kind);
        for (int i = 0; i < starvedFrames; i++)
            Assert.Equal(RtpJitterDecisionKind.Plc, jitter.GetDecision(100 + i * 20, output).Kind);

        Assert.True(jitter.Push(6, 9600, [6], 200));
        Assert.True(jitter.Push(7, 10560, [7], 220));
        Assert.Equal(RtpJitterDecisionKind.Discontinuity, jitter.GetDecision(220, output).Kind);
        var first = jitter.GetDecision(220, output);
        Assert.Equal(RtpJitterDecisionKind.Packet, first.Kind);
        Assert.Equal(9600u, first.Timestamp);
        Assert.Equal((byte)6, output[0]);
        Assert.Equal(RtpJitterDecisionKind.Packet, jitter.GetDecision(240, output).Kind);
        Assert.Equal((byte)7, output[0]);
    }

    [Fact]
    public void CombinedLossAtTheRecoveryLimitStillUsesTheFollowingPacketForFec()
    {
        var jitter = new RtpJitterBuffer(primePackets: 1, missingDeadlineMilliseconds: 0);
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];
        Assert.True(jitter.Push(0, 0, [0], 0));
        Assert.Equal(RtpJitterDecisionKind.Packet, jitter.GetDecision(0, output).Kind);
        Assert.True(jitter.Push(4, 5760, [4], 120));
        for (int i = 0; i < 4; i++)
            Assert.Equal(RtpJitterDecisionKind.Plc, jitter.GetDecision(120 + i * 20, output).Kind);
        Assert.Equal(RtpJitterDecisionKind.Fec, jitter.GetDecision(200, output).Kind);
        Assert.Equal((byte)4, output[0]);
        Assert.Equal(RtpJitterDecisionKind.Packet, jitter.GetDecision(220, output).Kind);
        Assert.Equal((byte)4, output[0]);
    }

    [Fact]
    public void VariableIngressRaisesOnlyTheAffectedPeersCushion()
    {
        var burst = new RtpJitterBuffer();
        var steady = new RtpJitterBuffer();
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];
        for (ushort i = 0; i < 50; i++)
        {
            Assert.True(burst.Push(i, i * 960u, [1], i / 4 * 80));
            Assert.True(steady.Push(i, i * 960u, [1], i * 20));
            if (i < 2) continue;
            burst.GetDecision(i * 20, output);
            steady.GetDecision(i * 20, output);
        }
        Assert.Equal(3, steady.TargetPackets);
        Assert.InRange(burst.TargetPackets, 4, 6);
        Assert.True(burst.JitterMilliseconds > steady.JitterMilliseconds);
        burst.Reset();
        Assert.Equal(RtpJitterDecisionKind.Wait, burst.GetDecision(1000, output).Kind);
    }

    [Fact]
    public void SequenceAndTimestampWrapRemainOrdered()
    {
        var jitter = new RtpJitterBuffer(primePackets: 3);
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];
        byte[] first = [1];
        byte[] second = [2];
        byte[] third = [3];
        uint firstTimestamp = uint.MaxValue - ((uint)ManagedOpusEncoder.FrameSamples - 1u);

        Assert.True(jitter.Push(ushort.MaxValue, firstTimestamp, first, 0));
        Assert.True(jitter.Push(0, 0, second, 1));
        Assert.True(jitter.Push(1, ManagedOpusEncoder.FrameSamples, third, 2));

        RtpJitterDecision firstDecision = jitter.GetDecision(2, output);
        Assert.Equal(RtpJitterDecisionKind.Packet, firstDecision.Kind);
        Assert.Equal(65_535L, firstDecision.ExtendedSequence);
        Assert.Equal(firstTimestamp, firstDecision.Timestamp);
        Assert.Equal(first, output.AsSpan(0, firstDecision.PayloadLength).ToArray());

        RtpJitterDecision secondDecision = jitter.GetDecision(2, output);
        Assert.Equal(RtpJitterDecisionKind.Packet, secondDecision.Kind);
        Assert.Equal(65_536L, secondDecision.ExtendedSequence);
        Assert.Equal(0u, secondDecision.Timestamp);
        Assert.Equal(second, output.AsSpan(0, secondDecision.PayloadLength).ToArray());

        RtpJitterDecision thirdDecision = jitter.GetDecision(2, output);
        Assert.Equal(RtpJitterDecisionKind.Packet, thirdDecision.Kind);
        Assert.Equal(65_537L, thirdDecision.ExtendedSequence);
        Assert.Equal((uint)ManagedOpusEncoder.FrameSamples, thirdDecision.Timestamp);
        Assert.Equal(third, output.AsSpan(0, thirdDecision.PayloadLength).ToArray());
    }

    [Fact]
    public void PrePrimeOverflowRetainsTheNewestBoundedTail()
    {
        var jitter = new RtpJitterBuffer(capacity: 2, primePackets: 2);
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];

        Assert.True(jitter.Push(10, 1_000, [10], 0));
        Assert.False(jitter.Push(10, 1_000, [10], 1));
        Assert.True(jitter.Push(11, 1_960, [11], 2));
        Assert.True(jitter.Push(12, 2_920, [12], 3));
        Assert.Equal(2, jitter.Count);

        RtpJitterDecision discontinuity = jitter.GetDecision(3, output);
        Assert.Equal(RtpJitterDecisionKind.Discontinuity, discontinuity.Kind);
        Assert.Equal(11L, discontinuity.ExtendedSequence);
        Assert.Equal(2, jitter.Count);

        RtpJitterDecision firstRetained = jitter.GetDecision(3, output);
        Assert.Equal(RtpJitterDecisionKind.Packet, firstRetained.Kind);
        Assert.Equal(11L, firstRetained.ExtendedSequence);
        Assert.Equal((byte)11, output[0]);
        Assert.False(jitter.Push(10, 1_000, [10], 4));

        RtpJitterDecision secondRetained = jitter.GetDecision(3, output);
        Assert.Equal(RtpJitterDecisionKind.Packet, secondRetained.Kind);
        Assert.Equal(12L, secondRetained.ExtendedSequence);
        Assert.Equal((byte)12, output[0]);
    }

    [Fact]
    public void PrimeThresholdAndDeadlineBothStartPlayback()
    {
        var threshold = new RtpJitterBuffer(primePackets: 2, primeDeadlineMilliseconds: 60);
        var deadline = new RtpJitterBuffer(primePackets: 3, primeDeadlineMilliseconds: 60);
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];
        byte[] payload = [1];

        Assert.True(threshold.Push(20, 10_000, payload, 100));
        Assert.Equal(RtpJitterDecisionKind.Wait, threshold.GetDecision(159, output).Kind);
        Assert.True(threshold.Push(21, 10_960, payload, 159));
        Assert.Equal(RtpJitterDecisionKind.Packet, threshold.GetDecision(159, output).Kind);

        Assert.True(deadline.Push(30, 20_000, payload, 200));
        Assert.Equal(RtpJitterDecisionKind.Wait, deadline.GetDecision(259, output).Kind);
        RtpJitterDecision expired = deadline.GetDecision(260, output);
        Assert.Equal(RtpJitterDecisionKind.Packet, expired.Kind);
        Assert.Equal(30L, expired.ExtendedSequence);
    }

    [Fact]
    public void IdleQueueStartsAFreshMissingDeadlineBeforeFecAndPlc()
    {
        var jitter = new RtpJitterBuffer(
            primePackets: 1,
            primeDeadlineMilliseconds: 0,
            missingDeadlineMilliseconds: 20);
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];
        byte[] first = [1, 1];
        byte[] following = [7, 7, 7];

        Assert.True(jitter.Push(5, 500, first, 0));
        Assert.Equal(RtpJitterDecisionKind.Packet, jitter.GetDecision(0, output).Kind);
        RtpJitterDecision emptyQueueWait = jitter.GetDecision(19, output);
        Assert.Equal(RtpJitterDecisionKind.Wait, emptyQueueWait.Kind);
        Assert.Equal(6L, emptyQueueWait.ExtendedSequence);
        Assert.Equal(1_460u, emptyQueueWait.Timestamp);
        Assert.True(jitter.Push(7, 2_420, following, 19));

        Assert.Equal(RtpJitterDecisionKind.Wait, jitter.GetDecision(20, output).Kind);
        Assert.Equal(RtpJitterDecisionKind.Wait, jitter.GetDecision(39, output).Kind);
        RtpJitterDecision fec = jitter.GetDecision(40, output);
        Assert.Equal(RtpJitterDecisionKind.Fec, fec.Kind);
        Assert.Equal(6L, fec.ExtendedSequence);
        Assert.Equal(1_460u, fec.Timestamp);
        Assert.Equal(following.Length, fec.PayloadLength);
        Assert.Equal(following, output.AsSpan(0, fec.PayloadLength).ToArray());
        Assert.Equal(1, jitter.Count);

        RtpJitterDecision followingPacket = jitter.GetDecision(40, output);
        Assert.Equal(RtpJitterDecisionKind.Packet, followingPacket.Kind);
        Assert.Equal(7L, followingPacket.ExtendedSequence);
        Assert.Equal(2_420u, followingPacket.Timestamp);
        Assert.Equal(0, jitter.Count);
        Assert.True(jitter.Push(10, 5_300, following, 59));

        Assert.Equal(RtpJitterDecisionKind.Wait, jitter.GetDecision(59, output).Kind);
        Assert.Equal(RtpJitterDecisionKind.Wait, jitter.GetDecision(78, output).Kind);
        RtpJitterDecision plc = jitter.GetDecision(79, output);
        Assert.Equal(RtpJitterDecisionKind.Plc, plc.Kind);
        Assert.Equal(8L, plc.ExtendedSequence);
        Assert.Equal(3_380u, plc.Timestamp);
        Assert.Equal(0, plc.PayloadLength);
    }

    [Fact]
    public void ImplausibleForwardJumpDropsTheOldEpochAndReprimes()
    {
        var jitter = new RtpJitterBuffer(primePackets: 1);
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];
        byte[] oldPayload = [1];
        byte[] newPayload = [2];

        Assert.True(jitter.Push(100, 1_000, oldPayload, 0));
        Assert.True(jitter.Push(2_000, 2_000, newPayload, 1));
        Assert.Equal(1, jitter.Count);

        RtpJitterDecision decision = jitter.GetDecision(1, output);
        Assert.Equal(RtpJitterDecisionKind.Packet, decision.Kind);
        Assert.Equal(2_000L, decision.ExtendedSequence);
        Assert.Equal(newPayload, output.AsSpan(0, decision.PayloadLength).ToArray());
    }

    [Theory]
    [InlineData(2000, 1)]
    [InlineData(2000, 1190)]
    [InlineData(32769, 0)]
    public void DelayedSpeechCannotReopenThePreviousTimelineDuringReprime(ushort fresh, ushort delayed)
    {
        var jitter = new RtpJitterBuffer();
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];
        for (ushort i = 0; i < 3; i++)
            Assert.True(jitter.Push(i, i * 960u, [1], i * 20));
        for (int i = 0; i < 3; i++)
            Assert.Equal(RtpJitterDecisionKind.Packet, jitter.GetDecision(40 + i * 20, output).Kind);

        int arrival = fresh * 20;
        Assert.True(jitter.Push(fresh, fresh * 960u, [2], arrival));
        Assert.False(jitter.Push(delayed, delayed * 960u, [1], arrival + 10));
        Assert.True(jitter.Push((ushort)(fresh + 2), (fresh + 2u) * 960, [4], arrival + 40));
        Assert.True(jitter.Push((ushort)(fresh + 1), (fresh + 1u) * 960, [3], arrival + 41));
        Assert.Equal(RtpJitterDecisionKind.Discontinuity, jitter.GetDecision(arrival + 60, output).Kind);
        var first = jitter.GetDecision(arrival + 60, output);
        Assert.Equal(RtpJitterDecisionKind.Packet, first.Kind);
        Assert.Equal(fresh, first.ExtendedSequence);
        Assert.Equal(1, jitter.LateDrops);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IdleRestartSkipsExpiredSpeechButKeepsRecentReordering(bool delayedFirst)
    {
        var jitter = new RtpJitterBuffer();
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];
        for (ushort i = 10; i <= 12; i++)
            Assert.True(jitter.Push(i, i * 960u, [1], (i - 10) * 20));
        for (int i = 0; i < 3; i++)
            Assert.Equal(10 + i, jitter.GetDecision(40 + i * 20, output).ExtendedSequence);
        Assert.Equal(RtpJitterDecisionKind.Wait, jitter.GetDecision(780, output).Kind);

        if (delayedFirst) jitter.Push(13, 13 * 960u, [13], 795);
        Assert.True(jitter.Push(50, 50 * 960u, [50], 800));
        if (!delayedFirst) jitter.Push(13, 13 * 960u, [13], 803);
        Assert.True(jitter.Push(49, 49 * 960u, [49], 805));
        Assert.True(jitter.Push(51, 51 * 960u, [51], 820));
        Assert.Equal(RtpJitterDecisionKind.Discontinuity, jitter.GetDecision(900, output).Kind);
        var fresh = jitter.GetDecision(900, output);
        Assert.Equal(RtpJitterDecisionKind.Packet, fresh.Kind);
        Assert.Equal(49, fresh.ExtendedSequence);
        Assert.Equal(49, output[0]);
        Assert.Equal(1, jitter.LateDrops);
    }

    [Fact]
    public void ForwardJumpAfterPlaybackResetsTheDecoderBeforeFreshSpeech()
    {
        var jitter = new RtpJitterBuffer(primePackets: 1);
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];
        Assert.True(jitter.Push(1, 960, [1], 0));
        Assert.Equal(RtpJitterDecisionKind.Packet, jitter.GetDecision(0, output).Kind);
        Assert.True(jitter.Push(2000, 960, [2], 20));
        Assert.Equal(RtpJitterDecisionKind.Discontinuity, jitter.GetDecision(20, output).Kind);
        Assert.Equal(RtpJitterDecisionKind.Packet, jitter.GetDecision(20, output).Kind);
        Assert.Equal(2, output[0]);
    }

    [Fact]
    public void EmptyQueueWaitsWithoutAdvancingExpectedSequence()
    {
        var jitter = new RtpJitterBuffer(
            primePackets: 1,
            primeDeadlineMilliseconds: 0,
            missingDeadlineMilliseconds: 0);
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];
        byte[] first = [1];
        byte[] second = [2];

        Assert.True(jitter.Push(10, 1_000, first, 0));
        Assert.Equal(RtpJitterDecisionKind.Packet, jitter.GetDecision(0, output).Kind);

        RtpJitterDecision firstWait = jitter.GetDecision(1_000, output);
        RtpJitterDecision secondWait = jitter.GetDecision(2_000, output);
        Assert.Equal(RtpJitterDecisionKind.Wait, firstWait.Kind);
        Assert.Equal(11L, firstWait.ExtendedSequence);
        Assert.Equal(1_960u, firstWait.Timestamp);
        Assert.Equal(RtpJitterDecisionKind.Wait, secondWait.Kind);
        Assert.Equal(firstWait.ExtendedSequence, secondWait.ExtendedSequence);
        Assert.Equal(firstWait.Timestamp, secondWait.Timestamp);

        Assert.True(jitter.Push(11, 1_960, second, 2_001));
        RtpJitterDecision packet = jitter.GetDecision(2_001, output);
        Assert.Equal(RtpJitterDecisionKind.Packet, packet.Kind);
        Assert.Equal(11L, packet.ExtendedSequence);
    }

    [Fact]
    public void TimestampGapAcrossWrapConcealsFramesAndRetainsContiguousPacket()
    {
        var jitter = new RtpJitterBuffer(primePackets: 1, primeDeadlineMilliseconds: 0);
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];
        byte[] first = [1];
        byte[] following = [2];
        uint firstTimestamp = uint.MaxValue - ((uint)ManagedOpusEncoder.FrameSamples - 1u);

        Assert.True(jitter.Push(ushort.MaxValue, firstTimestamp, first, 0));
        Assert.Equal(RtpJitterDecisionKind.Packet, jitter.GetDecision(0, output).Kind);
        Assert.True(jitter.Push(0, (uint)ManagedOpusEncoder.FrameSamples * 2u, following, 1));

        RtpJitterDecision plc = jitter.GetDecision(1, output);
        Assert.Equal(RtpJitterDecisionKind.Plc, plc.Kind);
        Assert.Equal(0u, plc.Timestamp);
        Assert.Equal(1, jitter.Count);

        RtpJitterDecision fec = jitter.GetDecision(1, output);
        Assert.Equal(RtpJitterDecisionKind.Fec, fec.Kind);
        Assert.Equal((uint)ManagedOpusEncoder.FrameSamples, fec.Timestamp);
        Assert.Equal(following, output.AsSpan(0, fec.PayloadLength).ToArray());
        Assert.Equal(1, jitter.Count);

        RtpJitterDecision packet = jitter.GetDecision(1, output);
        Assert.Equal(RtpJitterDecisionKind.Packet, packet.Kind);
        Assert.Equal(65_536L, packet.ExtendedSequence);
        Assert.Equal((uint)ManagedOpusEncoder.FrameSamples * 2u, packet.Timestamp);
        Assert.Equal(0, jitter.Count);
    }

    [Fact]
    public void LargeTimestampGapRebasesTimelineBeforeCurrentPacket()
    {
        var jitter = new RtpJitterBuffer(primePackets: 1, primeDeadlineMilliseconds: 0);
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];
        byte[] payload = [4];

        Assert.True(jitter.Push(20, 10_000, payload, 0));
        Assert.Equal(RtpJitterDecisionKind.Packet, jitter.GetDecision(0, output).Kind);
        uint laterTimestamp = 10_000u + (uint)ManagedOpusEncoder.FrameSamples * 7u;
        Assert.True(jitter.Push(21, laterTimestamp, payload, 1));

        RtpJitterDecision discontinuity = jitter.GetDecision(1, output);
        Assert.Equal(RtpJitterDecisionKind.Discontinuity, discontinuity.Kind);
        Assert.Equal(laterTimestamp, discontinuity.Timestamp);
        Assert.Equal(1, jitter.Count);

        RtpJitterDecision packet = jitter.GetDecision(1, output);
        Assert.Equal(RtpJitterDecisionKind.Packet, packet.Kind);
        Assert.Equal(21L, packet.ExtendedSequence);
        Assert.Equal(laterTimestamp, packet.Timestamp);
    }

    [Fact]
    public void LongSequenceLossFastForwardsWithoutDeletingRetainedPackets()
    {
        var jitter = new RtpJitterBuffer(
            capacity: 16,
            primePackets: 1,
            primeDeadlineMilliseconds: 0,
            missingDeadlineMilliseconds: 20);
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];

        Assert.True(jitter.Push(1, 1_000, [1], 0));
        Assert.Equal(RtpJitterDecisionKind.Packet, jitter.GetDecision(0, output).Kind);
        Assert.True(jitter.Push(9, 8_680, [9], 1));
        Assert.True(jitter.Push(10, 9_640, [10], 2));

        RtpJitterDecision discontinuity = jitter.GetDecision(2, output);
        Assert.Equal(RtpJitterDecisionKind.Discontinuity, discontinuity.Kind);
        Assert.Equal(9L, discontinuity.ExtendedSequence);
        Assert.Equal(2, jitter.Count);

        RtpJitterDecision retained = jitter.GetDecision(2, output);
        Assert.Equal(RtpJitterDecisionKind.Packet, retained.Kind);
        Assert.Equal(9L, retained.ExtendedSequence);
        Assert.Equal((byte)9, output[0]);
        Assert.Equal(1, jitter.Count);
    }

    [Theory]
    [InlineData(300)]
    [InlineData(400)]
    [InlineData(600)]
    public void ShortStarvationDoesNotSpendTheNextWordBeforeItArrives(int rtt)
    {
        var jitter = new RtpJitterBuffer();
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];
        int start = rtt / 2;
        for (ushort i = 0; i < 3; i++)
            Assert.True(jitter.Push(i, i * 960u, [(byte)i], start + i * 20));
        for (int i = 0; i < 3; i++)
            Assert.Equal(i, jitter.GetDecision(start + 40 + i * 20, output).ExtendedSequence);
        Assert.Equal(RtpJitterDecisionKind.Plc, jitter.GetDecision(start + 100, output).Kind);
        Assert.Equal(RtpJitterDecisionKind.Plc, jitter.GetDecision(start + 120, output).Kind);
        for (ushort i = 3; i < 8; i++)
            Assert.True(jitter.Push(i, i * 960u, [(byte)i], start + 135));
        for (int i = 3; i < 8; i++)
        {
            var packet = jitter.GetDecision(start + 140 + (i - 3) * 20, output);
            Assert.Equal(RtpJitterDecisionKind.Packet, packet.Kind);
            Assert.Equal(i, packet.ExtendedSequence);
            Assert.Equal((byte)i, output[0]);
        }
        Assert.Equal(0, jitter.LostPackets);
        Assert.Equal(0, jitter.LateDrops);
    }

    [Fact]
    public void ABrieflyStalledSenderResumesOnTheFirstContiguousPacket()
    {
        var jitter = new RtpJitterBuffer();
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];
        for (ushort i = 0; i < 3; i++) jitter.Push(i, i * 960u, [(byte)i], i * 20);
        for (int t = 40; t <= 200; t += 20) jitter.GetDecision(t, output);

        Assert.True(jitter.Push(3, 2880, [3], 215));
        Assert.Equal(RtpJitterDecisionKind.Discontinuity, jitter.GetDecision(220, output).Kind);
        Assert.Equal(RtpJitterDecisionKind.Packet, jitter.GetDecision(220, output).Kind);
        Assert.Equal(3, output[0]);
        Assert.True(jitter.Push(4, 3840, [4], 235));
        Assert.Equal(RtpJitterDecisionKind.Packet, jitter.GetDecision(240, output).Kind);
        Assert.Equal(4, output[0]);
    }

    [Fact]
    public void ConcealedEmptySlotsAreNotRepeatedWhenLossIsConfirmed()
    {
        var jitter = new RtpJitterBuffer();
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];
        for (ushort i = 0; i < 3; i++) jitter.Push(i, i * 960u, [1], i * 20);
        for (int i = 0; i < 3; i++) jitter.GetDecision(40 + i * 20, output);
        Assert.Equal(RtpJitterDecisionKind.Plc, jitter.GetDecision(100, output).Kind);
        Assert.True(jitter.Push(4, 3840, [4], 115));
        Assert.Equal(RtpJitterDecisionKind.Packet, jitter.GetDecision(120, output).Kind);
        Assert.Equal(4, output[0]);
        Assert.Equal(1, jitter.LostPackets);
        Assert.False(jitter.Push(3, 2880, [3], 125));
    }

    [Fact]
    public void ShortMixerStallKeepsAllQueuedSpeechInOrder()
    {
        var jitter = new RtpJitterBuffer();
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];
        for (ushort i = 0; i < 3; i++) jitter.Push(i, i * 960u, [(byte)i], i * 20);
        Assert.Equal(RtpJitterDecisionKind.Packet, jitter.GetDecision(40, output).Kind);
        for (ushort i = 3; i < 15; i++) jitter.Push(i, i * 960u, [(byte)i], i * 20);
        for (int i = 1; i < 15; i++)
        {
            var decision = jitter.GetDecision(280 + i * 20, output);
            Assert.Equal(RtpJitterDecisionKind.Packet, decision.Kind);
            Assert.Equal(i, decision.ExtendedSequence);
            Assert.Equal((byte)i, output[0]);
        }
        Assert.Equal(0, jitter.QueueDrops);
    }

    [Fact]
    public void ExcessBacklogFastForwardsToNewestRecoveryWindow()
    {
        var jitter = new RtpJitterBuffer(
            capacity: 16,
            primePackets: 2,
            primeDeadlineMilliseconds: 0);
        var output = new byte[ManagedOpusEncoder.MaxPacketBytes];

        for (ushort sequence = 100; sequence < 116; sequence++)
        {
            uint timestamp = 1_000u + (uint)(sequence - 100) * (uint)ManagedOpusEncoder.FrameSamples;
            Assert.True(jitter.Push(sequence, timestamp, [(byte)sequence], sequence));
        }

        RtpJitterDecision discontinuity = jitter.GetDecision(116, output);
        Assert.Equal(RtpJitterDecisionKind.Discontinuity, discontinuity.Kind);
        Assert.Equal(114L, discontinuity.ExtendedSequence);
        Assert.Equal(2, jitter.Count);
        Assert.Equal(14, jitter.QueueDrops);

        RtpJitterDecision packet = jitter.GetDecision(116, output);
        Assert.Equal(RtpJitterDecisionKind.Packet, packet.Kind);
        Assert.Equal(114L, packet.ExtendedSequence);
        Assert.Equal(1, jitter.Count);
    }

}
