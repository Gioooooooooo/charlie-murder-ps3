# PS3 ↔ PS3 LAN Netplay for xenon2cell titles (L4D, Halo Reach)

## Executive Summary

**Goal:** Two PS3s running the same Xbox 360 game via xenon2cell find each other on
LAN and play multiplayer — System Link style.

**Feasibility: HIGH.** All the pieces exist:
- xenon2cell already has the full Winsock API surface stubbed (64-socket pool, select, sendto/recvfrom, bind, connect)
- PSL1GHT has complete BSD sockets (libnet.a, libnetctl.a) with UDP broadcast support
- Mayo1970's Halo CE PS3 port proves LAN + internet multiplayer works on PS3 homebrew using PSL1GHT sockets
- The main work is replacing the stub socket layer with real sockets and implementing XNet addressing

## Prior Art: Halo CE PS3 Port (Mayo1970)

- Source port based on ChupathingyCE open-source engine
- **Full LAN and internet multiplayer working** — crossplay with PC/Linux/Android/web
- Uses PSL1GHT Berkeley sockets directly
- PS3 uses 8-digit invite codes (can't paste URLs)
- Server browser works, can host and join games
- Repo: Mayo1970/halo-ce-ps3 (also ChupathingyCE/warthog-ps3)
- ioQuake3-PS3 also by Mayo1970: LAN discovery, internet server browser, master server, crossplay

**Key takeaway:** PSL1GHT networking is production-ready for multiplayer.

## Current State: xenon2cell Networking Stubs

File: `cellrt/xkernel/xk_imports2.cpp:1141-1358`

### What exists (all stubs):
| API | Current behavior | Needs |
|-----|-----------------|-------|
| `XNetStartup` | Returns 0 (OK) | Needs to init PSL1GHT net stack |
| `XNetGetTitleXnAddr` | Returns XNET_GET_XNADDR_NONE | Must return PS3's real LAN IP |
| `XNetGetConnectStatus` | Returns LOST | Must return PENDING → CONNECTED |
| `XNetXnAddrToInAddr` | Returns WSAENETDOWN | Must map XNADDR → real IP |
| `XNetInAddrToXnAddr` | Returns WSAENETDOWN | Must map real IP → XNADDR |
| `XNetQosListen` | No-op | Must broadcast host presence on UDP |
| `XNetQosLookup` | Allocates empty result, signals done | Must discover LAN hosts |
| `socket()` | Creates local stand-in (no real fd) | Must call PSL1GHT `socket()` |
| `bind()` | Records port locally | Must call PSL1GHT `bind()` |
| `send/sendto` | Drops data, returns byte count | Must call PSL1GHT `sendto()` |
| `recv/recvfrom` | Always WSAEWOULDBLOCK | Must call PSL1GHT `recvfrom()` |
| `select()` | Nothing readable, writes always ready | Must call PSL1GHT `select()` or poll |
| `connect()` | UDP: OK, TCP: WSAENETUNREACH | Must call PSL1GHT `connect()` |
| `XSessionCreate/Delete/JoinLocal` | No-ops (return 0) | May need real session tracking |

### Socket pool structure:
```c
#define MAX_SOCKETS 64
#define SOCKET_BASE 0x5C00u
struct xk_socket {
    int used;
    uint32_t type;
    uint16_t port;
    int nonblocking;
    volatile int closed;
};
```
Each slot needs a real PSL1GHT fd added: `int real_fd;`

## PSL1GHT Networking APIs

### Available headers:
- `<net/socket.h>` — socket, bind, connect, send, recv, sendto, recvfrom, listen, accept, select, shutdown
- `<netinet/in.h>` — sockaddr_in, AF_INET, SOCK_DGRAM, SOCK_STREAM, SO_BROADCAST, IP_MULTICAST
- `<net/netctl.h>` — netCtlInit, netCtlGetInfo (IP address, MAC, link state, MTU)
- `<netdb.h>` — DNS resolution (possibly incomplete)
- `<net/select.h>` — select() support

### Libraries to link:
- `-lnet` — BSD socket implementation
- `-lnetctl` — network status/configuration

### Initialization:
```c
#include <net/net.h>
#include <net/netctl.h>
netInitialize();      // init net stack
netCtlInit();         // init network control
```

### Getting PS3's IP:
```c
union net_ctl_info info;
netCtlGetInfo(NET_CTL_INFO_IP_ADDRESS, &info);
// info.ip_address is a string like "192.168.1.20"
```

## Xbox 360 System Link Protocol

### Discovery mechanism:
1. **Host** calls `XNetQosListen` → starts broadcasting presence on UDP port 3074
2. **Client** calls `XNetQosLookup` → sends probe packets, collects responses
3. Results populate XNQOS struct with peer XNADDRs, latency, bandwidth
4. Game uses XNADDRs to establish connections via `XNetXnAddrToInAddr` → socket

### XNADDR structure (36 bytes / 0x24):
```c
typedef struct {
    IN_ADDR  ina;        // IPv4 address
    IN_ADDR  inaOnline;  // Online IP (Xbox Live)
    WORD     wPortOnline;
    BYTE     abEnet[6];  // MAC address
    BYTE     abOnline[20]; // Online identifier
} XNADDR;
```

### Encryption concern:
- System Link on real 360 encrypts packets using per-title LAN keys
- Keys derived via HMAC from a fixed retail kernel key
- **For PS3→PS3 we control both endpoints** — we can either:
  - Implement the same crypto (compatible with real 360s on the network)
  - Skip crypto entirely (PS3-only mode, simpler)
  - Make it configurable

### Ports:
- **UDP 3074** — primary game traffic and QoS probes
- **UDP 88** — Kerberos/auth (Xbox Live, probably not needed for System Link)
- **TCP 3074** — may be used for reliable game traffic

## Implementation Plan

### Phase 1: Real Sockets (PS3→PS3, no crypto)

**Modify `xk_imports2.cpp`:**

1. Add PSL1GHT includes and init:
```cpp
#ifdef __PPU__
#include <net/net.h>
#include <net/socket.h>
#include <net/netctl.h>
#include <netinet/in.h>
#endif
```

2. Extend `xk_socket` with real fd:
```cpp
struct xk_socket {
    int used;
    uint32_t type;
    uint16_t port;
    int nonblocking;
    volatile int closed;
    int real_fd;    // PSL1GHT socket fd, -1 if not connected
};
```

3. `XNetStartup` → call `netInitialize()` + `netCtlInit()`
4. `XNetGetTitleXnAddr` → fill XNADDR with PS3's real IP from `netCtlGetInfo`
5. `XNetGetConnectStatus` → return CONNECTED instead of LOST
6. `socket()` → create real PSL1GHT socket alongside the pool entry
7. `bind()` → call real `bind()` with the port
8. `sendto()` → call real `sendto()` with the data the game gives us
9. `recvfrom()` → call real `recvfrom()` (non-blocking: return WSAEWOULDBLOCK if no data)
10. `select()` → call real `select()` on the real fds
11. `XNetXnAddrToInAddr` / `XNetInAddrToXnAddr` → pass through (XNADDR.ina IS the real IP)

### Phase 2: QoS Discovery

Implement `XNetQosListen` and `XNetQosLookup` using UDP broadcast:
- Host broadcasts a discovery packet on 255.255.255.255:3074
- Client listens on :3074 for broadcasts
- Discovery packet contains XNADDR + game session info

### Phase 3: Crypto (optional, for 360 compatibility)

If we want PS3↔360 System Link:
- Implement the XNet key derivation (HMAC from retail LAN key)
- Implement 3DES+SHA1-96 packet encryption/decryption
- Reference: xboxrecomp System Link PR (phobos665/xboxrecomp#63)

## Key Risks

1. **Byte order:** Xbox 360 is big-endian, PS3/Cell is big-endian → network byte order should match naturally
2. **XNADDR security fields:** Games may validate `abOnline`/`abEnet` — need to populate with plausible values
3. **Session management:** `XSessionCreate/JoinLocal` stubs might need real state tracking if the game uses them for connection setup
4. **Thread safety:** Socket operations from the game's network thread need to be safe with PSL1GHT's threading model
5. **Port 3074 on PS3:** Need to verify PSL1GHT allows binding to this port (should be fine — we're running as root on HEN)

## Testing Plan

1. Build xenon2cell with real sockets (Phase 1)
2. Launch L4D on both PS3s
3. Check xk_log output: should see real socket/bind/sendto calls instead of "local stand-in"
4. Navigate to System Link menu in L4D
5. Verify QoS discovery finds the other PS3
6. Join game and test gameplay

## References

- xenon2cell stub code: `cellrt/xkernel/xk_imports2.cpp:1141-1358`
- PSL1GHT socket header: `/usr/local/ps3dev/ppu/include/net/socket.h`
- PSL1GHT netctl header: `/usr/local/ps3dev/ppu/include/net/netctl.h`
- Mayo1970 Halo CE PS3: github.com/Mayo1970/halo-ce-ps3
- Xenia XNet implementation: github.com/xenia-project/xenia (src/xenia/kernel/xnet*)
- xboxrecomp System Link PR: github.com/phobos665/xboxrecomp (PR #63)
- DEF CON 30 Xbox Live protocol talk
