/*
 * cil_platform.h - the only place where the runtime touches the host OS.
 *
 * Targets:
 *   _WIN32      Windows (MSVC or clang)            - built and tested
 *   POSIX       Linux/macOS (gcc or clang)          - built and tested (WSL gcc)
 *   __PPU__     PS3 PPU with PSL1GHT (ppu-gcc)      - STUBS ONLY, not built yet
 *
 * Nothing here assumes a byte order: the PS3 PPU is big-endian, the PC little-endian.
 */
#ifndef CIL_PLATFORM_H
#define CIL_PLATFORM_H

#include <stddef.h>
#include <stdint.h>

#if defined(_MSC_VER)
#  define CIL_THREAD_LOCAL __declspec(thread)
#  define CIL_NORETURN __declspec(noreturn)
#  define CIL_NOINLINE __declspec(noinline)
#  define CIL_INLINE static __inline
#  define CIL_UNREACHABLE() __assume(0)
#elif defined(__GNUC__) || defined(__clang__)
#  define CIL_THREAD_LOCAL __thread
#  define CIL_NORETURN __attribute__((noreturn))
#  define CIL_NOINLINE __attribute__((noinline))
#  define CIL_INLINE static inline
#  define CIL_UNREACHABLE() __builtin_unreachable()
#else
#  error "cil runtime: unsupported C compiler"
#endif

/* Forces callee-saved registers onto the stack before a conservative stack scan.
   setjmp() is used as well (see cil_gc.c); GCC/clang get the stronger builtin. */
#if (defined(__GNUC__) || defined(__clang__)) && !defined(__EMSCRIPTEN__)
#  define CIL_SPILL_REGISTERS() __builtin_unwind_init()
#else
#  define CIL_SPILL_REGISTERS() ((void)0)
#endif

/* The conservative stack scan reads every word of the stack, also what AddressSanitizer guards. */
#if defined(_MSC_VER) && defined(__SANITIZE_ADDRESS__)
#  define CIL_NO_ASAN __declspec(no_sanitize_address)
#else
#  define CIL_NO_ASAN
#endif

/* ---- mutex ---- */
#if defined(__PPU__)
typedef struct cil_mutex { uint32_t id; } cil_mutex;          /* lv2 sys_mutex_t id */
#elif defined(_WIN32)
typedef struct cil_mutex { void* opaque; } cil_mutex;         /* SRWLOCK */
#else
#  include <pthread.h>
typedef struct cil_mutex { pthread_mutex_t m; } cil_mutex;
#endif

void cil_mutex_init(cil_mutex* m);
void cil_mutex_lock(cil_mutex* m);
void cil_mutex_unlock(cil_mutex* m);
void cil_mutex_destroy(cil_mutex* m);

/* ---- threads (unused by the single-threaded slice; API fixed for later) ---- */
typedef void (*cil_thread_fn)(void* arg);
/* Returns 0 on success. */
int cil_thread_start(cil_thread_fn fn, void* arg, size_t stack_size);

/* ---- I/O and process ---- */
void cil_platform_init(void);
/* fd: 1 = stdout, 2 = stderr. */
void cil_platform_write(int fd, const char* data, size_t len);
/* Also copy everything written through cil_platform_write to this file (NULL: stop). On the PS3
   the TTY is only visible through a debugger or the emulator's log, so a file in the title
   folder is the readable trace of a run. */
void cil_platform_set_log_file(const char* path);
void cil_platform_flush(void);
CIL_NORETURN void cil_platform_exit(int code);
#if defined(__EMSCRIPTEN__)
extern int cil_web_keep_alive;      /* 1: exit code 0 leaves the program in memory for the browser to call */
#endif
const char* cil_platform_getenv(const char* name);
/* Monotonic time in 100 ns ticks (System.DateTime/Stopwatch/Environment.TickCount). */
int64_t cil_platform_ticks(void);
/* Seed of new System.Random(): the ticks, unless a fixed seed was set (test automation makes
   runs reproducible with one). */
int32_t cil_platform_random_seed(void);
void cil_platform_set_random_seed(int32_t seed);
/* Thread.Sleep */
void cil_platform_sleep_ms(int32_t ms);
/* Runs the program (cil2c's generated main passes its body as entry) and returns its result.
   On the PS3 the body runs on a PPU thread with a CIL_MAIN_STACK_SIZE stack (default 8 MB):
   lv2 gives the primary thread at most 1 MB, and the compiled game needs more (deep call
   chains with large frames and setjmp-based exception frames). Elsewhere entry is called
   directly (the PC build links with an 8 MB stack). */
int cil_platform_main(int argc, char** argv, int (*entry)(int argc, char** argv));
/* Stack size of the thread that runs the program (0 if unknown). */
size_t cil_platform_main_stack_size(void);

/* main()'s arguments, recorded by the generated main before anything else runs
   (on the PS3 argv[0] is the path of the running ELF/SELF: the title folder is next to it). */
void cil_platform_set_args(int argc, char** argv);
int cil_platform_argc(void);
const char* cil_platform_argv(int i);

#endif /* CIL_PLATFORM_H */
