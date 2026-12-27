using System;
using System.Collections.Generic;
using System.Linq;
using VoiceChatPlugin.VoiceChat;
using Xunit;

public sealed class PeerSessionManagerTests
{
    private sealed class MockTransport : IVoiceTransport
    {
        public bool RequiresNativeOperationAcknowledgements { get; set; }
        public readonly List<int> Added = new();
        public readonly List<bool> AddedOfferer = new();
        public readonly List<bool> AddedRelayOnly = new();
        public readonly List<int> AddedGenerations = new();
        public readonly List<int> Removed = new();
        public readonly List<(int Id, string Type, string Sdp)> RemoteSdp = new();
        public readonly List<(int Id, string Candidate)> Candidates = new();
        public readonly List<(int Id, bool RelayOnly, bool CreateOffer)> IceRestarts = new();
        public Action<int, bool, bool, int>? PeerAdded;
        public Func<int, bool, bool, int, bool>? TryAddPeer;
        public Func<int, bool>? TryRemovePeer;
        public Func<int, string, string, bool>? TrySetRemoteSdp;
        public Func<int, string, bool>? TryAddIceCandidate;
        public Func<int, bool, bool, bool>? TryRestartIce;

        public bool AddPeer(int clientId, bool isOfferer, int generation)
        {
            Added.Add(clientId);
            AddedOfferer.Add(isOfferer);
            AddedRelayOnly.Add(false);
            AddedGenerations.Add(generation);
            PeerAdded?.Invoke(clientId, isOfferer, false, generation);
            return TryAddPeer?.Invoke(clientId, isOfferer, false, generation) ?? true;
        }
        public bool RemovePeer(int clientId, int generation)
        {
            Removed.Add(clientId);
            return TryRemovePeer?.Invoke(clientId) ?? true;
        }
        public bool SetRemoteSdp(int clientId, int generation, string sdpType, string sdp)
        {
            RemoteSdp.Add((clientId, sdpType, sdp));
            return TrySetRemoteSdp?.Invoke(clientId, sdpType, sdp) ?? true;
        }
        public bool AddIceCandidate(int clientId, int generation, string candidate)
        {
            Candidates.Add((clientId, candidate));
            return TryAddIceCandidate?.Invoke(clientId, candidate) ?? true;
        }
        public bool RestartIce(int clientId, int generation, bool createOffer)
        {
            IceRestarts.Add((clientId, false, createOffer));
            return TryRestartIce?.Invoke(clientId, false, createOffer) ?? true;
        }

        public int LatestGeneration(int clientId)
        {
            for (var i = Added.Count - 1; i >= 0; i--)
                if (Added[i] == clientId)
                    return AddedGenerations[i];
            throw new InvalidOperationException($"peer {clientId} has not been added");
        }
    }

    private sealed class MockSender : ISignalingSender
    {
        public readonly List<(int Target, SignalMsgType Type, byte[] Payload)> Sent = new();
        public Action<int, SignalMsgType, byte[]>? Forward;
        public Func<int, SignalMsgType, byte[], bool>? TrySend;

        public bool Send(int targetClientId, SignalMsgType type, byte[] payload)
        {
            Sent.Add((targetClientId, type, payload));
            if (TrySend != null)
                return TrySend(targetClientId, type, payload);
            Forward?.Invoke(targetClientId, type, payload);
            return true;
        }
    }

    private const long TestRemoteSessionId = 0x1234;
    private static string SdpText(string session)
        => $"v=0\r\no=- 123 1 IN IP4 127.0.0.1\r\ns={session}\r\nt=0 0\r\nm=audio 9 UDP/TLS/RTP/SAVPF 111\r\na=rtpmap:111 opus/48000/2\r\n";
    private static string IceText(string id)
        => $"candidate:1 1 udp 2122260223 192.0.2.1 5000 typ host ufrag {id}";
    private static byte[] CompatHello() => SignalPayload.Hello(PeerSessionManager.ProtocolVersion, PeerSessionManager.MinCompatibleVersion, TestRemoteSessionId);
    private static byte[] ScopedControl(long negotiationId) => SignalPayload.Control(TestRemoteSessionId, negotiationId);
    private static byte[] ScopedSdp(long negotiationId, string sdpType, string sdp)
        => SignalPayload.Sdp(TestRemoteSessionId, negotiationId, sdpType, sdp);
    private static byte[] ScopedCandidate(long negotiationId, string candidate)
        => SignalPayload.Candidate(TestRemoteSessionId, negotiationId, candidate);
    private static byte[] ScopedIceMode(long negotiationId, bool relayOnly)
        => SignalPayload.IceMode(TestRemoteSessionId, negotiationId, relayOnly);
    private static long ScopedHelloSession(MockSender sender, int targetClientId)
    {
        var hello = sender.Sent.Last(message =>
            message.Target == targetClientId
            && message.Type == SignalMsgType.Hello
            && message.Payload.Length == 16);
        Xunit.Assert.True(SignalPayload.TryReadHello(hello.Payload, out _, out _, out var sessionId));
        return sessionId;
    }
    [Fact]
    public void NegotiationPayloadsRoundTripAndRejectTrailingBytes()
    {
        var scopedSdp = SignalPayload.Sdp(17, 42, "offer", SdpText("voice"));
        Xunit.Assert.True(SignalPayload.TryReadScopedSdp(
            scopedSdp,
            out var sdpSession,
            out var scopedSdpId,
            out var scopedKind,
            out var scopedText));
        Xunit.Assert.Equal(17, sdpSession);
        Xunit.Assert.Equal(42, scopedSdpId);
        Xunit.Assert.Equal("offer", scopedKind);
        Xunit.Assert.Equal(SdpText("voice"), scopedText);

        var scopedCandidate = SignalPayload.Candidate(17, 42, IceText("voice"));
        Xunit.Assert.True(SignalPayload.TryReadScopedCandidate(
            scopedCandidate,
            out var candidateSession,
            out var scopedCandidateId,
            out var scopedValue));
        Xunit.Assert.Equal(17, candidateSession);
        Xunit.Assert.Equal(42, scopedCandidateId);
        Xunit.Assert.Equal(IceText("voice"), scopedValue);

        var control = SignalPayload.Control(17, 42);
        Xunit.Assert.True(SignalPayload.TryReadControl(control, out var sessionId, out var controlId));
        Xunit.Assert.Equal(17, sessionId);
        Xunit.Assert.Equal(42, controlId);

        Xunit.Assert.False(SignalPayload.TryReadScopedSdp(scopedSdp[8..], out _, out _, out _, out _));
        Xunit.Assert.False(SignalPayload.TryReadScopedCandidate(scopedCandidate[8..], out _, out _, out _));
        Xunit.Assert.False(SignalPayload.TryReadScopedSdp(scopedSdp.Concat(new byte[] { 0 }).ToArray(), out _, out _, out _, out _));
        Xunit.Assert.False(SignalPayload.TryReadScopedCandidate(scopedCandidate.Take(15).ToArray(), out _, out _, out _));
        Xunit.Assert.False(SignalPayload.TryReadControl(control.Concat(new byte[] { 0 }).ToArray(), out _, out _));
    }

    [Fact]
    public void MalformedScopesAndLegacyControlsCannotChangeAnEstablishedPeer()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var requests = new List<int>();
        var manager = new PeerSessionManager(3, transport, sender, requestRelay: requests.Add);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        var generation = transport.LatestGeneration(7);
        manager.OnLocalSdp(7, generation, "offer", SdpText("voice"), 1100);
        var offer = Assert.Single(sender.Sent, message => message.Type == SignalMsgType.Offer);
        Assert.True(SignalPayload.TryReadScopedSdp(offer.Payload, out _, out var negotiation, out _, out _));
        manager.OnSignal(7, SignalMsgType.Answer, ScopedSdp(negotiation, "answer", SdpText("voice")), 1200);
        manager.OnPeerConnected(7, generation);
        sender.Sent.Clear();

        foreach (var invalid in new[]
                 {
                     CompatHello()[..8], CompatHello()[..15], CompatHello().Append((byte)1).ToArray(),
                     SignalPayload.Hello(9, 0, 100), SignalPayload.Hello(9, -1, 100),
                     SignalPayload.Hello(9, 10, 100), SignalPayload.Hello(-1, 1, 100),
                     SignalPayload.Hello(9, 9, 0), SignalPayload.Hello(9, 9, -1),
                 })
        {
            Assert.False(SignalPayload.TryReadHello(invalid, out _, out _, out _));
            manager.OnSignal(7, SignalMsgType.Hello, invalid, 5000);
        }
        foreach (var control in new[]
                 {
                     Array.Empty<byte>(), ScopedControl(0), ScopedControl(-1),
                     SignalPayload.Control(-1, negotiation), SignalPayload.Control(0, negotiation),
                     ScopedControl(negotiation)[..15], ScopedControl(negotiation).Append((byte)1).ToArray(),
                 })
        {
            manager.OnSignal(7, SignalMsgType.Bye, control, 5000);
            manager.OnSignal(7, SignalMsgType.Restart, control, 5000);
            manager.OnSignal(7, SignalMsgType.IceRestartRequest, control, 5000);
        }
        var invalidMode = ScopedIceMode(negotiation, true);
        invalidMode[^1] = 2;
        manager.OnSignal(7, SignalMsgType.IceMode, invalidMode, 5000);
        manager.OnSignal(7, SignalMsgType.IceMode, new byte[] { 1 }, 5000);
        manager.OnSignal(7, SignalMsgType.IceMode, ScopedIceMode(0, true), 5000);
        Assert.Empty(sender.Sent);
        Assert.Empty(transport.IceRestarts);
        Assert.Empty(transport.Removed);
        Assert.Empty(requests);
        Assert.Equal(PeerState.Established, StateOf(manager, 7));

        manager.OnSignal(7, SignalMsgType.IceMode, ScopedIceMode(negotiation, true), 5000);
        Assert.Equal(new[] { 7 }, requests);
    }

    [Fact]
    public void MalformedDescriptionsCannotConsumeAnOfferOrDisplaceTheCurrentPeer()
    {
        var transport = new MockTransport();
        var manager = new PeerSessionManager(7, transport, new MockSender());
        manager.OnSignal(3, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnSignal(3, SignalMsgType.Offer, ScopedSdp(1, "offer", SdpText("initial")), 1100);
        manager.OnPeerConnected(3, transport.LatestGeneration(3));

        var valid = SdpText("café");
        var invalidUtf8 = ScopedSdp(2, "offer", valid);
        invalidUtf8[Array.IndexOf(invalidUtf8, (byte)0xC3) + 1] = 0xFF;
        var invalidType = ScopedSdp(2, "offer", valid);
        invalidType[18] = 0xFF;
        foreach (var payload in new[]
                 {
                     invalidUtf8, invalidType, ScopedSdp(2, "OFFER", valid), ScopedSdp(2, "pranswer", valid),
                     ScopedSdp(2, "offer", ""), ScopedSdp(2, "offer", " \t"), ScopedSdp(2, "offer", IceText("host")),
                     ScopedSdp(2, "offer", valid.Replace("v=0", "v=00")), ScopedSdp(2, "offer", SdpText("bad\0title")),
                     ScopedSdp(2, "offer", valid.Replace("audio 9", "audio 65536")),
                     ScopedSdp(2, "offer", valid + "a=candidate:invalid\r\n"),
                     ScopedSdp(2, "offer", valid + "broken\r\n"), ScopedSdp(2, "offer", valid)[..^1],
                     ScopedSdp(2, "offer", valid)[8..], ScopedSdp(0, "offer", valid), ScopedSdp(-1, "offer", valid),
                     SignalPayload.Sdp(0, 2, "offer", valid), SignalPayload.Sdp(-1, 2, "offer", valid),
                 })
        {
            Assert.False(SignalPayload.TryReadScopedSdp(payload, out _, out _, out _, out _));
            manager.OnSignal(3, SignalMsgType.Offer, payload, 2000);
        }
        manager.OnSignal(3, SignalMsgType.Offer, ScopedSdp(2, "answer", valid), 2000);
        manager.OnSignal(3, SignalMsgType.IceRestartOffer, ScopedSdp(2, "answer", valid), 2000);
        Assert.Empty(transport.Removed);
        Assert.Empty(transport.IceRestarts);
        Assert.Equal(PeerState.Established, StateOf(manager, 3));

        manager.OnSignal(3, SignalMsgType.Offer, ScopedSdp(2, "offer", valid), 2000);
        Assert.Equal((3, "offer", valid), transport.RemoteSdp.Last());
        Assert.Single(transport.Removed);
    }

    [Fact]
    public void BodyLimitsIncludeScopeLengthsAndUtf8BytesInBothDirections()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        var generation = transport.LatestGeneration(7);
        sender.Sent.Clear();

        var padding = 16 * 1024 - 25 - System.Text.Encoding.UTF8.GetByteCount(SdpText("é"));
        var exact = SdpText("é" + new string('x', padding));
        var tooLarge = SdpText("é" + new string('x', padding + 1));
        var prefix = IceText("host") + " extension ";
        var candidate = prefix.PadRight(2 * 1024 - 18, 'a');
        manager.OnLocalSdp(7, generation, "offer", tooLarge, 1100);
        manager.OnLocalSdp(7, generation, "offer", SdpText("\uD800"), 1100);
        manager.OnLocalSdp(7, generation, "answer", exact, 1100);
        manager.OnLocalSdp(7, generation, "rollback", exact, 1100);
        manager.OnLocalCandidate(7, generation, candidate + "a", 1100);
        Assert.Empty(sender.Sent);
        Assert.False(SignalPayload.TryReadScopedSdp(ScopedSdp(1, "offer", tooLarge), out _, out _, out _, out _));
        Assert.False(SignalPayload.TryReadScopedCandidate(ScopedCandidate(1, candidate + "a"), out _, out _, out _));

        manager.OnLocalSdp(7, generation, "offer", exact, 1200);
        manager.OnLocalCandidate(7, generation, candidate, 1200);
        var offer = Assert.Single(sender.Sent, m => m.Type == SignalMsgType.Offer);
        var ice = Assert.Single(sender.Sent, m => m.Type == SignalMsgType.Candidate);
        Assert.Equal(16 * 1024, offer.Payload.Length);
        Assert.Equal(2 * 1024, ice.Payload.Length);
        Assert.True(SignalPayload.TryReadScopedSdp(offer.Payload, out _, out _, out _, out var decodedSdp));
        Assert.Equal(exact, decodedSdp);
        Assert.True(SignalPayload.TryReadScopedCandidate(ice.Payload, out _, out _, out var decodedIce));
        Assert.Equal(candidate, decodedIce);
    }

    [Fact]
    public void IceRequiresCompleteNativeFieldsOrTheEmptyEndMarker()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(7, transport, sender);
        manager.OnSignal(3, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnSignal(3, SignalMsgType.Offer, ScopedSdp(1, "offer", SdpText("initial")), 1100);
        var generation = transport.LatestGeneration(3);
        manager.OnLocalSdp(3, generation, "answer", SdpText("local"), 1200);
        sender.Sent.Clear();

        foreach (var text in new[]
                 {
                     " ", "candidate:", "candidate:foo", "not-an-ice-candidate", SdpText("invalid"),
                     IceText("host") + "\r\n", IceText("host") + "\0", IceText("host") + " rport 65536",
                     "candidate:1 0 udp 2345 192.0.2.1 5000 typ host", "candidate:1 257 udp 2345 192.0.2.1 5000 typ host",
                     "candidate:1 1 udp 0 192.0.2.1 5000 typ host", "candidate:1 1 udp 2147483648 192.0.2.1 5000 typ host",
                     "candidate:1 1 udp 2345 999.0.2.1 5000 typ host", "candidate:1 1 udp 2345 192.0.2.1 0 typ host",
                     "candidate:1 1 udp 2345 192.0.2.1 65536 typ host", "candidate:1 1 tls 2345 192.0.2.1 5000 typ host",
                     "candidate:1 1 udp 2345 192.0.2.1 5000 typ wrong", "candidate:1 1 udp 2345 192.0.2.1 5000 typ host raddr",
                 })
        {
            manager.OnSignal(3, SignalMsgType.Candidate, ScopedCandidate(1, text), 1300);
            manager.OnLocalCandidate(3, generation, text, 1300);
        }
        var invalidUtf8 = ScopedCandidate(1, IceText("a"));
        invalidUtf8[^1] = 0xFF;
        manager.OnSignal(3, SignalMsgType.Candidate, invalidUtf8, 1300);
        manager.OnSignal(3, SignalMsgType.Candidate, ScopedCandidate(1, IceText("host"))[8..], 1300);
        manager.OnSignal(3, SignalMsgType.Candidate, SignalPayload.Candidate(-1, 1, IceText("host")), 1300);
        Assert.Empty(sender.Sent);
        Assert.Empty(transport.Candidates);

        var valid = new[]
        {
            "293147462 1 udp 2113938175 192.0.2.5 5001 typ host generation 0",
            "candidate:2 1 tcp 2105458943 2001:db8::1 9 typ host tcptype passive",
            "candidate:3 1 UDP 2345 abc-def.local 65535 typ host",
            "4 1 udp 1023 192.0.2.4 1234 typ relay raddr 0.0.0.0 rport 0 generation 0",
            string.Empty,
        };
        foreach (var text in valid)
        {
            manager.OnSignal(3, SignalMsgType.Candidate, ScopedCandidate(1, text), 1500);
            manager.OnLocalCandidate(3, generation, text, 1500);
        }
        manager.Tick(1700);
        manager.Tick(1900);
        Assert.Equal(valid, transport.Candidates.Select(item => item.Candidate));
        Assert.Equal(valid, sender.Sent.Select(message =>
        {
            Assert.True(SignalPayload.TryReadScopedCandidate(message.Payload, out _, out _, out var ice));
            return ice;
        }));
    }

    [Fact]
    public void ManagerSessionNonceIsNonzeroStableAcrossPeersAndRandomPerInstance()
    {
        var discovery = CompatHello();
        var firstSender = new MockSender();
        var firstManager = new PeerSessionManager(3, new MockTransport(), firstSender);

        firstManager.OnSignal(7, SignalMsgType.Hello, discovery, 1000);
        firstManager.OnSignal(9, SignalMsgType.Hello, discovery, 1000);

        var firstSession = ScopedHelloSession(firstSender, 7);
        Xunit.Assert.True(firstSession > 0);
        Xunit.Assert.Equal(firstSession, ScopedHelloSession(firstSender, 9));

        var secondSender = new MockSender();
        var secondManager = new PeerSessionManager(3, new MockTransport(), secondSender);
        secondManager.OnSignal(7, SignalMsgType.Hello, discovery, 1000);

        var secondSession = ScopedHelloSession(secondSender, 7);
        Xunit.Assert.True(secondSession > 0);
        Xunit.Assert.NotEqual(firstSession, secondSession);
    }

    [Theory]
    [InlineData(3, 7, true)]
    [InlineData(7, 3, false)]
    public void LowerClientIdIsTheOfferer(int local, int peer, bool expectOffer)
    {
        var transport = new MockTransport();
        var manager = new PeerSessionManager(local, transport, new MockSender());

        manager.OnSignal(peer, SignalMsgType.Hello, CompatHello());

        Xunit.Assert.True(manager.TryGetPeerState(peer, out var state));
        if (expectOffer)
        {
            Xunit.Assert.Equal(new[] { peer }, transport.Added);
            Xunit.Assert.Equal(PeerState.Offering, state);
        }
        else
        {
            Xunit.Assert.Empty(transport.Added);
            Xunit.Assert.Equal(PeerState.Answering, state);
        }
    }

    [Fact]
    public void DiscoveryUsesScopedHelloAndIgnoresLegacyHello()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);

        manager.OnPlayerJoined(7, 1000);
        var discovery = sender.Sent.Single(message => message.Type == SignalMsgType.Hello);
        Xunit.Assert.Equal(16, discovery.Payload.Length);
        Xunit.Assert.True(SignalPayload.TryReadHello(
            discovery.Payload,
            out var version,
            out _,
            out var discoverySession));
        Xunit.Assert.Equal(PeerSessionManager.ProtocolVersion, version);
        Xunit.Assert.True(discoverySession > 0);

        manager.OnSignal(7, SignalMsgType.Hello, discovery.Payload[..8], 1100);

        Xunit.Assert.Single(sender.Sent);
        Xunit.Assert.Empty(transport.Added);

        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1200);
        Xunit.Assert.Equal(discoverySession, ScopedHelloSession(sender, 7));
        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));
        Xunit.Assert.Single(transport.Added);
    }


    [Theory]
    [InlineData(3, 3)]
    [InlineData(4, 3)]
    [InlineData(5, 5)]
    [InlineData(6, 6)]
    [InlineData(6, 7)]
    [InlineData(7, 7)]
    [InlineData(99, 99)]
    public void IncompatibleHelloDoesNotPair(int protocol, int minimum)
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);

        manager.OnSignal(7, SignalMsgType.Hello, SignalPayload.Hello(protocol, minimum, TestRemoteSessionId));

        Xunit.Assert.Empty(transport.Added);
        Xunit.Assert.Empty(sender.Sent);
        Xunit.Assert.False(manager.TryGetPeerState(7, out _));
    }

    [Theory]
    [InlineData(6, 6)]
    [InlineData(7, 7)]
    [InlineData(99, 99)]
    public void IncompatibleRosterPeerStopsHelloRetriesUntilCompatibleHelloArrives(int protocol, int minimum)
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);

        manager.OnPlayerJoined(7, 1000);
        manager.OnSignal(7, SignalMsgType.Hello, SignalPayload.Hello(protocol, minimum, TestRemoteSessionId), 1100);
        manager.Tick(100_000);

        Xunit.Assert.Equal(1, HelloCount(sender));
        Xunit.Assert.Empty(transport.Added);
        Xunit.Assert.True(manager.IsPeerIncompatible(7));
        manager.OnSignal(7, SignalMsgType.Hello, SignalPayload.Hello(6, 6, TestRemoteSessionId), 100_050);
        Xunit.Assert.Equal(1, HelloCount(sender));
        Xunit.Assert.Empty(transport.Added);
        Xunit.Assert.True(manager.IsPeerIncompatible(7));

        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 100_100);

        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));
        Xunit.Assert.Equal(new[] { 7 }, transport.Added);
        Xunit.Assert.False(manager.IsPeerIncompatible(7));
    }

    [Fact]
    public void SessionPayloadsBeforeCompatibleHelloAreIgnored()
    {
        var transport = new MockTransport();
        var manager = new PeerSessionManager(7, transport, new MockSender(), relayAvailable: () => true);

        manager.OnSignal(3, SignalMsgType.Offer, ScopedSdp(1, "offer", SdpText("untrusted")));
        manager.OnSignal(3, SignalMsgType.Candidate, ScopedCandidate(1, IceText("candidate")));
        manager.OnSignal(3, SignalMsgType.IceMode, ScopedIceMode(1, true));

        Xunit.Assert.Empty(transport.Added);
        Xunit.Assert.Empty(transport.RemoteSdp);
        Xunit.Assert.Empty(transport.Candidates);
        Xunit.Assert.False(manager.TryGetPeerState(3, out _));
    }

    [Fact]
    public void SdpMessageTypeMustMatchItsSignalKind()
    {
        var answererTransport = new MockTransport();
        var answerer = new PeerSessionManager(7, answererTransport, new MockSender());
        answerer.OnSignal(3, SignalMsgType.Hello, CompatHello());
        answerer.OnSignal(3, SignalMsgType.Offer, ScopedSdp(1, "answer", SdpText("wrong-kind")));
        Xunit.Assert.Empty(answererTransport.RemoteSdp);

        var offererTransport = new MockTransport();
        var offerer = new PeerSessionManager(3, offererTransport, new MockSender());
        offerer.OnSignal(7, SignalMsgType.Hello, CompatHello());
        offerer.OnSignal(7, SignalMsgType.Answer, ScopedSdp(1, "offer", SdpText("wrong-kind")));
        Xunit.Assert.Empty(offererTransport.RemoteSdp);
    }

    [Fact]
    public void FullHappyPathCrossFedBetweenTwoManagers()
    {
        const int idA = 3;
        const int idB = 7;

        var transportA = new MockTransport();
        var transportB = new MockTransport();
        var senderA = new MockSender();
        var senderB = new MockSender();

        var managerA = new PeerSessionManager(idA, transportA, senderA);
        var managerB = new PeerSessionManager(idB, transportB, senderB);

        senderA.Forward = (_, type, payload) => managerB.OnSignal(idA, type, payload);
        senderB.Forward = (_, type, payload) => managerA.OnSignal(idB, type, payload);

        managerA.OnPlayerJoined(idB);
        managerB.OnPlayerJoined(idA);

        Xunit.Assert.Equal(new[] { idB }, transportA.Added);
        Xunit.Assert.Equal(new[] { true }, transportA.AddedOfferer);
        Xunit.Assert.Empty(transportB.Added);

        managerA.OnLocalSdp(idB, transportA.AddedGenerations.Last(), "offer", SdpText("SDP_OFFER"));
        Xunit.Assert.Equal(new[] { idA }, transportB.Added);
        Xunit.Assert.Equal(new[] { false }, transportB.AddedOfferer);
        Xunit.Assert.Equal(new[] { (idA, "offer", SdpText("SDP_OFFER")) }, transportB.RemoteSdp);

        managerB.OnLocalSdp(idA, transportB.AddedGenerations.Last(), "answer", SdpText("SDP_ANSWER"));
        Xunit.Assert.Equal(new[] { (idB, "answer", SdpText("SDP_ANSWER")) }, transportA.RemoteSdp);

        managerA.OnLocalCandidate(idB, transportA.AddedGenerations.Last(), IceText("cand_from_a"));
        managerB.OnLocalCandidate(idA, transportB.AddedGenerations.Last(), IceText("cand_from_b"));

        Xunit.Assert.Equal(new[] { (idA, IceText("cand_from_a")) }, transportB.Candidates);
        Xunit.Assert.Equal(new[] { (idB, IceText("cand_from_b")) }, transportA.Candidates);

        Xunit.Assert.True(managerA.TryGetPeerState(idB, out var stateA));
        Xunit.Assert.True(managerB.TryGetPeerState(idA, out var stateB));
        Xunit.Assert.Equal(PeerState.Connected, stateA);
        Xunit.Assert.Equal(PeerState.Connected, stateB);
    }

    [Fact]
    public void LostInitialHelloRecoversFromReciprocalHelloWithoutWaitingForTick()
    {
        const int idA = 3;
        const int idB = 7;
        var transportA = new MockTransport();
        var transportB = new MockTransport();
        var senderA = new MockSender();
        var senderB = new MockSender();
        var managerA = new PeerSessionManager(idA, transportA, senderA);
        var managerB = new PeerSessionManager(idB, transportB, senderB);
        var droppedFirstHello = false;

        senderA.TrySend = (_, type, payload) =>
        {
            if (type == SignalMsgType.Hello && !droppedFirstHello)
            {
                droppedFirstHello = true;
                return true; // The RPC writer succeeded, but this packet never reached B.
            }

            managerB.OnSignal(idA, type, payload, 1000);
            return true;
        };
        senderB.TrySend = (_, type, payload) =>
        {
            managerA.OnSignal(idB, type, payload, 1000);
            return true;
        };

        managerA.OnPlayerJoined(idB, 1000);
        Xunit.Assert.Equal(PeerState.Greeted, StateOf(managerA, idB));
        Xunit.Assert.Empty(transportA.Added);

        managerB.OnPlayerJoined(idA, 1000);

        Xunit.Assert.True(droppedFirstHello);
        Xunit.Assert.Equal(PeerState.Offering, StateOf(managerA, idB));
        Xunit.Assert.Equal(PeerState.Answering, StateOf(managerB, idA));
        Xunit.Assert.Equal(new[] { idB }, transportA.Added);
        Xunit.Assert.Empty(transportB.Added);
        Xunit.Assert.Equal(2, HelloCount(senderA));
        Xunit.Assert.Equal(2, HelloCount(senderB));
    }

    [Fact]
    public void FirstRemoteHelloIsAcknowledgedBeforeSynchronousOffer()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);
        transport.PeerAdded = (clientId, isOfferer, _, generation) =>
        {
            if (isOfferer)
                manager.OnLocalSdp(clientId, generation, "offer", SdpText("SYNCHRONOUS_OFFER"));
        };

        manager.OnPlayerJoined(7, 1000);
        sender.Sent.Clear();

        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);

        Xunit.Assert.Equal(
            new[] { SignalMsgType.Hello, SignalMsgType.Offer },
            sender.Sent.Select(message => message.Type).ToArray());
    }

    [Fact]
    public void FailedReciprocalHelloSendRetriesQuicklyBeforeStartingOffer()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);

        manager.OnPlayerJoined(7, 900);
        var acknowledgementAttempts = 0;
        sender.TrySend = (_, type, _) => type != SignalMsgType.Hello || ++acknowledgementAttempts > 1;

        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);

        Xunit.Assert.Equal(PeerState.Greeted, StateOf(manager, 7));
        Xunit.Assert.Empty(transport.Added);
        manager.Tick(1499);
        Xunit.Assert.Empty(transport.Added);

        manager.Tick(1500);

        Xunit.Assert.Equal(2, acknowledgementAttempts);
        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));
        Xunit.Assert.Equal(new[] { 7 }, transport.Added);
    }

    [Fact]
    public void FailedInitialHelloSendRetriesAfterShortWriterBackoff()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);
        var helloAttempts = 0;
        sender.TrySend = (_, type, _) => type != SignalMsgType.Hello || ++helloAttempts > 1;

        manager.OnPlayerJoined(7, 1000);

        Xunit.Assert.Equal(1, helloAttempts);
        Xunit.Assert.Equal(PeerState.Greeted, StateOf(manager, 7));
        manager.Tick(1499);
        Xunit.Assert.Equal(1, helloAttempts);

        manager.Tick(1500);

        Xunit.Assert.Equal(2, helloAttempts);
        Xunit.Assert.Equal(2, HelloCount(sender));
        Xunit.Assert.Equal(PeerState.Greeted, StateOf(manager, 7));
    }

    [Fact]
    public void FailedDiscoveryResendRetriesQuicklyWithoutCountingAnotherUnansweredHello()
    {
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, new MockTransport(), sender);
        manager.OnPlayerJoined(7, 1000);
        manager.Tick(4000);
        manager.Tick(7000);
        manager.Tick(10000);
        sender.TrySend = (_, _, _) => false;
        manager.Tick(16000);
        Assert.Equal(5, HelloCount(sender));

        sender.TrySend = null;
        manager.Tick(16499);
        Assert.Equal(5, HelloCount(sender));
        manager.Tick(16500);
        Assert.Equal(6, HelloCount(sender));
        manager.Tick(28499);
        Assert.Equal(6, HelloCount(sender));
        manager.Tick(28500);
        Assert.Equal(7, HelloCount(sender));
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 28600);
        Assert.Equal(PeerState.Offering, StateOf(manager, 7));
    }

    [Fact]
    public void FailedNativeAddIsRetriedWithoutAdvancingTheGeneration()
    {
        var permitAdd = false;
        var transport = new MockTransport
        {
            TryAddPeer = (_, _, _, _) => permitAdd
        };
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);

        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        var generation = transport.AddedGenerations.Single();
        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));

        manager.Tick(1499);
        Xunit.Assert.Single(transport.Added);

        permitAdd = true;
        manager.Tick(1500);

        Xunit.Assert.Equal(new[] { 7, 7 }, transport.Added);
        Xunit.Assert.All(transport.AddedGenerations, value => Xunit.Assert.Equal(generation, value));
        manager.OnLocalSdp(7, generation, "offer", SdpText("RETRIED_ADD_OFFER"), 1600);
        Xunit.Assert.Contains(sender.Sent, message => message.Type == SignalMsgType.Offer);
    }

    [Fact]
    public void FailedNativeSdpAndCandidateWritesRetryInProtocolOrder()
    {
        var permitSdp = false;
        var permitCandidate = false;
        var transport = new MockTransport
        {
            TrySetRemoteSdp = (_, _, _) => permitSdp,
            TryAddIceCandidate = (_, _) => permitCandidate
        };
        var manager = new PeerSessionManager(7, transport, new MockSender());

        manager.OnSignal(3, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnSignal(3, SignalMsgType.Offer, ScopedSdp(42, "offer", SdpText("REMOTE_OFFER")), 1000);
        manager.OnSignal(3, SignalMsgType.Candidate, ScopedCandidate(42, IceText("REMOTE_CANDIDATE")), 1100);

        Xunit.Assert.Single(transport.RemoteSdp);
        Xunit.Assert.Empty(transport.Candidates);
        manager.Tick(1499);
        Xunit.Assert.Single(transport.RemoteSdp);

        permitSdp = true;
        manager.Tick(1500);

        Xunit.Assert.Equal(2, transport.RemoteSdp.Count);
        Xunit.Assert.Single(transport.Candidates);
        Xunit.Assert.Equal(0, manager.GetDiagnosticsSnapshot().RemoteCandidatesForwarded);

        permitCandidate = true;
        manager.Tick(2000);

        Xunit.Assert.Equal(2, transport.Candidates.Count);
        Xunit.Assert.Equal(1, manager.GetDiagnosticsSnapshot().RemoteCandidatesForwarded);
    }

    [Fact]
    public void FailedOfferAndCandidatesRetryWithSdpFirstAndBoundedCandidateOrder()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        var generation = transport.LatestGeneration(7);
        var permitSessionTraffic = false;
        sender.TrySend = (_, type, _) =>
            type == SignalMsgType.Hello || type == SignalMsgType.Bye || permitSessionTraffic;

        manager.OnLocalSdp(7, generation, "offer", SdpText("RETRY_OFFER"), nowMs: 1000);
        for (var index = 0; index < 70; index++)
            manager.OnLocalCandidate(7, generation, IceText($"CANDIDATE_{index:D2}"), nowMs: 1000);

        permitSessionTraffic = true;
        sender.Sent.Clear();
        manager.Tick(1499);
        Xunit.Assert.Empty(sender.Sent);

        manager.Tick(1500);

        var retried = sender.Sent
            .Where(message => message.Type is SignalMsgType.Offer or SignalMsgType.Candidate)
            .ToArray();
        Xunit.Assert.NotEmpty(retried);
        Xunit.Assert.Equal(SignalMsgType.Offer, retried[0].Type);
        Xunit.Assert.True(SignalPayload.TryReadScopedSdp(retried[0].Payload, out _, out _,
        out var retriedSdpType,
        out var retriedSdp));
        Xunit.Assert.Equal("offer", retriedSdpType);
        Xunit.Assert.Equal(SdpText("RETRY_OFFER"), retriedSdp);

        var retriedCandidates = retried
            .Where(message => message.Type == SignalMsgType.Candidate)
            .Select(message =>
            {
                Xunit.Assert.True(SignalPayload.TryReadScopedCandidate(message.Payload, out _, out _, out var candidate));
                return candidate;
            })
            .ToArray();
        Xunit.Assert.NotEmpty(retriedCandidates);
        Xunit.Assert.InRange(retriedCandidates.Length, 1, 64);
        Xunit.Assert.Equal(
            retriedCandidates.OrderBy(candidate => candidate, StringComparer.Ordinal).ToArray(),
            retriedCandidates);
        Xunit.Assert.Equal(retriedCandidates.Length, retriedCandidates.Distinct().Count());
    }

    [Fact]
    public void CandidateAfterFailedCandidateWaitsAndRetriesInOriginalOrder()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        var generation = transport.LatestGeneration(7);
        manager.OnLocalSdp(7, generation, "offer", SdpText("SENT_OFFER"), nowMs: 1000);
        var candidateAttempts = 0;
        sender.TrySend = (_, type, _) => type != SignalMsgType.Candidate || ++candidateAttempts > 1;

        manager.OnLocalCandidate(7, generation, IceText("FIRST"), nowMs: 1100);
        manager.OnLocalCandidate(7, generation, IceText("SECOND"), nowMs: 1100);

        // FIRST reached the sender and failed. SECOND would succeed if attempted directly, but it
        // must wait behind FIRST so trickle ICE preserves the native callback order.
        Xunit.Assert.Equal(1, candidateAttempts);
        Xunit.Assert.Single(sender.Sent, message => message.Type == SignalMsgType.Candidate);
        sender.Sent.Clear();

        manager.Tick(1599);
        Xunit.Assert.Empty(sender.Sent);
        manager.Tick(1600);

        var candidates = sender.Sent
            .Where(message => message.Type == SignalMsgType.Candidate)
            .Select(message =>
            {
                Xunit.Assert.True(SignalPayload.TryReadScopedCandidate(message.Payload, out _, out _, out var candidate));
                return candidate;
            })
            .ToArray();
        Xunit.Assert.Equal(new[] { IceText("FIRST"), IceText("SECOND") }, candidates);
        Xunit.Assert.Equal(3, candidateAttempts);
    }

    [Fact]
    public void FailedAnswerStaysAnsweringUntilTickSuccessfullyRetriesIt()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(7, transport, sender);
        const long negotiationId = 9001;
        manager.OnSignal(3, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnSignal(3, SignalMsgType.Offer, ScopedSdp(negotiationId, "offer", SdpText("REMOTE_OFFER")), 2000);
        var generation = transport.LatestGeneration(3);
        var answerAttempts = 0;
        sender.TrySend = (_, type, _) => type != SignalMsgType.Answer || ++answerAttempts > 1;

        manager.OnLocalSdp(3, generation, "answer", SdpText("RETRY_ANSWER"), nowMs: 2000);

        Xunit.Assert.Equal(1, answerAttempts);
        Xunit.Assert.Equal(PeerState.Answering, StateOf(manager, 3));
        manager.Tick(2499);
        Xunit.Assert.Equal(1, answerAttempts);
        Xunit.Assert.Equal(PeerState.Answering, StateOf(manager, 3));

        manager.Tick(2500);

        Xunit.Assert.Equal(2, answerAttempts);
        Xunit.Assert.Equal(PeerState.Connected, StateOf(manager, 3));
        var answer = sender.Sent.Last(message => message.Type == SignalMsgType.Answer);
        Xunit.Assert.True(SignalPayload.TryReadScopedSdp(answer.Payload, out _, out var retriedNegotiationId,
        out var sdpType,
        out var sdp));
        Xunit.Assert.Equal(negotiationId, retriedNegotiationId);
        Xunit.Assert.Equal("answer", sdpType);
        Xunit.Assert.Equal(SdpText("RETRY_ANSWER"), sdp);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void FirstAnswerOwnsTheNativeWriteUntilItCompletes(bool acknowledge, bool failFirst)
    {
        var permit = !failFirst;
        var transport = new MockTransport
        {
            RequiresNativeOperationAcknowledgements = acknowledge,
            TrySetRemoteSdp = (_, _, _) => permit
        };
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        var generation = transport.LatestGeneration(7);
        if (acknowledge) manager.OnNativeOperationApplied(7, generation, "native-peer-added", 1100);
        manager.OnLocalSdp(7, generation, "offer", SdpText("local"), 1200);
        var offer = Assert.Single(sender.Sent, message => message.Type == SignalMsgType.Offer);
        Assert.True(SignalPayload.TryReadScopedSdp(offer.Payload, out _, out var id, out _, out _));
        var first = ScopedSdp(id, "answer", SdpText("first"));
        var conflict = ScopedSdp(id, "answer", SdpText("second"));
        manager.OnSignal(7, SignalMsgType.Answer, first, 1300);
        manager.OnSignal(7, SignalMsgType.Answer, first, 1400);
        manager.OnSignal(7, SignalMsgType.Answer, conflict, 1500);
        manager.OnSignal(7, SignalMsgType.Candidate, ScopedCandidate(id, IceText("peer")), 1500);
        manager.OnLocalSdp(7, generation, "offer", SdpText("duplicate"), 1500);
        manager.Tick(1799);
        Assert.Single(transport.RemoteSdp);
        Assert.Empty(transport.Candidates);
        Assert.Equal(PeerState.Offering, StateOf(manager, 7));

        permit = true;
        manager.Tick(1800);
        if (acknowledge)
        {
            manager.OnSignal(7, SignalMsgType.Answer, conflict, 1801);
            Assert.Empty(transport.Candidates);
            manager.OnNativeOperationApplied(7, generation, "native-remote-sdp-applied", 1900);
        }
        manager.OnSignal(7, SignalMsgType.Answer, conflict, 2000);
        Assert.Equal(failFirst ? 2 : 1, transport.RemoteSdp.Count);
        Assert.All(transport.RemoteSdp, description => Assert.Equal((7, "answer", SdpText("first")), description));
        Assert.Equal(new[] { (7, IceText("peer")) }, transport.Candidates);
        Assert.Equal(PeerState.Connected, StateOf(manager, 7));
    }

    [Fact]
    public void RemoteChurnIsBoundedWithoutBlockingRequestedRestartsOrManualRefresh()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(7, transport, sender);
        manager.OnSignal(3, SignalMsgType.Hello, CompatHello(), 1000);
        void Offer(long id, long nowMs)
            => manager.OnSignal(3, SignalMsgType.Offer, ScopedSdp(id, "offer", SdpText($"offer{id}")), nowMs);

        Offer(1, 1100);
        Offer(2, 1200);
        var current = transport.LatestGeneration(3);
        manager.OnLocalSdp(3, current, "answer", SdpText("answer"), 1250);
        manager.OnPeerConnected(3, current);
        for (var id = 3; id <= 30; id++) Offer(id, 1300 + id);
        manager.OnSignal(3, SignalMsgType.IceRestartOffer, ScopedSdp(31, "offer", SdpText("ice")), 1400);
        Assert.Equal(2, transport.Added.Count);
        Assert.Single(transport.Removed);
        Assert.Empty(transport.IceRestarts);
        Assert.Equal(PeerState.Established, StateOf(manager, 3));

        Assert.Equal(1, manager.RestartIceAfterNetworkChange(1500));
        manager.OnSignal(3, SignalMsgType.IceRestartOffer, ScopedSdp(32, "offer", SdpText("restart")), 1600);
        Assert.Equal(new[] { (3, false, false) }, transport.IceRestarts);
        Assert.Equal((3, "offer", SdpText("restart")), transport.RemoteSdp.Last());
        manager.RebuildAll(1700);
        Assert.Contains(sender.Sent, message => message.Type == SignalMsgType.Restart);
        Offer(33, 1800);
        Assert.Equal((3, "offer", SdpText("offer33")), transport.RemoteSdp.Last());
        Offer(34, 4199);
        Assert.Equal(3, transport.Added.Count);
        Offer(34, 4200);
        Assert.Equal(4, transport.Added.Count);
        Assert.Equal((3, "offer", SdpText("offer34")), transport.RemoteSdp.Last());
    }

    [Fact]
    public void SessionReplacementFloodCannotDisplaceTheAcknowledgedSessionOrDelayRejoin()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);
        void Hello(long session, long nowMs)
            => manager.OnSignal(7, SignalMsgType.Hello, SignalPayload.Hello(9, 9, session), nowMs);

        Hello(1, 1000);
        Hello(2, 1100);
        var generation = transport.LatestGeneration(7);
        manager.OnPeerConnected(7, generation);
        sender.Sent.Clear();
        for (var session = 3; session <= 50; session++) Hello(session, 1200 + session);
        Hello(1, 4099);
        Hello(51, 4099);
        Assert.Equal(2, transport.Added.Count);
        Assert.Single(transport.Removed);
        Assert.Empty(sender.Sent);
        Assert.Equal(PeerState.Established, StateOf(manager, 7));

        Hello(51, 4100);
        Assert.Equal(3, transport.Added.Count);
        manager.OnPlayerLeft(7);
        manager.OnPlayerJoined(7, 4150);
        Hello(52, 4200);
        Assert.Equal(4, transport.Added.Count);
        Assert.Equal(PeerState.Offering, StateOf(manager, 7));
    }

    [Fact]
    public void DuplicateHelloIsReacknowledgedOnlyAfterTheBoundedResendInterval()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(7, transport, sender);

        manager.OnSignal(3, SignalMsgType.Hello, CompatHello(), 1000);
        Xunit.Assert.Equal(1, HelloCount(sender));
        sender.Sent.Clear();

        manager.OnSignal(3, SignalMsgType.Hello, CompatHello(), 3999);
        Xunit.Assert.Empty(sender.Sent);

        manager.OnSignal(3, SignalMsgType.Hello, CompatHello(), 4000);
        manager.OnSignal(3, SignalMsgType.Hello, CompatHello(), 4001);

        Xunit.Assert.Equal(1, HelloCount(sender));
        Xunit.Assert.Equal(PeerState.Answering, StateOf(manager, 3));
        Xunit.Assert.Empty(transport.Added);
    }

    [Fact]
    public void ReplacementHelloRebuildsAnEstablishedLocalOffererAfterAcknowledgement()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);

        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        var oldGeneration = transport.LatestGeneration(7);
        manager.OnPeerConnected(7, oldGeneration);
        transport.Added.Clear();
        transport.AddedGenerations.Clear();
        transport.Removed.Clear();
        sender.Sent.Clear();

        manager.OnSignal(
            7,
            SignalMsgType.Hello,
            SignalPayload.Hello(PeerSessionManager.ProtocolVersion, PeerSessionManager.MinCompatibleVersion, TestRemoteSessionId + 1),
            4000);

        Xunit.Assert.Equal(1, HelloCount(sender));
        Xunit.Assert.Equal(new[] { 7 }, transport.Removed);
        Xunit.Assert.Equal(new[] { 7 }, transport.Added);
        Xunit.Assert.NotEqual(oldGeneration, transport.LatestGeneration(7));
        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReplacementSessionDuringAnIceRestartReceivesAnInitialOffer(bool failFirstAck)
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        int original = transport.LatestGeneration(7);
        manager.OnPeerConnected(7, original);
        Xunit.Assert.Equal(1, manager.RestartIceAfterNetworkChange(5000));
        manager.OnLocalSdp(7, original, "offer", SdpText("RESTART"), 5100);
        Xunit.Assert.Contains(sender.Sent, message => message.Type == SignalMsgType.IceRestartOffer);
        sender.Sent.Clear();
        sender.TrySend = (_, type, _) => !failFirstAck || type != SignalMsgType.Hello;

        manager.OnSignal(7, SignalMsgType.Hello,
            SignalPayload.Hello(PeerSessionManager.ProtocolVersion, PeerSessionManager.MinCompatibleVersion, TestRemoteSessionId + 1),
            5200);
        if (failFirstAck)
        {
            sender.TrySend = null;
            manager.OnLocalSdp(7, original, "offer", SdpText("late"), 5300);
            manager.OnLocalCandidate(7, original, IceText("late"), 5400);
            Xunit.Assert.All(sender.Sent, message => Xunit.Assert.Equal(SignalMsgType.Hello, message.Type));
            manager.Tick(5700);
        }
        int replacement = transport.LatestGeneration(7);
        Xunit.Assert.NotEqual(original, replacement);
        manager.OnLocalSdp(7, original, "offer", SdpText("stale"), 5800);
        manager.OnLocalSdp(7, replacement, "offer", SdpText("FRESH"), 5900);

        Xunit.Assert.DoesNotContain(sender.Sent, message => message.Type == SignalMsgType.IceRestartOffer);
        var offer = Xunit.Assert.Single(sender.Sent, message => message.Type == SignalMsgType.Offer);
        Xunit.Assert.True(SignalPayload.TryReadScopedSdp(offer.Payload, out _, out _, out _, out var sdp));
        Xunit.Assert.Equal(SdpText("FRESH"), sdp);
    }

    [Fact]
    public void ReplacementHelloLetsAnEstablishedAnswererAcceptAResetNegotiationCounter()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(7, transport, sender);

        manager.OnSignal(3, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnSignal(3, SignalMsgType.Offer, ScopedSdp(9000, "offer", SdpText("OLD_OFFER")), 1100);
        var oldGeneration = transport.LatestGeneration(3);
        manager.OnLocalSdp(3, oldGeneration, "answer", SdpText("OLD_ANSWER"), nowMs: 1200);
        manager.OnPeerConnected(3, oldGeneration);
        transport.Added.Clear();
        transport.AddedGenerations.Clear();
        transport.Removed.Clear();
        transport.RemoteSdp.Clear();
        sender.Sent.Clear();

        manager.OnSignal(
            3,
            SignalMsgType.Hello,
            SignalPayload.Hello(PeerSessionManager.ProtocolVersion, PeerSessionManager.MinCompatibleVersion, TestRemoteSessionId + 1),
            4000);

        Xunit.Assert.Equal(1, HelloCount(sender));
        Xunit.Assert.Equal(new[] { 3 }, transport.Removed);
        Xunit.Assert.Empty(transport.Added);
        Xunit.Assert.Equal(PeerState.Answering, StateOf(manager, 3));

        manager.OnSignal(
            3,
            SignalMsgType.Offer,
            SignalPayload.Sdp(TestRemoteSessionId + 1, 1, "offer", SdpText("FRESH_OFFER")),
            4100);

        Xunit.Assert.Equal(new[] { 3 }, transport.Added);
        Xunit.Assert.NotEqual(oldGeneration, transport.LatestGeneration(3));
        Xunit.Assert.Equal(new[] { (3, "offer", SdpText("FRESH_OFFER")) }, transport.RemoteSdp);
    }

    [Fact]
    public void ResetAndNotifySendsByeBeforeFreshManagerRestartsHandshake()
    {
        const int idA = 3;
        const int idB = 7;
        var firstTransportA = new MockTransport();
        var transportB = new MockTransport();
        var senderA = new MockSender();
        var senderB = new MockSender();
        var firstManagerA = new PeerSessionManager(idA, firstTransportA, senderA);
        var managerB = new PeerSessionManager(idB, transportB, senderB);

        senderA.Forward = (_, type, payload) => managerB.OnSignal(idA, type, payload, 1000);
        senderB.Forward = (_, type, payload) => firstManagerA.OnSignal(idB, type, payload, 1000);
        firstManagerA.OnPlayerJoined(idB, 1000);
        managerB.OnPlayerJoined(idA, 1000);
        Xunit.Assert.Equal(PeerState.Offering, StateOf(firstManagerA, idB));
        Xunit.Assert.Equal(PeerState.Answering, StateOf(managerB, idA));

        senderA.Sent.Clear();
        firstManagerA.ResetAndNotify("backend-replaced");

        Xunit.Assert.Equal(SignalMsgType.Bye, senderA.Sent.Single().Type);
        Xunit.Assert.False(firstManagerA.TryGetPeerState(idB, out _));
        Xunit.Assert.False(managerB.TryGetPeerState(idA, out _));
        Xunit.Assert.Equal(new[] { idA }, transportB.Removed);

        var replacementTransportA = new MockTransport();
        var replacementManagerA = new PeerSessionManager(idA, replacementTransportA, senderA);
        senderB.Forward = (_, type, payload) => replacementManagerA.OnSignal(idB, type, payload, 2000);
        senderA.Forward = (_, type, payload) => managerB.OnSignal(idA, type, payload, 2000);
        replacementManagerA.OnPlayerJoined(idB, 2000);

        Xunit.Assert.Equal(
            new[] { SignalMsgType.Bye, SignalMsgType.Hello, SignalMsgType.Hello },
            senderA.Sent.Select(message => message.Type).ToArray());
        Xunit.Assert.Equal(PeerState.Offering, StateOf(replacementManagerA, idB));
        Xunit.Assert.Equal(PeerState.Answering, StateOf(managerB, idA));
        Xunit.Assert.Equal(new[] { idB }, replacementTransportA.Added);
    }

    [Fact]
    public void CandidateArrivingBeforeOfferIsReplayedAfterMatchingOffer()
    {
        var transport = new MockTransport();
        var manager = new PeerSessionManager(7, transport, new MockSender());
        const long negotiationId = 1234;

        manager.OnSignal(3, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnSignal(3, SignalMsgType.Candidate, ScopedCandidate(negotiationId, IceText("EARLY_ONE")), 1100);
        manager.OnSignal(3, SignalMsgType.Candidate, ScopedCandidate(negotiationId, IceText("EARLY_TWO")), 1200);
        manager.OnSignal(3, SignalMsgType.Candidate, ScopedCandidate(negotiationId, IceText("EARLY_ONE")), 1300);

        Xunit.Assert.Empty(transport.Added);
        Xunit.Assert.Empty(transport.Candidates);

        manager.OnSignal(3, SignalMsgType.Offer, ScopedSdp(negotiationId, "offer", SdpText("SDP_OFFER")), 1400);

        Xunit.Assert.Equal(new[] { 3 }, transport.Added);
        Xunit.Assert.Equal(new[] { (3, "offer", SdpText("SDP_OFFER")) }, transport.RemoteSdp);
        Xunit.Assert.Equal(new[] { (3, IceText("EARLY_ONE")), (3, IceText("EARLY_TWO")) }, transport.Candidates);
        var diagnostics = manager.GetDiagnosticsSnapshot();
        Xunit.Assert.Equal(3, diagnostics.RemoteCandidatesReceived);
        Xunit.Assert.Equal(2, diagnostics.RemoteCandidatesForwarded);
        Xunit.Assert.Equal(0, diagnostics.RejectedCandidates);
    }

    [Fact]
    public void EarlyLocalIceWaitsForTheOfferAndNeverOutlivesAReentrantRemoval()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        var generation = transport.LatestGeneration(7);
        sender.Sent.Clear();
        manager.OnLocalCandidate(7, generation, IceText("early"), 1100);
        manager.OnLocalCandidate(7, generation, IceText("next"), 1100);
        Assert.Empty(sender.Sent);
        sender.Forward = (_, type, _) =>
        {
            if (type == SignalMsgType.Candidate)
                manager.OnPlayerLeft(7);
        };
        manager.OnLocalSdp(7, generation, "offer", SdpText("local"), 1200);
        Assert.Equal(new[] { SignalMsgType.Offer, SignalMsgType.Candidate, SignalMsgType.Bye },
            sender.Sent.Select(message => message.Type));
        Assert.False(manager.TryGetPeerState(7, out _));
    }

    [Fact]
    public void SynchronousReplacementOfferIsAcceptedOnlyDuringTheSuccessfulAcknowledgement()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(7, transport, sender);
        manager.OnSignal(3, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnSignal(3, SignalMsgType.Offer, ScopedSdp(99, "offer", SdpText("old")), 1100);
        manager.OnPeerConnected(3, transport.LatestGeneration(3));
        sender.TrySend = (_, _, _) => false;
        manager.OnSignal(3, SignalMsgType.Hello, SignalPayload.Hello(9, 9, 17), 1200);
        var replacement = SignalPayload.Sdp(17, 1, "offer", SdpText("replacement"));
        manager.OnSignal(3, SignalMsgType.Offer, replacement, 1300);
        Assert.Empty(transport.Removed);
        Assert.Equal(PeerState.Established, StateOf(manager, 3));

        sender.TrySend = null;
        sender.Forward = (_, type, _) =>
        {
            if (type == SignalMsgType.Hello)
                manager.OnSignal(3, SignalMsgType.Offer, replacement, 1700);
        };
        manager.Tick(1700);
        Assert.Single(transport.Removed);
        Assert.Equal(2, transport.Added.Count);
        Assert.Equal((3, "offer", SdpText("replacement")), transport.RemoteSdp.Last());
        Assert.Equal(PeerState.Answering, StateOf(manager, 3));
    }

    [Fact]
    public void ReplacementOfferWithResetIdWaitsForNativeRemovalAndPreservesEarlyIce()
    {
        var allowRemove = false;
        var transport = new MockTransport { TryRemovePeer = _ => allowRemove };
        var manager = new PeerSessionManager(7, transport, new MockSender());
        manager.OnSignal(3, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnSignal(3, SignalMsgType.Offer, ScopedSdp(99, "offer", SdpText("old")), 1100);
        var old = transport.LatestGeneration(3);
        manager.OnPeerConnected(3, old);
        manager.OnSignal(3, SignalMsgType.Hello, SignalPayload.Hello(9, 9, 17), 1200);
        manager.OnSignal(3, SignalMsgType.Candidate, SignalPayload.Candidate(17, 1, IceText("new")), 1250);
        manager.OnSignal(3, SignalMsgType.Offer, SignalPayload.Sdp(17, 1, "offer", SdpText("new")), 1300);
        manager.OnSignal(3, SignalMsgType.Hello, SignalPayload.Hello(9, 9, 17), 1350);
        Assert.Single(transport.Added);
        Assert.Empty(transport.Candidates);

        allowRemove = true;
        manager.Tick(1700);
        Assert.NotEqual(old, transport.LatestGeneration(3));
        Assert.Equal((3, "offer", SdpText("new")), transport.RemoteSdp.Last());
        Assert.Equal(new[] { (3, IceText("new")) }, transport.Candidates);
    }

    [Fact]
    public void CandidateDeduplicationResetsOnlyForANewNegotiation()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(7, transport, sender);
        manager.OnSignal(3, SignalMsgType.Hello, CompatHello(), 1000);
        var ice = IceText("peer");
        var local = IceText("local");
        foreach (var id in new[] { 1, 2 })
        {
            var now = 1000 + id * 500;
            manager.OnSignal(3, SignalMsgType.Candidate, ScopedCandidate(id, ice), now);
            manager.OnSignal(3, SignalMsgType.Candidate, ScopedCandidate(id, ice), now);
            manager.OnSignal(3, id == 1 ? SignalMsgType.Offer : SignalMsgType.IceRestartOffer,
                ScopedSdp(id, "offer", SdpText($"negotiation{id}")), now);
            var generation = transport.LatestGeneration(3);
            manager.OnLocalSdp(3, generation, "answer", SdpText("local"), now);
            for (var i = 0; i < 2; i++)
            {
                manager.OnSignal(3, SignalMsgType.Candidate, ScopedCandidate(id, ice), now);
                manager.OnSignal(3, SignalMsgType.Candidate, ScopedCandidate(id, ""), now);
                manager.OnLocalCandidate(3, generation, local, now);
                manager.OnLocalCandidate(3, generation, "", now);
            }
            manager.OnPeerConnected(3, generation);
            manager.Tick(now + 250);
        }
        Assert.Single(transport.Added);
        Assert.Equal(new[] { ice, "", ice, "" }, transport.Candidates.Select(item => item.Candidate));
        var sent = sender.Sent.Where(item => item.Type == SignalMsgType.Candidate).Select(item =>
        {
            Assert.True(SignalPayload.TryReadScopedCandidate(item.Payload, out _, out var id, out var candidate));
            return (id, candidate);
        });
        Assert.Equal(new[] { (1L, local), (1L, ""), (2L, local), (2L, "") }, sent);
    }

    [Fact]
    public void StaleQueuedSignalsAndAcksAreDiscardedOnFullRecovery()
    {
        var transport = new MockTransport { RequiresNativeOperationAcknowledgements = true };
        var sender = new MockSender { TrySend = (_, type, _) => type == SignalMsgType.Hello };
        var manager = new PeerSessionManager(3, transport, sender);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        var oldGeneration = transport.LatestGeneration(7);
        manager.OnLocalSdp(7, oldGeneration, "offer", SdpText("old"), 1100);
        manager.OnLocalCandidate(7, oldGeneration, IceText("old"), 1100);
        var failedOffer = Assert.Single(sender.Sent, message => message.Type == SignalMsgType.Offer);
        Assert.True(SignalPayload.TryReadScopedSdp(failedOffer.Payload, out _, out var oldId, out _, out _));
        manager.OnSignal(7, SignalMsgType.Answer, ScopedSdp(oldId, "answer", SdpText("premature")), 1200);
        Assert.Empty(transport.RemoteSdp);

        manager.RebuildAll(1300);
        var generation = transport.LatestGeneration(7);
        Assert.NotEqual(oldGeneration, generation);
        sender.Sent.Clear();
        sender.TrySend = null;
        manager.OnNativeOperationApplied(7, oldGeneration, "native-peer-added", 1400);
        manager.OnLocalCandidate(7, oldGeneration, IceText("late"), 1400);
        manager.Tick(1600);
        Assert.Empty(sender.Sent);

        manager.OnLocalSdp(7, generation, "offer", SdpText("current"), 1700);
        var current = Assert.Single(sender.Sent);
        Assert.True(SignalPayload.TryReadScopedSdp(current.Payload, out _, out var id, out _, out _));
        manager.OnSignal(7, SignalMsgType.Answer, ScopedSdp(id, "answer", SdpText("answer")), 1800);
        manager.OnSignal(7, SignalMsgType.Candidate, ScopedCandidate(id, IceText("current")), 1900);
        manager.OnNativeOperationApplied(7, oldGeneration, "native-remote-sdp-applied", 1950);
        Assert.Empty(transport.Candidates);
        Assert.Equal(PeerState.Offering, StateOf(manager, 7));
        manager.OnNativeOperationApplied(7, generation, "native-remote-sdp-applied", 2000);
        Assert.Equal(new[] { (7, IceText("current")) }, transport.Candidates);
    }

    [Fact]
    public void SlowNativeDescriptionAckLeavesTimeToDrainOnlyUnexpiredIce()
    {
        var transport = new MockTransport { RequiresNativeOperationAcknowledgements = true };
        var manager = new PeerSessionManager(7, transport, new MockSender());
        manager.OnSignal(3, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnSignal(3, SignalMsgType.Candidate, ScopedCandidate(1, IceText("expired")), 1100);
        var cluster = Enumerable.Range(1, 32).Select(id => IceText($"host{id}")).ToArray();
        foreach (var candidate in cluster)
            manager.OnSignal(3, SignalMsgType.Candidate, ScopedCandidate(1, candidate), 4000);

        manager.OnSignal(3, SignalMsgType.Offer, ScopedSdp(1, "offer", SdpText("local")), 4100);
        var generation = transport.LatestGeneration(3);
        manager.OnNativeOperationApplied(3, generation, "native-peer-added", 4200);
        manager.OnNativeOperationApplied(3, generation, "native-remote-sdp-applied", 14000);
        manager.OnPeerConnected(3, generation);
        Assert.Equal(cluster.Take(2), transport.Candidates.Select(item => item.Candidate));
        for (var nowMs = 14200; nowMs <= 17000; nowMs += 200)
            manager.Tick(nowMs);
        Assert.Equal(cluster, transport.Candidates.Select(item => item.Candidate));
    }

    [Fact]
    public void EarlyRemoteBurstDrainsInOrderAcrossBackpressureAndEstablishment()
    {
        var accepted = new List<string>();
        var permit = false;
        var transport = new MockTransport
        {
            TryAddIceCandidate = (_, candidate) =>
            {
                if (!permit) return false;
                accepted.Add(candidate);
                return true;
            }
        };
        var manager = new PeerSessionManager(7, transport, new MockSender());
        manager.OnSignal(3, SignalMsgType.Hello, CompatHello(), 1000);
        var cluster = Enumerable.Range(1, 64).Select(id => IceText($"host{id}")).Append("").ToArray();
        foreach (var candidate in cluster)
            manager.OnSignal(3, SignalMsgType.Candidate, ScopedCandidate(10, candidate), 1100);
        manager.OnSignal(3, SignalMsgType.Offer, ScopedSdp(10, "offer", SdpText("offer")), 1200);
        Assert.Single(transport.Candidates);
        manager.OnPeerConnected(3, transport.LatestGeneration(3));
        permit = true;
        manager.Tick(1699);
        Assert.Empty(accepted);
        manager.Tick(1700);
        manager.Tick(1700);
        Assert.Equal(cluster.Take(2), accepted);
        for (var nowMs = 1900; nowMs <= 8100; nowMs += 200)
            manager.Tick(nowMs);
        Assert.Equal(cluster, accepted);
        Assert.Empty(transport.Removed);
    }

    [Fact]
    public void OnPlayerLeftSendsByeAndRemovesPeer()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);

        manager.OnSignal(7, SignalMsgType.Hello, CompatHello());
        Xunit.Assert.Equal(new[] { 7 }, transport.Added);

        manager.OnPlayerLeft(7);

        Xunit.Assert.Contains(sender.Sent, m => m.Target == 7 && m.Type == SignalMsgType.Bye);
        Xunit.Assert.Equal(new[] { 7 }, transport.Removed);
        Xunit.Assert.False(manager.TryGetPeerState(7, out _));

        manager.OnSignal(7, SignalMsgType.Candidate, ScopedCandidate(1, IceText("late")));
        Xunit.Assert.Empty(transport.Candidates);
    }

    [Fact]
    public void ByeFromPeerRemovesWithoutReplying()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);

        manager.OnSignal(7, SignalMsgType.Hello, CompatHello());
        manager.OnLocalSdp(7, transport.LatestGeneration(7), "offer", SdpText("LOCAL_OFFER"));
        var offer = sender.Sent.Last(message => message.Type == SignalMsgType.Offer);
        Xunit.Assert.True(SignalPayload.TryReadScopedSdp(offer.Payload, out _, out var negotiationId, out _, out _));
        sender.Sent.Clear();

        manager.OnSignal(7, SignalMsgType.Bye, ScopedControl(negotiationId));

        Xunit.Assert.Equal(new[] { 7 }, transport.Removed);
        Xunit.Assert.DoesNotContain(sender.Sent, m => m.Type == SignalMsgType.Bye);
        Xunit.Assert.False(manager.TryGetPeerState(7, out _));
    }

    [Fact]
    public void DuplicateJoinAndHelloAreIdempotent()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);

        manager.OnPlayerJoined(7);
        manager.OnPlayerJoined(7);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello());
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello());

        Xunit.Assert.Equal(new[] { 7 }, transport.Added);
        Xunit.Assert.Equal(2, sender.Sent.Count(m => m.Type == SignalMsgType.Hello));
    }

    [Fact]
    public void ResetDropsAllPeers()
    {
        var transport = new MockTransport();
        var manager = new PeerSessionManager(3, transport, new MockSender());

        manager.OnSignal(5, SignalMsgType.Hello, CompatHello());
        manager.OnSignal(9, SignalMsgType.Hello, CompatHello());
        Xunit.Assert.Equal(new[] { 5, 9 }, transport.Added.OrderBy(x => x).ToArray());

        manager.Reset();

        Xunit.Assert.Equal(new[] { 5, 9 }, transport.Removed.OrderBy(x => x).ToArray());
        Xunit.Assert.False(manager.TryGetPeerState(5, out _));
        Xunit.Assert.False(manager.TryGetPeerState(9, out _));
    }

    [Fact]
    public void ResetSynchronouslyRetriesTransientRemoveFailureBeforeManagerDiscard()
    {
        var removeAttempts = 0;
        var transport = new MockTransport
        {
            TryRemovePeer = _ => ++removeAttempts > 1
        };
        var manager = new PeerSessionManager(3, transport, new MockSender());
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello());

        manager.Reset();

        Xunit.Assert.Equal(2, removeAttempts);
        Xunit.Assert.Equal(new[] { 7, 7 }, transport.Removed);
        Xunit.Assert.False(manager.TryGetPeerState(7, out _));
    }

    private static int HelloCount(MockSender sender) => sender.Sent.Count(m => m.Type == SignalMsgType.Hello);

    private static void AssertRecoveryEpochSignalCounts(MockSender sender, int expectedEpochs)
    {
        Xunit.Assert.Equal(expectedEpochs, HelloCount(sender));
        Xunit.Assert.Equal(
            expectedEpochs,
            sender.Sent.Count(message => message.Type == SignalMsgType.Restart));
    }

    private static void AssertOffererGenerationCount(
        PeerSessionManager manager,
        MockTransport transport,
        long nowMs,
        int expectedAdds)
    {
        manager.Tick(nowMs);
        Xunit.Assert.Equal(expectedAdds, transport.Added.Count);
        Xunit.Assert.Equal(expectedAdds - 1, transport.Removed.Count);
    }

    private static PeerState StateOf(PeerSessionManager manager, int clientId)
    {
        Xunit.Assert.True(manager.TryGetPeerState(clientId, out var state));
        return state;
    }

    [Fact]
    public void GreetedPeerResendsHelloOncePerInterval()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);

        manager.OnPlayerJoined(7, 1000);
        Xunit.Assert.Equal(PeerState.Greeted, StateOf(manager, 7));
        Xunit.Assert.Equal(1, HelloCount(sender));

        manager.Tick(1000);
        manager.Tick(3999);
        Xunit.Assert.Equal(1, HelloCount(sender));

        manager.Tick(4000);
        Xunit.Assert.Equal(2, HelloCount(sender));

        manager.Tick(6999);
        Xunit.Assert.Equal(2, HelloCount(sender));

        manager.Tick(7000);
        Xunit.Assert.Equal(3, HelloCount(sender));
    }

    [Fact]
    public void UnansweredHelloRetriesBackOffAfterInitialDiscoveryWindow()
    {
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, new MockTransport(), sender);

        manager.OnPlayerJoined(7, 1000);
        manager.Tick(4000);
        manager.Tick(7000);
        manager.Tick(10000);
        Xunit.Assert.Equal(4, HelloCount(sender));

        manager.Tick(15999);
        Xunit.Assert.Equal(4, HelloCount(sender));
        manager.Tick(16000);
        Xunit.Assert.Equal(5, HelloCount(sender));

        manager.Tick(27999);
        Xunit.Assert.Equal(5, HelloCount(sender));
        manager.Tick(28000);
        Xunit.Assert.Equal(6, HelloCount(sender));
    }

    [Fact]
    public void ConnectedPeerNeverResendsHello()
    {
        const int idA = 3;
        const int idB = 7;

        var transportA = new MockTransport();
        var transportB = new MockTransport();
        var senderA = new MockSender();
        var senderB = new MockSender();

        var managerA = new PeerSessionManager(idA, transportA, senderA);
        var managerB = new PeerSessionManager(idB, transportB, senderB);

        senderA.Forward = (_, type, payload) => managerB.OnSignal(idA, type, payload);
        senderB.Forward = (_, type, payload) => managerA.OnSignal(idB, type, payload);

        managerA.OnPlayerJoined(idB, 1000);
        managerB.OnPlayerJoined(idA, 1000);
        managerA.OnLocalSdp(idB, transportA.AddedGenerations.Last(), "offer", SdpText("SDP_OFFER"));
        managerB.OnLocalSdp(idA, transportB.AddedGenerations.Last(), "answer", SdpText("SDP_ANSWER"));
        managerA.OnPeerConnected(idB, transportA.AddedGenerations.Last());
        managerB.OnPeerConnected(idA, transportB.AddedGenerations.Last());

        Xunit.Assert.Equal(PeerState.Established, StateOf(managerA, idB));
        var before = HelloCount(senderA);

        managerA.Tick(1000 + 100000);

        Xunit.Assert.Equal(before, HelloCount(senderA));
    }

    [Fact]
    public void OnPlayerLeftStopsHelloResend()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);

        manager.OnPlayerJoined(7, 1000);
        manager.OnPlayerLeft(7);
        var before = HelloCount(sender);

        manager.Tick(1000 + 100000);

        Xunit.Assert.Equal(before, HelloCount(sender));
    }

    [Fact]
    public void ResetStopsHelloResend()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);

        manager.OnPlayerJoined(7, 1000);
        manager.Reset();
        var before = HelloCount(sender);

        manager.Tick(1000 + 100000);

        Xunit.Assert.Equal(before, HelloCount(sender));
    }

    [Fact]
    public void StuckInOfferingReinitiatesAfterTimeoutButNotBefore()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);

        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));
        Xunit.Assert.Equal(new[] { 7 }, transport.Added);

        manager.Tick(1000 + PeerSessionManager.DirectHandshakeTimeoutMs - 1);
        Xunit.Assert.Equal(new[] { 7 }, transport.Added);
        Xunit.Assert.Empty(transport.Removed);

        manager.Tick(1000 + PeerSessionManager.DirectHandshakeTimeoutMs);
        Xunit.Assert.Equal(new[] { 7, 7 }, transport.Added);
        Xunit.Assert.Equal(new[] { 7 }, transport.Removed);
        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));
    }

    [Fact]
    public void ActiveNegotiationDefersOuterRecoveryForTheEntireHandshakeDeadline()
    {
        var transport = new MockTransport();
        var manager = new PeerSessionManager(3, transport, new MockSender());

        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);

        Xunit.Assert.True(manager.HasActiveNegotiation(1000));
        Xunit.Assert.True(manager.HasActiveNegotiation(1000 + PeerSessionManager.DirectHandshakeTimeoutMs - 1));
        Xunit.Assert.False(manager.HasActiveNegotiation(1000 + PeerSessionManager.DirectHandshakeTimeoutMs));

        // Once the manager itself owns the timeout it starts a fresh generation. The outer room
        // watchdog must likewise respect that new generation instead of tearing it down early.
        manager.Tick(1000 + PeerSessionManager.DirectHandshakeTimeoutMs);
        Xunit.Assert.True(manager.HasActiveNegotiation(1000 + PeerSessionManager.DirectHandshakeTimeoutMs));
    }

    [Fact]
    public void RelayNegotiationKeepsTheFullTwelveSecondHandshakeCeiling()
    {
        var transport = new MockTransport();
        var manager = new PeerSessionManager(
            3,
            transport,
            new MockSender(),
            relayAvailable: () => true);

        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);

        Xunit.Assert.Equal(new[] { false }, transport.AddedRelayOnly);
        Xunit.Assert.True(manager.HasActiveNegotiation(1000 + PeerSessionManager.RelayHandshakeTimeoutMs - 1));
        Xunit.Assert.False(manager.HasActiveNegotiation(1000 + PeerSessionManager.RelayHandshakeTimeoutMs));
    }

    [Fact]
    public void SuccessfulDelayedLocalOfferRefreshesHandshakeDeadline()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);

        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        var generation = transport.AddedGenerations.Last();
        manager.OnLocalSdp(7, generation, "offer", SdpText("DELAYED_OFFER"), nowMs: 11_000);

        manager.Tick(13_000); // old AddPeer-based deadline; must no longer recover here
        Xunit.Assert.Empty(transport.Removed);
        Xunit.Assert.Equal(generation, transport.AddedGenerations.Last());

        manager.Tick(18_999);
        Xunit.Assert.Empty(transport.Removed);
        manager.Tick(19_000);
        Xunit.Assert.NotEmpty(transport.Removed);
        Xunit.Assert.NotEqual(generation, transport.AddedGenerations.Last());
    }

    [Fact]
    public void SuccessfulDelayedLocalAnswerRefreshesHandshakeDeadline()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(7, transport, sender);

        manager.OnSignal(3, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnSignal(3, SignalMsgType.Offer,
            ScopedSdp(42, "offer", SdpText("REMOTE_OFFER")), 2000);
        var generation = transport.AddedGenerations.Last();
        manager.OnLocalSdp(3, generation, "answer", SdpText("DELAYED_ANSWER"), nowMs: 11_000);

        manager.Tick(14_000); // old remote-Offer-based deadline
        Xunit.Assert.Empty(transport.Removed);
        Xunit.Assert.Equal(PeerState.Connected, StateOf(manager, 3));

        manager.Tick(18_999);
        Xunit.Assert.Empty(transport.Removed);
        manager.Tick(19_000);
        Xunit.Assert.NotEmpty(transport.Removed);
    }

    [Fact]
    public void OnPeerConnectionLostReOffersWhenOfferer()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);

        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        Xunit.Assert.Equal(new[] { 7 }, transport.Added);

        manager.OnPeerConnectionLost(7, transport.AddedGenerations.Last(), 5000);

        Xunit.Assert.Equal(new[] { 7, 7 }, transport.Added);
        Xunit.Assert.Equal(new[] { 7 }, transport.Removed);
        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));
    }

    [Fact]
    public void OnPeerConnectionLostReHellosWhenAnswerer()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(7, transport, sender);

        manager.OnSignal(3, SignalMsgType.Hello, CompatHello(), 1000);
        Xunit.Assert.Equal(PeerState.Answering, StateOf(manager, 3));
        manager.OnSignal(3, SignalMsgType.Offer, ScopedSdp(1, "offer", SdpText("SDP_OFFER")), 2000);
        var generation = transport.AddedGenerations.Last();
        transport.Added.Clear();
        var before = HelloCount(sender);

        manager.OnPeerConnectionLost(3, generation, 5000);

        Xunit.Assert.Empty(transport.Added);
        Xunit.Assert.Equal(before + 1, HelloCount(sender));
        Xunit.Assert.Equal(PeerState.Greeted, StateOf(manager, 3));
    }

    [Fact]
    public void OnPeerConnectedStopsHandshakeTimeout()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);

        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));

        manager.OnPeerConnected(7, transport.AddedGenerations.Last());
        Xunit.Assert.Equal(PeerState.Established, StateOf(manager, 7));

        manager.Tick(1000 + 100000);

        Xunit.Assert.Equal(new[] { 7 }, transport.Added);
        Xunit.Assert.Empty(transport.Removed);
        Xunit.Assert.Equal(PeerState.Established, StateOf(manager, 7));
    }

    [Fact]
    public void SdpConnectedWithoutNativeIceSuccessTimesOutIntoRelay()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender, relayAvailable: () => true);

        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnLocalSdp(7, transport.LatestGeneration(7), "offer", SdpText("SDP_OFFER"));
        var offer = sender.Sent.Last(message => message.Type == SignalMsgType.Offer);
        Xunit.Assert.True(SignalPayload.TryReadScopedSdp(offer.Payload, out _, out var negotiationId, out _, out _));
        manager.OnSignal(7, SignalMsgType.Answer, ScopedSdp(negotiationId, "answer", SdpText("SDP_ANSWER")), 2000);
        Xunit.Assert.Equal(PeerState.Connected, StateOf(manager, 7));
        transport.Added.Clear();
        transport.AddedRelayOnly.Clear();
        transport.Removed.Clear();

        manager.Tick(13_999);
        Xunit.Assert.Empty(transport.Removed);

        manager.Tick(14_000);
        Xunit.Assert.Equal(new[] { 7 }, transport.Removed);
        Xunit.Assert.Equal(new[] { 7 }, transport.Added);
        Xunit.Assert.Equal(new[] { false }, transport.AddedRelayOnly);
    }

    [Fact]
    public void ReinitiationIsThrottled()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);

        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        var initialGeneration = transport.AddedGenerations.Last();
        Xunit.Assert.Equal(new[] { 7 }, transport.Added);

        manager.OnPeerConnectionLost(7, initialGeneration, 5000);
        var firstRecoveryGeneration = transport.AddedGenerations.Last();
        Xunit.Assert.Equal(new[] { 7, 7 }, transport.Added);
        Xunit.Assert.NotEqual(initialGeneration, firstRecoveryGeneration);

        manager.OnPeerConnectionLost(7, firstRecoveryGeneration, 12_999);
        Xunit.Assert.Equal(new[] { 7, 7 }, transport.Added);
        Xunit.Assert.Equal(firstRecoveryGeneration, transport.AddedGenerations.Last());

        manager.OnPeerConnectionLost(7, firstRecoveryGeneration, 13_000);
        Xunit.Assert.Equal(new[] { 7, 7, 7 }, transport.Added);
        Xunit.Assert.NotEqual(firstRecoveryGeneration, transport.AddedGenerations.Last());
    }

    [Fact]
    public void FailedPeerEscalatesAloneWhenTurnIsReady()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender, relayAvailable: () => true);

        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnSignal(9, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnPeerConnected(7, transport.AddedGenerations[0]);
        manager.OnPeerConnected(9, transport.AddedGenerations[1]);
        transport.Added.Clear();
        transport.AddedRelayOnly.Clear();
        transport.Removed.Clear();
        sender.Sent.Clear();

        manager.OnPeerConnectionLost(7, transport.AddedGenerations[0], 5000);

        Xunit.Assert.Empty(transport.Removed);
        Xunit.Assert.Empty(transport.Added);
        Xunit.Assert.Equal(new[] { (7, false, true) }, transport.IceRestarts);
        Xunit.Assert.DoesNotContain(sender.Sent, m => m.Type == SignalMsgType.IceMode);
        Xunit.Assert.DoesNotContain(sender.Sent, m => m.Target == 9);
        Xunit.Assert.Equal(PeerState.Established, StateOf(manager, 9));
        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));
    }

    [Fact]
    public void NetworkChangeRestartsOffererInPlaceAndSignalsAnIceRestartOffer()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender, relayAvailable: () => true);

        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        var generation = transport.LatestGeneration(7);
        manager.OnLocalSdp(7, generation, "offer", SdpText("INITIAL_OFFER"), 1100);
        var initialOffer = sender.Sent.Last(message => message.Type == SignalMsgType.Offer);
        Xunit.Assert.True(SignalPayload.TryReadScopedSdp(initialOffer.Payload, out _, out var initialNegotiation, out _, out _));
        manager.OnSignal(7, SignalMsgType.Answer, ScopedSdp(initialNegotiation, "answer", SdpText("INITIAL_ANSWER")), 1200);
        manager.OnPeerConnected(7, generation);
        transport.Added.Clear();
        transport.Removed.Clear();
        transport.IceRestarts.Clear();
        sender.Sent.Clear();

        Xunit.Assert.Equal(1, manager.RestartIceAfterNetworkChange(5000));

        Xunit.Assert.Equal(new[] { (7, false, true) }, transport.IceRestarts);
        Xunit.Assert.Empty(transport.Added);
        Xunit.Assert.Empty(transport.Removed);
        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));

        manager.OnLocalSdp(7, generation, "offer", SdpText("RESTART_OFFER"), 5100);

        var restartOffer = Xunit.Assert.Single(sender.Sent, message => message.Type == SignalMsgType.IceRestartOffer);
        Xunit.Assert.True(SignalPayload.TryReadScopedSdp(restartOffer.Payload, out _, out var restartNegotiation, out var kind, out var sdp));
        Xunit.Assert.True(restartNegotiation > initialNegotiation);
        Xunit.Assert.Equal("offer", kind);
        Xunit.Assert.Equal(SdpText("RESTART_OFFER"), sdp);
    }

    [Fact]
    public void RetriedIceRestartOfferSharesTheNewNegotiationScope()
    {
        var failRestartOffer = true;
        var transport = new MockTransport();
        var sender = new MockSender
        {
            TrySend = (_, type, _) => type != SignalMsgType.IceRestartOffer || !failRestartOffer
        };
        var manager = new PeerSessionManager(3, transport, sender);

        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        var generation = transport.LatestGeneration(7);
        manager.OnLocalSdp(7, generation, "offer", SdpText("INITIAL_OFFER"), 1100);
        var initialOffer = sender.Sent.Last(message => message.Type == SignalMsgType.Offer);
        Xunit.Assert.True(SignalPayload.TryReadScopedSdp(initialOffer.Payload, out _, out var initialNegotiation, out _, out _));
        manager.OnSignal(7, SignalMsgType.Answer, ScopedSdp(initialNegotiation, "answer", SdpText("INITIAL_ANSWER")), 1200);
        manager.OnPeerConnected(7, generation);

        manager.RestartIceAfterNetworkChange(5000);
        manager.OnLocalSdp(7, generation, "offer", SdpText("RESTART_OFFER"), 5100);
        var attemptedRestart = sender.Sent.Last(message => message.Type == SignalMsgType.IceRestartOffer);
        Xunit.Assert.True(SignalPayload.TryReadScopedSdp(attemptedRestart.Payload, out _, out var restartNegotiation, out _, out _));

        failRestartOffer = false;
        manager.Tick(5600);
        manager.OnSignal(7, SignalMsgType.Answer, ScopedSdp(restartNegotiation, "answer", SdpText("RESTART_ANSWER")), 5700);
        manager.OnPeerConnected(7, generation);
        var addsBeforeRestart = transport.Added.Count;

        manager.OnSignal(7, SignalMsgType.Restart, ScopedControl(restartNegotiation), 9000);

        Xunit.Assert.Equal(addsBeforeRestart + 1, transport.Added.Count);
        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));
    }

    [Fact]
    public void SuccessfulIceRestartRequestIsNotRepeatedDuringFiveSecondResponseWait()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(7, transport, sender);
        manager.OnSignal(3, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnSignal(3, SignalMsgType.Offer, ScopedSdp(42, "offer", SdpText("INITIAL_OFFER")), 1100);
        var generation = transport.LatestGeneration(3);
        manager.OnLocalSdp(3, generation, "answer", SdpText("INITIAL_ANSWER"), 1200);
        manager.OnPeerConnected(3, generation);
        sender.Sent.Clear();

        Xunit.Assert.Equal(1, manager.RestartIceAfterNetworkChange(5000));
        Xunit.Assert.Equal(1, sender.Sent.Count(message => message.Type == SignalMsgType.IceRestartRequest));

        foreach (var nowMs in new long[] { 5499, 5500, 6000, 7500, 9999 })
        {
            manager.Tick(nowMs);
            Xunit.Assert.Equal(1, sender.Sent.Count(message =>
                message.Type == SignalMsgType.IceRestartRequest));
        }
    }

    [Fact]
    public void FailedIceRestartRequestSendRetriesAtFiveHundredMillisecondsUntilAccepted()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(7, transport, sender);
        manager.OnSignal(3, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnSignal(3, SignalMsgType.Offer, ScopedSdp(42, "offer", SdpText("INITIAL_OFFER")), 1100);
        var generation = transport.LatestGeneration(3);
        manager.OnLocalSdp(3, generation, "answer", SdpText("INITIAL_ANSWER"), 1200);
        manager.OnPeerConnected(3, generation);
        sender.Sent.Clear();

        var acceptRequest = false;
        sender.TrySend = (_, type, _) =>
            type != SignalMsgType.IceRestartRequest || acceptRequest;
        Xunit.Assert.Equal(1, manager.RestartIceAfterNetworkChange(5000));
        Xunit.Assert.Equal(1, sender.Sent.Count(message => message.Type == SignalMsgType.IceRestartRequest));

        manager.Tick(5499);
        Xunit.Assert.Equal(1, sender.Sent.Count(message => message.Type == SignalMsgType.IceRestartRequest));
        manager.Tick(5500);
        Xunit.Assert.Equal(2, sender.Sent.Count(message => message.Type == SignalMsgType.IceRestartRequest));
        manager.Tick(5999);
        Xunit.Assert.Equal(2, sender.Sent.Count(message => message.Type == SignalMsgType.IceRestartRequest));

        acceptRequest = true;
        manager.Tick(6000);
        Xunit.Assert.Equal(3, sender.Sent.Count(message => message.Type == SignalMsgType.IceRestartRequest));
        manager.Tick(6500);
        manager.Tick(9999);
        Xunit.Assert.Equal(3, sender.Sent.Count(message => message.Type == SignalMsgType.IceRestartRequest));
    }

    [Fact]
    public void AnswererFallbackRecoveryEpochsUseEightSixteenThirtyTwoThenSixtySecondDelays()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(7, transport, sender);
        manager.OnSignal(3, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnSignal(3, SignalMsgType.Offer, ScopedSdp(42, "offer", SdpText("INITIAL_OFFER")), 1100);
        var generation = transport.LatestGeneration(3);
        manager.OnLocalSdp(3, generation, "answer", SdpText("INITIAL_ANSWER"), 1200);
        manager.OnPeerConnected(3, generation);
        sender.Sent.Clear();

        Xunit.Assert.Equal(1, manager.RestartIceAfterNetworkChange(5000));
        manager.Tick(9999);
        Xunit.Assert.Equal(0, HelloCount(sender));
        Xunit.Assert.Equal(0, sender.Sent.Count(message => message.Type == SignalMsgType.Restart));

        manager.Tick(10000);
        AssertRecoveryEpochSignalCounts(sender, 1);
        manager.Tick(12999);
        manager.Tick(13000);
        manager.Tick(17999);
        AssertRecoveryEpochSignalCounts(sender, 1);

        manager.Tick(18000);
        AssertRecoveryEpochSignalCounts(sender, 2);
        manager.Tick(33999);
        AssertRecoveryEpochSignalCounts(sender, 2);
        manager.Tick(34000);
        AssertRecoveryEpochSignalCounts(sender, 3);
        manager.Tick(65999);
        AssertRecoveryEpochSignalCounts(sender, 3);
        manager.Tick(66000);
        AssertRecoveryEpochSignalCounts(sender, 4);
        manager.Tick(125999);
        AssertRecoveryEpochSignalCounts(sender, 4);
        manager.Tick(126000);
        AssertRecoveryEpochSignalCounts(sender, 5);
        manager.Tick(185999);
        AssertRecoveryEpochSignalCounts(sender, 5);
        manager.Tick(186000);
        AssertRecoveryEpochSignalCounts(sender, 6);
    }

    [Fact]
    public void OffererFreshGenerationsUseEightSixteenThirtyTwoThenSixtySecondDelays()
    {
        var transport = new MockTransport();
        var manager = new PeerSessionManager(3, transport, new MockSender());
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);

        AssertOffererGenerationCount(manager, transport, 8999, 1);
        AssertOffererGenerationCount(manager, transport, 9000, 2);
        AssertOffererGenerationCount(manager, transport, 16999, 2);
        AssertOffererGenerationCount(manager, transport, 17000, 3);
        AssertOffererGenerationCount(manager, transport, 32999, 3);
        AssertOffererGenerationCount(manager, transport, 33000, 4);
        AssertOffererGenerationCount(manager, transport, 64999, 4);
        AssertOffererGenerationCount(manager, transport, 65000, 5);
        AssertOffererGenerationCount(manager, transport, 124999, 5);
        AssertOffererGenerationCount(manager, transport, 125000, 6);
        AssertOffererGenerationCount(manager, transport, 184999, 6);
        AssertOffererGenerationCount(manager, transport, 185000, 7);
    }

    [Theory]
    [InlineData(1_000L, 9_000L, 16_999L, 17_000L)]
    [InlineData(long.MaxValue - 12_000L, long.MaxValue - 4_000L, long.MaxValue - 1L, long.MaxValue)]
    public void RecoveryEpochDeadlineIsDueAtTheExactOrdinaryAndSaturatedBoundary(
        long initialMs,
        long firstRecoveryMs,
        long beforeSecondRecoveryMs,
        long secondRecoveryMs)
    {
        var transport = new MockTransport();
        var manager = new PeerSessionManager(3, transport, new MockSender());
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), initialMs);

        manager.Tick(firstRecoveryMs);
        Xunit.Assert.Equal(2, transport.Added.Count);

        Xunit.Assert.False(manager.TryRecoverPeer(7, beforeSecondRecoveryMs));
        Xunit.Assert.Equal(2, transport.Added.Count);

        Xunit.Assert.True(manager.TryRecoverPeer(7, secondRecoveryMs));
        Xunit.Assert.Equal(3, transport.Added.Count);
    }

    [Fact]
    public void SuccessfulLocalSdpAndCandidatesDoNotResetRecoveryEpochBackoff()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);

        void EmitCurrentGeneration(long nowMs)
        {
            var generation = transport.LatestGeneration(7);
            manager.OnLocalSdp(7, generation, "offer", SdpText($"OFFER_G{generation}"), nowMs);
            manager.OnLocalCandidate(7, generation, IceText($"CANDIDATE_G{generation}"), nowMs);
        }

        EmitCurrentGeneration(1000);
        var recoveryEpochs = new long[] { 9000, 17000, 33000, 65000, 125000, 185000 };
        for (var index = 0; index < recoveryEpochs.Length; index++)
        {
            var epochMs = recoveryEpochs[index];
            AssertOffererGenerationCount(manager, transport, epochMs - 1, index + 1);
            AssertOffererGenerationCount(manager, transport, epochMs, index + 2);
            EmitCurrentGeneration(epochMs);
        }

        Xunit.Assert.Equal(7, sender.Sent.Count(message => message.Type == SignalMsgType.Offer));
        Xunit.Assert.Equal(7, sender.Sent.Count(message => message.Type == SignalMsgType.Candidate));
        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));
    }

    [Fact]
    public void RecoveryContinuesPastSixtySecondCapAndEstablishesWhenResponsesResume()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);

        long EmitCurrentOffer(long nowMs)
        {
            var generation = transport.LatestGeneration(7);
            manager.OnLocalSdp(7, generation, "offer", SdpText($"OFFER_G{generation}"), nowMs);
            var offer = sender.Sent.Last(message => message.Type == SignalMsgType.Offer);
            Xunit.Assert.True(SignalPayload.TryReadScopedSdp(
                offer.Payload,
                out _,
                out var negotiationId,
                out _,
                out _));
            return negotiationId;
        }

        EmitCurrentOffer(1000);
        foreach (var nowMs in new long[] { 9000, 17000, 33000, 65000, 125000, 185000 })
        {
            manager.Tick(nowMs);
            EmitCurrentOffer(nowMs);
        }

        Xunit.Assert.Equal(7, transport.Added.Count);
        Xunit.Assert.Equal(6, transport.Removed.Count);
        var currentGeneration = transport.LatestGeneration(7);
        var currentOffer = sender.Sent.Last(message => message.Type == SignalMsgType.Offer);
        Xunit.Assert.True(SignalPayload.TryReadScopedSdp(
            currentOffer.Payload,
            out _,
            out var currentNegotiation,
            out _,
            out _));

        manager.OnSignal(
            7,
            SignalMsgType.Answer,
            ScopedSdp(currentNegotiation, "answer", SdpText("RECOVERED_ANSWER")),
            185100);
        manager.OnPeerConnected(7, currentGeneration);

        Xunit.Assert.Equal(PeerState.Established, StateOf(manager, 7));
        manager.Tick(245000);
        Xunit.Assert.Equal(7, transport.Added.Count);
    }

    [Fact]
    public void AnswererRequestsRestartThenAppliesTheRemoteOfferInPlace()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(7, transport, sender, relayAvailable: () => true);

        manager.OnSignal(3, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnSignal(3, SignalMsgType.Offer, ScopedSdp(42, "offer", SdpText("INITIAL_OFFER")), 1100);
        var generation = transport.LatestGeneration(3);
        manager.OnLocalSdp(3, generation, "answer", SdpText("INITIAL_ANSWER"), 1200);
        manager.OnPeerConnected(3, generation);
        transport.Added.Clear();
        transport.Removed.Clear();
        transport.RemoteSdp.Clear();
        transport.IceRestarts.Clear();
        sender.Sent.Clear();

        Xunit.Assert.Equal(1, manager.RestartIceAfterNetworkChange(5000));

        Xunit.Assert.Empty(transport.IceRestarts);
        Xunit.Assert.Contains(sender.Sent, message => message.Type == SignalMsgType.IceRestartRequest);
        Xunit.Assert.Equal(PeerState.Established, StateOf(manager, 3));

        manager.OnSignal(3, SignalMsgType.IceRestartOffer, ScopedSdp(43, "offer", SdpText("RESTART_OFFER")), 6000);

        Xunit.Assert.Equal(new[] { (3, false, false) }, transport.IceRestarts);
        Xunit.Assert.Empty(transport.Added);
        Xunit.Assert.Empty(transport.Removed);
        Xunit.Assert.Contains(transport.RemoteSdp, item => item == (3, "offer", SdpText("RESTART_OFFER")));
        Xunit.Assert.Equal(PeerState.Answering, StateOf(manager, 3));
    }

    [Fact]
    public void AnswererFallsBackWhenTheRequestedRestartOfferNeverArrives()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(7, transport, sender);

        manager.OnSignal(3, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnSignal(3, SignalMsgType.Offer, ScopedSdp(42, "offer", SdpText("INITIAL_OFFER")), 1100);
        var generation = transport.LatestGeneration(3);
        manager.OnLocalSdp(3, generation, "answer", SdpText("INITIAL_ANSWER"), 1200);
        manager.OnPeerConnected(3, generation);
        transport.Added.Clear();
        transport.Removed.Clear();
        sender.Sent.Clear();

        Xunit.Assert.Equal(1, manager.RestartIceAfterNetworkChange(5000));
        manager.OnPeerConnectionLost(3, generation, 5100);

        manager.Tick(9999);
        Xunit.Assert.Empty(transport.Removed);
        Xunit.Assert.Equal(PeerState.Established, StateOf(manager, 3));

        manager.Tick(10000);

        Xunit.Assert.Equal(new[] { 3 }, transport.Removed);
        Xunit.Assert.Empty(transport.Added);
        Xunit.Assert.Contains(sender.Sent, message => message.Type == SignalMsgType.Restart);
        Xunit.Assert.Equal(PeerState.Greeted, StateOf(manager, 3));
    }

    [Fact]
    public void RemoteRestartRequestMakesTheOffererRestartInPlace()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);

        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        var generation = transport.LatestGeneration(7);
        manager.OnLocalSdp(7, generation, "offer", SdpText("INITIAL_OFFER"), 1100);
        var initialOffer = sender.Sent.Last(message => message.Type == SignalMsgType.Offer);
        Xunit.Assert.True(SignalPayload.TryReadScopedSdp(initialOffer.Payload, out _, out var negotiation, out _, out _));
        manager.OnSignal(7, SignalMsgType.Answer, ScopedSdp(negotiation, "answer", SdpText("INITIAL_ANSWER")), 1200);
        manager.OnPeerConnected(7, generation);
        transport.IceRestarts.Clear();
        transport.Added.Clear();
        transport.Removed.Clear();

        manager.OnSignal(7, SignalMsgType.IceRestartRequest, ScopedControl(negotiation), 5000);

        Xunit.Assert.Equal(new[] { (7, false, true) }, transport.IceRestarts);
        Xunit.Assert.Empty(transport.Added);
        Xunit.Assert.Empty(transport.Removed);
        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));
    }


    [Fact]
    public void FailedNativeIceRestartFallsBackToPeerRecreation()
    {
        var transport = new MockTransport
        {
            TryRestartIce = (_, _, _) => false
        };
        var manager = new PeerSessionManager(3, transport, new MockSender());

        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnPeerConnected(7, transport.LatestGeneration(7));
        transport.Added.Clear();
        transport.AddedRelayOnly.Clear();
        transport.Removed.Clear();

        Xunit.Assert.Equal(1, manager.RestartIceAfterNetworkChange(5000));

        Xunit.Assert.Equal(new[] { (7, false, true) }, transport.IceRestarts);
        Xunit.Assert.Equal(new[] { 7 }, transport.Removed);
        Xunit.Assert.Equal(new[] { 7 }, transport.Added);
        Xunit.Assert.Equal(new[] { false }, transport.AddedRelayOnly);
        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));
    }

    [Fact]
    public void RemoteRelayRequestWaitsForCredentialsWithoutTearingDownDirectPeer()
    {
        var relayAvailable = false;
        var requested = new List<int>();
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(
            3,
            transport,
            sender,
            relayAvailable: () => relayAvailable,
            requestRelay: requested.Add);

        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnLocalSdp(7, transport.LatestGeneration(7), "offer", SdpText("initial"), 1100);
        var offer = sender.Sent.Last(message => message.Type == SignalMsgType.Offer);
        Xunit.Assert.True(SignalPayload.TryReadScopedSdp(offer.Payload, out _, out var negotiationId, out _, out _));
        manager.OnPeerConnected(7, transport.AddedGenerations.Last());
        transport.Added.Clear();
        transport.AddedRelayOnly.Clear();
        transport.Removed.Clear();

        manager.OnSignal(7, SignalMsgType.IceMode, ScopedIceMode(negotiationId, true), 5000);

        Xunit.Assert.Equal(new[] { 7 }, requested);
        Xunit.Assert.Empty(transport.Removed);
        Xunit.Assert.Empty(transport.Added);
        Xunit.Assert.Equal(PeerState.Established, StateOf(manager, 7));

        relayAvailable = true;
        manager.EscalatePeer(7, 6000);

        Xunit.Assert.Equal(new[] { 7 }, transport.Removed);
        Xunit.Assert.Equal(new[] { 7 }, transport.Added);
        Xunit.Assert.Equal(new[] { false }, transport.AddedRelayOnly);
    }

    [Fact]
    public void AuthenticatedRemoteSessionReplacementCancelsPredecessorRelayIntentAndThrottle()
    {
        const long firstSession = 0x1111;
        const long replacementSession = 0x2222;
        var relayAvailable = false;
        var requested = new List<int>();
        var transport = new MockTransport();
        var manager = new PeerSessionManager(
            3,
            transport,
            new MockSender(),
            relayAvailable: () => relayAvailable,
            requestRelay: requested.Add);

        manager.OnSignal(
            7,
            SignalMsgType.Hello,
            SignalPayload.Hello(
                PeerSessionManager.ProtocolVersion,
                PeerSessionManager.MinCompatibleVersion,
                firstSession),
            1000);
        var predecessorGeneration = transport.LatestGeneration(7);
        manager.OnPeerConnected(7, predecessorGeneration);
        manager.OnPeerConnectionLost(7, predecessorGeneration, 5000);
        Xunit.Assert.Equal(new[] { 7 }, requested);

        manager.OnSignal(
            7,
            SignalMsgType.Hello,
            SignalPayload.Hello(
                PeerSessionManager.ProtocolVersion,
                PeerSessionManager.MinCompatibleVersion,
                replacementSession),
            6000);
        var replacementGeneration = transport.LatestGeneration(7);
        var addsAfterReplacement = transport.Added.Count;
        var removesAfterReplacement = transport.Removed.Count;

        relayAvailable = true;
        Xunit.Assert.False(manager.EscalatePeer(7, 7000));
        Xunit.Assert.Equal(addsAfterReplacement, transport.Added.Count);
        Xunit.Assert.Equal(removesAfterReplacement, transport.Removed.Count);
        Xunit.Assert.Equal(replacementGeneration, transport.LatestGeneration(7));

        relayAvailable = false;
        manager.OnPeerConnectionLost(7, replacementGeneration, 9000);
        Xunit.Assert.Equal(new[] { 7, 7 }, requested);
    }

    [Fact]
    public void RefreshRecreatesOnlyRelayPeers()
    {
        var relayAvailable = false;
        var transport = new MockTransport();
        var manager = new PeerSessionManager(3, transport, new MockSender(), relayAvailable: () => relayAvailable);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnSignal(9, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnPeerConnected(7, transport.AddedGenerations[0]);
        manager.OnPeerConnected(9, transport.AddedGenerations[1]);
        relayAvailable = true;
        manager.RequestRelayForPeer(7, 5000);
        manager.OnPeerConnected(7, transport.AddedGenerations.Last());
        transport.Added.Clear();
        transport.Removed.Clear();

        var count = manager.RefreshRelayPeers(9000);

        Xunit.Assert.Equal(1, count);
        Xunit.Assert.Equal(new[] { 7 }, transport.Removed);
        Xunit.Assert.Equal(new[] { 7 }, transport.Added);
        Xunit.Assert.DoesNotContain(9, transport.Removed);
    }

    [Fact]
    public void StaleNativeGenerationCannotSignalOrChangeReplacementPeer()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender, relayAvailable: () => true);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        var directGeneration = transport.LatestGeneration(7);

        manager.RequestRelayForPeer(7, 5000);
        var relayGeneration = transport.LatestGeneration(7);
        Xunit.Assert.NotEqual(directGeneration, relayGeneration);
        sender.Sent.Clear();
        var addedBefore = transport.Added.Count;
        var removedBefore = transport.Removed.Count;

        manager.OnLocalSdp(7, directGeneration, "offer", SdpText("STALE_SDP"));
        manager.OnLocalCandidate(7, directGeneration, IceText("STALE_CANDIDATE"));
        manager.OnPeerConnected(7, directGeneration);
        manager.OnPeerConnectionDegraded(7, directGeneration, 8000);
        manager.OnPeerConnectionLost(7, directGeneration, 9000);

        Xunit.Assert.Empty(sender.Sent);
        Xunit.Assert.Equal(addedBefore, transport.Added.Count);
        Xunit.Assert.Equal(removedBefore, transport.Removed.Count);
        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));

        manager.OnLocalSdp(7, relayGeneration, "offer", SdpText("CURRENT_SDP"));
        manager.OnLocalCandidate(7, relayGeneration, IceText("CURRENT_CANDIDATE"));
        manager.OnPeerConnected(7, relayGeneration);

        Xunit.Assert.Contains(sender.Sent, m => m.Type == SignalMsgType.Offer);
        Xunit.Assert.Contains(sender.Sent, m => m.Type == SignalMsgType.Candidate);
        Xunit.Assert.Equal(PeerState.Established, StateOf(manager, 7));
    }

    [Fact]
    public void LeaveAndRejoinUsesANewGeneration()
    {
        var transport = new MockTransport();
        var manager = new PeerSessionManager(3, transport, new MockSender());
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        var firstGeneration = transport.LatestGeneration(7);

        manager.OnPlayerLeft(7);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 5000);
        var secondGeneration = transport.LatestGeneration(7);

        Xunit.Assert.NotEqual(firstGeneration, secondGeneration);
        manager.OnPeerConnected(7, firstGeneration);
        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));
        manager.OnPeerConnected(7, secondGeneration);
        Xunit.Assert.Equal(PeerState.Established, StateOf(manager, 7));
    }

    [Fact]
    public void ReusedHelperHandoffCannotCollideWithPreviousManagerGeneration()
    {
        var oldTransport = new MockTransport();
        var oldManager = new PeerSessionManager(3, oldTransport, new MockSender());
        oldManager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        var delayedOldGeneration = oldTransport.LatestGeneration(7);

        var newTransport = new MockTransport();
        var newManager = new PeerSessionManager(3, newTransport, new MockSender());
        newManager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 2000);
        var newGeneration = newTransport.LatestGeneration(7);

        Xunit.Assert.NotEqual(delayedOldGeneration, newGeneration);
        newManager.OnPeerConnectionLost(7, delayedOldGeneration, 3000);
        Xunit.Assert.Equal(PeerState.Offering, StateOf(newManager, 7));

        newManager.OnPeerConnected(7, newGeneration);
        Xunit.Assert.Equal(PeerState.Established, StateOf(newManager, 7));
    }

    [Fact]
    public void ReplacedManagerUsesANewProcessWideNegotiationId()
    {
        var oldTransport = new MockTransport();
        var oldSender = new MockSender();
        var oldManager = new PeerSessionManager(3, oldTransport, oldSender);
        oldManager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        oldManager.OnLocalSdp(7, oldTransport.LatestGeneration(7), "offer", SdpText("OLD_OFFER"));
        var oldOffer = oldSender.Sent.Last(message => message.Type == SignalMsgType.Offer);
        Xunit.Assert.True(SignalPayload.TryReadScopedSdp(oldOffer.Payload, out _, out var oldNegotiationId, out _, out _));

        var newTransport = new MockTransport();
        var newSender = new MockSender();
        var newManager = new PeerSessionManager(3, newTransport, newSender);
        newManager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 2000);
        newManager.OnLocalSdp(7, newTransport.LatestGeneration(7), "offer", SdpText("NEW_OFFER"));
        var newOffer = newSender.Sent.Last(message => message.Type == SignalMsgType.Offer);
        Xunit.Assert.True(SignalPayload.TryReadScopedSdp(newOffer.Payload, out _, out var newNegotiationId, out _, out _));

        Xunit.Assert.True(newNegotiationId > oldNegotiationId);
    }

    [Fact]
    public void RelayCredentialRefreshKeepsRecoveredDirectPeerUntilTheNextAutomaticRecovery()
    {
        var relayAvailable = true;
        var requested = new List<int>();
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(
            3,
            transport,
            sender,
            relayAvailable: () => relayAvailable,
            requestRelay: requested.Add);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        manager.RequestRelayForPeer(7, 5000);
        var relayGeneration = transport.LatestGeneration(7);
        manager.OnPeerConnected(7, relayGeneration);
        transport.Added.Clear();
        transport.AddedGenerations.Clear();
        transport.AddedRelayOnly.Clear();
        transport.Removed.Clear();
        sender.Sent.Clear();

        relayAvailable = false;
        manager.OnPeerConnectionLost(7, relayGeneration, 9000);

        Xunit.Assert.Equal(new[] { 7 }, requested);
        Xunit.Assert.Empty(transport.Removed);
        Xunit.Assert.Empty(transport.Added);
        Xunit.Assert.Equal(new[] { (7, false, true) }, transport.IceRestarts);
        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));
        Xunit.Assert.False(manager.IsPeerEstablished(7));
        Xunit.Assert.Equal(0, manager.EstablishedPeerCount);
        Xunit.Assert.True(manager.HasActiveNegotiation(9000));
        manager.OnPeerConnected(7, relayGeneration);
        Xunit.Assert.Equal(PeerState.Established, StateOf(manager, 7));
        Xunit.Assert.DoesNotContain(sender.Sent, m => m.Type == SignalMsgType.IceMode);

        relayAvailable = true;
        Xunit.Assert.False(manager.EscalatePeer(7, 15000));
        Xunit.Assert.Empty(transport.Removed);
        Xunit.Assert.Empty(transport.Added);

        manager.OnPeerConnectionLost(7, relayGeneration, 18000);

        Xunit.Assert.Equal(new[] { 7 }, transport.Removed);
        Xunit.Assert.Equal(new[] { 7 }, transport.Added);
        Xunit.Assert.Equal(new[] { false }, transport.AddedRelayOnly);
        Xunit.Assert.NotEqual(relayGeneration, transport.AddedGenerations.Single());
    }

    [Fact]
    public void HealthQueriesAndTargetedRecoveryReflectHandshakeState()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);
        manager.OnPlayerJoined(7, 1000);
        manager.OnSignal(9, SignalMsgType.Hello, CompatHello(), 1000);

        Xunit.Assert.False(manager.IsCompatiblePeer(7));
        Xunit.Assert.True(manager.IsCompatiblePeer(9));
        Xunit.Assert.False(manager.IsPeerEstablished(9));
        Xunit.Assert.Equal(1, manager.CompatiblePeerCount);
        Xunit.Assert.Equal(0, manager.EstablishedPeerCount);

        var hellosBefore = HelloCount(sender);
        Xunit.Assert.True(manager.TryRecoverPeer(7, 5000));
        Xunit.Assert.Equal(hellosBefore + 1, HelloCount(sender));
        Xunit.Assert.False(manager.TryRecoverPeer(7, 12_999));
        Xunit.Assert.Equal(hellosBefore + 1, HelloCount(sender));
        Xunit.Assert.True(manager.TryRecoverPeer(7, 13_000));
        Xunit.Assert.Equal(hellosBefore + 2, HelloCount(sender));

        var firstGeneration = transport.LatestGeneration(9);
        Xunit.Assert.True(manager.TryRecoverPeer(9, 5000));
        Xunit.Assert.Contains(9, transport.Removed);
        Xunit.Assert.NotEqual(firstGeneration, transport.LatestGeneration(9));

        var generation = transport.LatestGeneration(9);
        manager.OnPeerConnected(9, generation);
        Xunit.Assert.True(manager.IsPeerEstablished(9));
        Xunit.Assert.Equal(1, manager.EstablishedPeerCount);
        Xunit.Assert.False(manager.TryRecoverPeer(9, 10000));

        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 11000);
        Xunit.Assert.Equal(2, manager.CompatiblePeerCount);
    }

    [Fact]
    public void DelayedAnswerAndCandidateCannotCrossNegotiations()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender, relayAvailable: () => true);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);

        var directGeneration = transport.LatestGeneration(7);
        manager.OnLocalSdp(7, directGeneration, "offer", SdpText("DIRECT_OFFER"));
        var directOffer = sender.Sent.Last(m => m.Type == SignalMsgType.Offer).Payload;
        Xunit.Assert.True(SignalPayload.TryReadScopedSdp(directOffer, out _, out var directNegotiation,
        out _,
        out _));

        manager.RequestRelayForPeer(7, 5000);
        var relayGeneration = transport.LatestGeneration(7);
        manager.OnLocalSdp(7, relayGeneration, "offer", SdpText("RELAY_OFFER"));
        var relayOffer = sender.Sent.Last(m => m.Type == SignalMsgType.Offer).Payload;
        Xunit.Assert.True(SignalPayload.TryReadScopedSdp(relayOffer, out _, out var relayNegotiation,
        out _,
        out _));
        Xunit.Assert.True(relayNegotiation > directNegotiation);

        manager.OnSignal(
            7,
            SignalMsgType.Answer,
            ScopedSdp(directNegotiation, "answer", SdpText("STALE_ANSWER")),
            6000);
        manager.OnSignal(
            7,
            SignalMsgType.Candidate,
            ScopedCandidate(directNegotiation, IceText("STALE_CANDIDATE")),
            6000);

        Xunit.Assert.Empty(transport.RemoteSdp);
        Xunit.Assert.Empty(transport.Candidates);
        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));

        manager.OnSignal(
            7,
            SignalMsgType.Answer,
            ScopedSdp(relayNegotiation, "answer", SdpText("CURRENT_ANSWER")),
            7000);
        manager.OnSignal(
            7,
            SignalMsgType.Candidate,
            ScopedCandidate(relayNegotiation, IceText("CURRENT_CANDIDATE")),
            7000);

        Xunit.Assert.Equal(new[] { (7, "answer", SdpText("CURRENT_ANSWER")) }, transport.RemoteSdp);
        Xunit.Assert.Equal(new[] { (7, IceText("CURRENT_CANDIDATE")) }, transport.Candidates);
    }

    [Fact]
    public void DelayedOfferCannotReplaceNewerAnswererNegotiation()
    {
        var transport = new MockTransport();
        var manager = new PeerSessionManager(7, transport, new MockSender());
        manager.OnSignal(3, SignalMsgType.Hello, CompatHello(), 1000);

        manager.OnSignal(3, SignalMsgType.Offer, ScopedSdp(10, "offer", SdpText("first")), 2000);
        manager.OnSignal(3, SignalMsgType.Offer, ScopedSdp(11, "offer", SdpText("current")), 3000);
        var addCount = transport.Added.Count;
        var removeCount = transport.Removed.Count;

        manager.OnSignal(3, SignalMsgType.Offer, ScopedSdp(10, "offer", SdpText("stale")), 4000);
        manager.OnSignal(3, SignalMsgType.Candidate, ScopedCandidate(10, IceText("STALE")), 4000);
        manager.OnSignal(3, SignalMsgType.Candidate, ScopedCandidate(11, IceText("CURRENT")), 4000);

        Xunit.Assert.Equal(addCount, transport.Added.Count);
        Xunit.Assert.Equal(removeCount, transport.Removed.Count);
        Xunit.Assert.DoesNotContain(transport.RemoteSdp, item => item.Sdp == SdpText("stale"));
        Xunit.Assert.Equal(new[] { (3, IceText("CURRENT")) }, transport.Candidates);
    }

    [Fact]
    public void RelayAnswererFailureRequestsFreshOffer()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(7, transport, sender, relayAvailable: () => true);
        manager.OnSignal(3, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnSignal(3, SignalMsgType.Offer, ScopedSdp(1, "offer", SdpText("DIRECT")), 2000);
        manager.RequestRelayForPeer(3, 6000);
        var relayGeneration = transport.LatestGeneration(3);
        manager.OnSignal(3, SignalMsgType.Offer, ScopedSdp(2, "offer", SdpText("RELAY")), 7000);
        relayGeneration = transport.LatestGeneration(3);
        manager.OnPeerConnected(3, relayGeneration);
        sender.Sent.Clear();

        manager.OnPeerConnectionLost(3, relayGeneration, 11000);

        Xunit.Assert.Contains(sender.Sent, message => message.Type == SignalMsgType.IceRestartRequest);
        Xunit.Assert.Equal(PeerState.Established, StateOf(manager, 3));
    }

    [Fact]
    public void RestartSignalReoffersOnlyForEstablishedOfferer()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        var generation = transport.LatestGeneration(7);
        manager.OnLocalSdp(7, generation, "offer", SdpText("LOCAL_OFFER"));
        var offer = sender.Sent.Last(message => message.Type == SignalMsgType.Offer);
        Xunit.Assert.True(SignalPayload.TryReadScopedSdp(offer.Payload, out _, out var negotiationId, out _, out _));
        manager.OnPeerConnected(7, generation);
        var addsBefore = transport.Added.Count;

        manager.OnSignal(7, SignalMsgType.Restart, new byte[] { 1 }, 5000);
        Xunit.Assert.Equal(addsBefore, transport.Added.Count);

        manager.OnSignal(7, SignalMsgType.Restart, ScopedControl(negotiationId), 5000);
        Xunit.Assert.Equal(addsBefore + 1, transport.Added.Count);
        Xunit.Assert.Contains(7, transport.Removed);
        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));
    }

    [Fact]
    public void StaleScopedByeAndRestartCannotDisturbCurrentNegotiation()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender, relayAvailable: () => true);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);

        var directGeneration = transport.LatestGeneration(7);
        manager.OnLocalSdp(7, directGeneration, "offer", SdpText("DIRECT_OFFER"), 1100);
        var directOffer = sender.Sent.Last(message => message.Type == SignalMsgType.Offer);
        Xunit.Assert.True(SignalPayload.TryReadScopedSdp(directOffer.Payload, out _, out var staleNegotiation, out _, out _));

        manager.RequestRelayForPeer(7, 5000);
        var currentGeneration = transport.LatestGeneration(7);
        manager.OnLocalSdp(7, currentGeneration, "offer", SdpText("CURRENT_OFFER"), 5100);
        var currentOffer = sender.Sent.Last(message => message.Type == SignalMsgType.Offer);
        Xunit.Assert.True(SignalPayload.TryReadScopedSdp(currentOffer.Payload, out _, out var currentNegotiation, out _, out _));
        Xunit.Assert.True(currentNegotiation > staleNegotiation);
        manager.OnPeerConnected(7, currentGeneration);
        var addsBefore = transport.Added.Count;

        manager.OnSignal(7, SignalMsgType.Restart, ScopedControl(staleNegotiation), 9000);
        manager.OnSignal(7, SignalMsgType.Bye, ScopedControl(staleNegotiation), 9000);
        manager.OnSignal(7, SignalMsgType.IceMode, ScopedIceMode(staleNegotiation, false), 9000);

        Xunit.Assert.Equal(addsBefore, transport.Added.Count);
        Xunit.Assert.Equal(PeerState.Established, StateOf(manager, 7));
        Xunit.Assert.All(transport.AddedRelayOnly, relayOnly => Xunit.Assert.False(relayOnly));

        manager.OnSignal(7, SignalMsgType.Restart, ScopedControl(currentNegotiation), 9000);
        Xunit.Assert.Equal(addsBefore + 1, transport.Added.Count);
        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));
    }


    [Fact]
    public void DelayedHelloFromRetiredRemoteSessionCannotRollBackReplacement()
    {
        const long firstSession = 0x1111;
        const long replacementSession = 0x2222;
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);

        manager.OnSignal(
            7,
            SignalMsgType.Hello,
            SignalPayload.Hello(PeerSessionManager.ProtocolVersion, PeerSessionManager.MinCompatibleVersion, firstSession),
            1000);
        manager.OnPeerConnected(7, transport.LatestGeneration(7));
        manager.OnSignal(
            7,
            SignalMsgType.Hello,
            SignalPayload.Hello(PeerSessionManager.ProtocolVersion, PeerSessionManager.MinCompatibleVersion, replacementSession),
            4000);

        var addsAfterReplacement = transport.Added.Count;
        var removesAfterReplacement = transport.Removed.Count;
        var signalsAfterReplacement = sender.Sent.Count;
        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));

        manager.OnSignal(
            7,
            SignalMsgType.Hello,
            SignalPayload.Hello(PeerSessionManager.ProtocolVersion, PeerSessionManager.MinCompatibleVersion, firstSession),
            5000);

        Xunit.Assert.Equal(addsAfterReplacement, transport.Added.Count);
        Xunit.Assert.Equal(removesAfterReplacement, transport.Removed.Count);
        Xunit.Assert.Equal(signalsAfterReplacement, sender.Sent.Count);
        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));
    }

    [Fact]
    public void SdpAndCandidatesFromReplacedRemoteSessionAreRejected()
    {
        const long firstSession = 0x1111;
        const long replacementSession = 0x2222;
        var transport = new MockTransport();
        var manager = new PeerSessionManager(7, transport, new MockSender());

        manager.OnSignal(
            3,
            SignalMsgType.Hello,
            SignalPayload.Hello(PeerSessionManager.ProtocolVersion, PeerSessionManager.MinCompatibleVersion, firstSession),
            1000);
        manager.OnSignal(
            3,
            SignalMsgType.Offer,
            SignalPayload.Sdp(firstSession, 10, "offer", SdpText("FIRST_OFFER")),
            1100);
        manager.OnSignal(
            3,
            SignalMsgType.Hello,
            SignalPayload.Hello(PeerSessionManager.ProtocolVersion, PeerSessionManager.MinCompatibleVersion, replacementSession),
            4000);
        transport.RemoteSdp.Clear();
        transport.Candidates.Clear();
        var addsAfterReplacement = transport.Added.Count;

        manager.OnSignal(
            3,
            SignalMsgType.Offer,
            SignalPayload.Sdp(firstSession, 1, "offer", SdpText("STALE_OFFER")),
            4100);
        manager.OnSignal(
            3,
            SignalMsgType.Candidate,
            SignalPayload.Candidate(firstSession, 1, IceText("STALE_CANDIDATE")),
            4100);

        Xunit.Assert.Empty(transport.RemoteSdp);
        Xunit.Assert.Empty(transport.Candidates);
        Xunit.Assert.Equal(addsAfterReplacement, transport.Added.Count);

        manager.OnSignal(
            3,
            SignalMsgType.Offer,
            SignalPayload.Sdp(replacementSession, 1, "offer", SdpText("FRESH_OFFER")),
            4200);
        manager.OnSignal(
            3,
            SignalMsgType.Candidate,
            SignalPayload.Candidate(replacementSession, 1, IceText("FRESH_CANDIDATE")),
            4200);

        Xunit.Assert.Equal(new[] { (3, "offer", SdpText("FRESH_OFFER")) }, transport.RemoteSdp);
        Xunit.Assert.Equal(new[] { (3, IceText("FRESH_CANDIDATE")) }, transport.Candidates);
        Xunit.Assert.Equal(addsAfterReplacement + 1, transport.Added.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedReplacementHelloAcknowledgementRetriesBeforeRebootstrap(bool relayAvailable)
    {
        const long firstSession = 0x1111;
        const long replacementSession = 0x2222;
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender, relayAvailable: () => relayAvailable);
        manager.OnSignal(
            7,
            SignalMsgType.Hello,
            SignalPayload.Hello(PeerSessionManager.ProtocolVersion, PeerSessionManager.MinCompatibleVersion, firstSession),
            1000);
        manager.OnPeerConnected(7, transport.LatestGeneration(7));
        if (!relayAvailable)
        {
            manager.RequestRelayForPeer(7, 3100);
            relayAvailable = true;
        }
        var failNextHello = true;
        sender.TrySend = (_, type, _) =>
        {
            if (type != SignalMsgType.Hello || !failNextHello) return true;
            failNextHello = false;
            return false;
        };
        var addsBeforeReplacement = transport.Added.Count;
        var removesBeforeReplacement = transport.Removed.Count;

        manager.OnSignal(
            7,
            SignalMsgType.Hello,
            SignalPayload.Hello(PeerSessionManager.ProtocolVersion, PeerSessionManager.MinCompatibleVersion, replacementSession),
            4000);

        Xunit.Assert.False(failNextHello);
        Xunit.Assert.Equal(PeerState.Established, StateOf(manager, 7));
        Xunit.Assert.Equal(addsBeforeReplacement, transport.Added.Count);
        Xunit.Assert.Equal(removesBeforeReplacement, transport.Removed.Count);

        manager.OnPeerConnectionLost(7, transport.LatestGeneration(7), 4100);
        Xunit.Assert.Equal(0, manager.RestartIceAfterNetworkChange(4200));
        Xunit.Assert.False(manager.EscalatePeer(7, 4250));
        Xunit.Assert.Equal(0, manager.RefreshRelayPeers(4275));
        manager.RebuildAll(4300);
        manager.RequestRelayForPeer(7, 4350);
        Xunit.Assert.Empty(transport.IceRestarts);
        Xunit.Assert.Equal(PeerState.Established, StateOf(manager, 7));
        manager.Tick(4499);
        Xunit.Assert.Equal(addsBeforeReplacement, transport.Added.Count);
        manager.Tick(4500);

        Xunit.Assert.Equal(addsBeforeReplacement + 1, transport.Added.Count);
        Xunit.Assert.Equal(removesBeforeReplacement + 1, transport.Removed.Count);
        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));
    }

    [Theory]
    [InlineData(6, 6)]
    [InlineData(7, 7)]
    [InlineData(99, 99)]
    public void IncompatiblePeerIsQuiescedUntilACompatibleHelloArrives(int protocol, int minimum)
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender, relayAvailable: () => true);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnPeerConnected(7, transport.LatestGeneration(7));

        manager.OnSignal(7, SignalMsgType.Hello, SignalPayload.Hello(protocol, minimum, 0x9999), 2000);
        var addsAfterQuiesce = transport.Added.Count;
        var removesAfterQuiesce = transport.Removed.Count;
        var signalsAfterQuiesce = sender.Sent.Count;

        manager.RequestRelayForPeer(7, 5000);
        manager.RebuildAll(nowMs: 5000);
        Xunit.Assert.Equal(0, manager.RefreshRelayPeers(5000));
        Xunit.Assert.False(manager.TryRecoverPeer(7, 5000));
        manager.Tick(20000);

        Xunit.Assert.Equal(addsAfterQuiesce, transport.Added.Count);
        Xunit.Assert.Equal(removesAfterQuiesce, transport.Removed.Count);
        Xunit.Assert.Equal(signalsAfterQuiesce, sender.Sent.Count);
        Xunit.Assert.True(manager.IsPeerIncompatible(7));
        manager.OnSignal(7, SignalMsgType.Hello, SignalPayload.Hello(6, 6, 0xAAAA), 20250);
        Xunit.Assert.Equal(addsAfterQuiesce, transport.Added.Count);
        Xunit.Assert.Equal(removesAfterQuiesce, transport.Removed.Count);
        Xunit.Assert.Equal(signalsAfterQuiesce, sender.Sent.Count);
        Xunit.Assert.True(manager.IsPeerIncompatible(7));

        // Incompatible replacements retire the previous compatible session.
        // A delayed Hello from that predecessor cannot revive it.
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 20500);
        Xunit.Assert.Equal(addsAfterQuiesce, transport.Added.Count);
        Xunit.Assert.Equal(removesAfterQuiesce, transport.Removed.Count);
        Xunit.Assert.Equal(signalsAfterQuiesce, sender.Sent.Count);

        manager.OnSignal(
            7,
            SignalMsgType.Hello,
            SignalPayload.Hello(
                PeerSessionManager.ProtocolVersion,
                PeerSessionManager.MinCompatibleVersion,
                TestRemoteSessionId + 1),
            21000);

        Xunit.Assert.Equal(addsAfterQuiesce + 1, transport.Added.Count);
        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));
    }

    [Fact]
    public void DelayedSessionTrafficDoesNotTurnAPendingLeaveIntoARejoin()
    {
        var remove = false;
        var transport = new MockTransport { TryRemovePeer = _ => remove };
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnPlayerLeft(7);
        sender.Sent.Clear();
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1100);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello()[..8], 1100);
        manager.OnSignal(7, SignalMsgType.Candidate, ScopedCandidate(1, IceText("old")), 1100);
        remove = true;
        manager.Tick(1600);
        Assert.Empty(sender.Sent);
        Assert.False(manager.TryGetPeerState(7, out _));

        manager.OnPlayerJoined(7, 2000);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 2100);
        Assert.Equal(PeerState.Offering, StateOf(manager, 7));
    }

    [Fact]
    public void FailedDropRemovalBlocksRejoinUntilRetrySucceeds()
    {
        var removeAttempts = 0;
        var transport = new MockTransport
        {
            TryRemovePeer = _ => ++removeAttempts > 1
        };
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        var addsBeforeLeave = transport.Added.Count;

        manager.OnPlayerLeft(7);
        Xunit.Assert.Equal(1, removeAttempts);
        Xunit.Assert.False(manager.TryGetPeerState(7, out _));
        sender.Sent.Clear();

        manager.OnPlayerJoined(7, 2000);
        Xunit.Assert.Empty(sender.Sent);
        Xunit.Assert.Equal(addsBeforeLeave, transport.Added.Count);

        manager.Tick(2500);
        Xunit.Assert.Equal(2, removeAttempts);
        Xunit.Assert.Contains(sender.Sent, message => message.Type == SignalMsgType.Hello);
        Xunit.Assert.Equal(addsBeforeLeave, transport.Added.Count);

        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 2600);
        Xunit.Assert.Equal(addsBeforeLeave + 1, transport.Added.Count);
    }

    [Fact]
    public void FailedReinitiateRemovalMustSucceedBeforeReplacementAdd()
    {
        var removeAttempts = 0;
        var relayAvailable = false;
        var transport = new MockTransport
        {
            TryRemovePeer = _ => ++removeAttempts > 1
        };
        var manager = new PeerSessionManager(
            3,
            transport,
            new MockSender(),
            relayAvailable: () => relayAvailable);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnPeerConnected(7, transport.LatestGeneration(7));
        var addsBeforeReinitiate = transport.Added.Count;

        relayAvailable = true;
        manager.RequestRelayForPeer(7, 5000);

        Xunit.Assert.Equal(1, removeAttempts);
        Xunit.Assert.Equal(addsBeforeReinitiate, transport.Added.Count);
        Xunit.Assert.Equal(PeerState.Greeted, StateOf(manager, 7));
        manager.Tick(5499);
        Xunit.Assert.Equal(addsBeforeReinitiate, transport.Added.Count);

        manager.Tick(5500);

        Xunit.Assert.Equal(2, removeAttempts);
        Xunit.Assert.Equal(addsBeforeReinitiate + 1, transport.Added.Count);
        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));
    }

    [Fact]
    public void RemoteCandidateRetryPreservesFifoAfterFirstTransportFailure()
    {
        var failFirstCandidate = true;
        var transport = new MockTransport
        {
            TryAddIceCandidate = (_, _) =>
            {
                if (!failFirstCandidate) return true;
                failFirstCandidate = false;
                return false;
            }
        };
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        var generation = transport.LatestGeneration(7);
        manager.OnLocalSdp(7, generation, "offer", SdpText("LOCAL_OFFER"), 1100);
        var offer = sender.Sent.Last(message => message.Type == SignalMsgType.Offer);
        Xunit.Assert.True(SignalPayload.TryReadScopedSdp(
            offer.Payload,
            out _,
            out var negotiationId,
            out _,
            out _));

        manager.OnSignal(7, SignalMsgType.Answer, ScopedSdp(negotiationId, "answer", SdpText("REMOTE_ANSWER")), 1900);
        manager.OnSignal(7, SignalMsgType.Candidate, ScopedCandidate(negotiationId, IceText("FIRST")), 2000);
        manager.OnSignal(7, SignalMsgType.Candidate, ScopedCandidate(negotiationId, IceText("SECOND")), 2100);

        Xunit.Assert.Equal(new[] { (7, IceText("FIRST")) }, transport.Candidates);
        manager.Tick(2499);
        Xunit.Assert.Equal(new[] { (7, IceText("FIRST")) }, transport.Candidates);

        manager.Tick(2500);

        Xunit.Assert.Equal(
            new[] { (7, IceText("FIRST")), (7, IceText("FIRST")), (7, IceText("SECOND")) },
            transport.Candidates);
    }

    [Fact]
    public void DiagnosticsSnapshotTracksPeerStateAndCandidateFlow()
    {
        var transport = new MockTransport();
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);

        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        var generation = transport.LatestGeneration(7);
        manager.OnLocalSdp(7, generation, "offer", SdpText("LOCAL_OFFER"));
        var offer = sender.Sent.Last(message => message.Type == SignalMsgType.Offer);
        Xunit.Assert.True(SignalPayload.TryReadScopedSdp(offer.Payload, out _, out var negotiationId, out _, out _));
        manager.OnLocalCandidate(7, generation, IceText("LOCAL_CANDIDATE"));
        manager.OnSignal(7, SignalMsgType.Answer, ScopedSdp(negotiationId, "answer", SdpText("REMOTE_ANSWER")), 1900);
        manager.OnSignal(7, SignalMsgType.Candidate, ScopedCandidate(negotiationId, IceText("REMOTE_CANDIDATE")), 2000);
        manager.OnSignal(7, SignalMsgType.Candidate, ScopedCandidate(negotiationId + 1, IceText("STALE_CANDIDATE")), 2000);

        var negotiating = manager.GetDiagnosticsSnapshot();
        Xunit.Assert.Equal(1, negotiating.KnownPeers);
        Xunit.Assert.Equal(1, negotiating.CompatiblePeers);
        Xunit.Assert.Equal(1, negotiating.NegotiatingPeers);
        Xunit.Assert.Equal(0, negotiating.EstablishedPeers);
        Xunit.Assert.Equal(1, negotiating.LocalCandidatesAttempted);
        Xunit.Assert.Equal(2, negotiating.RemoteCandidatesReceived);
        Xunit.Assert.Equal(1, negotiating.RemoteCandidatesForwarded);
        Xunit.Assert.Equal(1, negotiating.RejectedCandidates);
        Xunit.Assert.Contains("7:Connected/", negotiating.PeerStates);
        Xunit.Assert.Contains("candAttempts1-rx2-forwarded1-rejected1", negotiating.PeerStates);

        manager.OnPeerConnected(7, generation);

        var established = manager.GetDiagnosticsSnapshot();
        Xunit.Assert.Equal(0, established.NegotiatingPeers);
        Xunit.Assert.Equal(1, established.EstablishedPeers);
        Xunit.Assert.Contains("7:Established/", established.PeerStates);
    }
    [Fact]
    public void NativeAcknowledgementsGateSdpAndCandidatesUntilApplied()
    {
        var transport = new MockTransport
        {
            RequiresNativeOperationAcknowledgements = true
        };
        var sender = new MockSender();
        var manager = new PeerSessionManager(3, transport, sender);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        var generation = transport.LatestGeneration(7);

        Xunit.Assert.DoesNotContain(sender.Sent, message => message.Type == SignalMsgType.Offer);
        manager.OnNativeOperationApplied(7, generation, "native-peer-added", 1100);
        manager.OnLocalSdp(7, generation, "offer", SdpText("LOCAL_OFFER"), 1200);
        var offer = sender.Sent.Last(message => message.Type == SignalMsgType.Offer);
        Xunit.Assert.True(SignalPayload.TryReadScopedSdp(
            offer.Payload,
            out _,
            out var negotiationId,
            out _,
            out _));

        manager.OnSignal(7, SignalMsgType.Candidate, ScopedCandidate(negotiationId, IceText("REMOTE_CANDIDATE")), 1300);
        Xunit.Assert.Empty(transport.Candidates);
        manager.OnSignal(7, SignalMsgType.Answer, ScopedSdp(negotiationId, "answer", SdpText("REMOTE_ANSWER")), 1400);
        Xunit.Assert.Single(transport.RemoteSdp);
        Xunit.Assert.Empty(transport.Candidates);
        Xunit.Assert.Equal(PeerState.Offering, StateOf(manager, 7));

        manager.OnNativeOperationApplied(7, generation, "native-remote-sdp-applied", 1500);

        Xunit.Assert.Equal(new[] { (7, IceText("REMOTE_CANDIDATE")) }, transport.Candidates);
        Xunit.Assert.Equal(PeerState.Connected, StateOf(manager, 7));
    }

    [Fact]
    public void MissingNativePeerAddAcknowledgementTriggersBoundedRecovery()
    {
        var transport = new MockTransport
        {
            RequiresNativeOperationAcknowledgements = true
        };
        var timeouts = new List<string>();
        var manager = new PeerSessionManager(
            3,
            transport,
            new MockSender(),
            nativeOperationTimeout: timeouts.Add);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);

        Xunit.Assert.True(manager.HasActiveNegotiation(10_999));
        manager.Tick(10_999);
        Xunit.Assert.Empty(timeouts);

        manager.Tick(11_000);
        manager.Tick(12_000);

        Xunit.Assert.Single(timeouts);
        Xunit.Assert.Contains("operation=peer-add", timeouts[0]);
        Xunit.Assert.Contains("client=7", timeouts[0]);
        Xunit.Assert.False(manager.HasActiveNegotiation(12_000));
    }

    [Fact]
    public void NativeOperationProgressExtendsTheSharedWatchdog()
    {
        var transport = new MockTransport
        {
            RequiresNativeOperationAcknowledgements = true
        };
        var timeouts = new List<string>();
        var manager = new PeerSessionManager(
            3,
            transport,
            new MockSender(),
            nativeOperationTimeout: timeouts.Add);
        manager.OnSignal(7, SignalMsgType.Hello, CompatHello(), 1000);
        manager.OnSignal(8, SignalMsgType.Hello, CompatHello(), 1000);

        manager.OnNativeOperationApplied(7, transport.LatestGeneration(7), "native-peer-added", 3500);
        manager.Tick(4_000);
        manager.Tick(13_499);

        Xunit.Assert.Empty(timeouts);
        Xunit.Assert.True(manager.HasActiveNegotiation(13_499));

        manager.Tick(13_500);

        Xunit.Assert.Single(timeouts);
        Xunit.Assert.Contains("operation=peer-add", timeouts[0]);
        Xunit.Assert.Contains("client=8", timeouts[0]);
        Xunit.Assert.Contains("waitMs=12500", timeouts[0]);
        Xunit.Assert.Contains("idleMs=10000", timeouts[0]);
    }

}
