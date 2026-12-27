using System;
using System.Collections.Generic;
using System.Linq;
using VoiceChatPlugin.VoiceChat;
using Xunit;

public sealed class PeerSessionManagerMeshTests
{
    private static string AudioSdp(string name)
        => $"v=0\r\no=- 123 1 IN IP4 127.0.0.1\r\ns={name}\r\nt=0 0\r\nm=audio 9 UDP/TLS/RTP/SAVPF 111\r\na=rtpmap:111 opus/48000/2\r\n";

    private static string Candidate(int id)
        => $"candidate:{id} 1 udp 2122260223 192.0.2.1 5000 typ host";

    private sealed class MeshTransport : IVoiceTransport
    {
        public bool RequiresNativeOperationAcknowledgements => false;
        public readonly List<int> Added = new();
        public readonly List<bool> AddedOfferer = new();
        public readonly List<int> AddedGenerations = new();
        public readonly List<int> Removed = new();
        public readonly List<(int Id, string Type, string Sdp)> RemoteSdp = new();
        public readonly List<(int Id, string Candidate)> Candidates = new();
        public readonly List<(int Id, bool CreateOffer)> IceRestarts = new();

        public bool AddPeer(int clientId, bool isOfferer, int generation)
        {
            Added.Add(clientId);
            AddedOfferer.Add(isOfferer);
            AddedGenerations.Add(generation);
            return true;
        }

        public bool RemovePeer(int clientId, int generation)
        {
            Removed.Add(clientId);
            return true;
        }

        public bool SetRemoteSdp(int clientId, int generation, string sdpType, string sdp)
        {
            RemoteSdp.Add((clientId, sdpType, sdp));
            return true;
        }

        public bool AddIceCandidate(int clientId, int generation, string candidate)
        {
            Candidates.Add((clientId, candidate));
            return true;
        }

        public bool RestartIce(int clientId, int generation, bool createOffer)
        {
            IceRestarts.Add((clientId, createOffer));
            return true;
        }

        public int LatestGeneration(int clientId)
        {
            for (var index = Added.Count - 1; index >= 0; index--)
                if (Added[index] == clientId)
                    return AddedGenerations[index];
            throw new InvalidOperationException($"peer {clientId} has not been added");
        }
    }

    private sealed class MeshSender : ISignalingSender
    {
        public readonly List<(int Target, SignalMsgType Type, byte[] Payload)> Sent = new();
        public Action<int, SignalMsgType, byte[]>? Forward;
        public Func<int, SignalMsgType, byte[], bool>? ShouldDeliver;
        public Func<int, SignalMsgType, bool>? TrySend;

        public bool Send(int targetClientId, SignalMsgType type, byte[] payload)
        {
            Sent.Add((targetClientId, type, payload));
            if (TrySend?.Invoke(targetClientId, type) == false) return false;
            if (ShouldDeliver?.Invoke(targetClientId, type, payload) != false)
                Forward?.Invoke(targetClientId, type, payload);
            return true;
        }
    }

    [Theory]
    [InlineData(10)]
    [InlineData(15)]
    [InlineData(25)]
    public void FullMeshRoutesEveryNegotiationAndSurvivesOneClientRejoin(int clientCount)
    {
        const int leavingClientId = 5;
        var mesh = new Mesh(clientCount);

        mesh.NotifyFullRoster();
        for (var first = 1; first <= clientCount; first++)
        for (var second = first + 1; second <= clientCount; second++)
            mesh.CompletePair(first, second, "INITIAL");

        AssertInitialMesh(mesh, clientCount);

        var originalLeavingTransport = mesh.Transports[leavingClientId];
        var oldGenerations = new Dictionary<(int Local, int Remote), int>();
        foreach (var remoteClientId in mesh.ClientIds.Where(id => id != leavingClientId))
        {
            oldGenerations[(leavingClientId, remoteClientId)] =
                originalLeavingTransport.LatestGeneration(remoteClientId);
            oldGenerations[(remoteClientId, leavingClientId)] =
                mesh.Transports[remoteClientId].LatestGeneration(leavingClientId);
        }

        var stableGenerations = new Dictionary<(int Local, int Remote), int>();
        foreach (var localClientId in mesh.ClientIds.Where(id => id != leavingClientId))
        foreach (var remoteClientId in mesh.ClientIds.Where(id =>
                     id != leavingClientId && id != localClientId))
            stableGenerations[(localClientId, remoteClientId)] =
                mesh.Transports[localClientId].LatestGeneration(remoteClientId);

        // Every surviving roster removes the departed client. Its synchronous Bye also clears the
        // corresponding peer from the departing manager, while survivor-to-survivor links stay up.
        mesh.NowMs = 2000;
        foreach (var survivorId in mesh.ClientIds.Where(id => id != leavingClientId))
            mesh.Managers[survivorId].OnPlayerLeft(leavingClientId);
        mesh.Managers[leavingClientId].Reset();

        AssertStableLinks(mesh, stableGenerations);
        foreach (var survivorId in mesh.ClientIds.Where(id => id != leavingClientId))
        {
            Assert.False(mesh.Managers[survivorId].TryGetPeerState(leavingClientId, out _));
            Assert.Equal(new[] { leavingClientId }, mesh.Transports[survivorId].Removed);
        }
        Assert.Equal(
            mesh.ClientIds.Where(id => id != leavingClientId).OrderBy(id => id).ToArray(),
            originalLeavingTransport.Removed.OrderBy(id => id).ToArray());

        // Replacing the manager models the same client ID returning with a fresh mod/backend
        // session. Existing sender closures resolve the replacement dynamically from Managers.
        mesh.InstallClient(leavingClientId);
        foreach (var survivorId in mesh.ClientIds.Where(id => id != leavingClientId))
        {
            mesh.Managers[leavingClientId].OnPlayerJoined(survivorId, mesh.NowMs);
            mesh.Managers[survivorId].OnPlayerJoined(leavingClientId, mesh.NowMs);
        }
        foreach (var survivorId in mesh.ClientIds.Where(id => id != leavingClientId))
            mesh.CompletePair(leavingClientId, survivorId, "REJOIN");

        AssertOldGenerationsAreFenced(mesh, oldGenerations);
        AssertStableLinks(mesh, stableGenerations);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    public void ReusedManagerRestoresVoiceAfterHelperResetEvenWhenByeIsLost(int restarting, int survivor)
    {
        var mesh = new Mesh(2);
        mesh.NotifyFullRoster();
        mesh.CompletePair(1, 2, "initial");
        var oldGeneration = mesh.Transports[survivor].LatestGeneration(restarting);
        mesh.Senders[restarting].ShouldDeliver = (_, type, _) => type != SignalMsgType.Bye;
        var manager = mesh.Managers[restarting];
        mesh.NowMs = 5000;
        manager.ResetAndNotify("voice-heartbeat-restart");
        Assert.Equal(PeerState.Established, StateOf(mesh.Managers[survivor], restarting));

        manager.OnPlayerJoined(survivor, mesh.NowMs);
        mesh.CompletePair(1, 2, "recovered");
        Assert.NotEqual(oldGeneration, mesh.Transports[survivor].LatestGeneration(restarting));
        Assert.Single(mesh.Transports[survivor].Removed);
    }

    [Fact]
    public void CongestedCandidateRetriesShareCapacityAcrossFourteenEstablishedPeers()
    {
        var mesh = new Mesh(15);
        mesh.NotifyFullRoster();
        var peers = mesh.ClientIds.Skip(1).ToArray();
        foreach (var peer in peers)
            mesh.CompletePair(1, peer, "initial");

        var remaining = 0;
        mesh.Senders[1].TrySend = (_, type) => type != SignalMsgType.Candidate || remaining-- > 0;
        var burst = Enumerable.Range(101, 6).Select(Candidate).ToArray();
        mesh.NowMs = 1500;
        foreach (var peer in peers)
        {
            var generation = mesh.Transports[1].LatestGeneration(peer);
            foreach (var candidate in burst)
            {
                mesh.Managers[1].OnLocalCandidate(peer, generation, candidate, mesh.NowMs);
                mesh.Managers[1].OnLocalCandidate(peer, generation, candidate, mesh.NowMs);
            }
        }
        foreach (var peer in peers) Assert.Equal(2, mesh.Transports[peer].Candidates.Count);

        for (var tick = 0; tick < peers.Length; tick++)
        {
            remaining = 1;
            mesh.NowMs += 500;
            mesh.Managers[1].Tick(mesh.NowMs);
        }
        foreach (var peer in peers)
            Assert.Equal(new[] { burst[0] }, mesh.Transports[peer].Candidates.Skip(2).Select(item => item.Candidate));

        mesh.Senders[1].TrySend = null;
        for (var tick = 0; tick < 3; tick++)
        {
            mesh.NowMs += 500;
            mesh.Managers[1].Tick(mesh.NowMs);
        }
        foreach (var peer in peers)
        {
            Assert.Equal(burst, mesh.Transports[peer].Candidates.Skip(2).Select(item => item.Candidate));
            Assert.Equal(PeerState.Established, StateOf(mesh.Managers[1], peer));
            Assert.Empty(mesh.Transports[peer].Removed);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RecoveredOldPathCannotCancelAnInPlaceRestartBeforeItsAnswer(bool connectedBeforeOffer)
    {
        var mesh = new Mesh(2);
        mesh.NotifyFullRoster();
        mesh.CompletePair(1, 2, "initial");
        var offerer = mesh.Managers[1];
        var answerer = mesh.Managers[2];
        var first = mesh.Transports[1].LatestGeneration(2);
        var second = mesh.Transports[2].LatestGeneration(1);
        offerer.OnPeerConnectionDegraded(2, first, 2000);
        mesh.NowMs = 10000;
        offerer.Tick(mesh.NowMs);
        Assert.Equal(new[] { (2, true) }, mesh.Transports[1].IceRestarts);

        if (connectedBeforeOffer) offerer.OnPeerConnected(2, first);
        offerer.OnLocalSdp(2, first, "offer", AudioSdp("restart"), mesh.NowMs);
        if (!connectedBeforeOffer) offerer.OnPeerConnected(2, first);
        Assert.Equal(new[] { (1, false) }, mesh.Transports[2].IceRestarts);
        answerer.OnLocalSdp(1, second, "answer", AudioSdp("new-answer"), mesh.NowMs);

        Assert.Equal((2, "answer", AudioSdp("new-answer")), mesh.Transports[1].RemoteSdp.Last());
        offerer.OnPeerConnected(2, first);
        answerer.OnPeerConnected(1, second);
        mesh.NowMs += 12000;
        foreach (var manager in mesh.Managers.Values) manager.Tick(mesh.NowMs);
        Assert.Equal(PeerState.Established, StateOf(offerer, 2));
        Assert.Equal(PeerState.Established, StateOf(answerer, 1));
        Assert.Empty(mesh.Transports[1].Removed);
        Assert.Empty(mesh.Transports[2].Removed);
    }

    [Fact]
    public void PartitionedEdgeRecoveryNeverChangesHealthyEdgeGenerations()
    {
        var mesh = new Mesh(3);
        mesh.NotifyFullRoster();
        mesh.CompletePair(1, 2, "INITIAL");
        mesh.CompletePair(1, 3, "INITIAL");
        mesh.CompletePair(2, 3, "INITIAL");

        var healthyGenerations = new Dictionary<(int Local, int Remote), int>
        {
            [(1, 2)] = mesh.Transports[1].LatestGeneration(2),
            [(2, 1)] = mesh.Transports[2].LatestGeneration(1),
            [(2, 3)] = mesh.Transports[2].LatestGeneration(3),
            [(3, 2)] = mesh.Transports[3].LatestGeneration(2),
        };
        mesh.PartitionEdge(1, 3);
        mesh.NowMs = 5_000;
        mesh.Managers[1].OnPeerConnectionLost(
            3,
            mesh.Transports[1].LatestGeneration(3),
            mesh.NowMs);
        mesh.Managers[3].OnPeerConnectionLost(
            1,
            mesh.Transports[3].LatestGeneration(1),
            mesh.NowMs);

        foreach (var nowMs in new long[] { 9_999, 10_000, 12_999, 13_000, 28_999, 29_000, 60_999, 61_000, 120_999, 121_000 })
        {
            mesh.NowMs = nowMs;
            foreach (var manager in mesh.Managers.Values)
                manager.Tick(nowMs);
            AssertStableLinks(mesh, healthyGenerations);
        }

        Assert.True(mesh.Transports[1].Added.Count(id => id == 3) > 1);
        Assert.True(mesh.Senders[3].Sent.Count(message =>
            message.Target == 1
            && message.Type == SignalMsgType.Restart) > 1);
    }

    private sealed class Mesh
    {
        public Mesh(int clientCount)
        {
            ClientIds = Enumerable.Range(1, clientCount).ToArray();
            foreach (var clientId in ClientIds)
                InstallClient(clientId);
        }

        public int[] ClientIds { get; }
        public Dictionary<int, PeerSessionManager> Managers { get; } = new();
        public Dictionary<int, MeshTransport> Transports { get; } = new();
        public Dictionary<int, MeshSender> Senders { get; } = new();
        public long NowMs { get; set; } = 1000;
        private readonly HashSet<(int Source, int Target)> _partitionedEdges = new();
        private readonly Dictionary<int, VoiceSignalLink> _links = new();

        public void InstallClient(int clientId)
        {
            var transport = new MeshTransport();
            var sender = new MeshSender();
            var manager = new PeerSessionManager(clientId, transport, sender);
            Transports[clientId] = transport;
            Senders[clientId] = sender;
            Managers[clientId] = manager;
            foreach (var other in _links.Values) other.Forget(clientId);
            var link = _links[clientId] = new VoiceSignalLink(clientId);
            sender.Forward = (target, type, payload) =>
                Managers[target].OnSignal(clientId, type, link.Send(_links[target], type, payload, NowMs), NowMs);
            sender.ShouldDeliver = (target, _, _) => !_partitionedEdges.Contains((clientId, target));
        }

        public void PartitionEdge(int firstClientId, int secondClientId)
        {
            _partitionedEdges.Add((firstClientId, secondClientId));
            _partitionedEdges.Add((secondClientId, firstClientId));
        }

        public void NotifyFullRoster()
        {
            foreach (var localClientId in ClientIds)
            foreach (var remoteClientId in ClientIds)
                if (localClientId != remoteClientId)
                    Managers[localClientId].OnPlayerJoined(remoteClientId, NowMs);
        }

        public void CompletePair(int firstClientId, int secondClientId, string epoch)
        {
            var offererId = Math.Min(firstClientId, secondClientId);
            var answererId = Math.Max(firstClientId, secondClientId);
            var offerer = Managers[offererId];
            var answerer = Managers[answererId];
            var offererTransport = Transports[offererId];
            var answererTransport = Transports[answererId];
            var offererCandidateCount = offererTransport.Candidates.Count;
            var answererCandidateCount = answererTransport.Candidates.Count;

            Assert.Equal(PeerState.Offering, StateOf(offerer, answererId));
            Assert.Equal(PeerState.Answering, StateOf(answerer, offererId));

            var offererGeneration = offererTransport.LatestGeneration(answererId);
            offerer.OnLocalSdp(
                answererId,
                offererGeneration,
                "offer",
                AudioSdp($"{epoch}_OFFER_{offererId}_TO_{answererId}"),
                NowMs);

            var answererGeneration = answererTransport.LatestGeneration(offererId);
            offerer.OnLocalCandidate(
                answererId,
                offererGeneration,
                Candidate(offererId),
                NowMs);
            offerer.OnLocalCandidate(answererId, offererGeneration, string.Empty, NowMs);

            answerer.OnLocalSdp(
                offererId,
                answererGeneration,
                "answer",
                AudioSdp($"{epoch}_ANSWER_{answererId}_TO_{offererId}"),
                NowMs);
            answerer.OnLocalCandidate(
                offererId,
                answererGeneration,
                Candidate(answererId),
                NowMs);
            answerer.OnLocalCandidate(offererId, answererGeneration, string.Empty, NowMs);

            offerer.OnPeerConnected(answererId, offererGeneration);
            answerer.OnPeerConnected(offererId, answererGeneration);

            Assert.Equal(PeerState.Established, StateOf(offerer, answererId));
            Assert.Equal(PeerState.Established, StateOf(answerer, offererId));
            Assert.Equal(answererCandidateCount + 2, answererTransport.Candidates.Count);
            Assert.Equal((offererId, string.Empty), answererTransport.Candidates[^1]);
            Assert.Equal(offererCandidateCount + 2, offererTransport.Candidates.Count);
            Assert.Equal((answererId, string.Empty), offererTransport.Candidates[^1]);
        }
    }

    private static void AssertInitialMesh(Mesh mesh, int clientCount)
    {
        int links = clientCount * (clientCount - 1) / 2;
        Assert.Equal(links * 2, mesh.Transports.Values.Sum(transport => transport.Added.Count));
        Assert.Equal(links, mesh.Senders.Values.Sum(sender =>
            sender.Sent.Count(message => message.Type == SignalMsgType.Offer)));
        Assert.Equal(links, mesh.Senders.Values.Sum(sender =>
            sender.Sent.Count(message => message.Type == SignalMsgType.Answer)));
        Assert.Equal(links * 4, mesh.Senders.Values.Sum(sender =>
            sender.Sent.Count(message => message.Type == SignalMsgType.Candidate)));

        foreach (var localClientId in mesh.ClientIds)
        {
            var transport = mesh.Transports[localClientId];
            Assert.Equal(clientCount - 1, transport.Added.Count);
            Assert.Equal(clientCount - 1, transport.RemoteSdp.Count);
            Assert.Equal((clientCount - 1) * 2, transport.Candidates.Count);
            Assert.Equal(
                clientCount - 1,
                transport.Candidates.Count(item => item.Candidate.Length == 0));

            foreach (var remoteClientId in mesh.ClientIds.Where(id => id != localClientId))
            {
                var addIndex = transport.Added.IndexOf(remoteClientId);
                Assert.True(addIndex >= 0);
                Assert.Equal(localClientId < remoteClientId, transport.AddedOfferer[addIndex]);
                Assert.Equal(
                    PeerState.Established,
                    StateOf(mesh.Managers[localClientId], remoteClientId));
            }

            var diagnostics = mesh.Managers[localClientId].GetDiagnosticsSnapshot();
            Assert.Equal(clientCount - 1, diagnostics.KnownPeers);
            Assert.Equal(clientCount - 1, diagnostics.CompatiblePeers);
            Assert.Equal(0, diagnostics.NegotiatingPeers);
            Assert.Equal(clientCount - 1, diagnostics.EstablishedPeers);
            Assert.Equal((clientCount - 1) * 2, diagnostics.LocalCandidatesAttempted);
            Assert.Equal((clientCount - 1) * 2, diagnostics.RemoteCandidatesReceived);
            Assert.Equal((clientCount - 1) * 2, diagnostics.RemoteCandidatesForwarded);
            Assert.Equal(0, diagnostics.RejectedCandidates);
        }
    }

    private static void AssertStableLinks(
        Mesh mesh,
        IReadOnlyDictionary<(int Local, int Remote), int> stableGenerations)
    {
        foreach (var pair in stableGenerations)
        {
            Assert.Equal(
                pair.Value,
                mesh.Transports[pair.Key.Local].LatestGeneration(pair.Key.Remote));
            Assert.Equal(
                PeerState.Established,
                StateOf(mesh.Managers[pair.Key.Local], pair.Key.Remote));
        }
    }

    private static void AssertOldGenerationsAreFenced(
        Mesh mesh,
        IReadOnlyDictionary<(int Local, int Remote), int> oldGenerations)
    {
        foreach (var pair in oldGenerations)
        {
            var manager = mesh.Managers[pair.Key.Local];
            var transport = mesh.Transports[pair.Key.Local];
            var sender = mesh.Senders[pair.Key.Local];
            var currentGeneration = transport.LatestGeneration(pair.Key.Remote);
            var sentBefore = sender.Sent.Count;
            var addedBefore = transport.Added.Count;
            var removedBefore = transport.Removed.Count;
            var restartsBefore = transport.IceRestarts.Count;

            Assert.NotEqual(pair.Value, currentGeneration);
            manager.OnLocalSdp(
                pair.Key.Remote,
                pair.Value,
                "offer",
                AudioSdp("stale"),
                mesh.NowMs);
            manager.OnLocalCandidate(
                pair.Key.Remote,
                pair.Value,
                Candidate(100),
                mesh.NowMs);
            manager.OnPeerConnected(pair.Key.Remote, pair.Value);
            manager.OnPeerConnectionLost(pair.Key.Remote, pair.Value, mesh.NowMs);

            Assert.Equal(sentBefore, sender.Sent.Count);
            Assert.Equal(addedBefore, transport.Added.Count);
            Assert.Equal(removedBefore, transport.Removed.Count);
            Assert.Equal(restartsBefore, transport.IceRestarts.Count);
            Assert.Equal(PeerState.Established, StateOf(manager, pair.Key.Remote));
        }
    }

    private static PeerState StateOf(PeerSessionManager manager, int clientId)
    {
        Assert.True(manager.TryGetPeerState(clientId, out var state));
        return state;
    }
}
