/*
 * net_web.c - the network of the browser build, in the place of xna_net.c (UDP) and xna_celllink.c (CellLink's files).
 *
 * A page has no UDP. The website's net.js, another worker, carries the relay's packets and the four texts (status, search,
 * ticket, answer) between the server and one block of shared memory, the box. This is the game's side of it. Searches on
 * the local network reach nobody, and without a box (signed out, or a local page) the player plays alone.
 *
 * The box, Module.box = { words: Int32Array, bytes: Uint8Array }: 0x8A100 bytes that start.js makes, 32-bit words, then the texts, then two rings.
 *   0 magic (0x314E4C43)  1 bell_game  2 bell_net  3 flags (1: CellLink answers)  4, 5 the relay's address and port
 *   6, 7 out: written, read   8, 9 in: written, read   10 lost: out was full   12 beat
 *   16 status  20 search  24 ticket  28 answer: { state, count, length }, state 0 empty, 1 being written, 2 full, 3 being read;
 *   the texts are at STATUS_AT and so on below
 *   0x6100 out: 128 packets, 0x32100 in: 256, each { length, up to 1404 bytes }
 * A bell rises by one after anything new for its side, and wakes who waits for it.
 */
#include <emscripten.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>
#include "xna_native.h"
#include "charlie_web.h"

enum { MAGIC = 0, BELL_GAME = 1, FLAGS = 3, RELAY_IP = 4, RELAY_PORT = 5, BEAT = 12, STATUS = 16, SEARCH = 20, TICKET = 24, FOUND = 28 };
enum { STATUS_AT = 0x0100, SEARCH_AT = 0x0900, TICKET_AT = 0x1100, FOUND_AT = 0x2100 };
#define MAX_TEXT 2048        /* what the game writes, and a ticket */
#define MAX_FOUND 4096
#define MAX_PACKET 1400      /* of the relay */

EM_JS(int, box_get, (int word), { return Module["box"] ? Atomics.load(Module["box"].words, word) : 0; })
EM_JS(void, box_add, (int word), { Atomics.add(Module["box"].words, word, 1); })

/* a datagram for net.js: dropped when the ring is full, as UDP would */
EM_JS(void, box_put, (const uint8_t* p, int n), {
    var w = Module["box"].words, at = Atomics.load(w, 6), slot = 0x6100 + (at & 127) * 1408;
    if (((at - Atomics.load(w, 7)) >>> 0) >= 128) { Atomics.add(w, 10, 1); return; }
    w[slot >> 2] = n;
    Module["box"].bytes.set(HEAPU8.subarray(p, p + n), slot + 4);
    Atomics.store(w, 6, at + 1);
    Atomics.add(w, 2, 1);
    Atomics.notify(w, 2);
})
/* the next datagram for the game, 0 if it has no use for it; -1: none */
EM_JS(int, box_take, (uint8_t* p, int max), {
    var w = Module["box"].words, at = Atomics.load(w, 9), slot = 0x32100 + (at & 255) * 1408, n;
    if (at === Atomics.load(w, 8)) return -1;
    n = w[slot >> 2] >>> 0;
    if (n > 1404 || n > max) n = 0;
    HEAPU8.set(Module["box"].bytes.subarray(slot + 4, slot + 4 + n), p);
    Atomics.store(w, 9, at + 1);
    return n;
})
/* a text, over one that nobody has read yet. Given up while net.js copies the old one: the game writes its status again. */
EM_JS(void, box_write, (int slot, int at, const uint8_t* p, int n), {
    var w = Module["box"].words;
    for (var i = 1; Atomics.compareExchange(w, slot, 0, 1) !== 0 && Atomics.compareExchange(w, slot, 2, 1) !== 2; i++) {
        if (i === 5) return;
        Atomics.wait(w, slot, 3, 1);
    }
    Module["box"].bytes.set(HEAPU8.subarray(p, p + n), at);
    w[slot + 2] = n;
    Atomics.add(w, slot + 1, 1);
    Atomics.store(w, slot, 2);
    Atomics.add(w, 2, 1);
    Atomics.notify(w, 2);
})
/* a text that is new; 0: none, or one that is too long (it is gone then) */
EM_JS(int, box_read, (int slot, int at, uint8_t* p, int max), {
    var w = Module["box"].words, n;
    if (Atomics.compareExchange(w, slot, 2, 3) !== 2) return 0;
    n = w[slot + 2] >>> 0;
    if (n > max) n = 0;
    HEAPU8.set(Module["box"].bytes.subarray(at, at + n), p);
    Atomics.store(w, slot, 0);
    Atomics.add(w, 2, 1);
    Atomics.notify(w, 2);
    return n;
})
/* until the bell is no longer the one that was seen; web/worker.js tells the page meanwhile that the game is alive */
EM_JS(void, box_wait, (int seen, int ms), { Atomics.wait(Module["box"].words, 1, seen, ms); Module["waited"](); })

int32_t xna_net_open(void) { return box_get(MAGIC) != 0; }
void xna_net_close(void) { }
int32_t xna_net_port(void) { return 3174; }          /* of a console's socket: CellLink accepts no status without one */

int32_t xna_net_random(cil_array* buf)
{
    return buf && buf->length >= 1 && buf->length <= 256 && getentropy(CIL_ARRAY_DATA(buf), (size_t)buf->length) == 0;
}

/* 32 bytes that web/start.js keeps beside the player's saves; 0: they could not be kept */
EM_JS(int, install_key, (uint8_t* p), { var k = Module["installKey"]; if (!k || k.length != 32) return 0; HEAPU8.set(k, p); return 1; })
int32_t xna_net_install_key(cil_array* key) { return key && key->length == 32 ? install_key(CIL_ARRAY_DATA(key)) : 0; }

void xna_net_send(uint32_t ip, int32_t port, cil_array* data, int32_t len)
{
    if (!data || len < 5 || len > data->length || len > MAX_PACKET || !ip || ip != (uint32_t)box_get(RELAY_IP) || port != box_get(RELAY_PORT)) return;
    if (memcmp(CIL_ARRAY_DATA(data), "CMR1", 4) == 0) box_put(CIL_ARRAY_DATA(data), len);
}
void xna_net_broadcast(cil_array* data, int32_t len) { (void)data; (void)len; }

int32_t xna_net_receive(cil_array* buf, uint32_t* ip, int32_t* port)
{
    int n;
    *ip = 0;
    *port = 0;
    if (!buf || !box_get(MAGIC)) return 0;
    while ((n = box_take(CIL_ARRAY_DATA(buf), buf->length)) == 0) { }
    if (n < 0) { box_add(BEAT); return 0; }
    *ip = (uint32_t)box_get(RELAY_IP);
    *port = box_get(RELAY_PORT);
    return n;
}

/* The game waits inside a frame for what only the network can bring, for up to 20 s: nothing else runs in this thread
   meanwhile, so the sound is mixed here. seen: the bell before the game last looked at everything. */
void xna_net_wait(int32_t us)
{
    static int seen;
    if (!box_get(MAGIC)) return;
    cma_web_pump(60);
    box_wait(seen, us < 5000 ? (us + 999) / 1000 : 5);
    seen = box_get(BELL_GAME);
}

/* web/start.js has cut it to what the game's fonts have */
cil_string* xna_net_player_name(void)
{
    const char* n = getenv("CM_PLAYER_NAME");
    return cil_string_from_utf8(n && *n ? n : "Player");
}

static void write_text(int slot, int at, cil_array* text, int32_t len)
{
    if (text && len > 0 && len <= text->length && len <= MAX_TEXT && box_get(MAGIC)) box_write(slot, at, CIL_ARRAY_DATA(text), len);
}
static int32_t read_text(int slot, int at, cil_array* buf, int32_t max)
{
    return buf && box_get(MAGIC) ? box_read(slot, at, CIL_ARRAY_DATA(buf), buf->length < max ? buf->length : max) : 0;
}

void xna_celllink_status(cil_array* text, int32_t length) { write_text(STATUS, STATUS_AT, text, length); }
void xna_celllink_close(cil_array* text, int32_t length) { write_text(STATUS, STATUS_AT, text, length); }
int32_t xna_celllink_ticket(cil_array* buf) { return read_text(TICKET, TICKET_AT, buf, MAX_TEXT); }
void xna_celllink_search(cil_array* text, int32_t length)
{
    if (!box_get(MAGIC)) return;
    box_read(FOUND, FOUND_AT, NULL, 0);                /* an answer to the search before */
    if (length > 0) write_text(SEARCH, SEARCH_AT, text, length);
    else box_write(SEARCH, SEARCH_AT, NULL, 0);        /* the search is over */
}
int32_t xna_celllink_found(cil_array* buf) { return read_text(FOUND, FOUND_AT, buf, MAX_FOUND); }
int32_t xna_celllink_managed(void) { return box_get(FLAGS) & 1; }
