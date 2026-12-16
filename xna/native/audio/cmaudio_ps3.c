/*
 * cmaudio_ps3.c - PS3 side of cmaudio: lv2 PPU threads, mutex and file system, and output
 * through PSL1GHT's libaudio.
 *
 * libaudio: one 2-channel port with 16 blocks of 256 float frames (48 kHz). The audio thread
 * (priority 100, above the game's main thread at 1001) waits on the port's notify event queue
 * (one event per block the audio server consumes) and keeps 8 blocks (42.7 ms) mixed ahead of
 * the block being played; when the server's read index has caught up with the write position
 * an underrun is counted and writing restarts after the current block.
 *
 * Files are read with the lv2 calls (sysLv2FsOpen / LSeek64 / Read): no newlib stdio state is
 * touched outside the game thread.
 */
#if defined(__PPU__)
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <ppu-lv2.h>
#include <sys/thread.h>
#include <sys/mutex.h>
#include <sys/systime.h>
#include <sys/file.h>
#include <sys/event_queue.h>
#include <lv2/sysfs.h>
#include <audio/audio.h>
#include "cmaudio_platform.h"

#define PORT_BLOCKS AUDIO_BLOCK_16
#define AHEAD 8

/* ---------------------------------------------------------------- files */

struct cma_file { s32 fd; int64_t size; };

cma_file* cma_file_open(const char* path)
{
    s32 fd;
    u64 pos = 0;
    cma_file* f;
    if (sysLv2FsOpen(path, SYS_O_RDONLY, &fd, 0, NULL, 0) != 0) return NULL;
    f = (cma_file*)malloc(sizeof(*f));
    if (!f) { sysLv2FsClose(fd); return NULL; }
    f->fd = fd;
    sysLv2FsLSeek64(fd, 0, 2 /* SEEK_END */, &pos);
    f->size = (int64_t)pos;
    return f;
}

int64_t cma_file_size(cma_file* f) { return f ? f->size : -1; }

int64_t cma_file_read_at(cma_file* f, uint64_t offset, void* buf, uint32_t size)
{
    u64 pos = 0, got = 0;
    if (!f || sysLv2FsLSeek64(f->fd, offset, 0 /* SEEK_SET */, &pos) != 0) return -1;
    while (got < size) {
        u64 n = 0;
        if (sysLv2FsRead(f->fd, (uint8_t*)buf + got, size - got, &n) != 0) return -1;
        if (n == 0) break;
        got += n;
    }
    return (int64_t)got;
}

void cma_file_close(cma_file* f)
{
    if (!f) return;
    sysLv2FsClose(f->fd);
    free(f);
}

/* ---------------------------------------------------------------- lock, threads, time */

static sys_mutex_t g_mutex;

int cma_lock_init(void)
{
    sys_mutex_attr_t attr;
    sysMutexAttrInitialize(attr);
    return sysMutexCreate(&g_mutex, &attr) == 0 ? 0 : -1;
}
void cma_lock(void) { sysMutexLock(g_mutex, 0); }
void cma_unlock(void) { sysMutexUnlock(g_mutex); }

typedef struct { void (*fn)(void*); void* arg; } thread_start;
static thread_start g_starts[4];
static int g_nstarts;

static void thread_main(void* p)
{
    thread_start* ts = (thread_start*)p;
    ts->fn(ts->arg);
    sysThreadExit(0);
}

int cma_thread_start(void (*fn)(void*), void* arg, const char* name, int realtime)
{
    sys_ppu_thread_t tid;
    thread_start* ts;
    if (g_nstarts >= 4) return -1;
    ts = &g_starts[g_nstarts++];
    ts->fn = fn;
    ts->arg = arg;
    /* lv2 priorities: lower is more urgent; the game's main thread runs at 1001 */
    return sysThreadCreate(&tid, thread_main, ts, realtime ? 100 : 900, 64 * 1024, 0, (char*)name) == 0 ? 0 : -1;
}

void cma_sleep_ms(int ms) { sysUsleep((u32)ms * 1000u); }
int64_t cma_now_us(void) { return (int64_t)sysGetSystemTime(); }

/* user memory (sys_memory_get_user_memory_size, syscall 352), for the log */
typedef struct { u32 total; u32 available; } user_mem_t;
static s32 user_memory(user_mem_t* m)
{
    lv2syscall1(352, (u64)m);
    return_to_user_prog(s32);
}

/* ---------------------------------------------------------------- output */

static u32 g_port;
static audioPortConfig g_cfg;
static sys_event_queue_t g_queue;
static sys_ipc_key_t g_key;
static volatile int g_running, g_exited;
static volatile u32 g_underruns;
static int g_null, g_open;

static void audio_thread(void* arg)
{
    volatile u64* ri = (volatile u64*)(u64)g_cfg.readIndex;
    float* base = (float*)(u64)g_cfg.audioDataStart;
    u32 n = (u32)g_cfg.numBlocks, wr, i;
    (void)arg;
    wr = (u32)((*ri + 1) % n);
    for (i = 0; i < AHEAD; i++) { cma_render(base + wr * 2 * CMA_BLOCK, CMA_BLOCK); wr = (wr + 1) % n; }
    while (g_running) {
        sys_event_t ev;
        u32 r, filled;
        sysEventQueueReceive(g_queue, &ev, 20 * 1000);
        if (!g_running) break;
        r = (u32)(*ri % n);
        filled = (wr + n - r - 1) % n;          /* mixed blocks after the one being played */
        if (filled > AHEAD) {                   /* the server passed our write position */
            g_underruns++;
            wr = (r + 1) % n;
            filled = 0;
        }
        while (filled < AHEAD) {
            cma_render(base + wr * 2 * CMA_BLOCK, CMA_BLOCK);
            wr = (wr + 1) % n;
            filled++;
        }
    }
    g_exited = 1;
}

static void null_thread(void* arg)
{
    static float f[CMA_BLOCK * 2];
    int64_t t0 = cma_now_us(), rendered = 0;
    (void)arg;
    while (g_running) {
        int64_t target = (cma_now_us() - t0) * CMA_RATE / 1000000 + CMA_RATE / 50;
        if (target - rendered > CMA_RATE / 5) { g_underruns++; rendered = target - CMA_BLOCK; }
        while (rendered < target && g_running) { cma_render(f, CMA_BLOCK); rendered += CMA_BLOCK; }
        sysUsleep(2000);
    }
    g_exited = 1;
}

int cma_device_open(int null_device, char* desc, size_t desc_size)
{
    audioPortParam params;
    user_mem_t mem;
    s32 r;
    memset(&mem, 0, sizeof(mem));
    user_memory(&mem);
    g_null = null_device;
    g_exited = 0;
    if (null_device) {
        g_running = 1;
        if (cma_thread_start(null_thread, NULL, "cm_audio_null", 1) != 0) { g_running = 0; snprintf(desc, desc_size, "thread creation failed"); return -1; }
        snprintf(desc, desc_size, "null device (no output); user memory %.1f MB free of %.1f MB",
                 mem.available / 1048576.0, mem.total / 1048576.0);
        return 0;
    }
    if ((r = audioInit()) != 0) { snprintf(desc, desc_size, "audioInit 0x%08x", (unsigned)r); return -1; }
    memset(&params, 0, sizeof(params));
    params.numChannels = AUDIO_PORT_2CH;
    params.numBlocks = PORT_BLOCKS;
    params.attrib = 0;
    params.level = 1.0f;
    if ((r = audioPortOpen(&params, &g_port)) != 0) { snprintf(desc, desc_size, "audioPortOpen 0x%08x", (unsigned)r); audioQuit(); return -1; }
    if ((r = audioGetPortConfig(g_port, &g_cfg)) != 0) { snprintf(desc, desc_size, "audioGetPortConfig 0x%08x", (unsigned)r); goto fail; }
    if ((r = audioCreateNotifyEventQueue(&g_queue, &g_key)) != 0) { snprintf(desc, desc_size, "audioCreateNotifyEventQueue 0x%08x", (unsigned)r); goto fail; }
    if ((r = audioSetNotifyEventQueue(g_key)) != 0) { snprintf(desc, desc_size, "audioSetNotifyEventQueue 0x%08x", (unsigned)r); goto fail; }
    sysEventQueueDrain(g_queue);
    memset((void*)(u64)g_cfg.audioDataStart, 0, (size_t)g_cfg.numBlocks * g_cfg.channelCount * CMA_BLOCK * sizeof(float));
    if ((r = audioPortStart(g_port)) != 0) { snprintf(desc, desc_size, "audioPortStart 0x%08x", (unsigned)r); goto fail; }
    g_running = 1;
    if (cma_thread_start(audio_thread, NULL, "cm_audio", 1) != 0) {
        g_running = 0;
        audioPortStop(g_port);
        snprintf(desc, desc_size, "thread creation failed");
        goto fail;
    }
    g_open = 1;
    snprintf(desc, desc_size, "libaudio port %u (%u ch, %u blocks of %d frames, %d mixed ahead); user memory %.1f MB free of %.1f MB",
             (unsigned)g_port, (unsigned)g_cfg.channelCount, (unsigned)g_cfg.numBlocks, CMA_BLOCK, AHEAD,
             mem.available / 1048576.0, mem.total / 1048576.0);
    return 0;
fail:
    audioPortClose(g_port);
    audioQuit();
    return -1;
}

void cma_device_close(void)
{
    int i;
    if (!g_running) return;
    g_running = 0;
    for (i = 0; i < 50 && !g_exited; i++) sysUsleep(2000);
    if (g_open) {
        audioPortStop(g_port);
        audioRemoveNotifyEventQueue(g_key);
        audioPortClose(g_port);
        sysEventQueueDestroy(g_queue, 0);
        audioQuit();
        g_open = 0;
    }
}

uint32_t cma_device_underruns(void) { return g_underruns; }

#endif /* __PPU__ */
