/*
 * cmaudio_platform.h - what the mixer (cmaudio.c) needs from a target:
 * cmaudio_ps3.c (lv2 threads, mutex, file system, libaudio), cmaudio_pc.c (Win32, waveOut) or
 * web/cmaudio_web.c (a browser: no threads, an AudioWorklet).
 */
#ifndef CMAUDIO_PLATFORM_H
#define CMAUDIO_PLATFORM_H

#include <stdint.h>
#include <stddef.h>

#define CMA_RATE 48000          /* output rate */
#define CMA_BLOCK 256           /* frames per mixed block (one libaudio block) */

typedef struct cma_file cma_file;

/* files: each one is read by one thread at a time */
cma_file* cma_file_open(const char* path);
int64_t cma_file_size(cma_file* f);
int64_t cma_file_read_at(cma_file* f, uint64_t offset, void* buf, uint32_t size);  /* bytes read, -1 on error */
void cma_file_close(cma_file* f);

/* one global lock around the engine state (game thread, mixer thread, stream thread) */
int cma_lock_init(void);
void cma_lock(void);
void cma_unlock(void);

/* threads */
int cma_thread_start(void (*fn)(void*), void* arg, const char* name, int realtime);
void cma_sleep_ms(int ms);
int64_t cma_now_us(void);

/* output: starts a thread that calls cma_render(out, CMA_BLOCK) for every block it needs.
   null_device: no output, paced by the clock. Returns 0 and a description, or -1. */
int cma_device_open(int null_device, char* desc, size_t desc_size);
void cma_device_close(void);
uint32_t cma_device_underruns(void);

/* provided by cmaudio.c */
void cma_render(float* out, int frames);          /* interleaved stereo, [-1, 1] */

#if defined(__EMSCRIPTEN__)
void cma_stream_poll(void);                        /* one pass of the stream thread */
#endif

#endif /* CMAUDIO_PLATFORM_H */
