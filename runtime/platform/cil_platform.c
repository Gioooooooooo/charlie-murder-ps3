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

#if defined(__PPU__)
#include <sys/thread.h>
#ifndef CIL_MAIN_STACK_SIZE
#define CIL_MAIN_STACK_SIZE (8u * 1024u * 1024u)
#endif
typedef struct main_call { int argc; char** argv; int (*entry)(int, char**); int result; } main_call;
static size_t g_main_stack;
static void main_thread(void* p)
{
    main_call* c = (main_call*)p;
    c->result = c->entry(c->argc, c->argv);
    sysThreadExit(0);
}
int cil_platform_main(int argc, char** argv, int (*entry)(int, char**))
{
    static main_call c;
    sys_ppu_thread_t id;
    u64 ret = 0;
    c.argc = argc; c.argv = argv; c.entry = entry; c.result = 0;
    /* priority 1001 as the primary thread (ps3_params.c), joinable */
    if (sysThreadCreate(&id, main_thread, &c, 1001, CIL_MAIN_STACK_SIZE, THREAD_JOINABLE, (char*)"cil2c main") != 0) {
        g_main_stack = 1024u * 1024u;
        return entry(argc, argv);   /* no thread: run on the 1 MB primary stack */
    }
    g_main_stack = CIL_MAIN_STACK_SIZE;
    sysThreadJoin(id, &ret);
    return c.result;
}
size_t cil_platform_main_stack_size(void) { return g_main_stack; }
#else
int cil_platform_main(int argc, char** argv, int (*entry)(int, char**)) { return entry(argc, argv); }
size_t cil_platform_main_stack_size(void)
{
#if defined(_WIN32)
    ULONG_PTR lo = 0, hi = 0;
    GetCurrentThreadStackLimits(&lo, &hi);
    return (size_t)(hi - lo);
#else
    return 0;
#endif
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

#if defined(__EMSCRIPTEN__)
#include <emscripten.h>
int cil_web_keep_alive;   /* set by a program whose frames the browser calls after main has returned */
#endif

void cil_platform_exit(int code)
{
    cil_platform_flush();
#if defined(__PPU__)
    /* end marker for ps3/cil2c-smoke/run.ps1 (the TTY has no "process exited" event) */
    printf("cil2c: exit code %d\n", code);
    fflush(stdout);
#endif
#if defined(__EMSCRIPTEN__)
    if (code == 0 && cil_web_keep_alive) emscripten_exit_with_live_runtime();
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
#elif defined(__EMSCRIPTEN__)
/* the high-resolution clock (gettimeofday counts whole milliseconds in a browser) */
int64_t cil_platform_ticks(void) { return (int64_t)(emscripten_get_now() * 10000.0); }
/* there is one thread, and a sleep would be a busy loop that nothing can happen in */
void cil_platform_sleep_ms(int32_t ms) { (void)ms; }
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

static int g_seed_set;
static int32_t g_seed;
void cil_platform_set_random_seed(int32_t seed) { g_seed = seed; g_seed_set = 1; }
int32_t cil_platform_random_seed(void)
{
    if (g_seed_set) return g_seed;
    return (int32_t)(cil_platform_ticks() & 0x7FFFFFFF);
}

const char* cil_platform_getenv(const char* name)
{
#if defined(__PPU__)
    (void)name;
    return NULL;
#else
    return getenv(name);
#endif
}
