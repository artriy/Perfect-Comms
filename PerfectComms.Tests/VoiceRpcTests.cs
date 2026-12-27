using System;
using System.Collections.Generic;
using System.Linq;
using VoiceChatPlugin.VoiceChat;
using Xunit;
using Option = VoiceChatPlugin.VoiceChat.VoiceRoomSettingsRpc.SyncedModOptionValue;

public sealed class VoiceRpcTests
{
    private static readonly VoiceRpcRoute Route = new(VoiceNetworkMode.Standalone, -83122, 5, 5, 8);

    [Fact]
    public void ChannelIsOutsideTheGameAndRetiredOrKnownForeignAllocations()
    {
        Assert.False(Enum.IsDefined(typeof(RpcCalls), VoiceRpc.StandaloneId));
        Assert.DoesNotContain(VoiceRpc.StandaloneId, new byte[] { 198, 203, 205, 209, 247, 250, 252, 253, 254, 255 });
    }

    [Fact]
    public void ForeignBytesWrongRoutesAndSpoofedDirectionsCannotDispatchOrPoisonAValidSequence()
    {
        var traffic = new VoiceRpcTraffic();
        var encoded = Encode(VoiceRpcKind.SettingsSnapshot, 1, [1, 2, 3]);
        var original = encoded.ToArray();
        foreach (var route in new[]
        {
            Route with { Mode = VoiceNetworkMode.Reactor }, Route with { Mode = VoiceNetworkMode.Registered },
            Route with { Mode = VoiceNetworkMode.Disabled }, Route with { Mode = (VoiceNetworkMode)222 },
            Route with { GameId = 1 }, Route with { Host = 8 }, Route with { Sender = 6 }, Route with { Target = 6 }
        }) Assert.False(traffic.Accept(route, encoded, 100, out _, out _));
        Assert.False((Route with { Mode = (VoiceNetworkMode)222 }).Allows(VoiceRpcKind.Radio));
        Assert.False((Route with { Host = 6 }).Allows(VoiceRpcKind.SettingsSnapshot));
        Assert.False((Route with { GameId = 0 }).Allows(VoiceRpcKind.Signal));
        Assert.False((Route with { Sender = 8 }).Allows(VoiceRpcKind.Signal));
        Assert.False((Route with { Target = -1 }).Allows(VoiceRpcKind.Radio));
        Assert.False(Route.Allows(VoiceRpcKind.SettingsRequest));
        Assert.True((Route with { Sender = 8, Target = 5 }).Allows(VoiceRpcKind.SettingsRequest));
        for (int size = 0; size < encoded.Length; size++)
            Assert.False(traffic.Accept(Route, encoded.AsSpan(0, size), 100, out _, out _));
        Assert.False(traffic.Accept(Route, [.. encoded, 0], 100, out _, out _));
        foreach (int index in new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 12, 16, 20, 24, 28, 29 })
        {
            var modified = original.ToArray();
            modified[index] ^= index == 24 ? (byte)1 : (byte)255;
            Assert.False(traffic.Accept(Route, modified, 100, out _, out _));
        }
        Assert.True(traffic.Accept(Route, encoded, 100, out var kind, out var body));
        Assert.Equal(VoiceRpcKind.SettingsSnapshot, kind);
        Assert.Equal(new byte[] { 1, 2, 3 }, body);
        Assert.Equal(original, encoded);
    }

    [Fact]
    public void HazelReaderMayAlreadyHaveConsumedTheGameHeadersButNeverScansForAMagicSubstring()
    {
        var packet = Encode(VoiceRpcKind.Signal, 9, [7, 8, 9]);
        byte[] bytes = [11, 12, 13, 0xcc, 0xdd, VoiceRpc.StandaloneId, .. packet, 77];
        Assert.True(VoiceRpc.TryGetPacketRange(3, packet.Length + 3, 3, bytes.Length, out int offset, out int size));
        Assert.True(VoiceRpcPacket.TryRead(bytes.AsSpan(offset, size), Route, out var decoded));
        Assert.Equal(9u, decoded.Sequence);
        Assert.True(VoiceRpc.TryGetPacketRange(3, packet.Length + 3, 0, bytes.Length, out offset, out size));
        Assert.False(VoiceRpcPacket.TryRead(bytes.AsSpan(offset, size), Route, out _));
        Assert.False(VoiceRpc.TryGetPacketRange(-1, 99, 0, 200, out _, out _));
        Assert.False(VoiceRpc.TryGetPacketRange(int.MaxValue, 99, 0, 200, out _, out _));
        Assert.False(VoiceRpc.TryGetPacketRange(10, 99, 100, 200, out _, out _));
        Assert.False(VoiceRpc.TryGetPacketRange(10, 99, -1, 200, out _, out _));
        Assert.False(VoiceRpc.TryGetPacketRange(10, 99, 8, 108, out _, out _));
        Assert.False(VoiceRpc.TryGetPacketRange(0, 1201, 177, 1201, out _, out _));
        Assert.False(VoiceRpc.TryGetPacketRange(0, 1025, 0, 1025, out _, out _));
    }

    [Fact]
    public void MaximumRosterOptionsUnicodeRadioAndIncompressibleDescriptionsAllTravelInBoundedPackets()
    {
        var roster = new VoiceRoster();
        roster.Promote(5, false, false);
        for (int i = 0; i < 127; i++) roster.Admit(i, true);
        Assert.True(roster.Confirm(8));
        var options = Enumerable.Range(1, 256).Select(i => new Option(i, true, i * 17)).ToArray();
        var rules = VoiceRoomSettingsSnapshot.Defaults with { GhostsHearLivingDuringTasks = true };
        var snapshot = VoiceRoomSettingsRpc.EncodeSnapshot(roster.Encode(Route.GameId), rules, options);
        string key = new string('\u4e00', 191) + "\0" + new string('\u58f0', 192);
        var state = VoiceRadioState.Managed(key);
        Assert.True(VoiceRadioStateRpc.TryEncodePayload(42, state, VoiceGamePhase.Tasks, out var radio));
        var description = new byte[VoiceProtocol.MaxSdpPayloadBytes];
        new Random(7).NextBytes(description);
        var frame = AmongUsRpcSignaling.Frame(SignalMsgType.Offer, description);
        foreach (var mode in new[] { VoiceNetworkMode.Standalone, VoiceNetworkMode.Registered, VoiceNetworkMode.Reactor })
        {
            var route = Route with { Mode = mode };
            var payload = RoundTrip(route, VoiceRpcKind.SettingsSnapshot, snapshot);
            Assert.True(VoiceRoomSettingsRpc.TryDecodeSnapshotEnvelope(payload, out var seats, out var received, out var values, out _));
            Assert.Equal(rules, received);
            Assert.Equal(options, values);
            Assert.True(VoiceRoster.TryDecode(seats, route.GameId, route.Host, route.Target, true, out var result));
            Assert.True(result.Active(route.Target));
            Assert.Equal(127, result.Installed.Count);
            var announcement = RoundTrip(route, VoiceRpcKind.Radio, radio);
            Assert.True(VoiceRadioStateRpc.TryDecodePayload(announcement, 42, out var decoded, out var phase));
            Assert.Equal(state, decoded);
            Assert.Equal(VoiceGamePhase.Tasks, phase);
            var signal = RoundTrip(route, VoiceRpcKind.Signal, frame);
            Assert.True(AmongUsRpcSignaling.TryParse(signal, out var type, out var expanded));
            Assert.Equal(SignalMsgType.Offer, type);
            Assert.Equal(description, expanded);
        }
    }

    [Fact]
    public void RegisteredGuestConfirmsTheCurrentSeatOverTargetedSettingsPacketsBeforeUsingHostRules()
    {
        var route = Route with { Mode = VoiceNetworkMode.Registered };
        Assert.False((route with { Mode = VoiceNetworkMode.AwaitingHost }).Allows(VoiceRpcKind.SettingsSnapshot));
        var host = new VoiceRoster();
        host.Promote(route.Host, true, false);
        host.Admit(route.Target, true);
        var settings = VoiceRoomSettingsSnapshot.Defaults with { MaxChatDistance = 9.5f };
        var options = Enumerable.Range(0, 256).Select(i => new Option(i, true, i)).ToArray();
        var invite = RoundTrip(route, VoiceRpcKind.SettingsSnapshot,
            VoiceRoomSettingsRpc.EncodeSnapshot(host.Encode(route.GameId), settings, options));
        Assert.True(VoiceOfficialGuest.TryReadHeader(invite, VoiceNetworkMode.AwaitingHost, out var id, out var body));
        Assert.True(VoiceRoomSettingsRpc.TryDecodeSnapshotEnvelope(body, out var seats, out _, out _, out _));
        Assert.True(VoiceRoster.TryDecode(seats, route.GameId, route.Host, route.Target, true, out var roster));
        VoiceOfficialGuest? pending = null;
        Assert.False(VoiceOfficialGuest.Accept(ref pending, roster, route.Target, id, 0));
        var join = Assert.IsType<VoiceOfficialGuest>(pending);
        var request = VoiceRoomSettingsRpc.EncodeRequestPayload(route.GameId, join.HostId, join.RequestId);
        var reverse = route with { Sender = route.Target, Target = route.Host };
        var packet = Encode(VoiceRpcKind.SettingsRequest, 1, request, route: reverse);
        var rx = new VoiceRpcTraffic();
        Assert.False(rx.Accept(reverse with { Host = 11 }, packet, 1, out _, out _));
        Assert.True(rx.Accept(reverse, packet, 1, out _, out var received));
        join.RecordAttempt(1, true);
        Assert.False(VoiceOfficialGuest.TryReadHeader(received, VoiceNetworkMode.Standalone, out _, out _));
        Assert.False(VoiceOfficialGuest.TryReadHeader(received, VoiceNetworkMode.Reactor, out _, out _));
        Assert.True(VoiceOfficialGuest.TryReadHeader(received, route.Mode, out var requestId, out var requestBody));
        Assert.NotEqual(Guid.Empty, requestId);
        Assert.True(VoiceRoomSettingsRpc.MatchesRequest(requestBody, route.GameId, route.Host));
        Assert.False(VoiceRoomSettingsRpc.MatchesRequest(requestBody, route.GameId + 1, route.Host));
        Assert.False(VoiceRoomSettingsRpc.MatchesRequest(requestBody, route.GameId, 11));
        Assert.True(host.Confirm(reverse.Sender));
        var reply = RoundTrip(route, VoiceRpcKind.SettingsSnapshot,
            VoiceRoomSettingsRpc.EncodeSnapshot(host.Encode(route.GameId), settings, options, requestId), requestId);
        Assert.True(VoiceOfficialGuest.TryReadHeader(reply, VoiceNetworkMode.AwaitingHost, out var echo, out var result));
        Assert.True(VoiceRoomSettingsRpc.TryDecodeSnapshotEnvelope(result, out var confirmed, out var rules, out var values, out _));
        Assert.True(VoiceRoster.TryDecode(confirmed, route.GameId, route.Host, route.Target, true, out var active));
        Assert.True(VoiceOfficialGuest.Accept(ref pending, active, route.Target, echo, 2));
        Assert.Equal(settings, rules);
        Assert.Equal(options, values);
        Assert.Null(pending);
    }

    [Fact]
    public void LateConfirmationRetryCannotSuppressAnEarlierBroadcastOfNewRules()
    {
        var route = Route with { Mode = VoiceNetworkMode.Registered };
        var host = new VoiceRoster();
        host.Promote(route.Host, true, false);
        host.Admit(route.Target, true);
        VoiceOfficialGuest? pending = null;
        Assert.False(VoiceOfficialGuest.Accept(ref pending, host, route.Target, Guid.Empty, 0));
        var join = Assert.IsType<VoiceOfficialGuest>(pending);
        join.RecordAttempt(1, true);
        join.RecordAttempt(2001, true);
        Assert.True(host.Confirm(route.Target));
        var rx = new VoiceRpcTraffic();
        var seats = host.Encode(route.GameId);
        var rules = VoiceRoomSettingsSnapshot.Defaults;
        var confirmation = VoiceRoomSettingsRpc.EncodeSnapshot(seats, rules, [], join.RequestId);
        Assert.True(rx.Accept(route, Encode(VoiceRpcKind.SettingsSnapshot, 1, confirmation, route: route),
            2002, out _, out var reply, join.RequestId));
        Assert.True(VoiceOfficialGuest.TryReadHeader(reply, VoiceNetworkMode.AwaitingHost, out var id, out _));
        Assert.True(VoiceOfficialGuest.Accept(ref pending, host, route.Target, id, 2002));
        Assert.Null(pending);

        var changed = rules with { MaxChatDistance = 9.5f };
        var options = Enumerable.Range(0, 180).Select(i => new Option(i, true, i)).ToArray();
        var broadcast = VoiceRoomSettingsRpc.EncodeSnapshot(seats, changed, options);
        var repeat = VoiceRoomSettingsRpc.EncodeSnapshot(seats, changed, options, join.RequestId);
        var count = VoiceRpcPacket.FragmentCount(broadcast.Length);
        Assert.True(count > 1);
        Assert.Equal(count, VoiceRpcPacket.FragmentCount(repeat.Length));
        for (int index = count - 1; index > 0; index--)
            Assert.False(rx.Accept(route, Encode(VoiceRpcKind.SettingsSnapshot, 2, broadcast, index, route),
                2003, out _, out _));
        for (int index = count - 1; index >= 0; index--)
            Assert.False(rx.Accept(route, Encode(VoiceRpcKind.SettingsSnapshot, 3, repeat, index, route),
                2004, out _, out _));
        Assert.True(rx.Accept(route, Encode(VoiceRpcKind.SettingsSnapshot, 2, broadcast, 0, route),
            2005, out _, out var body));
        Assert.True(VoiceRoomSettingsRpc.TryDecodeSnapshotEnvelope(body, out _, out var applied, out var values, out _));
        Assert.Equal(changed, applied);
        Assert.Equal(options, values);
    }

    [Fact]
    public void WrongVersionOptionalLobbyAndMalformedConfirmationCannotStartOfficialVoice()
    {
        var host = new VoiceRoster();
        host.Promote(5, false, false);
        host.Admit(8, true);
        Assert.True(host.SetRequired(false, false, 0));
        var payload = VoiceRoomSettingsRpc.EncodeSnapshot(host.Encode(11), VoiceRoomSettingsSnapshot.Defaults, [], Guid.NewGuid());
        Assert.True(VoiceOfficialGuest.TryReadHeader(payload, VoiceNetworkMode.AwaitingHost, out _, out var body));
        Assert.True(VoiceRoomSettingsRpc.TryDecodeSnapshotEnvelope(body, out var seats, out _, out _, out _));
        Assert.False(VoiceRoster.TryDecode(seats, 11, 5, 8, true, out _));
        payload[VoiceOfficialGuest.HeaderBytes + 3] ^= 1;
        Assert.False(VoiceRoomSettingsRpc.TryDecodeSnapshotEnvelope(body, out _, out _, out _, out _));
        for (int length = 0; length <= VoiceOfficialGuest.HeaderBytes; length++)
            Assert.False(VoiceOfficialGuest.TryReadHeader(payload.AsSpan(0, length), VoiceNetworkMode.AwaitingHost,
                             out _, out var shortened) &&
                         VoiceRoomSettingsRpc.TryDecodeSnapshotEnvelope(shortened, out _, out _, out _, out _));
        payload.AsSpan(4, 16).Clear();
        Assert.False(VoiceOfficialGuest.TryReadHeader(payload, VoiceNetworkMode.AwaitingHost, out _, out _));
    }

    [Fact]
    public void ConflictingOrExpiredFragmentsCannotBeRevivedAndNeverStealAValidRetry()
    {
        var rx = new VoiceRpcTraffic();
        var bytes = new byte[1200];
        var first = Encode(VoiceRpcKind.Signal, 5, bytes);
        var last = Encode(VoiceRpcKind.Signal, 5, bytes, 1);
        Assert.False(rx.Accept(Route, first, 0, out _, out _));
        first[^1] ^= 1;
        Assert.False(rx.Accept(Route, first, 1, out _, out _));
        Assert.False(rx.Accept(Route, last, 2, out _, out _));
        Assert.False(rx.Accept(Route, first, 3, out _, out _));
        Assert.False(rx.Accept(Route, Encode(VoiceRpcKind.Signal, 6, bytes), 4, out _, out _));
        Assert.False(rx.Accept(Route, Encode(VoiceRpcKind.Radio, 6, bytes, 1), 5, out _, out _));
        Assert.False(rx.Accept(Route, Encode(VoiceRpcKind.Signal, 6, bytes, 1), 6, out _, out _));
        var start = Encode(VoiceRpcKind.Signal, 7, bytes);
        var finish = Encode(VoiceRpcKind.Signal, 7, bytes, 1);
        Assert.False(rx.Accept(Route, start, 100, out _, out _));
        long deadline = 100 + VoiceRpcTraffic.AssemblyLifetimeMs;
        Assert.False(rx.Accept(Route, finish, deadline, out _, out _));
        Assert.False(rx.Accept(Route, start, deadline + 1, out _, out _));
        Assert.False(rx.Accept(Route, Encode(VoiceRpcKind.Signal, 8, bytes), deadline, out _, out _));
        Assert.True(rx.Accept(Route, Encode(VoiceRpcKind.Signal, 8, bytes, 1), deadline + 1, out _, out var body));
        Assert.Equal(bytes, body);
    }

    [Fact]
    public void ReorderedControlNeverReactivatesReleasedRadioOrReplacesNewerRules()
    {
        foreach (var kind in new[] { VoiceRpcKind.Radio, VoiceRpcKind.SettingsSnapshot })
        {
            var traffic = new VoiceRpcTraffic();
            var outdated = new byte[1111];
            Assert.False(traffic.Accept(Route, Encode(kind, 10, outdated), 1, out _, out _));
            Assert.True(traffic.Accept(Route, Encode(kind, 11, [1, 0, 0, 0]), 2, out _, out _));
            Assert.False(traffic.Accept(Route, Encode(kind, 10, outdated, 1), 3, out _, out _));
            Assert.False(traffic.Accept(Route, Encode(kind, 11, [1, 1, 1, 1]), 4, out _, out _));
            Assert.True(traffic.Accept(Route, Encode(VoiceRpcKind.Signal, 9, [3]), 5, out _, out _));
            Assert.False(traffic.Accept(Route, Encode(VoiceRpcKind.Signal, 9, [3]), 6, out _, out _));
            Assert.True(traffic.Accept(Route, Encode(kind, 86, [7]), 2000, out _, out _));
            Assert.False(traffic.Accept(Route, Encode(VoiceRpcKind.Signal, 20, [3]), 2000, out _, out _));
            traffic.Forget(Route.Sender);
            Assert.True(traffic.Accept(Route, Encode(kind, 1, [7]), 2001, out _, out _));
        }
    }

    [Fact]
    public void LateHelloOrByeCannotDisplaceANewerSessionOrBlockReorderedNegotiation()
    {
        var rx = new VoiceRpcTraffic();
        byte[] Signal(uint sequence, SignalMsgType type, byte[] body) =>
            Encode(VoiceRpcKind.Signal, sequence, AmongUsRpcSignaling.Frame(type, body));
        var first = SignalPayload.Hello(9, 9, 100);
        var next = SignalPayload.Hello(9, 9, 200);
        var bye = SignalPayload.Control(100, 0);
        Assert.True(rx.AcceptSignal(Route, Signal(uint.MaxValue - 4, SignalMsgType.Hello, first), 0, out _, out _));
        Assert.True(rx.AcceptSignal(Route, Signal(uint.MaxValue - 2, SignalMsgType.Bye, bye), 1, out _, out _));
        Assert.False(rx.AcceptSignal(Route, Signal(uint.MaxValue - 3, SignalMsgType.Hello, first), 2, out _, out _));
        Assert.True(rx.AcceptSignal(Route, Signal(1, SignalMsgType.Hello, next), 3, out var type, out var payload));
        Assert.Equal(SignalMsgType.Hello, type);
        Assert.Equal(next, payload);
        Assert.False(rx.AcceptSignal(Route, Signal(uint.MaxValue, SignalMsgType.Bye, bye), 4, out _, out _));
        Assert.False(rx.AcceptSignal(Route, Signal(uint.MaxValue - 1, SignalMsgType.Hello, first), 5, out _, out _));
        var mode = SignalPayload.IceMode(200, 1, false);
        Assert.True(rx.AcceptSignal(Route, Signal(4, SignalMsgType.Hello, next), 6, out _, out _));
        Assert.True(rx.AcceptSignal(Route, Signal(3, SignalMsgType.IceMode, mode), 7, out _, out var received));
        Assert.Equal(mode, received);
        Assert.False(rx.AcceptSignal(Route, Signal(700, SignalMsgType.Bye, new byte[16]), 8, out _, out _));
        Assert.False(rx.AcceptSignal(Route, Signal(600, SignalMsgType.Hello, new byte[16]), 9, out _, out _));
        Assert.True(rx.AcceptSignal(Route, Signal(5, SignalMsgType.Bye, SignalPayload.Control(200, 1)), 10, out _, out _));
        rx.Forget(Route.Sender);
        Assert.True(rx.AcceptSignal(Route, Signal(1, SignalMsgType.Hello, first), 11, out _, out _));
    }

    [Fact]
    public void SettingsAndRadioRetainCapacityDuringIceBurstsAndPerPeerOrGlobalFloods()
    {
        var tx = new VoiceRpcTraffic();
        for (int i = 0; i < 16; i++) Assert.True(tx.BeginSend(1, VoiceRpcKind.Signal, 155, 0, out _));
        for (int i = 0; i < 100; i++) tx.BeginSend(1, VoiceRpcKind.Signal, 155, 0, out _);
        Assert.False(tx.BeginSend(1, VoiceRpcKind.Signal, 19, 0, out _));
        Assert.True(tx.BeginSend(2, VoiceRpcKind.Signal, 562, 0, out _));
        for (int i = 2; i <= 9; i++)
            for (int j = 0; j < 48; j++) tx.BeginSend(i, VoiceRpcKind.Signal, 155, 0, out _);
        Assert.False(tx.BeginSend(10, VoiceRpcKind.Signal, 19, 0, out _));
        Assert.True(tx.BeginSend(1, VoiceRpcKind.SettingsSnapshot, 3020, 0, out _));
        Assert.True(tx.BeginSend(1, VoiceRpcKind.Radio, 4, 0, out _));
        Assert.True(tx.BeginSend(1, VoiceRpcKind.Signal, 562, 1000, out _));
        Assert.False(tx.BeginSend(1, VoiceRpcKind.Signal, AmongUsRpcSignaling.MaxFrameBytes + 1, 1000, out _));
        Assert.False(tx.BeginSend(1, VoiceRpcKind.SettingsRequest, 129, 1000, out _));
        Assert.False(tx.BeginSend(1, VoiceRpcKind.SettingsSnapshot, 4097, 1000, out _));
        Assert.False(tx.BeginSend(1, VoiceRpcKind.Radio, 1201, 1000, out _));
        Assert.False(tx.BeginSend(1, VoiceRpcKind.Signal, 0, 1000, out _));
    }

    [Fact]
    public void IncompleteTrafficIsBoundedPerPeerAndAcrossPeersThenReclaimed()
    {
        var rx = new VoiceRpcTraffic();
        var bytes = new byte[16384];
        for (int peer = 10; peer < 26; peer++)
        {
            var route = Route with { Sender = peer };
            Assert.False(rx.Accept(route, Encode(VoiceRpcKind.Signal, 1, bytes, 0, route), 0, out _, out _));
        }
        var small = new byte[1000];
        var first = Encode(VoiceRpcKind.Signal, 1, small);
        var last = Encode(VoiceRpcKind.Signal, 1, small, 1);
        Assert.False(rx.Accept(Route, first, 0, out _, out _));
        rx.Forget(10);
        Assert.False(rx.Accept(Route, last, 1, out _, out _));
        Assert.True(rx.Accept(Route, first, 2, out _, out _));
        for (uint i = 2; i <= 5; i++)
            Assert.False(rx.Accept(Route, Encode(VoiceRpcKind.Signal, i, small), 3, out _, out _));
        Assert.True(rx.Accept(Route, Encode(VoiceRpcKind.Signal, 2, small, 1), 4, out _, out _));
        Assert.False(rx.Accept(Route, Encode(VoiceRpcKind.Signal, 5, small, 1), 5, out _, out _));
        Assert.False(rx.Accept(Route, Encode(VoiceRpcKind.Signal, 6, small), 6000, out _, out _));
        Assert.True(rx.Accept(Route, Encode(VoiceRpcKind.Signal, 6, small, 1), 6001, out _, out _));
    }

    [Fact]
    public void FullSnapshotRetriesReachTheLastSeatWithoutRepeatingSuccessfulSends()
    {
        var room = new VoiceRoster();
        room.Promote(0, true, false);
        for (int id = 1; id <= 126; id++) room.Admit(id, true);
        var tx = new VoiceRpcTraffic();
        var sent = new List<int>();
        long time = 0;
        bool Send(int id, byte[] body)
        {
            if (!tx.BeginSend(id, VoiceRpcKind.SettingsSnapshot, body.Length, time, out _)) return false;
            sent.Add(id);
            return true;
        }
        var payload = new byte[3009];
        Assert.False(room.DeliverSnapshot(payload, false, Send));
        for (time = 250; time <= 4000; time += 250)
            if (room.DeliverSnapshot(payload.ToArray(), false, Send)) break;
        Assert.Equal(Enumerable.Range(1, 126), sent);
        for (int i = 1; i < 126; i++) Assert.True(room.Confirm(i));
        Assert.True(room.HasPending);
        sent.Clear();
        time += 2000;
        Assert.True(room.DeliverSnapshot(room.Encode(-1), true, Send));
        Assert.Equal(new[] { 126 }, sent);
        Assert.True(room.Confirm(126));
        Assert.False(room.HasPending);
    }

    private static byte[] Encode(VoiceRpcKind kind, uint sequence, byte[] body, int index = 0, VoiceRpcRoute? route = null)
        => new VoiceRpcPacket(kind, sequence, body.Length, index).Encode(route ?? Route, body);

    private static byte[] RoundTrip(VoiceRpcRoute route, VoiceRpcKind kind, byte[] body, Guid expectedReply = default)
    {
        var tx = new VoiceRpcTraffic();
        var rx = new VoiceRpcTraffic();
        Assert.True(tx.BeginSend(route.Target, kind, body.Length, 1000, out uint sequence));
        int count = VoiceRpcPacket.FragmentCount(body.Length);
        Assert.InRange(count, 2, 17);
        byte[] result = [];
        for (int i = count - 1; i >= 0; i--)
        {
            var bytes = Encode(kind, sequence, body, i, route);
            Assert.InRange(bytes.Length, VoiceRpcPacket.HeaderBytes + 1, 1024);
            Assert.True(VoiceRpc.FitsEnvelope(bytes.Length, 176));
            bool complete = rx.Accept(route, bytes, 1000, out var received, out result, expectedReply);
            Assert.Equal(i == 0, complete);
            if (!complete) Assert.Empty(result);
            else Assert.Equal(kind, received);
            if (i == count - 1 || i == 0) Assert.False(rx.Accept(route, bytes, 1000, out _, out _, expectedReply));
        }
        Assert.Equal(body, result);
        return result;
    }
}
