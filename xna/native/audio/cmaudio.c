/*
 * cmaudio.c - XACT runtime + software mixer (all targets). See cmaudio.h and docs/AUDIO.md.
 *
 * Threads: the game thread calls the cmaudio_* API; the output thread (cmaudio_ps3.c /
 * cmaudio_pc.c) calls cma_render() for every 256-frame block; the stream thread reads the
 * streamed wave banks into per-voice rings. One lock (cma_lock) protects all engine state;
 * the output and stream threads never allocate memory or log. In a browser there are no threads:
 * web/cmaudio_web.c does both after every frame.
 *
 * Ogg Vorbis waves (streamed banks only): the stream thread decodes them with stb_vorbis (pushdata
 * API, in memory reserved when the bank is loaded) into ring slots of 1024 frames of 16-bit PCM.
 * The decoder runs on sequentially; a loop reopens it at the start of the file.
 */
#if defined(_MSC_VER) && !defined(_CRT_SECURE_NO_WARNINGS)
#define _CRT_SECURE_NO_WARNINGS
#endif
#include "cmaudio.h"
#include "cmaudio_platform.h"
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <stdarg.h>
#include <math.h>
#define STB_VORBIS_HEADER_ONLY
#include "stb_vorbis.c"

#define CMA_MAX_CUES 256
#define CMA_MAX_VOICES 64
#define CMA_MAX_STREAMS 12
#define CMA_STREAM_SLOTS 24        /* ring slots per stream (one codec block each) */
#define CMA_SLOT_BYTES 4096        /* largest block: PCM16 stereo, 1024 frames */
#define CMA_MAX_FPB 4096           /* frames per block (IMA mono, 2 KB blocks: 4089) */
#define CMA_MAX_TRACKS 8
#define CMA_MAX_BANKS 8
#define CMA_PRIME_BLOCKS 4         /* stream blocks read before a streamed voice starts */
#define CMA_READ_BLOCKS 8          /* stream blocks per file read */

#define CODEC_PCM16BE 1
#define CODEC_IMA 2
#define CODEC_VORBIS 4              /* Ogg Vorbis file, streamed banks only */
#define VORBIS_FPB 1024             /* frames per decoded block */
#define VORBIS_ARENA (384 * 1024)   /* stb_vorbis's memory per stream */
#define VORBIS_IN (64 * 1024)       /* compressed input buffer per stream */

/* ======================================================================== utilities */

static void cma_log(const char* fmt, ...)
{
    char buf[1024];
    int n;
    va_list ap;
    va_start(ap, fmt);
    n = vsnprintf(buf, sizeof(buf), fmt, ap);
    va_end(ap);
    if (n < 0) return;
    if (n >= (int)sizeof(buf)) n = (int)sizeof(buf) - 1;
    cil_platform_write(1, buf, (size_t)n);
    cil_platform_flush();
}

static uint32_t be32(const uint8_t* p) { return ((uint32_t)p[0] << 24) | ((uint32_t)p[1] << 16) | ((uint32_t)p[2] << 8) | p[3]; }
static uint16_t be16(const uint8_t* p) { return (uint16_t)((p[0] << 8) | p[1]); }
static float bef(const uint8_t* p) { uint32_t u = be32(p); float f; memcpy(&f, &u, 4); return f; }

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

static int str_eq(cil_string* s, const char* c)
{
    int32_t i;
    if (!s || !c) return 0;
    for (i = 0; i < s->length; i++)
        if (c[i] == 0 || s->chars[i] != (uint8_t)c[i]) return 0;
    return c[i] == 0;
}

static int str_ieq(cil_string* s, const char* c)
{
    int32_t i;
    if (!s || !c) return 0;
    for (i = 0; i < s->length; i++) {
        uint32_t a = s->chars[i], b = (uint8_t)c[i];
        if (b == 0) return 0;
        if (a >= 'A' && a <= 'Z') a += 32;
        if (b >= 'A' && b <= 'Z') b += 32;
        if (a != b) return 0;
    }
    return c[i] == 0;
}

static uint32_t fnv_bytes(const char* s) { uint32_t h = 2166136261u; while (*s) { h ^= (uint8_t)*s++; h *= 16777619u; } return h; }
static uint32_t fnv_cil(cil_string* s)
{
    uint32_t h = 2166136261u;
    int32_t i;
    for (i = 0; i < s->length; i++) { h ^= (uint8_t)(s->chars[i] & 0xFF); h *= 16777619u; }
    return h;
}

/* resolve a game path ("Content/sfx/fx.xwb") and swap the XACT extension for ours */
static char* runtime_path(cil_string* path, const char* ext)
{
    char* p = path ? cil_io_resolve(path) : NULL;
    char* out;
    char* dot;
    size_t n;
    if (!p) return NULL;
    dot = strrchr(p, '.');
    if (dot && !strchr(dot, '/') && !strchr(dot, '\\')) *dot = 0;
    n = strlen(p) + strlen(ext) + 1;
    out = (char*)malloc(n);
    if (out) snprintf(out, n, "%s%s", p, ext);
    free(p);
    return out;
}

static uint8_t* read_whole(const char* path, size_t* size)
{
    cma_file* f = cma_file_open(path);
    int64_t n;
    uint8_t* buf;
    if (!f) return NULL;
    n = cma_file_size(f);
    if (n <= 0) { cma_file_close(f); return NULL; }
    buf = (uint8_t*)malloc((size_t)n + 1);
    if (buf && cma_file_read_at(f, 0, buf, (uint32_t)n) != n) { free(buf); buf = NULL; }
    cma_file_close(f);
    if (buf) { buf[n] = 0; *size = (size_t)n; }
    return buf;
}

static float db_cb_to_gain(float cb) { return cb <= -9600.0f ? 0.0f : powf(10.0f, cb / 2000.0f); }

/* ======================================================================== data */

typedef struct {
    char name[32];
    int parent;                 /* -1: none */
    int max_instances, behavior, fade_in_ms, fade_out_ms;
    float base;                 /* gain of the authored category volume */
    float user;                 /* AudioCategory.SetVolume */
    int paused;
} cma_category;

typedef struct { char name[32]; int flags; float init, minv, maxv, value; } cma_variable;
typedef struct { int variable, parameter, npoints; float x[16], y[16]; int type[16]; } cma_curve;

typedef struct {
    uint8_t codec, channels;
    uint16_t block_align;
    uint32_t rate, frames, fpb, offset, size, nblocks;
} cma_wave;

typedef struct cma_wavebank {
    char name[32];
    int streamed, nwaves;
    cma_wave* waves;
    uint8_t* data;              /* in-memory bank: the data section */
    size_t data_size;
    cma_file* file;             /* streamed bank */
    uint64_t data_offset;
} cma_wavebank;

typedef struct {
    const char* name;
    int32_t sound;              /* -1: variation table */
    uint32_t first;
    uint16_t count;
    uint8_t vtype, var_type;
    int16_t variable;
    uint8_t limit, behavior;
    uint16_t fade_in, fade_out;
    int logged, last;
} cma_cuedef;

typedef struct { uint32_t sound; float wmin, wmax; } cma_ventry;
typedef struct { uint16_t category; int16_t volume_cb, pitch; uint8_t priority, ntracks; uint32_t first_track, first_rpc; uint16_t nrpc; } cma_sound;
typedef struct { int16_t volume_cb; uint8_t filter_type, filter_q; uint16_t filter_freq, nevents; uint32_t first_event, first_rpc; uint16_t nrpc; } cma_track;
typedef struct {
    uint8_t type, loop_count, var_type, flags;
    uint32_t time_ms;
    uint16_t random_ms, nwaves;
    uint32_t first_wave;
    uint16_t var_flags;
    int16_t min_pitch, max_pitch, min_vol, max_vol;
    float min_freq, max_freq, min_q, max_q;
} cma_event;
typedef struct { uint8_t bank, weight; uint16_t index; } cma_waveref;

typedef struct cma_soundbank {
    char name[32];
    int nwb;
    char wbname[CMA_MAX_BANKS][32];
    cma_wavebank* wb[CMA_MAX_BANKS];
    int ncues, nsounds, ntracks, nevents, nwaves, nvent, nrpc;
    cma_cuedef* cues;
    cma_ventry* vent;
    cma_sound* sounds;
    cma_track* tracks;
    cma_event* events;
    cma_waveref* waves;
    uint16_t* rpc;
    char* strings;
    int* hash;
    uint32_t hash_mask;
} cma_soundbank;

enum { CS_FREE = 0, CS_PLAYING, CS_STOPPING };
typedef struct {
    int state, paused;
    uint32_t gen;
    cma_soundbank* sb;
    int cue, sound;
    uint32_t serial;
    uint32_t elapsed;           /* output frames while playing (not paused) */
    float fade, fade_step;      /* gain and its change per frame */
    int next_event[CMA_MAX_TRACKS];
    uint32_t due[CMA_MAX_TRACKS];
    int voices;
} cma_cue;

enum { VS_FREE = 0, VS_PENDING, VS_PLAYING };
typedef struct {
    int state;
    int cue, track;
    cma_wavebank* wb;
    const cma_wave* w;
    int stream;                 /* -1: in memory */
    uint32_t group;
    uint32_t block;             /* in memory: next block */
    int loops_left;             /* 255: forever */
    int tail;                   /* the closing zero frame was appended */
    int n;                      /* frames after the history frame */
    double pos;                 /* position in buf, frame 0 = history */
    float var_pitch, var_vol_cb;
    float gain;                 /* gain at the end of the last block */
    float lp[2], bp[2];         /* state-variable filter */
    int16_t buf[(CMA_MAX_FPB + 2) * 2];
} cma_voice;

typedef struct {
    int used;
    uint32_t gen;
    cma_wavebank* wb;
    const cma_wave* w;
    uint32_t next_block;        /* reader: next wave block */
    int loops_left;             /* reader */
    int eof;                    /* reader: nothing after what is in the ring */
    uint32_t wr, rd;            /* blocks written / consumed */
    uint32_t slot_block[CMA_STREAM_SLOTS];
    uint8_t data[CMA_STREAM_SLOTS * CMA_SLOT_BYTES];
} cma_stream;

static struct {
    int ready;
    int ncat, nvar, ncurve;
    cma_category cat[32];
    cma_variable var[32];
    cma_curve curve[32];
    int nwb, nsb;
    cma_wavebank* wb[CMA_MAX_BANKS];
    cma_soundbank* sb[CMA_MAX_BANKS];
    uint32_t serial, gen, group_open, updates, rng;
    volatile int quit;
    /* settings */
    int enabled, null_device, log_cues, log_every, filters;
    float master;
    char dump[1024];
    /* statistics (since start / since the last log line) */
    uint64_t blocks;
    double sumsq;
    uint64_t nsamples;
    float peak;
    int peak_voices;
    uint32_t voice_fail, cue_fail, cue_plays, stream_underruns, stream_errors;
    int64_t render_us;
    uint32_t render_blocks;
} E;

static cma_cue g_cues[CMA_MAX_CUES];
static cma_voice g_voices[CMA_MAX_VOICES];
static cma_stream g_streams[CMA_MAX_STREAMS];
static uint8_t* g_vmem[CMA_MAX_STREAMS];   /* Vorbis arena + input buffer per stream */
static float g_catgain[32];
static int g_catpaused[32];

static uint32_t rnd(void) { uint32_t x = E.rng; x ^= x << 13; x ^= x >> 17; x ^= x << 5; E.rng = x; return x; }
static float rndf(void) { return (float)(rnd() >> 8) * (1.0f / 16777216.0f); }

/* ======================================================================== settings */

static void apply_setting(const char* k, const char* v)
{
    if (strcmp(k, "audio") == 0) E.enabled = atoi(v) != 0;
    else if (strcmp(k, "audio_device") == 0) E.null_device = strcmp(v, "null") == 0;
    else if (strcmp(k, "audio_dump") == 0) snprintf(E.dump, sizeof(E.dump), "%s", v);
    else if (strcmp(k, "audio_log_cues") == 0) E.log_cues = atoi(v);
    else if (strcmp(k, "audio_log_every") == 0) E.log_every = atoi(v);
    else if (strcmp(k, "audio_filters") == 0) E.filters = atoi(v) != 0;
    else if (strcmp(k, "audio_volume") == 0) E.master = (float)atof(v);
}

static void load_settings(void)
{
    static const char* keys[] = { "audio", "audio_device", "audio_dump", "audio_log_cues", "audio_log_every",
                                  "audio_filters", "audio_volume" };
    char path[1100], line[1200];
    FILE* f;
    size_t i;
    E.enabled = 1; E.log_cues = 1; E.log_every = 300; E.filters = 1; E.master = 1.0f; E.rng = 0x2545F491u;
    snprintf(path, sizeof(path), "%scm_autotest.txt", cil_io_root());
    f = fopen(path, "rb");
    if (f) {
        while (fgets(line, sizeof(line), f)) {
            char* eq = strchr(line, '=');
            char* e;
            if (!eq || line[0] == '#' || strncmp(line, "audio", 5) != 0) continue;
            *eq = 0;
            for (e = eq + 1 + strlen(eq + 1); e > eq + 1 && (e[-1] == '\n' || e[-1] == '\r' || e[-1] == ' '); ) *--e = 0;
            apply_setting(line, eq + 1);
        }
        fclose(f);
    }
    for (i = 0; i < sizeof(keys) / sizeof(keys[0]); i++) {
        char env[64];
        const char* v;
        size_t j;
        snprintf(env, sizeof(env), "CM_%s", keys[i]);
        for (j = 3; env[j]; j++) if (env[j] >= 'a' && env[j] <= 'z') env[j] = (char)(env[j] - 32);
        v = cil_platform_getenv(env);
        if (v && *v) apply_setting(keys[i], v);
    }
    if (E.dump[0] && E.dump[0] != '/' && !(E.dump[0] && E.dump[1] == ':')) {
        char tmp[1024];
        snprintf(tmp, sizeof(tmp), "%s", E.dump);
        snprintf(E.dump, sizeof(E.dump), "%s%s", cil_io_root(), tmp);
    }
}

/* ======================================================================== WAV dump (PC) */

static FILE* g_dump;
static uint32_t g_dump_frames;

static void dump_header(void)
{
    uint8_t h[44];
    uint32_t data = g_dump_frames * 4;
#define LE32(o, v) do { h[o] = (uint8_t)(v); h[o + 1] = (uint8_t)((v) >> 8); h[o + 2] = (uint8_t)((v) >> 16); h[o + 3] = (uint8_t)((v) >> 24); } while (0)
    memcpy(h, "RIFF", 4); LE32(4, 36 + data); memcpy(h + 8, "WAVEfmt ", 8); LE32(16, 16u);
    h[20] = 1; h[21] = 0; h[22] = 2; h[23] = 0; LE32(24, (uint32_t)CMA_RATE); LE32(28, (uint32_t)CMA_RATE * 4);
    h[32] = 4; h[33] = 0; h[34] = 16; h[35] = 0; memcpy(h + 36, "data", 4); LE32(40, data);
#undef LE32
    fseek(g_dump, 0, SEEK_SET);
    fwrite(h, 1, 44, g_dump);
    fseek(g_dump, 0, SEEK_END);
}

/* ======================================================================== loading */

static int load_settings_file(const char* path)
{
    size_t size = 0;
    uint8_t* d = read_whole(path, &size);
    uint32_t ncat, nvar, ncurve, npts, strsize;
    const uint8_t *p, *pts, *strs;
    uint32_t i, j;
    if (!d) { cma_log("audio: cannot read %s\n", path); return -1; }
    if (size < 32 || memcmp(d, "CMGS", 4) != 0 || be32(d + 4) != 1) { cma_log("audio: %s: not a CMGS v1 file\n", path); free(d); return -1; }
    ncat = be32(d + 8); nvar = be32(d + 12); ncurve = be32(d + 16); npts = be32(d + 20); strsize = be32(d + 24);
    if (ncat > 32 || nvar > 32 || ncurve > 32 || 32 + ncat * 16 + nvar * 20 + ncurve * 12 + npts * 12 + strsize > size) {
        cma_log("audio: %s: bad table sizes\n", path); free(d); return -1;
    }
    p = d + 32;
    strs = p + ncat * 16 + nvar * 20 + ncurve * 12 + npts * 12;
    for (i = 0; i < ncat; i++, p += 16) {
        cma_category* c = &E.cat[i];
        uint16_t parent = be16(p + 4);
        snprintf(c->name, sizeof(c->name), "%s", (const char*)strs + be32(p));
        c->parent = parent == 0xFFFF || parent >= ncat ? -1 : parent;
        c->max_instances = p[6]; c->behavior = p[7];
        c->fade_in_ms = be16(p + 8); c->fade_out_ms = be16(p + 10);
        c->base = db_cb_to_gain((float)(int16_t)be16(p + 12));
        c->user = 1.0f;
        c->paused = 0;
    }
    for (i = 0; i < nvar; i++, p += 20) {
        cma_variable* v = &E.var[i];
        snprintf(v->name, sizeof(v->name), "%s", (const char*)strs + be32(p));
        v->flags = p[4]; v->init = bef(p + 8); v->minv = bef(p + 12); v->maxv = bef(p + 16); v->value = v->init;
    }
    pts = p + ncurve * 12;
    for (i = 0; i < ncurve; i++, p += 12) {
        cma_curve* c = &E.curve[i];
        uint32_t first = be32(p + 4), n = be16(p + 8);
        c->variable = be16(p); c->parameter = be16(p + 2);
        c->npoints = n > 16 ? 16 : (int)n;
        for (j = 0; j < (uint32_t)c->npoints && first + j < npts; j++) {
            const uint8_t* q = pts + (first + j) * 12;
            c->x[j] = bef(q); c->y[j] = bef(q + 4); c->type[j] = (int)be32(q + 8);
        }
    }
    E.ncat = (int)ncat; E.nvar = (int)nvar; E.ncurve = (int)ncurve;
    free(d);
    return 0;
}

static void stream_thread(void* arg);
static void cma_shutdown(void);

intptr_t cmaudio_engine_create(cil_string* settings_path)
{
    char* path;
    char desc[256];
    if (E.ready) return 1;
    load_settings();
    if (!E.enabled) { cma_log("audio: disabled (audio=0)\n"); return 0; }
    path = runtime_path(settings_path, ".cmgs");
    if (!path || load_settings_file(path) != 0) {
        cma_log("audio: no converted XACT project (%s); sound is off\n", path ? path : "?");
        free(path);
        return 0;
    }
    if (cma_lock_init() != 0) { cma_log("audio: lock creation failed\n"); free(path); return 0; }
    E.ready = 1;
    cma_log("audio: settings %s: %d categories, %d variables, %d RPC curves\n", path, E.ncat, E.nvar, E.ncurve);
    free(path);
#if !defined(__PPU__)
    if (E.dump[0]) {
        g_dump = fopen(E.dump, "wb");
        if (g_dump) { dump_header(); cma_log("audio: writing the mix to %s\n", E.dump); }
        else cma_log("audio: cannot write %s\n", E.dump);
    }
#endif
    if (cma_thread_start(stream_thread, NULL, "cm_stream", 0) != 0) cma_log("audio: stream thread failed\n");
    if (cma_device_open(E.null_device, desc, sizeof(desc)) != 0) {
        cma_log("audio: no output device (%s); mixing without output\n", desc);
        if (cma_device_open(1, desc, sizeof(desc)) != 0) cma_log("audio: null device failed\n");
    }
    cma_log("audio: output %s, %d Hz, %d-frame blocks\n", desc, CMA_RATE, CMA_BLOCK);
    atexit(cma_shutdown);
    return 1;
}

static int wave_valid(const cma_wave* w, int streamed)
{
    if (w->channels < 1 || w->channels > 2) return 0;
    if (w->codec == CODEC_VORBIS)
        return streamed && w->fpb == VORBIS_FPB && w->block_align == VORBIS_FPB * 2 * w->channels && w->size > 0;
    return (w->codec == CODEC_IMA || w->codec == CODEC_PCM16BE) && w->fpb > 0 && w->fpb <= CMA_MAX_FPB &&
           w->block_align > 0 && w->block_align <= CMA_SLOT_BYTES && (uint64_t)w->nblocks * w->block_align <= w->size;
}

/* For every stream at once: the threads that start and fill streams must not allocate. */
static int vorbis_reserve(void)
{
    int i;
    for (i = 0; i < CMA_MAX_STREAMS; i++)
        if (!g_vmem[i] && !(g_vmem[i] = (uint8_t*)malloc(VORBIS_ARENA + VORBIS_IN))) return -1;
    return 0;
}

intptr_t cmaudio_wavebank_create(intptr_t engine, cil_string* gpath, int32_t streaming)
{
    char* path;
    cma_file* f;
    uint8_t head[64];
    uint8_t* table = NULL;
    cma_wavebank* wb = NULL;
    uint32_t n, flags, data_off, i;
    int64_t fsize;
    size_t mem = 0;
    if (!E.ready || !engine) return 0;
    path = runtime_path(gpath, ".cmwb");
    if (!path) return 0;
    f = cma_file_open(path);
    if (!f) { cma_log("audio: cannot open %s\n", path); free(path); return 0; }
    fsize = cma_file_size(f);
    if (cma_file_read_at(f, 0, head, 64) != 64 || memcmp(head, "CMWB", 4) != 0 || be32(head + 4) != 1) {
        cma_log("audio: %s: not a CMWB v1 file\n", path); goto fail;
    }
    flags = be32(head + 8); n = be32(head + 12); data_off = be32(head + 16);
    if (n == 0 || n > 65535 || data_off > fsize) { cma_log("audio: %s: bad header\n", path); goto fail; }
    table = (uint8_t*)malloc((size_t)n * 32);
    wb = (cma_wavebank*)calloc(1, sizeof(*wb));
    if (!table || !wb || cma_file_read_at(f, 64, table, n * 32) != (int64_t)n * 32) goto fail;
    wb->waves = (cma_wave*)calloc(n, sizeof(cma_wave));
    if (!wb->waves) goto fail;
    memcpy(wb->name, head + 20, 31);
    wb->nwaves = (int)n;
    wb->streamed = (flags & 1) != 0;
    wb->data_offset = data_off;
    for (i = 0; i < n; i++) {
        const uint8_t* t = table + i * 32;
        cma_wave* w = &wb->waves[i];
        w->codec = t[0]; w->channels = t[1]; w->block_align = be16(t + 2);
        w->rate = be32(t + 4); w->frames = be32(t + 8); w->fpb = be32(t + 12);
        w->offset = be32(t + 16); w->size = be32(t + 20);
        w->nblocks = w->fpb ? (w->frames + w->fpb - 1) / w->fpb : 0;
        if (!wave_valid(w, wb->streamed) || data_off + (uint64_t)w->offset + w->size > (uint64_t)fsize) {
            cma_log("audio: %s: wave %u unusable (codec %u, %u ch, %u frames)\n", path, i, w->codec, w->channels, w->frames);
            w->frames = 0; w->nblocks = 0;
        }
    }
    for (i = 0; i < n && wb->waves[i].codec != CODEC_VORBIS; i++) { }
    if (i < n && wb->streamed && vorbis_reserve() != 0) {
        cma_log("audio: %s: no memory for the Vorbis decoder\n", path);
        goto fail;
    }
    if (wb->streamed) {
        wb->file = f;
        f = NULL;
    } else {
        mem = (size_t)(fsize - data_off);
        wb->data = (uint8_t*)malloc(mem ? mem : 1);
        if (!wb->data || cma_file_read_at(f, data_off, wb->data, (uint32_t)mem) != (int64_t)mem) {
            cma_log("audio: %s: cannot load %u bytes\n", path, (unsigned)mem);
            goto fail;
        }
        wb->data_size = mem;
        cma_file_close(f);
        f = NULL;
    }
    free(table);
    cma_lock();
    if (E.nwb < CMA_MAX_BANKS) E.wb[E.nwb++] = wb;
    cma_unlock();
    cma_log("audio: wave bank %s: %u waves, %s%s, %.1f MB in memory\n", wb->name, n,
            wb->streamed ? "streamed from disk" : "in memory", streaming && !wb->streamed ? " (XACT streaming bank)" : "",
            (double)mem / 1048576.0);
    free(path);
    return (intptr_t)wb;
fail:
    if (f) cma_file_close(f);
    free(table);
    if (wb) { free(wb->waves); free(wb->data); free(wb); }
    free(path);
    return 0;
}

static cma_wavebank* find_wavebank(const char* name)
{
    int i;
    for (i = 0; i < E.nwb; i++)
        if (strcmp(E.wb[i]->name, name) == 0) return E.wb[i];
    return NULL;
}

intptr_t cmaudio_soundbank_create(intptr_t engine, cil_string* gpath)
{
    char* path;
    size_t size = 0;
    uint8_t* d;
    cma_soundbank* sb;
    const uint8_t* p;
    uint32_t nwb, ncue, nsnd, ntrk, nev, nwave, nvent, nrpc, strsize, name_off, i;
    uint64_t need;                                          /* size_t has 32 bits in a browser: a damaged count would wrap */
    if (!E.ready || !engine) return 0;
    path = runtime_path(gpath, ".cmsb");
    d = path ? read_whole(path, &size) : NULL;
    if (!d) { cma_log("audio: cannot read %s\n", path ? path : "?"); free(path); return 0; }
    if (size < 52 || memcmp(d, "CMSB", 4) != 0 || be32(d + 4) != 1) { cma_log("audio: %s: not a CMSB v1 file\n", path); free(d); free(path); return 0; }
    nwb = be32(d + 8); ncue = be32(d + 12); nsnd = be32(d + 16); ntrk = be32(d + 20); nev = be32(d + 24);
    nwave = be32(d + 28); nvent = be32(d + 32); nrpc = be32(d + 36); strsize = be32(d + 40); name_off = be32(d + 44);
    need = 52 + (uint64_t)nwb * 4 + (uint64_t)ncue * 24 + (uint64_t)nvent * 12 + (uint64_t)nsnd * 20 + (uint64_t)ntrk * 20 +
           (uint64_t)nev * 44 + (uint64_t)nwave * 4 + (uint64_t)nrpc * 2 + strsize;
    if (nwb > CMA_MAX_BANKS || need > size) { cma_log("audio: %s: bad table sizes\n", path); free(d); free(path); return 0; }
    sb = (cma_soundbank*)calloc(1, sizeof(*sb));
    sb->ncues = (int)ncue; sb->nsounds = (int)nsnd; sb->ntracks = (int)ntrk; sb->nevents = (int)nev;
    sb->nwaves = (int)nwave; sb->nvent = (int)nvent; sb->nrpc = (int)nrpc; sb->nwb = (int)nwb;
    sb->cues = (cma_cuedef*)calloc(ncue + 1, sizeof(cma_cuedef));
    sb->vent = (cma_ventry*)calloc(nvent + 1, sizeof(cma_ventry));
    sb->sounds = (cma_sound*)calloc(nsnd + 1, sizeof(cma_sound));
    sb->tracks = (cma_track*)calloc(ntrk + 1, sizeof(cma_track));
    sb->events = (cma_event*)calloc(nev + 1, sizeof(cma_event));
    sb->waves = (cma_waveref*)calloc(nwave + 1, sizeof(cma_waveref));
    sb->rpc = (uint16_t*)calloc(nrpc + 1, sizeof(uint16_t));
    sb->strings = (char*)malloc(strsize + 1);
    p = d + 52;
    {
        const uint8_t* strs = d + need - strsize;
        memcpy(sb->strings, strs, strsize);
        sb->strings[strsize] = 0;
    }
    snprintf(sb->name, sizeof(sb->name), "%s", sb->strings + name_off);
    for (i = 0; i < nwb; i++, p += 4) snprintf(sb->wbname[i], 32, "%s", sb->strings + be32(p));
    for (i = 0; i < ncue; i++, p += 24) {
        cma_cuedef* c = &sb->cues[i];
        c->name = sb->strings + be32(p);
        c->sound = (int32_t)be32(p + 4); c->first = be32(p + 8); c->count = be16(p + 12);
        c->vtype = p[14]; c->var_type = p[15]; c->variable = (int16_t)be16(p + 16);
        c->limit = p[18]; c->behavior = p[19]; c->fade_in = be16(p + 20); c->fade_out = be16(p + 22);
        c->last = -1;
    }
    for (i = 0; i < nvent; i++, p += 12) { sb->vent[i].sound = be32(p); sb->vent[i].wmin = bef(p + 4); sb->vent[i].wmax = bef(p + 8); }
    for (i = 0; i < nsnd; i++, p += 20) {
        cma_sound* s = &sb->sounds[i];
        s->category = be16(p); s->volume_cb = (int16_t)be16(p + 2); s->pitch = (int16_t)be16(p + 4);
        s->priority = p[6]; s->ntracks = p[7]; s->first_track = be32(p + 8); s->first_rpc = be32(p + 12); s->nrpc = be16(p + 16);
    }
    for (i = 0; i < ntrk; i++, p += 20) {
        cma_track* t = &sb->tracks[i];
        t->volume_cb = (int16_t)be16(p); t->filter_type = p[2]; t->filter_q = p[3]; t->filter_freq = be16(p + 4);
        t->nevents = be16(p + 6); t->first_event = be32(p + 8); t->first_rpc = be32(p + 12); t->nrpc = be16(p + 16);
    }
    for (i = 0; i < nev; i++, p += 44) {
        cma_event* e = &sb->events[i];
        e->type = p[0]; e->loop_count = p[1]; e->var_type = p[2]; e->flags = p[3];
        e->time_ms = be32(p + 4); e->random_ms = be16(p + 8); e->nwaves = be16(p + 10); e->first_wave = be32(p + 12);
        e->var_flags = be16(p + 16); e->min_pitch = (int16_t)be16(p + 18); e->max_pitch = (int16_t)be16(p + 20);
        e->min_vol = (int16_t)be16(p + 22); e->max_vol = (int16_t)be16(p + 24);
        e->min_freq = bef(p + 28); e->max_freq = bef(p + 32); e->min_q = bef(p + 36); e->max_q = bef(p + 40);
    }
    for (i = 0; i < nwave; i++, p += 4) { sb->waves[i].bank = p[0]; sb->waves[i].weight = p[1]; sb->waves[i].index = be16(p + 2); }
    for (i = 0; i < nrpc; i++, p += 2) sb->rpc[i] = be16(p);
    free(d);
    /* validate indices once, so the mixer does not have to */
    for (i = 0; i < nsnd; i++) {
        cma_sound* s = &sb->sounds[i];
        if (s->first_track + s->ntracks > ntrk || s->ntracks > CMA_MAX_TRACKS) s->ntracks = 0;
        if (s->first_rpc + s->nrpc > nrpc) s->nrpc = 0;
        if (s->category >= E.ncat) s->category = 0;
    }
    for (i = 0; i < ntrk; i++) {
        cma_track* t = &sb->tracks[i];
        if (t->first_event + t->nevents > nev) t->nevents = 0;
        if (t->first_rpc + t->nrpc > nrpc) t->nrpc = 0;
    }
    for (i = 0; i < nev; i++) if (sb->events[i].first_wave + sb->events[i].nwaves > nwave) sb->events[i].nwaves = 0;
    for (i = 0; i < nrpc; i++) if (sb->rpc[i] >= E.ncurve) sb->rpc[i] = 0xFFFF;
    for (i = 0; i < ncue; i++) {
        cma_cuedef* c = &sb->cues[i];
        if (c->sound >= (int32_t)nsnd) c->sound = -1;
        if (c->first + c->count > nvent) c->count = 0;
    }
    for (i = 0; i < nvent; i++) if (sb->vent[i].sound >= nsnd) sb->vent[i].sound = 0;
    /* cue name hash */
    sb->hash_mask = 1;
    while (sb->hash_mask < ncue * 2 + 2) sb->hash_mask <<= 1;
    sb->hash = (int*)malloc(sizeof(int) * sb->hash_mask);
    for (i = 0; i < sb->hash_mask; i++) sb->hash[i] = -1;
    sb->hash_mask -= 1;
    for (i = 0; i < ncue; i++) {
        uint32_t h = fnv_bytes(sb->cues[i].name) & sb->hash_mask;
        while (sb->hash[h] >= 0) h = (h + 1) & sb->hash_mask;
        sb->hash[h] = (int)i;
    }
    cma_lock();
    if (E.nsb < CMA_MAX_BANKS) E.sb[E.nsb++] = sb;
    cma_unlock();
    cma_log("audio: sound bank %s: %u cues, %u sounds, %u variation entries, wave bank %s\n", sb->name, ncue, nsnd, nvent,
            nwb ? sb->wbname[0] : "-");
    free(path);
    return (intptr_t)sb;
}

/* ======================================================================== categories, variables */

static int category_in(int cat, int ancestor)
{
    int depth = 0;
    while (cat >= 0 && depth++ < 16) {
        if (cat == ancestor) return 1;
        cat = E.cat[cat].parent;
    }
    return 0;
}

static void update_category_gains(void)
{
    int i;
    for (i = 0; i < E.ncat; i++) {
        float g = 1.0f;
        int c = i, paused = 0, depth = 0;
        while (c >= 0 && depth++ < 16) {
            g *= E.cat[c].base * E.cat[c].user;
            paused |= E.cat[c].paused;
            c = E.cat[c].parent;
        }
        g_catgain[i] = g;
        g_catpaused[i] = paused;
    }
}

int32_t cmaudio_category_find(intptr_t engine, cil_string* name)
{
    int i;
    if (!E.ready || !engine) return -1;
    for (i = 0; i < E.ncat; i++) if (str_eq(name, E.cat[i].name)) return i;
    for (i = 0; i < E.ncat; i++) if (str_ieq(name, E.cat[i].name)) return i;
    return -1;
}

void cmaudio_category_set_volume(intptr_t engine, int32_t category, float volume)
{
    if (!E.ready || !engine || category < 0 || category >= E.ncat) return;
    if (!(volume >= 0.0f)) volume = 0.0f;       /* also NaN */
    if (volume > 4.0f) volume = 4.0f;
    cma_lock();
    E.cat[category].user = volume;
    cma_unlock();
}

static void cue_stop(cma_cue* c, int immediate);

void cmaudio_category_control(intptr_t engine, int32_t category, int32_t op)
{
    int i;
    if (!E.ready || !engine || category < 0 || category >= E.ncat) return;
    cma_lock();
    if (op == CMAUDIO_OP_PAUSE) E.cat[category].paused = 1;
    else if (op == CMAUDIO_OP_RESUME) E.cat[category].paused = 0;
    else {
        for (i = 0; i < CMA_MAX_CUES; i++) {
            cma_cue* c = &g_cues[i];
            if (c->state != CS_FREE && category_in(c->sb->sounds[c->sound].category, category))
                cue_stop(c, op == CMAUDIO_OP_STOP);
        }
    }
    cma_unlock();
}

void cmaudio_global_set(intptr_t engine, cil_string* name, float value)
{
    int i;
    if (!E.ready || !engine) return;
    for (i = 0; i < E.nvar; i++) {
        if (str_eq(name, E.var[i].name)) {
            cma_variable* v = &E.var[i];
            if (value < v->minv) value = v->minv;
            if (value > v->maxv) value = v->maxv;
            cma_lock();
            v->value = value;
            cma_unlock();
            return;
        }
    }
}

float cmaudio_global_get(intptr_t engine, cil_string* name)
{
    int i;
    if (!E.ready || !engine) return 0.0f;
    for (i = 0; i < E.nvar; i++) if (str_eq(name, E.var[i].name)) return E.var[i].value;
    return 0.0f;
}

static float curve_eval(const cma_curve* c, float x)
{
    int i, n = c->npoints;
    if (n <= 0) return 0.0f;
    if (x <= c->x[0]) return c->y[0];
    if (x >= c->x[n - 1]) return c->y[n - 1];
    for (i = 0; i < n - 1; i++) {
        if (x >= c->x[i] && x <= c->x[i + 1]) {
            float dx = c->x[i + 1] - c->x[i], t = dx > 0 ? (x - c->x[i]) / dx : 1.0f, dy = c->y[i + 1] - c->y[i];
            switch (c->type[i]) {
            case 1: return c->y[i] + dy * (1.0f - (1.0f - t) * (1.0f - t));   /* fast */
            case 2: return c->y[i] + dy * t * t;                             /* slow */
            case 3: return c->y[i] + dy * 0.5f * (1.0f - cosf(3.14159265f * t)); /* sin/cos */
            default: return c->y[i] + dy * t;                                /* linear */
            }
        }
    }
    return c->y[n - 1];
}

/* ======================================================================== voices and streams */

static void voice_free(cma_voice* v)
{
    if (v->state == VS_FREE) return;
    if (v->stream >= 0) { g_streams[v->stream].used = 0; g_streams[v->stream].gen++; }
    if (v->cue >= 0 && g_cues[v->cue].voices > 0) g_cues[v->cue].voices--;
    v->state = VS_FREE;
    v->stream = -1;
}

static int voice_start(cma_cue* c, int track, cma_wavebank* wb, int wave_index, int loops, float var_pitch, float var_vol)
{
    int i, s = -1;
    cma_voice* v = NULL;
    const cma_wave* w;
    if (!wb || wave_index < 0 || wave_index >= wb->nwaves) return -1;
    w = &wb->waves[wave_index];
    if (w->nblocks == 0) return -1;
    for (i = 0; i < CMA_MAX_VOICES; i++) if (g_voices[i].state == VS_FREE) { v = &g_voices[i]; break; }
    if (!v) { E.voice_fail++; return -1; }
    if (wb->streamed) {
        for (i = 0; i < CMA_MAX_STREAMS; i++) if (!g_streams[i].used) { s = i; break; }
        if (s < 0) { E.voice_fail++; return -1; }
        {
            cma_stream* st = &g_streams[s];
            st->used = 1; st->gen++; st->wb = wb; st->w = w; st->next_block = 0; st->loops_left = loops;
            st->eof = 0; st->wr = st->rd = 0;
        }
    }
    memset(v, 0, offsetof(cma_voice, buf));
    v->buf[0] = v->buf[1] = 0;
    v->state = wb->streamed ? VS_PENDING : VS_PLAYING;
    v->cue = (int)(c - g_cues);
    v->track = track;
    v->wb = wb;
    v->w = w;
    v->stream = s;
    v->group = E.group_open;
    v->loops_left = loops;
    v->var_pitch = var_pitch;
    v->var_vol_cb = var_vol;
    v->gain = -1.0f;            /* first block: no ramp */
    c->voices++;
    return (int)(v - g_voices);
}

static int stream_ready(const cma_voice* v)
{
    const cma_stream* s = &g_streams[v->stream];
    uint32_t need = v->w->nblocks < CMA_PRIME_BLOCKS ? v->w->nblocks : CMA_PRIME_BLOCKS;
    return s->eof || s->wr - s->rd >= need;
}

/* Streamed voices started between two AudioEngine.Update calls start together once all of
   them have data (the guitar song's six stems stay sample-aligned). */
static void start_pending(void)
{
    int i, j;
    for (i = 0; i < CMA_MAX_VOICES; i++) {
        cma_voice* v = &g_voices[i];
        int ok = 1;
        if (v->state != VS_PENDING || v->group == E.group_open) continue;
        for (j = 0; j < CMA_MAX_VOICES && ok; j++) {
            cma_voice* u = &g_voices[j];
            if (u->state == VS_PENDING && u->group == v->group && !stream_ready(u)) ok = 0;
        }
        if (!ok) continue;
        for (j = 0; j < CMA_MAX_VOICES; j++)
            if (g_voices[j].state == VS_PENDING && g_voices[j].group == v->group) g_voices[j].state = VS_PLAYING;
    }
}

/* ---------------------------------------------------------------- Vorbis (stream thread only) */

typedef struct {
    uint32_t gen;                /* stream generation this decoder serves */
    stb_vorbis* v;
    const cma_wave* w;
    uint32_t in_pos;             /* next byte of the Ogg file to read */
    int in_len, in_off;          /* bytes in the input buffer / consumed */
    float** out;                 /* decoded samples of the last frame, per channel */
    int out_n, out_off, out_ch;
    uint32_t frame;              /* source frame of the next output sample */
    int ended;
} cma_vdec;

static cma_vdec g_vdec[CMA_MAX_STREAMS];

/* more compressed input: 1 read, 0 end of the file, -1 error */
static int vd_fill(cma_vdec* d, uint8_t* in, cma_file* file, uint64_t base)
{
    uint32_t room, n;
    if (d->in_off > 0) {
        memmove(in, in + d->in_off, (size_t)(d->in_len - d->in_off));
        d->in_len -= d->in_off;
        d->in_off = 0;
    }
    if (d->in_pos >= d->w->size) return 0;
    room = VORBIS_IN - (uint32_t)d->in_len;
    if (room == 0) return -1;
    n = d->w->size - d->in_pos;
    if (n > room) n = room;
    if (cma_file_read_at(file, base + d->in_pos, in + d->in_len, n) != (int64_t)n) return -1;
    d->in_len += (int)n;
    d->in_pos += n;
    return 1;
}

static int vd_open(cma_vdec* d, uint32_t gen, const cma_wave* w, uint8_t* mem, cma_file* file, uint64_t base)
{
    stb_vorbis_alloc a;
    int used = 0, err = 0, r;
    if (d->v) stb_vorbis_close(d->v);        /* with an arena this frees nothing */
    memset(d, 0, sizeof(*d));
    d->gen = gen;
    d->w = w;
    a.alloc_buffer = (char*)mem;
    a.alloc_buffer_length_in_bytes = VORBIS_ARENA;
    for (;;) {
        r = vd_fill(d, mem + VORBIS_ARENA, file, base);
        if (r < 0) return -1;
        d->v = stb_vorbis_open_pushdata(mem + VORBIS_ARENA, d->in_len, &used, &err, &a);
        if (d->v) { d->in_off = used; return 0; }
        if (err != VORBIS_need_more_data || r == 0) return -1;
    }
}

/* decoded samples available: 1, 0 end of the stream, -1 error */
static int vd_more(cma_vdec* d, uint8_t* mem, cma_file* file, uint64_t base)
{
    while (d->out_off >= d->out_n) {
        int ch = 0, n = 0, used, r;
        float** out = NULL;
        if (d->ended) return 0;
        used = stb_vorbis_decode_frame_pushdata(d->v, mem + VORBIS_ARENA + d->in_off, d->in_len - d->in_off, &ch, &out, &n);
        if (used == 0) {
            r = vd_fill(d, mem + VORBIS_ARENA, file, base);
            if (r < 0) return -1;
            if (r == 0) { d->ended = 1; return 0; }
            continue;
        }
        d->in_off += used;
        if (n > 0 && ch > 0) { d->out = out; d->out_n = n; d->out_off = 0; d->out_ch = ch; }
    }
    return 1;
}

/* n blocks of 16-bit PCM (host order) starting at block `first` into dst: 0 ok, -1 error */
static int vorbis_blocks(int si, uint32_t gen, const cma_wave* w, uint8_t* mem, cma_file* file, uint64_t base,
                         uint32_t first, uint32_t n, uint8_t* dst)
{
    cma_vdec* d = &g_vdec[si];
    uint32_t target = first * VORBIS_FPB, f, end = target + n * VORBIS_FPB;
    int16_t* o = (int16_t*)dst;
    int ch = w->channels, c, r;
    if (d->gen != gen || d->w != w || !d->v || d->frame > target)
        if (vd_open(d, gen, w, mem, file, base) != 0) { d->gen = 0; return -1; }
    while (d->frame < target) {            /* skip to the block */
        uint32_t k;
        if ((r = vd_more(d, mem, file, base)) < 0) { d->gen = 0; return -1; }
        if (r == 0) break;
        k = (uint32_t)(d->out_n - d->out_off);
        if (k > target - d->frame) k = target - d->frame;
        d->out_off += (int)k;
        d->frame += k;
    }
    for (f = target; f < end; f++, o += ch) {
        if (d->frame == f && f < w->frames) {
            if ((r = vd_more(d, mem, file, base)) < 0) { d->gen = 0; return -1; }
            if (r > 0) {
                for (c = 0; c < ch; c++) {
                    float x = d->out[c < d->out_ch ? c : d->out_ch - 1][d->out_off] * 32767.0f;
                    o[c] = (int16_t)(x > 32767.0f ? 32767 : x < -32768.0f ? -32768 : (int)x);
                }
                d->out_off++;
                d->frame++;
                continue;
            }
        }
        for (c = 0; c < ch; c++) o[c] = 0;   /* past the end of the decoded stream */
    }
    return 0;
}

/* Tops up every stream that has room; 0 = there was nothing to do. */
static int stream_pass(void)
{
    static int16_t samples[CMA_READ_BLOCKS * CMA_SLOT_BYTES / 2];      /* aligned for decoded samples */
    uint8_t* tmp = (uint8_t*)samples;
    int i, did = 0;
    for (i = 0; i < CMA_MAX_STREAMS; i++) {
        cma_stream* s = &g_streams[i];
        uint32_t gen, n, first, room, j, align;
        uint64_t off;
        cma_file* file;
        const cma_wave* w;
        int64_t got;
        cma_lock();
        if (!s->used || s->eof || s->wr - s->rd >= CMA_STREAM_SLOTS || !s->w || s->next_block >= s->w->nblocks) {
            cma_unlock();
            continue;
        }
        gen = s->gen;
        room = CMA_STREAM_SLOTS - (s->wr - s->rd);
        n = s->w->nblocks - s->next_block;
        if (n > room) n = room;
        if (n > CMA_READ_BLOCKS) n = CMA_READ_BLOCKS;
        align = s->w->block_align;
        first = s->next_block;
        off = s->wb->data_offset + s->w->offset;
        file = s->wb->file;
        w = s->w;
        cma_unlock();
        if (w->codec == CODEC_VORBIS)
            got = vorbis_blocks(i, gen, w, g_vmem[i], file, off, first, n, tmp) == 0 ? (int64_t)n * align : -1;
        else
            got = cma_file_read_at(file, off + (uint64_t)first * align, tmp, n * align);
        cma_lock();
        if (s->used && s->gen == gen) {
            if (got != (int64_t)n * align) {
                E.stream_errors++;
                s->eof = 1;
            } else {
                for (j = 0; j < n; j++) {
                    uint32_t slot = (s->wr + j) % CMA_STREAM_SLOTS;
                    memcpy(s->data + slot * CMA_SLOT_BYTES, tmp + j * align, align);
                    s->slot_block[slot] = first + j;
                }
                s->wr += n;
                s->next_block += n;
                if (s->next_block >= s->w->nblocks) {
                    if (s->loops_left) { if (s->loops_left != 255) s->loops_left--; s->next_block = 0; }
                    else s->eof = 1;
                }
            }
        }
        cma_unlock();
        did = 1;
    }
    return did;
}

static void stream_thread(void* arg)
{
    (void)arg;
    while (!E.quit) if (!stream_pass()) cma_sleep_ms(4);
}

#if defined(__EMSCRIPTEN__)
void cma_stream_poll(void) { if (E.ready && !E.quit) stream_pass(); }   /* no thread: web/cmaudio_web.c calls it */
#endif

/* ======================================================================== decoding */

static const int16_t ima_steps[89] = {
    7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97,
    107, 118, 130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796,
    876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871,
    5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623,
    27086, 29794, 32767 };
static const int8_t ima_index[8] = { -1, -1, -1, -1, 2, 4, 6, 8 };

/* Microsoft IMA ADPCM block: per channel {int16 LE first sample, u8 step index, 0}, then
   groups of 4 bytes per channel (8 samples, low nibble first). The difference uses
   ((2n+1) * step) >> 3, the reconstruction FFmpeg's encoder tracks. */
static void decode_ima(const uint8_t* src, int ch, int frames, int16_t* dst)
{
    int pred[2], idx[2], c, k;
    const uint8_t* p = src + 4 * ch;
    for (c = 0; c < ch; c++) {
        pred[c] = (int16_t)(src[4 * c] | (src[4 * c + 1] << 8));
        idx[c] = src[4 * c + 2] > 88 ? 88 : src[4 * c + 2];
        dst[c] = (int16_t)pred[c];
    }
    for (k = 1; k < frames; k += 8, p += 4 * ch) {
        for (c = 0; c < ch; c++) {
            const uint8_t* q = p + 4 * c;
            int s, b;
            for (s = 0; s < 8; s++) {
                int nib = (q[s >> 1] >> ((s & 1) * 4)) & 15;
                int step = ima_steps[idx[c]];
                int d = ((2 * (nib & 7) + 1) * step) >> 3;
                b = nib & 8 ? pred[c] - d : pred[c] + d;
                pred[c] = b < -32768 ? -32768 : b > 32767 ? 32767 : b;
                idx[c] += ima_index[nib & 7];
                if (idx[c] < 0) idx[c] = 0; else if (idx[c] > 88) idx[c] = 88;
                if (k + s < frames) dst[(k + s) * ch + c] = (int16_t)pred[c];
            }
        }
    }
}

static void decode_block(const cma_wave* w, const uint8_t* src, int frames, int16_t* dst)
{
    if (w->codec == CODEC_IMA) {
        decode_ima(src, w->channels, frames, dst);
    } else if (w->codec == CODEC_VORBIS) {
        memcpy(dst, src, (size_t)frames * w->channels * 2);     /* decoded by the stream thread */
    } else {
        int i, n = frames * w->channels;
        for (i = 0; i < n; i++) dst[i] = (int16_t)((src[2 * i] << 8) | src[2 * i + 1]);
    }
}

/* Next block into buf[1..]: 1 decoded, 0 finished, -1 stream not ready */
static int voice_next_block(cma_voice* v)
{
    const cma_wave* w = v->w;
    const uint8_t* src = NULL;
    uint32_t bi;
    int ch = w->channels, frames;
    if (v->stream >= 0) {
        cma_stream* s = &g_streams[v->stream];
        if (s->rd == s->wr) {
            if (!s->eof) { E.stream_underruns++; return -1; }
            goto finished;
        }
        src = s->data + (s->rd % CMA_STREAM_SLOTS) * CMA_SLOT_BYTES;
        bi = s->slot_block[s->rd % CMA_STREAM_SLOTS];
    } else {
        if (v->block >= w->nblocks) {
            if (!v->loops_left) goto finished;
            if (v->loops_left != 255) v->loops_left--;
            v->block = 0;
        }
        bi = v->block++;
        src = v->wb->data + w->offset + (size_t)bi * w->block_align;
    }
    frames = (int)(w->frames - bi * w->fpb < w->fpb ? w->frames - bi * w->fpb : w->fpb);
    memmove(v->buf, v->buf + v->n * ch, (size_t)ch * 2);         /* history frame */
    decode_block(w, src, frames, v->buf + ch);
    if (v->stream >= 0) g_streams[v->stream].rd++;
    v->pos -= v->n;
    v->n = frames;
    return 1;
finished:
    if (v->tail) return 0;
    memmove(v->buf, v->buf + v->n * ch, (size_t)ch * 2);
    memset(v->buf + ch, 0, (size_t)ch * 2);                       /* fade the last frame to 0 */
    v->pos -= v->n;
    v->n = 1;
    v->tail = 1;
    return 1;
}

/* ======================================================================== cues */

static cma_cue* cue_of(int32_t id)
{
    uint32_t slot = (uint32_t)id & 0xFF;
    cma_cue* c;
    if (id <= 0) return NULL;
    c = &g_cues[slot];
    if (c->state == CS_FREE || c->gen != ((uint32_t)id >> 8)) return NULL;
    return c;
}

static void cue_free(cma_cue* c)
{
    int i;
    for (i = 0; i < CMA_MAX_VOICES; i++)
        if (g_voices[i].state != VS_FREE && g_voices[i].cue == (int)(c - g_cues)) voice_free(&g_voices[i]);
    c->state = CS_FREE;
}

static void cue_stop(cma_cue* c, int immediate)
{
    const cma_cuedef* d = &c->sb->cues[c->cue];
    if (c->state == CS_FREE) return;
    if (immediate || d->fade_out == 0 || c->paused) { cue_free(c); return; }
    if (c->state != CS_STOPPING) {
        c->state = CS_STOPPING;
        c->fade_step = -1.0f / ((float)d->fade_out * (CMA_RATE / 1000.0f));
    }
}

static int pick_weighted(cma_soundbank* sb, cma_cuedef* d)
{
    float total = 0.0f, r;
    int i, n = d->count, choice = -1;
    if (n <= 0) return -1;
    if (d->vtype == 3) {        /* interactive: the variable's value selects the entry */
        float x = d->variable >= 0 && d->variable < E.nvar ? E.var[d->variable].value : 0.0f;
        for (i = 0; i < n; i++) {
            const cma_ventry* e = &sb->vent[d->first + i];
            if (x >= e->wmin && x <= e->wmax) return (int)e->sound;
        }
        return -1;
    }
    if (d->var_type == 0) {     /* ordered */
        choice = (d->last + 1) % n;
    } else {
        for (i = 0; i < n; i++) {
            const cma_ventry* e = &sb->vent[d->first + i];
            if (n > 1 && i == d->last && d->var_type >= 3) continue;   /* no immediate repeat */
            total += e->wmax > e->wmin ? e->wmax - e->wmin : 0.0f;
        }
        r = rndf() * total;
        for (i = 0; i < n; i++) {
            const cma_ventry* e = &sb->vent[d->first + i];
            float wgt;
            if (n > 1 && i == d->last && d->var_type >= 3) continue;
            wgt = e->wmax > e->wmin ? e->wmax - e->wmin : 0.0f;
            choice = i;
            if (r < wgt) break;
            r -= wgt;
        }
        if (total <= 0.0f) {    /* no weights: uniform */
            choice = (int)(rnd() % (uint32_t)n);
            if (n > 1 && choice == d->last && d->var_type >= 3) choice = (choice + 1) % n;
        }
    }
    d->last = choice;
    return choice < 0 ? -1 : (int)sb->vent[d->first + choice].sound;
}

static cma_wavebank* resolve_wavebank(cma_soundbank* sb, int bank)
{
    if (bank < 0 || bank >= sb->nwb) return NULL;
    if (!sb->wb[bank]) sb->wb[bank] = find_wavebank(sb->wbname[bank]);
    return sb->wb[bank];
}

static void fire_event(cma_cue* c, int track, const cma_event* e)
{
    cma_soundbank* sb = c->sb;
    const cma_waveref* wr;
    int pick = 0, i;
    float vp = 0.0f, vv = 0.0f;
    if (e->type != 1 && e->type != 3 && e->type != 4 && e->type != 6) return;   /* only play events occur in this game */
    if (e->nwaves == 0) return;
    if (e->nwaves > 1) {        /* track variation: weighted pick */
        uint32_t total = 0, r;
        for (i = 0; i < e->nwaves; i++) total += sb->waves[e->first_wave + i].weight;
        if (total == 0) pick = (int)(rnd() % e->nwaves);
        else {
            r = rnd() % total;
            for (i = 0; i < e->nwaves; i++) {
                uint32_t wgt = sb->waves[e->first_wave + i].weight;
                if (r < wgt) { pick = i; break; }
                r -= wgt;
            }
        }
    }
    wr = &sb->waves[e->first_wave + pick];
    if (e->var_flags & 0x1000) vp = (float)e->min_pitch + rndf() * (float)(e->max_pitch - e->min_pitch);
    if (e->var_flags & 0x2000) vv = (float)e->min_vol + rndf() * (float)(e->max_vol - e->min_vol);
    voice_start(c, track, resolve_wavebank(sb, wr->bank), wr->index, e->loop_count, vp, vv);
}

/* fire the events that are due; free the cue when nothing is left to play */
static void cue_tick(cma_cue* c)
{
    const cma_sound* s = &c->sb->sounds[c->sound];
    int t, pending = 0;
    for (t = 0; t < s->ntracks; t++) {
        const cma_track* tr = &c->sb->tracks[s->first_track + t];
        while (c->next_event[t] < tr->nevents && c->due[t] <= c->elapsed) {
            fire_event(c, t, &c->sb->events[tr->first_event + c->next_event[t]]);
            c->next_event[t]++;
            if (c->next_event[t] < tr->nevents) {
                const cma_event* e = &c->sb->events[tr->first_event + c->next_event[t]];
                c->due[t] = e->time_ms * (CMA_RATE / 1000) + (e->random_ms ? rnd() % (e->random_ms * (CMA_RATE / 1000) + 1) : 0);
            }
        }
        if (c->next_event[t] < tr->nevents) pending = 1;
    }
    if (!pending && c->voices == 0) cue_free(c);
}

/* cue names are logged by the game thread after the lock is released */
static cma_soundbank* g_log_sb;
static cma_cuedef* g_log_cue;
static void log_cue(cma_soundbank* sb, cma_cuedef* d)
{
    if (E.log_cues >= 2 || (E.log_cues == 1 && !d->logged)) { g_log_sb = sb; g_log_cue = d; }
    d->logged = 1;
}
static void flush_cue_log(void)
{
    if (g_log_cue) cma_log("audio: cue %s/%s\n", g_log_sb->name, g_log_cue->name);
    g_log_cue = NULL;
}

static int32_t cue_start(cma_soundbank* sb, int ci)
{
    cma_cuedef* d = &sb->cues[ci];
    cma_cue* c = NULL;
    int i, snd, t;
    E.cue_plays++;
    if (d->limit != 0xFF) {
        int count = 0;
        cma_cue* oldest = NULL;
        for (i = 0; i < CMA_MAX_CUES; i++) {
            cma_cue* o = &g_cues[i];
            if (o->state == CS_PLAYING && o->sb == sb && o->cue == ci) {
                count++;
                if (!oldest || o->serial < oldest->serial) oldest = o;
            }
        }
        if (count >= d->limit) {
            if (d->behavior <= 1 || !oldest) { E.cue_fail++; return 0; }   /* fail / queue */
            cue_stop(oldest, d->fade_out == 0);                           /* replace */
        }
    }
    snd = d->sound >= 0 ? d->sound : pick_weighted(sb, d);
    if (snd < 0 || snd >= sb->nsounds) { E.cue_fail++; return 0; }
    for (i = 0; i < CMA_MAX_CUES; i++) if (g_cues[i].state == CS_FREE) { c = &g_cues[i]; break; }
    if (!c) { E.cue_fail++; return 0; }
    memset(c, 0, sizeof(*c));
    E.gen = (E.gen + 1) & 0x7FFFFF;
    if (E.gen == 0) E.gen = 1;
    c->gen = E.gen;
    c->state = CS_PLAYING;
    c->sb = sb;
    c->cue = ci;
    c->sound = snd;
    c->serial = ++E.serial;
    c->fade = 1.0f;
    if (d->fade_in) { c->fade = 0.0f; c->fade_step = 1.0f / ((float)d->fade_in * (CMA_RATE / 1000.0f)); }
    {
        const cma_sound* s = &sb->sounds[snd];
        for (t = 0; t < s->ntracks; t++) {
            const cma_track* tr = &sb->tracks[s->first_track + t];
            if (tr->nevents) {
                const cma_event* e = &sb->events[tr->first_event];
                c->due[t] = e->time_ms * (CMA_RATE / 1000) + (e->random_ms ? rnd() % (e->random_ms * (CMA_RATE / 1000) + 1) : 0);
            }
        }
    }
    log_cue(sb, d);
    cue_tick(c);                /* events at time 0 start now */
    if (c->state == CS_FREE) return 0;
    return (int32_t)((c->gen << 8) | (uint32_t)(c - g_cues));
}

int32_t cmaudio_cue_find(intptr_t soundbank, cil_string* name)
{
    cma_soundbank* sb = (cma_soundbank*)soundbank;
    uint32_t h;
    int i;
    if (!sb || !name) return -1;
    h = fnv_cil(name) & sb->hash_mask;
    while (sb->hash[h] >= 0) {
        if (str_eq(name, sb->cues[sb->hash[h]].name)) return sb->hash[h];
        h = (h + 1) & sb->hash_mask;
    }
    for (i = 0; i < sb->ncues; i++) if (str_ieq(name, sb->cues[i].name)) return i;
    return -1;
}

int32_t cmaudio_cue_play(intptr_t soundbank, int32_t cue)
{
    cma_soundbank* sb = (cma_soundbank*)soundbank;
    int32_t id;
    if (!E.ready || !sb || cue < 0 || cue >= sb->ncues) return 0;
    cma_lock();
    id = cue_start(sb, cue);
    cma_unlock();
    flush_cue_log();
    return id;
}

void cmaudio_cue_play_name(intptr_t soundbank, cil_string* name)
{
    static int unknown_logged;
    int32_t ci = cmaudio_cue_find(soundbank, name);
    if (ci < 0) {
        if (soundbank && unknown_logged < 20) {
            char* n = utf8_of(name);
            cma_log("audio: no cue \"%s\" in %s\n", n ? n : "?", ((cma_soundbank*)soundbank)->name);
            free(n);
            unknown_logged++;
        }
        return;
    }
    cmaudio_cue_play(soundbank, ci);
}

int32_t cmaudio_cue_state(int32_t id)
{
    int32_t st;
    cma_cue* c;
    if (!E.ready) return CMAUDIO_STOPPED;
    cma_lock();
    c = cue_of(id);
    if (!c) st = CMAUDIO_STOPPED;
    else if (c->state == CS_STOPPING) st = CMAUDIO_STOPPING;
    else st = CMAUDIO_PLAYING | (c->paused ? CMAUDIO_PAUSED : 0);
    cma_unlock();
    return st;
}

void cmaudio_cue_control(int32_t id, int32_t op)
{
    cma_cue* c;
    if (!E.ready) return;
    cma_lock();
    c = cue_of(id);
    if (c) {
        if (op == CMAUDIO_OP_PAUSE) c->paused = 1;
        else if (op == CMAUDIO_OP_RESUME) c->paused = 0;
        else cue_stop(c, op == CMAUDIO_OP_STOP);
    }
    cma_unlock();
}

/* ======================================================================== mixer */

static void mix_voice(cma_voice* v, float* acc, int frames)
{
    cma_cue* c = &g_cues[v->cue];
    cma_soundbank* sb = c->sb;
    const cma_sound* s = &sb->sounds[c->sound];
    const cma_track* tr = &sb->tracks[s->first_track + v->track];
    const cma_wave* w = v->w;
    float cb = (float)s->volume_cb + (float)tr->volume_cb + v->var_vol_cb;
    float pitch = (float)s->pitch + v->var_pitch;
    float freq = (float)tr->filter_freq, q1 = tr->filter_q ? 3.0f / (float)tr->filter_q : 1.0f;
    float g0, g1, dg, F = 1.0f;
    int ch = w->channels, i, k, use_filter, ftype = tr->filter_type, r = 1;
    double step;
    uint32_t j;
    for (j = 0; j < (uint32_t)s->nrpc + tr->nrpc; j++) {
        uint16_t ci = j < s->nrpc ? sb->rpc[s->first_rpc + j] : sb->rpc[tr->first_rpc + j - s->nrpc];
        const cma_curve* cv;
        float x, y;
        if (ci == 0xFFFF) continue;
        cv = &E.curve[ci];
        x = cv->variable < E.nvar ? (E.var[cv->variable].flags & 4 ? E.var[cv->variable].init : E.var[cv->variable].value) : 0.0f;
        y = curve_eval(cv, x);
        switch (cv->parameter) {
        case 0: cb += y; break;
        case 1: pitch += y; break;
        case 3: freq = y; break;
        case 4: q1 = y > 0.01f ? 1.0f / y : 100.0f; break;
        default: break;
        }
    }
    if (q1 > 1.0f) q1 = 1.0f;   /* FACT clamps 1/Q to 1 */
    use_filter = E.filters && ftype != 0xFF;
    if (use_filter) {
        float f = freq / (float)CMA_RATE;
        F = 2.0f * sinf(3.14159265f * (f < 0.5f ? (f > 0.0f ? f : 0.0f) : 0.5f));
        if (F > 1.0f) F = 1.0f;     /* XAUDIO2_MAX_FILTER_FREQUENCY */
    }
    g1 = db_cb_to_gain(cb) * g_catgain[s->category] * c->fade * E.master;
    g0 = v->gain < 0.0f ? g1 : v->gain;
    dg = (g1 - g0) / (float)frames;
    step = (double)w->rate * pow(2.0, (double)pitch / 1200.0) / (double)CMA_RATE;
    for (i = 0; i < frames; i++) {
        float a, b, x[2];
        double fr;
        while (v->pos >= v->n) {
            r = voice_next_block(v);
            if (r <= 0) break;
        }
        if (r <= 0) break;
        k = (int)v->pos;
        fr = v->pos - k;
        for (j = 0; j < (uint32_t)ch; j++) {
            a = v->buf[k * ch + j];
            b = v->buf[(k + 1) * ch + j];
            x[j] = (a + (b - a) * (float)fr) * (1.0f / 32768.0f);
            if (use_filter) {
                float hp;
                v->lp[j] += F * v->bp[j];
                hp = x[j] - v->lp[j] - q1 * v->bp[j];
                v->bp[j] += F * hp;
                x[j] = ftype == 0 ? v->lp[j] : ftype == 1 ? v->bp[j] : ftype == 2 ? hp : hp + v->lp[j];
            }
        }
        g0 += dg;
        if (ch == 1) { acc[2 * i] += x[0] * g0; acc[2 * i + 1] += x[0] * g0; }
        else { acc[2 * i] += x[0] * g0; acc[2 * i + 1] += x[1] * g0; }
        v->pos += step;
    }
    v->gain = g1;
    if (r == 0) voice_free(v);  /* finished (r < 0: stream late, try again next block) */
}

static void cma_shutdown(void)
{
    E.quit = 1;
    cma_device_close();
#if !defined(__PPU__)
    if (g_dump) {
        cma_lock();
        dump_header();
        fclose(g_dump);
        g_dump = NULL;
        cma_unlock();
    }
#endif
}

void cma_render(float* out, int frames)
{
    static float acc[CMA_BLOCK * 2];
    int i, voices = 0;
    int64_t t0 = cma_now_us();
    if (frames > CMA_BLOCK) frames = CMA_BLOCK;
    memset(acc, 0, sizeof(float) * 2 * (size_t)frames);
    cma_lock();
    if (E.ready && !E.quit) {
        update_category_gains();
        start_pending();
        for (i = 0; i < CMA_MAX_CUES; i++) {
            cma_cue* c = &g_cues[i];
            if (c->state == CS_FREE || c->paused) continue;
            cue_tick(c);
        }
        for (i = 0; i < CMA_MAX_VOICES; i++) {
            cma_voice* v = &g_voices[i];
            cma_cue* c;
            if (v->state == VS_FREE) continue;
            voices++;
            c = &g_cues[v->cue];
            if (v->state != VS_PLAYING || c->paused || g_catpaused[c->sb->sounds[c->sound].category]) continue;
            mix_voice(v, acc, frames);
        }
        for (i = 0; i < CMA_MAX_CUES; i++) {
            cma_cue* c = &g_cues[i];
            if (c->state == CS_FREE || c->paused) continue;
            c->elapsed += (uint32_t)frames;
            if (c->fade_step != 0.0f) {
                c->fade += c->fade_step * (float)frames;
                if (c->fade >= 1.0f) { c->fade = 1.0f; c->fade_step = 0.0f; }
                if (c->fade <= 0.0f) { c->fade = 0.0f; cue_free(c); }
            }
        }
        if (voices > E.peak_voices) E.peak_voices = voices;
    }
    for (i = 0; i < 2 * frames; i++) {
        float x = acc[i];
        float ax;
        if (x > 1.0f) x = 1.0f; else if (x < -1.0f) x = -1.0f;
        out[i] = x;
        ax = x < 0 ? -x : x;
        if (ax > E.peak) E.peak = ax;
        E.sumsq += (double)x * x;
    }
    E.nsamples += (uint64_t)(2 * frames);
    E.blocks++;
#if !defined(__PPU__)
    if (g_dump) {
        int16_t pcm[CMA_BLOCK * 2];
        for (i = 0; i < 2 * frames; i++) pcm[i] = (int16_t)(out[i] * 32767.0f);
#if defined(__BIG_ENDIAN__) || (defined(__BYTE_ORDER__) && __BYTE_ORDER__ == __ORDER_BIG_ENDIAN__)
        for (i = 0; i < 2 * frames; i++) pcm[i] = (int16_t)(((uint16_t)pcm[i] >> 8) | ((uint16_t)pcm[i] << 8));
#endif
        fwrite(pcm, 4, (size_t)frames, g_dump);
        g_dump_frames += (uint32_t)frames;
        if (g_dump_frames % (CMA_RATE * 2) < (uint32_t)frames) dump_header();
    }
#endif
    E.render_us += cma_now_us() - t0;
    E.render_blocks++;
    cma_unlock();
}

/* ======================================================================== update + stats */

void cmaudio_engine_update(intptr_t engine)
{
    int cues = 0, voices = 0, streams = 0, i, peak_voices;
    uint64_t blocks, ns;
    double sumsq, rms;
    float peak;
    uint32_t vf, cf, su, plays, se;
    int64_t rus;
    uint32_t rb;
    if (!E.ready || !engine) return;
    cma_lock();
    E.group_open++;
    E.updates++;
    if (E.log_every <= 0 || E.updates % (uint32_t)E.log_every != 0) { cma_unlock(); return; }
    for (i = 0; i < CMA_MAX_CUES; i++) if (g_cues[i].state != CS_FREE) cues++;
    for (i = 0; i < CMA_MAX_VOICES; i++) if (g_voices[i].state != VS_FREE) voices++;
    for (i = 0; i < CMA_MAX_STREAMS; i++) if (g_streams[i].used) streams++;
    blocks = E.blocks; sumsq = E.sumsq; ns = E.nsamples; peak = E.peak; peak_voices = E.peak_voices;
    vf = E.voice_fail; cf = E.cue_fail; su = E.stream_underruns; plays = E.cue_plays; se = E.stream_errors;
    rus = E.render_us; rb = E.render_blocks;
    E.sumsq = 0; E.nsamples = 0; E.peak = 0; E.peak_voices = 0; E.render_us = 0; E.render_blocks = 0;
    cma_unlock();
    rms = ns ? sqrt(sumsq / (double)ns) : 0.0;
    cma_log("audio: update %u, %.1f s mixed (%llu blocks), device underruns %u, stream underruns %u, read errors %u, "
            "cues %d (%u played, %u refused), voices %d (peak %d, %u refused), streams %d, rms %.1f dBFS, peak %.1f dBFS, "
            "mix %.0f us/block\n",
            E.updates, (double)blocks * CMA_BLOCK / CMA_RATE, (unsigned long long)blocks, cma_device_underruns(), su, se,
            cues, plays, cf, voices, peak_voices, vf, streams, rms > 0 ? 20.0 * log10(rms) : -120.0,
            peak > 0 ? 20.0 * log10(peak) : -120.0, rb ? (double)rus / rb : 0.0);
}
