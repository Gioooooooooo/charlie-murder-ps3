/* Sockets on 127.0.0.1 for the test that plays through the real relay (RelayTests.Live). The game's own
   xna_net.c is not used there: it would listen on the whole network at the game's ports. */
#ifndef LIVE_UDP_H
#define LIVE_UDP_H
#include "cil_runtime.h"
int32_t live_udp_open(void);
void live_udp_send(int32_t from, uint32_t ip, int32_t port, cil_array* data, int32_t length);
int32_t live_udp_receive(int32_t at, cil_array* buffer, uint32_t* ip, int32_t* port);
void live_sleep(int32_t ms);
#endif
