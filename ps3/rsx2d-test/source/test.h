/* rsx2d-test shared helpers */
#ifndef RSX2D_TEST_H
#define RSX2D_TEST_H

#include <stdint.h>
#include "cmgfx.h"

/* The same test sources build for the PS3 (PSL1GHT, cmgfx on the RSX) and for the PC
   (xna/native/pc/build.ps1, cmgfx on OpenGL). */
#ifndef __PPU__
#ifndef _CRT_SECURE_NO_WARNINGS
#define _CRT_SECURE_NO_WARNINGS
#endif
#include <stdlib.h>
#define memalign(align, size) malloc(size)
#endif

extern char g_dir[256];       /* input folder (.rsxt, .rgba), ends with a slash */
extern char g_outdir[256];    /* output folder for readbacks, ends with a slash */

#define SCREEN_W 1280
#define SCREEN_H 720

/* packed XNA colour (R in the low byte) */
static inline uint32_t xna(uint32_t r, uint32_t g, uint32_t b, uint32_t a)
{
    return (r & 0xff) | ((g & 0xff) << 8) | ((b & 0xff) << 16) | ((a & 0xff) << 24);
}
static inline uint32_t argb(uint32_t a, uint32_t r, uint32_t g, uint32_t b)
{
    return ((a & 0xff) << 24) | ((r & 0xff) << 16) | ((g & 0xff) << 8) | (b & 0xff);
}
#define CA(c) (((c) >> 24) & 0xff)
#define CR(c) (((c) >> 16) & 0xff)
#define CG(c) (((c) >> 8) & 0xff)
#define CB(c) ((c) & 0xff)

typedef struct cmp_stats {
    uint64_t pixels, exact, over_tol, err_sum;   /* err_sum over channels */
    uint32_t max_err;
    int32_t first_x, first_y;                    /* first pixel over tolerance */
    uint32_t first_got, first_want;
} cmp_stats;

void cmp_reset(cmp_stats *s);
void cmp_pixel(cmp_stats *s, int32_t x, int32_t y, uint32_t got, uint32_t want, uint32_t tol);
int  report(const char *name, int ok, const char *fmt, ...);
int  report_cmp(const char *name, const cmp_stats *s, uint32_t tol);

extern int g_quiet;          /* warm-up pass: results counted, not printed */
extern int g_pass, g_fail;
extern uint32_t *g_rb;       /* SCREEN_W x SCREEN_H readback buffer */

uint64_t now_us(void);
void *load_file(const char *path, uint32_t *size);
int  write_bmp(const char *path, const uint32_t *argb_px, uint32_t w, uint32_t h);
int  write_raw(const char *path, const void *data, uint32_t size);

cmgfx_texture *make_argb_texture(uint32_t w, uint32_t h, const uint32_t *px);
void set_sampler(uint32_t unit, int32_t filter, int32_t address);

/* printf to the TTY and, when open, to <out dir>/tty.txt (readable while RPCS3 runs) */
int tprintf(const char *fmt, ...);
#define printf tprintf
int rsx_ok(const char *where);
void trace(const char *fmt, ...);  /* progress, to tty.txt only */   /* 0 once cmgfx reported an RSX timeout */

void run_content_tests(void);
void run_scene(uint32_t frames);
void run_throughput(void);

#endif
