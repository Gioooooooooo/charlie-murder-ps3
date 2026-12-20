/*
 * test_celllink.c - the thread that reads and writes CellLink's files (xna/native/xna_celllink.c), on the
 * real file system. run_tests.py builds and runs it on the PC, in a folder of its own.
 */
#define _CRT_SECURE_NO_WARNINGS
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>
#include <string.h>
#include "xna_celllink.h"

#define STATUS "celllink_status.txt"
#define TICKET "celllink_join.txt"

static int failures;
static void check(int ok, const char* what) { if (!ok) { failures++; printf("  FAIL: %s\n", what); } }
static int size_of(const char* path)
{
    WIN32_FILE_ATTRIBUTE_DATA d;
    return GetFileAttributesExA(path, GetFileExInfoStandard, &d) ? (int)d.nFileSizeLow : -1;
}
static void put(const char* path, char c, int size)
{
    FILE* f = fopen("new.txt", "wb");
    while (size--) fputc(c, f);
    fclose(f);
    MoveFileExA("new.txt", path, MOVEFILE_REPLACE_EXISTING);
}
static int take(char* buf, int ms)
{
    int n = 0;
    for (; n == 0 && ms > 0; ms -= 10) { n = celllink_ticket(buf, 2049); if (!n) Sleep(10); }
    return n;
}

static void take_back(void) { DeleteFileA(TICKET); }

int main(void)
{
    static char buf[4096], text[2048];
    int i, whole = 0, n;
    DWORD slowest = 0;
    DeleteFileA(STATUS);
    put(TICKET, 'a', 100);      /* it is there before the program starts */
    check(celllink_start("") && celllink_start(""), "starts once");
    n = take(buf, 1000);
    check(n == 100 && buf[0] == 'a' && size_of(TICKET) == -1, "a ticket at startup is taken at once, and deleted");
    check(celllink_ticket(buf, 2049) == 0, "once");
    put(TICKET, 'b', 5000);
    check(take(buf, 4000) == 2049 && size_of(TICKET) == -1, "of a file that is too large there are 2049 bytes");
    put(TICKET, 'c', 0);
    Sleep(2500);
    check(celllink_ticket(buf, 2049) == 1 && buf[0] == 0 && size_of(TICKET) == -1, "an empty one is deleted, and is no ticket");

    /* one that the game has not taken yet is not lost to the next */
    put(TICKET, 'd', 10);
    Sleep(2500);
    put(TICKET, 'e', 11);
    Sleep(2500);
    check(take(buf, 100) == 10 && buf[0] == 'd', "the first");
    check(take(buf, 4000) == 11 && buf[0] == 'e', "then the second");

    /* CellLink takes it back at the last moment */
    celllink_before_delete = take_back;
    put(TICKET, 'g', 10);
    check(take(buf, 3000) == 0 && size_of(TICKET) == -1, "a ticket that was taken back is none, and no problem");
    celllink_before_delete = NULL;

    /* never used if it cannot be deleted: the next start would find it again */
    put(TICKET, 'f', 10);
    SetFileAttributesA(TICKET, FILE_ATTRIBUTE_READONLY);
    check(take(buf, 4000) == CELLLINK_NOT_DELETED && size_of(TICKET) == 10, "read-only: refused");
    check(take(buf, 2500) == 0, "and said once");
    SetFileAttributesA(TICKET, FILE_ATTRIBUTE_NORMAL);
    check(take(buf, 4000) == 10, "and used when it can be deleted");

    /* a reader sees whole files only, and the game's call does not wait for the disk */
    for (i = 0; i < 300; i++) {
        DWORD t = GetTickCount();
        FILE* f;
        memset(text, 'A' + i % 26, sizeof(text));
        celllink_status(text, 1000 + i, 0);
        t = GetTickCount() - t;
        if (t > slowest) slowest = t;
        Sleep(7);
        f = fopen(STATUS, "rb");
        if (!f) continue;
        n = (int)fread(buf, 1, sizeof(buf), f);
        fclose(f);
        if (n < 1000) check(0, "half a file");
        else {
            int k = 1;
            while (k < n && buf[k] == buf[0]) k++;
            check(k == n, "a mixed file");
            whole++;
        }
    }
    check(whole > 100, "the file was there");
    check(slowest < 50, "the game did not wait");

    /* a reader that has the file open only delays it */
    {
        HANDLE h;
        Sleep(200);
        h = CreateFileA(STATUS, GENERIC_READ, FILE_SHARE_READ, NULL, OPEN_EXISTING, 0, NULL);
        celllink_status("held", 4, 0);
        Sleep(300);
        check(h != INVALID_HANDLE_VALUE && size_of(STATUS) != 4, "held");
        CloseHandle(h);
        Sleep(300);
        check(size_of(STATUS) == 4, "written when the reader is done");
        h = CreateFileA(STATUS, GENERIC_READ, FILE_SHARE_READ, NULL, OPEN_EXISTING, 0, NULL);
        celllink_status("final", 5, 1);
        check(!celllink_wait(200), "not written yet, and it says so");
        CloseHandle(h);
    }
    check(celllink_wait(1000), "the last status is written in time");
    check(size_of(STATUS) == 5 && size_of(STATUS ".tmp") == -1, "and nothing is left over");
    if (failures) printf("  longest call %lu ms, %d whole files read\n", (unsigned long)slowest, whole);
    return failures != 0;
}
