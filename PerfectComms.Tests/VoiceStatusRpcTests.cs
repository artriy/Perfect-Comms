using System;
using System.Collections.Generic;
using VoiceChatPlugin.VoiceChat;
using Xunit;

public sealed class VoiceStatusRpcTests
{
    private static readonly VoiceStatusSession Room = new(-12345, 18, 10, 11);
    private static readonly VoiceRpcRoute Route = new(VoiceNetworkMode.Standalone, Room.GameId, Room.Host, 22, Room.Local);
    private static readonly VoicePlayerSnapshot Local = Player(11, 1) with { IsLocal = true };
    private static readonly VoicePlayerSnapshot Remote = Player(22, 2);
    private static readonly VoiceSelfStatus Open = new(false, false);
    private static readonly VoiceSelfStatus Muted = new(true, false);

    [Fact]
    public void OptInPublishesOnlySelfFlagsOnChangesRefreshAndNewRecipientsThenRevokesOnce()
    {
        var sent = new List<(int Client, int Player, int Flags)>();
        var sync = Tracker(sent);
        var first = Snapshot(Local, Remote);
        var joined = Snapshot(Local, Remote, Player(33, 3));
        sync.Tick(Room, first, null, 0);
        sync.Tick(Room, first, null, 12000);
        Assert.Empty(sent);
        Assert.False(sync.HasPendingRevocations);
        sync.Tick(Room, first, Open, 12001);
        Assert.True(sync.HasPendingRevocations);
        sync.Tick(Room, first, Open, 15000);
        sync.Tick(Room, first, Open, 15001);
        sync.Tick(Room, joined, Open, 15002);
        Assert.Equal(new[] { (22, 1, 4), (22, 1, 4), (33, 1, 4) }, sent);
        sent.Clear();
        sync.Tick(Room, joined, Muted, 15003);
        sync.Tick(Room, joined, null, 15004);
        Assert.False(sync.HasPendingRevocations);
        sync.Tick(Room, joined, null, 30004);
        Assert.Equal(new[] { (22, 1, 5), (33, 1, 5), (22, 1, 0), (33, 1, 0) }, sent);
    }

    [Fact]
    public void ReceivingDoesNotRequireSharingAndOnlyFreshBoundConsentedValuesAreKnown()
    {
        var sent = new List<(int, int, int)>();
        var sync = Tracker(sent);
        var snapshot = Snapshot(Local, Remote);
        sync.Tick(Room, snapshot, null, 0);
        sync.Receive(22, 2, Open, 10);
        sync.Receive(22, 3, Muted, 11);
        sync.Receive(23, 2, Muted, 12);
        Assert.Null(sync.Get(22, 3, 12));
        Assert.Null(sync.Get(23, 2, 12));
        Assert.Equal(Open, sync.Get(22, 2, 10009));
        Assert.Null(sync.Get(22, 2, 10010));
        sync.Receive(22, 2, Muted, 10011);
        sync.Receive(22, 2, Muted, 13011);
        Assert.Equal(Muted, sync.Get(22, 2, 20011));
        sync.Receive(22, 2, null, 20012);
        Assert.Null(sync.Get(22, 2, 20012));
        Assert.Empty(sent);
    }

    [Fact]
    public void OnlyLiveAuthenticatedCompatibleMembersCanExchangeStatus()
    {
        var sent = new List<int>();
        var sync = new VoiceStatusSyncTracker(id => id != 33, id => id != 44,
            (id, _) => { sent.Add(id); return true; });
        var snapshot = Snapshot(Local, Remote, Player(33, 3), Player(44, 4),
            Player(55, 5) with { Disconnected = true }, Player(66, 6) with { IsDummy = true },
            Player(77, 7) with { IsAuthenticatedClient = false }, Player(88, byte.MaxValue), Player(99, 1));
        foreach (var unavailable in new VoiceGameStateSnapshot?[]
        {
            null, snapshot with { RoutingRosterRetained = true }, snapshot with { AuthenticatedRosterAvailable = false },
            snapshot with { PlayerEnumerationCompleted = false }, snapshot with { LiveLocalPlayerResolved = false },
            snapshot with { HostClientId = 7 }, snapshot with { LocalClientId = 8 }, snapshot with { LocalPlayerId = 9 },
            snapshot with { Phase = VoiceGamePhase.EndGame }, Snapshot(Local with { IsAuthenticatedClient = false }, Remote)
        }) sync.Tick(Room, unavailable, Open, 10);
        Assert.Empty(sent);
        sync.Tick(Room, snapshot, Open, 100);
        Assert.Equal(new[] { 22 }, sent);
        foreach (var player in snapshot.Players)
        {
            sync.Receive(player.ClientId, player.PlayerId, Muted, 110);
            var actual = sync.Get(player.ClientId, player.PlayerId, 111);
            if (player.ClientId == 22) Assert.Equal(Muted, actual);
            else Assert.Null(actual);
        }
        sync.Tick(Room, null, Open, 120);
        Assert.Null(sync.Get(22, 2, 120));
        sync.Receive(22, 2, Muted, 121);
        sync.Tick(Room, snapshot, Open, 122);
        Assert.Null(sync.Get(22, 2, 122));
        Assert.Equal(new[] { 22, 22 }, sent);
    }

    [Fact]
    public void BudgetFailuresRetryPerRecipientWithoutFloodingAndRevocationSurvivesLostCompatibility()
    {
        var traffic = new VoiceRpcTraffic();
        long now = 0;
        bool compatible = true;
        var attempts = new List<(int Id, int Flags)>();
        var sync = new VoiceStatusSyncTracker(_ => true, _ => compatible, (id, body) =>
        {
            attempts.Add((id, body[1]));
            return traffic.BeginSend(id, VoiceRpcKind.Status, body.Length, now, out _);
        });
        for (int i = 0; i < 4; i++) Assert.True(traffic.BeginSend(22, VoiceRpcKind.Status, 2, now, out _));
        var snapshot = Snapshot(Local, Remote, Player(33, 3));
        for (; now < 500; now++) sync.Tick(Room, snapshot, Muted, now);
        Assert.Equal(new[] { (22, 5), (33, 5) }, attempts);
        sync.Tick(Room, snapshot, Muted, now);
        Assert.Equal(new[] { (22, 5), (33, 5), (22, 5) }, attempts);
        Assert.True(traffic.BeginSend(22, VoiceRpcKind.Status, 2, now, out _));
        attempts.Clear();
        compatible = false;
        for (; now < 1000; now++) sync.Tick(Room, snapshot, null, now);
        Assert.Equal(new[] { (22, 0), (33, 0) }, attempts);
        Assert.True(sync.HasPendingRevocations);
        sync.Tick(Room, snapshot, null, now);
        Assert.False(sync.HasPendingRevocations);
        sync.Tick(Room, snapshot, null, now + 1000);
        Assert.Equal(new[] { (22, 0), (33, 0), (22, 0) }, attempts);
    }

    [Fact]
    public void RevocationAttemptsStopAfterTheLastSuccessfulAnnouncementExpires()
    {
        var attempts = new List<int>();
        var sync = new VoiceStatusSyncTracker(_ => true, _ => true, (_, body) =>
        {
            attempts.Add(body[1]);
            return body[1] != 0;
        });
        var snapshot = Snapshot(Local, Remote);
        sync.Tick(Room, snapshot, Muted, 0);
        sync.Tick(Room, snapshot, null, 1);
        sync.Tick(Room, snapshot, null, 501);
        sync.Tick(Room, snapshot, null, 10001);
        sync.Tick(Room, snapshot, null, 10501);
        sync.Tick(Room, snapshot, null, 20000);
        Assert.False(sync.HasPendingRevocations);
        Assert.Equal(new[] { 5, 0, 0, 0 }, attempts);
    }

    [Fact]
    public void DisconnectReuseAndLocalRebindingRequireNewAnnouncements()
    {
        var sent = new List<(int, int, int)>();
        var sync = Tracker(sent);
        var snapshot = Snapshot(Local, Remote);
        sync.Tick(Room, snapshot, Open, 0);
        sync.Receive(22, 2, Muted, 1);
        sync.Forget(22);
        Assert.False(sync.HasPendingRevocations);
        Assert.Null(sync.Get(22, 2, 2));
        sync.Tick(Room, snapshot, Open, 3);
        sync.Receive(22, 2, Muted, 4);
        var rebound = Snapshot(Local, Player(22, 5));
        sync.Tick(Room, rebound, Open, 5);
        sync.Receive(22, 2, Muted, 6);
        Assert.Null(sync.Get(22, 2, 6));
        Assert.Null(sync.Get(22, 5, 6));
        sync.Receive(22, 5, Muted, 7);
        Assert.Equal(Muted, sync.Get(22, 5, 7));
        var newLocal = Snapshot(Local with { PlayerId = 6 }, Player(22, 5)) with { LocalPlayerId = 6 };
        sync.Tick(Room, newLocal, Open, 8);
        Assert.Null(sync.Get(22, 5, 8));
        sync.Receive(22, 5, Muted, 9);
        sync.Tick(Room, newLocal with { Players = [Local with { PlayerId = 6 }, Player(55, 5)] }, Open, 10);
        Assert.Null(sync.Get(22, 5, 10));
        Assert.Null(sync.Get(55, 5, 10));
        Assert.Equal(new[] { (22, 1, 4), (22, 1, 4), (22, 1, 4), (22, 6, 4), (55, 6, 4) }, sent);
    }

    [Fact]
    public void HostMigrationNewGameAndSameCodeRejoinDoNotInheritPreviousConsent()
    {
        foreach (var next in new[] { Room with { Host = 22 }, Room with { GameId = 555 }, Room with { Generation = 19 } })
        {
            var sent = new List<(int, int, int)>();
            var sync = Tracker(sent);
            var snapshot = Snapshot(Local, Remote);
            sync.Tick(Room, snapshot, Muted, 1);
            sync.Receive(22, 2, Open, 2);
            Assert.Equal(Open, sync.Get(22, 2, 2));
            sync.Tick(next, snapshot with { HostClientId = next.Host }, Muted, 3);
            Assert.Null(sync.Get(22, 2, 3));
            Assert.Equal(new[] { (22, 1, 5), (22, 1, 5) }, sent);
        }
    }

    [Fact]
    public void ProtocolNineWireHasOnlyBoundPlayerAndExplicitFlagsIncludingUnmutedAndRevoked()
    {
        foreach (var mode in new[] { VoiceNetworkMode.Registered, VoiceNetworkMode.Standalone, VoiceNetworkMode.Reactor })
        foreach (var (flags, value) in new (byte, VoiceSelfStatus?)[]
        {
            (0, null), (4, Open), (5, Muted), (6, new VoiceSelfStatus(false, true)), (7, new VoiceSelfStatus(true, true))
        })
        {
            var route = Route with { Mode = mode };
            var body = VoiceStatusRpc.EncodePayload(2, value);
            Assert.Equal(new byte[] { 2, flags }, body);
            var packet = new VoiceRpcPacket(VoiceRpcKind.Status, 3, body.Length, 0).Encode(route, body);
            Assert.Equal(9, packet[4]);
            Assert.Equal(5, packet[6]);
            var incoming = new VoiceRpcTraffic();
            Assert.True(incoming.AcceptStatus(route, packet, 2, 1000, out var received));
            Assert.Equal(value, received);
        }
    }

    [Fact]
    public void MalformedFlagsLengthsAndForeignBindingsCannotAdvanceReplayState()
    {
        for (int flags = 1; flags < 256; flags++)
            if (flags is < 4 or > 7) Assert.False(VoiceStatusRpc.TryDecodePayload([2, (byte)flags], 2, out _));
        Assert.False(VoiceStatusRpc.TryDecodePayload([255, 4], 255, out _));
        Assert.False(VoiceStatusRpc.TryDecodePayload([2, 4], 3, out _));
        Assert.False(VoiceStatusRpc.TryDecodePayload([2], 2, out _));
        Assert.False(VoiceStatusRpc.TryDecodePayload([2, 4, 0], 2, out _));
        var traffic = new VoiceRpcTraffic();
        foreach (int size in new[] { 0, 1, 3, 1000 })
            Assert.False(traffic.BeginSend(22, VoiceRpcKind.Status, size, 0, out _));
        var valid = Packet(3, 5);
        foreach (var other in new[]
        {
            Route with { GameId = 1 }, Route with { Host = 22 }, Route with { Sender = 33 },
            Route with { Target = 44 }, Route with { Mode = VoiceNetworkMode.Reactor }
        }) Assert.False(traffic.AcceptStatus(other, valid, 2, 0, out _));
        Assert.False(traffic.AcceptStatus(Route, Packet(900, 8), 2, 0, out _));
        Assert.False(traffic.AcceptStatus(Route, Packet(900, 4), 3, 0, out _));
        Assert.False(traffic.AcceptStatus(Route, valid.AsSpan(0, valid.Length - 1), 2, 0, out _));
        Assert.False(traffic.AcceptStatus(Route, [.. valid, 0], 2, 0, out _));
        Assert.True(traffic.AcceptStatus(Route, valid, 2, 0, out var status));
        Assert.Equal(Muted, status);
    }

    [Fact]
    public void DuplicateOrReorderedSharesCannotUndoRevocationEvenAcrossSequenceWrap()
    {
        var rx = new VoiceRpcTraffic();
        Assert.True(rx.AcceptStatus(Route, Packet(uint.MaxValue, 5), 2, 0, out var before));
        Assert.Equal(Muted, before);
        Assert.True(rx.AcceptStatus(Route, Packet(1, 0), 2, 1, out var revoke));
        Assert.Null(revoke);
        Assert.False(rx.AcceptStatus(Route, Packet(uint.MaxValue, 5), 2, 2, out _));
        Assert.False(rx.AcceptStatus(Route, Packet(1, 4), 2, 3, out _));
        Assert.True(rx.AcceptStatus(Route, Packet(10, 0), 2, 1000, out _));
        Assert.False(rx.AcceptStatus(Route, Packet(9, 5), 2, 1001, out _));
        rx.Forget(22);
        Assert.True(rx.AcceptStatus(Route, Packet(1, 4), 2, 1002, out var rejoined));
        Assert.Equal(Open, rejoined);
    }

    [Fact]
    public void StatusFloodsDoNotConsumeRadioSignalingOrSettingsBudgetsOrInvalidateInflightFragments()
    {
        var tx = new VoiceRpcTraffic();
        for (int id = 1; id <= 40; id++)
            for (int i = 0; i < 4; i++) Assert.True(tx.BeginSend(id, VoiceRpcKind.Status, 2, 0, out _));
        Assert.False(tx.BeginSend(41, VoiceRpcKind.Status, 2, 0, out _));
        Assert.True(tx.BeginSend(22, VoiceRpcKind.Radio, 4, 0, out var sequence));
        Assert.Equal(1u, sequence);
        Assert.True(tx.BeginSend(22, VoiceRpcKind.SettingsSnapshot, 2048, 0, out _));
        Assert.True(tx.BeginSend(22, VoiceRpcKind.Signal, 16000, 0, out _));
        Assert.True(tx.BeginSend(22, VoiceRpcKind.Status, 2, 250, out _));
        Assert.False(tx.BeginSend(22, VoiceRpcKind.Status, 2, 250, out _));

        var rx = new VoiceRpcTraffic();
        var data = new byte[1200];
        var first = new VoiceRpcPacket(VoiceRpcKind.Signal, 1, data.Length, 0).Encode(Route, data);
        var last = new VoiceRpcPacket(VoiceRpcKind.Signal, 1, data.Length, 1).Encode(Route, data);
        Assert.False(rx.Accept(Route, first, 0, out _, out _));
        Assert.True(rx.AcceptStatus(Route, Packet(1, 4), 2, 0, out _));
        Assert.True(rx.AcceptStatus(Route, Packet(100000, 5), 2, 0, out _));
        Assert.True(rx.Accept(Route, last, 1, out var kind, out var payload));
        Assert.Equal(VoiceRpcKind.Signal, kind);
        Assert.Equal(data, payload);
    }

    private static byte[] Packet(uint sequence, byte flags) =>
        new VoiceRpcPacket(VoiceRpcKind.Status, sequence, 2, 0).Encode(Route, [2, flags]);

    private static VoiceStatusSyncTracker Tracker(List<(int, int, int)> sent) =>
        new(_ => true, _ => true, (id, body) => { sent.Add((id, body[0], body[1])); return true; });

    private static VoiceGameStateSnapshot Snapshot(params VoicePlayerSnapshot[] players) =>
        new(VoiceGamePhase.Tasks, 0, Room.Local, Room.Host, Local.PlayerId, null, 0, false, -1, null,
            players, false, false, 0, 0, AuthenticatedRosterAvailable: true);

    private static VoicePlayerSnapshot Player(int clientId, byte playerId) =>
        new(playerId, clientId, "Player", default, false, false, false, false, false, false, false, true,
            VoiceControlHearingMode.None, default, -1f, IsAuthenticatedClient: true);
}
