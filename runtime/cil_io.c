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

/* UTF-16 path -> UTF-8 (malloc'd) */
#if defined(__PPU__)
/* lv2 has no current directory: relative paths are taken relative to this folder */
#define CIL_REL_ROOT "/dev_hdd0/tmp/"
#else
#define CIL_REL_ROOT ""
#endif

static char* path_utf8(cil_string* s)
{
    int32_t i, k = 0;
    char* p = (char*)malloc((size_t)s->length * 3 + sizeof(CIL_REL_ROOT));
    if (!p) return NULL;
    if (s->length == 0 || s->chars[0] != '/') {
        memcpy(p, CIL_REL_ROOT, sizeof(CIL_REL_ROOT) - 1);
        k = (int32_t)sizeof(CIL_REL_ROOT) - 1;
    }
    for (i = 0; i < s->length; i++) {
        uint32_t c = s->chars[i];
        if (c < 0x80) p[k++] = (char)c;
        else if (c < 0x800) { p[k++] = (char)(0xC0 | (c >> 6)); p[k++] = (char)(0x80 | (c & 0x3F)); }
        else { p[k++] = (char)(0xE0 | (c >> 12)); p[k++] = (char)(0x80 | ((c >> 6) & 0x3F)); p[k++] = (char)(0x80 | (c & 0x3F)); }
    }
    p[k] = 0;
    return p;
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
    case 3: f = fopen(p, access == 1 ? "rb" : "r+b"); if (!f) { free(p); return -1; } break;
    case 1: f = fopen(p, "rb"); if (f) { fclose(f); free(p); return -2; } f = fopen(p, "w+b"); break;
    case 2: case 5: f = fopen(p, "w+b"); break;
    case 4: f = fopen(p, access == 1 ? "rb" : "r+b"); if (!f) f = fopen(p, "w+b"); break;
    case 6: f = fopen(p, "ab"); break;
    default: break;
    }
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
