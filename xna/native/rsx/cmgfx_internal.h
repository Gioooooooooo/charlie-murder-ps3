/* cmgfx internal state shared by the cmgfx_*.c files. Not part of the API. */
#ifndef CMGFX_INTERNAL_H
#define CMGFX_INTERNAL_H

#include <ppu-types.h>
#include <rsx/rsx.h>

#include "cmgfx.h"

#define CMGFX_TEX_MAGIC  0x434d5458u   /* 'CMTX' */
#define CMGFX_PROG_MAGIC 0x434d4650u   /* 'CMFP' */

/* GCM label indices used by cmgfx (user labels are 64-255; hello_rsx uses 255). */
#define CMGFX_LABEL_FENCE   200   /* monotonically increasing fence, backend write */
#define CMGFX_LABEL_BARRIER 201   /* render-target barrier (write backend + wait) */
#define CMGFX_LABEL_FINISH  202   /* cmgfx_finish */

#define CMGFX_RING_MAX_CHUNKS 64

/* CELL_GCM_TEXTURE_* format byte values as stored in .rsxt (0x80 bit included). */
#define CMGFX_GCM_B8         0x81
#define CMGFX_GCM_A1R5G5B5   0x82
#define CMGFX_GCM_A4R4G4B4   0x83
#define CMGFX_GCM_R5G6B5     0x84
#define CMGFX_GCM_A8R8G8B8   0x85
#define CMGFX_GCM_DXT1       0x86
#define CMGFX_GCM_DXT23      0x87
#define CMGFX_GCM_DXT45      0x88
#define CMGFX_GCM_LN         0x20
#define CMGFX_GCM_UN         0x40
#define CMGFX_REMAP_IDENTITY 0xAAE4

/* A free range of a main-memory arena (cmgfx_memory.c). */
typedef struct cmgfx_span {
    u32 off, size;
    struct cmgfx_span *next;
} cmgfx_span;

/* Main memory mapped into the RSX I/O address space, from which textures are sub-allocated
   when local memory is full (cmgfx_memory.c). */
typedef struct cmgfx_arena {
    u8  *base;               /* CPU address, 1 MB aligned; NULL = slot unused */
    u32 io;                  /* RSX I/O offset of base */
    u32 size;                /* whole megabytes */
    u32 used;
    int owned;               /* 1: memalign + gcmMapMainMemory here, unmapped when empty;
                                0: the rest of the rsxInit block (mapped by rsxInit) */
    cmgfx_span *free;        /* free ranges sorted by offset, coalesced */
} cmgfx_arena;

#define CMGFX_MAX_ARENAS 16

struct cmgfx_texture {
    u32 magic;
    u32 width, height, levels;
    u32 gcm_format;          /* CELL_GCM_TEXTURE_* incl. LN */
    u32 pitch;               /* bytes per row (block row for DXT); 0 when swizzled */
    u32 remap;
    u32 location;            /* GCM_LOCATION_RSX, or GCM_LOCATION_CELL in a main-memory arena */
    u32 offset;              /* RSX offset (local) or I/O offset (main) */
    u32 size;                /* bytes requested */
    void *mem;               /* CPU address (RSX local memory mapping or main memory) */
    cmgfx_arena *arena;      /* main-memory arena holding mem, NULL = local memory */
    u32 arena_off;           /* mem - arena->base */
    u32 alloc_size;          /* bytes taken from the arena (size rounded up to 128) */
    u8  is_render_target;
    u8  pending_free;
    u16 _pad;
    u32 free_fence;
    struct cmgfx_texture *next_free;
};

typedef struct cmgfx_ring {
    u8  *base;               /* CPU address */
    u32 offset;              /* RSX offset of base */
    u32 location;            /* GCM_LOCATION_CELL or GCM_LOCATION_RSX */
    u32 size, chunk_size, nchunks;
    u32 chunk;               /* current chunk */
    u32 pos;                 /* write position inside the current chunk */
    u32 generation;          /* number of chunk switches so far */
    u32 fence[CMGFX_RING_MAX_CHUNKS];
} cmgfx_ring;

typedef struct cmgfx_sampler {
    s32 filter, address_u, address_v, address_w, max_aniso, max_mip_level;
    float mip_bias;
} cmgfx_sampler;

typedef struct cmgfx_blend {
    s32 color_src, color_dst, color_func;
    s32 alpha_src, alpha_dst, alpha_func;
    u32 factor, write_channels;
} cmgfx_blend;

#define CMGFX_MAX_PARAMS 32

typedef struct cmgfx_param {
    char name[32];
    u32 table_off;           /* index field of rsxProgramConst = const offset table offset */
    u32 count;
} cmgfx_param;

struct cmgfx_program {
    u32 magic;
    void *image;             /* private copy of the .fpo image (16-byte aligned) */
    u32 image_size;
    rsxFragmentProgram *fp;
    u8  *ucode;              /* inside image; constants are patched here */
    u32 ucode_size;
    u32 sampler_mask;        /* texture units read by the program */
    u32 nparams;
    cmgfx_param params[CMGFX_MAX_PARAMS];
    u32 dirty;               /* constants changed since the last upload */
    u32 static_offset;       /* for programs without constants: fixed copy in local memory */
    void *static_mem;
    u32 has_consts;
    u32 uploaded;            /* an instance exists in the ring ... */
    u32 upload_offset;       /* ... at this RSX offset ... */
    u32 upload_generation;   /* ... written in this ring generation */
};

typedef struct cmgfx_device {
    int initialized;
    cmgfx_config cfg;
    gcmContextData *ctx;
    void *host_mem;

    u32 display_w, display_h;
    u32 bb_w, bb_h;                       /* logical back buffer */
    u32 color_pitch;
    void *color_mem[2];
    u32 color_offset[2];
    u32 cur_fb;
    int first_flip;
    void *depth_mem;
    u32 depth_offset, depth_pitch, depth_w, depth_h;

    cmgfx_texture *offscreen_bb;          /* non-NULL when the back buffer is offscreen */
    int present_pass;                     /* rendering into the display buffer during present */
    cmgfx_texture *target;                /* current render target, NULL = back buffer */
    u32 target_w, target_h;
    s32 vp_x, vp_y, vp_w, vp_h;
    float vp_min, vp_max;

    cmgfx_blend blend;
    cmgfx_sampler sampler[CMGFX_MAX_TEXTURE_UNITS];
    cmgfx_texture *textures[CMGFX_MAX_TEXTURE_UNITS];
    cmgfx_program *program;               /* NULL = default sprite program */

    /* default sprite programs */
    rsxVertexProgram *vp;
    void *vp_ucode;
    rsxProgramConst *vp_row[4];
    u32 attr_pos, attr_color, attr_tex;
    cmgfx_program default_fp;

    /* sync */
    u32 fence_value;                      /* last fence value emitted */
    u32 barrier_value;
    u32 finish_value;

    cmgfx_ring vring;                     /* sprite vertices, main memory */
    cmgfx_ring pring;                     /* fragment program instances, RSX local memory */

    /* sprite batch */
    int batch_active;
    float xform[16];                      /* XNA matrix given to begin */
    cmgfx_texture *run_tex;               /* texture of the open run */
    u32 run_start;                        /* byte position of the run in the current vring chunk */
    u32 run_count;                        /* vertices in the open run */
    u32 bound_tex_unit0_offset;           /* last unit-0 texture bound in this batch (0 = none) */
    int state_emitted;                    /* render/program state emitted for this batch */

    cmgfx_texture *free_list;             /* textures waiting for their fence */
    cmgfx_stats stats;
    u64 tb_freq;

    /* texture memory (cmgfx_memory.c) */
    u32 local_limit;                      /* cap on stats.local_bytes_in_use, 0 = none */
    cmgfx_arena arenas[CMGFX_MAX_ARENAS]; /* [0] = rest of the rsxInit block */
} cmgfx_device;

extern cmgfx_device cmgfx_dev;

/* cmgfx.c */
u32  cmgfx_fence_emit(void);
int  cmgfx_fence_passed(u32 value);
void cmgfx_fence_wait(u32 value);
void cmgfx_apply_target(void);
void cmgfx_cmd_reserve(u32 bytes);   /* wrap the command buffer now if fewer bytes are left */
void cmgfx_apply_blend(void);
void cmgfx_collect(int force);
int  cmgfx_ring_fits(const cmgfx_ring *r, u32 bytes, u32 align);
void *cmgfx_ring_alloc(cmgfx_ring *r, u32 bytes, u32 align, u32 *offset_out, int *switched);
u64  cmgfx_timebase(void);

/* cmgfx_memory.c */
void cmgfx_mem_init(void);
int  cmgfx_mem_alloc(cmgfx_texture *t, u32 size, u32 align, int allow_main);
void cmgfx_mem_free(cmgfx_texture *t);

/* cmgfx_texture.c */
void cmgfx_bind_texture(u32 unit, cmgfx_texture *t);
int  cmgfx_texture_valid(const cmgfx_texture *t);
cmgfx_texture *cmgfx_texture_alloc_target(u32 w, u32 h, int *err);

/* cmgfx_program.c */
int  cmgfx_program_init_image(cmgfx_program *p, const void *fpo, u32 size);
void cmgfx_program_bind(cmgfx_program *p);
void cmgfx_program_release(cmgfx_program *p);

/* cmgfx_sprite.c */
void cmgfx_sprite_flush(void);
void cmgfx_sprite_reset(void);

/* "cmgfx: " + message, to the function set with cmgfx_set_log (default: stdout) */
void cmgfx_log(const char *fmt, ...) __attribute__((format(printf, 1, 2)));
#define CMGFX_LOG(...) cmgfx_log(__VA_ARGS__)

#endif
