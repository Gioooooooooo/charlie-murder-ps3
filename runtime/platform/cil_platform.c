/* cil_platform.c - host OS layer. See cil_platform.h. */
#if defined(_MSC_VER) && !defined(_CRT_SECURE_NO_WARNINGS)
#define _CRT_SECURE_NO_WARNINGS   /* getenv */
#endif
#include "cil_platform.h"
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#if defined(__PPU__)
/* ------------------------------------------------------------------------
 * PS3 / PSL1GHT. NOT BUILT OR TESTED YET.
 * The runtime is single-threaded today, so the mutex stubs are correct as
 * no-ops. When threads arrive these must be filled in with the lv2 calls:
 *   cil_mutex_*      -> sys_mutex_create / sys_mutex_lock / sys_mutex_unlock /
 *                       sys_mutex_destroy   (PSL1GHT <sys/mutex.h>)
 *   cil_thread_start -> sys_ppu_thread_create (PSL1GHT <sys/thread.h>)
 * and the GC must learn to stop threads at safepoints (lv2 has no signals).
 * ------------------------------------------------------------------------ */
void cil_mutex_init(cil_mutex* m) { m->id = 0; /* TODO: sys_mutex_create */ }
void cil_mutex_lock(cil_mutex* m) { (void)m;   /* TODO: sys_mutex_lock(m->id, 0) */ }
void cil_mutex_unlock(cil_mutex* m) { (void)m; /* TODO: sys_mutex_unlock(m->id) */ }
void cil_mutex_destroy(cil_mutex* m) { (void)m; /* TODO: sys_mutex_destroy(m->id) */ }
int cil_thread_start(cil_thread_fn fn, void* arg, size_t stack_size)
{
    (void)fn; (void)arg; (void)stack_size;
    return -1; /* TODO: sys_ppu_thread_create */
}

#elif defined(_WIN32)
#define WIN32_LEAN_AND_MEAN
#include <windows.h>

void cil_mutex_init(cil_mutex* m) { InitializeSRWLock((PSRWLOCK)&m->opaque); }
void cil_mutex_lock(cil_mutex* m) { AcquireSRWLockExclusive((PSRWLOCK)&m->opaque); }
void cil_mutex_unlock(cil_mutex* m) { ReleaseSRWLockExclusive((PSRWLOCK)&m->opaque); }
void cil_mutex_destroy(cil_mutex* m) { (void)m; }

typedef struct thread_start { cil_thread_fn fn; void* arg; } thread_start;
static DWORD WINAPI thread_entry(LPVOID p)
{
    thread_start ts = *(thread_start*)p;
    free(p);
    ts.fn(ts.arg);
    return 0;
}
int cil_thread_start(cil_thread_fn fn, void* arg, size_t stack_size)
{
    HANDLE h;
    thread_start* ts = (thread_start*)malloc(sizeof(thread_start));
    if (!ts) return -1;
    ts->fn = fn; ts->arg = arg;
    h = CreateThread(NULL, stack_size, thread_entry, ts, 0, NULL);
    if (!h) { free(ts); return -1; }
    CloseHandle(h);
    return 0;
}

#else /* POSIX */
void cil_mutex_init(cil_mutex* m) { pthread_mutex_init(&m->m, NULL); }
void cil_mutex_lock(cil_mutex* m) { pthread_mutex_lock(&m->m); }
void cil_mutex_unlock(cil_mutex* m) { pthread_mutex_unlock(&m->m); }
void cil_mutex_destroy(cil_mutex* m) { pthread_mutex_destroy(&m->m); }

typedef struct thread_start { cil_thread_fn fn; void* arg; } thread_start;
static void* thread_entry(void* p)
{
    thread_start ts = *(thread_start*)p;
    free(p);
    ts.fn(ts.arg);
    return NULL;
}
int cil_thread_start(cil_thread_fn fn, void* arg, size_t stack_size)
{
    pthread_t t;
    pthread_attr_t attr;
    thread_start* ts = (thread_start*)malloc(sizeof(thread_start));
    if (!ts) return -1;
    ts->fn = fn; ts->arg = arg;
    pthread_attr_init(&attr);
    if (stack_size) pthread_attr_setstacksize(&attr, stack_size);
    if (pthread_create(&t, &attr, thread_entry, ts) != 0) { pthread_attr_destroy(&attr); free(ts); return -1; }
    pthread_attr_destroy(&attr);
    pthread_detach(t);
    return 0;
}
#endif

static int g_argc;
static char** g_argv;
void cil_platform_set_args(int argc, char** argv) { g_argc = argc; g_argv = argv; }
int cil_platform_argc(void) { return g_argc; }
const char* cil_platform_argv(int i) { return (i >= 0 && i < g_argc && g_argv) ? g_argv[i] : NULL; }

/* stdio exists on every target (PSL1GHT routes it to the lv2 TTY). */
void cil_platform_init(void) { }

/* The log file is opened for each write and closed again, so other programs (an emulator's host
   file system keeps open files locked) can read it while the game runs. */
static char g_log_path[512];

void cil_platform_set_log_file(const char* path)
{
    FILE* f;
    g_log_path[0] = 0;
    if (!path || strlen(path) >= sizeof(g_log_path)) return;
    strcpy(g_log_path, path);
    f = fopen(g_log_path, "w");
    if (f) fclose(f); else g_log_path[0] = 0;
}

void cil_platform_write(int fd, const char* data, size_t len)
{
    fwrite(data, 1, len, fd == 2 ? stderr : stdout);
    if (g_log_path[0]) {
        FILE* f = fopen(g_log_path, "ab");
        if (f) { fwrite(data, 1, len, f); fclose(f); }
    }
}

void cil_platform_flush(void)
{
    fflush(stdout);
    fflush(stderr);
}

void cil_platform_exit(int code)
{
    cil_platform_flush();
#if defined(__PPU__)
    /* end marker for ps3/cil2c-smoke/run.ps1 (the TTY has no "process exited" event) */
    printf("cil2c: exit code %d\n", code);
    fflush(stdout);
#endif
    exit(code);
}

#if defined(_WIN32)
int64_t cil_platform_ticks(void)
{
    LARGE_INTEGER f, c;
    QueryPerformanceFrequency(&f);
    QueryPerformanceCounter(&c);
    return (int64_t)((double)c.QuadPart * (10000000.0 / (double)f.QuadPart));
}
void cil_platform_sleep_ms(int32_t ms) { Sleep((DWORD)(ms < 0 ? 0 : ms)); }
#else
#include <sys/time.h>
#include <unistd.h>
int64_t cil_platform_ticks(void)
{
    struct timeval tv;
    gettimeofday(&tv, NULL);
    return (int64_t)tv.tv_sec * 10000000 + (int64_t)tv.tv_usec * 10;
}
void cil_platform_sleep_ms(int32_t ms) { if (ms > 0) usleep((useconds_t)ms * 1000u); }
#endif

const char* cil_platform_getenv(const char* name)
{
#if defined(__PPU__)
    (void)name;
    return NULL;
#else
    return getenv(name);
#endif
}
