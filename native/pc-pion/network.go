package main

import (
	"context"
	"errors"
	"fmt"
	"net"
	"net/netip"
	"os"
	"sync/atomic"
	"syscall"
	"time"

	"github.com/pion/ice/v4"
	"github.com/pion/transport/v4"
	"github.com/pion/transport/v4/stdnet"
	"github.com/pion/webrtc/v4"
)

const networkStartupTimeout = 1500 * time.Millisecond

type networkDiscovery func() (transport.Net, error)

var discoverHostNetwork networkDiscovery = func() (transport.Net, error) {
	return stdnet.NewNet()
}

func networkErrorCode(err error) int {
	if err == nil {
		return 0
	}
	var errno syscall.Errno
	if errors.As(err, &errno) {
		return int(errno)
	}
	return -1
}

type udpTarget struct {
	index int
	addr  netip.Addr
}

type iceNetwork struct {
	transport.Net
}

func (n iceNetwork) ListenUDP(network string, addr *net.UDPAddr) (transport.UDPConn, error) {
	started := time.Now()
	multicast := addr != nil && addr.IP.IsMulticast()
	if multicast {
		fmt.Fprintf(os.Stderr, "pc-capture: detail stage=pion-mdns-bind family=%s\n", network)
	}
	conn, err := n.Net.ListenUDP(network, addr)
	if multicast || err != nil || time.Since(started) >= 100*time.Millisecond {
		fmt.Fprintf(os.Stderr, "pc-capture: detail stage=pion-ice-bind-result family=%s multicast=%t code=%d elapsedMs=%d\n", network, multicast, networkErrorCode(err), time.Since(started).Milliseconds())
	}
	return conn, err
}

func udpTargets(interfaces []*transport.Interface) []udpTarget {
	var targets []udpTarget
	for _, iface := range interfaces {
		if iface.Flags&net.FlagUp == 0 {
			continue
		}
		addrs, err := iface.Addrs()
		if err != nil {
			continue
		}
		for _, addr := range addrs {
			var raw net.IP
			switch v := addr.(type) {
			case *net.IPNet:
				raw = v.IP
			case *net.IPAddr:
				raw = v.IP
			}
			ip, ok := netip.AddrFromSlice(raw)
			if !ok {
				continue
			}
			ip = ip.Unmap()
			if !ip.IsLoopback() && !ip.IsGlobalUnicast() && !ip.IsLinkLocalUnicast() {
				continue
			}
			if ip.Is6() {
				b := ip.As16()
				if b[0] == 0xfe && b[1]&0xc0 == 0xc0 || [12]byte(b[:12]) == [12]byte{} {
					continue
				}
				if ip.IsLinkLocalUnicast() {
					ip = ip.WithZone(iface.Name)
				}
			}
			targets = append(targets, udpTarget{iface.Index, ip})
		}
	}
	return targets
}

func configureNetwork(settings *webrtc.SettingEngine, closing *atomic.Bool, discover networkDiscovery, timeout time.Duration) (ice.UDPMux, ice.TCPMux) {
	started := time.Now()
	ctx, cancel := context.WithTimeout(context.Background(), timeout)
	defer cancel()
	fmt.Fprintf(os.Stderr, "pc-capture: startup stage=pion-udp budgetMs=%d\n", timeout.Milliseconds())
	fallback := func(reason string) (ice.UDPMux, ice.TCPMux) {
		settings.SetNet(iceNetwork{&stdnet.Net{}})
		settings.SetICEMulticastDNSMode(ice.MulticastDNSModeDisabled)
		settings.SetNetworkTypes([]webrtc.NetworkType{webrtc.NetworkTypeUDP4, webrtc.NetworkTypeUDP6})
		fmt.Fprintf(os.Stderr, "pc-capture: startup stage=pion-network mode=nohost paths=stun,turn reason=%s elapsedMs=%d\n", reason, time.Since(started).Milliseconds())
		return nil, nil
	}
	type snapshot struct {
		net        transport.Net
		interfaces []*transport.Interface
		err        error
	}
	ready := make(chan snapshot, 1)
	fmt.Fprintln(os.Stderr, "pc-capture: startup stage=pion-adapters")
	go func() {
		n, err := discover()
		result := snapshot{net: n, err: err}
		if err == nil {
			result.interfaces, result.err = n.Interfaces()
		}
		if ctx.Err() != nil {
			fmt.Fprintf(os.Stderr, "pc-capture: startup stage=pion-adapters-late interfaces=%d code=%d elapsedMs=%d\n", len(result.interfaces), networkErrorCode(result.err), time.Since(started).Milliseconds())
		}
		ready <- result
	}()
	var network snapshot
	select {
	case <-ctx.Done():
		return fallback("adapter-timeout")
	case network = <-ready:
	}
	if network.err != nil {
		fmt.Fprintf(os.Stderr, "pc-capture: startup stage=pion-adapters-error code=%d\n", networkErrorCode(network.err))
		return fallback("adapter-error")
	}
	targets := udpTargets(network.interfaces)
	fmt.Fprintf(os.Stderr, "pc-capture: startup stage=pion-adapters-ready interfaces=%d addresses=%d elapsedMs=%d\n", len(network.interfaces), len(targets), time.Since(started).Milliseconds())
	if len(targets) == 0 {
		return fallback("no-addresses")
	}
	udp, tcp := bindHostSockets(ctx, closing, network.net, targets)
	if len(udp) == 0 && tcp == nil {
		if ctx.Err() != nil {
			return fallback("bind-timeout")
		}
		return fallback("no-host-sockets")
	}
	settings.SetNet(iceNetwork{network.net})
	mux := ice.NewMultiUDPMuxDefault(udp...)
	settings.SetICEUDPMux(mux)
	types := []webrtc.NetworkType{webrtc.NetworkTypeUDP4, webrtc.NetworkTypeUDP6}
	if tcp != nil {
		settings.SetICETCPMux(tcp)
		types = append(types, webrtc.NetworkTypeTCP4, webrtc.NetworkTypeTCP6)
	}
	settings.SetNetworkTypes(types)
	fmt.Fprintf(os.Stderr, "pc-capture: startup stage=pion-network mode=shared udp=%d requested=%d tcp=%t deadline=%t elapsedMs=%d\n", len(udp), len(targets), tcp != nil, ctx.Err() != nil, time.Since(started).Milliseconds())
	return mux, tcp
}

const (
	bindQueued = iota
	bindListen
	bindReadBuffer
	bindWriteBuffer
	bindMux
	bindFinished
)

var bindSteps = [...]string{bindQueued: "queued", bindListen: "listen", bindReadBuffer: "read-buffer", bindWriteBuffer: "write-buffer", bindMux: "mux", bindFinished: "finished"}

func bindHostSockets(ctx context.Context, closing *atomic.Bool, n transport.Net, targets []udpTarget) ([]ice.UDPMux, ice.TCPMux) {
	const maxBinds = 8
	results := make(chan ice.UDPMux)
	tcpResult := make(chan ice.TCPMux)
	if os.Getenv("PC_PION_TEST_DISABLE_TCP_MUX") == "1" {
		tcpResult = nil
	} else {
		fmt.Fprintln(os.Stderr, "pc-capture: startup stage=pion-tcp")
		go func(out chan<- ice.TCPMux) {
			started := time.Now()
			mux, err := newSharedTCPMux(closing)
			fmt.Fprintf(os.Stderr, "pc-capture: startup stage=pion-tcp-result code=%d elapsedMs=%d\n", networkErrorCode(err), time.Since(started).Milliseconds())
			select {
			case out <- mux:
			case <-ctx.Done():
				if mux != nil {
					_ = mux.Close()
				}
			}
		}(tcpResult)
	}
	var tcp ice.TCPMux
	udp := make([]ice.UDPMux, 0, len(targets))
	steps := make([]atomic.Uint32, len(targets))
	active, next := 0, 0
	for active > 0 || next < len(targets) || tcpResult != nil {
		for active < maxBinds && next < len(targets) && ctx.Err() == nil {
			i := next
			next++
			active++
			go func() {
				mux := bindUDP(ctx, n, i+1, targets[i], closing, &steps[i])
				steps[i].Store(bindFinished)
				select {
				case results <- mux:
				case <-ctx.Done():
					if mux != nil {
						_ = mux.Close()
					}
				}
			}()
		}
		select {
		case mux := <-results:
			active--
			if mux != nil {
				udp = append(udp, mux)
			}
		case tcp = <-tcpResult:
			tcpResult = nil
		case <-ctx.Done():
			fmt.Fprintf(os.Stderr, "pc-capture: startup stage=pion-bind-timeout pendingUDP=%d skippedUDP=%d pendingTCP=%t\n", active, len(targets)-next, tcpResult != nil)
			for i, target := range targets[:next] {
				if step := steps[i].Load(); step != bindFinished {
					fmt.Fprintf(os.Stderr, "pc-capture: startup stage=pion-bind-pending id=%d ifIndex=%d ipv6=%t linkLocal=%t step=%s\n", i+1, target.index, target.addr.Is6(), target.addr.IsLinkLocalUnicast(), bindSteps[step])
				}
			}
			return udp, tcp
		}
	}
	return udp, tcp
}

func bindUDP(ctx context.Context, n transport.Net, id int, target udpTarget, closing *atomic.Bool, step *atomic.Uint32) ice.UDPMux {
	ip := target.addr
	family := "udp4"
	if ip.Is6() {
		family = "udp6"
	}
	started := time.Now()
	fmt.Fprintf(os.Stderr, "pc-capture: detail stage=pion-bind id=%d ifIndex=%d family=%s loopback=%t linkLocal=%t\n", id, target.index, family, ip.IsLoopback(), ip.IsLinkLocalUnicast())
	step.Store(bindListen)
	conn, err := n.ListenUDP(family, &net.UDPAddr{IP: ip.AsSlice(), Zone: ip.Zone()})
	listenTime := time.Since(started)
	if err != nil || ctx.Err() != nil {
		fmt.Fprintf(os.Stderr, "pc-capture: detail stage=pion-bind-result id=%d code=%d late=%t elapsedMs=%d\n", id, networkErrorCode(err), ctx.Err() != nil, listenTime.Milliseconds())
		if err == nil {
			_ = conn.Close()
		}
		return nil
	}
	step.Store(bindReadBuffer)
	readErr := conn.SetReadBuffer(1 << 20)
	step.Store(bindWriteBuffer)
	writeErr := conn.SetWriteBuffer(1 << 20)
	if ctx.Err() != nil {
		_ = conn.Close()
		return nil
	}
	step.Store(bindMux)
	mux := ice.NewUDPMuxDefault(ice.UDPMuxParams{Net: n, UDPConn: conn, Logger: newMuxLogger(closing)})
	fmt.Fprintf(os.Stderr, "pc-capture: detail stage=pion-mux-ready id=%d listenMs=%d readBufferCode=%d writeBufferCode=%d elapsedMs=%d\n", id, listenTime.Milliseconds(), networkErrorCode(readErr), networkErrorCode(writeErr), time.Since(started).Milliseconds())
	return mux
}
