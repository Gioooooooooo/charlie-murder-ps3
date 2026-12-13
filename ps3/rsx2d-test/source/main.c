/*
 * rsx2d-test - checks the cmgfx RSX 2D backend (xna/native/rsx) by reading frames back on
 * the PPU and comparing them with values computed on the CPU.
 *
 *  1. synthetic tests (blend modes, samplers, flips, rotation/origin, transform matrix,
 *     swizzled texture, render-target round trip and RT->RT chain, fragment-program
 *     constants, vertex/program ring wrap-around): run once as a warm-up (RPCS3 compiles
 *     shaders on first use), then again with every result printed as PASS/FAIL.
 *  2. real content (content.c): converted Charlie Murder .rsxt textures from
 *     /dev_hdd0/tmp/cmtest, compared with the converter's own decode, then an animated
 *     scene and a sprite throughput sweep.
 * Output: TTY lines starting with "rsx2d:". The program exits by itself.
 */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <stdarg.h>
#include <malloc.h>
#include <math.h>

#include "test.h"
#ifdef __PPU__
#include <unistd.h>
#include <sysutil/sysutil.h>
#include <sys/systime.h>
#include "rsx2d_fx_fpo.h"           /* Cg, compiled by cgcomp */
#define FX_IMAGE rsx2d_fx_fpo
#define FX_SIZE ((uint32_t)rsx2d_fx_fpo_size)
#define DEFAULT_DIR "/dev_hdd0/data/cmtest/"
#else
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include "rsx2d_fx_glsl.h"          /* the same effect in GLSL, xna/native/pc/test */
#define FX_IMAGE rsx2d_fx_glsl
#define FX_SIZE ((uint32_t)sizeof(rsx2d_fx_glsl))
#define DEFAULT_DIR "cmtest/"
#endif

char g_dir[256] = DEFAULT_DIR;
char g_outdir[256] = DEFAULT_DIR "out/";

int g_quiet = 0;
int g_pass = 0, g_fail = 0;
uint32_t *g_rb;
static int running = 1;
static FILE *g_log;
static int g_ntests = 0x7f, g_content = 1;   /* g_ntests: bit mask of synthetic tests */

int tprintf(const char *fmt, ...)
{
    va_list ap;
    va_start(ap, fmt);
    int n = vprintf(fmt, ap);
    va_end(ap);
    if (g_log) {
        va_start(ap, fmt);
        vfprintf(g_log, fmt, ap);
        va_end(ap);
        fflush(g_log);
    }
    return n;
}

void trace(const char *fmt, ...)
{
    if (!g_log)
        return;
    va_list ap;
    va_start(ap, fmt);
    vfprintf(g_log, fmt, ap);
    va_end(ap);
    fputc('\n', g_log);
    fflush(g_log);
}

int rsx_ok(const char *where)
{
    cmgfx_stats st;
    cmgfx_get_stats(&st);
    if (st.timeouts == 0)
        return 1;
    printf("rsx2d: RSX timeout(s) (%llu) seen by %s: stopping\n", (unsigned long long)st.timeouts, where);
    running = 0;
    return 0;
}

/* ---- helpers --------------------------------------------------------------------- */

uint64_t now_us(void)
{
#ifdef __PPU__
    static uint64_t freq;
    uint64_t tb;
    if (!freq)
        freq = sysGetTimebaseFrequency();
    __asm__ volatile("mftb %0" : "=r"(tb));
    return tb / (freq / 1000000u);
#else
    LARGE_INTEGER f, c;
    QueryPerformanceFrequency(&f);
    QueryPerformanceCounter(&c);
    return (uint64_t)(c.QuadPart / (f.QuadPart / 1000000));
#endif
}

void cmp_reset(cmp_stats *s)
{
    memset(s, 0, sizeof(*s));
    s->first_x = -1;
}

void cmp_pixel(cmp_stats *s, int32_t x, int32_t y, uint32_t got, uint32_t want, uint32_t tol)
{
    uint32_t e = 0, m = 0;
    for (int sh = 0; sh < 32; sh += 8) {
        int d = (int)((got >> sh) & 0xff) - (int)((want >> sh) & 0xff);
        if (d < 0) d = -d;
        e += d;
        if ((uint32_t)d > m) m = d;
    }
    s->pixels++;
    s->err_sum += e;
    if (m == 0) s->exact++;
    if (m > s->max_err) s->max_err = m;
    if (m > tol) {
        if (s->over_tol == 0) {
            s->first_x = x; s->first_y = y;
            s->first_got = got; s->first_want = want;
        }
        s->over_tol++;
    }
}

int report(const char *name, int ok, const char *fmt, ...)
{
    if (ok) g_pass++; else g_fail++;
    if (g_quiet)
        return ok;
    char buf[256];
    va_list ap;
    va_start(ap, fmt);
    vsnprintf(buf, sizeof(buf), fmt, ap);
    va_end(ap);
    printf("rsx2d: %s %s: %s\n", ok ? "PASS" : "FAIL", name, buf);
    return ok;
}

int report_cmp(const char *name, const cmp_stats *s, uint32_t tol)
{
    int ok = s->pixels > 0 && s->over_tol == 0;
    if (s->over_tol)
        return report(name, ok, "%llu px, %llu exact, max err %u, %llu over tol %u (first at %d,%d got %08x want %08x)",
                      (unsigned long long)s->pixels, (unsigned long long)s->exact, s->max_err,
                      (unsigned long long)s->over_tol, tol, s->first_x, s->first_y, s->first_got, s->first_want);
    return report(name, ok, "%llu px, %llu exact, max err %u (tol %u), mean abs err %.4f/channel",
                  (unsigned long long)s->pixels, (unsigned long long)s->exact, s->max_err, tol,
                  s->pixels ? (double)s->err_sum / (4.0 * (double)s->pixels) : 0.0);
}

/* reads back a region of the back buffer and compares it with expected (ARGB) */
static int check_region(const char *name, uint32_t x, uint32_t y, uint32_t w, uint32_t h,
                        const uint32_t *expected, uint32_t tol)
{
    cmp_stats s;
    cmp_reset(&s);
    if (cmgfx_read_pixels(NULL, x, y, w, h, g_rb) != CMGFX_OK)
        return report(name, 0, "read_pixels failed");
    for (uint32_t j = 0; j < h; j++)
        for (uint32_t i = 0; i < w; i++)
            cmp_pixel(&s, (int32_t)(x + i), (int32_t)(y + j), g_rb[j * w + i], expected[j * w + i], tol);
    return report_cmp(name, &s, tol);
}

void *load_file(const char *path, uint32_t *size)
{
    FILE *f = fopen(path, "rb");
    if (!f)
        return NULL;
    fseek(f, 0, SEEK_END);
    long n = ftell(f);
    fseek(f, 0, SEEK_SET);
    void *p = memalign(128, n > 0 ? (size_t)n : 1);
    if (p && fread(p, 1, (size_t)n, f) != (size_t)n) {
        free(p);
        p = NULL;
    }
    fclose(f);
    if (p && size)
        *size = (uint32_t)n;
    return p;
}

int write_raw(const char *path, const void *data, uint32_t size)
{
    FILE *f = fopen(path, "wb");
    if (!f)
        return -1;
    size_t n = fwrite(data, 1, size, f);
    fclose(f);
    return n == size ? 0 : -1;
}

static void put32le(uint8_t *p, uint32_t v) { p[0] = v; p[1] = v >> 8; p[2] = v >> 16; p[3] = v >> 24; }

int write_bmp(const char *path, const uint32_t *px, uint32_t w, uint32_t h)
{
    FILE *f = fopen(path, "wb");
    if (!f)
        return -1;
    uint32_t row = (w * 3 + 3) & ~3u;
    uint8_t hdr[54];
    memset(hdr, 0, sizeof(hdr));
    hdr[0] = 'B'; hdr[1] = 'M';
    put32le(hdr + 2, 54 + row * h);
    put32le(hdr + 10, 54);
    put32le(hdr + 14, 40);
    put32le(hdr + 18, w);
    put32le(hdr + 22, h);
    hdr[26] = 1; hdr[28] = 24;
    put32le(hdr + 34, row * h);
    fwrite(hdr, 1, 54, f);
    uint8_t *line = (uint8_t *)calloc(1, row);
    for (int y = (int)h - 1; y >= 0; y--) {
        for (uint32_t x = 0; x < w; x++) {
            uint32_t c = px[y * w + x];
            line[x * 3 + 0] = CB(c); line[x * 3 + 1] = CG(c); line[x * 3 + 2] = CR(c);
        }
        fwrite(line, 1, row, f);
    }
    free(line);
    fclose(f);
    return 0;
}

/* 0xAARRGGBB words -> A8R8G8B8 level data as the RSX stores it (bytes A, R, G, B) */
static cmgfx_texture *make_raw_argb(uint32_t w, uint32_t h, const uint32_t *px, int swizzled)
{
    uint8_t *b = (uint8_t *)malloc(w * h * 4);
    for (uint32_t i = 0; i < w * h; i++) {
        b[i * 4 + 0] = (uint8_t)CA(px[i]); b[i * 4 + 1] = (uint8_t)CR(px[i]);
        b[i * 4 + 2] = (uint8_t)CG(px[i]); b[i * 4 + 3] = (uint8_t)CB(px[i]);
    }
    int err = 0;
    cmgfx_texture *t = cmgfx_texture_create_raw(w, h, 1, swizzled ? 0x85 : (0x85 | 0x20), swizzled ? 0 : w * 4,
                                                0xAAE4, b, w * h * 4, &err);
    free(b);
    if (!t)
        printf("rsx2d: texture %ux%u create failed (%d)\n", w, h, err);
    return t;
}

cmgfx_texture *make_argb_texture(uint32_t w, uint32_t h, const uint32_t *px)
{
    return make_raw_argb(w, h, px, 0);
}

void set_sampler(uint32_t unit, int32_t filter, int32_t address)
{
    cmgfx_set_sampler_state(unit, filter, address, address, address, 4, 0.0f, 0);
}

static uint8_t clamp8(float v)
{
    if (v <= 0.0f) return 0;
    if (v >= 255.0f) return 255;
    return (uint8_t)(v + 0.5f);
}

/* ---- synthetic test data ---------------------------------------------------------- */

static uint32_t grad8[64], tex2x2[4], flip4[16], blend16[256], white1[1];
static cmgfx_texture *t_grad8, *t_2x2, *t_flip4, *t_blend16, *t_white1, *t_white1b, *t_swz8;
static cmgfx_program *fx;
static uint32_t *expbuf;

#define BG_XNA  xna(16, 32, 48, 255)
#define BG_ARGB argb(255, 16, 32, 48)

static uint32_t swizzle_index(uint32_t x, uint32_t y, uint32_t w, uint32_t h)
{
    uint32_t lw = 0, lh = 0, out = 0, bit = 0;
    while ((1u << lw) < w) lw++;
    while ((1u << lh) < h) lh++;
    uint32_t m = lw < lh ? lw : lh;
    for (uint32_t i = 0; i < m; i++) {
        out |= ((x >> i) & 1u) << bit++;
        out |= ((y >> i) & 1u) << bit++;
    }
    for (uint32_t i = m; i < lw; i++) out |= ((x >> i) & 1u) << bit++;
    for (uint32_t i = m; i < lh; i++) out |= ((y >> i) & 1u) << bit++;
    return out;
}

static int make_test_textures(void)
{
    for (int y = 0; y < 8; y++)
        for (int x = 0; x < 8; x++)
            grad8[y * 8 + x] = argb(255, x * 32 + 16, y * 32 + 16, 0x80);
    tex2x2[0] = argb(255, 0, 0, 0);     tex2x2[1] = argb(255, 255, 255, 255);
    tex2x2[2] = argb(255, 255, 0, 0);   tex2x2[3] = argb(255, 0, 0, 255);
    for (int y = 0; y < 4; y++)
        for (int x = 0; x < 4; x++)
            flip4[y * 4 + x] = argb(255, x * 60 + 10, y * 60 + 10, 200);
    for (int y = 0; y < 16; y++)
        for (int x = 0; x < 16; x++) {
            uint32_t a = x * 17, r = y * 17, g = 255 - y * 17, b = (x * y * 3) & 0xff;
            blend16[y * 16 + x] = argb(a, r, g, b);
        }
    white1[0] = 0xffffffffu;
    uint32_t swz[64];
    for (int y = 0; y < 8; y++)
        for (int x = 0; x < 8; x++)
            swz[swizzle_index(x, y, 8, 8)] = grad8[y * 8 + x];
    int err = 0;
    t_grad8 = make_argb_texture(8, 8, grad8);
    t_2x2 = make_argb_texture(2, 2, tex2x2);
    t_flip4 = make_argb_texture(4, 4, flip4);
    t_blend16 = make_argb_texture(16, 16, blend16);
    t_white1 = make_argb_texture(1, 1, white1);
    t_white1b = make_argb_texture(1, 1, white1);
    t_swz8 = make_raw_argb(8, 8, swz, 1);
    fx = cmgfx_program_create(FX_IMAGE, FX_SIZE, &err);
    if (!fx)
        printf("rsx2d: program create failed (%d)\n", err);
    return t_grad8 && t_2x2 && t_flip4 && t_blend16 && t_white1 && t_white1b && t_swz8 && fx;
}

static void start(uint32_t clear_xna)
{
    cmgfx_set_render_target(NULL);
    cmgfx_set_program(NULL);
    cmgfx_clear(CMGFX_CLEAR_TARGET, clear_xna, 1.0f, 0);
}

static void draw_simple(cmgfx_texture *t, float x, float y, float w, float h, uint32_t color, uint32_t fx_flags)
{
    cmgfx_sprite_draw(t, x, y, w, h, 0, 0, (float)cmgfx_texture_width(t), (float)cmgfx_texture_height(t),
                      color, 0.0f, 0.0f, 0.0f, fx_flags);
}

/* ---- synthetic tests --------------------------------------------------------------- */

static void test_geometry(void)
{
    start(BG_XNA);
    cmgfx_set_blend_opaque();
    set_sampler(0, CMGFX_FILTER_POINT, CMGFX_ADDRESS_CLAMP);
    cmgfx_sprite_begin(NULL);
    draw_simple(t_grad8, 100, 50, 8, 8, 0xffffffffu, 0);       /* 1:1 */
    draw_simple(t_grad8, 200, 50, 32, 32, 0xffffffffu, 0);     /* 4x */
    cmgfx_sprite_end();
    /* 1:1 with a 4-pixel border of background around it: checks position and orientation */
    for (int y = 0; y < 16; y++)
        for (int x = 0; x < 16; x++) {
            int tx = x - 4, ty = y - 4;
            expbuf[y * 16 + x] = (tx >= 0 && tx < 8 && ty >= 0 && ty < 8) ? grad8[ty * 8 + tx] : BG_ARGB;
        }
    check_region("geometry 1:1 (position, orientation, texel-exact)", 96, 46, 16, 16, expbuf, 0);
    for (int y = 0; y < 32; y++)
        for (int x = 0; x < 32; x++)
            expbuf[y * 32 + x] = grad8[(y / 4) * 8 + x / 4];
    check_region("point sampling 4x magnification", 200, 50, 32, 32, expbuf, 0);
    cmgfx_present();
}

enum { M_OPAQUE, M_ALPHA, M_ADDITIVE, M_NONPREMUL, M_SUBTRACT, M_ALPHA_TINT, M_COUNT };
static const char *mode_names[M_COUNT] = {
    "blend Opaque", "blend AlphaBlend (premultiplied)", "blend Additive", "blend NonPremultiplied",
    "blend game 'blendSubtract' (SrcAlpha, One, ReverseSubtract)", "blend AlphaBlend + vertex colour tint"
};

static void set_mode(int m)
{
    switch (m) {
    case M_OPAQUE:    cmgfx_set_blend_opaque(); break;
    case M_ALPHA:
    case M_ALPHA_TINT: cmgfx_set_blend_alpha(); break;
    case M_ADDITIVE:  cmgfx_set_blend_additive(); break;
    case M_NONPREMUL: cmgfx_set_blend_nonpremultiplied(); break;
    case M_SUBTRACT:  /* SpriteTools.Init: ColorSourceBlend=4, ColorDestinationBlend=0, ColorBlendFunction=2 (same for alpha) */
        cmgfx_set_blend_state(CMGFX_BLEND_SOURCE_ALPHA, CMGFX_BLEND_ONE, CMGFX_FUNC_REVERSE_SUBTRACT,
                              CMGFX_BLEND_SOURCE_ALPHA, CMGFX_BLEND_ONE, CMGFX_FUNC_REVERSE_SUBTRACT,
                              0xffffffffu, CMGFX_WRITE_ALL);
        break;
    }
}

static uint32_t blend_expect(int m, uint32_t s, uint32_t d, uint32_t tint_argb)
{
    float sc[4], dc[4], out[4];
    for (int i = 0; i < 4; i++) {
        int sh = 24 - 8 * i;   /* a, r, g, b */
        sc[i] = (float)((s >> sh) & 0xff) * (float)((tint_argb >> sh) & 0xff) / 255.0f;
        dc[i] = (float)((d >> sh) & 0xff);
    }
    float sa = sc[0] / 255.0f;
    for (int i = 0; i < 4; i++) {
        switch (m) {
        case M_OPAQUE:     out[i] = sc[i]; break;
        case M_ALPHA:
        case M_ALPHA_TINT: out[i] = sc[i] + dc[i] * (1.0f - sa); break;
        case M_ADDITIVE:   out[i] = sc[i] * sa + dc[i]; break;
        case M_NONPREMUL:  out[i] = sc[i] * sa + dc[i] * (1.0f - sa); break;
        case M_SUBTRACT:   out[i] = dc[i] - sc[i] * sa; break;
        default:           out[i] = 0;
        }
    }
    return argb(clamp8(out[0]), clamp8(out[1]), clamp8(out[2]), clamp8(out[3]));
}

static void test_blend(void)
{
    const uint32_t bg_xna = xna(100, 150, 200, 128), bg = argb(128, 100, 150, 200);
    const uint32_t tint_xna = xna(255, 128, 64, 255), tint = argb(255, 255, 128, 64);
    start(bg_xna);
    set_sampler(0, CMGFX_FILTER_POINT, CMGFX_ADDRESS_CLAMP);
    for (int m = 0; m < M_COUNT; m++) {
        set_mode(m);
        cmgfx_sprite_begin(NULL);
        draw_simple(t_blend16, 100 + m * 24, 100, 16, 16, m == M_ALPHA_TINT ? tint_xna : 0xffffffffu, 0);
        cmgfx_sprite_end();
    }
    for (int m = 0; m < M_COUNT; m++) {
        for (int i = 0; i < 256; i++)
            expbuf[i] = blend_expect(m, blend16[i], bg, m == M_ALPHA_TINT ? tint : 0xffffffffu);
        check_region(mode_names[m], 100 + m * 24, 100, 16, 16, expbuf, 1);
    }
    cmgfx_present();
}

static uint32_t lerp_argb(uint32_t a, uint32_t b, float t)
{
    float o[4];
    for (int i = 0; i < 4; i++) {
        int sh = 24 - 8 * i;
        o[i] = ((a >> sh) & 0xff) * (1.0f - t) + ((b >> sh) & 0xff) * t;
    }
    return argb(clamp8(o[0]), clamp8(o[1]), clamp8(o[2]), clamp8(o[3]));
}

static void test_sampler(void)
{
    start(BG_XNA);
    cmgfx_set_blend_opaque();
    /* a) point, 2x2 -> 64x64 */
    set_sampler(0, CMGFX_FILTER_POINT, CMGFX_ADDRESS_CLAMP);
    cmgfx_sprite_begin(NULL);
    draw_simple(t_2x2, 400, 50, 64, 64, 0xffffffffu, 0);
    cmgfx_sprite_end();
    /* b) linear clamp, 2x2 -> 64x64 */
    set_sampler(0, CMGFX_FILTER_LINEAR, CMGFX_ADDRESS_CLAMP);
    cmgfx_sprite_begin(NULL);
    draw_simple(t_2x2, 480, 50, 64, 64, 0xffffffffu, 0);
    cmgfx_sprite_end();
    /* c-e) source rectangle 4x4 texels on the 2x2 texture: wrap, clamp, mirror */
    const int32_t modes[3] = { CMGFX_ADDRESS_WRAP, CMGFX_ADDRESS_CLAMP, CMGFX_ADDRESS_MIRROR };
    for (int k = 0; k < 3; k++) {
        set_sampler(0, CMGFX_FILTER_POINT, modes[k]);
        cmgfx_sprite_begin(NULL);
        cmgfx_sprite_draw(t_2x2, 560 + k * 40, 50, 32, 32, 0, 0, 4, 4, 0xffffffffu, 0, 0, 0, 0);
        cmgfx_sprite_end();
    }

    for (int y = 0; y < 64; y++)
        for (int x = 0; x < 64; x++)
            expbuf[y * 64 + x] = tex2x2[(y / 32) * 2 + x / 32];
    check_region("sampler Point 2x2 -> 64x64", 400, 50, 64, 64, expbuf, 0);

    for (int y = 0; y < 64; y++)
        for (int x = 0; x < 64; x++) {
            float u = (x + 0.5f) / 64.0f * 2.0f - 0.5f, v = (y + 0.5f) / 64.0f * 2.0f - 0.5f;
            if (u < 0) u = 0;
            if (u > 1) u = 1;
            if (v < 0) v = 0;
            if (v > 1) v = 1;   /* clamp to edge: between texel centres 0 and 1 */
            uint32_t top = lerp_argb(tex2x2[0], tex2x2[1], u), bot = lerp_argb(tex2x2[2], tex2x2[3], u);
            expbuf[y * 64 + x] = lerp_argb(top, bot, v);
        }
    check_region("sampler Linear+Clamp 2x2 -> 64x64 (bilinear)", 480, 50, 64, 64, expbuf, 2);

    static const char *names[3] = { "sampler Point+Wrap, 4x4 texel source on 2x2",
                                    "sampler Point+Clamp, 4x4 texel source on 2x2",
                                    "sampler Point+Mirror, 4x4 texel source on 2x2" };
    for (int k = 0; k < 3; k++) {
        for (int y = 0; y < 32; y++)
            for (int x = 0; x < 32; x++) {
                int tx = x / 8, ty = y / 8;   /* 0..3 */
                int ix, iy;
                if (modes[k] == CMGFX_ADDRESS_WRAP) { ix = tx & 1; iy = ty & 1; }
                else if (modes[k] == CMGFX_ADDRESS_CLAMP) { ix = tx > 1 ? 1 : tx; iy = ty > 1 ? 1 : ty; }
                else { static const int mir[4] = { 0, 1, 1, 0 }; ix = mir[tx]; iy = mir[ty]; }
                expbuf[y * 32 + x] = tex2x2[iy * 2 + ix];
            }
        check_region(names[k], 560 + k * 40, 50, 32, 32, expbuf, 0);
    }
    cmgfx_present();
}

static void test_flip_rotate_transform(void)
{
    start(BG_XNA);
    cmgfx_set_blend_opaque();
    set_sampler(0, CMGFX_FILTER_POINT, CMGFX_ADDRESS_CLAMP);
    cmgfx_sprite_begin(NULL);
    for (uint32_t f = 0; f < 4; f++)
        draw_simple(t_flip4, 700 + f * 20, 50, 16, 16, 0xffffffffu, f);
    /* rotation pi/2 about the top-left corner */
    cmgfx_sprite_draw(t_grad8, 830, 50, 8, 8, 0, 0, 8, 8, 0xffffffffu, 1.5707963f, 0, 0, 0);
    /* rotation pi about the centre (origin 4,4) */
    cmgfx_sprite_draw(t_grad8, 860, 54, 8, 8, 0, 0, 8, 8, 0xffffffffu, 3.14159265f, 4, 4, 0);
    /* origin (4,4) with 2x scale, no rotation */
    cmgfx_sprite_draw(t_grad8, 900, 60, 16, 16, 0, 0, 8, 8, 0xffffffffu, 0.0f, 4, 4, 0);
    /* source rectangle (texels 2..5 x 1..4) */
    cmgfx_sprite_draw(t_grad8, 930, 50, 4, 4, 2, 1, 4, 4, 0xffffffffu, 0.0f, 0, 0, 0);
    cmgfx_sprite_end();
    /* transform matrix: scale 2, translate (1000, 50), XNA field order M11..M44 */
    static const float m[16] = { 2, 0, 0, 0, 0, 2, 0, 0, 0, 0, 1, 0, 1000, 50, 0, 1 };
    cmgfx_sprite_begin(m);
    draw_simple(t_grad8, 0, 0, 8, 8, 0xffffffffu, 0);
    cmgfx_sprite_end();
    /* swizzled texture */
    cmgfx_sprite_begin(NULL);
    draw_simple(t_swz8, 1100, 50, 8, 8, 0xffffffffu, 0);
    cmgfx_sprite_end();
    /* blit (scaled-present path), 2x point */
    cmgfx_blit(t_grad8, 1130, 50, 16, 16, CMGFX_FILTER_POINT);

    static const char *fn[4] = { "SpriteEffects None", "SpriteEffects FlipHorizontally",
                                 "SpriteEffects FlipVertically", "SpriteEffects FlipH|FlipV" };
    for (uint32_t f = 0; f < 4; f++) {
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++) {
                int tx = x / 4, ty = y / 4;
                if (f & 1) tx = 3 - tx;
                if (f & 2) ty = 3 - ty;
                expbuf[y * 16 + x] = flip4[ty * 4 + tx];
            }
        check_region(fn[f], 700 + f * 20, 50, 16, 16, expbuf, 0);
    }
    for (int y = 0; y < 8; y++)
        for (int x = 0; x < 8; x++)
            expbuf[y * 8 + x] = grad8[(822 + 8 - 1 - (822 + x)) * 8 + y];  /* tx = y, ty = 829 - sx */
    check_region("rotation pi/2 about top-left", 822, 50, 8, 8, expbuf, 0);
    for (int y = 0; y < 8; y++)
        for (int x = 0; x < 8; x++)
            expbuf[y * 8 + x] = grad8[(7 - y) * 8 + (7 - x)];
    check_region("rotation pi about origin (4,4)", 856, 50, 8, 8, expbuf, 0);
    for (int y = 0; y < 16; y++)
        for (int x = 0; x < 16; x++)
            expbuf[y * 16 + x] = grad8[(y / 2) * 8 + x / 2];
    check_region("origin (4,4) with scale 2", 892, 52, 16, 16, expbuf, 0);
    for (int y = 0; y < 4; y++)
        for (int x = 0; x < 4; x++)
            expbuf[y * 4 + x] = grad8[(y + 1) * 8 + (x + 2)];
    check_region("source rectangle", 930, 50, 4, 4, expbuf, 0);
    for (int y = 0; y < 16; y++)
        for (int x = 0; x < 16; x++)
            expbuf[y * 16 + x] = grad8[(y / 2) * 8 + x / 2];
    check_region("transform matrix (scale 2, translate 1000,50)", 1000, 50, 16, 16, expbuf, 0);
    check_region("swizzled A8R8G8B8 texture", 1100, 50, 8, 8, grad8, 0);
    check_region("cmgfx_blit 2x point (present scaling path)", 1130, 50, 16, 16, expbuf, 0);
    cmgfx_present();
}

static void test_render_target(void)
{
    int err = 0;
    cmgfx_texture *rt = cmgfx_render_target_create(200, 340, &err);
    cmgfx_texture *half = cmgfx_render_target_create(100, 170, &err);
    if (!rt || !half) {
        report("render target create", 0, "err %d", err);
        return;
    }
    const uint32_t rt_clear_xna = xna(10, 20, 30, 40), rt_clear = argb(40, 10, 20, 30);
    uint32_t *want = (uint32_t *)malloc(200 * 340 * 4);

    /* draw into the 200x340 target */
    cmgfx_set_render_target(rt);
    cmgfx_clear(CMGFX_CLEAR_TARGET, rt_clear_xna, 1.0f, 0);
    set_sampler(0, CMGFX_FILTER_POINT, CMGFX_ADDRESS_CLAMP);
    cmgfx_set_blend_opaque();
    cmgfx_sprite_begin(NULL);
    draw_simple(t_grad8, 5, 7, 32, 32, 0xffffffffu, 0);
    cmgfx_sprite_end();
    cmgfx_set_blend_alpha();
    cmgfx_sprite_begin(NULL);
    draw_simple(t_blend16, 60, 7, 16, 16, 0xffffffffu, 0);
    cmgfx_sprite_end();
    for (int y = 0; y < 340; y++)
        for (int x = 0; x < 200; x++) {
            uint32_t c = rt_clear;
            if (x >= 5 && x < 37 && y >= 7 && y < 39)
                c = grad8[((y - 7) / 4) * 8 + (x - 5) / 4];
            if (x >= 60 && x < 76 && y >= 7 && y < 23)
                c = blend_expect(M_ALPHA, blend16[(y - 7) * 16 + (x - 60)], c, 0xffffffffu);
            want[y * 200 + x] = c;
        }
    /* PPU read of the target's memory while it is still the bound surface (in RPCS3 a target
       that has since been sampled as a texture is not written back again) */
    cmp_stats s;
    cmp_reset(&s);
    if (cmgfx_read_pixels(rt, 0, 0, 200, 340, g_rb) == CMGFX_OK)
        for (int i = 0; i < 200 * 340; i++)
            cmp_pixel(&s, i % 200, i / 200, g_rb[i], want[i], 1);
    report_cmp("render target 200x340: clear + opaque and blended sprites, PPU read of its memory", &s, 1);
    /* RT -> RT: 2:1 linear downscale (bloom-style chain) */
    cmgfx_set_render_target(half);
    cmgfx_clear(CMGFX_CLEAR_TARGET, 0, 1.0f, 0);
    cmgfx_set_blend_opaque();
    set_sampler(0, CMGFX_FILTER_LINEAR, CMGFX_ADDRESS_CLAMP);
    cmgfx_sprite_begin(NULL);
    draw_simple(rt, 0, 0, 100, 170, 0xffffffffu, 0);
    cmgfx_sprite_end();

    /* back to the back buffer: draw the target 1:1 opaque and alpha-blended */
    start(BG_XNA);
    set_sampler(0, CMGFX_FILTER_POINT, CMGFX_ADDRESS_CLAMP);
    cmgfx_set_blend_opaque();
    cmgfx_sprite_begin(NULL);
    draw_simple(rt, 300, 300, 200, 340, 0xffffffffu, 0);
    draw_simple(half, 760, 300, 100, 170, 0xffffffffu, 0);
    cmgfx_sprite_end();
    cmgfx_set_blend_alpha();
    cmgfx_sprite_begin(NULL);
    draw_simple(rt, 520, 300, 200, 340, 0xffffffffu, 0);
    cmgfx_sprite_end();

    check_region("render target drawn to back buffer 1:1 (round trip incl. alpha)", 300, 300, 200, 340, want, 1);
    for (int i = 0; i < 200 * 340; i++)
        expbuf[i] = blend_expect(M_ALPHA, want[i], BG_ARGB, 0xffffffffu);
    check_region("render target drawn with AlphaBlend over background", 520, 300, 200, 340, expbuf, 1);
    for (int y = 0; y < 170; y++)
        for (int x = 0; x < 100; x++) {
            float acc[4] = { 0, 0, 0, 0 };
            for (int k = 0; k < 4; k++) {
                uint32_t c = want[(y * 2 + (k >> 1)) * 200 + x * 2 + (k & 1)];
                acc[0] += CA(c); acc[1] += CR(c); acc[2] += CG(c); acc[3] += CB(c);
            }
            expbuf[y * 100 + x] = argb(clamp8(acc[0] / 4), clamp8(acc[1] / 4), clamp8(acc[2] / 4), clamp8(acc[3] / 4));
        }
    check_region("RT -> RT 2:1 linear downscale, then to back buffer", 760, 300, 100, 170, expbuf, 2);
    cmgfx_present();
    cmgfx_texture_destroy(rt);
    cmgfx_texture_destroy(half);
    free(want);
}

static void test_program(void)
{
    int32_t p_tint = cmgfx_program_find_param(fx, "tint");
    int32_t p_amount = cmgfx_program_find_param(fx, "amount");
    int32_t u_overlay = cmgfx_program_find_sampler(fx, "overlay");
    trace("program: start");
    report("program lookup (tint, amount, sampler overlay -> unit 1)",
           p_tint >= 0 && p_amount >= 0 && u_overlay == 1, "tint=%d amount=%d overlay unit=%d",
           p_tint, p_amount, u_overlay);
    if (p_tint < 0 || p_amount < 0 || u_overlay != 1)
        return;

    start(BG_XNA);
    cmgfx_set_blend_opaque();
    set_sampler(0, CMGFX_FILTER_POINT, CMGFX_ADDRESS_CLAMP);
    set_sampler(1, CMGFX_FILTER_POINT, CMGFX_ADDRESS_CLAMP);
    cmgfx_set_texture(1, t_2x2);                 /* GraphicsDevice.Textures[1] */
    cmgfx_set_program(fx);
    static const float tints[4][4] = { { 1, 1, 1, 1 }, { 0.5f, 0, 1, 1 }, { 0, 1, 0, 1 }, { 1, 0.25f, 0.75f, 1 } };
    static const float amounts[4] = { 0.0f, 0.25f, 1.0f, 0.5f };
    /* batches 0 and 1 separate; 2 and 3 in one batch with the constants changed in between */
    for (int k = 0; k < 2; k++) {
        cmgfx_program_set_param(fx, p_tint, tints[k], 4);
        cmgfx_program_set_float(fx, p_amount, amounts[k]);
        cmgfx_sprite_begin(NULL);
        draw_simple(t_grad8, 100 + k * 30, 400, 16, 16, 0xffffffffu, 0);
        cmgfx_sprite_end();
    }
    cmgfx_sprite_begin(NULL);
    for (int k = 2; k < 4; k++) {
        cmgfx_program_set_param(fx, p_tint, tints[k], 4);
        cmgfx_program_set_float(fx, p_amount, amounts[k]);
        draw_simple(t_grad8, 100 + k * 30, 400, 16, 16, 0xffffffffu, 0);
    }
    cmgfx_sprite_end();
    cmgfx_set_program(NULL);
    cmgfx_sprite_begin(NULL);
    draw_simple(t_grad8, 220, 400, 8, 8, 0xffffffffu, 0);     /* default program again */
    cmgfx_sprite_end();

    trace("program: constants batches queued");
    /* program ring wrap: one upload per sprite, 3000 sprites */
    cmgfx_set_program(fx);
    cmgfx_sprite_begin(NULL);
    float zero = 0.0f;
    cmgfx_program_set_param(fx, p_amount, &zero, 1);
    for (int i = 0; i < 3000; i++) {
        float t[4] = { (i & 15) / 15.0f, ((i >> 4) & 15) / 15.0f, ((i >> 8) & 15) / 15.0f, 1.0f };
        cmgfx_program_set_param(fx, p_tint, t, 4);
        draw_simple(t_white1, 300 + i % 100, 450 + i / 100, 1, 1, 0xffffffffu, 0);
        if (i % 500 == 0)
            trace("program ring: sprite %d", i);
    }
    cmgfx_sprite_end();
    cmgfx_set_program(NULL);
    cmgfx_set_texture(1, NULL);

    for (int k = 0; k < 4; k++) {
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++) {
                uint32_t sv = grad8[(y / 2) * 8 + x / 2], ov = tex2x2[(y / 8) * 2 + x / 8];
                float o[4];
                for (int c = 0; c < 4; c++) {
                    int sh = 24 - 8 * c;    /* a r g b ; tint is r g b a */
                    float tv = c == 0 ? tints[k][3] : tints[k][c - 1];
                    o[c] = ((sv >> sh) & 0xff) * tv + ((ov >> sh) & 0xff) * amounts[k];
                }
                expbuf[y * 16 + x] = argb(clamp8(o[0]), clamp8(o[1]), clamp8(o[2]), clamp8(o[3]));
            }
        char name[96];
        snprintf(name, sizeof(name), "fragment program constants, sprite %d (%s)", k,
                 k < 2 ? "own batch" : "changed inside one batch");
        check_region(name, 100 + k * 30, 400, 16, 16, expbuf, 1);
    }
    check_region("default program after the external one", 220, 400, 8, 8, grad8, 0);
    for (int i = 0; i < 3000; i++)
        expbuf[i] = argb(255, (i & 15) * 17, ((i >> 4) & 15) * 17, ((i >> 8) & 15) * 17);
    cmgfx_stats st;
    cmgfx_get_stats(&st);
    char name[96];
    snprintf(name, sizeof(name), "program ring wrap: 3000 constant sets (%llu uploads so far)",
             (unsigned long long)st.program_uploads);
    check_region(name, 300, 450, 100, 30, expbuf, 1);
    cmgfx_present();
}

static uint32_t stress_color(uint32_t i, uint32_t seed)
{
    uint32_t h = (i + seed * 7919u) * 2654435761u;
    return xna(h >> 24, h >> 16, h >> 8, 255);
}

static void test_vertex_ring(void)
{
    const uint32_t N = 400 * 400;      /* 160000 sprites = 12.8 MB of vertices per frame */
    cmgfx_stats before, after;
    cmgfx_get_stats(&before);
    for (uint32_t seed = 0; seed < 3; seed++) {
        start(BG_XNA);
        cmgfx_set_blend_opaque();
        set_sampler(0, CMGFX_FILTER_POINT, CMGFX_ADDRESS_CLAMP);
        cmgfx_sprite_begin(NULL);
        for (uint32_t i = 0; i < N; i++) {
            cmgfx_texture *t = ((i / 1000) & 1) ? t_white1b : t_white1;   /* a draw call per 1000 */
            cmgfx_sprite_draw(t, (float)(600 + i % 400), (float)(300 + i / 400), 1, 1, 0, 0, 1, 1,
                              stress_color(i, seed), 0.0f, 0, 0, 0);
        }
        cmgfx_sprite_end();
        trace("vertex ring: frame %u queued", seed);
        if (seed < 2)
            cmgfx_present();
    }
    cmgfx_get_stats(&after);
    uint32_t *want = (uint32_t *)malloc(N * 4);
    for (uint32_t i = 0; i < N; i++) {
        uint32_t c = stress_color(i, 2);
        want[i] = argb(c >> 24, c & 0xff, (c >> 8) & 0xff, (c >> 16) & 0xff);
    }
    char name[160];
    snprintf(name, sizeof(name),
             "vertex ring wrap: 3 frames x 160000 sprites (%llu chunk switches, %llu fence waits, %llu draws)",
             (unsigned long long)(after.vertex_chunk_switches - before.vertex_chunk_switches),
             (unsigned long long)(after.fence_waits - before.fence_waits),
             (unsigned long long)(after.draw_calls - before.draw_calls));
    check_region(name, 600, 300, 400, 400, want, 0);
    free(want);
    cmgfx_present();
}

static void run_synthetic(int quiet)
{
    g_quiet = quiet;
    int p0 = g_pass, f0 = g_fail;
    static void (*const tests[])(void) = { test_geometry, test_blend, test_sampler, test_flip_rotate_transform,
                                           test_render_target, test_program, test_vertex_ring };
    static const char *names[] = { "geometry", "blend", "sampler", "flip/rotate/transform", "render target",
                                   "program", "vertex ring" };
    for (unsigned i = 0; i < sizeof(tests) / sizeof(tests[0]) && running; i++) {
        if (!(g_ntests & (1 << i)))
            continue;
        if (g_log)
            fprintf(g_log, "rsx2d: [%s] %s\n", quiet ? "warm-up" : "test", names[i]), fflush(g_log);
        tests[i]();
        trace("  done %s", names[i]);
        rsx_ok(names[i]);
    }
    g_quiet = 0;
    printf("rsx2d: synthetic %s: %d passed, %d failed\n", quiet ? "warm-up pass" : "suite",
           g_pass - p0, g_fail - f0);
    if (quiet) {
        g_pass = p0;
        g_fail = f0;
    }
}

#ifdef __PPU__
static void sysutil_cb(u64 status, u64 param, void *usrdata)
{
    (void)param; (void)usrdata;
    if (status == SYSUTIL_EXIT_GAME)
        running = 0;
}
#endif

int main(int argc, char **argv)
{
    (void)argc; (void)argv;
    setvbuf(stdout, NULL, _IONBF, 0);
#ifndef __PPU__
    /* PC: rsx2d_test_pc.exe [input folder] (default ./cmtest/); outputs go to <folder>/out/ */
    if (argc > 1) {
        snprintf(g_dir, sizeof(g_dir), "%s/", argv[1]);
        snprintf(g_outdir, sizeof(g_outdir), "%s/out/", argv[1]);
    }
#endif
    char path[300];
    snprintf(path, sizeof(path), "%stty.txt", g_outdir);
    g_log = fopen(path, "w");
    printf("rsx2d: progress log %s\n", g_log ? path : "could not be opened");
    /* optional <input folder>/mode.txt: "<synthetic test bit mask> <content 0/1>" (bisecting) */
    {
        snprintf(path, sizeof(path), "%smode.txt", g_dir);
        FILE *mf = fopen(path, "r");
        if (mf) {
            if (fscanf(mf, "%d %d", &g_ntests, &g_content) != 2)
                g_content = 1;
            fclose(mf);
            printf("rsx2d: mode.txt: synthetic test mask 0x%x, content %d\n", g_ntests, g_content);
        }
    }
    printf("rsx2d: start (built " __DATE__ " " __TIME__ ")\n");
#ifdef __PPU__
    sysUtilRegisterCallback(SYSUTIL_EVENT_SLOT0, sysutil_cb, NULL);
#endif

    cmgfx_config cfg;
    cmgfx_config_defaults(&cfg);
    cfg.backbuffer_width = SCREEN_W;      /* the game's PreferredBackBufferWidth/Height */
    cfg.backbuffer_height = SCREEN_H;
    int rc = cmgfx_init(&cfg);
    uint32_t dw, dh;
    cmgfx_display_size(&dw, &dh);
    printf("rsx2d: cmgfx_init -> %d, display %ux%u\n", rc, dw, dh);
    if (rc != CMGFX_OK || dw != SCREEN_W || dh != SCREEN_H) {
        printf("rsx2d: needs a 1280x720 display, stopping\n");
        return 1;
    }
    g_rb = (uint32_t *)memalign(128, SCREEN_W * SCREEN_H * 4);
    expbuf = (uint32_t *)memalign(128, SCREEN_W * SCREEN_H * 4);
    if (!g_rb || !expbuf || !make_test_textures()) {
        printf("rsx2d: setup failed\n");
        return 1;
    }

    run_synthetic(1);
    if (running)
        run_synthetic(0);
#ifdef __PPU__
    sysUtilCheckCallback();
#endif

    if (running && g_content)
        run_content_tests();
    if (running && g_content && rsx_ok("content tests"))
        run_scene(900);
    if (running && g_content && rsx_ok("scene"))
        run_throughput();

    cmgfx_stats st;
    cmgfx_get_stats(&st);
    printf("rsx2d: stats: %llu frames, %llu draw calls, %llu sprites, %llu vertex chunk switches, "
           "%llu fence waits (%llu us), %llu program uploads, %u textures alive, %u KB local\n",
           (unsigned long long)st.frames, (unsigned long long)st.draw_calls, (unsigned long long)st.sprites,
           (unsigned long long)st.vertex_chunk_switches, (unsigned long long)st.fence_waits,
           (unsigned long long)st.fence_wait_us, (unsigned long long)st.program_uploads,
           st.textures_alive, st.local_bytes_in_use / 1024);
    printf("rsx2d: TOTAL %d passed, %d failed\n", g_pass, g_fail);
    cmgfx_shutdown();
    printf("rsx2d: exit\n");
    if (g_log)
        fclose(g_log);
    return 0;
}
