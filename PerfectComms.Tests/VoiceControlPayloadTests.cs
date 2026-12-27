using System;
using System.Buffers.Binary;
using System.Text;
using VoiceChatPlugin;
using VoiceChatPlugin.VoiceChat;
using Xunit;
using Option = VoiceChatPlugin.VoiceChat.VoiceRoomSettingsRpc.SyncedModOptionValue;

public sealed class VoiceControlPayloadTests
{
    [Fact]
    public void BootstrapRequestRequiresCurrentGameHostAndExactVersion()
    {
        var request = VoiceRoomSettingsRpc.EncodeRequestPayload(-42, 0);
        Assert.True(VoiceRoomSettingsRpc.MatchesRequest(request, -42, 0));
        Assert.Equal(VoiceChatPluginMain.Version, Encoding.UTF8.GetString(request.AsSpan(9)));
        Assert.False(VoiceRoomSettingsRpc.MatchesRequest(request, 42, 0));
        Assert.False(VoiceRoomSettingsRpc.MatchesRequest(request, -42, 1));
        for (int i = 0; i < request.Length; i++)
            Assert.False(VoiceRoomSettingsRpc.MatchesRequest(request.AsSpan(0, i), -42, 0));
        Assert.False(VoiceRoomSettingsRpc.MatchesRequest([.. request, 0], -42, 0));
        Assert.False(VoiceRoomSettingsRpc.MatchesRequest(new byte[129], -42, 0));
        request[^1] ^= 1;
        Assert.False(VoiceRoomSettingsRpc.MatchesRequest(request, -42, 0));
        request[^1] = 0xff;
        Assert.False(VoiceRoomSettingsRpc.MatchesRequest(request, -42, 0));
        request = VoiceRoomSettingsRpc.EncodeRequestPayload(-42, 0);
        request[8]--;
        Assert.False(VoiceRoomSettingsRpc.MatchesRequest(request, -42, 0));
    }

    [Fact]
    public void CompleteSnapshotPreservesConfirmedAndPendingSeatsAndAllOptions()
    {
        var roster = new VoiceRoster();
        roster.Promote(0, reactor: false, wasGuest: false);
        for (int id = 1; id < 127; id++) roster.Admit(id, installed: true);
        Assert.True(roster.Confirm(2));
        var options = new Option[256];
        for (int i = 0; i < options.Length; i++)
            options[i] = new Option(i, i % 2 != 0, i % 2 == 0 ? 1 : BitConverter.SingleToInt32Bits(-i));
        var settings = VoiceRoomSettingsSnapshot.Defaults with { GhostsHearLivingDuringTasks = true };
        var payload = VoiceRoomSettingsRpc.EncodeSnapshot(roster.Encode(-42), settings, options);

        Assert.InRange(payload.Length, 1201, 4096);
        Assert.True(VoiceRoomSettingsRpc.TryDecodeSnapshotEnvelope(payload,
            out var seats, out var decoded, out var values, out var reason), reason);
        Assert.Equal(settings, decoded);
        Assert.Equal(options, values);
        Assert.True(VoiceRoster.TryDecode(seats, -42, 0, 126, false, out var guest));
        Assert.True(guest.Active(2));
        Assert.True(guest.Includes(126));
        Assert.False(guest.Active(126));
        Assert.False(VoiceRoster.TryDecode(seats, -43, 0, 126, false, out _));
        Assert.False(VoiceRoster.TryDecode(seats, -42, 2, 126, false, out _));
        Assert.False(VoiceRoster.TryDecode(seats, -42, 0, 127, false, out _));
    }

    [Fact]
    public void TruncatedOrMalformedSnapshotNeverExposesRosterRulesOrOptions()
    {
        var roster = new VoiceRoster();
        roster.Promote(7, reactor: false, wasGuest: false);
        roster.Admit(8, installed: true);
        var settings = VoiceRoomSettingsSnapshot.Defaults with { GhostsHearLivingDuringTasks = true };
        var payload = VoiceRoomSettingsRpc.EncodeSnapshot(roster.Encode(22), settings,
            [new Option(1, true, 7), new Option(2, false, 0)]);
        for (int i = 0; i < payload.Length; i++) AssertInvalidSnapshot(payload.AsSpan(0, i));
        AssertInvalidSnapshot([.. payload, 0]);
        AssertInvalidSnapshot(new byte[4097]);
        payload[3] ^= 1;
        AssertInvalidSnapshot(payload);
        payload[3] ^= 1;
        payload[^1] = 1;
        AssertInvalidSnapshot(payload);
        payload[^1] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(payload, 0);
        AssertInvalidSnapshot(payload);
        BinaryPrimitives.WriteUInt16LittleEndian(payload, ushort.MaxValue);
        AssertInvalidSnapshot(payload);

        var oversized = new byte[VoiceRoster.MaxBytes + 1];
        Assert.Throws<ArgumentOutOfRangeException>(() => VoiceRoomSettingsRpc.EncodeSnapshot(oversized, settings, []));
        var body = VoiceRoomSettingsRpc.EncodeSnapshotPayload(settings, []);
        byte[] envelope = [0, 0, .. oversized, .. body];
        BinaryPrimitives.WriteUInt16LittleEndian(envelope, checked((ushort)oversized.Length));
        AssertInvalidSnapshot(envelope);
    }

    private static void AssertInvalidSnapshot(ReadOnlySpan<byte> payload)
    {
        Assert.False(VoiceRoomSettingsRpc.TryDecodeSnapshotEnvelope(payload,
            out var seats, out var settings, out var options, out _));
        Assert.True(seats.IsEmpty);
        Assert.Equal(default, settings);
        Assert.Empty(options);
    }

    [Fact]
    public void MaximumSchemaBodyValidatesReservedTextAndOptionCountIndependently()
    {
        const int urlLengthOffset = 3 + 40;
        var options = new Option[256];
        for (int i = 0; i < options.Length; i++) options[i] = new Option(i, true, i);
        var rules = VoiceRoomSettingsRpc.EncodeSnapshotPayload(VoiceRoomSettingsSnapshot.Defaults, options);
        var payload = new byte[VoiceRoomSettingsRpc.MaxSnapshotPayloadBytes];
        rules.AsSpan(0, urlLengthOffset).CopyTo(payload);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(1), checked((ushort)(payload.Length - 3)));
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(urlLengthOffset), 512);
        var text = payload.AsSpan(urlLengthOffset + 2, 512);
        text.Fill((byte)'a');
        rules.AsSpan(urlLengthOffset + 2).CopyTo(payload.AsSpan(urlLengthOffset + 2 + text.Length));
        Assert.True(VoiceRoomSettingsRpc.TryDecodeSnapshotPayload(payload,
            out var settings, out var received, out var reason), reason);
        Assert.Equal(VoiceRoomSettingsSnapshot.Defaults, settings);
        Assert.Equal(options, received);
        text[^1] = 0xff;
        Assert.False(VoiceRoomSettingsRpc.TryDecodeSnapshotPayload(payload, out _, out _, out _));
        text[^1] = (byte)'a';
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(urlLengthOffset), 513);
        Assert.False(VoiceRoomSettingsRpc.TryDecodeSnapshotPayload(payload, out _, out _, out _));

        byte[] tooMany = [.. rules, .. new byte[9]];
        BinaryPrimitives.WriteUInt16LittleEndian(tooMany.AsSpan(1), checked((ushort)(tooMany.Length - 3)));
        BinaryPrimitives.WriteUInt16LittleEndian(tooMany.AsSpan(urlLengthOffset + 2), 257);
        Assert.False(VoiceRoomSettingsRpc.TryDecodeSnapshotPayload(tooMany, out _, out _, out _));
    }

    [Fact]
    public void PrivateRadioPreservesPlayerChannelPhaseAndMaximalMultibyteKey()
    {
        string key = new string('\u4e00', 191) + "\0" + new string('\u58f0', 192);
        VoiceRadioState[] states =
        [
            VoiceRadioState.BuiltIn(VoiceTeamRadioChannel.Impostors),
            VoiceRadioState.BuiltIn(VoiceTeamRadioChannel.All),
            VoiceRadioState.Managed("mod\0group"),
            VoiceRadioState.Managed(key),
        ];
        foreach (var state in states)
        {
            Assert.True(state.IsActive);
            foreach (var phase in new[] { VoiceGamePhase.Tasks, VoiceGamePhase.Meeting, VoiceGamePhase.Exile })
            {
                Assert.True(VoiceRadioStateRpc.TryEncodePayload(0, state, phase, out var payload));
                Assert.True(payload.Length <= 1200);
                Assert.True(VoiceRadioStateRpc.TryDecodePayload(payload, 0, out var decoded, out var receivedPhase));
                Assert.Equal(state, decoded);
                Assert.Equal(phase, receivedPhase);
                Assert.False(VoiceRadioStateRpc.TryDecodePayload(payload, 1, out _, out _));
                Assert.False(VoiceRadioStateRpc.TryDecodePayload([.. payload, 0], 0, out _, out _));
                for (int i = 0; i < payload.Length; i++)
                    Assert.False(VoiceRadioStateRpc.TryDecodePayload(payload.AsSpan(0, i), 0, out _, out _));
            }
        }
    }

    [Fact]
    public void LostReleaseExpiresAfterMissedActiveHeartbeatsWithoutExtendingOnPlayback()
    {
        var remote = new RemoteRadioStates();
        var radio = VoiceRadioState.Managed("mod\0pair");
        remote.Receive(27, 3, radio, 100);
        Assert.Equal(radio, remote.Get(27, 3, 2099));
        remote.Receive(27, 3, radio, 2100);
        Assert.Equal(radio, remote.Get(27, 3, 5099));
        Assert.Equal(VoiceRadioState.None, remote.Get(27, 3, 5100));
        remote.Receive(27, 3, radio, 5200);
        remote.Receive(27, 3, VoiceRadioState.None, 5300);
        Assert.Equal(VoiceRadioState.None, remote.Get(27, 3, 5301));
    }

    [Fact]
    public void RadioDoesNotFollowReusedPlayerIdsOrResurfaceAfterRemappingLeaveOrReset()
    {
        var remote = new RemoteRadioStates();
        var radio = VoiceRadioState.BuiltIn(VoiceTeamRadioChannel.Impostors);
        remote.Receive(27, 3, radio, 100);
        Assert.Equal(VoiceRadioState.None, remote.Get(28, 3, 101));
        remote.Receive(28, 3, radio, 102);
        remote.Forget(27);
        Assert.Equal(radio, remote.Get(28, 3, 103));
        Assert.Equal(VoiceRadioState.None, remote.Get(27, 3, 103));
        Assert.Equal(VoiceRadioState.None, remote.Get(28, 4, 104));
        Assert.Equal(VoiceRadioState.None, remote.Get(28, 3, 105));
        remote.Receive(28, 4, radio, 106);
        remote.Clear();
        Assert.Equal(VoiceRadioState.None, remote.Get(28, 4, 107));
    }

    [Fact]
    public void RadioReleaseRemainsValidAcrossTransitionsIncludingZeroState()
    {
        foreach (var phase in Enum.GetValues<VoiceGamePhase>())
        {
            Assert.True(VoiceRadioStateRpc.TryEncodePayload(0, default, phase, out var payload));
            Assert.True(VoiceRadioStateRpc.TryDecodePayload(payload, 0, out var state, out var receivedPhase));
            Assert.Equal(VoiceRadioState.None, state);
            Assert.Equal(phase, receivedPhase);
        }
        Assert.True(VoiceRadioStateRpc.TryDecodePayload([0, 0, 0, 0], 0, out var released, out _));
        Assert.Equal(VoiceRadioState.None, released);
    }

    [Theory]
    [InlineData(2, 1, (int)VoiceGamePhase.Tasks)]
    [InlineData(0, 1, (int)VoiceGamePhase.Tasks)]
    [InlineData(1, 0, (int)VoiceGamePhase.Meeting)]
    [InlineData(1, 2, (int)VoiceGamePhase.Tasks)]
    [InlineData(1, 4, (int)VoiceGamePhase.Tasks)]
    [InlineData(1, 1, (int)VoiceGamePhase.Lobby)]
    [InlineData(1, 1, 255)]
    [InlineData(0, 0, 255)]
    public void InvalidRadioHeadersDoNotBecomeActiveOrRelease(byte active, byte channel, byte phase)
    {
        Assert.False(VoiceRadioStateRpc.TryDecodePayload([3, active, channel, phase], 3, out _, out _));
    }

    [Fact]
    public void InvalidManagedKeysAreNeverSentOrAcceptedAsReleases()
    {
        const byte tasks = (byte)VoiceGamePhase.Tasks;
        const byte external = (byte)VoiceTeamRadioChannel.External;
        foreach (string key in new[] { "", "mod", "mod\0", "\0team", "a\0b\0c", "mod\0k\n", "m\0" + new string('x', 383) })
        {
            var state = new VoiceRadioState(VoiceTeamRadioChannel.External, key);
            Assert.False(VoiceRadioStateRpc.TryEncodePayload(3, state, VoiceGamePhase.Tasks, out _));
            var bytes = Encoding.UTF8.GetBytes(key);
            byte[] wire = [3, 1, external, tasks, 0, 0, .. bytes];
            BinaryPrimitives.WriteUInt16LittleEndian(wire.AsSpan(4), checked((ushort)bytes.Length));
            Assert.False(VoiceRadioStateRpc.TryDecodePayload(wire, 3, out _, out _));
        }
        Assert.False(VoiceRadioStateRpc.TryDecodePayload([3, 1, external, tasks, 3, 0, 65, 0, 255], 3, out _, out _));
        var malformed = new VoiceRadioState(VoiceTeamRadioChannel.External, "mod\0\ud800");
        Assert.False(VoiceRadioStateRpc.TryEncodePayload(3, malformed, VoiceGamePhase.Tasks, out _));
        var leakedKey = new VoiceRadioState(VoiceTeamRadioChannel.Impostors, "mod\0team");
        Assert.False(VoiceRadioStateRpc.TryEncodePayload(3, leakedKey, VoiceGamePhase.Tasks, out _));
    }
}
