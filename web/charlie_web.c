/*
 * charlie_web.c - the browser's side of the game loop, and the pad.
 *
 * main() runs Game.Run, which sets everything up and returns (xna_host_loop). Then web/worker.js calls
 * xna_web_frame for every picture the display asks for.
 */
#include <emscripten.h>
#include "xna_native.h"
#include "charlie_web.h"

/* Game.HostFrame, compiled by cil2c */
extern uint8_t m_Microsoft__Xna__Framework__Game_MHostFrame_SSystem__Boolean(void);

static double g_stats[10];

EMSCRIPTEN_KEEPALIVE int xna_web_frame(void)
{
    int64_t bytes = cil_gc_total_memory();
    int go = m_Microsoft__Xna__Framework__Game_MHostFrame_SSystem__Boolean();
    double t = emscripten_get_now(), t1;
    cma_web_pump(60);
    t1 = emscripten_get_now();
    g_stats[2] += t1 - t;
    if (cil_gc_total_memory() - bytes > 1 << 20) cil_gc_collect();     /* a level was loaded (3 MB): nobody sees another 15 ms */
    if (cil_gc_safepoint()) {              /* no compiled method is running here */
        g_stats[4]++;
        cma_web_pump(60);                  /* that took a while */
    }
    g_stats[1] += emscripten_get_now() - t1;
    return go;
}

/* since the start: ms drawing, collecting, mixing sound, uploading textures, then collections, draw calls, sprites, pictures;
   now: the textures' bytes, the collector's bytes */
EMSCRIPTEN_KEEPALIVE const double* xna_web_stats(void)
{
    cmgfx_stats s;
    cmgfx_get_stats(&s);
    cmgfx_web_ms(&g_stats[0], &g_stats[3]);
    g_stats[5] = (double)s.draw_calls; g_stats[6] = (double)s.sprites; g_stats[7] = (double)s.frames;
    g_stats[8] = (double)s.local_bytes_in_use; g_stats[9] = (double)cil_gc_total_memory();
    return g_stats;
}

/* Called by web/worker.js for every file of a level's load, which is one long frame. */
EMSCRIPTEN_KEEPALIVE void xna_web_fetched(void) { cma_web_pump(400); }

/* ----------------------------------------------------------------- pad */

/* Module.pad = Int32Array in shared memory: the buttons (XNA's bits), then 6 axes * 32767. All that the player has is one pad (input() in web/start.js) */
EM_JS(int, pad_word, (int i), { return Module["pad"] ? Atomics.load(Module["pad"], i) : 0; })

int xna_web_pad(int32_t index, uint32_t* buttons, float* axes)
{
    int i;
    if (index) return 0;
    *buttons = (uint32_t)pad_word(0);
    for (i = 0; i < 6; i++) axes[i] = (float)pad_word(1 + i) / 32767.0f;
    return 1;
}
