/*
 * rsx2d-test, real content: converted Charlie Murder textures (.rsxt) loaded from
 * /dev_hdd0/data/cmtest/, each compared with the converter's own level-0 decode (<name>.rgba:
 * "RGBA", u16 w, u16 h big-endian, then R,G,B,A bytes) after a 1:1 draw; then an animated
 * scene (background, alpha-blended characters, rotation, additive glow) whose untransformed
 * part is compared with a CPU composite of the same decodes; then a throughput sweep.
 * The game data is not part of the repository; tools put it on the virtual HDD.
 */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <malloc.h>
#include <math.h>

#include "test.h"


typedef struct asset {
    const char *name;
    int dxt;                 /* decoded by the RSX's DXT unit: small tolerance */
    cmgfx_texture *tex;
    uint8_t *rgba;           /* converter decode, R,G,B,A */
    uint32_t w, h;
} asset;

enum { A_MAPBACK, A_BABY, A_BARTENDER, A_GLOW, A_ICONS, A_HAT, A_ARIAL, A_SKALOGO, A_COUNT };
static asset assets[A_COUNT] = {
    { "mapback0", 1 }, { "babycharlie", 1 }, { "bartender", 1 }, { "glow", 1 },
    { "icons", 0 }, { "hat_glassesdarklens", 0 }, { "Arial", 1 }, { "skalogo", 1 },
};
static int assets_ok;

#define DXT_TOL 4

/* RPCS3 (Write Color Buffers) intermittently leaves the last 32 bytes of a 1280x720 surface
   (pixels 1272..1279 of row 719) stale in guest memory: the probes below show the RSX drew
   them (the same pixels sampled on the GPU are right). Full-surface comparisons therefore
   leave those 8 pixels out and report them separately as INFO. */
static int surface_tail(uint32_t x, uint32_t y) { return y == SCREEN_H - 1 && x >= SCREEN_W - 8; }

static void report_tail(const char *what, const uint32_t *rb, uint32_t stride, const asset *a, uint32_t tol);

static uint32_t expected_argb(const asset *a, uint32_t x, uint32_t y)
{
    const uint8_t *p = a->rgba + (y * a->w + x) * 4;
    return argb(p[3], p[0], p[1], p[2]);
}

static int load_assets(void)
{
    char path[300];
    for (int i = 0; i < A_COUNT; i++) {
        asset *a = &assets[i];
        uint32_t size = 0, esize = 0;
        snprintf(path, sizeof(path), "%s%s.rsxt", g_dir, a->name);
        void *blob = load_file(path, &size);
        snprintf(path, sizeof(path), "%s%s.rgba", g_dir, a->name);
        uint8_t *exp = (uint8_t *)load_file(path, &esize);
        if (!blob || !exp || esize < 8 || memcmp(exp, "RGBA", 4) != 0) {
            printf("rsx2d: missing %s (.rsxt %p, .rgba %p) in %s\n", a->name, blob, (void *)exp, g_dir);
            return 0;
        }
        int err = 0;
        uint64_t t0 = now_us();
        a->tex = cmgfx_texture_create_rsxt(blob, size, &err);
        uint64_t t1 = now_us();
        free(blob);
        a->w = ((uint32_t)exp[4] << 8) | exp[5];
        a->h = ((uint32_t)exp[6] << 8) | exp[7];
        a->rgba = exp + 8;
        if (!a->tex || cmgfx_texture_width(a->tex) != a->w || cmgfx_texture_height(a->tex) != a->h) {
            printf("rsx2d: %s: cmgfx_texture_create_rsxt failed (%d)\n", a->name, err);
            return 0;
        }
        printf("rsx2d: loaded %s.rsxt: %ux%u, GCM format 0x%02x, %u level(s), %u bytes (%llu us)\n",
               a->name, a->w, a->h, cmgfx_texture_gcm_format(a->tex), cmgfx_texture_levels(a->tex),
               size, (unsigned long long)(t1 - t0));
    }
    return 1;
}

static void report_tail(const char *what, const uint32_t *rb, uint32_t stride, const asset *a, uint32_t tol)
{
    uint32_t stale = 0;
    for (uint32_t x = SCREEN_W - 8; x < SCREEN_W; x++) {
        cmp_stats t;
        cmp_reset(&t);
        cmp_pixel(&t, x, SCREEN_H - 1, rb[(SCREEN_H - 1) * stride + x], expected_argb(a, x, SCREEN_H - 1), tol);
        stale += (uint32_t)t.over_tol;
    }
    printf("rsx2d: INFO %s: last 8 px of the surface (left out above): %u of 8 stale in the PPU readback\n", what, stale);
}

/* Every texture drawn 1:1 (opaque, point and linear) and compared with the converter decode. */
void run_content_tests(void)
{
    assets_ok = load_assets();
    report("load converted .rsxt textures", assets_ok, "%d textures", assets_ok ? A_COUNT : 0);
    if (!assets_ok)
        return;
    for (int pass = 0; pass < 2; pass++) {
        int32_t filter = pass == 0 ? CMGFX_FILTER_POINT : CMGFX_FILTER_LINEAR;
        for (int i = 0; i < A_COUNT; i++) {
            asset *a = &assets[i];
            uint32_t w = a->w < SCREEN_W ? a->w : SCREEN_W, h = a->h < SCREEN_H ? a->h : SCREEN_H;
            for (int warm = 0; warm < 2; warm++) {
                cmgfx_set_render_target(NULL);
                cmgfx_clear(CMGFX_CLEAR_TARGET, xna(255, 0, 255, 255), 1.0f, 0);
                cmgfx_set_blend_opaque();
                set_sampler(0, filter, CMGFX_ADDRESS_CLAMP);
                cmgfx_sprite_begin(NULL);
                cmgfx_sprite_draw(a->tex, 0, 0, (float)a->w, (float)a->h, 0, 0, (float)a->w, (float)a->h,
                                  0xffffffffu, 0.0f, 0, 0, 0);
                cmgfx_sprite_end();
                if (!warm)
                    cmgfx_present();   /* first draw with a new texture format: let RPCS3 settle */
            }
            cmp_stats s;
            cmp_reset(&s);
            uint32_t tol = a->dxt ? DXT_TOL : 0;
            if (cmgfx_read_pixels(NULL, 0, 0, w, h, g_rb) == CMGFX_OK)
                for (uint32_t y = 0; y < h; y++)
                    for (uint32_t x = 0; x < w; x++)
                        if (!(w == SCREEN_W && h == SCREEN_H && surface_tail(x, y)))
                            cmp_pixel(&s, x, y, g_rb[y * w + x], expected_argb(a, x, y), tol);
            if (w == SCREEN_W && h == SCREEN_H)
                report_tail(a->name, g_rb, w, a, tol);
            char name[128];
            snprintf(name, sizeof(name), "real texture %s (%ux%u GCM 0x%02x) 1:1 %s vs converter decode",
                     a->name, a->w, a->h, cmgfx_texture_gcm_format(a->tex), pass == 0 ? "Point" : "Linear");
            report_cmp(name, &s, tol);
            if (pass == 0 && i == A_MAPBACK)
            {
                char p2[300];
                snprintf(p2, sizeof(p2), "%smapback0_readback.bmp", g_outdir);
                write_bmp(p2, g_rb, w, h);
            }
            cmgfx_present();
            if (i == A_MAPBACK) {
                /* probes for the last 32 bytes of the 1280x720 surface (pixels 1272..1279, 719):
                   (a) the same frame read from the display buffer after the flip,
                   (b) the bottom-right 64x8 texels drawn elsewhere on screen */
                cmp_stats pa, pb;
                cmp_reset(&pa);
                if (cmgfx_read_front(1216, 712, 64, 8, g_rb) == CMGFX_OK)
                    for (uint32_t y = 0; y < 8; y++)
                        for (uint32_t x = 0; x < 64; x++)
                            cmp_pixel(&pa, 1216 + x, 712 + y, g_rb[y * 64 + x], expected_argb(a, 1216 + x, 712 + y), tol);
                printf("rsx2d: INFO re-read of the bottom-right 64x8 after the flip: %llu of 512 px within tol, max err %u\n",
                       (unsigned long long)(pa.pixels - pa.over_tol), pa.max_err);
                cmgfx_set_render_target(NULL);
                cmgfx_clear(CMGFX_CLEAR_TARGET, xna(255, 0, 255, 255), 1.0f, 0);
                cmgfx_sprite_begin(NULL);
                cmgfx_sprite_draw(a->tex, 600, 300, 64, 8, 1216, 712, 64, 8, 0xffffffffu, 0.0f, 0, 0, 0);
                cmgfx_sprite_end();
                cmp_reset(&pb);
                if (cmgfx_read_pixels(NULL, 600, 300, 64, 8, g_rb) == CMGFX_OK)
                    for (uint32_t y = 0; y < 8; y++)
                        for (uint32_t x = 0; x < 64; x++)
                            cmp_pixel(&pb, x, y, g_rb[y * 64 + x], expected_argb(a, 1216 + x, 712 + y), tol);
                report_cmp(pass == 0 ? "probe (Point): mapback0 bottom-right 64x8 texels drawn at (600,300)"
                                     : "probe (Linear): mapback0 bottom-right 64x8 texels drawn at (600,300)", &pb, tol);
                /* (c) mapback0 drawn 1:1 into a 1280x720 render target (whose memory is read too),
                   then that target drawn at (-8,-1): its last 8 pixels land at (1264..1271, 718) */
                int e2 = 0;
                cmgfx_texture *rt = cmgfx_render_target_create(SCREEN_W, SCREEN_H, &e2);
                if (rt) {
                    cmgfx_set_render_target(rt);
                    cmgfx_clear(CMGFX_CLEAR_TARGET, xna(0, 255, 0, 255), 1.0f, 0);
                    cmgfx_sprite_begin(NULL);
                    cmgfx_sprite_draw(a->tex, 0, 0, 1280, 720, 0, 0, 1280, 720, 0xffffffffu, 0.0f, 0, 0, 0);
                    cmgfx_sprite_end();
                    cmp_stats pr, pc;
                    cmp_reset(&pr);
                    if (cmgfx_read_pixels(rt, 1216, 712, 64, 8, g_rb) == CMGFX_OK)
                        for (uint32_t y = 0; y < 8; y++)
                            for (uint32_t x = 0; x < 64; x++)
                                cmp_pixel(&pr, 1216 + x, 712 + y, g_rb[y * 64 + x], expected_argb(a, 1216 + x, 712 + y), tol);
                    printf("rsx2d: INFO 1280x720 render target, PPU read of its last 64x8 px: %llu of 512 within tol, max err %u\n",
                           (unsigned long long)(pr.pixels - pr.over_tol), pr.max_err);
                    cmgfx_set_render_target(NULL);
                    cmgfx_clear(CMGFX_CLEAR_TARGET, xna(255, 0, 255, 255), 1.0f, 0);
                    set_sampler(0, CMGFX_FILTER_POINT, CMGFX_ADDRESS_CLAMP);
                    cmgfx_sprite_begin(NULL);
                    cmgfx_sprite_draw(rt, -8, -1, 1280, 720, 0, 0, 1280, 720, 0xffffffffu, 0.0f, 0, 0, 0);
                    cmgfx_sprite_end();
                    cmp_reset(&pc);
                    if (cmgfx_read_pixels(NULL, 1208, 711, 64, 8, g_rb) == CMGFX_OK)
                        for (uint32_t y = 0; y < 8; y++)
                            for (uint32_t x = 0; x < 64; x++)
                                cmp_pixel(&pc, 1216 + x, 712 + y, g_rb[y * 64 + x], expected_argb(a, 1216 + x, 712 + y), tol);
                    report_cmp(pass == 0 ? "probe (Point): mapback0 drawn into a 1280x720 render target, its last 64x8 px sampled on the GPU"
                                         : "probe (Linear): mapback0 drawn into a 1280x720 render target, its last 64x8 px sampled on the GPU", &pc, tol);
                    set_sampler(0, filter, CMGFX_ADDRESS_CLAMP);
                    cmgfx_texture_destroy(rt);
                }
                cmgfx_present();
            }
        }
    }
}

/* ---- scene ------------------------------------------------------------------------- */

typedef struct placed {
    int asset;
    int mode;                /* 0 opaque, 1 AlphaBlend, 2 NonPremultiplied */
    float x, y;
    uint32_t sx, sy, sw, sh; /* source rectangle */
} placed;

/* untransformed sprites, drawn in this order (their screen area is compared) */
static const placed layout[] = {
    { A_MAPBACK,   0, 0, 0,       0, 0, 1280, 720 },
    { A_BABY,      1, 0, 208,     0, 0, 512, 512 },
    { A_BARTENDER, 2, 520, 208,   0, 0, 500, 512 },
    { A_ICONS,     1, 1024, 464,  0, 0, 256, 256 },
    { A_HAT,       1, 640, 0,     0, 0, 380, 200 },
    { A_ARIAL,     1, 500, 40,    0, 0, 128, 116 },
    { A_SKALOGO,   1, 60, 0,      0, 0, 400, 200 },
};
#define N_LAYOUT (sizeof(layout) / sizeof(layout[0]))
/* animated sprites stay inside x >= 1020, y < 464, which the comparison skips */
#define SKIP_X0 1020
#define SKIP_Y1 464

static void set_blend_mode(int m)
{
    if (m == 0) cmgfx_set_blend_opaque();
    else if (m == 1) cmgfx_set_blend_alpha();
    else cmgfx_set_blend_nonpremultiplied();
}

static void draw_scene(uint32_t frame)
{
    cmgfx_set_render_target(NULL);
    cmgfx_clear(CMGFX_CLEAR_TARGET, xna(0, 0, 0, 255), 1.0f, 0);
    /* the game's SpriteBatch default sampler: LinearClamp */
    set_sampler(0, CMGFX_FILTER_LINEAR, CMGFX_ADDRESS_CLAMP);
    for (uint32_t i = 0; i < N_LAYOUT; i++) {
        const placed *p = &layout[i];
        set_blend_mode(p->mode);
        cmgfx_sprite_begin(NULL);
        cmgfx_sprite_draw(assets[p->asset].tex, p->x, p->y, (float)p->sw, (float)p->sh,
                          (float)p->sx, (float)p->sy, (float)p->sw, (float)p->sh, 0xffffffffu, 0.0f, 0, 0, 0);
        cmgfx_sprite_end();
    }
    float t = frame * (1.0f / 60.0f);
    /* additive glow, rotating, tinted */
    cmgfx_set_blend_additive();
    cmgfx_sprite_begin(NULL);
    cmgfx_sprite_draw(assets[A_GLOW].tex, 1160, 100, 153.6f, 153.6f, 0, 0, 512, 512,
                      xna(255, 200, 120, 255), t * 1.3f, 256, 256, 0);
    cmgfx_sprite_end();
    /* rotating, flipping character piece (NonPremultiplied, as SpriteTools.BeginAlpha) */
    cmgfx_set_blend_nonpremultiplied();
    cmgfx_sprite_begin(NULL);
    cmgfx_sprite_draw(assets[A_BARTENDER].tex, 1160, 340, 64, 64, 0, 0, 256, 256, 0xffffffffu,
                      -t * 2.0f, 128, 128, (frame / 60) & 1 ? CMGFX_SPRITE_FLIP_H : 0);
    cmgfx_sprite_draw(assets[A_BABY].tex, 1100 + 20.0f * sinf(t * 3.0f), 250, 64, 64, 0, 0, 512, 512,
                      xna(255, 255, 255, 200), 0.3f * sinf(t * 2.0f), 256, 256, 0);
    cmgfx_sprite_end();
}

static float chan(uint32_t c, int i) { return (float)((c >> (24 - 8 * i)) & 0xff); }

/* CPU composite of the untransformed layout, from the converter decodes */
static void composite_expected(uint32_t *out)
{
    for (uint32_t i = 0; i < SCREEN_W * SCREEN_H; i++)
        out[i] = argb(255, 0, 0, 0);
    for (uint32_t k = 0; k < N_LAYOUT; k++) {
        const placed *p = &layout[k];
        const asset *a = &assets[p->asset];
        for (uint32_t y = 0; y < p->sh; y++) {
            int32_t dy = (int32_t)p->y + (int32_t)y;
            if (dy < 0 || dy >= SCREEN_H) continue;
            for (uint32_t x = 0; x < p->sw; x++) {
                int32_t dx = (int32_t)p->x + (int32_t)x;
                if (dx < 0 || dx >= SCREEN_W) continue;
                uint32_t s = expected_argb(a, p->sx + x, p->sy + y), d = out[dy * SCREEN_W + dx];
                float sa = chan(s, 0) / 255.0f, o[4];
                for (int c = 0; c < 4; c++) {
                    float sv = chan(s, c), dv = chan(d, c);
                    if (p->mode == 0) o[c] = sv;
                    else if (p->mode == 1) o[c] = sv + dv * (1.0f - sa);
                    else o[c] = sv * sa + dv * (1.0f - sa);
                }
                uint8_t b[4];
                for (int c = 0; c < 4; c++)
                    b[c] = o[c] <= 0 ? 0 : o[c] >= 255 ? 255 : (uint8_t)(o[c] + 0.5f);
                out[dy * SCREEN_W + dx] = argb(b[0], b[1], b[2], b[3]);
            }
        }
    }
}

void run_scene(uint32_t frames)
{
    if (!assets_ok)
        return;
    const uint32_t check_frame = 30;
    printf("rsx2d: scene: running %u frames\n", frames);
    uint64_t t0 = now_us(), tcheck = 0;
    for (uint32_t f = 0; f < frames; f++) {
        draw_scene(f);
        if (f == check_frame) {
            cmgfx_read_pixels(NULL, 0, 0, SCREEN_W, SCREEN_H, g_rb);
            char p2[300];
            snprintf(p2, sizeof(p2), "%sscene_frame30.bmp", g_outdir);
            write_bmp(p2, g_rb, SCREEN_W, SCREEN_H);
            snprintf(p2, sizeof(p2), "%sscene_frame30.argb", g_outdir);
            write_raw(p2, g_rb, SCREEN_W * SCREEN_H * 4);
            uint32_t *want = (uint32_t *)memalign(128, SCREEN_W * SCREEN_H * 4);
            composite_expected(want);
            cmp_stats s;
            cmp_reset(&s);
            for (uint32_t y = 0; y < SCREEN_H; y++)
                for (uint32_t x = 0; x < SCREEN_W; x++)
                    if (!(x >= SKIP_X0 && y < SKIP_Y1) && !surface_tail(x, y))
                        cmp_pixel(&s, x, y, g_rb[y * SCREEN_W + x], want[y * SCREEN_W + x], DXT_TOL + 1);
            {
                uint32_t stale = 0;
                for (uint32_t x = SCREEN_W - 8; x < SCREEN_W; x++) {
                    cmp_stats t;
                    cmp_reset(&t);
                    cmp_pixel(&t, x, SCREEN_H - 1, g_rb[(SCREEN_H - 1) * SCREEN_W + x], want[(SCREEN_H - 1) * SCREEN_W + x], DXT_TOL + 1);
                    stale += (uint32_t)t.over_tol;
                }
                printf("rsx2d: INFO scene: last 8 px of the surface (left out above): %u of 8 stale in the PPU readback\n", stale);
            }
            report_cmp("scene frame 30, untransformed area vs CPU composite of converter decodes", &s, DXT_TOL + 1);
            free(want);
            printf("rsx2d: scene: frame %u read back to %sscene_frame30.bmp\n", f, g_outdir);
            tcheck = now_us();
        }
        cmgfx_present();
        if (f == check_frame + 1) {
            printf("rsx2d: scene: SCREENSHOT-WINDOW-OPEN\n");
            char p3[300];
            snprintf(p3, sizeof(p3), "%sscene_running.flag", g_outdir);
            write_raw(p3, "1", 1);   /* tells the screenshot runner */
        }
    }
    uint64_t t1 = now_us();
    double secs = (double)(t1 - tcheck) / 1e6;
    printf("rsx2d: scene: %u frames in %.2f s (%.1f FPS after the check frame)\n", frames,
           (double)(t1 - t0) / 1e6, (frames - check_frame - 1) / (secs > 0 ? secs : 1));
}

/* ---- throughput -------------------------------------------------------------------- */

static uint32_t rng_state = 12345;
static uint32_t rnd(void) { rng_state = rng_state * 1664525u + 1013904223u; return rng_state >> 8; }

void run_throughput(void)
{
    if (!assets_ok)
        return;
    static const uint32_t counts[] = { 1000, 2000, 4000, 8000, 16000, 32000 };
    const uint32_t frames = 90;
    for (int variant = 0; variant < 2; variant++) {
        uint32_t best60 = 0;
        for (uint32_t ci = 0; ci < sizeof(counts) / sizeof(counts[0]); ci++) {
            uint32_t n = counts[ci];
            uint64_t submit = 0, t0 = 0;
            for (uint32_t f = 0; f < frames + 10; f++) {
                if (f == 10)
                    t0 = now_us();     /* 10 frames to settle */
                cmgfx_set_render_target(NULL);
                cmgfx_clear(CMGFX_CLEAR_TARGET, xna(20, 20, 30, 255), 1.0f, 0);
                set_sampler(0, CMGFX_FILTER_LINEAR, CMGFX_ADDRESS_CLAMP);
                cmgfx_set_blend_alpha();
                uint64_t s0 = now_us();
                cmgfx_sprite_begin(NULL);
                for (uint32_t i = 0; i < n; i++) {
                    cmgfx_texture *t = (variant && (i & 1)) ? assets[A_ICONS].tex : assets[A_BABY].tex;
                    cmgfx_sprite_draw(t, (float)(rnd() % SCREEN_W), (float)(rnd() % SCREEN_H), 32, 32,
                                      (float)(rnd() % 224), (float)(rnd() % 224), 32, 32, 0xffffffffu,
                                      (float)(rnd() % 628) * 0.01f, 16, 16, 0);
                }
                cmgfx_sprite_end();
                if (f >= 10)
                    submit += now_us() - s0;
                cmgfx_present();
            }
            double secs = (double)(now_us() - t0) / 1e6;
            double fps = frames / secs;
            printf("rsx2d: throughput %s: %u sprites/frame: %.1f FPS, PPU submit %.2f ms/frame\n",
                   variant ? "(texture switch every sprite)" : "(one texture)", n, fps,
                   (double)submit / frames / 1000.0);
            if (fps >= 59.0)
                best60 = n;
            if (fps < 15.0)
                break;
        }
        printf("rsx2d: throughput %s: highest tested count at >= 59 FPS: %u sprites/frame\n",
               variant ? "(texture switch every sprite)" : "(one texture)", best60);
    }
}
