/*
 * cmgfx_web.c - browser implementation of cmgfx.h (xna/native/rsx/cmgfx.h) on WebGL 2.
 *
 * Semantics are those of the PC backend (xna/native/pc/cmgfx_pc.c); what differs:
 *   - Draws and clears are recorded with the state they need and sent in submit(), once per frame:
 *     one vertex upload, then only the GL calls that change something. Every GL call of a browser
 *     goes through two more layers, and many small vertex uploads are the slowest of them.
 *   - DXT textures go to the GPU as they are in the file (WEBGL_compressed_texture_s3tc). All of the
 *     game's files are DXT with multiples of 4 as sizes; the few A8R8G8B8 ones are converted.
 *   - The effects' GLSL 1.20 becomes GLSL ES 3.00 by replacing words (es_source).
 *   - Without a WebGL context (Node) everything is accepted and nothing drawn.
 */
#include <emscripten.h>
#include <GLES3/gl3.h>
#include <math.h>
#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "cmgfx.h"

#define DXT1 0x83F1   /* COMPRESSED_RGBA_S3TC_DXT1_EXT, then DXT3 and DXT5 */
#define ANISO 0x84FE  /* TEXTURE_MAX_ANISOTROPY_EXT */
#define TEX_MAGIC  0x434d5450u
#define PROG_MAGIC 0x434d5050u
#define MAX_PARAMS 32
#define UNITS 4                /* the effects use units 0 and 1 */
#define UPLOAD_UNIT 7          /* textures are filled on a unit no draw uses */
#define MAX_SAMPLERS 64

struct cmgfx_texture {
    uint32_t magic, width, height, levels, gcm_format, bytes;
    GLuint id, fbo;
    int is_rt;
};

typedef struct { char name[48]; GLint loc; float v[4]; } param;

struct cmgfx_program {
    uint32_t magic;
    GLuint prog;
    GLint rows;
    uint32_t nparams, mask;    /* mask: texture units it reads */
    param params[MAX_PARAMS];
    int nsamplers;
    char sampler_name[UNITS][48];
    int sampler_unit[UNITS];
    int snap;                  /* the parameters' copy in F.floats, -1: changed since */
    int applied;               /* the copy GL has, while submitting */
};

typedef struct { int32_t filter, au, av, aniso, maxmip, mips; } sampler_key;
typedef struct { int32_t cs, cd, cf, as, ad, af; uint32_t factor, channels; } blend;
typedef struct { float x, y, u, v; uint32_t rgba; } vertex;

/* what a draw or a clear needs; compared byte by byte, so always zeroed first */
typedef struct {
    GLuint fbo;
    int32_t vp[4];
    blend b;
    cmgfx_program *prog;
    int rows, params;          /* offsets in F.floats, -1 none */
    GLuint tex[UNITS], smp[UNITS];
} state;
typedef struct { state s; int clear; uint32_t color, first, count; } cmd;   /* first, count: quads */

static struct {
    int ready, gl;
    uint32_t bb_w, bb_h, target_w, target_h;
    cmgfx_texture *bb, *target;
    int32_t vp[4];
    blend b;
    struct { sampler_key k; float bias; } sampler[UNITS];
    cmgfx_texture *textures[UNITS];
    cmgfx_program *program;
    cmgfx_program def;
    GLuint vs, vao, vbo, ibo;
    uint32_t ibo_quads, vbo_bytes;
    struct { sampler_key k; GLuint id; } samplers[MAX_SAMPLERS];
    int nsamplers;
    float aniso;
    int batch;
    float xform[16];
    int rows;                  /* of the open batch, -1: not made yet */
    cmgfx_texture *run_tex;
    uint32_t run_first;
    cmgfx_stats stats;
    double submit_ms;
} G;

/* the frame being recorded */
static struct {
    vertex *v; uint32_t nv, cv;
    float *floats; int nf, cf;
    cmd *c; uint32_t nc, cc;
    GLuint *dead; uint32_t nd, cd;
} F;

static void (*log_fn)(const char *);
void cmgfx_set_log(void (*fn)(const char *text)) { log_fn = fn; }
static void LOG(const char *fmt, ...)
{
    char buf[2600];
    int n = snprintf(buf, sizeof(buf), "cmgfx-web: ");
    va_list ap;
    va_start(ap, fmt);
    vsnprintf(buf + n, sizeof(buf) - (size_t)n, fmt, ap);
    va_end(ap);
    if (log_fn) log_fn(buf); else fputs(buf, stdout);
}

static void *grow(void *p, uint32_t *cap, uint32_t need, size_t size)
{
    if (need <= *cap) return p;
    while (*cap < need) *cap = *cap ? *cap * 2 : 1024;
    p = realloc(p, *cap * size);
    if (!p) { LOG("out of memory\n"); abort(); }
    return p;
}
static int put_floats(const float *f, int n)
{
    int at = F.nf;
    uint32_t cap = (uint32_t)F.cf;
    F.floats = grow(F.floats, &cap, (uint32_t)(F.nf + n), sizeof(float));
    F.cf = (int)cap;
    memcpy(F.floats + at, f, (size_t)n * sizeof(float));
    F.nf += n;
    return at;
}

/* ---- context ------------------------------------------------------------------------ */

/* 0: no WebGL here (Node). 1: a context; 2: with S3TC. Module.canvas is the worker's OffscreenCanvas. */
EM_JS(int, web_gl_open, (int w, int h), {
    if (!Module["canvas"]) return 0;
    var c = Module["canvas"];
    c.width = w; c.height = h;
    var id = GL.createContext(c, { majorVersion: 2, minorVersion: 0, alpha: false, depth: false, stencil: false, antialias: false,
        premultipliedAlpha: true, preserveDrawingBuffer: false, powerPreference: "high-performance" });
    if (!id) return 0;
    GL.makeContextCurrent(id);
    var gl = GL.currentContext.GLctx;
    var s3 = gl.getExtension("WEBGL_compressed_texture_s3tc");
    gl.getExtension("EXT_texture_filter_anisotropic");
    var d = gl.getExtension("WEBGL_debug_renderer_info");
    Module["glRenderer"] = d ? gl.getParameter(d.UNMASKED_RENDERER_WEBGL) : "";
    return s3 ? 2 : 1;
})
EM_JS(void, web_gl_renderer, (char *out, int n), { stringToUTF8(Module["glRenderer"] || "", out, n); })

/* ---- shaders ------------------------------------------------------------------------- */

static const char *vs_src =
    "#version 300 es\n"
    "layout(location=0) in vec2 a_pos; layout(location=1) in vec2 a_tex; layout(location=2) in vec4 a_color;\n"
    "uniform vec4 rows[4];\n"
    "out vec2 v_tex; out vec4 v_color;\n"
    "void main() {\n"
    "  vec4 p = vec4(a_pos, 0.0, 1.0);\n"
    "  gl_Position = vec4(dot(rows[0], p), dot(rows[1], p), dot(rows[2], p), dot(rows[3], p));\n"
    "  v_tex = a_tex; v_color = a_color;\n"
    "}\n";
static const char *default_fs =
    "#version 120\n"
    "uniform sampler2D tex0;\n"
    "varying vec2 v_tex; varying vec4 v_color;\n"
    "void main() { gl_FragColor = texture2D(tex0, v_tex) * v_color; }\n";

static int word_char(int c) { return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_'; }

/* GLSL 1.20 fragment shader -> GLSL ES 3.00 */
static char *es_source(const char *s, int len)
{
    static const char head[] = "#version 300 es\nprecision highp float;\nprecision highp int;\nprecision highp sampler2D;\nout vec4 fragColor;\n";
    static const char *const words[][2] = { { "varying", "in" }, { "texture2D", "texture" }, { "gl_FragColor", "fragColor" } };
    char *out = malloc(sizeof(head) + (size_t)len + 1), *o = out;
    int i = 0, k;
    if (!out) return NULL;
    memcpy(o, head, sizeof(head) - 1);
    o += sizeof(head) - 1;
    if (len > 8 && !memcmp(s, "#version", 8)) while (i < len && s[i] != '\n') i++;
    while (i < len) {
        int n = 0;
        if (!word_char(s[i])) { *o++ = s[i++]; continue; }
        while (i + n < len && word_char(s[i + n])) n++;
        for (k = 0; k < 3; k++) if ((int)strlen(words[k][0]) == n && !memcmp(s + i, words[k][0], (size_t)n)) break;
        if (k < 3) { size_t m = strlen(words[k][1]); memcpy(o, words[k][1], m); o += m; }   /* never longer than the old word */
        else { memcpy(o, s + i, (size_t)n); o += n; }
        i += n;
    }
    *o = 0;
    return out;
}

static GLuint compile(GLenum type, const char *src)
{
    GLuint s = glCreateShader(type);
    GLint ok = 0;
    glShaderSource(s, 1, &src, NULL);
    glCompileShader(s);
    glGetShaderiv(s, GL_COMPILE_STATUS, &ok);
    if (!ok) {
        char log[2048] = "";
        glGetShaderInfoLog(s, sizeof(log), NULL, log);
        LOG("shader compile failed: %s\n", log);
        glDeleteShader(s);
        return 0;
    }
    return s;
}

static void add_sampler(cmgfx_program *p, const char *name, int unit)
{
    if (unit < 0 || unit >= UNITS || p->nsamplers >= UNITS) { LOG("sampler %s on unit %d ignored\n", name, unit); return; }
    snprintf(p->sampler_name[p->nsamplers], sizeof(p->sampler_name[0]), "%s", name);
    p->sampler_unit[p->nsamplers++] = unit;
}

static int program_build(cmgfx_program *p, const char *src, int len)
{
    char *es;
    GLuint fs;
    GLint ok = 0;
    int i, tex0 = 0;
    memset(p, 0, sizeof(*p));
    p->magic = PROG_MAGIC;
    p->snap = p->applied = -1;
    for (i = 0; i + 8 < len; i++) {
        char name[48];
        int unit;
        if (memcmp(src + i, "//!unit ", 8) == 0 && sscanf(src + i + 8, "%47s %d", name, &unit) == 2) {
            add_sampler(p, name, unit);
            if (!strcmp(name, "tex0")) tex0 = 1;
        }
    }
    if (!tex0 && p->nsamplers < UNITS) add_sampler(p, "tex0", 0);
    if (!G.gl) return CMGFX_OK;
    es = es_source(src, len);
    fs = es ? compile(GL_FRAGMENT_SHADER, es) : 0;
    free(es);
    if (!fs) return CMGFX_ERR_FORMAT;
    p->prog = glCreateProgram();
    glAttachShader(p->prog, G.vs);
    glAttachShader(p->prog, fs);
    glLinkProgram(p->prog);
    glDeleteShader(fs);
    glGetProgramiv(p->prog, GL_LINK_STATUS, &ok);
    if (!ok) {
        char log[2048] = "";
        glGetProgramInfoLog(p->prog, sizeof(log), NULL, log);
        LOG("program link failed: %s\n", log);
        glDeleteProgram(p->prog);
        return CMGFX_ERR_FORMAT;
    }
    p->rows = glGetUniformLocation(p->prog, "rows");
    glUseProgram(p->prog);
    for (i = 0; i < p->nsamplers; i++) {
        GLint loc = glGetUniformLocation(p->prog, p->sampler_name[i]);
        if (loc < 0) continue;
        glUniform1i(loc, p->sampler_unit[i]);
        p->mask |= 1u << p->sampler_unit[i];
    }
    glUseProgram(0);
    return CMGFX_OK;
}

/* ---- textures ------------------------------------------------------------------------ */

static int tex_valid(const cmgfx_texture *t) { return t && t->magic == TEX_MAGIC; }

static cmgfx_texture *tex_new(uint32_t w, uint32_t h, uint32_t levels, uint32_t fmt, GLenum gl_format)
{
    cmgfx_texture *t = calloc(1, sizeof(*t));
    if (!t) return NULL;
    t->magic = TEX_MAGIC; t->width = w; t->height = h; t->levels = levels; t->gcm_format = fmt;
    if (G.gl) {
        glGenTextures(1, &t->id);
        glActiveTexture(GL_TEXTURE0 + UPLOAD_UNIT);
        glBindTexture(GL_TEXTURE_2D, t->id);
        glTexStorage2D(GL_TEXTURE_2D, (GLsizei)levels, gl_format, (GLsizei)w, (GLsizei)h);
    }
    G.stats.textures_alive++;
    return t;
}

static uint32_t swizzle_index(uint32_t x, uint32_t y, uint32_t w, uint32_t h)
{
    uint32_t lw = 0, lh = 0, out = 0, bit = 0, m, i;
    while ((1u << lw) < w) lw++;
    while ((1u << lh) < h) lh++;
    m = lw < lh ? lw : lh;
    for (i = 0; i < m; i++) { out |= ((x >> i) & 1u) << bit++; out |= ((y >> i) & 1u) << bit++; }
    for (i = m; i < lw; i++) out |= ((x >> i) & 1u) << bit++;
    for (i = m; i < lh; i++) out |= ((y >> i) & 1u) << bit++;
    return out;
}

cmgfx_texture *cmgfx_texture_create_raw(uint32_t width, uint32_t height, uint32_t levels, uint32_t gcm_format, uint32_t pitch,
                                        uint32_t remap, const void *data, uint32_t size, int *err)
{
    uint32_t base = gcm_format & ~0x60u, need = 0, i, x, y;
    int swz = !(gcm_format & 0x20), dxt = base >= 0x86 && base <= 0x88, e = CMGFX_OK;
    const uint8_t *src = data;
    uint8_t *tmp = NULL;
    cmgfx_texture *t = NULL;
    if (!G.ready) e = CMGFX_ERR_STATE;
    else if (!data || !width || !height || width > 4096 || height > 4096 || !levels || levels > 13 || (!dxt && base != 0x85) ||
             (swz && (dxt || pitch)) || (!swz && !pitch) || remap != 0xAAE4 || (dxt && ((width | height) & 3))) {
        LOG("texture %ux%u format 0x%x remap 0x%x is not supported\n", width, height, gcm_format, remap);
        e = CMGFX_ERR_FORMAT;
    } else {
        for (i = 0; i < levels; i++) {
            uint32_t w = width >> i ? width >> i : 1, h = height >> i ? height >> i : 1;
            need += swz ? w * h * 4 : pitch * (dxt ? (h + 3) / 4 : h);
        }
        if (size < need) e = CMGFX_ERR_FORMAT;
    }
    if (e == CMGFX_OK && !(t = tex_new(width, height, levels, gcm_format, dxt ? DXT1 + (base - 0x86) : GL_RGBA8))) e = CMGFX_ERR_NOMEM;
    if (err) *err = e;
    if (e != CMGFX_OK) return NULL;
    t->bytes = need;
    G.stats.local_bytes_in_use += need;
    if (!G.gl) return t;
    tmp = malloc((size_t)width * height * 4);
    glPixelStorei(GL_UNPACK_ALIGNMENT, 1);
    for (i = 0; i < levels; i++) {
        uint32_t w = width >> i ? width >> i : 1, h = height >> i ? height >> i : 1;
        if (dxt) {
            uint32_t row = (w + 3) / 4 * (base == 0x86 ? 8 : 16), rows = (h + 3) / 4;
            const uint8_t *p = src;
            if (row != pitch) {                    /* the pitch of level 0 holds for every level */
                for (y = 0; y < rows; y++) memcpy(tmp + y * row, src + y * pitch, row);
                p = tmp;
            }
            glCompressedTexSubImage2D(GL_TEXTURE_2D, (GLint)i, 0, 0, (GLsizei)w, (GLsizei)h, DXT1 + (base - 0x86), (GLsizei)(row * rows), p);
            src += pitch * rows;
        } else {
            for (y = 0; y < h; y++) for (x = 0; x < w; x++) {
                const uint8_t *s = swz ? src + swizzle_index(x, y, w, h) * 4 : src + y * pitch + x * 4;   /* bytes A R G B */
                uint8_t *d = tmp + (y * w + x) * 4;
                d[0] = s[1]; d[1] = s[2]; d[2] = s[3]; d[3] = s[0];
            }
            glTexSubImage2D(GL_TEXTURE_2D, (GLint)i, 0, 0, (GLsizei)w, (GLsizei)h, GL_RGBA, GL_UNSIGNED_BYTE, tmp);
            src += swz ? w * h * 4 : pitch * h;
        }
    }
    free(tmp);
    return t;
}

static uint32_t rd16be(const uint8_t *p) { return ((uint32_t)p[0] << 8) | p[1]; }
static uint32_t rd32be(const uint8_t *p) { return ((uint32_t)p[0] << 24) | ((uint32_t)p[1] << 16) | ((uint32_t)p[2] << 8) | p[3]; }

cmgfx_texture *cmgfx_texture_create_rsxt(const void *data, uint32_t size, int *err)
{
    const uint8_t *p = data;
    if (err) *err = CMGFX_ERR_FORMAT;
    if (!p || size < 32 || memcmp(p, "RSXT", 4) != 0 || rd16be(p + 4) != 1) return NULL;
    if (rd16be(p + 6) < 32 || p[10] != 2 || rd16be(p + 6) + (uint64_t)rd32be(p + 24) > size || ((p[11] & 1) != 0) != ((p[8] & 0x20) == 0)) return NULL;
    return cmgfx_texture_create_raw(rd16be(p + 12), rd16be(p + 14), p[9], p[8], rd32be(p + 16), rd32be(p + 20), p + rd16be(p + 6), rd32be(p + 24), err);
}

cmgfx_texture *cmgfx_render_target_create(uint32_t w, uint32_t h, int *err)
{
    cmgfx_texture *t;
    if (err) *err = !G.ready ? CMGFX_ERR_STATE : !w || !h || w > 4096 || h > 4096 ? CMGFX_ERR_ARG : CMGFX_OK;
    if (!G.ready || !w || !h || w > 4096 || h > 4096) return NULL;
    t = tex_new(w, h, 1, 0xA5, GL_RGBA8);
    if (!t) { if (err) *err = CMGFX_ERR_NOMEM; return NULL; }
    t->is_rt = 1;
    t->bytes = w * h * 4;
    G.stats.local_bytes_in_use += t->bytes;
    if (G.gl) {
        glGenFramebuffers(1, &t->fbo);
        glBindFramebuffer(GL_FRAMEBUFFER, t->fbo);      /* submit() binds what it needs */
        glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, t->id, 0);
        if (glCheckFramebufferStatus(GL_FRAMEBUFFER) != GL_FRAMEBUFFER_COMPLETE) {
            LOG("framebuffer %ux%u incomplete\n", w, h);
            if (err) *err = CMGFX_ERR_SYSTEM;
        }
    }
    return t;
}

static void submit(void);
static void end_run(void);

void cmgfx_texture_destroy(cmgfx_texture *t)
{
    int i;
    if (!tex_valid(t) || t == G.bb) return;
    if (t == G.run_tex) { end_run(); G.run_tex = NULL; }
    if (t == G.target) { cmgfx_sprite_end(); cmgfx_set_render_target(NULL); }
    for (i = 0; i < UNITS; i++) if (G.textures[i] == t) G.textures[i] = NULL;
    if (t->fbo) { submit(); glDeleteFramebuffers(1, &t->fbo); }
    F.dead = grow(F.dead, &F.cd, F.nd + 1, sizeof(GLuint));   /* the recorded frame may still use it */
    F.dead[F.nd++] = t->id;
    G.stats.textures_alive--;
    G.stats.local_bytes_in_use -= t->bytes;
    t->magic = 0;
    free(t);
}

void cmgfx_set_local_limit(uint32_t bytes) { (void)bytes; }
int cmgfx_texture_in_main_memory(const cmgfx_texture *t) { (void)t; return 0; }
uint32_t cmgfx_texture_width(const cmgfx_texture *t)  { return tex_valid(t) ? t->width : 0; }
uint32_t cmgfx_texture_height(const cmgfx_texture *t) { return tex_valid(t) ? t->height : 0; }
uint32_t cmgfx_texture_levels(const cmgfx_texture *t) { return tex_valid(t) ? t->levels : 0; }
uint32_t cmgfx_texture_gcm_format(const cmgfx_texture *t) { return tex_valid(t) ? t->gcm_format : 0; }
int cmgfx_texture_is_render_target(const cmgfx_texture *t) { return tex_valid(t) && t->is_rt; }

static GLuint sampler_for(uint32_t unit, const cmgfx_texture *t)
{
    static const GLint filters[9][3] = {   /* min with mips, min, mag */
        { GL_LINEAR_MIPMAP_LINEAR, GL_LINEAR, GL_LINEAR }, { GL_NEAREST_MIPMAP_NEAREST, GL_NEAREST, GL_NEAREST },
        { GL_LINEAR_MIPMAP_LINEAR, GL_LINEAR, GL_LINEAR }, { GL_LINEAR_MIPMAP_NEAREST, GL_LINEAR, GL_LINEAR },
        { GL_NEAREST_MIPMAP_LINEAR, GL_NEAREST, GL_NEAREST }, { GL_LINEAR_MIPMAP_LINEAR, GL_LINEAR, GL_NEAREST },
        { GL_LINEAR_MIPMAP_NEAREST, GL_LINEAR, GL_NEAREST }, { GL_NEAREST_MIPMAP_LINEAR, GL_NEAREST, GL_LINEAR },
        { GL_NEAREST_MIPMAP_NEAREST, GL_NEAREST, GL_LINEAR } };
    static const GLint wraps[3] = { GL_REPEAT, GL_CLAMP_TO_EDGE, GL_MIRRORED_REPEAT };
    sampler_key k = G.sampler[unit].k;
    const GLint *f = filters[k.filter >= 0 && k.filter < 9 ? k.filter : 0];
    GLuint s;
    int i;
    k.mips = t->levels > 1;
    for (i = 0; i < G.nsamplers; i++) if (!memcmp(&G.samplers[i].k, &k, sizeof(k))) return G.samplers[i].id;
    if (G.nsamplers == MAX_SAMPLERS) return G.samplers[0].id;
    glGenSamplers(1, &s);
    glSamplerParameteri(s, GL_TEXTURE_MIN_FILTER, k.mips ? f[0] : f[1]);
    glSamplerParameteri(s, GL_TEXTURE_MAG_FILTER, f[2]);
    glSamplerParameteri(s, GL_TEXTURE_WRAP_S, wraps[k.au >= 0 && k.au < 3 ? k.au : 1]);
    glSamplerParameteri(s, GL_TEXTURE_WRAP_T, wraps[k.av >= 0 && k.av < 3 ? k.av : 1]);
    if (k.maxmip > 0) glSamplerParameterf(s, GL_TEXTURE_MIN_LOD, (float)k.maxmip);
    if (G.aniso > 1.0f && k.filter == CMGFX_FILTER_ANISOTROPIC && k.aniso > 1)
        glSamplerParameterf(s, ANISO, (float)k.aniso < G.aniso ? (float)k.aniso : G.aniso);
    G.samplers[G.nsamplers].k = k;
    G.samplers[G.nsamplers++].id = s;
    return s;
}

/* ---- recording ------------------------------------------------------------------------ */

static void fill_state(state *s)
{
    memset(s, 0, sizeof(*s));
    s->fbo = (G.target ? G.target : G.bb)->fbo;
    memcpy(s->vp, G.vp, sizeof(s->vp));
    s->b = G.b;
    s->rows = s->params = -1;
}

static cmd *add_cmd(void)
{
    F.c = grow(F.c, &F.cc, F.nc + 1, sizeof(cmd));
    return &F.c[F.nc++];
}

/* XNA's CreateOrthographicOffCenter(0, w, h, 0, 0, 1) after the batch's transform. Row 0 of a target is
   GL's y = 0, so y is not flipped. */
static int make_rows(void)
{
    float w = (float)G.vp[2], h = (float)G.vp[3], c[16], r[16];
    const float p[16] = { 2.0f / w, 0, 0, 0, 0, 2.0f / h, 0, 0, 0, 0, -1.0f, 0, -1.0f, -1.0f, 0, 1.0f };
    int i, j, k;
    for (i = 0; i < 4; i++) for (j = 0; j < 4; j++) {
        float s = 0;
        for (k = 0; k < 4; k++) s += G.xform[i * 4 + k] * p[k * 4 + j];
        c[i * 4 + j] = s;
    }
    for (i = 0; i < 4; i++) for (j = 0; j < 4; j++) r[j * 4 + i] = c[i * 4 + j];
    /* the same transform as the last one: use its copy, so that draws can be joined */
    if (F.nc && !F.c[F.nc - 1].clear && !memcmp(F.floats + F.c[F.nc - 1].s.rows, r, sizeof(r))) return F.c[F.nc - 1].s.rows;
    return put_floats(r, 16);
}

/* the sprites since run_first become a draw, or part of the last one */
static void end_run(void)
{
    uint32_t end = F.nv / 4, u, i;
    cmgfx_program *p = G.program ? G.program : &G.def;
    state s;
    cmd *c;
    if (!G.batch || !G.run_tex || end == G.run_first) return;
    if (!G.gl) { G.run_first = end; return; }
    fill_state(&s);
    if (G.rows < 0) G.rows = make_rows();
    s.rows = G.rows;
    s.prog = p;
    if (p->nparams) {
        if (p->snap < 0) {
            float v[MAX_PARAMS * 4];
            for (i = 0; i < p->nparams; i++) memcpy(v + i * 4, p->params[i].v, 16);
            p->snap = put_floats(v, (int)p->nparams * 4);
        }
        s.params = p->snap;
    }
    for (u = 0; u < UNITS; u++) {
        cmgfx_texture *t = u == 0 ? G.run_tex : G.textures[u];
        if (!(p->mask & (1u << u)) || !t) continue;
        s.tex[u] = t->id;
        s.smp[u] = sampler_for(u, t);
        if (t == (G.target ? G.target : G.bb)) {
            static int told;
            if (!told++) LOG("a target is drawn onto itself: WebGL refuses that\n");
        }
    }
    c = F.nc ? &F.c[F.nc - 1] : NULL;
    if (c && !c->clear && c->first + c->count == G.run_first && !memcmp(&c->s, &s, sizeof(s))) {
        c->count += end - G.run_first;
    } else {
        c = add_cmd();
        c->s = s; c->clear = 0; c->color = 0; c->first = G.run_first; c->count = end - G.run_first;
    }
    G.run_first = end;
}

/* ---- submitting ------------------------------------------------------------------------ */

static const GLenum gl_blends[13] = { GL_ONE, GL_ZERO, GL_SRC_COLOR, GL_ONE_MINUS_SRC_COLOR, GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA, GL_DST_COLOR,
    GL_ONE_MINUS_DST_COLOR, GL_DST_ALPHA, GL_ONE_MINUS_DST_ALPHA, GL_CONSTANT_COLOR, GL_ONE_MINUS_CONSTANT_COLOR, GL_SRC_ALPHA_SATURATE };
static const GLenum gl_funcs[5] = { GL_FUNC_ADD, GL_FUNC_SUBTRACT, GL_FUNC_REVERSE_SUBTRACT, GL_MIN, GL_MAX };
#define BLEND(v) gl_blends[(v) >= 0 && (v) < 13 ? (v) : 0]
#define FUNC(v) gl_funcs[(v) >= 0 && (v) < 5 ? (v) : 0]

static void set_mask(uint32_t *now, uint32_t want)
{
    if (*now == want) return;
    glColorMask((want & 1) != 0, (want & 2) != 0, (want & 4) != 0, (want & 8) != 0);
    *now = want;
}

static void submit(void)
{
    double t0 = emscripten_get_now();
    uint32_t i, u, quads = F.nv / 4, mask = ~0u;
    const state *s, *l = NULL;       /* l: the state GL is in */
    GLuint tex[UNITS] = { 0 }, smp[UNITS] = { 0 };
    const cmgfx_program *prog = NULL;
    const blend *b = NULL;
    int rows = -1;
    end_run();
    if (G.gl && F.nc) {
        if (quads > G.ibo_quads) {
            uint32_t n = G.ibo_quads ? G.ibo_quads : 4096, *ix;
            while (n < quads) n *= 2;
            ix = malloc(n * 24);
            for (i = 0; i < n; i++) {
                uint32_t v = i * 4, *q = ix + i * 6;
                q[0] = v; q[1] = v + 1; q[2] = v + 2; q[3] = v; q[4] = v + 2; q[5] = v + 3;
            }
            glBindBuffer(GL_ELEMENT_ARRAY_BUFFER, G.ibo);
            glBufferData(GL_ELEMENT_ARRAY_BUFFER, n * 24, ix, GL_STATIC_DRAW);
            free(ix);
            G.ibo_quads = n;
        }
        if (F.nv) glBufferData(GL_ARRAY_BUFFER, F.nv * sizeof(vertex), F.v, GL_STREAM_DRAW);
        for (i = 0; i < F.nc; i++) {
            const cmd *c = &F.c[i];
            s = &c->s;
            if (!l || l->fbo != s->fbo) glBindFramebuffer(GL_FRAMEBUFFER, s->fbo);
            if (!l || memcmp(l->vp, s->vp, sizeof(s->vp))) {
                glViewport(s->vp[0], s->vp[1], s->vp[2], s->vp[3]);
                glScissor(s->vp[0], s->vp[1], s->vp[2], s->vp[3]);
            }
            l = s;
            if (c->clear) {
                set_mask(&mask, 15);
                glClearColor((c->color & 255) / 255.0f, ((c->color >> 8) & 255) / 255.0f, ((c->color >> 16) & 255) / 255.0f, (c->color >> 24) / 255.0f);
                glClear(GL_COLOR_BUFFER_BIT);
                continue;
            }
            if (!b || memcmp(b, &s->b, sizeof(*b))) {
                b = &s->b;
                if (b->cs == 0 && b->cd == 1 && b->cf == 0 && b->as == 0 && b->ad == 1 && b->af == 0) glDisable(GL_BLEND);
                else {
                    glEnable(GL_BLEND);
                    glBlendFuncSeparate(BLEND(b->cs), BLEND(b->cd), BLEND(b->as), BLEND(b->ad));
                    glBlendEquationSeparate(FUNC(b->cf), FUNC(b->af));
                    glBlendColor((b->factor & 255) / 255.0f, ((b->factor >> 8) & 255) / 255.0f, ((b->factor >> 16) & 255) / 255.0f, (b->factor >> 24) / 255.0f);
                }
            }
            set_mask(&mask, b->channels);
            if (prog != s->prog) { prog = s->prog; glUseProgram(prog->prog); rows = -1; }
            if (rows != s->rows) { rows = s->rows; glUniform4fv(prog->rows, 4, F.floats + rows); }
            if (s->params >= 0 && prog->applied != s->params) {
                for (u = 0; u < prog->nparams; u++) glUniform4fv(prog->params[u].loc, 1, F.floats + s->params + u * 4);
                s->prog->applied = s->params;
            }
            for (u = 0; u < UNITS; u++) {
                if (!s->tex[u]) continue;
                if (tex[u] != s->tex[u]) { glActiveTexture(GL_TEXTURE0 + u); glBindTexture(GL_TEXTURE_2D, s->tex[u]); tex[u] = s->tex[u]; }
                if (smp[u] != s->smp[u]) { glBindSampler(u, s->smp[u]); smp[u] = s->smp[u]; }
            }
            glDrawElements(GL_TRIANGLES, (GLsizei)(c->count * 6), GL_UNSIGNED_INT, (const void *)(uintptr_t)(c->first * 24));
            G.stats.draw_calls++;
        }
        for (i = 0; i < F.nc; i++) if (F.c[i].s.prog) F.c[i].s.prog->snap = F.c[i].s.prog->applied = -1;
    }
    if (G.program) G.program->snap = -1;
    if (F.nd && G.gl) glDeleteTextures((GLsizei)F.nd, F.dead);
    F.nv = 0; F.nc = 0; F.nf = 0; F.nd = 0;
    G.run_first = 0;
    G.rows = -1;
    G.submit_ms += emscripten_get_now() - t0;
}

double cmgfx_web_submit_ms(void) { double t = G.submit_ms; G.submit_ms = 0; return t; }

/* ---- device ----------------------------------------------------------------------------- */

void cmgfx_config_defaults(cmgfx_config *c)
{
    memset(c, 0, sizeof(*c));
    c->vsync = 1;
    c->present_filter = CMGFX_FILTER_LINEAR;
}

int cmgfx_init(const cmgfx_config *cfg)
{
    int err = 0, gl, i;
    char name[256] = "";
    if (G.ready) return CMGFX_ERR_STATE;
    memset(&G, 0, sizeof(G));
    G.bb_w = cfg && cfg->backbuffer_width ? cfg->backbuffer_width : 1280;
    G.bb_h = cfg && cfg->backbuffer_height ? cfg->backbuffer_height : 720;
    G.rows = -1;
    gl = web_gl_open((int)G.bb_w, (int)G.bb_h);
    if (gl == 1) { LOG("this browser or GPU has no S3TC textures (WEBGL_compressed_texture_s3tc)\n"); return CMGFX_ERR_SYSTEM; }
    G.gl = gl != 0;
    if (G.gl) {
        web_gl_renderer(name, sizeof(name));
        LOG("%s, %s\n", (const char *)glGetString(GL_VERSION), name);
        G.vs = compile(GL_VERTEX_SHADER, vs_src);
        if (!G.vs) return CMGFX_ERR_SYSTEM;
        glGetFloatv(0x84FF, &G.aniso);
        glGenVertexArrays(1, &G.vao);
        glBindVertexArray(G.vao);
        glGenBuffers(1, &G.vbo);
        glGenBuffers(1, &G.ibo);
        glBindBuffer(GL_ELEMENT_ARRAY_BUFFER, G.ibo);
        glBindBuffer(GL_ARRAY_BUFFER, G.vbo);
        glVertexAttribPointer(0, 2, GL_FLOAT, GL_FALSE, sizeof(vertex), (void *)0);
        glVertexAttribPointer(1, 2, GL_FLOAT, GL_FALSE, sizeof(vertex), (void *)8);
        glVertexAttribPointer(2, 4, GL_UNSIGNED_BYTE, GL_TRUE, sizeof(vertex), (void *)16);
        for (i = 0; i < 3; i++) glEnableVertexAttribArray((GLuint)i);
        glEnable(GL_SCISSOR_TEST);
        glPixelStorei(GL_PACK_ALIGNMENT, 1);
    } else {
        LOG("no WebGL: nothing is drawn\n");
    }
    if (program_build(&G.def, default_fs, (int)strlen(default_fs)) != CMGFX_OK) return CMGFX_ERR_SYSTEM;
    G.ready = 1;
    G.bb = cmgfx_render_target_create(G.bb_w, G.bb_h, &err);
    if (!G.bb || err) return CMGFX_ERR_SYSTEM;
    cmgfx_set_blend_opaque();
    for (i = 0; i < UNITS; i++) cmgfx_set_sampler_state((uint32_t)i, CMGFX_FILTER_LINEAR, CMGFX_ADDRESS_WRAP, CMGFX_ADDRESS_WRAP, CMGFX_ADDRESS_WRAP, 4, 0.0f, 0);
    cmgfx_set_render_target(NULL);
    LOG("back buffer %ux%u\n", G.bb_w, G.bb_h);
    return CMGFX_OK;
}

int cmgfx_init_default(uint32_t w, uint32_t h, uint32_t vsync)
{
    cmgfx_config c;
    cmgfx_config_defaults(&c);
    c.backbuffer_width = w; c.backbuffer_height = h; c.vsync = vsync;
    return cmgfx_init(&c);
}

void cmgfx_shutdown(void) { }
int cmgfx_quit_requested(void) { return 0; }
void cmgfx_display_size(uint32_t *w, uint32_t *h) { cmgfx_backbuffer_size(w, h); }
void cmgfx_backbuffer_size(uint32_t *w, uint32_t *h) { if (w) *w = G.bb_w; if (h) *h = G.bb_h; }
void cmgfx_get_stats(cmgfx_stats *out) { if (out) *out = G.stats; }
void cmgfx_finish(void) { submit(); }

void cmgfx_set_viewport(int32_t x, int32_t y, int32_t w, int32_t h, float mn, float mx)
{
    (void)mn; (void)mx;
    if (!G.ready || w <= 0 || h <= 0) return;
    end_run();
    G.vp[0] = x; G.vp[1] = y; G.vp[2] = w; G.vp[3] = h;
    G.rows = -1;
}

void cmgfx_get_viewport(int32_t *x, int32_t *y, int32_t *w, int32_t *h)
{
    if (x) *x = G.vp[0];
    if (y) *y = G.vp[1];
    if (w) *w = G.vp[2];
    if (h) *h = G.vp[3];
}

int cmgfx_set_render_target(cmgfx_texture *rt)
{
    if (!G.ready || G.batch) return CMGFX_ERR_STATE;
    if (rt && (!tex_valid(rt) || !rt->is_rt)) return CMGFX_ERR_ARG;
    G.target = rt;
    G.target_w = rt ? rt->width : G.bb_w;
    G.target_h = rt ? rt->height : G.bb_h;
    cmgfx_set_viewport(0, 0, (int32_t)G.target_w, (int32_t)G.target_h, 0.0f, 1.0f);
    return CMGFX_OK;
}
cmgfx_texture *cmgfx_get_render_target(void) { return G.target; }

void cmgfx_clear(uint32_t options, uint32_t color, float depth, uint32_t stencil)
{
    cmd *c;
    (void)depth; (void)stencil;
    if (!G.ready || !(options & CMGFX_CLEAR_TARGET)) return;
    end_run();
    c = add_cmd();
    fill_state(&c->s);
    c->clear = 1; c->color = color; c->first = c->count = 0;
}

void cmgfx_set_blend_state(int32_t cs, int32_t cd, int32_t cf, int32_t as, int32_t ad, int32_t af, uint32_t factor, uint32_t channels)
{
    const blend b = { cs, cd, cf, as, ad, af, factor, channels & 15 };
    if (!memcmp(&b, &G.b, sizeof(b))) return;
    end_run();
    G.b = b;
}
void cmgfx_set_blend_opaque(void) { cmgfx_set_blend_state(0, 1, 0, 0, 1, 0, 0xffffffffu, CMGFX_WRITE_ALL); }
void cmgfx_set_blend_alpha(void) { cmgfx_set_blend_state(0, 5, 0, 0, 5, 0, 0xffffffffu, CMGFX_WRITE_ALL); }
void cmgfx_set_blend_additive(void) { cmgfx_set_blend_state(4, 0, 0, 4, 0, 0, 0xffffffffu, CMGFX_WRITE_ALL); }
void cmgfx_set_blend_nonpremultiplied(void) { cmgfx_set_blend_state(4, 5, 0, 4, 5, 0, 0xffffffffu, CMGFX_WRITE_ALL); }

void cmgfx_set_sampler_state(uint32_t unit, int32_t filter, int32_t au, int32_t av, int32_t aw, int32_t max_aniso, float bias, int32_t max_mip)
{
    const sampler_key k = { filter, au, av, filter == CMGFX_FILTER_ANISOTROPIC ? max_aniso : 1, max_mip, 0 };
    (void)aw;
    if (unit >= UNITS) return;
    if (bias != 0.0f && G.sampler[unit].bias != bias) LOG("mip LOD bias %g ignored\n", bias);
    G.sampler[unit].bias = bias;
    if (!memcmp(&k, &G.sampler[unit].k, sizeof(k))) return;
    end_run();
    G.sampler[unit].k = k;
}

void cmgfx_set_texture(uint32_t unit, cmgfx_texture *tex)
{
    if (unit >= UNITS || G.textures[unit] == tex) return;
    end_run();
    G.textures[unit] = tex_valid(tex) ? tex : NULL;
}

/* ---- programs -------------------------------------------------------------------------- */

cmgfx_program *cmgfx_program_create(const void *src, uint32_t size, int *err)
{
    cmgfx_program *p;
    int rc, len = (int)size;
    if (err) *err = CMGFX_OK;
    if (!G.ready || !src || !size) { if (err) *err = G.ready ? CMGFX_ERR_ARG : CMGFX_ERR_STATE; return NULL; }
    while (len > 0 && ((const char *)src)[len - 1] == 0) len--;
    p = calloc(1, sizeof(*p));
    rc = program_build(p, src, len);
    if (rc != CMGFX_OK) { free(p); if (err) *err = rc; return NULL; }
    return p;
}

void cmgfx_program_destroy(cmgfx_program *p)
{
    if (!p || p->magic != PROG_MAGIC || p == &G.def) return;
    submit();
    if (G.program == p) G.program = NULL;
    if (G.gl) glDeleteProgram(p->prog);
    p->magic = 0;
    free(p);
}

int32_t cmgfx_program_find_param(const cmgfx_program *pc, const char *name)
{
    cmgfx_program *p = (cmgfx_program *)pc;
    GLint loc;
    uint32_t i;
    if (!p || p->magic != PROG_MAGIC || !name) return -1;
    for (i = 0; i < p->nparams; i++) if (!strcmp(p->params[i].name, name)) return (int32_t)i;
    loc = G.gl ? glGetUniformLocation(p->prog, name) : -1;
    if (loc < 0 || p->nparams >= MAX_PARAMS) return -1;
    submit();                  /* recorded copies of the parameters have the old count */
    snprintf(p->params[p->nparams].name, sizeof(p->params[0].name), "%s", name);
    p->params[p->nparams].loc = loc;
    p->snap = -1;
    return (int32_t)p->nparams++;
}

int32_t cmgfx_program_find_sampler(const cmgfx_program *p, const char *name)
{
    int i;
    if (!p || p->magic != PROG_MAGIC || !name) return -1;
    for (i = 0; i < p->nsamplers; i++) if (!strcmp(p->sampler_name[i], name)) return p->sampler_unit[i];
    return -1;
}

void cmgfx_program_set_param(cmgfx_program *p, int32_t i, const float *v, uint32_t count)
{
    float n[4] = { 0, 0, 0, 0 };
    if (!p || p->magic != PROG_MAGIC || i < 0 || (uint32_t)i >= p->nparams || !v) return;
    memcpy(n, v, (count > 4 ? 4 : count) * sizeof(float));
    if (!memcmp(n, p->params[i].v, sizeof(n))) return;
    if (G.program == p) end_run();
    memcpy(p->params[i].v, n, sizeof(n));
    p->snap = -1;
}
void cmgfx_program_set_float(cmgfx_program *p, int32_t param, float v) { cmgfx_program_set_param(p, param, &v, 1); }

void cmgfx_set_program(cmgfx_program *p)
{
    if ((p && p->magic != PROG_MAGIC) || p == G.program) return;
    end_run();
    G.program = p == &G.def ? NULL : p;
}

/* ---- sprites ------------------------------------------------------------------------------ */

int cmgfx_sprite_begin(const float *transform)
{
    static const float identity[16] = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
    if (!G.ready || G.batch) return CMGFX_ERR_STATE;
    memcpy(G.xform, transform ? transform : identity, sizeof(G.xform));
    G.batch = 1;
    G.run_tex = NULL;
    G.run_first = F.nv / 4;
    G.rows = -1;
    return CMGFX_OK;
}

void cmgfx_sprite_end(void)
{
    if (!G.batch) return;
    end_run();
    G.batch = 0;
    G.run_tex = NULL;
}

void cmgfx_sprite_draw(cmgfx_texture *tex, float x, float y, float w, float h, float src_x, float src_y, float src_w, float src_h,
                       uint32_t color, float rotation, float origin_x, float origin_y, uint32_t effects)
{
    float c = 1.0f, s = 0.0f, x0, y0, x1, y1, iw, ih, u0, u1, v0, v1;
    vertex *v;
    if (!G.batch || !tex_valid(tex)) return;
    if (tex != G.run_tex) { end_run(); G.run_tex = tex; }
    if (rotation != 0.0f) { c = cosf(rotation); s = sinf(rotation); }
    x0 = src_w != 0.0f ? -(origin_x / src_w) * w : 0.0f; y0 = src_h != 0.0f ? -(origin_y / src_h) * h : 0.0f;
    x1 = x0 + w; y1 = y0 + h;
    iw = 1.0f / (float)tex->width; ih = 1.0f / (float)tex->height;
    u0 = src_x * iw; u1 = (src_x + src_w) * iw; v0 = src_y * ih; v1 = (src_y + src_h) * ih;
    if (effects & CMGFX_SPRITE_FLIP_H) { float t = u0; u0 = u1; u1 = t; }
    if (effects & CMGFX_SPRITE_FLIP_V) { float t = v0; v0 = v1; v1 = t; }
    F.v = grow(F.v, &F.cv, F.nv + 4, sizeof(vertex));
    v = F.v + F.nv;
    v[0] = (vertex){ x + x0 * c - y0 * s, y + x0 * s + y0 * c, u0, v0, color };
    v[1] = (vertex){ x + x1 * c - y0 * s, y + x1 * s + y0 * c, u1, v0, color };
    v[2] = (vertex){ x + x1 * c - y1 * s, y + x1 * s + y1 * c, u1, v1, color };
    v[3] = (vertex){ x + x0 * c - y1 * s, y + x0 * s + y1 * c, u0, v1, color };
    F.nv += 4;
    G.stats.sprites++;
}

void cmgfx_blit(cmgfx_texture *tex, float x, float y, float w, float h, int32_t filter)
{
    blend sb = G.b;
    sampler_key sk = G.sampler[0].k;
    cmgfx_program *sp = G.program;
    if (!tex_valid(tex) || G.batch) return;
    cmgfx_set_blend_opaque();
    cmgfx_set_sampler_state(0, filter, CMGFX_ADDRESS_CLAMP, CMGFX_ADDRESS_CLAMP, CMGFX_ADDRESS_CLAMP, 1, 0.0f, 0);
    cmgfx_set_program(NULL);
    cmgfx_sprite_begin(NULL);
    cmgfx_sprite_draw(tex, x, y, w, h, 0, 0, (float)tex->width, (float)tex->height, 0xffffffffu, 0.0f, 0, 0, 0);
    cmgfx_sprite_end();
    G.b = sb;
    G.sampler[0].k = sk;
    G.program = sp;
}

/* ---- present, readback ---------------------------------------------------------------------- */

void cmgfx_present(void)
{
    if (!G.ready) return;
    cmgfx_sprite_end();
    submit();
    if (G.gl) {
        GLint w = (GLint)G.bb_w, h = (GLint)G.bb_h;
        glBindFramebuffer(GL_READ_FRAMEBUFFER, G.bb->fbo);
        glBindFramebuffer(GL_DRAW_FRAMEBUFFER, 0);
        glDisable(GL_SCISSOR_TEST);
        glColorMask(1, 1, 1, 1);
        glBlitFramebuffer(0, 0, w, h, 0, h, w, 0, GL_COLOR_BUFFER_BIT, GL_NEAREST);   /* row 0 is the canvas' top */
        glEnable(GL_SCISSOR_TEST);
        if (G.stats.frames < 3 || G.stats.frames % 300 == 0) {
            GLenum e = glGetError();
            if (e) LOG("GL error 0x%x at frame %llu\n", e, (unsigned long long)G.stats.frames);
        }
    }
    G.stats.frames++;
    cmgfx_set_render_target(NULL);
}

int cmgfx_read_pixels(cmgfx_texture *rt, uint32_t x, uint32_t y, uint32_t w, uint32_t h, uint32_t *out)
{
    cmgfx_texture *t = rt ? rt : G.bb;
    uint32_t i;
    if (!G.ready || !G.gl || !out) return CMGFX_ERR_STATE;
    if (!tex_valid(t) || !t->is_rt || x + w > t->width || y + h > t->height) return CMGFX_ERR_ARG;
    submit();
    glBindFramebuffer(GL_FRAMEBUFFER, t->fbo);
    glReadPixels((GLint)x, (GLint)y, (GLsizei)w, (GLsizei)h, GL_RGBA, GL_UNSIGNED_BYTE, out);
    for (i = 0; i < w * h; i++) out[i] = (out[i] & 0xff00ff00u) | ((out[i] & 0xff) << 16) | ((out[i] >> 16) & 0xff);
    return CMGFX_OK;
}
int cmgfx_read_front(uint32_t x, uint32_t y, uint32_t w, uint32_t h, uint32_t *out) { return cmgfx_read_pixels(NULL, x, y, w, h, out); }
