package main

import (
	"fmt"
	"net"
	"os"
	"time"
	"unsafe"

	"github.com/pion/transport/v4"
	"github.com/pion/transport/v4/stdnet"
	"golang.org/x/sys/windows"
)

func init() {
	discoverHostNetwork = windowsNetwork
}

type adapterNetwork struct {
	stdnet.Net
	interfaces []*transport.Interface
}

func (n *adapterNetwork) Interfaces() ([]*transport.Interface, error) {
	return n.interfaces, nil
}

func (n *adapterNetwork) InterfaceByIndex(index int) (*transport.Interface, error) {
	for _, iface := range n.interfaces {
		if iface.Index == index {
			return iface, nil
		}
	}
	return nil, transport.ErrInterfaceNotFound
}

func (n *adapterNetwork) InterfaceByName(name string) (*transport.Interface, error) {
	for _, iface := range n.interfaces {
		if iface.Name == name {
			return iface, nil
		}
	}
	return nil, transport.ErrInterfaceNotFound
}

func windowsNetwork() (transport.Net, error) {
	const flags = windows.GAA_FLAG_SKIP_ANYCAST | windows.GAA_FLAG_SKIP_MULTICAST | windows.GAA_FLAG_SKIP_DNS_SERVER
	var size uint32 = 15000
	var head *windows.IpAdapterAddresses
	for attempt := 1; ; attempt++ {
		buf := make([]byte, size)
		head = (*windows.IpAdapterAddresses)(unsafe.Pointer(&buf[0]))
		started := time.Now()
		fmt.Fprintf(os.Stderr, "pc-capture: startup stage=pion-get-adapters-addresses attempt=%d bytes=%d\n", attempt, size)
		err := windows.GetAdaptersAddresses(windows.AF_UNSPEC, flags, 0, head, &size)
		fmt.Fprintf(os.Stderr, "pc-capture: startup stage=pion-get-adapters-result code=%d bytes=%d elapsedMs=%d\n", networkErrorCode(err), size, time.Since(started).Milliseconds())
		if err == windows.ERROR_BUFFER_OVERFLOW && size > uint32(len(buf)) && attempt < 3 {
			continue
		}
		if err != nil {
			return nil, err
		}
		break
	}
	n := &adapterNetwork{}
	for a := head; a != nil; a = a.Next {
		if a.OperStatus != windows.IfOperStatusUp {
			continue
		}
		index := a.IfIndex
		if index == 0 {
			index = a.Ipv6IfIndex
		}
		flags := net.FlagUp | net.FlagRunning
		if a.IfType == windows.IF_TYPE_SOFTWARE_LOOPBACK {
			flags |= net.FlagLoopback
		}
		iface := transport.NewInterface(net.Interface{
			Index: int(index), MTU: int(int32(a.Mtu)), Flags: flags,
			Name: windows.UTF16PtrToString(a.FriendlyName),
		})
		count := 0
		for u := a.FirstUnicastAddress; u != nil; u = u.Next {
			if u.DadState != windows.IpDadStatePreferred && u.DadState != windows.IpDadStateDeprecated {
				continue
			}
			ip := u.Address.IP()
			if ip == nil {
				continue
			}
			iface.AddAddress(&net.IPNet{IP: ip, Mask: net.CIDRMask(int(u.OnLinkPrefixLength), len(ip)*8)})
			count++
		}
		fmt.Fprintf(os.Stderr, "pc-capture: detail stage=pion-adapter ifIndex=%d type=%d addresses=%d mtu=%d\n", index, a.IfType, count, iface.MTU)
		if count > 0 {
			n.interfaces = append(n.interfaces, iface)
		}
	}
	return n, nil
}
