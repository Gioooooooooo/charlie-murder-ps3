/*
 * charlie_web.c - the browser's side of the game loop, the pads, and stand-ins for what a page has not:
 * UDP sockets (xna_net.c) and CellLink's files (xna_celllink.c).
 *
 * main() runs Game.Run, which sets everything up and returns (xna_host_loop). Then web/worker.js calls
 * xna_web_frame for every picture the display asks for.
 */
#include <emscripten.h>
#include <stdio.h>
#include <stdlib.h>
#include <unistd.h>
#include "xna_native.h"
#include "charlie_web.h"

/* Game.HostFrame, compiled by cil2c */
extern uint8_t m_Microsoft__Xna__Framework__Game_MHostFrame_SSystem__Boolean(void);

/* the page is told from C# (Game.Run asks xna_host_loop) that main may return and the program goes on */
__attribute__((constructor)) static void keep_alive(void) { cil_web_keep_alive = 1; }

static double g_gc_ms, g_audio_ms;
static int g_gcs;

EMSCRIPTEN_KEEPALIVE int xna_web_frame(void)
{
    int go = m_Microsoft__Xna__Framework__Game_MHostFrame_SSystem__Boolean();
    double t = emscripten_get_now(), t1;
    g_gcs += cil_gc_safepoint();           /* no compiled method is running here */
    t1 = emscripten_get_now();
    g_gc_ms += t1 - t;
    cma_web_pump(60);
    g_audio_ms += emscripten_get_now() - t1;
    return go;
}

/* since the last call: ms in WebGL, ms collecting, collections, ms of sound; totals: draw calls, sprites,
   pictures; now: textures' bytes, the collector's bytes */
EMSCRIPTEN_KEEPALIVE void xna_web_stats(double* out)
{
    cmgfx_stats s;
    cmgfx_get_stats(&s);
    out[0] = cmgfx_web_submit_ms(); out[1] = g_gc_ms; out[2] = g_gcs; out[3] = g_audio_ms;
    out[4] = (double)s.draw_calls; out[5] = (double)s.sprites; out[6] = (double)s.frames;
    out[7] = (double)s.local_bytes_in_use; out[8] = (double)cil_gc_total_memory();
    g_gc_ms = g_audio_ms = 0; g_gcs = 0;
}

/* Called by web/files.js when a file has been fetched: a level's load is one long frame. */
EMSCRIPTEN_KEEPALIVE void xna_web_fetched(void) { cma_web_pump(400); }

/* ---------------------------------------------------------------- pads */

/* Module.pads = Int32Array in shared memory, 8 words a pad: connected, buttons (XNA's bits), 6 axes * 32767 */
EM_JS(int, pad_word, (int i), { return Module["pads"] ? Atomics.load(Module["pads"], i) : 0; })

int xna_web_pad(int32_t index, uint32_t* buttons, float* axes)
{
    int i;
    if (index < 0 || index > 3) return 0;
    *buttons = (uint32_t)pad_word(index * 8 + 1);
    for (i = 0; i < 6; i++) axes[i] = (float)pad_word(index * 8 + 2 + i) / 32767.0f;
    return pad_word(index * 8) || index == 0;      /* the keyboard is pad 1 */
}

/* ---------------------------------------------------------------- no network */

int32_t xna_net_open(void) { return 0; }
void xna_net_close(void) { }
int32_t xna_net_port(void) { return 0; }
int32_t xna_net_random(cil_array* buf)
{
    uint8_t* p = CIL_ARRAY_DATA(cil_nullchk(buf));
    int32_t i, n;
    for (i = 0; i < buf->length; i += n) {
        n = buf->length - i > 256 ? 256 : buf->length - i;
        if (getentropy(p + i, (size_t)n) != 0) return 0;
    }
    return 1;
}
int32_t xna_net_install_key(cil_array* key) { return xna_net_random(key); }
void xna_net_send(uint32_t ip, int32_t port, cil_array* data, int32_t len) { (void)ip; (void)port; (void)data; (void)len; }
void xna_net_broadcast(cil_array* data, int32_t len) { (void)data; (void)len; }
int32_t xna_net_receive(cil_array* buf, uint32_t* ip, int32_t* port) { (void)buf; *ip = 0; *port = 0; return 0; }
cil_string* xna_net_player_name(void)
{
    const char* n = getenv("CM_PLAYER_NAME");
    return cil_string_from_utf8(n && *n ? n : "Player");
}

void xna_celllink_status(cil_array* text, int32_t length) { (void)text; (void)length; }
void xna_celllink_close(cil_array* text, int32_t length) { (void)text; (void)length; }
int32_t xna_celllink_ticket(cil_array* buf) { (void)buf; return 0; }
void xna_celllink_search(cil_array* text, int32_t length) { (void)text; (void)length; }
int32_t xna_celllink_found(cil_array* buf) { (void)buf; return 0; }
int32_t xna_celllink_managed(void) { return 0; }
