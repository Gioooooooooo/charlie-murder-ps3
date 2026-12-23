/*
 * cmaudio_web.c - browser side of cmaudio (cmaudio_platform.h).
 *
 * One thread does everything: the frame loop and the file loads call cma_web_pump, which tops up a ring in
 * shared memory that an AudioWorklet of the page plays from (web/start.js, web/worklet.js). Until the browser lets sound start (after
 * the first key or click), and in Node, blocks are mixed by the clock and dropped, so cues still come to their end.
 */
#include <emscripten.h>
#include <stdio.h>
#include <stdlib.h>
#include "cmaudio_platform.h"
#include "charlie_web.h"

struct cma_file { FILE* f; int64_t size; };

cma_file* cma_file_open(const char* path)
{
    cma_file* cf;
    FILE* f = fopen(path, "rb");
    if (!f) return NULL;
    cf = malloc(sizeof(*cf));
    if (!cf) { fclose(f); return NULL; }
    cf->f = f;
    setvbuf(f, NULL, _IONBF, 0);      /* the reads are large, and web/files.js keeps blocks of its own */
    fseek(f, 0, SEEK_END);
    cf->size = ftell(f);
    return cf;
}
int64_t cma_file_size(cma_file* f) { return f ? f->size : -1; }
int64_t cma_file_read_at(cma_file* f, uint64_t offset, void* buf, uint32_t size)
{
    if (!f || fseek(f->f, (long)offset, SEEK_SET) != 0) return -1;
    return (int64_t)fread(buf, 1, size, f->f);
}
void cma_file_close(cma_file* f) { if (f) { fclose(f->f); free(f); } }

int cma_lock_init(void) { return 0; }
void cma_lock(void) { }
void cma_unlock(void) { }
int cma_thread_start(void (*fn)(void*), void* arg, const char* name, int realtime)
{
    (void)fn; (void)arg; (void)name; (void)realtime;
    return 0;                           /* cma_web_pump does the stream thread's work */
}
void cma_sleep_ms(int ms) { (void)ms; }
int64_t cma_now_us(void) { return (int64_t)(emscripten_get_now() * 1000.0); }

/* Module.audioRing = { ctl: Int32Array [written, read, playing, underruns], data: Float32Array, frames } */
EM_JS(int, ring_queued, (void), {          /* frames waiting, -1: nobody is listening */
    var r = Module["audioRing"];
    return r && Atomics.load(r.ctl, 2) ? (Atomics.load(r.ctl, 0) - Atomics.load(r.ctl, 1)) | 0 : -1;
})
EM_JS(void, ring_put, (const float* p, int frames), {
    var r = Module["audioRing"], w = Atomics.load(r.ctl, 0), at = (w >>> 0) % r.frames;     /* frames divides 2^32, and is a multiple of a block */
    r.data.set(HEAPF32.subarray(p >> 2, (p >> 2) + frames * 2), at * 2);
    Atomics.store(r.ctl, 0, (w + frames) | 0);
})
EM_JS(int, ring_underruns, (void), { return Module["audioRing"] ? Atomics.load(Module["audioRing"].ctl, 3) : 0; })

static int g_open, g_busy;
static int64_t g_t0, g_dropped;

void cma_web_pump(int ahead_ms)
{
    static float block[CMA_BLOCK * 2];
    int queued, want = CMA_RATE / 1000 * ahead_ms, n = 0;
    if (!g_open || g_busy) return;      /* busy: a stream's file is being opened */
    g_busy = 1;
    queued = ring_queued();
    if (queued >= 0) {
        while (queued < want) {
            if (n++ % 4 == 0) cma_stream_poll();
            cma_render(block, CMA_BLOCK);
            ring_put(block, CMA_BLOCK);
            queued += CMA_BLOCK;
        }
        g_t0 = 0;
    } else {
        int64_t now = cma_now_us(), due;
        if (!g_t0) { g_t0 = now; g_dropped = 0; }
        due = (now - g_t0) * CMA_RATE / 1000000;
        if (due - g_dropped > CMA_RATE / 5) g_dropped = due - CMA_RATE / 5;
        for (; g_dropped < due; g_dropped += CMA_BLOCK) {
            if (n++ % 4 == 0) cma_stream_poll();
            cma_render(block, CMA_BLOCK);
        }
    }
    g_busy = 0;
}

int cma_device_open(int null_device, char* desc, size_t desc_size)
{
    (void)null_device;
    g_open = 1;
    snprintf(desc, desc_size, "Web Audio (AudioWorklet)");
    return 0;
}
void cma_device_close(void) { g_open = 0; }
uint32_t cma_device_underruns(void) { return (uint32_t)ring_underruns(); }
