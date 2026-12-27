using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using VoiceChatPlugin.VoiceChat;
using Xunit;

public sealed class VoiceRoomSettingsRpcSchemaTests
{
    [Fact]
    public void CurrentSchemaRoundTripsEverySettingAndModOptionExactly()
    {
        var defaults = VoiceRoomSettingsSnapshot.Defaults;
        var source = defaults with
        {
            Backend = 17,
            BackendServerUrl = "reserved.example",
            MaxChatDistance = 12.25f,
            FalloffMode = (int)VoiceFalloffMode.VoiceFocused,
            OcclusionMode = (int)VoiceOcclusionMode.HardBlock,
            WallsBlockSound = !defaults.WallsBlockSound,
            OnlyHearInSight = !defaults.OnlyHearInSight,
            ImpostorHearGhosts = !defaults.ImpostorHearGhosts,
            HearInVent = !defaults.HearInVent,
            VentPrivateChat = !defaults.VentPrivateChat,
            CommsSabDisables = !defaults.CommsSabDisables,
            CameraCanHear = !defaults.CameraCanHear,
            TeamRadio = !defaults.TeamRadio,
            TeamRadioImpostors = !defaults.TeamRadioImpostors,
            OnlyGhostsCanTalk = !defaults.OnlyGhostsCanTalk,
            OnlyMeetingOrLobby = !defaults.OnlyMeetingOrLobby,
            OnlyMeetingOrLobbyAffectsGhosts = !defaults.OnlyMeetingOrLobbyAffectsGhosts,
            TeamRadioInMeetings = !defaults.TeamRadioInMeetings,
            TeamRadioInTasks = !defaults.TeamRadioInTasks,
            GhostsHearEachOtherUnlimited = !defaults.GhostsHearEachOtherUnlimited,
            GracePeriodEnabled = !defaults.GracePeriodEnabled,
            GracePeriodSeconds = 11.5f,
            MeetingOnlyImpostorChat = !defaults.MeetingOnlyImpostorChat,
            ImpostorsTalkAcrossDeath = !defaults.ImpostorsTalkAcrossDeath,
            ImpostorsTalkAcrossDeathInMeetings = !defaults.ImpostorsTalkAcrossDeathInMeetings,
            GhostsHearLivingDuringTasks = !defaults.GhostsHearLivingDuringTasks,
        };
        var options = new[]
        {
            new VoiceRoomSettingsRpc.SyncedModOptionValue(101, IsEnum: false, Value: 1),
            new VoiceRoomSettingsRpc.SyncedModOptionValue(-202, IsEnum: true, Value: 7),
        };

        var payload = VoiceRoomSettingsRpc.EncodeSnapshotPayload(source, options);

        Assert.True(VoiceRoomSettingsRpc.TryDecodeSnapshotPayload(
            payload,
            out var decoded,
            out var decodedOptions,
            out var reason), reason);
        Assert.Equal(source.Clamp(), decoded);
        Assert.Equal(options, decodedOptions);
        Assert.Equal(VoiceRoomSettingsRpc.SnapshotSchema, payload[0]);
        Assert.Equal(payload.Length - 3, BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(1)));
        Assert.Equal(5, payload[0]);
        Assert.Equal(3 + 40 + 4 + options.Length * 9, payload.Length);
        Assert.Equal(source.ImpostorsTalkAcrossDeath ? 1 : 0, payload[3 + 16 + 17]);
        Assert.Equal(source.ImpostorsTalkAcrossDeathInMeetings ? 1 : 0, payload[3 + 16 + 18]);
        Assert.Equal(source.GhostsHearLivingDuringTasks ? 1 : 0, payload[3 + 16 + 19]);
        Assert.Equal(source.GracePeriodSeconds,
            BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(3 + 16 + 20))));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void HiddenMeetingPreferenceSurvivesClampAndWire(bool parentEnabled, bool meetingEnabled)
    {
        var source = VoiceRoomSettingsSnapshot.Defaults with
        {
            ImpostorsTalkAcrossDeath = parentEnabled,
            ImpostorsTalkAcrossDeathInMeetings = meetingEnabled,
        };
        var payload = VoiceRoomSettingsRpc.EncodeSnapshotPayload(
            source, Array.Empty<VoiceRoomSettingsRpc.SyncedModOptionValue>());

        Assert.True(VoiceRoomSettingsRpc.TryDecodeSnapshotPayload(
            payload, out var decoded, out _, out var reason), reason);
        Assert.Equal(parentEnabled, decoded.ImpostorsTalkAcrossDeath);
        Assert.Equal(meetingEnabled, decoded.ImpostorsTalkAcrossDeathInMeetings);
        Assert.Equal(meetingEnabled,
            (decoded with { ImpostorsTalkAcrossDeath = !parentEnabled }).Clamp().ImpostorsTalkAcrossDeathInMeetings);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public void GhostListeningPreferenceSurvivesTaskRestrictionsAndWire(
        bool meetingOnly, bool ghostsMeetingOnly, bool ghostListening)
    {
        var source = VoiceRoomSettingsSnapshot.Defaults with
        {
            OnlyMeetingOrLobby = meetingOnly,
            OnlyMeetingOrLobbyAffectsGhosts = ghostsMeetingOnly,
            OnlyGhostsCanTalk = true,
            GhostsHearLivingDuringTasks = ghostListening,
        };
        var payload = VoiceRoomSettingsRpc.EncodeSnapshotPayload(
            source, Array.Empty<VoiceRoomSettingsRpc.SyncedModOptionValue>());

        Assert.True(VoiceRoomSettingsRpc.TryDecodeSnapshotPayload(
            payload, out var decoded, out _, out var reason), reason);
        Assert.Equal(source.Clamp(), decoded);
        Assert.Equal(ghostListening, decoded.GhostsHearLivingDuringTasks);
        Assert.Equal(ghostListening,
            (decoded with { OnlyMeetingOrLobby = !meetingOnly }).Clamp().GhostsHearLivingDuringTasks);
    }

    [Fact]
    public void SchemaFourWithoutGhostListeningPreferenceIsRejected()
    {
        var current = VoiceRoomSettingsRpc.EncodeSnapshotPayload(
            VoiceRoomSettingsSnapshot.Defaults, Array.Empty<VoiceRoomSettingsRpc.SyncedModOptionValue>());
        const int ghostListeningOffset = 3 + 16 + 19;
        var old = new byte[current.Length - 1];
        current.AsSpan(0, ghostListeningOffset).CopyTo(old);
        current.AsSpan(ghostListeningOffset + 1).CopyTo(old.AsSpan(ghostListeningOffset));
        old[0] = 4;
        BinaryPrimitives.WriteUInt16LittleEndian(old.AsSpan(1), checked((ushort)(old.Length - 3)));

        AssertRejected(old, "unsupported-schema");
    }

    [Fact]
    public void CurrentSchemaWithoutGhostListeningPreferenceFailsClosed()
    {
        var current = VoiceRoomSettingsRpc.EncodeSnapshotPayload(
            VoiceRoomSettingsSnapshot.Defaults, Array.Empty<VoiceRoomSettingsRpc.SyncedModOptionValue>());
        const int ghostListeningOffset = 3 + 16 + 19;
        var missingPreference = new byte[current.Length - 1];
        current.AsSpan(0, ghostListeningOffset).CopyTo(missingPreference);
        current.AsSpan(ghostListeningOffset + 1).CopyTo(missingPreference.AsSpan(ghostListeningOffset));
        BinaryPrimitives.WriteUInt16LittleEndian(
            missingPreference.AsSpan(1), checked((ushort)(missingPreference.Length - 3)));

        AssertRejected(missingPreference, "settings-truncated");
    }

    [Fact]
    public void MissingSchemaHeaderFailsClosed()
        => AssertRejected(Array.Empty<byte>(), "header-truncated");

    [Theory]
    [InlineData(2)]
    [InlineData(255)]
    public void MalformedGhostListeningBooleanFailsClosed(byte invalidValue)
    {
        var payload = VoiceRoomSettingsRpc.EncodeSnapshotPayload(
            VoiceRoomSettingsSnapshot.Defaults, Array.Empty<VoiceRoomSettingsRpc.SyncedModOptionValue>());
        payload[3 + 16 + 19] = invalidValue;

        AssertRejected(payload, "invalid-boolean");
    }

    [Fact]
    public void SchemaThreeWithoutMeetingPreferenceIsRejected()
    {
        var current = VoiceRoomSettingsRpc.EncodeSnapshotPayload(
            VoiceRoomSettingsSnapshot.Defaults, Array.Empty<VoiceRoomSettingsRpc.SyncedModOptionValue>());
        const int meetingPreferenceOffset = 3 + 16 + 18;
        var old = new byte[current.Length - 2];
        current.AsSpan(0, meetingPreferenceOffset).CopyTo(old);
        current.AsSpan(meetingPreferenceOffset + 2).CopyTo(old.AsSpan(meetingPreferenceOffset));
        old[0] = 3;
        BinaryPrimitives.WriteUInt16LittleEndian(old.AsSpan(1), checked((ushort)(old.Length - 3)));

        AssertRejected(old, "unsupported-schema");
    }

    [Theory]
    [InlineData(2)]
    [InlineData(255)]
    public void MalformedMeetingPreferenceBooleanFailsClosed(byte invalidValue)
    {
        var payload = VoiceRoomSettingsRpc.EncodeSnapshotPayload(
            VoiceRoomSettingsSnapshot.Defaults, Array.Empty<VoiceRoomSettingsRpc.SyncedModOptionValue>());
        payload[3 + 16 + 18] = invalidValue;

        AssertRejected(payload, "invalid-boolean");
    }

    [Fact]
    public void LastMalformedOptionDiscardsSettingsAndAllPrecedingOptions()
    {
        var payload = VoiceRoomSettingsRpc.EncodeSnapshotPayload(VoiceRoomSettingsSnapshot.Defaults,
        [
            new(101, true, 7),
            new(202, false, 1),
        ]);
        payload[^5] = 2;
        AssertRejected(payload, "invalid-mod-option-kind");
        payload[^5] = 0;
        payload[^4] = 2;
        AssertRejected(payload, "invalid-mod-option-boolean");
    }

    [Theory]
    [InlineData(3 + 4, 0, "invalid-setting")]
    [InlineData(3 + 8, 255, "invalid-setting")]
    [InlineData(3 + 12, -1, "invalid-setting")]
    [InlineData(3 + 36, 0x7F800000, "non-finite-number")]
    public void InvalidNumericSettingsFailClosed(int offset, int bits, string reason)
    {
        var payload = VoiceRoomSettingsRpc.EncodeSnapshotPayload(VoiceRoomSettingsSnapshot.Defaults, []);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(offset), bits);
        AssertRejected(payload, reason);
    }

    [Fact]
    public void UnsupportedSchemaInvalidBooleanAndTrailingDataFailClosed()
    {
        var payload = VoiceRoomSettingsRpc.EncodeSnapshotPayload(
            VoiceRoomSettingsSnapshot.Defaults,
            Array.Empty<VoiceRoomSettingsRpc.SyncedModOptionValue>());

        var unsupported = (byte[])payload.Clone();
        unsupported[0] = checked((byte)(VoiceRoomSettingsRpc.SnapshotSchema + 1));
        AssertRejected(unsupported, "unsupported-schema");

        var invalidBoolean = (byte[])payload.Clone();
        invalidBoolean[3 + 16] = 2;
        AssertRejected(invalidBoolean, "invalid-boolean");

        var trailing = new byte[payload.Length + 1];
        payload.CopyTo(trailing, 0);
        trailing[^1] = 0x5A;
        BinaryPrimitives.WriteUInt16LittleEndian(trailing.AsSpan(1), checked((ushort)(trailing.Length - 3)));
        AssertRejected(trailing, "invalid-mod-option-block");
    }

    [Fact]
    public void TruncatedOptionBlockReturnsNoPartialDecodedValues()
    {
        var options = new[]
        {
            new VoiceRoomSettingsRpc.SyncedModOptionValue(1, false, 1),
            new VoiceRoomSettingsRpc.SyncedModOptionValue(2, true, 2),
        };
        var valid = VoiceRoomSettingsRpc.EncodeSnapshotPayload(VoiceRoomSettingsSnapshot.Defaults, options);
        var truncated = valid.AsSpan(0, valid.Length - 1).ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(truncated.AsSpan(1), checked((ushort)(truncated.Length - 3)));

        Assert.False(VoiceRoomSettingsRpc.TryDecodeSnapshotPayload(
            truncated,
            out var decoded,
            out var decodedOptions,
            out var reason));
        Assert.Equal("invalid-mod-option-block", reason);
        Assert.Equal(default, decoded);
        Assert.Empty(decodedOptions);
    }

    [Fact]
    public void EncoderAndDecoderEnforcePayloadAndOptionBounds()
    {
        var tooMany = new List<VoiceRoomSettingsRpc.SyncedModOptionValue>();
        for (int i = 0; i < 257; i++)
            tooMany.Add(new VoiceRoomSettingsRpc.SyncedModOptionValue(i, true, i));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            VoiceRoomSettingsRpc.EncodeSnapshotPayload(VoiceRoomSettingsSnapshot.Defaults, tooMany));

        var oversized = new byte[VoiceRoomSettingsRpc.MaxSnapshotPayloadBytes + 1];
        Assert.False(VoiceRoomSettingsRpc.TryDecodeSnapshotPayload(
            oversized,
            out _,
            out var decodedOptions,
            out var reason));
        Assert.Equal("payload-oversized", reason);
        Assert.Empty(decodedOptions);
    }

    private static void AssertRejected(byte[] payload, string expectedReason)
    {
        Assert.False(VoiceRoomSettingsRpc.TryDecodeSnapshotPayload(
            payload,
            out var decoded,
            out var options,
            out var reason));
        Assert.Equal(expectedReason, reason);
        Assert.Equal(default, decoded);
        Assert.Empty(options);
    }
}
