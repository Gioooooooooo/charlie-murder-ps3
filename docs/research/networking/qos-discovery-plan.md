# XNetQos Discovery — Implementation Plan for xenon2cell

## Status
Phase 1 (real sockets) needs to be **reimplemented** — the previous session's edits were not saved to disk. The source file `xk_imports2.cpp` still has all the original no-network stubs. The Makefiles already have `-lnet -lnetctl`.

This document covers both Phase 1 (real sockets) and Phase 2 (QoS discovery).

## Reference Implementations

### Primary: Xendroid-Plus (peer-to-peer UDP, what we use)
Xbox 360 emulator for Android, Xenia fork. PR #115 (commit fc9ed6b, merged Nov 8 2026). BSD licensed.
- `systemlink.cc` / `systemlink.h` — QoS probe/answer protocol, address management
- `xam_net.cc` — XNet API wiring
- Pure LAN, no server needed. Tested with Halo 3 and Borderlands 2.

### Secondary: AdrianCassar/xenia-canary (server-backed, for reference only)
Uses REST API server for QoS (not suitable for us). Confirms struct layouts. 500+ tested titles.
Has `XNetQosLookup` with multiple QoS implemented (v6.0.0), XLink Kai support.

### Also examined: xboxrecomp PR #63 (original Xbox, not 360)
Virtual NIC + UDP tunnel for OG Xbox System Link. Full 3DES-CBC + SHA1-96 crypto.
Not applicable to our Xbox 360 QoS work, but confirms cross-play with real consoles works.

## Data Structures

### XNADDR (0x24 = 36 bytes, big-endian)
```
offset 0x00: uint32_t ina          // IPv4 address (network byte order)
offset 0x04: uint32_t inaOnline    // Online IP (unused for LAN)
offset 0x08: uint16_t wPortOnline  // Online port (unused)
offset 0x0A: uint8_t  abEnet[6]   // MAC address
offset 0x10: uint8_t  abOnline[20] // Online identity — MUST be populated:
                                    //   +0: local IP (big-endian u32)
                                    //   +4: hash of machine ID (u32)
                                    //   +8: machine ID (u64, 0xFA00 prefix + MAC)
                                    //   +16: platform byte (1 = Xbox 360)
                                    //   Games use abOnline to tell consoles apart!
```

### XNKID (8 bytes)
```
uint8_t ab[8]  // Session key ID, opaque to the network layer
```

### XNQOS (8 + N * 0x18 bytes, guest memory)
```
offset 0: uint32_t count           // total entries
offset 4: uint32_t count_pending   // entries still being probed (game polls this)
offset 8: XNQOSINFO[count]        // 0x18 bytes each
// After the array: pre-allocated data buffers (1024 bytes each per entry)
```

### XNQOSINFO (0x18 = 24 bytes each)
```
offset 0x00: uint8_t  flags            // bitmask:
                                        //   0x01 = COMPLETE (probing finished for this entry)
                                        //   0x02 = TARGET_CONTACTED (got at least one reply)
                                        //   0x04 = TARGET_DISABLED (host not accepting players)
                                        //   0x08 = DATA_RECEIVED (data blob received)
                                        //   0x10 = PARTIAL_COMPLETE
offset 0x01: uint8_t  reserved
offset 0x02: uint16_t probes_xmit      // probes sent
offset 0x04: uint16_t probes_recv      // probes received back
offset 0x06: uint16_t data_len         // bytes of custom data received
offset 0x08: uint32_t data_ptr         // guest pointer to data buffer (pre-allocated by Lookup)
offset 0x0C: uint16_t rtt_min_in_msecs
offset 0x0E: uint16_t rtt_med_in_msecs
offset 0x10: uint32_t up_bits_per_sec  // 100000000 (100 Mbps) when contacted
offset 0x14: uint32_t down_bits_per_sec// 100000000 (100 Mbps) when contacted
```

### XNetQosListen flags
```
XNET_QOS_LISTEN_ENABLE         = 0x01  // Start/resume answering probes
XNET_QOS_LISTEN_DISABLE        = 0x02  // Stop answering (but keep registered)
XNET_QOS_LISTEN_SET_DATA       = 0x04  // Update the data blob
XNET_QOS_LISTEN_SET_BITSPERSEC = 0x08  // Update bandwidth (unused)
XNET_QOS_LISTEN_RELEASE        = 0x10  // Unregister completely
```

### XNetStartupParams defaults (from xenia)
```
cfgQosDataLimitDiv4 = 64        // max data = 256 bytes per entry
cfgQosProbeTimeoutInSeconds = 2
cfgQosProbeRetries = 3
cfgQosSrvMaxSimultaneousResponses = 8
```

## Wire Protocol (UDP port 13074)

### Probe packet (14 bytes)
```
bytes 0-3:   magic "XQOS" (0x58, 0x51, 0x4F, 0x53)
byte  4:     kind = 1 (PROBE)
byte  5:     sequence (0 to probes-1)
bytes 6-13:  XNKID (8 bytes, session key)
```

### Answer packet (16 + data_len bytes)
```
bytes 0-3:   magic "XQOS"
byte  4:     kind = 2 (ANSWER, taking players) or 3 (DISABLED, full/not accepting)
byte  5:     sequence (echoed from probe)
bytes 6-13:  XNKID (echoed)
bytes 14-15: data_len (big-endian uint16)
bytes 16+:   data blob (up to 1024 bytes, game-specific: map, players, mode, etc.)
```

### Constants
```c
#define QOS_PORT           13074
#define QOS_HEADER         14      // magic + kind + seq + XNKID
#define QOS_DATA_MAX       1024
#define QOS_PROBES_MAX     8
#define QOS_PROBE_TIMEOUT  500     // ms per probe
#define QOS_BITS_PER_SEC   100000000  // 100 Mbps (hardcoded LAN value)
```

## How L4D System Link Discovery Works

### Source Engine flow (from matchmakinghost.cpp analysis)

**Host creates a game:**
1. `XSessionCreate` → our existing no-op returns success
2. `UpdateSessionReplyData()` calls `XNetQosListen(&kid, data, size, bps, ENABLE | SET_DATA)`
3. Host opens a `systemlinkport` UDP socket for broadcast discovery (Xbox 360 only)
4. During map load: `XNetQosListen` with `DISABLE` flag → re-enables after load
5. On shutdown: `XNetQosListen` with `RELEASE` flag

**Client searches for games:**
1. Source Engine broadcasts on its `systemlinkport` via regular Winsock `sendto` (Phase 1)
2. Host's game code receives broadcast, replies with its XNADDR
3. Game collects XNADDR list from broadcast responses
4. Game calls `XNetQosLookup(count, addrs, kids, keys, ..., probes, event, &qos)`
5. For each XNADDR: probe goes to IP:13074, response has lobby metadata
6. System Link menu displays results with map/player/mode info

**Key insight:** L4D uses BOTH broadcast discovery (through regular sockets) AND QoS probes (through the XNet layer). Both must work for the server list to populate.

## Critical Implementation Details (from Xendroid-Plus deep dive)

### 1. XNADDR.abOnline must be populated
Games use abOnline to tell consoles apart. Zeroing it (which our stub does) may cause
games to reject peers or get confused. Fill it with:
- +0: local IP (big-endian)
- +4: hash of machine ID
- +8: machine ID (0xFA00000000000000 | 48-bit MAC)
- +16: platform byte (use 1 for Xbox 360 compatibility)

### 2. XNetXnAddrToInAddr needs an address cache
When the game resolves XNADDR → IP, store the full XNADDR keyed by IP.
XNetInAddrToXnAddr (the reverse) looks it up from this cache.
This lets games round-trip through address translation without losing identity fields.

### 3. QoS listener XNKID fallback
If a probe arrives with an unknown session key, reply with the most recently enabled
listener's data. Games sometimes probe with a different key than what the host registered.

### 4. QoS allocation includes data buffers
Each XNQOSINFO entry needs 1024 bytes pre-allocated after the array.
`data_ptr` is pre-filled pointing to these buffers. The probe thread copies received
data directly into these buffers.

### 5. QoS lookup is truly async
Each target gets its own worker thread. `count_pending` is decremented atomically as
each finishes. The event is signaled only when `count_pending` reaches 0.
The game polls `count_pending` while waiting.

## Implementation Plan for xk_imports2.cpp

### Phase 1: Real Sockets (replace all stubs)

Add at the top of the NetDll section:
```cpp
#include <net/net.h>
#include <net/netctl.h>
```

Add initialization:
```cpp
static bool s_net_up;
static uint32_t s_local_ip;    // network byte order
static uint8_t  s_local_mac[6];

static void net_ensure_up() {
    if (s_net_up) return;
    netInitialize();
    netCtlInit();
    union net_ctl_info info;
    if (netCtlGetInfo(NET_CTL_INFO_IP_ADDRESS, &info) == 0)
        s_local_ip = ntohl(inet_addr(info.ip_address)); // store as host order
    if (netCtlGetInfo(NET_CTL_INFO_ENET_ADDR, &info) == 0)
        sscanf(info.enet_addr, "%hhx:%hhx:%hhx:%hhx:%hhx:%hhx",
               &s_local_mac[0], &s_local_mac[1], &s_local_mac[2],
               &s_local_mac[3], &s_local_mac[4], &s_local_mac[5]);
    s_net_up = true;
    xk_log("x2c-net: up, IP %s, MAC %02x:%02x:%02x:%02x:%02x:%02x",
           info.ip_address, s_local_mac[0], s_local_mac[1], s_local_mac[2],
           s_local_mac[3], s_local_mac[4], s_local_mac[5]);
}
```

Extend xk_socket:
```cpp
struct xk_socket { int used; int fd; uint32_t type; uint16_t port; int nonblocking; volatile int closed; };
```

Replace each stub:
- `XNetStartup/WSAStartup` → call `net_ensure_up()`
- `XNetGetTitleXnAddr` → fill XNADDR with real IP/MAC + synthetic abOnline
- `XNetGetConnectStatus` → return CONNECTED (2) instead of LOST (3)
- `XNetXnAddrToInAddr` → return xnaddr.ina, cache the full XNADDR
- `XNetInAddrToXnAddr` → lookup from cache, or construct from IP
- `socket()` → `netSocket()`, auto-enable SO_BROADCAST on UDP
- `closesocket()` → `netClose()`
- `setsockopt()` → `netSetSockOpt()` with Winsock→PSL1GHT constant mapping
- `ioctlsocket()` FIONBIO → `netSetSockOpt(SO_NBIO)`
- `bind()` → `netBind()` with sockaddr conversion
- `getsockname()` → `netGetSockName()`
- `listen()` → `netListen()`
- `accept()` → `netAccept()` + allocate new socket slot
- `connect()` → `netConnect()`
- `send/recv/sendto/recvfrom` → `netSend/netRecv/netSendTo/netRecvFrom`
- `WSASendTo` → gather WSABUF entries, `netSendTo`
- `select()` → translate Winsock fd_set ↔ PSL1GHT fd_set, call `netSelect`

### Phase 2: QoS Discovery

**Static state:**
```cpp
#define QOS_PORT       13074
#define QOS_DATA_MAX   1024

static struct {
    uint8_t  kid[8];
    bool     enabled;
    uint8_t  data[QOS_DATA_MAX];
    uint16_t data_len;
} s_qos_listener;
static int s_qos_listen_fd = -1;
static sys_ppu_thread_t s_qos_tid;
static volatile bool s_qos_running;
```

**XNetQosListen replacement:**
- Parse flags (ENABLE/DISABLE/SET_DATA/RELEASE)
- Store XNKID and data blob
- On first ENABLE: create UDP socket on port 13074, start listener thread
- Listener thread: `netRecvFrom` loop, validate "XQOS" magic, reply with data blob
- XNKID fallback: if probe's XNKID doesn't match, reply anyway (most recent listener)
- On RELEASE: set enabled=false, leave thread running (will be reused)

**XNetQosLookup replacement:**
- Allocate XNQOS + XNQOSINFO[count] + data buffers (1024 each) in guest heap
  - Total: 8 + count * 0x18 + count * 1024
- Pre-fill data_ptr for each entry pointing to its buffer
- Set count_pending = count
- For each XNADDR: start a worker thread (sys_ppu_thread_create) that:
  - Creates temp UDP socket
  - Sends `probes` probe packets to IP:13074
  - Waits 500ms per probe for reply (using netSelect)
  - Fills XNQOSINFO (flags, RTT, data, probe counts)
  - Decrements count_pending atomically (__sync_sub_and_fetch)
  - When count_pending hits 0: signal event handle
- Return 0 immediately (lookup is async)
- Note: for small counts (1-4), could use a single thread with sequential probes

### PSL1GHT-specific differences from Xendroid-Plus:
- Use `netSocket/netBind/netSendTo/netRecvFrom/netClose` (PSL1GHT prefixed API)
- Use `sys_ppu_thread_create` for threads (not std::thread)
- Use `xk_heap_alloc/xk_st*/xk_ld*` for guest memory
- Use `signal_handle()` to signal guest events
- PSL1GHT `sockaddr_in` has `sin_len` field (BSD-style)
- No port remapping needed (we bind to real ports directly)
- Single listener (one game at a time), no need for a map

### Files to modify:
- `cellrt/xkernel/xk_imports2.cpp` — all changes go here
- No Makefile changes needed (`-lnet -lnetctl` already added)

## Testing Strategy

### RPCS3 (quick iteration):
- RPCS3 implements `sys_net_bnet_*` syscalls, mapping to real host sockets
- Set Network Status to "Connected" in RPCS3 settings
- UDP broadcast (255.255.255.255) support is uncertain — may need XLink Kai bridge
- Can test RPCS3 ↔ real PS3 for QoS probes (unicast works for sure)

### Real PS3 (definitive test):
1. Build and deploy l4d_net.fake.self to PS3
2. Boot L4D, check xk_log for:
   - `x2c-net: up, IP 192.168.x.x` (Phase 1 init)
   - `x2c-net: socket(af 2, type 2, proto 17) -> fd X` (real sockets)
   - Real sendto/recvfrom calls instead of dropped data
3. Navigate to System Link menu
4. With two PS3s:
   - PS3-A hosts a game → QosListen publishes session
   - PS3-B searches → QosLookup probes PS3-A:13074 → gets response
   - PS3-B sees PS3-A's game in the server list
5. Join and test gameplay

## Resources

- **Xendroid-Plus systemlink.cc** (commit fc9ed6b) — full QoS probe/answer code, BSD licensed
- **Xendroid-Plus xam_net.cc** — XNet API wiring (QosListen/Lookup/Release, address functions)
- **AdrianCassar/xenia-canary** — 500+ titles tested, REST QoS (server), XLink Kai support
- **Xenia xam_net.cc** (upstream) — XNQOS/XNQOSINFO struct definitions with static_asserts
- **Source Engine matchmakinghost.cpp** (hl2sdk) — L4D System Link flow, QoS lifecycle
- **xboxdevwiki System Link** — protocol overview, encryption details
- **xboxrecomp PR #63** — OG Xbox System Link (NIC + crypto), confirms cross-play works
- **PSL1GHT net headers** — `/usr/local/ps3dev/ppu/include/net/*.h`
- **Mayo1970 Halo CE PS3** — proves PSL1GHT LAN multiplayer works in production
- **RPCS3** — sys_net_bnet_* implemented, can test with real PS3 (XLink Kai for broadcast)
