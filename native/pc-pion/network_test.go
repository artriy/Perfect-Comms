package main

import (
	"errors"
	"net"
	"strings"
	"testing"
	"time"

	"github.com/pion/stun/v3"
	"github.com/pion/transport/v4"
	"github.com/pion/transport/v4/stdnet"
	"github.com/pion/webrtc/v4"
)

type bindTestNetwork struct {
	stdnet.Net
	addresses []string
	listen    func(string, *net.UDPAddr) (transport.UDPConn, error)
}

func (n *bindTestNetwork) Interfaces() ([]*transport.Interface, error) {
	iface := transport.NewInterface(net.Interface{Index: 1, Name: "loopback", Flags: net.FlagUp | net.FlagLoopback})
	for _, ip := range n.addresses {
		iface.AddAddress(&net.IPAddr{IP: net.ParseIP(ip)})
	}
	return []*transport.Interface{iface}, nil
}

func (n *bindTestNetwork) ListenUDP(network string, addr *net.UDPAddr) (transport.UDPConn, error) {
	return n.listen(network, addr)
}

func TestPartialBindPreservesWorkingSocketAndClosesLateSocket(t *testing.T) {
	t.Setenv("PC_PION_TEST_DISABLE_TCP_MUX", "1")
	release := make(chan struct{})
	late := make(chan *net.UDPConn, 1)
	n := &bindTestNetwork{
		addresses: []string{"127.0.0.1", "127.0.0.2", "127.0.0.3"},
		listen: func(network string, addr *net.UDPAddr) (transport.UDPConn, error) {
			switch addr.IP.String() {
			case "127.0.0.2":
				return nil, errors.New("unavailable address")
			case "127.0.0.3":
				<-release
				conn, err := net.ListenUDP(network, &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
				late <- conn
				return conn, err
			}
			return net.ListenUDP(network, addr)
		},
	}
	started := time.Now()
	e, err := newEngineWithNetwork(func() (transport.Net, error) { return n, nil }, 200*time.Millisecond)
	close(release)
	if err != nil {
		t.Fatal(err)
	}
	defer e.close()
	if time.Since(started) > 2*time.Second || e.hostless || e.udpMux == nil {
		t.Fatal("the stalled address prevented a shared transport")
	}
	addrs := e.udpMux.GetListenAddresses()
	if len(addrs) != 1 || addrs[0].(*net.UDPAddr).IP.String() != "127.0.0.1" {
		t.Fatalf("unexpected surviving sockets: %v", addrs)
	}
	select {
	case conn := <-late:
		if conn == nil {
			t.Fatal("could not open late socket")
		}
		defer conn.Close()
		_ = conn.SetReadDeadline(time.Now().Add(time.Second))
		if _, _, err := conn.ReadFromUDP(make([]byte, 1)); !errors.Is(err, net.ErrClosed) {
			t.Fatalf("late socket not closed: %v", err)
		}
	case <-time.After(2 * time.Second):
		t.Fatal("late bind never returned")
	}
}

func TestFailedNetworkStartupRetainsRelayPolicy(t *testing.T) {
	t.Setenv("PC_PION_TEST_DISABLE_TCP_MUX", "1")
	for name, discover := range map[string]networkDiscovery{
		"adapter error": func() (transport.Net, error) { return nil, errors.New("adapter failure") },
		"empty":         func() (transport.Net, error) { return &stdnet.Net{}, nil },
		"bind failure": func() (transport.Net, error) {
			return &bindTestNetwork{addresses: []string{"127.0.0.1"}, listen: func(string, *net.UDPAddr) (transport.UDPConn, error) {
				return nil, errors.New("bind failure")
			}}, nil
		},
	} {
		t.Run(name, func(t *testing.T) {
			e, err := newEngineWithNetwork(discover, time.Second)
			if err != nil {
				t.Fatal(err)
			}
			defer e.close()
			if e.configuration(false).ICETransportPolicy != webrtc.ICETransportPolicyNoHost || e.configuration(true).ICETransportPolicy != webrtc.ICETransportPolicyRelay {
				t.Fatal("fallback exposed host addresses or bypassed relay-only policy")
			}
		})
	}
}

func localSTUN(t *testing.T) string {
	t.Helper()
	server, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = server.Close() })
	go func() {
		buf := make([]byte, 1500)
		for {
			n, sender, err := server.ReadFromUDP(buf)
			if err != nil {
				return
			}
			var request stun.Message
			if stun.Decode(buf[:n], &request) != nil || request.Type != stun.BindingRequest {
				continue
			}
			response := stun.MustBuild(stun.NewTransactionIDSetter(request.TransactionID), stun.BindingSuccess, stun.XORMappedAddress{IP: sender.IP, Port: sender.Port})
			if _, err := server.WriteToUDP(response.Raw, sender); err != nil {
				return
			}
		}
	}()
	return "stun:" + server.LocalAddr().String()
}

func TestStalledDiscoveryStillCarriesBidirectionalRTP(t *testing.T) {
	server := localSTUN(t)
	release := make(chan struct{})
	defer close(release)
	discover := func() (transport.Net, error) {
		<-release
		return &stdnet.Net{}, nil
	}
	start := time.Now()
	left, err := newEngineWithNetwork(discover, 50*time.Millisecond)
	if err != nil {
		t.Fatal(err)
	}
	defer left.close()
	right, err := newEngineWithNetwork(discover, 50*time.Millisecond)
	if err != nil {
		t.Fatal(err)
	}
	defer right.close()
	if time.Since(start) > 2*time.Second {
		t.Fatal("adapter discovery blocked engine startup")
	}
	for _, e := range []*engine{left, right} {
		if err := e.setICEServers([]iceServerJSON{{URLs: []string{server}}}); err != nil {
			t.Fatal(err)
		}
	}
	if err := right.addPeer("left", false, false, 17, 0); err != nil {
		t.Fatal(err)
	}
	if err := left.addPeer("right", true, false, 17, 0); err != nil {
		t.Fatal(err)
	}
	l, r := left.peer("right"), right.peer("left")
	lt, rt := &signalingTrace{}, &signalingTrace{}
	waitForLoopback(t, left, right, l, r, lt, rt, func() bool {
		return l.pc.ConnectionState() == webrtc.PeerConnectionStateConnected && r.pc.ConnectionState() == webrtc.PeerConnectionStateConnected
	})
	for _, trace := range []*signalingTrace{lt, rt} {
		if len(trace.candidates) == 0 {
			t.Fatal("no fallback candidates")
		}
		for _, candidate := range trace.candidates {
			if candidate != "" && !strings.Contains(candidate, " typ srflx") {
				t.Fatalf("expected STUN-only fallback, got %q", candidate)
			}
		}
	}
	payload := []byte{0xf8, 0xff, 0xfe}
	left.sendOpus(payload, 1, 1)
	right.sendOpus(payload, 1, 1)
	waitForRTPPayload(t, right.rtp, payload)
	waitForRTPPayload(t, left.rtp, payload)
}
