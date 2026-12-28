// SPDX-License-Identifier: LGPL-2.1-only

package main

import (
	"crypto/rand"
	"encoding/binary"
	"errors"
	"fmt"
	"io"
	"math"
	"os"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"github.com/pion/rtcp"
	"github.com/pion/rtp"
	"github.com/pion/webrtc/v4"
)

type outboundFrame struct {
	payload       []byte
	epoch         uint64
	mediaSequence uint64
	queuedAt      time.Time
}

type peer struct {
	engine          *engine
	id              string
	generation      uint32
	instance        uint64
	pc              *webrtc.PeerConnection
	track           *webrtc.TrackLocalStaticRTP
	sender          *webrtc.RTPSender
	estimator       *feedbackAwareEstimator
	epochGate       *epochGate
	minEpoch        atomic.Uint64
	relayOnly       atomic.Bool
	active          atomic.Bool
	closeCompleted  atomic.Bool
	sentRTP         atomic.Bool
	writeInFlight   atomic.Bool
	writeEpoch      atomic.Uint64
	remoteFeedback  remoteSenderFeedback
	iceStateMu      sync.RWMutex
	iceState        string
	pairChanges     atomic.Uint64
	resumeRTPAt     atomic.Uint64
	connectionMu    sync.Mutex
	reportedState   webrtc.PeerConnectionState
	outbound        chan outboundFrame
	stop            chan struct{}
	closeOnce       sync.Once
	closeDone       chan struct{}
	workerMu        sync.Mutex
	workersClosed   bool
	wg              sync.WaitGroup
	rtpTransitionMu sync.RWMutex
	signalMu        sync.Mutex
	remoteSet       bool
	pendingICE      []webrtc.ICECandidateInit
	candidateMu     sync.Mutex
	holdCandidates  bool
	localCandidates []string
	candidateSerial uint64
	eocPending      bool
	sequenceBase    uint16
	timestampBase   uint32
}

func randomRTPBases() (uint16, uint32) {
	var data [6]byte
	if _, err := rand.Read(data[:]); err != nil {
		seed := uint64(time.Now().UnixNano())
		return uint16(seed), uint32(seed >> 16)
	}
	return binary.BigEndian.Uint16(data[:2]), binary.BigEndian.Uint32(data[2:])
}

func newPeer(
	engine *engine,
	id string,
	generation uint32,
	instance uint64,
	minEpoch uint64,
	relayOnly bool,
	pc *webrtc.PeerConnection,
	track *webrtc.TrackLocalStaticRTP,
	sender *webrtc.RTPSender,
	estimator *feedbackAwareEstimator,
	epochGate *epochGate,
) *peer {
	sequence, timestamp := randomRTPBases()
	p := &peer{
		engine: engine, id: id, generation: generation, instance: instance,
		pc: pc, track: track, sender: sender, estimator: estimator, epochGate: epochGate,
		outbound: make(chan outboundFrame, outboundQueueCapacity),
		stop:     make(chan struct{}), sequenceBase: sequence, timestampBase: timestamp,
	}
	p.minEpoch.Store(minEpoch)
	if p.epochGate != nil {
		p.epochGate.advanceEpoch(minEpoch)
	}
	p.relayOnly.Store(relayOnly)
	p.active.Store(true)
	if estimator != nil {
		estimator.OnTargetBitrateChange(p.emitBandwidthEstimate)
	}
	return p
}

func (p *peer) raiseMinEpoch(epoch uint64) uint64 {
	for {
		current := p.minEpoch.Load()
		if epoch <= current {
			return current
		}
		if p.minEpoch.CompareAndSwap(current, epoch) {
			return epoch
		}
	}
}

// enqueueOutbound keeps conversational audio fresh under temporary writer stalls. When the
// bounded channel is full, old speech is superseded by the newest frame instead of delaying the
// newest frame behind audio that is no longer useful.
func (p *peer) enqueueOutbound(frame outboundFrame) (superseded, enqueued bool) {
	select {
	case p.outbound <- frame:
		return false, true
	default:
	}

	select {
	case <-p.outbound:
		superseded = true
	default:
	}
	select {
	case p.outbound <- frame:
		return superseded, true
	default:
		return superseded, false
	}
}

func (frame outboundFrame) expired(now time.Time) bool {
	return !frame.queuedAt.IsZero() && now.Sub(frame.queuedAt) > outboundFreshnessLimit
}

func (p *peer) setICEState(state string) {
	p.iceStateMu.Lock()
	p.iceState = state
	p.iceStateMu.Unlock()
}

func (p *peer) pathStatus() (string, uint64) {
	p.iceStateMu.RLock()
	state := p.iceState
	p.iceStateMu.RUnlock()
	return state, p.pairChanges.Load()
}

func (p *peer) emitBandwidthEstimate(bitrate int) {
	if bitrate <= 0 || p.estimator == nil {
		return
	}
	iceState, pairChanges := p.pathStatus()
	if !p.estimator.hasFeedback() {
		return
	}
	p.emit(controlEvent{
		Kind: "bandwidth", PeerID: p.id, Generation: p.generation,
		ICEConnectionState: iceState, SelectedPairChanges: pairChanges,
		BandwidthEstimateValid: true, AvailableOutgoingBitrate: float64(bitrate),
	})
}

func (p *peer) selectedPairEvent(pair *webrtc.ICECandidatePair) controlEvent {
	p.estimator.invalidateFeedback()
	state, _ := p.pathStatus()
	event := controlEvent{
		Kind: "path", PeerID: p.id, Generation: p.generation,
		ICEConnectionState: state, SelectedPairChanges: p.pairChanges.Add(1),
	}
	if pair == nil || pair.Local == nil || pair.Remote == nil {
		return event
	}
	event.CandidatePairID = fmt.Sprintf("%s-%s", pair.Local.Foundation, pair.Remote.Foundation)
	event.LocalCandidateType = pair.Local.Typ.String()
	event.RemoteCandidateType = pair.Remote.Typ.String()
	event.LocalCandidateProtocol = pair.Local.Protocol.String()
	event.RemoteCandidateProtocol = pair.Remote.Protocol.String()
	event.Relay = pair.Local.Typ == webrtc.ICECandidateTypeRelay ||
		pair.Remote.Typ == webrtc.ICECandidateTypeRelay
	return event
}

func (p *peer) reportConnectionState() {
	p.connectionMu.Lock()
	defer p.connectionMu.Unlock()
	state := p.pc.ConnectionState()
	if state == webrtc.PeerConnectionStateConnected && p.pairChanges.Load() < p.resumeRTPAt.Load() {
		state = webrtc.PeerConnectionStateDisconnected
	}
	if state == p.reportedState {
		return
	}
	p.reportedState = state
	p.emit(controlEvent{Kind: "state", PeerID: p.id, Generation: p.generation, State: state.String()})
}

func (p *peer) start() {
	p.pc.OnConnectionStateChange(func(webrtc.PeerConnectionState) {
		p.reportConnectionState()
	})
	reportPaths := os.Getenv("PC_PION_TEST_DISABLE_PATH_EVENTS") != "1"
	if reportPaths {
		p.pc.OnICEConnectionStateChange(func(state webrtc.ICEConnectionState) {
			p.setICEState(state.String())
			p.emit(controlEvent{
				Kind: "ice-state", PeerID: p.id, Generation: p.generation,
				ICEConnectionState: state.String(),
			})
		})
	}
	if transport := p.sender.Transport(); transport != nil && transport.ICETransport() != nil {
		transport.ICETransport().OnSelectedCandidatePairChange(func(pair *webrtc.ICECandidatePair) {
			event := p.selectedPairEvent(pair)
			if event.SelectedPairChanges == p.resumeRTPAt.Load() {
				p.reportConnectionState()
			}
			if reportPaths {
				p.emit(event)
			}
		})
	}
	p.pc.OnICECandidate(func(candidate *webrtc.ICECandidate) {
		if !p.engine.isCurrent(p) {
			return
		}
		value := ""
		if candidate != nil {
			if candidate.TCPType == "active" {
				return
			}
			init := candidate.ToJSON()
			if !p.isCurrentLocalCandidate(init) {
				return
			}
			value = init.Candidate
			fmt.Fprintf(os.Stderr, "pc-capture: detail stage=pion-ice-local instance=%d generation=%d type=%s protocol=%s\n", p.instance, p.generation, candidate.Typ, candidate.Protocol)
		} else {
			fmt.Fprintf(os.Stderr, "pc-capture: detail stage=pion-gather-complete instance=%d generation=%d\n", p.instance, p.generation)
		}
		p.emitOrBufferCandidate(value)
	})
	p.pc.OnTrack(func(track *webrtc.TrackRemote, receiver *webrtc.RTPReceiver) {
		if !strings.EqualFold(track.Codec().MimeType, webrtc.MimeTypeOpus) {
			return
		}
		p.startWorker(func() { p.readRTP(track) })
		// Draining receiver-side RTCP lets Pion's report interceptor observe
		// sender reports, so outbound Receiver Reports carry LSR/DLSR for RTT.
		p.startWorker(func() { p.readReceiverRTCP(receiver) })
	})
	p.startWorker(p.writeRTP)
	p.startWorker(p.readRTCP)
	p.startWorker(p.sampleStats)
}

func (p *peer) startWorker(worker func()) bool {
	p.workerMu.Lock()
	if p.workersClosed {
		p.workerMu.Unlock()
		return false
	}
	p.wg.Add(1)
	p.workerMu.Unlock()
	go func() {
		defer p.wg.Done()
		worker()
	}()
	return true
}

func (p *peer) emit(event controlEvent) bool {
	return p.engine.emitPeerControl(p, event)
}

func (p *peer) isCurrentLocalCandidate(candidate webrtc.ICECandidateInit) bool {
	if candidate.UsernameFragment == nil {
		return true
	}
	description := p.pc.LocalDescription()
	if description == nil {
		return true
	}
	for _, field := range strings.Fields(description.SDP) {
		if ufrag, ok := strings.CutPrefix(field, "a=ice-ufrag:"); ok {
			return ufrag == *candidate.UsernameFragment
		}
	}
	return true
}

func (p *peer) holdLocalCandidates() {
	p.candidateMu.Lock()
	p.holdCandidates = true
	p.localCandidates = p.localCandidates[:0]
	p.candidateSerial++
	p.eocPending = false
	p.candidateMu.Unlock()
}

func (p *peer) emitOrBufferCandidate(candidate string) {
	p.candidateMu.Lock()
	p.candidateSerial++
	serial := p.candidateSerial
	if candidate == "" {
		// A shared ICE-TCP mux can report its final passive candidate immediately after Pion's
		// nil callback. Debounce only EOC; SDP and usable candidates remain immediate.
		p.eocPending = true
		p.candidateMu.Unlock()
		p.scheduleEndOfCandidates(serial)
		return
	}
	if p.holdCandidates {
		if len(p.localCandidates) >= maxPendingCandidates {
			p.candidateMu.Unlock()
			p.fail("local ICE candidate buffer exhausted")
			return
		}
		p.localCandidates = append(p.localCandidates, candidate)
	} else {
		p.emit(candidateControlEvent(p.id, p.generation, candidate))
	}
	rescheduleEOC := p.eocPending
	p.candidateMu.Unlock()
	if rescheduleEOC {
		p.scheduleEndOfCandidates(serial)
	}
}

func (p *peer) scheduleEndOfCandidates(serial uint64) {
	p.startWorker(func() {
		timer := time.NewTimer(iceEOCSettleDelay)
		defer timer.Stop()
		select {
		case <-p.stop:
			return
		case <-timer.C:
		}
		p.candidateMu.Lock()
		defer p.candidateMu.Unlock()
		if !p.eocPending || p.candidateSerial != serial {
			return
		}
		if p.holdCandidates {
			p.localCandidates = append(p.localCandidates, "")
		} else {
			p.emit(candidateControlEvent(p.id, p.generation, ""))
		}
		p.eocPending = false
	})
}

func (p *peer) releaseLocalCandidates() {
	p.candidateMu.Lock()
	for _, candidate := range p.localCandidates {
		if !p.emit(candidateControlEvent(p.id, p.generation, candidate)) {
			break
		}
	}
	p.localCandidates = p.localCandidates[:0]
	p.holdCandidates = false
	p.candidateMu.Unlock()
}

func (p *peer) discardLocalCandidates() {
	p.candidateMu.Lock()
	p.localCandidates = p.localCandidates[:0]
	p.holdCandidates = false
	p.candidateSerial++
	p.eocPending = false
	p.candidateMu.Unlock()
}

func candidateControlEvent(peerID string, generation uint32, candidate string) controlEvent {
	value := candidate
	return controlEvent{
		Kind: "candidate", PeerID: peerID, Generation: generation, Candidate: &value,
	}
}

func trickleOptions() webrtc.OfferAnswerOptions {
	return webrtc.OfferAnswerOptions{ICETricklingSupported: true}
}

func (p *peer) createOffer(restart bool) error {
	p.signalMu.Lock()
	defer p.signalMu.Unlock()
	return p.createOfferLocked(restart)
}

func (p *peer) createOfferLocked(restart bool) error {
	if !p.engine.isCurrent(p) {
		return errors.New("stale peer")
	}
	if restart {
		p.rtpTransitionMu.Lock()
		defer p.rtpTransitionMu.Unlock()
	}
	p.holdLocalCandidates()
	started := time.Now()
	fmt.Fprintf(os.Stderr, "pc-capture: detail stage=pion-offer instance=%d restart=%t\n", p.instance, restart)
	offer, err := p.pc.CreateOffer(&webrtc.OfferOptions{
		OfferAnswerOptions: trickleOptions(),
		ICERestart:         restart,
	})
	if err != nil {
		p.discardLocalCandidates()
		return fmt.Errorf("create offer: %w", err)
	}
	fmt.Fprintf(os.Stderr, "pc-capture: detail stage=pion-local-offer instance=%d elapsedMs=%d\n", p.instance, time.Since(started).Milliseconds())
	if err = p.pc.SetLocalDescription(offer); err != nil {
		p.discardLocalCandidates()
		return fmt.Errorf("set local offer: %w", err)
	}
	local := p.pc.LocalDescription()
	if local == nil {
		p.discardLocalCandidates()
		return errors.New("local offer unavailable")
	}
	// Candidates for the new remote description must not be applied against
	// an older answer while an ICE restart is in flight.
	p.remoteSet = false
	p.pendingICE = p.pendingICE[:0]
	p.emit(controlEvent{
		Kind: "sdp", PeerID: p.id, Generation: p.generation,
		SDPType: local.Type.String(), SDP: local.SDP,
	})
	p.releaseLocalCandidates()
	return nil
}

func (p *peer) setRemoteSDP(sdpType, sdp string) error {
	p.signalMu.Lock()
	defer p.signalMu.Unlock()
	if !p.engine.isCurrent(p) {
		return errors.New("stale peer")
	}
	typ := webrtc.NewSDPType(sdpType)
	if typ != webrtc.SDPTypeOffer && typ != webrtc.SDPTypeAnswer {
		return fmt.Errorf("invalid SDP type %q", sdpType)
	}
	isOffer := typ == webrtc.SDPTypeOffer
	if isOffer {
		p.rtpTransitionMu.Lock()
		defer p.rtpTransitionMu.Unlock()
	}
	if isOffer {
		p.holdLocalCandidates()
	}
	started := time.Now()
	fmt.Fprintf(os.Stderr, "pc-capture: detail stage=pion-remote instance=%d type=%s\n", p.instance, typ)
	if err := p.pc.SetRemoteDescription(webrtc.SessionDescription{Type: typ, SDP: sdp}); err != nil {
		if isOffer {
			p.discardLocalCandidates()
		}
		return fmt.Errorf("set remote SDP: %w", err)
	}
	fmt.Fprintf(os.Stderr, "pc-capture: detail stage=pion-remote-applied instance=%d elapsedMs=%d\n", p.instance, time.Since(started).Milliseconds())
	p.remoteSet = true
	pending := append([]webrtc.ICECandidateInit(nil), p.pendingICE...)
	p.pendingICE = p.pendingICE[:0]
	for _, candidate := range pending {
		if err := p.pc.AddICECandidate(candidate); err != nil {
			if isOffer {
				p.discardLocalCandidates()
			}
			return fmt.Errorf("apply buffered candidate: %w", err)
		}
	}
	if !isOffer {
		return nil
	}
	answer, err := p.pc.CreateAnswer(&webrtc.AnswerOptions{OfferAnswerOptions: trickleOptions()})
	if err != nil {
		p.discardLocalCandidates()
		return fmt.Errorf("create answer: %w", err)
	}
	fmt.Fprintf(os.Stderr, "pc-capture: detail stage=pion-local-answer instance=%d elapsedMs=%d\n", p.instance, time.Since(started).Milliseconds())
	if err = p.pc.SetLocalDescription(answer); err != nil {
		p.discardLocalCandidates()
		return fmt.Errorf("set local answer: %w", err)
	}
	local := p.pc.LocalDescription()
	if local == nil {
		p.discardLocalCandidates()
		return errors.New("local answer unavailable")
	}
	p.emit(controlEvent{
		Kind: "sdp", PeerID: p.id, Generation: p.generation,
		SDPType: local.Type.String(), SDP: local.SDP,
	})
	p.releaseLocalCandidates()
	return nil
}

func (p *peer) addICECandidate(candidate string) error {
	p.signalMu.Lock()
	defer p.signalMu.Unlock()
	if !p.engine.isCurrent(p) {
		return errors.New("stale peer")
	}
	init := webrtc.ICECandidateInit{Candidate: candidate}
	if !p.remoteSet {
		if len(p.pendingICE) >= maxPendingCandidates {
			return errors.New("remote ICE candidate buffer exhausted")
		}
		p.pendingICE = append(p.pendingICE, init)
		return nil
	}
	return p.pc.AddICECandidate(init)
}

func (p *peer) restartICE(relayOnly, createOffer bool) error {
	p.signalMu.Lock()
	defer p.signalMu.Unlock()
	if !p.engine.isCurrent(p) {
		return errors.New("stale peer")
	}
	if err := p.pc.SetConfiguration(p.engine.configuration(relayOnly)); err != nil {
		return fmt.Errorf("set restart configuration: %w", err)
	}
	p.relayOnly.Store(relayOnly)
	if createOffer {
		return p.createOfferLocked(true)
	}
	return nil
}

func (p *peer) beginRTPWrite(epoch uint64) bool {
	p.engine.privacyMu.RLock()
	defer p.engine.privacyMu.RUnlock()
	if !p.engine.isCurrent(p) || epoch < p.engine.privacyFloor.Load() || epoch < p.minEpoch.Load() {
		return false
	}
	p.writeEpoch.Store(epoch)
	p.writeInFlight.Store(true)
	return true
}

func (p *peer) hasRTPWriteBefore(epoch uint64) bool {
	if p.closeCompleted.Load() {
		return false
	}
	if p.writeInFlight.Load() && p.writeEpoch.Load() < epoch {
		return true
	}
	return p.epochGate != nil && p.epochGate.hasWriteBefore(epoch)
}

func (p *peer) finishRTPWrite() {
	p.writeInFlight.Store(false)
}

func (p *peer) writeRTP() {
	var firstMediaSequence uint64
	var haveFirst bool
	nextRTPSequence := p.sequenceBase
	for {
		select {
		case <-p.stop:
			return
		case frame := <-p.outbound:
			if frame.expired(time.Now()) {
				p.engine.counters.rtpTXQueueDropped.Add(1)
				continue
			}
			p.rtpTransitionMu.RLock()
			path := p.pairChanges.Load()
			pair := p.rtpSendPair()
			if pair == nil {
				p.rtpTransitionMu.RUnlock()
				continue
			}
			if !p.beginRTPWrite(frame.epoch) {
				p.engine.counters.rtpTXStaleEpochDropped.Add(1)
				p.rtpTransitionMu.RUnlock()
				continue
			}
			if !haveFirst {
				firstMediaSequence = frame.mediaSequence
				haveFirst = true
			}
			delta := frame.mediaSequence - firstMediaSequence
			packet := &rtp.Packet{
				Header: rtp.Header{
					Version:        2,
					PayloadType:    111,
					SequenceNumber: nextRTPSequence,
					Timestamp:      p.timestampBase + uint32(delta*960),
				},
				Payload: frame.payload,
			}
			nextRTPSequence++
			if p.epochGate != nil && !p.epochGate.recordOriginal(&packet.Header, packet.Payload, frame.epoch) {
				p.finishRTPWrite()
				p.engine.counters.rtpTXStaleEpochDropped.Add(1)
				p.rtpTransitionMu.RUnlock()
				continue
			}
			started := time.Now()
			err := p.track.WriteRTP(packet)
			elapsed := time.Since(started)
			p.finishRTPWrite()
			if elapsed > writeTimeout {
				p.engine.counters.rtpTXWriteTimeouts.Add(1)
			}
			switch {
			case err == nil:
				p.sentRTP.Store(true)
				p.engine.counters.rtpTXOK.Add(1)
			case !p.active.Load():
				p.engine.counters.rtpTXStaleEpochDropped.Add(1)
			case pair.Local.Protocol == webrtc.ICEProtocolTCP && errors.Is(err, io.ErrClosedPipe):
				p.resumeRTPAt.Store(path + 1)
				p.estimator.invalidateFeedback()
				p.reportConnectionState()
			default:
				p.engine.counters.rtpTXErrors.Add(1)
			}
			p.rtpTransitionMu.RUnlock()
		}
	}
}

func (p *peer) rtpSendPair() *webrtc.ICECandidatePair {
	if p.pc.ConnectionState() != webrtc.PeerConnectionStateConnected || p.pairChanges.Load() < p.resumeRTPAt.Load() {
		return nil
	}
	transport := p.sender.Transport()
	if transport == nil || transport.ICETransport() == nil {
		return nil
	}
	pair, err := transport.ICETransport().GetSelectedCandidatePair()
	if err != nil || pair == nil || pair.Local == nil || pair.Remote == nil {
		return nil
	}
	for _, encoding := range p.sender.GetParameters().Encodings {
		if encoding.SSRC != 0 {
			return pair
		}
	}
	return nil
}

func (p *peer) readRTCP() {
	for {
		packets, _, err := p.sender.ReadRTCP()
		if err != nil {
			return
		}
		p.recordReceiverReports(packets, time.Now())
	}
}

func (p *peer) recordReceiverReports(packets []rtcp.Packet, now time.Time) {
	parameters := p.sender.GetParameters()
	senderSSRCs := make(map[uint32]struct{}, len(parameters.Encodings))
	for _, encoding := range parameters.Encodings {
		senderSSRCs[uint32(encoding.SSRC)] = struct{}{}
	}
	for _, packet := range packets {
		receiverReport, ok := packet.(*rtcp.ReceiverReport)
		if !ok {
			continue
		}
		for _, report := range receiverReport.Reports {
			if _, ok = senderSSRCs[report.SSRC]; !ok {
				continue
			}
			p.remoteFeedback.record(report, now, p.sequenceBase, p.sentRTP.Load())
		}
	}
}

func (p *peer) readRTP(track *webrtc.TrackRemote) {
	buffer := make([]byte, 1_500)
	packet := &rtp.Packet{}
	for {
		n, _, err := track.Read(buffer)
		if err != nil {
			return
		}
		if err = packet.Unmarshal(buffer[:n]); err != nil {
			continue
		}
		// The raw read buffer and parsed packet are reused on the next iteration. Copy only the
		// payload that crosses into the bounded multi-peer receive queue.
		payload := append([]byte(nil), packet.Payload...)
		if !p.engine.enqueuePeerRTP(p, inboundRTP{
			peerID: p.id, generation: p.generation,
			sequence: packet.SequenceNumber, timestamp: packet.Timestamp,
			arrival: time.Now(), payload: payload,
		}) {
			p.engine.counters.staleRTPRXDropped.Add(1)
			continue
		}
		p.engine.counters.rtpRXPackets.Add(1)
		p.engine.counters.rtpRXBytes.Add(uint64(len(payload)))
	}
}

func (p *peer) readReceiverRTCP(receiver *webrtc.RTPReceiver) {
	for {
		if _, _, err := receiver.ReadRTCP(); err != nil {
			return
		}
	}
}

func finiteNonnegative(value float64) float64 {
	if math.IsNaN(value) || math.IsInf(value, 0) || value < 0 {
		return 0
	}
	return value
}

func (p *peer) sampleStats() {
	ticker := time.NewTicker(statsInterval)
	defer ticker.Stop()
	for {
		select {
		case <-p.stop:
			return
		case <-ticker.C:
			if event, ok := p.statsEvent(); ok {
				p.emit(event)
			}
		}
	}
}

func (p *peer) fail(message string) {
	p.emit(controlEvent{
		Kind: "error", PeerID: p.id, Generation: p.generation, Message: message,
	})
	p.emit(controlEvent{
		Kind: "state", PeerID: p.id, Generation: p.generation, State: "failed",
	})
}

func (p *peer) startClose(failure string) <-chan struct{} {
	p.closeOnce.Do(func() {
		p.closeDone = make(chan struct{})
		if failure != "" {
			p.fail(failure)
		}
		p.active.Store(false)
		p.workerMu.Lock()
		p.workersClosed = true
		p.workerMu.Unlock()
		close(p.stop)
		if p.epochGate != nil {
			_ = p.epochGate.Close()
		}
		done := p.closeDone
		go func() {
			if p.pc != nil {
				_ = p.pc.Close()
			}
			p.wg.Wait()
			p.closeCompleted.Store(true)
			close(done)
		}()
	})
	return p.closeDone
}

func (p *peer) close() {
	<-p.startClose("")
}

func (p *peer) purgeOutboundBelow(epoch uint64) int {
	kept := make([]outboundFrame, 0, cap(p.outbound))
	dropped := 0
	for {
		select {
		case frame := <-p.outbound:
			if frame.epoch < epoch {
				dropped++
			} else {
				kept = append(kept, frame)
			}
		default:
			for _, frame := range kept {
				p.outbound <- frame
			}
			return dropped
		}
	}
}
