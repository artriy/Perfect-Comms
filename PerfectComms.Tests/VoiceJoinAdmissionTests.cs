using System;
using System.Text;
using VoiceChatPlugin.VoiceChat;
using Xunit;

public sealed class VoiceJoinAdmissionTests
{
    private const string Version = "4.2.0";

    [Fact]
    public void MatchingSceneAdmitsAnInstalledClientInBothModes()
    {
        byte[] frame = [0xac, 0x02, .. "\u0005LobbyPCV1\u00054.2.0"u8];
        var join = VoiceJoinAdmission.ClassifyScene(frame, Version);
        Assert.Equal(300, join.ClientId);
        Assert.Equal(VoiceJoinMarker.Exact, join.Marker);
        Assert.True(join.Installed);
        Assert.True(join.Allowed(true));
        Assert.True(join.Allowed(false));
    }

    [Fact]
    public void VanillaGuestIsTextOnlyWhenOptional()
    {
        var join = VoiceJoinAdmission.ClassifyScene("\u0001\u0005Lobby"u8, Version);
        Assert.Equal(VoiceJoinMarker.Absent, join.Marker);
        Assert.False(join.Installed);
        Assert.False(join.Allowed(true));
        Assert.True(join.Allowed(false));
    }

    [Fact]
    public void OldInstallationCannotJoinAsTextOnlyAfterAnEarlierMatch()
    {
        var matching = VoiceJoinAdmission.ClassifyScene("\u0001\u0005LobbyPCV1\u00054.2.0"u8, Version);
        var old = VoiceJoinAdmission.ClassifyScene("\u0001\u0005LobbyPCV1\u00064.1.13"u8, Version);
        Assert.Equal(matching.ClientId, old.ClientId);
        Assert.True(matching.Installed);
        Assert.Equal("4.1.13", old.ClientVersion);
        AssertRejected(old, VoiceJoinMarker.Mismatch);
    }

    [Fact]
    public void PartialSceneOrMarkerNeverCountsAsCleanAbsence()
    {
        ReadOnlySpan<byte> frame = "\u0001\u0005LobbyPCV1\u00054.2.0"u8;
        int vanillaLength = "\u0001\u0005Lobby"u8.Length;
        for (int length = 0; length < frame.Length; length++)
        {
            if (length == vanillaLength) continue;
            var join = VoiceJoinAdmission.ClassifyScene(frame[..length], Version);
            if (length > vanillaLength && length < vanillaLength + VoiceJoinAdmission.Magic.Length)
            {
                Assert.Equal(VoiceJoinMarker.Foreign, join.Marker);
                Assert.False(join.Installed);
                Assert.False(join.Allowed(true));
            }
            else AssertRejected(join, VoiceJoinMarker.Malformed);
        }
    }

    [Theory]
    [InlineData("P")]
    [InlineData("PC")]
    [InlineData("PCV")]
    [InlineData("reactor")]
    [InlineData("PCV2\u00054.2.0")]
    [InlineData("\0")]
    [InlineData("otherPCV1\u00054.2.0")]
    public void ForeignExtensionDoesNotClaimVoiceOrRejectAnOptionalGuest(string suffix)
    {
        var join = VoiceJoinAdmission.ClassifyScene(Encoding.UTF8.GetBytes("\u0001\u0005Lobby" + suffix), Version);
        Assert.Equal(VoiceJoinMarker.Foreign, join.Marker);
        Assert.False(join.Installed);
        Assert.False(join.Allowed(true));
        Assert.True(join.Allowed(false));
    }

    [Theory]
    [InlineData("\u0001\0")]
    [InlineData("\u0001\u0002  ")]
    [InlineData("\u0001\u0005Lob\0y")]
    [InlineData("\u0001\u0005LobbyPCV1\0")]
    [InlineData("\u0001\u0005LobbyPCV1\u00054.2.0!")]
    [InlineData("\u0001\u0005LobbyPCV1\u00054.2.0PCV1\u00054.2.0")]
    [InlineData("\u0001\u0005LobbyPCV1\u0006<bold>")]
    public void InvalidSceneOrVersionIsRejectedInBothModes(string packet)
        => AssertRejected(VoiceJoinAdmission.ClassifyScene(Encoding.UTF8.GetBytes(packet), Version), VoiceJoinMarker.Malformed);

    [Fact]
    public void InvalidPackedValuesAndMalformedUtf8CannotBecomeVanillaJoins()
    {
        byte[][] packets =
        [
            [0x81, 0, 1, 65],
            [0xff, 0xff, 0xff, 0xff, 8, 1, 65],
            [1, 0x81, 0, 65],
            [1, 0xff, 0xff, 0xff, 0xff, 7, 65],
            [1, 1, 0xff],
            [1, 1, 65, .. "PCV1"u8, 0x85, 0, .. "4.2.0"u8],
            [1, 1, 65, .. "PCV1"u8, 1, 0xff],
            [1, 1, 65, .. "PCV1"u8, 65, .. Encoding.ASCII.GetBytes(new string('1', 65))],
            [1, 0x80, 8, .. Encoding.ASCII.GetBytes(new string('A', 1024))]
        ];
        foreach (var packet in packets)
            AssertRejected(VoiceJoinAdmission.ClassifyScene(packet, Version), VoiceJoinMarker.Malformed);
    }

    [Fact]
    public void OnlyAnEntireKnownKickReasonIsIntercepted()
    {
        byte[] frame = [240, .. "PCV1"u8, 6, .. "A\nB123"u8];
        Assert.True(VoiceJoinAdmission.TryReadKickReason(frame, out var reason));
        Assert.Equal("A\nB123", reason);
        for (int length = 0; length < frame.Length; length++)
            Assert.False(VoiceJoinAdmission.TryReadKickReason(frame.AsSpan(0, length), out _));
        Assert.False(VoiceJoinAdmission.TryReadKickReason([.. frame, 0], out _));
        Assert.False(VoiceJoinAdmission.TryReadKickReason([240, 6, .. "A\nB123"u8], out _));
        Assert.False(VoiceJoinAdmission.TryReadKickReason([240, .. "PCV1"u8, 1, 0xff], out _));
        Assert.False(VoiceJoinAdmission.TryReadKickReason([239, .. "PCV1"u8, 6, .. "A\nB123"u8], out _));
    }

    private static void AssertRejected(VoiceJoinAdmission join, VoiceJoinMarker marker)
    {
        Assert.Equal(marker, join.Marker);
        Assert.False(join.Installed);
        Assert.False(join.Allowed(true));
        Assert.False(join.Allowed(false));
    }
}
