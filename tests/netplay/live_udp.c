#define WIN32_LEAN_AND_MEAN
#include <winsock2.h>
#include <windows.h>
#include "live_udp.h"
#pragma comment(lib, "ws2_32.lib")

static SOCKET socks[8];
static int ports[8], count;

static SOCKET of(int port)
{
    int i;
    for (i = 0; i < count; i++) if (ports[i] == port) return socks[i];
    return INVALID_SOCKET;
}

/* the new socket's port, or 0 */
int32_t live_udp_open(void)
{
    struct sockaddr_in a;
    int size = sizeof(a);
    u_long nonblocking = 1;
    WSADATA wd;
    if (count == 8 || WSAStartup(MAKEWORD(2, 2), &wd) != 0) return 0;
    memset(&a, 0, sizeof(a));
    a.sin_family = AF_INET;
    a.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    socks[count] = socket(AF_INET, SOCK_DGRAM, 0);
    if (bind(socks[count], (struct sockaddr*)&a, sizeof(a)) != 0 || getsockname(socks[count], (struct sockaddr*)&a, &size) != 0) return 0;
    ioctlsocket(socks[count], FIONBIO, &nonblocking);
    ports[count] = ntohs(a.sin_port);
    return ports[count++];
}

void live_udp_send(int32_t from, uint32_t ip, int32_t port, cil_array* data, int32_t length)
{
    struct sockaddr_in a;
    if (ip != INADDR_LOOPBACK || length < 0 || length > data->length) abort();      /* never leaves this machine */
    memset(&a, 0, sizeof(a));
    a.sin_family = AF_INET;
    a.sin_addr.s_addr = htonl(ip);
    a.sin_port = htons((u_short)port);
    sendto(of(from), (const char*)CIL_ARRAY_DATA(data), length, 0, (struct sockaddr*)&a, sizeof(a));
}

int32_t live_udp_receive(int32_t at, cil_array* buffer, uint32_t* ip, int32_t* port)
{
    struct sockaddr_in a;
    int size, n, tries;
    for (tries = 0; tries < 64; tries++) {
        size = sizeof(a);
        n = recvfrom(of(at), (char*)CIL_ARRAY_DATA(buffer), buffer->length, 0, (struct sockaddr*)&a, &size);
        if (n < 0 && WSAGetLastError() == WSAEWOULDBLOCK) return 0;
        if (n <= 0) continue;       /* an earlier packet met a closed port */
        *ip = ntohl(a.sin_addr.s_addr);
        *port = ntohs(a.sin_port);
        return n;
    }
    return 0;
}

void live_sleep(int32_t ms) { Sleep((DWORD)ms); }
