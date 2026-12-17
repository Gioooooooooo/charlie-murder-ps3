/*
 * xna_celllink.c - the two files shared with CellLink (xna/Xna/NetCellLink.cs), in the title folder.
 *
 * One thread does all the disk work, because a busy or sleeping hard disk can take longer than a frame:
 * the game only copies texts under a lock. The thread writes the newest status to <file>.tmp and renames
 * it, and every 2 seconds it looks for a ticket, which it deletes before it hands it over.
 * On the PS3 it uses the lv2 calls, like the audio threads: no newlib stdio outside the game thread.
 */
#if defined(_MSC_VER) && !defined(_CRT_SECURE_NO_WARNINGS)
#define _CRT_SECURE_NO_WARNINGS
#endif
#if defined(_WIN32)
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#endif
#include "xna_celllink.h"
#include <stdio.h>
#include <string.h>

#define MAX_FILE 2048
#define SLICE_MS 50
#define TICKET_EVERY_MS 2000
#define MOST_TRIES 20      /* a reader can have the file open for a moment; the last status is tried until the end */

/* ---------------------------------------------------------------- platform */

#if defined(__PPU__)
#include <ppu-lv2.h>
#include <sys/thread.h>
#include <sys/mutex.h>
#include <sys/systime.h>
#include <sys/file.h>
#include <unistd.h>
#include <lv2/sysfs.h>

static sys_mutex_t g_mutex;
static int lock_init(void)
{
    sys_mutex_attr_t attr;
    sysMutexAttrInitialize(attr);
    return sysMutexCreate(&g_mutex, &attr) == 0;
}
static void lock(void) { sysMutexLock(g_mutex, 0); }
static void unlock(void) { sysMutexUnlock(g_mutex); }
static void sleep_ms(int ms) { sysUsleep((u32)ms * 1000u); }
static uint32_t now_ms(void) { return (uint32_t)(sysGetSystemTime() / 1000); }

static void worker(void);
static void thread_main(void* arg) { (void)arg; worker(); sysThreadExit(0); }
static int start_thread(void)
{
    sys_ppu_thread_t tid;
    /* more urgent than the game's main thread (1001), so it never holds the lock for long; it hardly computes */
    return sysThreadCreate(&tid, thread_main, NULL, 900, 64 * 1024, 0, (char*)"cm_celllink") == 0;
}

/* bytes read, at most size; -1 = there is no such file, or it cannot be read now */
static int read_file(const char* path, uint8_t* buf, int size)
{
    s32 fd;
    u64 got = 0, n = 0;
    int bad = 0;
    if (sysLv2FsOpen(path, SYS_O_RDONLY, &fd, 0, NULL, 0) != 0) return -1;
    while (got < (u64)size) {
        n = 0;
        if (sysLv2FsRead(fd, buf + got, (u64)size - got, &n) != 0) { bad = 1; break; }
        if (n == 0) break;
        got += n;
    }
    sysLv2FsClose(fd);
    return bad ? -1 : (int)got;
}
static int delete_file(const char* path) { return sysLv2FsUnlink(path) == 0; }
static int write_file(const char* path, const uint8_t* buf, int size)
{
    s32 fd;
    u64 n = 0;
    int ok;
    if (sysLv2FsOpen(path, SYS_O_WRONLY | SYS_O_CREAT | SYS_O_TRUNC, &fd, 0666, NULL, 0) != 0) return 0;
    ok = sysLv2FsWrite(fd, buf, (u64)size, &n) == 0 && n == (u64)size;
    return sysLv2FsClose(fd) == 0 && ok;
}
static int replace_file(const char* from, const char* to)
{
    if (sysLv2FsRename(from, to) == 0) return 1;
    /* it may refuse to replace a file: then for a moment there is none */
    sysLv2FsUnlink(to);
    return sysLv2FsRename(from, to) == 0;
}
#else
static CRITICAL_SECTION g_mutex;
static int lock_init(void) { InitializeCriticalSection(&g_mutex); return 1; }
static void lock(void) { EnterCriticalSection(&g_mutex); }
static void unlock(void) { LeaveCriticalSection(&g_mutex); }
static void sleep_ms(int ms) { Sleep((DWORD)ms); }
static uint32_t now_ms(void) { return GetTickCount(); }

static void worker(void);
static DWORD WINAPI thread_main(LPVOID arg) { (void)arg; worker(); return 0; }
static int start_thread(void)
{
    HANDLE h = CreateThread(NULL, 0, thread_main, NULL, 0, NULL);
    if (!h) return 0;
    CloseHandle(h);
    return 1;
}

static int read_file(const char* path, uint8_t* buf, int size)
{
    FILE* f = fopen(path, "rb");
    int n;
    if (!f) return -1;
    n = (int)fread(buf, 1, (size_t)size, f);
    fclose(f);
    return n;
}
static int delete_file(const char* path) { return DeleteFileA(path) != 0; }
static int write_file(const char* path, const uint8_t* buf, int size)
{
    FILE* f = fopen(path, "wb");
    int ok;
    if (!f) return 0;
    ok = fwrite(buf, 1, (size_t)size, f) == (size_t)size;
    return fclose(f) == 0 && ok;
}
static int replace_file(const char* from, const char* to) { return MoveFileExA(from, to, MOVEFILE_REPLACE_EXISTING) != 0; }
#endif

/* ---------------------------------------------------------------- the thread */

typedef struct { uint8_t data[MAX_FILE + 1]; int size; } text;      /* size 0 = none */

static char g_status_path[1100], g_status_tmp[1100], g_ticket_path[1100];
/* under the lock */
static text g_status, g_ticket;
static int g_problem, g_stop, g_stopped;
static int g_state;      /* the game's thread only. 0 = not started, 1 = running, -1 = failed */

/* a memset before the memory is given up could be left out by the compiler */
static void wipe(void* p, size_t n) { volatile uint8_t* b = (volatile uint8_t*)p; while (n--) *b++ = 0; }

static void problem(int which)
{
    static int told;         /* each once: a disk that fails goes on failing */
    if (told & (1 << -which)) return;
    told |= 1 << -which;
    lock();
    g_problem = which;
    unlock();
}

#if defined(CELLLINK_TEST)
void (*celllink_before_delete)(void);
#endif
static void look_for_ticket(void)
{
    static text t;
    int full;
    lock();
    full = g_ticket.size != 0;
    unlock();
    if (full) return;        /* the game has not taken the last one */
    t.size = read_file(g_ticket_path, t.data, sizeof(t.data));
    if (t.size < 0) return;
#if defined(CELLLINK_TEST)
    if (celllink_before_delete) celllink_before_delete();
#endif
    if (!delete_file(g_ticket_path)) {
        /* CellLink may have taken it back in this moment: then it does not count, and nothing is wrong */
        if (read_file(g_ticket_path, t.data, 1) >= 0) problem(CELLLINK_NOT_DELETED);
    } else {
        if (t.size == 0) { t.data[0] = 0; t.size = 1; }      /* an empty file: 0 would mean none, and it must be logged */
        lock();
        g_ticket = t;
        unlock();
    }
    wipe(&t, sizeof(t));
}

static void worker(void)
{
    static text s;
    uint32_t looked = now_ms() - TICKET_EVERY_MS;
    int stop, tries = 0;
    for (;;) {
        lock();
        if (g_status.size > 0) { s = g_status; tries = 0; }
        stop = g_stop;
        wipe(&g_status, sizeof(g_status));
        unlock();
        if (s.size > 0) {
            int written = write_file(g_status_tmp, s.data, s.size) && replace_file(g_status_tmp, g_status_path);
            if (!written && ++tries == MOST_TRIES) problem(CELLLINK_NOT_WRITTEN);
            if (written || (tries >= MOST_TRIES && !stop)) wipe(&s, sizeof(s));
        }
        if (stop && s.size == 0) break;
        if (!stop && now_ms() - looked >= TICKET_EVERY_MS) { looked = now_ms(); look_for_ticket(); }
        sleep_ms(SLICE_MS);
    }
    lock();
    g_stopped = 1;
    unlock();
}

int celllink_start(const char* folder)
{
    if (g_state) return g_state > 0;
    g_state = -1;
    snprintf(g_status_path, sizeof(g_status_path), "%scelllink_status.txt", folder);
    snprintf(g_status_tmp, sizeof(g_status_tmp), "%scelllink_status.txt.tmp", folder);
    snprintf(g_ticket_path, sizeof(g_ticket_path), "%scelllink_join.txt", folder);
    if (!lock_init() || !start_thread()) return 0;
    g_state = 1;
    return 1;
}

void celllink_status(const void* data, int size, int last)
{
    if (g_state <= 0 || size <= 0 || size > MAX_FILE) return;
    lock();
    memcpy(g_status.data, data, (size_t)size);      /* one that was not written yet is out of date */
    g_status.size = size;
    if (last) g_stop = 1;
    unlock();
}

int celllink_wait(int ms)
{
    int done = g_state <= 0;
    for (; !done && ms > 0; ms -= 5) {
        lock();
        done = g_stopped;
        unlock();
        if (!done) sleep_ms(5);
    }
    return done;
}

int celllink_ticket(void* data, int size)
{
    int n;
    if (g_state <= 0 || size < MAX_FILE + 1) return 0;
    lock();
    n = g_problem;
    g_problem = 0;
    if (!n && g_ticket.size) {
        n = g_ticket.size;
        memcpy(data, g_ticket.data, (size_t)n);
        wipe(&g_ticket, sizeof(g_ticket));
    }
    unlock();
    return n;
}

/* ---------------------------------------------------------------- called by the XNA layer */

#if !defined(CELLLINK_TEST)
void xna_celllink_status(cil_array* t, int32_t length)
{
    if (!t || length > t->length || !celllink_start(cil_io_root())) return;
    celllink_status(CIL_ARRAY_DATA(t), length, 0);
}

void xna_celllink_close(cil_array* t, int32_t length)
{
    if (!t || length > t->length || !celllink_start(cil_io_root())) return;
    celllink_status(CIL_ARRAY_DATA(t), length, 1);
    celllink_wait(1000);
}

int32_t xna_celllink_ticket(cil_array* buf)
{
    if (!buf || !celllink_start(cil_io_root())) return 0;
    return celllink_ticket(CIL_ARRAY_DATA(buf), buf->length);
}
#endif
