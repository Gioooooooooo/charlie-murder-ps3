/*
 * xna_net.c - UDP sockets for Microsoft.Xna.Framework.Net (xna/Xna/Net.cs): Winsock on the PC,
 * PSL1GHT's libnet on the PS3. The session protocol itself is in the C# layer.
 *
 * Several programs on one PC can play together (two PC builds, two RPCS3 instances): each takes
 * the first free port of a small range and discovery goes to the whole range.
 */
#if defined(_MSC_VER) && !defined(_CRT_SECURE_NO_WARNINGS)
#define _CRT_SECURE_NO_WARNINGS
#define _WINSOCK_DEPRECATED_NO_WARNINGS
#endif
#if defined(_WIN32)
#define _CRT_RAND_S
#define WIN32_LEAN_AND_MEAN
#include <winsock2.h>
#include <windows.h>
#endif
#include "xna_native.h"
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#if defined(__PPU__)
#include <sysmodule/sysmodule.h>
#include <net/net.h>
#include <net/socket.h>
#include <lv2/system.h>
#include <netinet/in.h>
typedef int sock_t;
#define NO_SOCK (-1)
#define LV2_NET_ECONNRESET 54
#else
typedef SOCKET sock_t;
#define NO_SOCK INVALID_SOCKET
#endif

#define NET_PORT 3174
#define NET_PORTS 4
#define MAX_BROADCAST 12

static sock_t g_sock = NO_SOCK;
static int g_port;
static uint32_t g_broadcast[MAX_BROADCAST];   /* host byte order */
static int g_nbroadcast;
static int g_loss;                            /* testing: percent of sent packets to drop (CM_NET_LOSS, PC) */
static int g_no_broadcast;                    /* testing: searches reach nobody, as between houses (CM_NET_NO_BROADCAST, PC) */

#if defined(__PPU__)
/* into cm_log.txt: on a real console nothing else shows why the network is not there */
static void net_log(const char* what, int rc, int err)
{
    char line[128];
    int n = snprintf(line, sizeof(line), "net: %s: %d, error %d\n", what, rc, err);
    cil_platform_write(1, line, (size_t)n);
    cil_platform_flush();
}
#endif

static void make_address(struct sockaddr_in* a, uint32_t ip, int port)
{
    memset(a, 0, sizeof(*a));
#if defined(__PPU__)
    a->sin_len = sizeof(*a);
#endif
    a->sin_family = AF_INET;
    a->sin_port = htons((uint16_t)port);
    a->sin_addr.s_addr = htonl(ip);
}

static int net_start(void)
{
    static int state;   /* 0 = not tried, 1 = ready, -1 = failed */
    if (state) return state > 0;
    state = -1;
#if defined(__PPU__)
    {
        int rc = sysModuleLoad(SYSMODULE_NET);
        if (rc < 0) { net_log("sysModuleLoad", rc, 0); return 0; }
        rc = netInitialize();       /* 0, or an error of either sign */
        if (rc != 0) { net_log("netInitialize", rc, 0); return 0; }
    }
#else
    {
        WSADATA wd;
        if (WSAStartup(MAKEWORD(2, 2), &wd) != 0) return 0;
    }
#endif
    state = 1;
    return 1;
}

static void find_broadcast_addresses(void)
{
    g_nbroadcast = 0;
    g_broadcast[g_nbroadcast++] = 0xFFFFFFFFu;
#if defined(_WIN32)
    {
        /* Windows sends 255.255.255.255 out of one adapter only: add loopback and every other one */
        char name[256];
        struct hostent* h;
        int i;
        g_broadcast[g_nbroadcast++] = 0x7F000001u;
        if (gethostname(name, sizeof(name)) == 0 && (h = gethostbyname(name)) != NULL && h->h_addrtype == AF_INET)
            for (i = 0; h->h_addr_list[i] && g_nbroadcast < MAX_BROADCAST; i++)
                g_broadcast[g_nbroadcast++] = ntohl(*(u_long*)h->h_addr_list[i]) | 0xFFu;
    }
#endif
}

/* 1 = the socket is open */
int32_t xna_net_open(void)
{
    struct sockaddr_in a;
    int on = 1, i;
    if (g_sock != NO_SOCK) return 1;
    if (!net_start()) return 0;
#if defined(__PPU__)
    g_sock = netSocket(AF_INET, SOCK_DGRAM, 0);
    if (g_sock < 0) { net_log("netSocket", g_sock, net_errno); g_sock = NO_SOCK; return 0; }
    netSetSockOpt(g_sock, SOL_SOCKET, SO_BROADCAST, &on, sizeof(on));
    netSetSockOpt(g_sock, SOL_SOCKET, SO_NBIO, &on, sizeof(on));
#else
    g_sock = socket(AF_INET, SOCK_DGRAM, 0);
    if (g_sock == NO_SOCK) return 0;
    {
        u_long nb = 1;
        int size = 256 * 1024;
        setsockopt(g_sock, SOL_SOCKET, SO_BROADCAST, (const char*)&on, sizeof(on));
        /* Otherwise Windows lets a program bound to one address (RPCS3) take the same port, and
           that program then gets the packets meant for this one. */
        setsockopt(g_sock, SOL_SOCKET, SO_EXCLUSIVEADDRUSE, (const char*)&on, sizeof(on));
        setsockopt(g_sock, SOL_SOCKET, SO_RCVBUF, (const char*)&size, sizeof(size));
        ioctlsocket(g_sock, FIONBIO, &nb);
    }
#endif
    for (i = 0; i < NET_PORTS; i++) {
        make_address(&a, 0, NET_PORT + i);
#if defined(__PPU__)
        if (netBind(g_sock, (struct sockaddr*)&a, sizeof(a)) == 0) break;
#else
        if (bind(g_sock, (struct sockaddr*)&a, sizeof(a)) == 0) break;
#endif
    }
    if (i == NET_PORTS) {
#if defined(__PPU__)
        net_log("netBind", -1, net_errno);
#endif
        xna_net_close();
        return 0;
    }
    g_port = NET_PORT + i;
    find_broadcast_addresses();
#if !defined(__PPU__)
    if (getenv("CM_NET_LOSS")) g_loss = atoi(getenv("CM_NET_LOSS"));
    g_no_broadcast = getenv("CM_NET_NO_BROADCAST") != NULL;
#endif
    return 1;
}

void xna_net_close(void)
{
    if (g_sock == NO_SOCK) return;
#if defined(__PPU__)
    netClose(g_sock);
#else
    closesocket(g_sock);
#endif
    g_sock = NO_SOCK;
}

int32_t xna_net_port(void) { return g_port; }

static int system_random(uint8_t* p, size_t n)
{
#if defined(__PPU__)
    return sysGetRandomNumber(p, n) == 0;
#else
    size_t i;
    for (i = 0; i < n; i += sizeof(unsigned int)) {
        unsigned int v = 0;
        size_t k = n - i < sizeof(v) ? n - i : sizeof(v);
        if (rand_s(&v) != 0) return 0;
        memcpy(p + i, &v, k);
    }
    return 1;
#endif
}

/* Keys, session ids and tokens: fills the array from the system's generator. 0 = it failed, and nothing
   may take its place. */
int32_t xna_net_random(cil_array* buf)
{
    if (!buf || buf->length < 1 || buf->length > 256) return 0;
    return system_random((uint8_t*)CIL_ARRAY_DATA(buf), (size_t)buf->length);
}

/* 32 random bytes that stay the same when the program starts again (NetCrypto.GoneProof), in
   <title>/net_install.bin. If the disk cannot keep them they last as long as the program, and the other
   players notice a restart by the time limit only. */
int32_t xna_net_install_key(cil_array* key)
{
    static uint8_t k[32];
    static int ready;
    if (!key || key->length != (int32_t)sizeof(k)) return 0;
    if (!ready) {
        char path[1100];
        FILE* f;
        size_t i, n = 0;
        int any = 0;
        snprintf(path, sizeof(path), "%snet_install.bin", cil_io_root());
        f = fopen(path, "rb");
        if (f) { n = fread(k, 1, sizeof(k), f); fclose(f); }
        for (i = 0; i < n; i++) any |= k[i];
        if (n != sizeof(k) || !any) {
            if (!system_random(k, sizeof(k))) return 0;
            f = fopen(path, "wb");
            if (f) { fwrite(k, 1, sizeof(k), f); fclose(f); }
        }
        ready = 1;
    }
    memcpy(CIL_ARRAY_DATA(key), k, sizeof(k));
    return 1;
}

static void send_to(uint32_t ip, int port, const void* data, int len)
{
    struct sockaddr_in a;
    if (g_loss && rand() % 100 < g_loss) return;
    make_address(&a, ip, port);
#if defined(__PPU__)
    {
        static int failures;
        int rc = (int)netSendTo(g_sock, data, (size_t)len, 0, (struct sockaddr*)&a, sizeof(a));
        if (rc < 0 && failures < 8) { failures++; net_log("netSendTo", rc, net_errno); }
    }
#else
    sendto(g_sock, (const char*)data, len, 0, (struct sockaddr*)&a, sizeof(a));
#endif
}

void xna_net_send(uint32_t ip, int32_t port, cil_array* data, int32_t len)
{
    if (g_sock == NO_SOCK || !data || len <= 0 || len > data->length) return;
    send_to(ip, port, CIL_ARRAY_DATA(data), len);
}

void xna_net_broadcast(cil_array* data, int32_t len)
{
    int i, p;
    if (g_sock == NO_SOCK || !data || len <= 0 || len > data->length || g_no_broadcast) return;
    for (i = 0; i < g_nbroadcast; i++)
        for (p = 0; p < NET_PORTS; p++) send_to(g_broadcast[i], NET_PORT + p, CIL_ARRAY_DATA(data), len);
}

/* bytes received into buf, 0 = nothing waiting */
int32_t xna_net_receive(cil_array* buf, uint32_t* ip, int32_t* port)
{
    int tries;
    *ip = 0;
    *port = 0;
    if (g_sock == NO_SOCK || !buf) return 0;
    for (tries = 0; tries < 64; tries++) {
        struct sockaddr_in from;
        int n;
        memset(&from, 0, sizeof(from));
#if defined(__PPU__)
        {
            socklen_t flen = sizeof(from);
            n = (int)netRecvFrom(g_sock, CIL_ARRAY_DATA(buf), (size_t)buf->length, 0, (struct sockaddr*)&from, &flen);
            if (n < 0 && (net_errno & 0xFF) != LV2_NET_ECONNRESET) return 0;
        }
#else
        {
            int flen = sizeof(from);
            n = recvfrom(g_sock, (char*)CIL_ARRAY_DATA(buf), buf->length, 0, (struct sockaddr*)&from, &flen);
            if (n < 0 && WSAGetLastError() == WSAEWOULDBLOCK) return 0;
        }
#endif
        /* Windows (also under RPCS3) reports an earlier send to a closed port as an error here */
        if (n <= 0) continue;
        *ip = ntohl(from.sin_addr.s_addr);
        *port = ntohs(from.sin_port);
        return n;
    }
    return 0;
}

/* The game asks again and again whether something has arrived (the browser build waits for its network here) */
void xna_net_wait(int32_t us) { xna_sleep_us(us); }

/* The name other players see: the first line of <title>/player_name.txt, else "Player". */
cil_string* xna_net_player_name(void)
{
    char path[1100], line[64] = "";
    char name[20];
    int i, n = 0;
    FILE* f;
    const char* src = line;
#if !defined(__PPU__)
    if (getenv("CM_PLAYER_NAME")) src = getenv("CM_PLAYER_NAME");
#endif
    if (src == line) {
        snprintf(path, sizeof(path), "%splayer_name.txt", cil_io_root());
        f = fopen(path, "rb");
        if (f) {
            if (!fgets(line, sizeof(line), f)) line[0] = 0;
            fclose(f);
        }
    }
    /* up to 16 characters (a CellLink handle) that the game's fonts have */
    for (i = 0; src[i] && n < 16; i++) {
        char c = src[i];
        if ((c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_' || c == ' ') name[n++] = c;
    }
    while (n > 0 && name[n - 1] == ' ') n--;
    name[n] = 0;
    return cil_string_from_utf8(n ? name : "Player");
}
