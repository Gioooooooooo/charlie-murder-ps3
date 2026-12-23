/*
 * xna_native.c - native side of the XNA layer (see xna_native.h). Shared by the PS3 build
 * (PSL1GHT, cmgfx on the RSX), the PC build (Win32, cmgfx on OpenGL) and the web build
 * (Emscripten, cmgfx on WebGL 2: web/).
 */
#if defined(_MSC_VER) && !defined(_CRT_SECURE_NO_WARNINGS)
#define _CRT_SECURE_NO_WARNINGS
#endif
#include "xna_native.h"
#include "cmgfx.h"
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#if defined(__PPU__)
#include <unistd.h>
#include <sys/stat.h>
#include <sysutil/sysutil.h>
#include <io/pad.h>
#include <sys/file.h>
#include "xbox_pad.h"
#elif defined(_WIN32)
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <direct.h>
#else
#include <unistd.h>
#include <sys/stat.h>
#endif

/* XNA Buttons flags */
#define B_DPAD_UP 0x1u
#define B_DPAD_DOWN 0x2u
#define B_DPAD_LEFT 0x4u
#define B_DPAD_RIGHT 0x8u
#define B_START 0x10u
#define B_BACK 0x20u
#define B_LSTICK 0x40u
#define B_RSTICK 0x80u
#define B_LSHOULDER 0x100u
#define B_RSHOULDER 0x200u
#define B_A 0x1000u
#define B_B 0x2000u
#define B_X 0x4000u
#define B_Y 0x8000u
/* pseudo buttons for the automation script (never reported to the game) */
#define P_LT 0x10000000u
#define P_RT 0x20000000u
#define P_LL 0x01000000u
#define P_LR 0x02000000u
#define P_LU 0x04000000u
#define P_LD 0x08000000u

static void logf_(const char* fmt, ...);
#include <stdarg.h>

/* deepest stack use seen at the sample points (log lines, texture loads, frame ends) */
static size_t g_stack_max;
static void stack_sample(void)
{
    size_t d = cil_gc_stack_depth();
    if (d > g_stack_max) g_stack_max = d;
}

static void logf_(const char* fmt, ...)
{
    char buf[1024];
    int n;
    va_list ap;
    stack_sample();
    va_start(ap, fmt);
    n = vsnprintf(buf, sizeof(buf), fmt, ap);
    va_end(ap);
    if (n < 0) return;
    if (n >= (int)sizeof(buf)) n = (int)sizeof(buf) - 1;
    cil_platform_write(1, buf, (size_t)n);   /* stdout (the lv2 TTY on the PS3) + the run log file */
    cil_platform_flush();
}

/* ------------------------------------------------------------------ strings */

static char* utf8_of(cil_string* s)
{
    int32_t i, k = 0;
    char* p;
    if (!s) return NULL;
    p = (char*)malloc((size_t)s->length * 3 + 1);
    if (!p) return NULL;
    for (i = 0; i < s->length; i++) {
        uint32_t c = s->chars[i];
        if (c < 0x80) p[k++] = (char)c;
        else if (c < 0x800) { p[k++] = (char)(0xC0 | (c >> 6)); p[k++] = (char)(0x80 | (c & 0x3F)); }
        else { p[k++] = (char)(0xE0 | (c >> 12)); p[k++] = (char)(0x80 | ((c >> 6) & 0x3F)); p[k++] = (char)(0x80 | (c & 0x3F)); }
    }
    p[k] = 0;
    return p;
}

static void make_dir_utf8(const char* p)
{
#if defined(__PPU__)
    sysLv2FsMkdir(p, 0777);
#elif defined(_WIN32)
    _mkdir(p);
#else
    mkdir(p, 0777);
#endif
}

/* ------------------------------------------------------------------ automation */

#define MAX_SHOTS 64
#define MAX_INPUTS 1024
static struct {
    int shots[MAX_SHOTS];
    int nshots;
    int exit_frame;
    int log_every;
    struct { int from, to, period, len; uint32_t buttons; } input[MAX_INPUTS];   /* period 0: held throughout */
    int ninput;
    int frame;                 /* frame being built (input applies to it) */
    int64_t last_log_ticks;
    int last_log_frame;
    int quit;
    int vram_limit_mb;         /* vram_limit=N: cap RSX local memory for textures (cmgfx_set_local_limit) */
    int lockstep;              /* lockstep=1: exactly one Update per frame (Game.Run), runs replay exactly */
    int novsync;               /* novsync=1: present without waiting for vblank */
} A = { {0}, 0, -1, 300 };

static uint32_t button_by_name(const char* n, size_t len)
{
    static const struct { const char* n; uint32_t b; } T[] = {
        {"A", B_A}, {"B", B_B}, {"X", B_X}, {"Y", B_Y}, {"START", B_START}, {"BACK", B_BACK},
        {"LB", B_LSHOULDER}, {"RB", B_RSHOULDER}, {"LS", B_LSTICK}, {"RS", B_RSTICK},
        {"UP", B_DPAD_UP}, {"DOWN", B_DPAD_DOWN}, {"LEFT", B_DPAD_LEFT}, {"RIGHT", B_DPAD_RIGHT},
        {"LT", P_LT}, {"RT", P_RT}, {"LL", P_LL}, {"LR", P_LR}, {"LU", P_LU}, {"LD", P_LD},
    };
    size_t i;
    for (i = 0; i < sizeof(T) / sizeof(T[0]); i++)
        if (strlen(T[i].n) == len && strncmp(T[i].n, n, len) == 0) return T[i].b;
    return 0;
}

static void parse_setting(const char* key, const char* val)
{
    if (strcmp(key, "shots") == 0) {
        const char* p = val;
        while (*p && A.nshots < MAX_SHOTS) {
            A.shots[A.nshots++] = atoi(p);
            while (*p && *p != ',') p++;
            if (*p == ',') p++;
        }
    } else if (strcmp(key, "exit") == 0) {
        A.exit_frame = atoi(val);
    } else if (strcmp(key, "log_every") == 0) {
        A.log_every = atoi(val);
    } else if (strcmp(key, "vram_limit") == 0) {
        A.vram_limit_mb = atoi(val);
    } else if (strcmp(key, "lockstep") == 0) {
        A.lockstep = atoi(val);
    } else if (strcmp(key, "novsync") == 0) {
        A.novsync = atoi(val);
    } else if (strcmp(key, "trace_files") == 0) {
        cil_io_set_trace(atoi(val));
    } else if (strcmp(key, "seed") == 0) {
        cil_platform_set_random_seed(atoi(val));
        logf_("xna: automation: System.Random seed %d\n", atoi(val));
    } else if (strcmp(key, "input") == 0) {
        const char* p = val;
        while (*p && A.ninput < MAX_INPUTS) {
            int from = atoi(p), to = from, period = 0, len = 0;
            uint32_t b = 0;
            while (*p >= '0' && *p <= '9') p++;
            if (*p == '-') { p++; to = atoi(p); while (*p >= '0' && *p <= '9') p++; }
            /* from-to/period/len: held for len frames out of every period frames */
            if (*p == '/') { p++; period = atoi(p); while (*p >= '0' && *p <= '9') p++; len = 1; }
            if (*p == '/') { p++; len = atoi(p); while (*p >= '0' && *p <= '9') p++; }
            if (*p == ':') p++;
            for (;;) {
                const char* s = p;
                while (*p && *p != '+' && *p != ';' && *p != ',') p++;
                b |= button_by_name(s, (size_t)(p - s));
                if (*p == '+') { p++; continue; }
                break;
            }
            A.input[A.ninput].from = from; A.input[A.ninput].to = to; A.input[A.ninput].buttons = b;
            A.input[A.ninput].period = period; A.input[A.ninput].len = len;
            A.ninput++;
            if (*p == ';' || *p == ',') p++;
        }
    }
}

static void load_automation(void)
{
    char path[1100];
    FILE* f;
    snprintf(path, sizeof(path), "%scm_autotest.txt", cil_io_root());
    f = fopen(path, "rb");
    if (f) {
        static char line[16384];
        logf_("xna: automation settings from %s\n", path);
        while (fgets(line, sizeof(line), f)) {
            char* eq = strchr(line, '=');
            char* e;
            if (!eq || line[0] == '#') continue;
            *eq = 0;
            for (e = eq + 1 + strlen(eq + 1); e > eq + 1 && (e[-1] == '\n' || e[-1] == '\r' || e[-1] == ' '); ) *--e = 0;
            parse_setting(line, eq + 1);
        }
        fclose(f);
    }
#if !defined(__PPU__)
    {
        const char* v;
        if ((v = getenv("CM_SHOTS")) != NULL) { A.nshots = 0; parse_setting("shots", v); }
        if ((v = getenv("CM_EXIT")) != NULL) parse_setting("exit", v);
        if ((v = getenv("CM_LOG_EVERY")) != NULL) parse_setting("log_every", v);
        if ((v = getenv("CM_VRAM_LIMIT")) != NULL) parse_setting("vram_limit", v);
        if ((v = getenv("CM_LOCKSTEP")) != NULL) parse_setting("lockstep", v);
        if ((v = getenv("CM_NOVSYNC")) != NULL) parse_setting("novsync", v);
        if ((v = getenv("CM_SEED")) != NULL) parse_setting("seed", v);
        if ((v = getenv("CM_TRACE_FILES")) != NULL) parse_setting("trace_files", v);
        if ((v = getenv("CM_INPUT")) != NULL) { A.ninput = 0; parse_setting("input", v); }
    }
#endif
    if (A.nshots || A.exit_frame >= 0 || A.ninput)
        logf_("xna: automation: %d screenshot frames, exit at %d, %d input ranges\n", A.nshots, A.exit_frame, A.ninput);
    if (A.lockstep || A.novsync)
        logf_("xna: automation: lockstep %d, novsync %d\n", A.lockstep, A.novsync);
}

uint8_t xna_automation_lockstep(void) { return (uint8_t)(A.lockstep != 0); }

int32_t xna_host_loop(void)
{
#if defined(__EMSCRIPTEN__)
    return cmgfx_web_hidden() ? 2 : 1;
#else
    return 0;
#endif
}

static uint32_t scripted_buttons(void)
{
    uint32_t b = 0;
    int i;
    for (i = 0; i < A.ninput; i++)
        if (A.frame >= A.input[i].from && A.frame <= A.input[i].to &&
            (A.input[i].period <= 0 || (A.frame - A.input[i].from) % A.input[i].period < A.input[i].len))
            b |= A.input[i].buttons;
    return b;
}

static void write_bmp(const char* path, const uint32_t* px, uint32_t w, uint32_t h)
{
    FILE* f = fopen(path, "wb");
    uint32_t row = (w * 3 + 3) & ~3u, size = 54 + row * h, x, y;
    uint8_t hd[54];
    uint8_t* line;
    if (!f) { logf_("xna: cannot write %s\n", path); return; }
    memset(hd, 0, sizeof(hd));
    hd[0] = 'B'; hd[1] = 'M';
#define LE32(o, v) do { hd[o] = (uint8_t)(v); hd[o + 1] = (uint8_t)((v) >> 8); hd[o + 2] = (uint8_t)((v) >> 16); hd[o + 3] = (uint8_t)((v) >> 24); } while (0)
    LE32(2, size); LE32(10, 54u); LE32(14, 40u); LE32(18, w); LE32(22, h);
    hd[26] = 1; hd[28] = 24; LE32(34, row * h);
#undef LE32
    fwrite(hd, 1, 54, f);
    line = (uint8_t*)calloc(1, row);
    for (y = 0; y < h; y++) {
        const uint32_t* src = px + (size_t)(h - 1 - y) * w;   /* BMP rows go bottom-up */
        for (x = 0; x < w; x++) {
            uint32_t c = src[x];                              /* 0xAARRGGBB */
            line[x * 3 + 0] = (uint8_t)c;
            line[x * 3 + 1] = (uint8_t)(c >> 8);
            line[x * 3 + 2] = (uint8_t)(c >> 16);
        }
        fwrite(line, 1, row, f);
    }
    free(line);
    fclose(f);
}

static void screenshot(int frame)
{
    uint32_t w = 0, h = 0;
    uint32_t* px;
    char dir[1100], path[1200];
    cmgfx_display_size(&w, &h);
    if (!w || !h) return;
    px = (uint32_t*)malloc((size_t)w * h * 4);
    if (!px) return;
    if (cmgfx_read_front(0, 0, w, h, px) == CMGFX_OK) {
        snprintf(dir, sizeof(dir), "%sshots", cil_io_root());
        make_dir_utf8(dir);
        snprintf(path, sizeof(path), "%s/shot_%05d.bmp", dir, frame);
        write_bmp(path, px, w, h);
        logf_("xna: frame %d saved to %s (%ux%u)\n", frame, path, w, h);
    }
    free(px);
}

/* ------------------------------------------------------------------ platform */

#if defined(__PPU__)
#ifndef XNA_PS3_TITLE_DIR
#define XNA_PS3_TITLE_DIR "/dev_hdd0/game/CMUR00001/USRDIR"   /* when argv[0] is not a path */
#endif
static volatile int g_exit_requested;
static void sysutil_cb(u64 status, u64 param, void* usrdata)
{
    (void)param; (void)usrdata;
    if (status == SYSUTIL_EXIT_GAME) g_exit_requested = 1;
}
#endif

void xna_platform_init(void)
{
    static int done;
    if (done) return;
    done = 1;
#if defined(__PPU__)
    {
        /* title folder = folder of the running ELF/SELF (argv[0]), e.g. /dev_hdd0/game/<ID>/USRDIR */
        const char* a0 = cil_platform_argv(0);
        if (a0 && a0[0] == '/') {
            char root[1024];
            const char* slash = strrchr(a0, '/');
            size_t n = (size_t)(slash - a0);
            if (n >= sizeof(root)) n = sizeof(root) - 1;
            memcpy(root, a0, n);
            root[n] = 0;
            cil_io_set_root(root);
        } else {
            cil_io_set_root(XNA_PS3_TITLE_DIR);
        }
    }
    {
        char lp[1100];
        snprintf(lp, sizeof(lp), "%scm_log.txt", cil_io_root());
        cil_platform_set_log_file(lp);
    }
    /* first line of the log before anything that can fail on a console */
    logf_("xna: title folder \"%s\", main thread stack %u KB\n", cil_io_root(),
          (unsigned)(cil_platform_main_stack_size() / 1024));
    sysUtilRegisterCallback(SYSUTIL_EVENT_SLOT0, sysutil_cb, NULL);
    ioPadInit(7);
    logf_("xna: starting the Xbox pad driver\n");
    logf_("xna: Xbox pad driver -> %d\n", xbox_pad_init());   /* the game runs without it too */
#elif defined(_WIN32)
    {
        extern void xna_pc_install_crash_handler(void);
        xna_pc_install_crash_handler();
    }
#endif
#if !defined(__PPU__)
    logf_("xna: title folder \"%s\", main thread stack %u KB\n", cil_io_root(),
          (unsigned)(cil_platform_main_stack_size() / 1024));
#endif
    load_automation();
}

int64_t xna_ticks(void) { return cil_platform_ticks(); }

void xna_sleep_us(int32_t us)
{
    if (us <= 0) return;
#if defined(_WIN32)
    Sleep((DWORD)(us / 1000));
#elif defined(__EMSCRIPTEN__)
    (void)us;   /* the browser paces the frames; waiting here would only burn the time */
#else
    usleep((useconds_t)us);
#endif
}

uint8_t xna_quit_requested(void)
{
#if defined(__PPU__)
    sysUtilCheckCallback();
    if (g_exit_requested) return 1;
#endif
    return (uint8_t)(cmgfx_quit_requested() || A.quit);
}

void xna_frame_end(int32_t frame)
{
    int i;
    int64_t now = cil_platform_ticks();
    for (i = 0; i < A.nshots; i++)
        if (A.shots[i] == frame) screenshot(frame);
    if (A.log_every > 0 && frame > 0 && frame % A.log_every == 0) {
        double secs = (double)(now - A.last_log_ticks) / 1e7;
        cmgfx_stats st;
        cmgfx_get_stats(&st);
        if (A.last_log_ticks != 0 && secs > 0)
            logf_("xna: frame %d, %.1f fps, managed heap %.1f MB, %u textures %.1f MB in video memory, %u %.1f MB in main memory, stack max %u KB\n",
                  frame, (double)(frame - A.last_log_frame) / secs, (double)cil_gc_total_memory() / 1048576.0,
                  (unsigned)(st.textures_alive - st.textures_in_main), (double)st.local_bytes_in_use / 1048576.0,
                  (unsigned)st.textures_in_main, (double)st.main_bytes_in_use / 1048576.0, (unsigned)(g_stack_max / 1024));
        else
            logf_("xna: frame %d\n", frame);
        A.last_log_ticks = now;
        A.last_log_frame = frame;
    }
    if (A.exit_frame >= 0 && frame >= A.exit_frame) {
        logf_("xna: automation: exit after frame %d\n", frame);
        A.quit = 1;
    }
    A.frame = frame + 1;
}

void xna_log(cil_string* message)
{
    char* p = utf8_of(message);
    if (p) { logf_("%s\n", p); free(p); }
}

cil_string* xna_title_path(void)
{
    const char* r = cil_io_root();
    size_t n = strlen(r);
    char buf[1024];
    if (n == 0) return cil_string_from_utf8("");
    if (n >= sizeof(buf)) n = sizeof(buf) - 1;
    memcpy(buf, r, n);
    buf[n] = 0;
    if (n > 1 && (buf[n - 1] == '/' || buf[n - 1] == '\\')) buf[n - 1] = 0;
    return cil_string_from_utf8(buf);
}

cil_string* xna_save_path(void) { return cil_string_from_utf8("save"); }

void xna_make_dir(cil_string* path)
{
    char* p = cil_io_resolve((cil_string*)cil_nullchk(path));
    if (!p) return;
    make_dir_utf8(p);
    free(p);
}

/* ------------------------------------------------------------------ graphics */

static void cmgfx_log_line(const char* text) { logf_("%s", text); }

int32_t xna_gfx_init(int32_t width, int32_t height, int32_t vsync)
{
    int rc;
    cmgfx_set_log(cmgfx_log_line);   /* cmgfx's messages into the run log too (cm_log.txt on the PS3) */
    if (A.novsync) vsync = 0;
    rc = cmgfx_init_default((uint32_t)width, (uint32_t)height, (uint32_t)vsync);
    logf_("xna: cmgfx_init_default(%d, %d, vsync %d) -> %d\n", width, height, vsync, rc);
    if (rc == 0 && A.vram_limit_mb > 0) {
        cmgfx_set_local_limit((uint32_t)A.vram_limit_mb << 20);
        logf_("xna: automation: video memory for textures capped at %d MB\n", A.vram_limit_mb);
    }
    return rc;
}

void xna_gfx_clear(uint32_t options, uint32_t color, float depth, int32_t stencil)
{
    cmgfx_clear(options, color, depth, (uint32_t)stencil);
}

void xna_gfx_present(void) { cmgfx_present(); }
void xna_gfx_set_render_target(intptr_t target) { cmgfx_set_render_target((cmgfx_texture*)target); }
void xna_gfx_set_texture(uint32_t unit, intptr_t tex) { cmgfx_set_texture(unit, (cmgfx_texture*)tex); }

intptr_t xna_tex_load_rsxt(cil_array* data, int32_t size, int32_t* err)
{
    int e = 0;
    cmgfx_texture* t = cmgfx_texture_create_rsxt(CIL_ARRAY_DATA(cil_nullchk(data)), (uint32_t)size, &e);
    *err = e;
    return (intptr_t)t;
}

static uint64_t g_tex_bytes;
static int g_tex_count;

intptr_t xna_tex_load_file(cil_string* path, int32_t* width, int32_t* height, int32_t* err)
{
    char* p = cil_io_resolve((cil_string*)cil_nullchk(path));
    FILE* f;
    long n;
    void* buf;
    int e = 0;
    cmgfx_texture* t;
    *width = *height = 0;
    if (!p) { *err = CMGFX_ERR_NOMEM; return 0; }
    f = fopen(p, "rb");
    if (!f) { logf_("xna: texture not found: %s\n", p); free(p); *err = -100; return 0; }
    fseek(f, 0, SEEK_END);
    n = ftell(f);
    fseek(f, 0, SEEK_SET);
    buf = malloc((size_t)n);
    if (!buf || fread(buf, 1, (size_t)n, f) != (size_t)n) {
        if (!buf) logf_("xna: out of memory for texture %s\n", p);
        fclose(f); free(buf); free(p); *err = CMGFX_ERR_NOMEM; return 0;
    }
    fclose(f);
    t = cmgfx_texture_create_rsxt(buf, (uint32_t)n, &e);
    free(buf);
    if (!t) logf_("xna: texture %s: cmgfx error %d\n", p, e);
    else {
        cmgfx_stats st;
        g_tex_bytes += (uint64_t)n;
        g_tex_count++;
        *width = (int32_t)cmgfx_texture_width(t);
        *height = (int32_t)cmgfx_texture_height(t);
        cmgfx_get_stats(&st);
        logf_("xna: texture %s %dx%d %ld KB -> %s memory (video %.1f MB, main %.1f MB)\n",
              strncmp(p, cil_io_root(), strlen(cil_io_root())) == 0 ? p + strlen(cil_io_root()) : p, *width, *height, n / 1024,
              cmgfx_texture_in_main_memory(t) ? "main" : "video", (double)st.local_bytes_in_use / 1048576.0,
              (double)st.main_bytes_in_use / 1048576.0);
    }
    free(p);
    *err = e;
    return (intptr_t)t;
}

intptr_t xna_rt_create(int32_t width, int32_t height, int32_t* err)
{
    int e = 0;
    cmgfx_texture* t = cmgfx_render_target_create((uint32_t)width, (uint32_t)height, &e);
    *err = e;
    return (intptr_t)t;
}

void xna_tex_destroy(intptr_t tex)
{
    cmgfx_texture* t = (cmgfx_texture*)tex;
    if (!t) return;
    logf_("xna: texture %ux%u in %s memory released (Dispose / ContentManager.Unload)\n", cmgfx_texture_width(t),
          cmgfx_texture_height(t), cmgfx_texture_in_main_memory(t) ? "main" : "video");
    cmgfx_texture_destroy(t);
}
int32_t xna_tex_width(intptr_t tex) { return tex ? (int32_t)cmgfx_texture_width((cmgfx_texture*)tex) : 0; }
int32_t xna_tex_height(intptr_t tex) { return tex ? (int32_t)cmgfx_texture_height((cmgfx_texture*)tex) : 0; }

void xna_sprite_begin(cil_array* transform)
{
    cmgfx_sprite_begin(transform ? (const float*)CIL_ARRAY_DATA(transform) : NULL);
}

void xna_sprite_draw(intptr_t tex, float x, float y, float w, float h,
                     float src_x, float src_y, float src_w, float src_h,
                     uint32_t color, float rotation, float origin_x, float origin_y, int32_t effects)
{
    cmgfx_sprite_draw((cmgfx_texture*)tex, x, y, w, h, src_x, src_y, src_w, src_h, color, rotation,
                      origin_x, origin_y, (uint32_t)effects);
}

/* Effects: a translated program next to the effect's content path. The RSX backend takes a
   cgcomp fragment program image (.fpo), the PC backend a GLSL fragment shader (.glsl).
   Without one the default sprite program is used (handle 0). */
intptr_t xna_program_load(cil_string* path)
{
#if defined(__PPU__)
    static const char* ext = ".fpo";
#else
    static const char* ext = ".glsl";
#endif
    char* p = cil_io_resolve((cil_string*)cil_nullchk(path));
    char* full;
    FILE* f;
    long n;
    void* buf;
    int e = 0;
    cmgfx_program* prog;
    if (!p) return 0;
    full = (char*)malloc(strlen(p) + 8);
    strcpy(full, p);
    strcat(full, ext);
    free(p);
    f = fopen(full, "rb");
    if (!f) { logf_("xna: effect %s: no translated program, using the default sprite shader\n", full); free(full); return 0; }
    fseek(f, 0, SEEK_END);
    n = ftell(f);
    fseek(f, 0, SEEK_SET);
    buf = malloc((size_t)n + 1);
    if (!buf || fread(buf, 1, (size_t)n, f) != (size_t)n) { fclose(f); free(buf); free(full); return 0; }
    fclose(f);
    ((char*)buf)[n] = 0;
    prog = cmgfx_program_create(buf, (uint32_t)n, &e);
    free(buf);
    logf_("xna: effect %s -> %s (%d)\n", full, prog ? "loaded" : "failed", e);
    free(full);
    return (intptr_t)prog;
}

int32_t xna_program_find_param(intptr_t program, cil_string* name)
{
    char* n;
    int32_t r;
    if (!program) return -1;
    n = utf8_of(name);
    r = n ? cmgfx_program_find_param((const cmgfx_program*)program, n) : -1;
    free(n);
    return r;
}

void xna_program_set_float(intptr_t program, int32_t param, float value)
{
    if (program && param >= 0) cmgfx_program_set_float((cmgfx_program*)program, param, value);
}

void xna_program_set_vec4(intptr_t program, int32_t param, float x, float y, float z, float w)
{
    float v[4];
    if (!program || param < 0) return;
    v[0] = x; v[1] = y; v[2] = z; v[3] = w;
    cmgfx_program_set_param((cmgfx_program*)program, param, v, 4);
}

void xna_set_program(intptr_t program) { cmgfx_set_program((cmgfx_program*)program); }

/* ------------------------------------------------------------------ pads */

#if defined(__PPU__)
static padInfo g_padinfo;
static padData g_pad[4];
static uint32_t g_pad_frame = 0xFFFFFFFFu;

static void poll_pads(void)
{
    int i;
    if (g_pad_frame == (uint32_t)A.frame) return;
    g_pad_frame = (uint32_t)A.frame;
    ioPadGetInfo(&g_padinfo);
    for (i = 0; i < 4; i++) {
        padData d;
        if (!g_padinfo.status[i]) { memset(&g_pad[i], 0, sizeof(g_pad[i])); continue; }
        if (ioPadGetData(i, &d) == 0 && d.len > 0) g_pad[i] = d;   /* len 0: unchanged */
    }
}

static float axis_ps3(unsigned v, int invert)
{
    float f = ((float)v - 128.0f) / 127.0f;
    if (f > 1.0f) f = 1.0f;
    if (f < -1.0f) f = -1.0f;
    return invert ? -f : f;
}
#endif

#if defined(_WIN32)
typedef struct { WORD wButtons; BYTE bLeftTrigger, bRightTrigger; SHORT sThumbLX, sThumbLY, sThumbRX, sThumbRY; } xi_gamepad;
typedef struct { DWORD dwPacketNumber; xi_gamepad Gamepad; } xi_state;
typedef DWORD (WINAPI *xi_get_state_fn)(DWORD, xi_state*);
static xi_get_state_fn g_xi;
static int g_xi_tried;

static int key(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }
static int our_window_focused(void)
{
    DWORD pid = 0;
    HWND h = GetForegroundWindow();
    if (!h) return 0;
    GetWindowThreadProcessId(h, &pid);
    return pid == GetCurrentProcessId();
}
#endif

int32_t xna_pad_get(int32_t index, uint32_t* buttons, float* lx, float* ly, float* rx, float* ry,
                    float* lt, float* rt)
{
    uint32_t b = 0;
    int connected = 0;
    *lx = *ly = *rx = *ry = *lt = *rt = 0.0f;
#if defined(__PPU__)
    if (index >= 0 && index < 4) {
        poll_pads();
        if (g_padinfo.status[index]) {
            const padData* d = &g_pad[index];
            connected = 1;
            if (d->BTN_CROSS) b |= B_A;
            if (d->BTN_CIRCLE) b |= B_B;
            if (d->BTN_SQUARE) b |= B_X;
            if (d->BTN_TRIANGLE) b |= B_Y;
            if (d->BTN_START) b |= B_START;
            if (d->BTN_SELECT) b |= B_BACK;
            if (d->BTN_L1) b |= B_LSHOULDER;
            if (d->BTN_R1) b |= B_RSHOULDER;
            if (d->BTN_L3) b |= B_LSTICK;
            if (d->BTN_R3) b |= B_RSTICK;
            if (d->BTN_UP) b |= B_DPAD_UP;
            if (d->BTN_DOWN) b |= B_DPAD_DOWN;
            if (d->BTN_LEFT) b |= B_DPAD_LEFT;
            if (d->BTN_RIGHT) b |= B_DPAD_RIGHT;
            if (d->BTN_L2) *lt = 1.0f;
            if (d->BTN_R2) *rt = 1.0f;
            if (d->len > 0) {
                *lx = axis_ps3(d->ANA_L_H, 0);
                *ly = axis_ps3(d->ANA_L_V, 1);    /* PS3: down = 255; XNA: up = +1 */
                *rx = axis_ps3(d->ANA_R_H, 0);
                *ry = axis_ps3(d->ANA_R_V, 1);
            }
        }
    }
#elif defined(_WIN32)
    if (!g_xi_tried) {
        HMODULE m = LoadLibraryA("xinput1_4.dll");
        if (!m) m = LoadLibraryA("xinput9_1_0.dll");
        if (m) g_xi = (xi_get_state_fn)(void*)GetProcAddress(m, "XInputGetState");
        g_xi_tried = 1;
    }
    if (g_xi && index >= 0 && index < 4) {
        xi_state s;
        if (g_xi((DWORD)index, &s) == 0) {
            WORD w = s.Gamepad.wButtons;
            connected = 1;
            /* XINPUT_GAMEPAD_* bits: up 1, down 2, left 4, right 8, start 0x10, back 0x20,
               thumbs 0x40/0x80, shoulders 0x100/0x200, A 0x1000, B 0x2000, X 0x4000, Y 0x8000:
               the same values as XNA's Buttons. */
            b |= (uint32_t)w & 0xF3FFu;
            *lx = s.Gamepad.sThumbLX / 32767.0f; *ly = s.Gamepad.sThumbLY / 32767.0f;
            *rx = s.Gamepad.sThumbRX / 32767.0f; *ry = s.Gamepad.sThumbRY / 32767.0f;
            *lt = s.Gamepad.bLeftTrigger / 255.0f; *rt = s.Gamepad.bRightTrigger / 255.0f;
        }
    }
    if (index == 0) {
        connected = 1;   /* the keyboard is pad 1 */
        if (our_window_focused()) {
            if (key(VK_RETURN)) b |= B_START;
            if (key(VK_ESCAPE) || key(VK_BACK)) b |= B_BACK;
            if (key('Z') || key(VK_SPACE)) b |= B_A;
            if (key('X')) b |= B_B;
            if (key('C')) b |= B_X;
            if (key('V')) b |= B_Y;
            if (key('Q')) b |= B_LSHOULDER;
            if (key('E')) b |= B_RSHOULDER;
            if (key(VK_UP)) { b |= B_DPAD_UP; *ly = 1.0f; }
            if (key(VK_DOWN)) { b |= B_DPAD_DOWN; *ly = -1.0f; }
            if (key(VK_LEFT)) { b |= B_DPAD_LEFT; *lx = -1.0f; }
            if (key(VK_RIGHT)) { b |= B_DPAD_RIGHT; *lx = 1.0f; }
            if (key('1')) *lt = 1.0f;
            if (key('3')) *rt = 1.0f;
        }
    }
#elif defined(__EMSCRIPTEN__)
    {
        float a[6] = { 0, 0, 0, 0, 0, 0 };
        connected = xna_web_pad(index, &b, a);
        *lx = a[0]; *ly = a[1]; *rx = a[2]; *ry = a[3]; *lt = a[4]; *rt = a[5];
    }
#endif
    if (index == 0) {
        uint32_t s = scripted_buttons();
        if (s) {
            connected = 1;
            b |= s & 0x0000FFFFu;
            if (s & P_LT) *lt = 1.0f;
            if (s & P_RT) *rt = 1.0f;
            if (s & P_LL) *lx = -1.0f;
            if (s & P_LR) *lx = 1.0f;
            if (s & P_LU) *ly = 1.0f;
            if (s & P_LD) *ly = -1.0f;
        }
    }
    if (index == 0) {
        static uint32_t last = 0;
        if (b != last) { logf_("xna: pad 0 buttons 0x%04x at frame %d\n", b, A.frame); last = b; }
    }
    *buttons = b;
    return connected;
}

void xna_pad_vibrate(int32_t index, float left, float right) { (void)index; (void)left; (void)right; }
