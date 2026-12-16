/*
 * cmaudio_pc.c - PC side of cmaudio: Win32 threads, lock and files, waveOut output.
 *
 * waveOut: 48 kHz 16-bit stereo, 6 buffers of 512 frames (64 ms queued at most). The output
 * thread waits for the device's "buffer done" event and refills every finished buffer with
 * two mixer blocks. The null device mixes on the clock (QueryPerformanceCounter), 20 ms
 * ahead, for runs without sound hardware and for audio_dump captures.
 */
#if defined(_WIN32)
#if !defined(_CRT_SECURE_NO_WARNINGS)
#define _CRT_SECURE_NO_WARNINGS
#endif
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <mmsystem.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "cmaudio_platform.h"

#pragma comment(lib, "winmm.lib")

/* ---------------------------------------------------------------- files */

struct cma_file { FILE* f; int64_t size; };

cma_file* cma_file_open(const char* path)
{
    cma_file* cf;
    FILE* f = fopen(path, "rb");
    if (!f) return NULL;
    cf = (cma_file*)malloc(sizeof(*cf));
    if (!cf) { fclose(f); return NULL; }
    cf->f = f;
    _fseeki64(f, 0, SEEK_END);
    cf->size = _ftelli64(f);
    return cf;
}

int64_t cma_file_size(cma_file* f) { return f ? f->size : -1; }

int64_t cma_file_read_at(cma_file* f, uint64_t offset, void* buf, uint32_t size)
{
    if (!f || _fseeki64(f->f, (long long)offset, SEEK_SET) != 0) return -1;
    return (int64_t)fread(buf, 1, size, f->f);
}

void cma_file_close(cma_file* f)
{
    if (!f) return;
    fclose(f->f);
    free(f);
}

/* ---------------------------------------------------------------- lock, threads, time */

static CRITICAL_SECTION g_cs;

int cma_lock_init(void) { InitializeCriticalSection(&g_cs); return 0; }
void cma_lock(void) { EnterCriticalSection(&g_cs); }
void cma_unlock(void) { LeaveCriticalSection(&g_cs); }

typedef struct { void (*fn)(void*); void* arg; } thread_start;

static DWORD WINAPI thread_main(LPVOID p)
{
    thread_start ts = *(thread_start*)p;
    free(p);
    ts.fn(ts.arg);
    return 0;
}

int cma_thread_start(void (*fn)(void*), void* arg, const char* name, int realtime)
{
    thread_start* ts = (thread_start*)malloc(sizeof(*ts));
    HANDLE h;
    (void)name;
    if (!ts) return -1;
    ts->fn = fn;
    ts->arg = arg;
    h = CreateThread(NULL, 0, thread_main, ts, 0, NULL);
    if (!h) { free(ts); return -1; }
    if (realtime) SetThreadPriority(h, THREAD_PRIORITY_TIME_CRITICAL);
    CloseHandle(h);
    return 0;
}

void cma_sleep_ms(int ms) { Sleep((DWORD)ms); }

int64_t cma_now_us(void)
{
    static LARGE_INTEGER f;
    LARGE_INTEGER c;
    if (!f.QuadPart) QueryPerformanceFrequency(&f);
    QueryPerformanceCounter(&c);
    return (int64_t)(c.QuadPart * 1000000 / f.QuadPart);
}

/* ---------------------------------------------------------------- output */

#define NBUF 6
#define BUF_FRAMES 512

static HWAVEOUT g_wo;
static WAVEHDR g_hdr[NBUF];
static int16_t g_pcm[NBUF][BUF_FRAMES * 2];
static HANDLE g_event, g_thread_done;
static volatile LONG g_running;
static volatile LONG g_underruns;
static int g_null;

static void fill(int i)
{
    float f[CMA_BLOCK * 2];
    int b, k;
    for (b = 0; b < BUF_FRAMES / CMA_BLOCK; b++) {
        cma_render(f, CMA_BLOCK);
        for (k = 0; k < CMA_BLOCK * 2; k++) g_pcm[i][b * CMA_BLOCK * 2 + k] = (int16_t)(f[k] * 32767.0f);
    }
}

static DWORD WINAPI wave_thread(LPVOID p)
{
    int i;
    (void)p;
    for (i = 0; i < NBUF; i++) { fill(i); waveOutWrite(g_wo, &g_hdr[i], sizeof(WAVEHDR)); }
    while (g_running) {
        int done = 0;
        WaitForSingleObject(g_event, 50);
        for (i = 0; i < NBUF; i++) if (g_hdr[i].dwFlags & WHDR_DONE) done++;
        if (done == NBUF) InterlockedIncrement(&g_underruns);   /* the device ran dry */
        for (i = 0; i < NBUF && g_running; i++) {
            if (!(g_hdr[i].dwFlags & WHDR_DONE)) continue;
            fill(i);
            waveOutWrite(g_wo, &g_hdr[i], sizeof(WAVEHDR));
        }
    }
    SetEvent(g_thread_done);
    return 0;
}

static DWORD WINAPI null_thread(LPVOID p)
{
    float f[CMA_BLOCK * 2];
    int64_t t0 = cma_now_us(), rendered = 0;
    (void)p;
    while (g_running) {
        int64_t target = (cma_now_us() - t0) * CMA_RATE / 1000000 + CMA_RATE / 50;
        int64_t lag = target - rendered;
        if (lag > CMA_RATE / 5) { InterlockedIncrement(&g_underruns); rendered = target - CMA_BLOCK; }  /* >200 ms behind */
        while (rendered < target && g_running) { cma_render(f, CMA_BLOCK); rendered += CMA_BLOCK; }
        Sleep(2);
    }
    SetEvent(g_thread_done);
    return 0;
}

int cma_device_open(int null_device, char* desc, size_t desc_size)
{
    HANDLE h;
    g_thread_done = CreateEventA(NULL, TRUE, FALSE, NULL);
    g_null = null_device;
    if (!null_device) {
        WAVEFORMATEX fmt;
        MMRESULT r;
        int i;
        memset(&fmt, 0, sizeof(fmt));
        fmt.wFormatTag = WAVE_FORMAT_PCM;
        fmt.nChannels = 2;
        fmt.nSamplesPerSec = CMA_RATE;
        fmt.wBitsPerSample = 16;
        fmt.nBlockAlign = 4;
        fmt.nAvgBytesPerSec = CMA_RATE * 4;
        g_event = CreateEventA(NULL, FALSE, FALSE, NULL);
        r = waveOutOpen(&g_wo, WAVE_MAPPER, &fmt, (DWORD_PTR)g_event, 0, CALLBACK_EVENT);
        if (r != MMSYSERR_NOERROR) {
            snprintf(desc, desc_size, "waveOutOpen error %u", (unsigned)r);
            CloseHandle(g_event);
            g_event = NULL;
            return -1;
        }
        for (i = 0; i < NBUF; i++) {
            memset(&g_hdr[i], 0, sizeof(WAVEHDR));
            g_hdr[i].lpData = (LPSTR)g_pcm[i];
            g_hdr[i].dwBufferLength = BUF_FRAMES * 4;
            waveOutPrepareHeader(g_wo, &g_hdr[i], sizeof(WAVEHDR));
        }
        g_running = 1;
        h = CreateThread(NULL, 0, wave_thread, NULL, 0, NULL);
        if (!h) { g_running = 0; snprintf(desc, desc_size, "thread creation failed"); return -1; }
        SetThreadPriority(h, THREAD_PRIORITY_TIME_CRITICAL);
        CloseHandle(h);
        snprintf(desc, desc_size, "waveOut (%d x %d frames)", NBUF, BUF_FRAMES);
        return 0;
    }
    g_running = 1;
    h = CreateThread(NULL, 0, null_thread, NULL, 0, NULL);
    if (!h) { g_running = 0; snprintf(desc, desc_size, "thread creation failed"); return -1; }
    SetThreadPriority(h, THREAD_PRIORITY_ABOVE_NORMAL);
    CloseHandle(h);
    snprintf(desc, desc_size, "null device (mixing on the clock, no output)");
    return 0;
}

void cma_device_close(void)
{
    int i;
    if (!g_running) return;
    g_running = 0;
    if (g_event) SetEvent(g_event);
    WaitForSingleObject(g_thread_done, 1000);
    if (g_wo) {
        waveOutReset(g_wo);
        for (i = 0; i < NBUF; i++) waveOutUnprepareHeader(g_wo, &g_hdr[i], sizeof(WAVEHDR));
        waveOutClose(g_wo);
        g_wo = NULL;
    }
}

uint32_t cma_device_underruns(void) { return (uint32_t)g_underruns; }

#endif /* _WIN32 */
