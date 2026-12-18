/*
 * cmgfx_pc.c - PC implementation of cmgfx.h (xna/native/rsx/cmgfx.h) on Win32 + OpenGL 2.x
 * (opengl32.lib, compatibility context; newer entry points through wglGetProcAddress).
 *
 * Same API and semantics as the RSX backend, so the game can run on the PC through cil2c
 * before it runs on the PS3:
 *   - the same .rsxt files are loaded. DXT1/3/5, A8R8G8B8 (swizzled or linear), the 16-bit
 *     formats and B8 are decoded on the CPU to RGBA8 with the converter's rounding
 *     (content/texture.py), and the GCM remap word is applied;
 *   - the back buffer is an offscreen framebuffer object. Every render target keeps row 0
 *     at the top of the image, like RSX surfaces, and cmgfx_present() scales the back buffer
 *     into the window (letterboxed) and swaps;
 *   - external fragment programs are GLSL 1.20 fragment shaders instead of RSX .fpo images:
 *     varyings v_tex (vec2) and v_color (vec4); sampler units from "//!unit <name> <n>"
 *     lines (a sampler named tex0 defaults to unit 0); float uniforms set by name.
 * Single-threaded, like the RSX backend. Only the calling thread may use it.
 */
#define WIN32_LEAN_AND_MEAN
#ifndef _CRT_SECURE_NO_WARNINGS
#define _CRT_SECURE_NO_WARNINGS
#endif
#include <windows.h>
#include <GL/gl.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <math.h>
#include <stdarg.h>

#include "cmgfx.h"

/* ---- GL 1.2+ definitions missing from the Windows SDK's gl.h -------------------------- */
typedef char GLchar;
#define GL_CLAMP_TO_EDGE              0x812F
#define GL_MIRRORED_REPEAT            0x8370
#define GL_TEXTURE_BASE_LEVEL         0x813C
#define GL_TEXTURE_MAX_LEVEL          0x813D
#define GL_TEXTURE_LOD_BIAS           0x8501
#define GL_TEXTURE_MAX_ANISOTROPY_EXT 0x84FE
#define GL_MAX_TEXTURE_MAX_ANISOTROPY 0x84FF
#define GL_TEXTURE0                   0x84C0
#define GL_CONSTANT_COLOR             0x8001
#define GL_ONE_MINUS_CONSTANT_COLOR   0x8002
#define GL_FUNC_ADD                   0x8006
#define GL_MIN                        0x8007
#define GL_MAX                        0x8008
#define GL_FUNC_SUBTRACT              0x800A
#define GL_FUNC_REVERSE_SUBTRACT      0x800B
#define GL_FRAGMENT_SHADER            0x8B30
#define GL_VERTEX_SHADER              0x8B31
#define GL_COMPILE_STATUS             0x8B81
#define GL_LINK_STATUS                0x8B82
#define GL_FRAMEBUFFER                0x8D40
#define GL_COLOR_ATTACHMENT0          0x8CE0
#define GL_FRAMEBUFFER_COMPLETE       0x8CD5

#define GLFUNCS(X) \
    X(void, glActiveTexture, (GLenum)) \
    X(void, glBlendFuncSeparate, (GLenum, GLenum, GLenum, GLenum)) \
    X(void, glBlendEquationSeparate, (GLenum, GLenum)) \
    X(void, glBlendColor, (GLfloat, GLfloat, GLfloat, GLfloat)) \
    X(void, glGenFramebuffers, (GLsizei, GLuint *)) \
    X(void, glDeleteFramebuffers, (GLsizei, const GLuint *)) \
    X(void, glBindFramebuffer, (GLenum, GLuint)) \
    X(void, glFramebufferTexture2D, (GLenum, GLenum, GLenum, GLuint, GLint)) \
    X(GLenum, glCheckFramebufferStatus, (GLenum)) \
    X(GLuint, glCreateShader, (GLenum)) \
    X(void, glShaderSource, (GLuint, GLsizei, const GLchar *const *, const GLint *)) \
    X(void, glCompileShader, (GLuint)) \
    X(void, glGetShaderiv, (GLuint, GLenum, GLint *)) \
    X(void, glGetShaderInfoLog, (GLuint, GLsizei, GLsizei *, GLchar *)) \
    X(void, glDeleteShader, (GLuint)) \
    X(GLuint, glCreateProgram, (void)) \
    X(void, glAttachShader, (GLuint, GLuint)) \
    X(void, glBindAttribLocation, (GLuint, GLuint, const GLchar *)) \
    X(void, glLinkProgram, (GLuint)) \
    X(void, glGetProgramiv, (GLuint, GLenum, GLint *)) \
    X(void, glGetProgramInfoLog, (GLuint, GLsizei, GLsizei *, GLchar *)) \
    X(void, glDeleteProgram, (GLuint)) \
    X(void, glUseProgram, (GLuint)) \
    X(GLint, glGetUniformLocation, (GLuint, const GLchar *)) \
    X(void, glUniform1i, (GLint, GLint)) \
    X(void, glUniform4fv, (GLint, GLsizei, const GLfloat *)) \
    X(void, glUniform1fv, (GLint, GLsizei, const GLfloat *)) \
    X(void, glVertexAttribPointer, (GLuint, GLint, GLenum, GLboolean, GLsizei, const void *)) \
    X(void, glEnableVertexAttribArray, (GLuint))

#define DECL(ret, name, args) typedef ret (APIENTRY *PFN_##name) args; static PFN_##name p_##name;
GLFUNCS(DECL)
#undef DECL
typedef BOOL (WINAPI *PFN_wglSwapIntervalEXT)(int);

static void (*log_fn)(const char *text);
void cmgfx_set_log(void (*fn)(const char *text)) { log_fn = fn; }
static void pc_log(const char *fmt, ...)
{
    char buf[512];
    va_list ap;
    memcpy(buf, "cmgfx-pc: ", 10);
    va_start(ap, fmt);
    vsnprintf(buf + 10, sizeof(buf) - 10, fmt, ap);
    va_end(ap);
    if (log_fn)
        log_fn(buf);
    else
        fputs(buf, stdout);
}
#define LOG(...) pc_log(__VA_ARGS__)

#define TEX_MAGIC  0x434d5450u
#define PROG_MAGIC 0x434d5050u
#define MAX_PARAMS 32
#define MAX_QUADS  16384
#define ATTR_POS   0
#define ATTR_TEX   1
#define ATTR_COLOR 2

struct cmgfx_texture {
    uint32_t magic;
    uint32_t width, height, levels, gcm_format, bytes;
    GLuint id, fbo;
    int is_rt;
    int in_main;             /* bookkeeping only: where the RSX backend would have put it */
};

typedef struct pc_param { char name[48]; GLint loc; int scalar; float v[4]; } pc_param;

struct cmgfx_program {
    uint32_t magic;
    GLuint prog;
    GLint row[4];
    uint32_t nparams;
    pc_param params[MAX_PARAMS];
    int nsamplers;
    char sampler_name[CMGFX_MAX_TEXTURE_UNITS][48];
    int sampler_unit[CMGFX_MAX_TEXTURE_UNITS];
    uint32_t sampler_mask;
    int dirty;
};

typedef struct { int32_t filter, au, av, aw, aniso, maxmip; float bias; } pc_sampler;
typedef struct { int32_t cs, cd, cf, as, ad, af; uint32_t factor, channels; } pc_blend;
typedef struct { float x, y, u, v; uint32_t rgba; } pc_vertex;

static struct {
    int initialized, quit;
    cmgfx_config cfg;
    HWND hwnd;
    HDC hdc;
    HGLRC glrc;
    uint32_t win_w, win_h, bb_w, bb_h;
    cmgfx_texture *bb;              /* offscreen back buffer */
    cmgfx_texture *target;          /* NULL = back buffer */
    uint32_t target_w, target_h;
    int32_t vp_x, vp_y, vp_w, vp_h;
    pc_blend blend;
    pc_sampler sampler[CMGFX_MAX_TEXTURE_UNITS];
    cmgfx_texture *textures[CMGFX_MAX_TEXTURE_UNITS];
    cmgfx_program *program;
    cmgfx_program default_prog;
    GLuint vs;
    int batch_active, window_pass;
    float xform[16];
    cmgfx_texture *run_tex;
    pc_vertex *verts;
    uint32_t nverts;
    float aniso_max;
    cmgfx_stats stats;
    uint32_t local_limit;    /* cmgfx_set_local_limit (bookkeeping on the PC) */
} G;

static void flush(void);

/* ---- window ------------------------------------------------------------------------- */

static LRESULT CALLBACK wndproc(HWND h, UINT msg, WPARAM wp, LPARAM lp)
{
    if (msg == WM_CLOSE) {
        G.quit = 1;
        return 0;
    }
    return DefWindowProcA(h, msg, wp, lp);
}

static void pump(void)
{
    MSG m;
    while (PeekMessageA(&m, NULL, 0, 0, PM_REMOVE)) {
        TranslateMessage(&m);
        DispatchMessageA(&m);
    }
}

int cmgfx_quit_requested(void) { return G.quit; }

/* ---- shaders -------------------------------------------------------------------------- */

static const char *vs_src =
    "#version 120\n"
    "attribute vec2 a_pos; attribute vec2 a_tex; attribute vec4 a_color;\n"
    "uniform vec4 row0, row1, row2, row3;\n"
    "varying vec2 v_tex; varying vec4 v_color;\n"
    "void main() {\n"
    "  vec4 p = vec4(a_pos, 0.0, 1.0);\n"
    "  gl_Position = vec4(dot(row0, p), dot(row1, p), dot(row2, p), dot(row3, p));\n"
    "  v_tex = a_tex; v_color = a_color;\n"
    "}\n";

static const char *default_fs_src =
    "#version 120\n"
    "uniform sampler2D tex0;\n"
    "varying vec2 v_tex; varying vec4 v_color;\n"
    "void main() { gl_FragColor = texture2D(tex0, v_tex) * v_color; }\n";

static GLuint compile(GLenum type, const char *src, int len)
{
    GLuint s = p_glCreateShader(type);
    GLint n = len;
    p_glShaderSource(s, 1, &src, &n);
    p_glCompileShader(s);
    GLint ok = 0;
    p_glGetShaderiv(s, GL_COMPILE_STATUS, &ok);
    if (!ok) {
        char log[2048];
        p_glGetShaderInfoLog(s, sizeof(log), NULL, log);
        LOG("shader compile failed: %s\n", log);
        p_glDeleteShader(s);
        return 0;
    }
    return s;
}

static void parse_units(cmgfx_program *p, const char *src, int len)
{
    const char *end = src + len;
    for (const char *s = src; s + 8 < end; s++) {
        if (memcmp(s, "//!unit ", 8) != 0)
            continue;
        char name[48];
        int unit;
        if (sscanf(s + 8, "%47s %d", name, &unit) == 2 && unit >= 0 && unit < CMGFX_MAX_TEXTURE_UNITS &&
            p->nsamplers < CMGFX_MAX_TEXTURE_UNITS) {
            strcpy(p->sampler_name[p->nsamplers], name);
            p->sampler_unit[p->nsamplers++] = unit;
        }
    }
}

static int program_build(cmgfx_program *p, const char *fs_src, int len)
{
    memset(p, 0, sizeof(*p));
    GLuint fs = compile(GL_FRAGMENT_SHADER, fs_src, len);
    if (!fs)
        return CMGFX_ERR_FORMAT;
    p->prog = p_glCreateProgram();
    p_glAttachShader(p->prog, G.vs);
    p_glAttachShader(p->prog, fs);
    p_glBindAttribLocation(p->prog, ATTR_POS, "a_pos");
    p_glBindAttribLocation(p->prog, ATTR_TEX, "a_tex");
    p_glBindAttribLocation(p->prog, ATTR_COLOR, "a_color");
    p_glLinkProgram(p->prog);
    p_glDeleteShader(fs);
    GLint ok = 0;
    p_glGetProgramiv(p->prog, GL_LINK_STATUS, &ok);
    if (!ok) {
        char log[2048];
        p_glGetProgramInfoLog(p->prog, sizeof(log), NULL, log);
        LOG("program link failed: %s\n", log);
        p_glDeleteProgram(p->prog);
        return CMGFX_ERR_FORMAT;
    }
    static const char *rows[4] = { "row0", "row1", "row2", "row3" };
    for (int i = 0; i < 4; i++)
        p->row[i] = p_glGetUniformLocation(p->prog, rows[i]);
    parse_units(p, fs_src, len);
    int has_tex0 = 0;
    for (int i = 0; i < p->nsamplers; i++)
        if (!strcmp(p->sampler_name[i], "tex0"))
            has_tex0 = 1;
    if (!has_tex0 && p->nsamplers < CMGFX_MAX_TEXTURE_UNITS) {
        strcpy(p->sampler_name[p->nsamplers], "tex0");
        p->sampler_unit[p->nsamplers++] = 0;
    }
    p_glUseProgram(p->prog);
    for (int i = 0; i < p->nsamplers; i++) {
        GLint loc = p_glGetUniformLocation(p->prog, p->sampler_name[i]);
        if (loc >= 0) {
            p_glUniform1i(loc, p->sampler_unit[i]);
            p->sampler_mask |= 1u << p->sampler_unit[i];
        }
    }
    p_glUseProgram(0);
    p->magic = PROG_MAGIC;
    return CMGFX_OK;
}

/* ---- texture decoding (rounding as in content/texture.py) ------------------------------ */

static uint8_t E5(uint32_t v) { return (uint8_t)((v << 3) | (v >> 2)); }
static uint8_t E6(uint32_t v) { return (uint8_t)((v << 2) | (v >> 4)); }
static uint32_t le16(const uint8_t *p) { return p[0] | (p[1] << 8); }
static uint32_t le32(const uint8_t *p) { return p[0] | (p[1] << 8) | (p[2] << 16) | ((uint32_t)p[3] << 24); }

static void dxt_palette(uint32_t c0, uint32_t c1, int dxt1, uint8_t pal[4][4])
{
    double r0 = E5(c0 >> 11), g0 = E6((c0 >> 5) & 63), b0 = E5(c0 & 31);
    double r1 = E5(c1 >> 11), g1 = E6((c1 >> 5) & 63), b1 = E5(c1 & 31);
    pal[0][0] = (uint8_t)r0; pal[0][1] = (uint8_t)g0; pal[0][2] = (uint8_t)b0; pal[0][3] = 255;
    pal[1][0] = (uint8_t)r1; pal[1][1] = (uint8_t)g1; pal[1][2] = (uint8_t)b1; pal[1][3] = 255;
    if (dxt1 && c0 <= c1) {
        pal[2][0] = (uint8_t)floor(r0 * 0.5 + r1 * 0.5);
        pal[2][1] = (uint8_t)floor(g0 * 0.5 + g1 * 0.5);
        pal[2][2] = (uint8_t)floor(b0 * 0.5 + b1 * 0.5);
        pal[2][3] = 255;
        memset(pal[3], 0, 4);
        return;
    }
    const double t13 = 1.0 / 3.0, t23 = 2.0 / 3.0;
    double a = 1 - t13, b = t13;
    pal[2][0] = (uint8_t)floor(r0 * a + r1 * b);
    pal[2][1] = (uint8_t)floor(g0 * a + g1 * b);
    pal[2][2] = (uint8_t)floor(b0 * a + b1 * b);
    pal[2][3] = 255;
    a = 1 - t23;
    b = t23;
    pal[3][0] = (uint8_t)floor(r0 * a + r1 * b);
    pal[3][1] = (uint8_t)floor(g0 * a + g1 * b);
    pal[3][2] = (uint8_t)floor(b0 * a + b1 * b);
    pal[3][3] = 255;
}

static void dxt_block(uint32_t base, const uint8_t *blk, uint8_t out[16][4])
{
    uint8_t pal[4][4];
    if (base == 0x86) {
        dxt_palette(le16(blk), le16(blk + 2), 1, pal);
        uint32_t idx = le32(blk + 4);
        for (int i = 0; i < 16; i++)
            memcpy(out[i], pal[(idx >> (2 * i)) & 3], 4);
        return;
    }
    dxt_palette(le16(blk + 8), le16(blk + 10), 0, pal);
    uint32_t idx = le32(blk + 12);
    for (int i = 0; i < 16; i++)
        memcpy(out[i], pal[(idx >> (2 * i)) & 3], 3);
    if (base == 0x88) {
        uint32_t a0 = blk[0], a1 = blk[1], codes[8];
        codes[0] = a0;
        codes[1] = a1;
        if (a0 <= a1) {
            for (int i = 1; i < 5; i++) codes[1 + i] = (uint32_t)floor(((5 - i) * a0 + i * a1) / 5.0);
            codes[6] = 0;
            codes[7] = 255;
        } else {
            for (int i = 1; i < 7; i++) codes[1 + i] = (uint32_t)floor(((7 - i) * a0 + i * a1) / 7.0);
        }
        uint64_t bits = 0;
        for (int i = 0; i < 6; i++) bits |= (uint64_t)blk[2 + i] << (8 * i);
        for (int i = 0; i < 16; i++) out[i][3] = (uint8_t)codes[(bits >> (3 * i)) & 7];
    } else {
        for (int k = 0; k < 8; k++) {
            uint32_t lo = blk[k] & 15, hi = blk[k] & 0xF0;
            out[2 * k][3] = (uint8_t)(lo | (lo << 4));
            out[2 * k + 1][3] = (uint8_t)(hi | (hi >> 4));
        }
    }
}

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

/* GCM remap word: per output channel (A, R, G, B) type 0 zero, 1 one, 2 source channel */
static void apply_remap(uint8_t *rgba, uint32_t n, uint32_t remap)
{
    if (remap == 0xAAE4)
        return;
    static const int off[4] = { 3, 0, 1, 2 };   /* A R G B -> byte offset in RGBA */
    for (uint32_t i = 0; i < n; i++) {
        uint8_t *p = rgba + i * 4, in[4], o[4];
        memcpy(in, p, 4);
        for (int c = 0; c < 4; c++) {
            uint32_t type = (remap >> (8 + 2 * c)) & 3, src = (remap >> (2 * c)) & 3;
            o[off[c]] = type == 0 ? 0 : type == 1 ? 255 : in[off[src]];
        }
        memcpy(p, o, 4);
    }
}

static void decode_level(uint32_t fmt, uint32_t w, uint32_t h, uint32_t pitch, int swz,
                         const uint8_t *src, uint8_t *rgba)
{
    uint32_t base = fmt & ~0x60u;
    if (base >= 0x86 && base <= 0x88) {
        uint32_t bs = base == 0x86 ? 8 : 16, bw = (w + 3) / 4, bh = (h + 3) / 4;
        uint8_t px[16][4];
        for (uint32_t by = 0; by < bh; by++)
            for (uint32_t bx = 0; bx < bw; bx++) {
                dxt_block(base, src + by * pitch + bx * bs, px);
                for (int i = 0; i < 16; i++) {
                    uint32_t x = bx * 4 + (i & 3), y = by * 4 + (i >> 2);
                    if (x < w && y < h)
                        memcpy(rgba + (y * w + x) * 4, px[i], 4);
                }
            }
        return;
    }
    uint32_t bpp = base == 0x85 ? 4 : base == 0x81 ? 1 : 2;
    for (uint32_t y = 0; y < h; y++)
        for (uint32_t x = 0; x < w; x++) {
            const uint8_t *s = swz ? src + swizzle_index(x, y, w, h) * bpp : src + y * pitch + x * bpp;
            uint8_t *d = rgba + (y * w + x) * 4;
            uint32_t v;
            switch (base) {
            case 0x85: d[0] = s[1]; d[1] = s[2]; d[2] = s[3]; d[3] = s[0]; break;   /* bytes A R G B */
            case 0x81: d[0] = d[1] = d[2] = d[3] = s[0]; break;
            case 0x84: v = (s[0] << 8) | s[1]; d[0] = E5(v >> 11); d[1] = E6((v >> 5) & 63); d[2] = E5(v & 31); d[3] = 255; break;
            case 0x82: v = (s[0] << 8) | s[1]; d[0] = E5((v >> 10) & 31); d[1] = E5((v >> 5) & 31); d[2] = E5(v & 31); d[3] = (v & 0x8000) ? 255 : 0; break;
            case 0x83: v = (s[0] << 8) | s[1]; d[0] = (uint8_t)(((v >> 8) & 15) * 17); d[1] = (uint8_t)(((v >> 4) & 15) * 17); d[2] = (uint8_t)((v & 15) * 17); d[3] = (uint8_t)(((v >> 12) & 15) * 17); break;
            default: memset(d, 0, 4);
            }
        }
}

/* ---- textures ----------------------------------------------------------------------- */

static int tex_valid(const cmgfx_texture *t) { return t && t->magic == TEX_MAGIC; }

static cmgfx_texture *tex_new(uint32_t w, uint32_t h, uint32_t levels, uint32_t fmt)
{
    cmgfx_texture *t = (cmgfx_texture *)calloc(1, sizeof(*t));
    if (!t)
        return NULL;
    t->magic = TEX_MAGIC;
    t->width = w;
    t->height = h;
    t->levels = levels;
    t->gcm_format = fmt;
    glGenTextures(1, &t->id);
    p_glActiveTexture(GL_TEXTURE0);
    glBindTexture(GL_TEXTURE_2D, t->id);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_BASE_LEVEL, 0);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAX_LEVEL, (GLint)levels - 1);
    G.stats.textures_alive++;
    return t;
}

cmgfx_texture *cmgfx_texture_create_raw(uint32_t width, uint32_t height, uint32_t levels,
                                        uint32_t gcm_format, uint32_t pitch, uint32_t remap,
                                        const void *data, uint32_t size, int *err)
{
    if (err) *err = CMGFX_OK;
    uint32_t base = gcm_format & ~0x60u;
    int swz = !(gcm_format & 0x20);
    int dxt = base >= 0x86 && base <= 0x88;
    uint32_t bpp = base == 0x85 ? 4 : base == 0x81 ? 1 : 2;
    if (!G.initialized) {
        if (err) *err = CMGFX_ERR_STATE;
        return NULL;
    }
    if (!data || !width || !height || width > 4096 || height > 4096 || !levels || levels > 13 ||
        base < 0x81 || base > 0x88 || (swz && (dxt || pitch)) || (!swz && !pitch)) {
        if (err) *err = CMGFX_ERR_FORMAT;
        return NULL;
    }
    uint32_t need = 0;
    for (uint32_t i = 0; i < levels; i++) {
        uint32_t lw = width >> i ? width >> i : 1, lh = height >> i ? height >> i : 1;
        need += swz ? lw * lh * bpp : pitch * (dxt ? (lh + 3) / 4 : lh);
    }
    if (size < need) {
        if (err) *err = CMGFX_ERR_FORMAT;
        return NULL;
    }
    if (G.batch_active)
        flush();
    cmgfx_texture *t = tex_new(width, height, levels, gcm_format);
    uint8_t *rgba = (uint8_t *)malloc((size_t)width * height * 4);
    const uint8_t *src = (const uint8_t *)data;
    glPixelStorei(GL_UNPACK_ALIGNMENT, 1);
    for (uint32_t i = 0; i < levels; i++) {
        uint32_t lw = width >> i ? width >> i : 1, lh = height >> i ? height >> i : 1;
        decode_level(gcm_format, lw, lh, pitch, swz, src, rgba);
        apply_remap(rgba, lw * lh, remap);
        glTexImage2D(GL_TEXTURE_2D, (GLint)i, GL_RGBA8, (GLsizei)lw, (GLsizei)lh, 0, GL_RGBA, GL_UNSIGNED_BYTE, rgba);
        src += swz ? lw * lh * bpp : pitch * (dxt ? (lh + 3) / 4 : lh);
    }
    free(rgba);
    t->bytes = need;
    /* OpenGL decides where the texture lives; the RSX backend's placement is mirrored as
       bookkeeping so a capped run (cmgfx_set_local_limit) logs the same decisions */
    if (G.local_limit && G.stats.local_bytes_in_use + need > G.local_limit) {
        t->in_main = 1;
        G.stats.main_bytes_in_use += need;
        G.stats.textures_in_main++;
        G.stats.local_fallbacks++;
    } else {
        G.stats.local_bytes_in_use += need;
    }
    return t;
}

void cmgfx_set_local_limit(uint32_t bytes)
{
    G.local_limit = bytes;
    LOG("memory: local memory for textures and render targets capped at %u KB (bookkeeping only on the PC)\n",
        bytes / 1024);
}

int cmgfx_texture_in_main_memory(const cmgfx_texture *t) { return tex_valid(t) && t->in_main; }

static uint32_t rd16be(const uint8_t *p) { return ((uint32_t)p[0] << 8) | p[1]; }
static uint32_t rd32be(const uint8_t *p) { return ((uint32_t)p[0] << 24) | ((uint32_t)p[1] << 16) | ((uint32_t)p[2] << 8) | p[3]; }

cmgfx_texture *cmgfx_texture_create_rsxt(const void *data, uint32_t size, int *err)
{
    const uint8_t *p = (const uint8_t *)data;
    if (err) *err = CMGFX_OK;
    if (!p || size < 32 || memcmp(p, "RSXT", 4) != 0 || rd16be(p + 4) != 1) {
        if (err) *err = CMGFX_ERR_FORMAT;
        return NULL;
    }
    uint32_t hdr = rd16be(p + 6), fmt = p[8], levels = p[9], dim = p[10], flags = p[11];
    uint32_t w = rd16be(p + 12), h = rd16be(p + 14), pitch = rd32be(p + 16), remap = rd32be(p + 20);
    uint32_t data_size = rd32be(p + 24);
    if (hdr < 32 || dim != 2 || hdr + data_size > size || ((flags & 1) != 0) != ((fmt & 0x20) == 0)) {
        if (err) *err = CMGFX_ERR_FORMAT;
        return NULL;
    }
    return cmgfx_texture_create_raw(w, h, levels, fmt, pitch, remap, p + hdr, data_size, err);
}

static void apply_target(void);

static cmgfx_texture *rt_new(uint32_t w, uint32_t h, int *err)
{
    if (!w || !h || w > 4096 || h > 4096) {
        if (err) *err = CMGFX_ERR_ARG;
        return NULL;
    }
    cmgfx_texture *t = tex_new(w, h, 1, 0xA5);
    uint8_t *zero = (uint8_t *)calloc((size_t)w * h, 4);
    glTexImage2D(GL_TEXTURE_2D, 0, GL_RGBA8, (GLsizei)w, (GLsizei)h, 0, GL_RGBA, GL_UNSIGNED_BYTE, zero);
    free(zero);
    p_glGenFramebuffers(1, &t->fbo);
    p_glBindFramebuffer(GL_FRAMEBUFFER, t->fbo);
    p_glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, t->id, 0);
    GLenum st = p_glCheckFramebufferStatus(GL_FRAMEBUFFER);
    if (st != GL_FRAMEBUFFER_COMPLETE) {
        LOG("framebuffer %ux%u incomplete (0x%x)\n", w, h, st);
        if (err) *err = CMGFX_ERR_SYSTEM;
    }
    t->is_rt = 1;
    t->bytes = w * h * 4;
    G.stats.local_bytes_in_use += t->bytes;
    return t;
}

cmgfx_texture *cmgfx_render_target_create(uint32_t w, uint32_t h, int *err)
{
    if (err) *err = CMGFX_OK;
    if (!G.initialized) {
        if (err) *err = CMGFX_ERR_STATE;
        return NULL;
    }
    if (G.batch_active)
        flush();
    cmgfx_texture *t = rt_new(w, h, err);
    apply_target();
    return t;
}

void cmgfx_texture_destroy(cmgfx_texture *t)
{
    if (!tex_valid(t) || t == G.bb)
        return;
    if (G.batch_active)
        flush();
    if (t == G.run_tex)
        G.run_tex = NULL;
    if (t == G.target) {
        G.batch_active = 0;
        cmgfx_set_render_target(NULL);
    }
    for (int i = 0; i < CMGFX_MAX_TEXTURE_UNITS; i++)
        if (G.textures[i] == t)
            G.textures[i] = NULL;
    if (t->fbo)
        p_glDeleteFramebuffers(1, &t->fbo);
    glDeleteTextures(1, &t->id);
    G.stats.textures_alive--;
    if (t->in_main) {
        G.stats.main_bytes_in_use -= t->bytes;
        G.stats.textures_in_main--;
    } else {
        G.stats.local_bytes_in_use -= t->bytes;
    }
    t->magic = 0;
    free(t);
}

uint32_t cmgfx_texture_width(const cmgfx_texture *t)  { return tex_valid(t) ? t->width : 0; }
uint32_t cmgfx_texture_height(const cmgfx_texture *t) { return tex_valid(t) ? t->height : 0; }
uint32_t cmgfx_texture_levels(const cmgfx_texture *t) { return tex_valid(t) ? t->levels : 0; }
uint32_t cmgfx_texture_gcm_format(const cmgfx_texture *t) { return tex_valid(t) ? t->gcm_format : 0; }
int cmgfx_texture_is_render_target(const cmgfx_texture *t) { return tex_valid(t) && t->is_rt; }

static GLint gl_wrap(int32_t a)
{
    return a == CMGFX_ADDRESS_WRAP ? GL_REPEAT : a == CMGFX_ADDRESS_MIRROR ? GL_MIRRORED_REPEAT : GL_CLAMP_TO_EDGE;
}

static void bind_texture(uint32_t unit, cmgfx_texture *t)
{
    const pc_sampler *s = &G.sampler[unit];
    GLint mn_mip, mn, mg;
    switch (s->filter) {
    case CMGFX_FILTER_POINT:                           mn_mip = GL_NEAREST_MIPMAP_NEAREST; mn = GL_NEAREST; mg = GL_NEAREST; break;
    case CMGFX_FILTER_LINEAR_MIP_POINT:                mn_mip = GL_LINEAR_MIPMAP_NEAREST;  mn = GL_LINEAR;  mg = GL_LINEAR;  break;
    case CMGFX_FILTER_POINT_MIP_LINEAR:                mn_mip = GL_NEAREST_MIPMAP_LINEAR;  mn = GL_NEAREST; mg = GL_NEAREST; break;
    case CMGFX_FILTER_MIN_LINEAR_MAG_POINT_MIP_LINEAR: mn_mip = GL_LINEAR_MIPMAP_LINEAR;   mn = GL_LINEAR;  mg = GL_NEAREST; break;
    case CMGFX_FILTER_MIN_LINEAR_MAG_POINT_MIP_POINT:  mn_mip = GL_LINEAR_MIPMAP_NEAREST;  mn = GL_LINEAR;  mg = GL_NEAREST; break;
    case CMGFX_FILTER_MIN_POINT_MAG_LINEAR_MIP_LINEAR: mn_mip = GL_NEAREST_MIPMAP_LINEAR;  mn = GL_NEAREST; mg = GL_LINEAR;  break;
    case CMGFX_FILTER_MIN_POINT_MAG_LINEAR_MIP_POINT:  mn_mip = GL_NEAREST_MIPMAP_NEAREST; mn = GL_NEAREST; mg = GL_LINEAR;  break;
    default:                                           mn_mip = GL_LINEAR_MIPMAP_LINEAR;   mn = GL_LINEAR;  mg = GL_LINEAR;  break;
    }
    p_glActiveTexture(GL_TEXTURE0 + unit);
    glBindTexture(GL_TEXTURE_2D, t->id);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, t->levels > 1 ? mn_mip : mn);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, mg);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, gl_wrap(s->au));
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, gl_wrap(s->av));
    glTexParameterf(GL_TEXTURE_2D, GL_TEXTURE_LOD_BIAS, s->bias);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_BASE_LEVEL,
                    s->maxmip > 0 ? (s->maxmip < (int32_t)t->levels ? s->maxmip : (int32_t)t->levels - 1) : 0);
    if (G.aniso_max > 1.0f) {
        float a = s->filter == CMGFX_FILTER_ANISOTROPIC ? (float)(s->aniso > 1 ? s->aniso : 1) : 1.0f;
        glTexParameterf(GL_TEXTURE_2D, GL_TEXTURE_MAX_ANISOTROPY_EXT, a < G.aniso_max ? a : G.aniso_max);
    }
}

/* ---- device ----------------------------------------------------------------------- */

void cmgfx_config_defaults(cmgfx_config *c)
{
    memset(c, 0, sizeof(*c));
    c->vsync = 1;
    c->command_buffer_size = 1u << 20;
    c->io_size = 32u << 20;
    c->vertex_ring_size = 4u << 20;
    c->program_ring_size = 256u << 10;
    c->present_filter = CMGFX_FILTER_LINEAR;
}

static void apply_target(void)
{
    cmgfx_texture *t = G.target ? G.target : G.bb;
    p_glBindFramebuffer(GL_FRAMEBUFFER, t->fbo);
    G.target_w = t->width;
    G.target_h = t->height;
}

int cmgfx_init(const cmgfx_config *cfg)
{
    if (G.initialized)
        return CMGFX_ERR_STATE;
    memset(&G, 0, sizeof(G));
    if (cfg)
        G.cfg = *cfg;
    else
        cmgfx_config_defaults(&G.cfg);
    G.bb_w = G.cfg.backbuffer_width ? G.cfg.backbuffer_width : 1280;
    G.bb_h = G.cfg.backbuffer_height ? G.cfg.backbuffer_height : 720;
    G.win_w = G.bb_w;
    G.win_h = G.bb_h;

    WNDCLASSA wc;
    memset(&wc, 0, sizeof(wc));
    wc.style = CS_OWNDC;
    wc.lpfnWndProc = wndproc;
    wc.hInstance = GetModuleHandleA(NULL);
    wc.hCursor = LoadCursor(NULL, IDC_ARROW);
    wc.lpszClassName = "cmgfx_pc";
    RegisterClassA(&wc);
    DWORD style = WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX;
    RECT r = { 0, 0, (LONG)G.win_w, (LONG)G.win_h };
    AdjustWindowRect(&r, style, FALSE);
    G.hwnd = CreateWindowA("cmgfx_pc", "Charlie Murder - cmgfx PC", style, 40, 40,
                           r.right - r.left, r.bottom - r.top, NULL, NULL, wc.hInstance, NULL);
    if (!G.hwnd)
        return CMGFX_ERR_SYSTEM;
    G.hdc = GetDC(G.hwnd);
    PIXELFORMATDESCRIPTOR pfd;
    memset(&pfd, 0, sizeof(pfd));
    pfd.nSize = sizeof(pfd);
    pfd.nVersion = 1;
    pfd.dwFlags = PFD_DRAW_TO_WINDOW | PFD_SUPPORT_OPENGL | PFD_DOUBLEBUFFER;
    pfd.iPixelType = PFD_TYPE_RGBA;
    pfd.cColorBits = 32;
    pfd.cAlphaBits = 8;
    int pf = ChoosePixelFormat(G.hdc, &pfd);
    if (!pf || !SetPixelFormat(G.hdc, pf, &pfd))
        return CMGFX_ERR_SYSTEM;
    G.glrc = wglCreateContext(G.hdc);
    if (!G.glrc || !wglMakeCurrent(G.hdc, G.glrc))
        return CMGFX_ERR_SYSTEM;
#define LOAD(ret, name, args) \
    p_##name = (PFN_##name)(void *)wglGetProcAddress(#name); \
    if (!p_##name) { LOG("missing GL function %s\n", #name); return CMGFX_ERR_SYSTEM; }
    GLFUNCS(LOAD)
#undef LOAD
    PFN_wglSwapIntervalEXT swap_interval = (PFN_wglSwapIntervalEXT)(void *)wglGetProcAddress("wglSwapIntervalEXT");
    if (swap_interval)
        swap_interval(G.cfg.vsync ? 1 : 0);
    const char *ext = (const char *)glGetString(GL_EXTENSIONS);
    if (ext && strstr(ext, "GL_EXT_texture_filter_anisotropic"))
        glGetFloatv(GL_MAX_TEXTURE_MAX_ANISOTROPY, &G.aniso_max);
    LOG("OpenGL %s, %s\n", (const char *)glGetString(GL_VERSION), (const char *)glGetString(GL_RENDERER));

    G.vs = compile(GL_VERTEX_SHADER, vs_src, (int)strlen(vs_src));
    if (!G.vs || program_build(&G.default_prog, default_fs_src, (int)strlen(default_fs_src)) != CMGFX_OK)
        return CMGFX_ERR_SYSTEM;
    G.verts = (pc_vertex *)malloc(sizeof(pc_vertex) * 4 * MAX_QUADS);
    G.initialized = 1;
    int err = 0;
    G.bb = rt_new(G.bb_w, G.bb_h, &err);
    if (!G.bb || err)
        return CMGFX_ERR_SYSTEM;
    ShowWindow(G.hwnd, SW_SHOW);
    pump();
    glDisable(GL_DEPTH_TEST);
    glDisable(GL_CULL_FACE);
    glEnable(GL_SCISSOR_TEST);
    glPixelStorei(GL_PACK_ALIGNMENT, 1);
    cmgfx_set_blend_opaque();
    for (uint32_t i = 0; i < CMGFX_MAX_TEXTURE_UNITS; i++)
        cmgfx_set_sampler_state(i, CMGFX_FILTER_LINEAR, CMGFX_ADDRESS_WRAP, CMGFX_ADDRESS_WRAP,
                                CMGFX_ADDRESS_WRAP, 4, 0.0f, 0);
    G.target = NULL;
    apply_target();
    cmgfx_set_viewport(0, 0, (int32_t)G.target_w, (int32_t)G.target_h, 0.0f, 1.0f);
    LOG("init: window %ux%u, back buffer %ux%u (framebuffer object)\n", G.win_w, G.win_h, G.bb_w, G.bb_h);
    return CMGFX_OK;
}

void cmgfx_shutdown(void)
{
    if (!G.initialized)
        return;
    glFinish();
    wglMakeCurrent(NULL, NULL);
    wglDeleteContext(G.glrc);
    ReleaseDC(G.hwnd, G.hdc);
    DestroyWindow(G.hwnd);
    G.initialized = 0;
}

void cmgfx_display_size(uint32_t *w, uint32_t *h) { if (w) *w = G.win_w; if (h) *h = G.win_h; }
void cmgfx_backbuffer_size(uint32_t *w, uint32_t *h) { if (w) *w = G.bb_w; if (h) *h = G.bb_h; }
void cmgfx_get_stats(cmgfx_stats *out) { if (out) *out = G.stats; }

void cmgfx_finish(void)
{
    if (!G.initialized)
        return;
    if (G.batch_active)
        flush();
    glFinish();
}

void cmgfx_set_viewport(int32_t x, int32_t y, int32_t w, int32_t h, float mn, float mx)
{
    (void)mn; (void)mx;
    if (!G.initialized || w <= 0 || h <= 0)
        return;
    if (G.batch_active)
        flush();
    G.vp_x = x; G.vp_y = y; G.vp_w = w; G.vp_h = h;
    /* framebuffer objects keep image row 0 at GL y = 0, so the row index is GL's y */
    glViewport(x, y, w, h);
    glScissor(x, y, w, h);
}

void cmgfx_get_viewport(int32_t *x, int32_t *y, int32_t *w, int32_t *h)
{
    if (x) *x = G.vp_x;
    if (y) *y = G.vp_y;
    if (w) *w = G.vp_w;
    if (h) *h = G.vp_h;
}

int cmgfx_set_render_target(cmgfx_texture *rt)
{
    if (!G.initialized)
        return CMGFX_ERR_STATE;
    if (rt && (!tex_valid(rt) || !rt->is_rt))
        return CMGFX_ERR_ARG;
    if (G.batch_active)
        return CMGFX_ERR_STATE;
    G.target = rt;
    apply_target();
    cmgfx_set_viewport(0, 0, (int32_t)G.target_w, (int32_t)G.target_h, 0.0f, 1.0f);
    return CMGFX_OK;
}

cmgfx_texture *cmgfx_get_render_target(void) { return G.target; }

static void unpack(uint32_t p, float c[4])
{
    c[0] = (p & 0xff) / 255.0f;
    c[1] = ((p >> 8) & 0xff) / 255.0f;
    c[2] = ((p >> 16) & 0xff) / 255.0f;
    c[3] = (p >> 24) / 255.0f;
}

void cmgfx_clear(uint32_t options, uint32_t color, float depth, uint32_t stencil)
{
    (void)depth; (void)stencil;   /* RenderTarget2D(gd, w, h) has no depth; the game draws 2D only */
    if (!G.initialized || !(options & CMGFX_CLEAR_TARGET))
        return;
    if (G.batch_active)
        flush();
    float c[4];
    unpack(color, c);
    glClearColor(c[0], c[1], c[2], c[3]);
    glColorMask(GL_TRUE, GL_TRUE, GL_TRUE, GL_TRUE);
    glClear(GL_COLOR_BUFFER_BIT);
}

/* ---- blend / sampler / texture state -------------------------------------------------- */

static GLenum gl_blend(int32_t b)
{
    switch (b) {
    case CMGFX_BLEND_ONE:                       return GL_ONE;
    case CMGFX_BLEND_ZERO:                      return GL_ZERO;
    case CMGFX_BLEND_SOURCE_COLOR:              return GL_SRC_COLOR;
    case CMGFX_BLEND_INVERSE_SOURCE_COLOR:      return GL_ONE_MINUS_SRC_COLOR;
    case CMGFX_BLEND_SOURCE_ALPHA:              return GL_SRC_ALPHA;
    case CMGFX_BLEND_INVERSE_SOURCE_ALPHA:      return GL_ONE_MINUS_SRC_ALPHA;
    case CMGFX_BLEND_DESTINATION_COLOR:         return GL_DST_COLOR;
    case CMGFX_BLEND_INVERSE_DESTINATION_COLOR: return GL_ONE_MINUS_DST_COLOR;
    case CMGFX_BLEND_DESTINATION_ALPHA:         return GL_DST_ALPHA;
    case CMGFX_BLEND_INVERSE_DESTINATION_ALPHA: return GL_ONE_MINUS_DST_ALPHA;
    case CMGFX_BLEND_BLEND_FACTOR:              return GL_CONSTANT_COLOR;
    case CMGFX_BLEND_INVERSE_BLEND_FACTOR:      return GL_ONE_MINUS_CONSTANT_COLOR;
    case CMGFX_BLEND_SOURCE_ALPHA_SATURATION:   return GL_SRC_ALPHA_SATURATE;
    }
    return GL_ONE;
}

static GLenum gl_func(int32_t f)
{
    switch (f) {
    case CMGFX_FUNC_SUBTRACT:         return GL_FUNC_SUBTRACT;
    case CMGFX_FUNC_REVERSE_SUBTRACT: return GL_FUNC_REVERSE_SUBTRACT;
    case CMGFX_FUNC_MIN:              return GL_MIN;
    case CMGFX_FUNC_MAX:              return GL_MAX;
    }
    return GL_FUNC_ADD;
}

static void apply_blend(void)
{
    const pc_blend *b = &G.blend;
    if (b->cs == CMGFX_BLEND_ONE && b->cd == CMGFX_BLEND_ZERO && b->cf == CMGFX_FUNC_ADD &&
        b->as == CMGFX_BLEND_ONE && b->ad == CMGFX_BLEND_ZERO && b->af == CMGFX_FUNC_ADD) {
        glDisable(GL_BLEND);
    } else {
        float c[4];
        unpack(b->factor, c);
        glEnable(GL_BLEND);
        p_glBlendFuncSeparate(gl_blend(b->cs), gl_blend(b->cd), gl_blend(b->as), gl_blend(b->ad));
        p_glBlendEquationSeparate(gl_func(b->cf), gl_func(b->af));
        p_glBlendColor(c[0], c[1], c[2], c[3]);
    }
    glColorMask((b->channels & CMGFX_WRITE_RED) != 0, (b->channels & CMGFX_WRITE_GREEN) != 0,
                (b->channels & CMGFX_WRITE_BLUE) != 0, (b->channels & CMGFX_WRITE_ALPHA) != 0);
}

void cmgfx_set_blend_state(int32_t cs, int32_t cd, int32_t cf, int32_t as, int32_t ad, int32_t af,
                           uint32_t factor, uint32_t channels)
{
    if (G.batch_active)
        flush();
    pc_blend b = { cs, cd, cf, as, ad, af, factor, channels };
    G.blend = b;
}

void cmgfx_set_blend_opaque(void)
{
    cmgfx_set_blend_state(CMGFX_BLEND_ONE, CMGFX_BLEND_ZERO, CMGFX_FUNC_ADD,
                          CMGFX_BLEND_ONE, CMGFX_BLEND_ZERO, CMGFX_FUNC_ADD, 0xffffffffu, CMGFX_WRITE_ALL);
}
void cmgfx_set_blend_alpha(void)
{
    cmgfx_set_blend_state(CMGFX_BLEND_ONE, CMGFX_BLEND_INVERSE_SOURCE_ALPHA, CMGFX_FUNC_ADD,
                          CMGFX_BLEND_ONE, CMGFX_BLEND_INVERSE_SOURCE_ALPHA, CMGFX_FUNC_ADD, 0xffffffffu, CMGFX_WRITE_ALL);
}
void cmgfx_set_blend_additive(void)
{
    cmgfx_set_blend_state(CMGFX_BLEND_SOURCE_ALPHA, CMGFX_BLEND_ONE, CMGFX_FUNC_ADD,
                          CMGFX_BLEND_SOURCE_ALPHA, CMGFX_BLEND_ONE, CMGFX_FUNC_ADD, 0xffffffffu, CMGFX_WRITE_ALL);
}
void cmgfx_set_blend_nonpremultiplied(void)
{
    cmgfx_set_blend_state(CMGFX_BLEND_SOURCE_ALPHA, CMGFX_BLEND_INVERSE_SOURCE_ALPHA, CMGFX_FUNC_ADD,
                          CMGFX_BLEND_SOURCE_ALPHA, CMGFX_BLEND_INVERSE_SOURCE_ALPHA, CMGFX_FUNC_ADD, 0xffffffffu, CMGFX_WRITE_ALL);
}

void cmgfx_set_sampler_state(uint32_t unit, int32_t filter, int32_t au, int32_t av, int32_t aw,
                             int32_t max_aniso, float bias, int32_t max_mip)
{
    if (unit >= CMGFX_MAX_TEXTURE_UNITS)
        return;
    if (G.batch_active)
        flush();
    pc_sampler s = { filter, au, av, aw, max_aniso, max_mip, bias };
    G.sampler[unit] = s;
}

void cmgfx_set_texture(uint32_t unit, cmgfx_texture *tex)
{
    if (unit >= CMGFX_MAX_TEXTURE_UNITS)
        return;
    if (G.batch_active)
        flush();
    G.textures[unit] = tex_valid(tex) ? tex : NULL;
}

/* ---- programs ---------------------------------------------------------------------- */

cmgfx_program *cmgfx_program_create(const void *src, uint32_t size, int *err)
{
    if (err) *err = CMGFX_OK;
    if (!G.initialized || !src || !size) {
        if (err) *err = G.initialized ? CMGFX_ERR_ARG : CMGFX_ERR_STATE;
        return NULL;
    }
    cmgfx_program *p = (cmgfx_program *)calloc(1, sizeof(*p));
    int len = (int)size;
    while (len > 0 && ((const char *)src)[len - 1] == 0)
        len--;                                  /* sizeof(string literal) includes the NUL */
    int rc = program_build(p, (const char *)src, len);
    if (rc != CMGFX_OK) {
        free(p);
        if (err) *err = rc;
        return NULL;
    }
    return p;
}

void cmgfx_program_destroy(cmgfx_program *p)
{
    if (!p || p->magic != PROG_MAGIC || p == &G.default_prog)
        return;
    if (G.program == p) {
        if (G.batch_active)
            flush();
        G.program = NULL;
    }
    p_glDeleteProgram(p->prog);
    p->magic = 0;
    free(p);
}

int32_t cmgfx_program_find_param(const cmgfx_program *pc, const char *name)
{
    cmgfx_program *p = (cmgfx_program *)pc;
    if (!p || p->magic != PROG_MAGIC || !name)
        return -1;
    for (uint32_t i = 0; i < p->nparams; i++)
        if (!strcmp(p->params[i].name, name))
            return (int32_t)i;
    GLint loc = p_glGetUniformLocation(p->prog, name);
    if (loc < 0 || p->nparams >= MAX_PARAMS)
        return -1;
    pc_param *q = &p->params[p->nparams];
    strncpy(q->name, name, sizeof(q->name) - 1);
    q->loc = loc;
    return (int32_t)p->nparams++;
}

int32_t cmgfx_program_find_sampler(const cmgfx_program *p, const char *name)
{
    if (!p || p->magic != PROG_MAGIC || !name)
        return -1;
    for (int i = 0; i < p->nsamplers; i++)
        if (!strcmp(p->sampler_name[i], name))
            return p->sampler_unit[i];
    return -1;
}

void cmgfx_program_set_param(cmgfx_program *p, int32_t param, const float *v, uint32_t count)
{
    if (!p || p->magic != PROG_MAGIC || param < 0 || (uint32_t)param >= p->nparams || !v)
        return;
    if (G.batch_active && G.program == p)
        flush();
    pc_param *q = &p->params[param];
    if (count > 4)
        count = 4;
    for (uint32_t i = 0; i < 4; i++)
        q->v[i] = i < count ? v[i] : 0.0f;
    q->scalar = count == 1;
    p->dirty = 1;
}

void cmgfx_program_set_float(cmgfx_program *p, int32_t param, float v)
{
    cmgfx_program_set_param(p, param, &v, 1);
}

void cmgfx_set_program(cmgfx_program *p)
{
    if (p && p->magic != PROG_MAGIC)
        return;
    if (p == &G.default_prog)
        p = NULL;
    if (p == G.program)
        return;
    if (G.batch_active)
        flush();
    G.program = p;
}

/* ---- sprite batch --------------------------------------------------------------------- */

static const float identity[16] = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };

static void build_rows(float rows[4][4], float w, float h, int window)
{
    /* XNA projection CreateOrthographicOffCenter(0, w, h, 0, 0, 1) for the window (GL y up);
       framebuffer objects keep row 0 at GL y = 0, so y is not flipped there. No half-pixel
       shift: GL samples pixel centres at +0.5, like the RSX. */
    float p[16] = { 2.0f / w, 0, 0, 0,
                    0, window ? -2.0f / h : 2.0f / h, 0, 0,
                    0, 0, -1.0f, 0,
                    -1.0f, window ? 1.0f : -1.0f, 0, 1.0f };
    float c[16];
    for (int i = 0; i < 4; i++)
        for (int j = 0; j < 4; j++) {
            float s = 0;
            for (int k = 0; k < 4; k++)
                s += G.xform[i * 4 + k] * p[k * 4 + j];
            c[i * 4 + j] = s;
        }
    for (int j = 0; j < 4; j++)
        for (int i = 0; i < 4; i++)
            rows[j][i] = c[i * 4 + j];
}

static void flush(void)
{
    if (!G.batch_active || G.nverts == 0 || !G.run_tex)
        return;
    cmgfx_program *p = G.program ? G.program : &G.default_prog;
    apply_blend();
    p_glUseProgram(p->prog);
    float rows[4][4];
    build_rows(rows, (float)G.vp_w, (float)G.vp_h, G.window_pass);
    for (int i = 0; i < 4; i++)
        p_glUniform4fv(p->row[i], 1, rows[i]);
    for (uint32_t i = 0; i < p->nparams; i++) {
        if (p->params[i].scalar)
            p_glUniform1fv(p->params[i].loc, 1, p->params[i].v);
        else
            p_glUniform4fv(p->params[i].loc, 1, p->params[i].v);
    }
    for (uint32_t u = 1; u < CMGFX_MAX_TEXTURE_UNITS; u++)
        if ((p->sampler_mask & (1u << u)) && G.textures[u])
            bind_texture(u, G.textures[u]);
    bind_texture(0, G.run_tex);
    const char *base = (const char *)G.verts;
    p_glVertexAttribPointer(ATTR_POS, 2, GL_FLOAT, GL_FALSE, sizeof(pc_vertex), base);
    p_glVertexAttribPointer(ATTR_TEX, 2, GL_FLOAT, GL_FALSE, sizeof(pc_vertex), base + 8);
    p_glVertexAttribPointer(ATTR_COLOR, 4, GL_UNSIGNED_BYTE, GL_TRUE, sizeof(pc_vertex), base + 16);
    p_glEnableVertexAttribArray(ATTR_POS);
    p_glEnableVertexAttribArray(ATTR_TEX);
    p_glEnableVertexAttribArray(ATTR_COLOR);
    glDrawArrays(GL_QUADS, 0, (GLsizei)G.nverts);
    G.stats.draw_calls++;
    G.nverts = 0;
}

int cmgfx_sprite_begin(const float *transform)
{
    if (!G.initialized || G.batch_active)
        return CMGFX_ERR_STATE;
    memcpy(G.xform, transform ? transform : identity, sizeof(G.xform));
    G.batch_active = 1;
    G.nverts = 0;
    G.run_tex = NULL;
    return CMGFX_OK;
}

void cmgfx_sprite_end(void)
{
    if (!G.batch_active)
        return;
    flush();
    G.batch_active = 0;
    G.run_tex = NULL;
}

void cmgfx_sprite_draw(cmgfx_texture *tex, float x, float y, float w, float h,
                       float src_x, float src_y, float src_w, float src_h,
                       uint32_t color, float rotation, float origin_x, float origin_y, uint32_t effects)
{
    if (!G.batch_active || !tex_valid(tex))
        return;
    if (tex != G.run_tex) {
        flush();
        G.run_tex = tex;
    }
    if (G.nverts + 4 > 4 * MAX_QUADS)
        flush();
    float onx = src_w != 0.0f ? origin_x / src_w : 0.0f;
    float ony = src_h != 0.0f ? origin_y / src_h : 0.0f;
    float c = 1.0f, s = 0.0f;
    if (rotation != 0.0f) {
        c = cosf(rotation);
        s = sinf(rotation);
    }
    float x0 = -onx * w, y0 = -ony * h, x1 = x0 + w, y1 = y0 + h;
    float iw = 1.0f / (float)tex->width, ih = 1.0f / (float)tex->height;
    float u0 = src_x * iw, u1 = (src_x + src_w) * iw, v0 = src_y * ih, v1 = (src_y + src_h) * ih;
    if (effects & CMGFX_SPRITE_FLIP_H) { float t = u0; u0 = u1; u1 = t; }
    if (effects & CMGFX_SPRITE_FLIP_V) { float t = v0; v0 = v1; v1 = t; }
    pc_vertex *v = G.verts + G.nverts;
    /* packed XNA colour stored little-endian = bytes R, G, B, A */
    v[0].x = x + x0 * c - y0 * s; v[0].y = y + x0 * s + y0 * c; v[0].u = u0; v[0].v = v0; v[0].rgba = color;
    v[1].x = x + x1 * c - y0 * s; v[1].y = y + x1 * s + y0 * c; v[1].u = u1; v[1].v = v0; v[1].rgba = color;
    v[2].x = x + x1 * c - y1 * s; v[2].y = y + x1 * s + y1 * c; v[2].u = u1; v[2].v = v1; v[2].rgba = color;
    v[3].x = x + x0 * c - y1 * s; v[3].y = y + x0 * s + y1 * c; v[3].u = u0; v[3].v = v1; v[3].rgba = color;
    G.nverts += 4;
    G.stats.sprites++;
}

void cmgfx_blit(cmgfx_texture *tex, float x, float y, float w, float h, int32_t filter)
{
    if (!tex_valid(tex) || G.batch_active)
        return;
    pc_blend sb = G.blend;
    pc_sampler ss = G.sampler[0];
    cmgfx_program *sp = G.program;
    cmgfx_set_blend_opaque();
    cmgfx_set_sampler_state(0, filter, CMGFX_ADDRESS_CLAMP, CMGFX_ADDRESS_CLAMP, CMGFX_ADDRESS_CLAMP, 1, 0.0f, 0);
    G.program = NULL;
    cmgfx_sprite_begin(NULL);
    cmgfx_sprite_draw(tex, x, y, w, h, 0, 0, (float)tex->width, (float)tex->height, 0xffffffffu, 0.0f, 0, 0, 0);
    cmgfx_sprite_end();
    G.blend = sb;
    G.sampler[0] = ss;
    G.program = sp;
}

/* ---- present / readback -------------------------------------------------------------- */

void cmgfx_present(void)
{
    if (!G.initialized)
        return;
    if (G.batch_active)
        cmgfx_sprite_end();
    if (G.target)
        cmgfx_set_render_target(NULL);
    /* back buffer -> window, letterboxed */
    p_glBindFramebuffer(GL_FRAMEBUFFER, 0);
    RECT rc;
    GetClientRect(G.hwnd, &rc);
    uint32_t ww = (uint32_t)(rc.right - rc.left), wh = (uint32_t)(rc.bottom - rc.top);
    if (ww && wh) {
        G.window_pass = 1;
        glViewport(0, 0, (GLsizei)ww, (GLsizei)wh);
        glScissor(0, 0, (GLsizei)ww, (GLsizei)wh);
        G.vp_w = (int32_t)ww;
        G.vp_h = (int32_t)wh;
        glClearColor(0, 0, 0, 1);
        glColorMask(GL_TRUE, GL_TRUE, GL_TRUE, GL_TRUE);
        glClear(GL_COLOR_BUFFER_BIT);
        float sx = (float)ww / G.bb_w, sy = (float)wh / G.bb_h, s = sx < sy ? sx : sy;
        float w = G.bb_w * s, h = G.bb_h * s;
        cmgfx_blit(G.bb, (ww - w) * 0.5f, (wh - h) * 0.5f, w, h, (int32_t)G.cfg.present_filter);
        G.window_pass = 0;
    }
    SwapBuffers(G.hdc);
    pump();
    G.stats.frames++;
    apply_target();
    cmgfx_set_viewport(0, 0, (int32_t)G.target_w, (int32_t)G.target_h, 0.0f, 1.0f);
}

static int read_fbo(GLuint fbo, uint32_t x, uint32_t y, uint32_t w, uint32_t h, uint32_t *out)
{
    if (G.batch_active)
        flush();
    p_glBindFramebuffer(GL_FRAMEBUFFER, fbo);
    uint8_t *tmp = (uint8_t *)malloc((size_t)w * h * 4);
    glReadPixels((GLint)x, (GLint)y, (GLsizei)w, (GLsizei)h, GL_RGBA, GL_UNSIGNED_BYTE, tmp);
    for (uint32_t i = 0; i < w * h; i++) {
        const uint8_t *p = tmp + i * 4;
        out[i] = ((uint32_t)p[3] << 24) | ((uint32_t)p[0] << 16) | ((uint32_t)p[1] << 8) | p[2];
    }
    free(tmp);
    apply_target();
    return CMGFX_OK;
}

int cmgfx_read_pixels(cmgfx_texture *rt, uint32_t x, uint32_t y, uint32_t w, uint32_t h, uint32_t *out)
{
    if (!G.initialized || !out)
        return CMGFX_ERR_STATE;
    cmgfx_texture *t = rt ? rt : G.bb;
    if (!tex_valid(t) || !t->is_rt || x + w > t->width || y + h > t->height)
        return CMGFX_ERR_ARG;
    return read_fbo(t->fbo, x, y, w, h, out);
}

/* The back buffer as last presented (it is not cleared by present). */
int cmgfx_read_front(uint32_t x, uint32_t y, uint32_t w, uint32_t h, uint32_t *out)
{
    return cmgfx_read_pixels(NULL, x, y, w, h, out);
}

int cmgfx_init_default(uint32_t backbuffer_width, uint32_t backbuffer_height, uint32_t vsync)
{
    cmgfx_config c;
    cmgfx_config_defaults(&c);
    c.backbuffer_width = backbuffer_width;
    c.backbuffer_height = backbuffer_height;
    c.vsync = vsync;
    return cmgfx_init(&c);
}