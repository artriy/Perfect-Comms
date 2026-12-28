// SPDX-License-Identifier: LGPL-2.1-only

package main

import (
	"reflect"
	"testing"
	"time"

	"github.com/pion/ice/v4"
	"github.com/pion/interceptor"
	"github.com/pion/interceptor/pkg/cc"
	"github.com/pion/rtcp"
)

func TestMulticastDNSModeRequiresExplicitTestOverride(t *testing.T) {
	t.Setenv("PC_PION_TEST_DISABLE_MDNS", "")
	if got := multicastDNSMode(); got != ice.MulticastDNSModeQueryAndGather {
		t.Fatalf("default mDNS mode = %v, want query-and-gather", got)
	}
	t.Setenv("PC_PION_TEST_DISABLE_MDNS", "0")
	if got := multicastDNSMode(); got != ice.MulticastDNSModeQueryAndGather {
		t.Fatalf("zero override mDNS mode = %v, want query-and-gather", got)
	}
	t.Setenv("PC_PION_TEST_DISABLE_MDNS", "1")
	if got := multicastDNSMode(); got != ice.MulticastDNSModeDisabled {
		t.Fatalf("test override mDNS mode = %v, want disabled", got)
	}
}

func TestProductionTransportPolicyDisablesRenominationAndBoundsTCPMux(t *testing.T) {
	t.Setenv("PC_PION_TEST_DISABLE_MDNS", "")
	settings := newSettingEngine()
	renomination := reflect.ValueOf(settings).FieldByName("renomination")
	if !renomination.IsValid() {
		t.Fatal("Pion SettingEngine no longer exposes the expected renomination policy")
	}
	enabled := renomination.FieldByName("enabled")
	automatic := renomination.FieldByName("automatic")
	if !enabled.IsValid() || !automatic.IsValid() {
		t.Fatal("Pion SettingEngine renomination policy fields changed")
	}
	if enabled.Bool() || automatic.Bool() {
		t.Fatal("production SettingEngine enabled automatic ICE renomination")
	}
	if tcpReadPacketCapacity != 64 {
		t.Fatalf("TCP mux read packet capacity = %d, want 64", tcpReadPacketCapacity)
	}
	if tcpWriteBufferCapacity != 0 {
		t.Fatalf("TCP mux write buffer capacity = %d, want synchronous writes", tcpWriteBufferCapacity)
	}
	if tcpFirstSTUNTimeout <= 0 || tcpFirstSTUNTimeout >= 30*time.Second {
		t.Fatalf("TCP mux first-STUN timeout = %v, want an explicit short timeout", tcpFirstSTUNTimeout)
	}
}

func queueOnlyEngineAndPeer(peerID string, generation uint32) (*engine, *peer) {
	e := &engine{peers: make(map[string]*peer), rtp: newRTPQueue()}
	p := &peer{
		engine: e, id: peerID, generation: generation, instance: 1,
		outbound: make(chan outboundFrame, outboundQueueCapacity), stop: make(chan struct{}),
	}
	p.active.Store(true)
	e.peers[peerID] = p
	return e, p
}

func TestOutboundQueueOverwritesOldestAndBoundsFrameAge(t *testing.T) {
	e, p := queueOnlyEngineAndPeer("peer", 1)
	for sequence := uint64(1); sequence <= outboundQueueCapacity+1; sequence++ {
		result := e.sendOpus([]byte{byte(sequence)}, 1, sequence)
		if result.enqueued != 1 {
			t.Fatalf("send sequence %d = %+v", sequence, result)
		}
		if sequence <= outboundQueueCapacity && result.queueFull != 0 {
			t.Fatalf("queue reported pressure before it was full: %+v", result)
		}
		if sequence == outboundQueueCapacity+1 && result.queueFull != 1 {
			t.Fatalf("replacement did not report one superseded frame: %+v", result)
		}
	}
	if got := len(p.outbound); got != outboundQueueCapacity {
		t.Fatalf("queue depth = %d, want %d", got, outboundQueueCapacity)
	}
	for expected := uint64(2); expected <= outboundQueueCapacity+1; expected++ {
		frame := <-p.outbound
		if frame.mediaSequence != expected {
			t.Fatalf("queued sequence = %d, want %d", frame.mediaSequence, expected)
		}
	}
	if got := e.counters.rtpTXQueueDropped.Load(); got != 1 {
		t.Fatalf("superseded counter = %d, want 1", got)
	}

	now := time.Now()
	if (outboundFrame{queuedAt: now.Add(-outboundFreshnessLimit)}).expired(now) {
		t.Fatal("frame at freshness boundary was expired")
	}
	if !(outboundFrame{queuedAt: now.Add(-outboundFreshnessLimit - time.Millisecond)}).expired(now) {
		t.Fatal("frame beyond freshness boundary was retained")
	}
}

func TestAdvanceEpochPurgesQueuedAudioAndRejectsStaleSends(t *testing.T) {
	e, p := queueOnlyEngineAndPeer("peer", 1)
	for _, frame := range []struct {
		epoch    uint64
		sequence uint64
	}{{1, 1}, {3, 2}, {1, 3}} {
		result := e.sendOpus([]byte{byte(frame.sequence)}, frame.epoch, frame.sequence)
		if result.enqueued != 1 {
			t.Fatalf("send epoch %d sequence %d = %+v", frame.epoch, frame.sequence, result)
		}
	}
	if !e.advanceEpoch(2, 100*time.Millisecond) {
		t.Fatal("epoch advance timed out")
	}
	if got := len(p.outbound); got != 1 {
		t.Fatalf("queued frames after purge = %d, want 1", got)
	}
	kept := <-p.outbound
	if kept.epoch != 3 || kept.mediaSequence != 2 {
		t.Fatalf("kept frame = %+v, want epoch 3 sequence 2", kept)
	}

	stale := e.sendOpus([]byte{9}, 1, 4)
	if stale.stale != 1 || stale.attempted != 0 || stale.enqueued != 0 {
		t.Fatalf("stale send result = %+v", stale)
	}
	current := e.sendOpus([]byte{10}, 2, 5)
	if current.attempted != 1 || current.enqueued != 1 {
		t.Fatalf("current send result = %+v", current)
	}
	if got := e.counters.rtpTXStaleEpochDropped.Load(); got != 3 {
		t.Fatalf("stale drop counter = %d, want 3", got)
	}
}

func TestAdvanceEpochTimeoutDoesNotLeaveAWaiter(t *testing.T) {
	e, p := queueOnlyEngineAndPeer("peer", 1)
	p.outbound <- outboundFrame{epoch: 1}
	e.privacyMu.RLock()
	if e.advanceEpoch(2, 2*time.Millisecond) {
		t.Fatal("epoch advance unexpectedly acquired a held write lock")
	}
	e.privacyMu.RUnlock()
	if !e.advanceEpoch(2, 100*time.Millisecond) {
		t.Fatal("second epoch advance was blocked by a leaked waiter")
	}
	if len(p.outbound) != 0 {
		t.Fatal("stale frame was not purged after retry")
	}
}

func TestEngineCloseStopsAllPeersBeforeWaitingForWorkers(t *testing.T) {
	e, first := queueOnlyEngineAndPeer("first", 1)
	second := &peer{engine: e, id: "second", generation: 1, instance: 2, stop: make(chan struct{})}
	second.active.Store(true)
	e.peers[second.id] = second

	release := make(chan struct{})
	for _, p := range []*peer{first, second} {
		if !p.startWorker(func() { <-release }) {
			close(release)
			t.Fatal("failed to start peer worker")
		}
	}
	done := make(chan struct{})
	go func() {
		e.close()
		close(done)
	}()

	for _, p := range []*peer{first, second} {
		select {
		case <-p.stop:
		case <-time.After(time.Second):
			close(release)
			t.Fatalf("blocked worker delayed shutdown of %s", p.id)
		}
	}
	select {
	case <-done:
		close(release)
		t.Fatal("engine returned before its peer workers stopped")
	default:
	}
	close(release)
	select {
	case <-done:
		if !first.closeCompleted.Load() || !second.closeCompleted.Load() {
			t.Fatal("engine left peer cleanup running")
		}
	case <-time.After(time.Second):
		t.Fatal("engine did not finish after both workers stopped")
	}
}

func TestAdvanceEpochWaitsForClosingPeerWriteUntilCloseCompletes(t *testing.T) {
	e, p := queueOnlyEngineAndPeer("closing", 1)
	p.writeEpoch.Store(1)
	p.writeInFlight.Store(true)

	writeStarted := make(chan struct{})
	releaseWrite := make(chan struct{})
	released := false
	defer func() {
		if !released {
			close(releaseWrite)
		}
	}()
	if !p.startWorker(func() {
		close(writeStarted)
		<-releaseWrite
		p.finishRTPWrite()
	}) {
		t.Fatal("failed to start blocked RTP writer")
	}
	select {
	case <-writeStarted:
	case <-time.After(time.Second):
		t.Fatal("RTP writer did not enter the blocked write")
	}

	closeBegan := make(chan struct{})
	if !p.startWorker(func() {
		<-p.stop
		close(closeBegan)
	}) {
		t.Fatal("failed to start close observer")
	}
	closeDone := make(chan struct{})
	go func() {
		p.close()
		close(closeDone)
	}()
	select {
	case <-closeBegan:
	case <-time.After(time.Second):
		t.Fatal("peer close did not begin")
	}
	if p.active.Load() {
		t.Fatal("closing peer remained active")
	}
	if p.closeCompleted.Load() {
		t.Fatal("peer close completed while its RTP write remained blocked")
	}
	if blocked := blockedOriginalWriters([]*peer{p}, 2); len(blocked) != 1 || blocked[0] != p {
		t.Fatal("inactive closing peer no longer reported its old-epoch RTP write")
	}

	advanceStarted := make(chan struct{})
	drained := make(chan bool, 1)
	go func() {
		close(advanceStarted)
		drained <- e.advanceEpoch(2, time.Second)
	}()
	<-advanceStarted
	select {
	case ok := <-drained:
		t.Fatalf("epoch drain returned %v while close and its old-epoch RTP write were incomplete", ok)
	case <-time.After(20 * time.Millisecond):
	}

	released = true
	close(releaseWrite)
	select {
	case <-closeDone:
	case <-time.After(time.Second):
		t.Fatal("peer close did not complete after the RTP write was released")
	}
	if !p.closeCompleted.Load() {
		t.Fatal("peer close returned without publishing completion")
	}
	select {
	case ok := <-drained:
		if !ok {
			t.Fatal("epoch drain failed after peer close completed")
		}
	case <-time.After(time.Second):
		t.Fatal("epoch drain remained blocked after peer close completed")
	}
}

func TestAdvanceEpochDeadlineRetiresOnlyBlockedPeerWithoutFalseSuccess(t *testing.T) {
	e, blocked := queueOnlyEngineAndPeer("blocked", 1)
	current := &peer{
		engine: e, id: "current", generation: 1, instance: 2,
		outbound: make(chan outboundFrame, outboundQueueCapacity), stop: make(chan struct{}),
	}
	current.active.Store(true)
	e.peers[current.id] = current

	blocked.writeEpoch.Store(1)
	blocked.writeInFlight.Store(true)
	current.writeEpoch.Store(2)
	current.writeInFlight.Store(true)
	if e.advanceEpoch(2, time.Millisecond) {
		t.Fatal("privacy advance reported success while the blocked write remained active")
	}
	if blocked.active.Load() {
		t.Fatal("old-epoch blocked peer remained active")
	}
	if !current.active.Load() {
		t.Fatal("current-epoch writer was retired with the blocked peer")
	}
	if !current.hasRTPWriteBefore(3) || current.hasRTPWriteBefore(2) {
		t.Fatal("per-peer write epoch fence reported the wrong boundary")
	}
}

func TestAdvanceEpochDeadlineBoundsCleanupAndRetiresEveryBlockedPeer(t *testing.T) {
	e, first := queueOnlyEngineAndPeer("first", 1)
	second := &peer{
		engine: e, id: "second", generation: 1, instance: 2,
		outbound: make(chan outboundFrame, outboundQueueCapacity), stop: make(chan struct{}),
		epochGate: newEpochGate(),
	}
	second.active.Store(true)
	e.peers[second.id] = second
	current := &peer{
		engine: e, id: "current", generation: 1, instance: 3,
		outbound: make(chan outboundFrame, outboundQueueCapacity), stop: make(chan struct{}),
	}
	current.active.Store(true)
	current.writeEpoch.Store(2)
	current.writeInFlight.Store(true)
	e.peers[current.id] = current
	first.epochGate = newEpochGate()

	release := make(chan struct{})
	for _, p := range []*peer{first, second} {
		p.writeEpoch.Store(1)
		p.writeInFlight.Store(true)
		if !p.startWorker(func() {
			<-release
			p.finishRTPWrite()
		}) {
			t.Fatalf("failed to start blocked writer for %s", p.id)
		}
	}

	timeout := 25 * time.Millisecond
	started := time.Now()
	if e.advanceEpoch(2, timeout) {
		t.Fatal("privacy advance reported success while old-epoch writes remained blocked")
	}
	if elapsed := time.Since(started); elapsed > 250*time.Millisecond {
		t.Fatalf("privacy advance exceeded its deadline bound: %v", elapsed)
	}
	for _, p := range []*peer{first, second} {
		if p.active.Load() {
			t.Fatalf("blocked peer %s remained active", p.id)
		}
		p.epochGate.mu.Lock()
		closed := p.epochGate.closed
		p.epochGate.mu.Unlock()
		if !closed {
			t.Fatalf("blocked peer %s retained an open epoch gate", p.id)
		}
	}
	if !current.active.Load() {
		t.Fatal("current-epoch peer was retired with blocked old-epoch peers")
	}

	close(release)
	for _, p := range []*peer{first, second} {
		select {
		case <-p.startClose(""):
		case <-time.After(time.Second):
			t.Fatalf("blocked peer %s did not finish asynchronous cleanup", p.id)
		}
	}
}

func TestPerPeerEpochRaiseDrainsOriginalBeforeGateAdvance(t *testing.T) {
	e, p := queueOnlyEngineAndPeer("peer", 1)
	p.epochGate = newEpochGate()
	p.epochGate.advanceEpoch(1)
	p.minEpoch.Store(1)
	p.writeEpoch.Store(1)
	p.writeInFlight.Store(true)
	p.outbound <- outboundFrame{epoch: 1}

	target := p.raiseMinEpoch(2)
	p.epochGate.mu.Lock()
	floorBeforeDrain := p.epochGate.floor
	p.epochGate.mu.Unlock()
	if floorBeforeDrain != 1 {
		t.Fatalf("per-peer gate advanced to %d before the admitted original drained", floorBeforeDrain)
	}

	drained := make(chan bool, 1)
	go func() {
		drained <- e.advancePeerEpoch(p, target, time.Second)
	}()
	select {
	case ok := <-drained:
		t.Fatalf("per-peer epoch drain returned %v while the original was active", ok)
	case <-time.After(20 * time.Millisecond):
	}
	if len(p.outbound) != 0 {
		t.Fatal("per-peer epoch drain did not purge stale queued audio")
	}

	p.finishRTPWrite()
	select {
	case ok := <-drained:
		if !ok {
			t.Fatal("per-peer epoch drain failed after the original completed")
		}
	case <-time.After(time.Second):
		t.Fatal("per-peer epoch drain did not finish after the original completed")
	}
	p.epochGate.mu.Lock()
	floorAfterDrain := p.epochGate.floor
	p.epochGate.mu.Unlock()
	if floorAfterDrain != 2 {
		t.Fatalf("per-peer gate floor = %d, want 2 after drain", floorAfterDrain)
	}
}

func TestSameGenerationPeerEpochFailureDetachesWithoutWaitingForBlockedCleanup(t *testing.T) {
	e, p := queueOnlyEngineAndPeer("blocked", 9)
	p.minEpoch.Store(1)
	p.writeEpoch.Store(1)
	p.writeInFlight.Store(true)
	p.epochGate = newEpochGate()
	p.epochGate.active[1] = 1

	release := make(chan struct{})
	if !p.startWorker(func() {
		<-release
		p.finishRTPWrite()
	}) {
		t.Fatal("failed to start blocked peer writer")
	}

	result := make(chan error, 1)
	started := time.Now()
	go func() {
		result <- e.addPeer(p.id, false, false, p.generation, 2)
	}()

	var err error
	select {
	case err = <-result:
	case <-time.After(privacyDrainTimeout + 250*time.Millisecond):
		close(release)
		select {
		case <-result:
		case <-time.After(time.Second):
		}
		t.Fatal("same-generation peer epoch failure waited for blocked cleanup")
	}
	if err == nil {
		t.Fatal("same-generation peer epoch failure returned nil")
	}
	if elapsed := time.Since(started); elapsed > privacyDrainTimeout+250*time.Millisecond {
		t.Fatalf("same-generation peer epoch failure exceeded its deadline bound: %v", elapsed)
	}
	if current := e.peer(p.id); current != nil {
		t.Fatal("failed same-generation peer remained in the live peer map")
	}
	if p.active.Load() {
		t.Fatal("failed same-generation peer remained active")
	}

	if e.advanceEpoch(3, 25*time.Millisecond) {
		close(release)
		select {
		case <-p.startClose(""):
		case <-time.After(time.Second):
		}
		t.Fatal("later privacy advance ignored the retired old-epoch writer")
	}

	close(release)
	select {
	case <-p.startClose(""):
	case <-time.After(time.Second):
		t.Fatal("failed same-generation peer did not finish asynchronous cleanup")
	}
	if e.advanceEpoch(4, 25*time.Millisecond) {
		p.epochGate.mu.Lock()
		delete(p.epochGate.active, 1)
		p.epochGate.mu.Unlock()
		t.Fatal("later privacy advance ignored the retired interceptor write")
	}
	p.epochGate.mu.Lock()
	delete(p.epochGate.active, 1)
	p.epochGate.mu.Unlock()
	if !e.advanceEpoch(4, time.Second) {
		t.Fatal("privacy advance remained blocked after retired writer cleanup")
	}
}

func TestRemovePeerDetachesWithoutWaitingForBlockedCleanup(t *testing.T) {
	e, p := queueOnlyEngineAndPeer("blocked", 9)
	p.writeEpoch.Store(1)
	p.writeInFlight.Store(true)

	release := make(chan struct{})
	released := false
	defer func() {
		if !released {
			close(release)
		}
	}()
	if !p.startWorker(func() {
		<-release
		p.finishRTPWrite()
	}) {
		t.Fatal("failed to start blocked peer writer")
	}

	removed := make(chan struct{})
	go func() {
		e.removePeer(p.id)
		close(removed)
	}()
	select {
	case <-removed:
	case <-time.After(250 * time.Millisecond):
		released = true
		close(release)
		<-removed
		t.Fatal("peer removal waited for blocked cleanup")
	}
	if current := e.peer(p.id); current != nil {
		t.Fatal("removed peer remained in the live peer map")
	}
	if p.active.Load() {
		t.Fatal("removed peer remained active")
	}
	if e.advanceEpoch(2, 25*time.Millisecond) {
		t.Fatal("privacy advance ignored the retired old-epoch writer")
	}

	released = true
	close(release)
	select {
	case <-p.startClose(""):
	case <-time.After(time.Second):
		t.Fatal("removed peer did not finish asynchronous cleanup")
	}
	if !e.advanceEpoch(2, time.Second) {
		t.Fatal("privacy advance remained blocked after retired writer cleanup")
	}
}

func TestPeerInstanceFencesControlAndRTPAcrossSameGeneration(t *testing.T) {
	e, old := queueOnlyEngineAndPeer("peer", 8)
	old.instance = 11
	old.emit(controlEvent{Kind: "state", PeerID: old.id, Generation: old.generation, State: "old"})
	e.enqueuePeerRTP(old, testRTP(old.id, 1))

	newPeer := &peer{
		engine: e, id: "peer", generation: 8, instance: 12,
		outbound: make(chan outboundFrame, outboundQueueCapacity), stop: make(chan struct{}),
	}
	newPeer.active.Store(true)
	e.mu.Lock()
	old.active.Store(false)
	e.control.removePeer(old.id)
	e.rtp.removePeer(old.id)
	e.peers[old.id] = newPeer
	e.mu.Unlock()

	if old.emit(controlEvent{Kind: "state", PeerID: old.id, Generation: 8, State: "late-old"}) {
		t.Fatal("old peer emitted control after replacement")
	}
	if e.enqueuePeerRTP(old, testRTP(old.id, 2)) {
		t.Fatal("old peer enqueued RTP after replacement")
	}
	if !newPeer.emit(controlEvent{Kind: "state", PeerID: newPeer.id, Generation: 8, State: "new"}) {
		t.Fatal("new peer control was rejected")
	}
	if !e.enqueuePeerRTP(newPeer, testRTP(newPeer.id, 3)) {
		t.Fatal("new peer RTP was rejected")
	}

	_, data := e.control.peek()
	event := decodeControlForTest(t, data)
	if event.State != "new" {
		t.Fatalf("control state = %q, want new", event.State)
	}
	packet, _, ok := e.rtp.peek()
	if !ok || packet.sequence != 3 {
		t.Fatalf("queued RTP = %+v, present=%v", packet, ok)
	}
}

func TestCandidateBufferIsOrderedAndFailsClosedAtBound(t *testing.T) {
	e, p := queueOnlyEngineAndPeer("peer", 2)
	for i := 0; i < maxPendingCandidates; i++ {
		candidate := string(rune('a' + (i % 26)))
		if err := p.addICECandidate(candidate); err != nil {
			t.Fatalf("candidate %d: %v", i, err)
		}
	}
	if err := p.addICECandidate(""); err == nil {
		t.Fatal("overflowing remote candidate buffer did not fail closed")
	}
	if len(p.pendingICE) != maxPendingCandidates {
		t.Fatalf("pending candidates = %d, want %d", len(p.pendingICE), maxPendingCandidates)
	}
	for i, candidate := range p.pendingICE {
		want := string(rune('a' + (i % 26)))
		if candidate.Candidate != want {
			t.Fatalf("candidate %d = %q, want %q", i, candidate.Candidate, want)
		}
	}

	// Prove SDP is emitted before the buffered trickle candidates and EOC.
	p.pendingICE = nil
	p.holdLocalCandidates()
	p.emitOrBufferCandidate("candidate:host")
	p.emitOrBufferCandidate("")
	p.emit(controlEvent{Kind: "sdp", PeerID: p.id, Generation: p.generation, SDPType: "offer", SDP: "v=0"})
	p.releaseLocalCandidates()
	wantKinds := []string{"sdp", "candidate", "candidate"}
	for i, want := range wantKinds {
		if i == 2 {
			deadline := time.Now().Add(iceEOCSettleDelay + time.Second)
			for {
				_, data := e.control.peek()
				if data != nil || !time.Now().Before(deadline) {
					break
				}
				time.Sleep(time.Millisecond)
			}
		}
		id, data := e.control.peek()
		if data == nil {
			t.Fatalf("missing control event %d", i)
		}
		event := decodeControlForTest(t, data)
		if event.Kind != want {
			t.Fatalf("event %d kind = %q, want %q", i, event.Kind, want)
		}
		if i == 2 && (event.Candidate == nil || *event.Candidate != "") {
			t.Fatalf("event %d is not explicit EOC: %+v", i, event)
		}
		e.control.pop(id)
	}
}

type feedbackEstimatorStub struct {
	cc.BandwidthEstimator
	started chan struct{}
	release chan struct{}
}

func (s *feedbackEstimatorStub) WriteRTCP(
	_ []rtcp.Packet,
	_ interceptor.Attributes,
) error {
	if s.started != nil {
		close(s.started)
		<-s.release
	}
	return nil
}

func writeTransportFeedback(estimator *feedbackAwareEstimator) error {
	return estimator.WriteRTCP([]rtcp.Packet{&rtcp.TransportLayerCC{}}, nil)
}

func TestSelectedPairChangeInvalidatesEstimateUntilNewFeedback(t *testing.T) {
	estimator := &feedbackAwareEstimator{BandwidthEstimator: &feedbackEstimatorStub{}}
	if estimator.hasFeedback() {
		t.Fatal("startup bitrate was treated as feedback-backed")
	}
	if err := writeTransportFeedback(estimator); err != nil {
		t.Fatalf("initial feedback write: %v", err)
	}
	if !estimator.hasFeedback() {
		t.Fatal("transport feedback did not validate estimate")
	}

	otherGeneration := &feedbackAwareEstimator{BandwidthEstimator: &feedbackEstimatorStub{}}
	if err := writeTransportFeedback(otherGeneration); err != nil {
		t.Fatalf("other-generation feedback write: %v", err)
	}
	p := &peer{generation: 7, estimator: estimator}
	event := p.selectedPairEvent(nil)
	if event.SelectedPairChanges != 1 {
		t.Fatalf("selected pair changes = %d, want 1", event.SelectedPairChanges)
	}
	if estimator.hasFeedback() {
		t.Fatal("old-path estimate remained valid after selected pair change")
	}
	if !otherGeneration.hasFeedback() {
		t.Fatal("path change invalidated a different peer generation")
	}

	if err := estimator.WriteRTCP([]rtcp.Packet{&rtcp.ReceiverReport{}}, nil); err != nil {
		t.Fatalf("non-CC RTCP write: %v", err)
	}
	if estimator.hasFeedback() {
		t.Fatal("non-congestion-control RTCP revalidated estimate")
	}
	if err := writeTransportFeedback(estimator); err != nil {
		t.Fatalf("post-change feedback write: %v", err)
	}
	if !estimator.hasFeedback() {
		t.Fatal("new-path transport feedback did not revalidate estimate")
	}
}

func TestFeedbackRacingPathChangeDoesNotValidateNewPath(t *testing.T) {
	started := make(chan struct{})
	release := make(chan struct{})
	estimator := &feedbackAwareEstimator{BandwidthEstimator: &feedbackEstimatorStub{
		started: started,
		release: release,
	}}
	result := make(chan error, 1)
	go func() {
		result <- writeTransportFeedback(estimator)
	}()
	<-started
	(&peer{estimator: estimator}).selectedPairEvent(nil)
	close(release)
	if err := <-result; err != nil {
		t.Fatalf("racing feedback write: %v", err)
	}
	if estimator.hasFeedback() {
		t.Fatal("feedback begun before path change validated the new path")
	}

	estimator.BandwidthEstimator = &feedbackEstimatorStub{}
	if err := writeTransportFeedback(estimator); err != nil {
		t.Fatalf("new-path feedback write: %v", err)
	}
	if !estimator.hasFeedback() {
		t.Fatal("feedback begun after path change did not validate the new path")
	}
}
