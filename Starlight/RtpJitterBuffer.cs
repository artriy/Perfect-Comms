using System;

namespace PerfectComms.Starlight.Media;

public enum RtpJitterDecisionKind
{
    Wait,
    Packet,
    Fec,
    Plc,
    Discontinuity
}

public readonly struct RtpJitterDecision
{
    public RtpJitterDecisionKind Kind { get; }
    public long ExtendedSequence { get; }
    public uint Timestamp { get; }
    public int PayloadLength { get; }

    internal RtpJitterDecision(
        RtpJitterDecisionKind kind,
        long extendedSequence,
        uint timestamp,
        int payloadLength)
    {
        Kind = kind;
        ExtendedSequence = extendedSequence;
        Timestamp = timestamp;
        PayloadLength = payloadLength;
    }
}

public sealed class RtpJitterBuffer
{
    public const int DefaultCapacity = 32;
    public const int MaximumCapacity = 256;
    public const int DefaultMaximumPayloadBytes = ManagedOpusEncoder.MaxPacketBytes;

    private const int TimestampStep = ManagedOpusEncoder.FrameSamples;
    private const int MaximumForwardJump = 1_024;
    private const int MaximumRecoveryFrames = 5;
    private const long NoDeadline = long.MinValue;

    private readonly int _capacity;
    private readonly int _maximumPayloadBytes;
    private readonly int _primePackets;
    private readonly long _primeDeadlineMilliseconds;
    private readonly long _missingDeadlineMilliseconds;
    private readonly bool[] _occupied;
    private readonly long[] _sequences;
    private readonly uint[] _timestamps;
    private readonly int[] _lengths;
    private readonly byte[] _payloads;

    private int _count;
    private bool _hasHighestSequence;
    private long _highestSequence;
    private bool _started;
    private long _expectedSequence;
    private uint _nextTimestamp;
    private long _firstArrivalMilliseconds;
    private long _missingSinceMilliseconds = NoDeadline;
    private bool _backlogExceeded;
    private long _lastArrival = NoDeadline;
    private uint _lastTimestamp;
    private long _lastPlayed = NoDeadline;
    private long _lastPacketSequence;
    private int _playedPackets;
    private int _starvedFrames;
    private int _stablePackets;
    private int _extraPackets;
    private int _pendingExpansion;
    private bool _resumeImmediately;
    internal double JitterMilliseconds { get; private set; }
    internal long LateDrops { get; private set; }
    internal long QueueDrops { get; private set; }
    internal long StarvedFrames { get; private set; }
    internal long LostPackets { get; private set; }
    internal int TargetPackets => Math.Min(_capacity, _primePackets + _extraPackets);

    public RtpJitterBuffer(
        int capacity = DefaultCapacity,
        int maxPayloadBytes = DefaultMaximumPayloadBytes,
        int primePackets = 3,
        long primeDeadlineMilliseconds = 60,
        long missingDeadlineMilliseconds = 20)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(capacity, MaximumCapacity);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPayloadBytes, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxPayloadBytes, ManagedOpusEncoder.MaxPacketBytes);
        ArgumentOutOfRangeException.ThrowIfLessThan(primePackets, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(primePackets, capacity);
        ArgumentOutOfRangeException.ThrowIfNegative(primeDeadlineMilliseconds);
        ArgumentOutOfRangeException.ThrowIfNegative(missingDeadlineMilliseconds);

        _capacity = capacity;
        _maximumPayloadBytes = maxPayloadBytes;
        _primePackets = primePackets;
        _primeDeadlineMilliseconds = primeDeadlineMilliseconds;
        _missingDeadlineMilliseconds = missingDeadlineMilliseconds;
        _occupied = new bool[capacity];
        _sequences = new long[capacity];
        _timestamps = new uint[capacity];
        _lengths = new int[capacity];
        _payloads = new byte[checked(capacity * maxPayloadBytes)];
    }

    public int Count => _count;

    public bool IsPrimed => _started;

    public bool Push(
        ushort sequence,
        uint timestamp,
        ReadOnlySpan<byte> payload,
        long arrivalMilliseconds)
    {
        if (payload.IsEmpty || payload.Length > _maximumPayloadBytes)
        {
            return false;
        }

        long extendedSequence = ExtendSequence(sequence);
        if (_hasHighestSequence && extendedSequence > _highestSequence + MaximumForwardJump)
        {
            ClearState();
            _hasHighestSequence = true;
            _highestSequence = extendedSequence;
        }

        if (_started && extendedSequence < _expectedSequence)
        {
            bool resumedAfterPause = _playedPackets == 0 && _lastPlayed != NoDeadline &&
                arrivalMilliseconds - _lastPlayed >= 250;
            if (_starvedFrames == 0 || extendedSequence <= _lastPacketSequence ||
                (!resumedAfterPause && unchecked(timestamp - _nextTimestamp) >= 0x80000000u))
            {
                LateDrops++;
                return false;
            }
            _expectedSequence = extendedSequence;
        }

        if (FindSequence(extendedSequence) >= 0)
        {
            return false;
        }
        if (_count == _capacity)
        {
            int oldestSlot = FindLowestSequenceSlot();
            if (extendedSequence <= _sequences[oldestSlot])
                return false;
            QueueDrops++;
            Remove(oldestSlot);
            _backlogExceeded = true;
        }

        int slot = FindFreeSlot();
        _occupied[slot] = true;
        _sequences[slot] = extendedSequence;
        _timestamps[slot] = timestamp;
        _lengths[slot] = payload.Length;
        payload.CopyTo(_payloads.AsSpan(slot * _maximumPayloadBytes, payload.Length));
        _count++;

        if (!_hasHighestSequence || extendedSequence > _highestSequence)
        {
            if (_lastArrival != NoDeadline)
            {
                long elapsed = arrivalMilliseconds - _lastArrival;
                uint mediaElapsed = unchecked(timestamp - _lastTimestamp);
                if (elapsed is >= 0 and < 250 && mediaElapsed is > 0 and <= TimestampStep * 10)
                {
                    double variation = Math.Abs(elapsed - mediaElapsed / 48d);
                    JitterMilliseconds += (variation - JitterMilliseconds) / 16d;
                    if (_playedPackets >= 2 && JitterMilliseconds > 7 + _extraPackets * 6)
                        IncreaseCushion();
                    else if (_extraPackets > 0 && ++_stablePackets >= 150)
                    {
                        _extraPackets--;
                        _stablePackets = 0;
                    }
                }
            }
            _lastArrival = arrivalMilliseconds;
            _lastTimestamp = timestamp;
            _hasHighestSequence = true;
            _highestSequence = extendedSequence;
        }

        if (_count == 1)
        {
            _firstArrivalMilliseconds = arrivalMilliseconds;
        }

        return true;
    }

    private void IncreaseCushion()
    {
        _stablePackets = 0;
        if (_extraPackets >= 3 || TargetPackets >= _capacity) return;
        _extraPackets++;
        _pendingExpansion = 1;
    }

    public RtpJitterDecision GetDecision(long nowMilliseconds, Span<byte> payload)
    {
        if (_count == 0)
        {
            _missingSinceMilliseconds = NoDeadline;
            _backlogExceeded = false;
            if (_playedPackets >= 3 && _starvedFrames < 2 &&
                nowMilliseconds - _lastPlayed >= _starvedFrames * 20 + 10 &&
                nowMilliseconds - _lastPlayed <= 60)
            {
                if (_starvedFrames == 0) IncreaseCushion();
                _starvedFrames++;
                StarvedFrames++;
                var recovery = new RtpJitterDecision(RtpJitterDecisionKind.Plc, _expectedSequence, _nextTimestamp, 0);
                AdvanceMissing(nowMilliseconds);
                return recovery;
            }
            if (_playedPackets >= 2 && nowMilliseconds - _lastPlayed > 60)
            {
                _playedPackets = 0;
                _pendingExpansion = 0;
            }
            return new RtpJitterDecision(
                RtpJitterDecisionKind.Wait,
                _started ? _expectedSequence : -1,
                _started ? _nextTimestamp : 0,
                0);
        }

        if (_backlogExceeded || _count > TargetPackets + MaximumRecoveryFrames)
        {
            FastForwardBacklog(nowMilliseconds);
            return new RtpJitterDecision(
                RtpJitterDecisionKind.Discontinuity,
                _expectedSequence,
                _nextTimestamp,
                0);
        }

        if (!_started)
        {
            if (!_resumeImmediately && _count < TargetPackets &&
                !DeadlineReached(nowMilliseconds, _firstArrivalMilliseconds, _primeDeadlineMilliseconds + _extraPackets * 20))
            {
                return new RtpJitterDecision(RtpJitterDecisionKind.Wait, -1, 0, 0);
            }

            _resumeImmediately = false;
            int firstSlot = FindLowestSequenceSlot();
            _expectedSequence = _sequences[firstSlot];
            _nextTimestamp = _timestamps[firstSlot];
            _started = true;
            _missingSinceMilliseconds = nowMilliseconds;
        }

        if (_playedPackets == 0 && _lastPlayed != NoDeadline)
        {
            if (_count < TargetPackets &&
                !DeadlineReached(nowMilliseconds, _firstArrivalMilliseconds, _primeDeadlineMilliseconds + _extraPackets * 20))
                return new RtpJitterDecision(RtpJitterDecisionKind.Wait, _expectedSequence, _nextTimestamp, 0);
            FastForwardBacklog(nowMilliseconds);
            return new RtpJitterDecision(RtpJitterDecisionKind.Discontinuity, _expectedSequence, _nextTimestamp, 0);
        }

        int packetSlot = FindSequence(_expectedSequence);
        if (packetSlot >= 0)
        {
            uint packetTimestamp = _timestamps[packetSlot];
            uint timestampGap = unchecked(packetTimestamp - _nextTimestamp);
            if (timestampGap != 0)
            {
                if (timestampGap >= 0x80000000u ||
                    timestampGap % TimestampStep != 0 ||
                    timestampGap / TimestampStep > MaximumRecoveryFrames)
                {
                    _nextTimestamp = packetTimestamp;
                    _missingSinceMilliseconds = nowMilliseconds;
                    return new RtpJitterDecision(
                        RtpJitterDecisionKind.Discontinuity,
                        _expectedSequence,
                        packetTimestamp,
                        0);
                }

                uint missingTimestamp = _nextTimestamp;
                uint remainingGapFrames = timestampGap / TimestampStep;
                _nextTimestamp = unchecked(_nextTimestamp + TimestampStep);
                _missingSinceMilliseconds = nowMilliseconds;
                if (remainingGapFrames == 1)
                {
                    int fecLength = _lengths[packetSlot];
                    CopyPayload(packetSlot, payload, fecLength);
                    return new RtpJitterDecision(
                        RtpJitterDecisionKind.Fec,
                        _expectedSequence,
                        missingTimestamp,
                        fecLength);
                }
                return new RtpJitterDecision(
                    RtpJitterDecisionKind.Plc,
                    _expectedSequence,
                    missingTimestamp,
                    0);
            }

            if (_pendingExpansion != 0 && _playedPackets >= 2 && _starvedFrames == 0 &&
                _count < TargetPackets && nowMilliseconds - _lastPlayed >= 20)
            {
                _pendingExpansion = 0;
                return new RtpJitterDecision(RtpJitterDecisionKind.Plc, _expectedSequence, _nextTimestamp, 0);
            }
            if (_starvedFrames == 0) _pendingExpansion = 0;
            if (_lastPlayed != NoDeadline && _expectedSequence > _lastPacketSequence + 1)
                LostPackets += _expectedSequence - _lastPacketSequence - 1;
            _lastPacketSequence = _expectedSequence;
            _playedPackets++;
            _lastPlayed = nowMilliseconds;
            _starvedFrames = 0;
            int length = _lengths[packetSlot];
            CopyPayload(packetSlot, payload, length);
            long sequence = _expectedSequence;
            Remove(packetSlot);
            _expectedSequence++;
            _nextTimestamp = unchecked(packetTimestamp + TimestampStep);
            _missingSinceMilliseconds = _count == 0 ? NoDeadline : nowMilliseconds;
            return new RtpJitterDecision(RtpJitterDecisionKind.Packet, sequence, packetTimestamp, length);
        }

        int lowestSlot = FindLowestSequenceSlot();
        if (_sequences[lowestSlot] - _expectedSequence > MaximumRecoveryFrames)
        {
            _expectedSequence = _sequences[lowestSlot];
            _nextTimestamp = _timestamps[lowestSlot];
            _missingSinceMilliseconds = nowMilliseconds;
            return new RtpJitterDecision(
                RtpJitterDecisionKind.Discontinuity,
                _expectedSequence,
                _nextTimestamp,
                0);
        }

        if (_missingSinceMilliseconds == NoDeadline)
        {
            _missingSinceMilliseconds = nowMilliseconds;
        }

        if (_playedPackets < 3 && _count == 1 &&
            !DeadlineReached(nowMilliseconds, _missingSinceMilliseconds, _missingDeadlineMilliseconds))
        {
            return new RtpJitterDecision(
                RtpJitterDecisionKind.Wait,
                _expectedSequence,
                _nextTimestamp,
                0);
        }

        long missingSequence = _expectedSequence;
        uint missingSequenceTimestamp = _nextTimestamp;
        int nextPacketSlot = FindSequence(missingSequence + 1);
        if (nextPacketSlot >= 0 &&
            unchecked(_timestamps[nextPacketSlot] - missingSequenceTimestamp) == TimestampStep)
        {
            int length = _lengths[nextPacketSlot];
            CopyPayload(nextPacketSlot, payload, length);
            AdvanceMissing(nowMilliseconds);
            return new RtpJitterDecision(
                RtpJitterDecisionKind.Fec,
                missingSequence,
                missingSequenceTimestamp,
                length);
        }

        AdvanceMissing(nowMilliseconds);
        return new RtpJitterDecision(
            RtpJitterDecisionKind.Plc,
            missingSequence,
            missingSequenceTimestamp,
            0);
    }

    private void AdvanceMissing(long nowMilliseconds)
    {
        _expectedSequence++;
        _nextTimestamp = unchecked(_nextTimestamp + TimestampStep);
        _missingSinceMilliseconds = nowMilliseconds;
    }

    private void FastForwardBacklog(long nowMilliseconds)
    {
        while (_count > TargetPackets)
        {
            QueueDrops++;
            Remove(FindLowestSequenceSlot());
        }
        int firstSlot = FindLowestSequenceSlot();
        _expectedSequence = _sequences[firstSlot];
        _nextTimestamp = _timestamps[firstSlot];
        _started = true;
        _lastPlayed = NoDeadline;
        _playedPackets = _starvedFrames = _pendingExpansion = 0;
        _missingSinceMilliseconds = nowMilliseconds;
        _backlogExceeded = false;
    }

    public void Reset()
    {
        ClearState();
    }

    private long ExtendSequence(ushort sequence)
    {
        if (!_hasHighestSequence)
        {
            return sequence;
        }

        long cycle = _highestSequence & ~0xffffL;
        long candidate = cycle | sequence;
        long difference = candidate - _highestSequence;
        if (difference > short.MaxValue)
        {
            candidate -= 1L << 16;
        }
        else if (difference < short.MinValue)
        {
            candidate += 1L << 16;
        }

        return candidate;
    }

    private int FindSequence(long sequence)
    {
        for (int i = 0; i < _capacity; i++)
        {
            if (_occupied[i] && _sequences[i] == sequence)
            {
                return i;
            }
        }

        return -1;
    }

    private int FindFreeSlot()
    {
        for (int i = 0; i < _capacity; i++)
        {
            if (!_occupied[i])
            {
                return i;
            }
        }

        throw new InvalidOperationException("The RTP jitter buffer is full.");
    }

    private int FindLowestSequenceSlot()
    {
        int lowestSlot = -1;
        long lowestSequence = long.MaxValue;
        for (int i = 0; i < _capacity; i++)
        {
            if (_occupied[i] && _sequences[i] < lowestSequence)
            {
                lowestSequence = _sequences[i];
                lowestSlot = i;
            }
        }

        if (lowestSlot < 0)
        {
            throw new InvalidOperationException("The RTP jitter buffer is empty.");
        }

        return lowestSlot;
    }

    private void CopyPayload(int slot, Span<byte> destination, int length)
    {
        if (destination.Length < length)
        {
            throw new ArgumentException($"Payload output must hold at least {length} bytes.", nameof(destination));
        }

        _payloads.AsSpan(slot * _maximumPayloadBytes, length).CopyTo(destination);
    }

    private void Remove(int slot)
    {
        _occupied[slot] = false;
        _lengths[slot] = 0;
        _count--;
        if (_count == 0)
            _missingSinceMilliseconds = NoDeadline;
    }

    internal void DiscardForPrivacy()
    {
        bool resume = _started;
        ClearState();
        _resumeImmediately = resume;
    }

    private void ClearState()
    {
        Array.Clear(_occupied);
        Array.Clear(_lengths);
        Array.Clear(_payloads);
        _count = 0;
        _hasHighestSequence = false;
        _highestSequence = 0;
        _started = false;
        _lastArrival = _lastPlayed = NoDeadline;
        _playedPackets = _starvedFrames = _stablePackets = _extraPackets = _pendingExpansion = 0;
        _resumeImmediately = false;
        JitterMilliseconds = 0;
        _expectedSequence = 0;
        _nextTimestamp = 0;
        _firstArrivalMilliseconds = 0;
        _missingSinceMilliseconds = NoDeadline;
        _backlogExceeded = false;
    }

    private static bool DeadlineReached(long nowMilliseconds, long startMilliseconds, long timeoutMilliseconds)
    {
        return nowMilliseconds >= startMilliseconds &&
               nowMilliseconds - startMilliseconds >= timeoutMilliseconds;
    }
}
