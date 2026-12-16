/* cil_io.c - file I/O behind System.IO.FileStream / File (bcl/corlib/IO.cs), on C stdio.
 * PSL1GHT's newlib routes stdio to the lv2 file system (/dev_hdd0/..., /dev_usb000/...). */
#if defined(_MSC_VER) && !defined(_CRT_SECURE_NO_WARNINGS)
#define _CRT_SECURE_NO_WARNINGS   /* fopen */
#endif
#include "cil_runtime.h"
#include <stdio.h>
#include <stdlib.h>

#define CIL_MAX_FILES 64
static FILE* g_files[CIL_MAX_FILES];

/* Relative paths are taken relative to a root folder (the title folder of a game: XNA titles
   open their files relative to it). lv2 has no current directory, so on the PS3 the program
   sets the root with cil_io_set_root (default /dev_hdd0/tmp/); on a PC the default is the
   current directory, or CIL2C_ROOT if set. Backslashes are turned into slashes. */
#if defined(__PPU__)
#define CIL_REL_ROOT "/dev_hdd0/tmp/"
#else
#define CIL_REL_ROOT ""
#endif

static char g_root[1024] = CIL_REL_ROOT;
static int g_root_init;

void cil_io_set_root(const char* root)
{
    size_t n = root ? strlen(root) : 0;
    g_root_init = 1;
    if (n == 0) { g_root[0] = 0; return; }
    if (n > sizeof(g_root) - 2) n = sizeof(g_root) - 2;
    memcpy(g_root, root, n);
    if (g_root[n - 1] != '/' && g_root[n - 1] != '\\') g_root[n++] = '/';
    g_root[n] = 0;
}

const char* cil_io_root(void)
{
    if (!g_root_init) {
        const char* e = cil_platform_getenv("CIL2C_ROOT");
        g_root_init = 1;
        if (e && *e) cil_io_set_root(e);
    }
    return g_root;
}

static int is_absolute(const uint16_t* c, int32_t n)
{
    if (n > 0 && (c[0] == '/' || c[0] == '\\')) return 1;
    if (n > 1 && c[1] == ':') return 1;   /* C:\... (PC) or dev_hdd0:... style */
    return 0;
}

/* A path that fopen would cut short at a NUL, or a relative one that climbs out of the root. */
static int is_forbidden(const uint16_t* c, int32_t n)
{
    int32_t i, start = 0, depth = 0;
    int relative = !is_absolute(c, n);
    for (i = 0; i <= n; i++) {
        int32_t len = i - start;
        if (i < n && c[i] == 0) return 1;
        if (i < n && c[i] != '/' && c[i] != '\\') continue;
        if (len == 2 && c[start] == '.' && c[start + 1] == '.') { if (--depth < 0 && relative) return 1; }
        else if (len > 0 && !(len == 1 && c[start] == '.')) depth++;
        start = i + 1;
    }
    return 0;
}

/* UTF-16 path -> UTF-8 (malloc'd), resolved against the root; NULL if it is forbidden */
char* cil_io_resolve(cil_string* s)
{
    int32_t i, k = 0;
    const char* root = cil_io_root();
    size_t rl = strlen(root);
    char* p;
    if (is_forbidden(s->chars, s->length)) return NULL;
    p = (char*)malloc((size_t)s->length * 3 + rl + 1);
    if (!p) return NULL;
    if (!is_absolute(s->chars, s->length)) {
        memcpy(p, root, rl);
        k = (int32_t)rl;
    }
    for (i = 0; i < s->length; i++) {
        uint32_t c = s->chars[i];
        if (c == '\\') c = '/';
        if (c < 0x80) p[k++] = (char)c;
        else if (c < 0x800) { p[k++] = (char)(0xC0 | (c >> 6)); p[k++] = (char)(0x80 | (c & 0x3F)); }
        else { p[k++] = (char)(0xE0 | (c >> 12)); p[k++] = (char)(0x80 | ((c >> 6) & 0x3F)); p[k++] = (char)(0x80 | (c & 0x3F)); }
    }
    p[k] = 0;
    return p;
}

#define path_utf8 cil_io_resolve

static int g_trace;
void cil_io_set_trace(int on) { g_trace = on; }

static void trace_open(const char* p, int32_t mode, int ok)
{
    char line[1200];
    size_t rl = strlen(g_root);
    int n;
    if (rl && strncmp(p, g_root, rl) == 0) p += rl;
    n = snprintf(line, sizeof(line), "io: open %s%s%s\n", p, mode == 3 ? "" : " (write)", ok ? "" : " - failed");
    if (n > 0) cil_platform_write(1, line, (size_t)(n < (int)sizeof(line) ? n : (int)sizeof(line) - 1));
}

/* FileMode: CreateNew=1 Create=2 Open=3 OpenOrCreate=4 Truncate=5 Append=6; FileAccess: Read=1 Write=2 ReadWrite=3.
   Returns a handle >= 0, -1 if the file does not exist, -2 on other errors. */
int32_t cil_file_open(cil_string* path, int32_t mode, int32_t access)
{
    char* p;
    FILE* f = NULL;
    int32_t h;
    for (h = 0; h < CIL_MAX_FILES && g_files[h]; h++) { }
    if (h == CIL_MAX_FILES) return -2;
    p = path_utf8((cil_string*)cil_nullchk(path));
    if (!p) return -2;
    switch (mode) {
    case 3: f = fopen(p, access == 1 ? "rb" : "r+b"); if (!f) { if (g_trace) trace_open(p, mode, 0); free(p); return -1; } break;
    case 1: f = fopen(p, "rb"); if (f) { fclose(f); free(p); return -2; } f = fopen(p, "w+b"); break;
    case 2: case 5: f = fopen(p, "w+b"); break;
    case 4: f = fopen(p, access == 1 ? "rb" : "r+b"); if (!f) f = fopen(p, "w+b"); break;
    case 6: f = fopen(p, "ab"); break;
    default: break;
    }
    if (g_trace) trace_open(p, mode, f != NULL);
    free(p);
    if (!f) return -2;
    g_files[h] = f;
    return h;
}

static FILE* file_of(int32_t h)
{
    if (h < 0 || h >= CIL_MAX_FILES || !g_files[h]) cil_throw_kind(CIL_EX_INVALIDOPERATION);
    return g_files[h];
}

int32_t cil_file_read(int32_t h, cil_array* buf, int32_t off, int32_t count)
{
    FILE* f = file_of(h);
    return (int32_t)fread((char*)CIL_ARRAY_DATA(cil_nullchk(buf)) + off, 1, (size_t)count, f);
}

int32_t cil_file_write(int32_t h, cil_array* buf, int32_t off, int32_t count)
{
    FILE* f = file_of(h);
    return (int32_t)fwrite((char*)CIL_ARRAY_DATA(cil_nullchk(buf)) + off, 1, (size_t)count, f);
}

int64_t cil_file_seek(int32_t h, int64_t off, int32_t origin)
{
    FILE* f = file_of(h);
    fseek(f, (long)off, origin == 0 ? SEEK_SET : origin == 1 ? SEEK_CUR : SEEK_END);
    return (int64_t)ftell(f);
}

int64_t cil_file_length(int32_t h)
{
    FILE* f = file_of(h);
    long cur = ftell(f), end;
    fseek(f, 0, SEEK_END);
    end = ftell(f);
    fseek(f, cur, SEEK_SET);
    return (int64_t)end;
}

void cil_file_close(int32_t h)
{
    FILE* f = file_of(h);
    fclose(f);
    g_files[h] = NULL;
}

uint8_t cil_file_exists(cil_string* path)
{
    char* p = path_utf8((cil_string*)cil_nullchk(path));
    FILE* f;
    if (!p) return 0;
    f = fopen(p, "rb");
    free(p);
    if (!f) return 0;
    fclose(f);
    return 1;
}
