using System;
using System.Linq;
using VoiceChatPlugin.VoiceChat;
using Xunit;

public sealed class VoiceRosterTests
{
    private static VoiceRoster Host()
    {
        var roster = new VoiceRoster();
        roster.Promote(7, false);
        return roster;
    }

    [Fact]
    public void TextAndPendingPlayersNeverBecomeVoicePeersByJoiningTheGame()
    {
        var room = Host();
        Assert.True(room.SetRequired(false, false, 0));
        for (int id = 8; id <= 16; id++) room.Admit(id, id <= 9);
        Assert.False(room.Confirm(10));
        Assert.True(VoiceRoster.TryDecode(room.Encode(-100), -100, 7, 8, false, out var pending));
        Assert.False(pending.Active(8));
        Assert.True(room.Confirm(8));
        Assert.True(room.Confirm(9));
        Assert.True(VoiceRoster.TryDecode(room.Encode(-100), -100, 7, 8, false, out var guest));
        Assert.False(guest.Required);
        Assert.Equal(new[] { 7, 8, 9 }, Enumerable.Range(7, 10).Where(guest.Active));
        Assert.False(guest.SetRequired(true, false, 7));
        Assert.False(guest.Required);
        Assert.True(guest.SetRequired(true, false, 0));
    }

    [Fact]
    public void DuplicateRequestsDoNotResetVoiceAndReusedIdsNeedNewConfirmation()
    {
        var room = Host();
        room.Admit(8, true);
        Assert.True(room.Confirm(8));
        int revision = room.Revision;
        room.Admit(8, true);
        Assert.True(room.Confirm(8));
        Assert.Equal(revision, room.Revision);
        Assert.True(room.Active(8));
        room.Admit(8, false);
        Assert.False(room.Confirm(8));
        room.Admit(8, true);
        Assert.False(room.Active(8));
        Assert.True(room.Confirm(8));
        Assert.True(room.Active(8));
    }

    [Fact]
    public void NewHostInheritsModeAndNewRoomStartsStrict()
    {
        var room = Host();
        Assert.False(room.SetRequired(false, true, 0));
        Assert.False(room.SetRequired(false, false, 1));
        Assert.True(room.SetRequired(false, false, 0));
        room.Admit(8, true);
        room.Admit(9, true);
        Assert.True(room.Confirm(9));
        var bytes = room.Encode(123);
        Assert.True(VoiceRoster.TryDecode(bytes, 123, 7, 8, false, out var next));
        next.Promote(8, false);
        next.Admit(7, false);
        Assert.False(next.Required);
        Assert.True(next.Active(8));
        Assert.True(next.Active(9));
        Assert.False(next.Includes(7));
        Assert.True(VoiceRoster.TryDecode(next.Encode(123), 123, 8, 9, false, out var guest));
        Assert.False(guest.Required);
        guest.Promote(9, true);
        Assert.True(guest.Required);
        Assert.False(VoiceRoster.TryDecode(bytes, 123, 8, 9, false, out _));
        Assert.False(VoiceRoster.TryDecode(bytes, 124, 7, 9, false, out _));
        Assert.False(VoiceRoster.TryDecode(bytes, 123, 7, 42, false, out _));
        Assert.False(VoiceRoster.TryDecode(bytes, 123, 7, 9, true, out _));
        Assert.True(Host().Required);
    }

    [Fact]
    public void BrokenOrAmbiguousUpdatesCannotReplaceConfirmedMembers()
    {
        var room = Host();
        room.Admit(8, true);
        Assert.True(room.Confirm(8));
        var bytes = room.Encode(22);
        for (int i = 0; i < bytes.Length; i++)
            Assert.False(VoiceRoster.TryDecode(bytes.AsSpan(0, i), 22, 7, 8, false, out _));
        Assert.False(VoiceRoster.TryDecode(bytes.Append((byte)0).ToArray(), 22, 7, 8, false, out _));
        Assert.False(VoiceRoster.TryDecode(new byte[VoiceRoster.MaxBytes + 1], 22, 7, 8, false, out _));
        bytes[^1] = 2;
        Assert.False(VoiceRoster.TryDecode(bytes, 22, 7, 8, false, out _));
        bytes[^1] = 1;
        bytes.AsSpan(15, 4).CopyTo(bytes.AsSpan(20));
        Assert.False(VoiceRoster.TryDecode(bytes, 22, 7, 7, false, out _));
    }

    [Theory]
    [InlineData(15)]
    [InlineData(99)]
    [InlineData(127)]
    public void FullRoomsRetainEveryConfirmedPlayer(int population)
    {
        var room = Host();
        foreach (int id in Enumerable.Range(8, population - 1))
        {
            room.Admit(id, true);
            Assert.True(room.Confirm(id));
        }
        Assert.True(VoiceRoster.TryDecode(room.Encode(789), 789, 7, 8, true, out var guest));
        Assert.Equal(population, guest.Installed.Count);
        Assert.Equal(Enumerable.Range(7, population), guest.Installed.Where(guest.Active).OrderBy(id => id));
    }
}
