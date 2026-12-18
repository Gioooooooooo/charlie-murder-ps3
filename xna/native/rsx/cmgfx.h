/*
 * cmgfx - native PS3 (RSX) graphics backend for the XNA 4.0 graphics subset used by
 * Charlie Murder (SpriteBatch, Texture2D, RenderTarget2D, GraphicsDevice, Effect).
 *
 * The managed XNA layer calls these functions through cil2c internal calls, so the
 * entry points take plain scalars where possible. XNA enum values are passed through
 * unchanged (the CMGFX_* constants below have the XNA 4.0 values, read from the
 * Microsoft.Xna.Framework.Graphics 4.0 assembly). Colours are XNA Color.PackedValue
 * (R in bits 0-7, G 8-15, B 16-23, A 24-31).
 *
 * Threading: single-threaded. Call everything from the thread that called cmgfx_init.
 * See docs/RSX-BACKEND.md for the GCM call sequences, memory placement and tests.
 */
#ifndef CMGFX_H
#define CMGFX_H

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define CMGFX_VERSION 1

/* ---- return codes ------------------------------------------------------------- */
#define CMGFX_OK          0
#define CMGFX_ERR_ARG    -1    /* bad argument */
#define CMGFX_ERR_NOMEM  -2    /* RSX local memory or main memory exhausted */
#define CMGFX_ERR_FORMAT -3    /* malformed or unsupported .rsxt / program image */
#define CMGFX_ERR_STATE  -4    /* call not allowed in the current state */
#define CMGFX_ERR_SYSTEM -5    /* a PSL1GHT / lv2 call failed */

/* ---- XNA 4.0 enum values ---------------------------------------------------------- */
/* Blend */
#define CMGFX_BLEND_ONE                       0
#define CMGFX_BLEND_ZERO                      1
#define CMGFX_BLEND_SOURCE_COLOR              2
#define CMGFX_BLEND_INVERSE_SOURCE_COLOR      3
#define CMGFX_BLEND_SOURCE_ALPHA              4
#define CMGFX_BLEND_INVERSE_SOURCE_ALPHA      5
#define CMGFX_BLEND_DESTINATION_COLOR         6
#define CMGFX_BLEND_INVERSE_DESTINATION_COLOR 7
#define CMGFX_BLEND_DESTINATION_ALPHA         8
#define CMGFX_BLEND_INVERSE_DESTINATION_ALPHA 9
#define CMGFX_BLEND_BLEND_FACTOR              10
#define CMGFX_BLEND_INVERSE_BLEND_FACTOR      11
#define CMGFX_BLEND_SOURCE_ALPHA_SATURATION   12
/* BlendFunction */
#define CMGFX_FUNC_ADD              0
#define CMGFX_FUNC_SUBTRACT         1
#define CMGFX_FUNC_REVERSE_SUBTRACT 2
#define CMGFX_FUNC_MIN              3
#define CMGFX_FUNC_MAX              4
/* ColorWriteChannels */
#define CMGFX_WRITE_RED   1
#define CMGFX_WRITE_GREEN 2
#define CMGFX_WRITE_BLUE  4
#define CMGFX_WRITE_ALPHA 8
#define CMGFX_WRITE_ALL   15
/* TextureFilter */
#define CMGFX_FILTER_LINEAR                          0
#define CMGFX_FILTER_POINT                           1
#define CMGFX_FILTER_ANISOTROPIC                     2
#define CMGFX_FILTER_LINEAR_MIP_POINT                3
#define CMGFX_FILTER_POINT_MIP_LINEAR                4
#define CMGFX_FILTER_MIN_LINEAR_MAG_POINT_MIP_LINEAR 5
#define CMGFX_FILTER_MIN_LINEAR_MAG_POINT_MIP_POINT  6
#define CMGFX_FILTER_MIN_POINT_MAG_LINEAR_MIP_LINEAR 7
#define CMGFX_FILTER_MIN_POINT_MAG_LINEAR_MIP_POINT  8
/* TextureAddressMode */
#define CMGFX_ADDRESS_WRAP   0
#define CMGFX_ADDRESS_CLAMP  1
#define CMGFX_ADDRESS_MIRROR 2
/* SpriteEffects */
#define CMGFX_SPRITE_NONE   0
#define CMGFX_SPRITE_FLIP_H 1
#define CMGFX_SPRITE_FLIP_V 2
/* ClearOptions */
#define CMGFX_CLEAR_TARGET  1
#define CMGFX_CLEAR_DEPTH   2
#define CMGFX_CLEAR_STENCIL 4
/* SurfaceFormat (only those the content uses; .rsxt files carry their own GCM format) */
#define CMGFX_SURFACE_COLOR 0

#define CMGFX_MAX_TEXTURE_UNITS 16

/* ---- objects ------------------------------------------------------------------- */
typedef struct cmgfx_texture cmgfx_texture;   /* Texture2D or RenderTarget2D */
typedef struct cmgfx_program cmgfx_program;   /* external RSX fragment program (Effect pass) */

/* ---- device ------------------------------------------------------------------- */
typedef struct cmgfx_config {
    uint32_t backbuffer_width;     /* logical back buffer; 0 = display size. The game asks for 1280x720. */
    uint32_t backbuffer_height;
    uint32_t vsync;                /* 1 = flip on vblank (SynchronizeWithVerticalRetrace) */
    uint32_t command_buffer_size;  /* bytes, multiple of 1 MB recommended; default 1 MB */
    uint32_t io_size;              /* main-memory block given to rsxInit, incl. the command buffer; default 32 MB */
    uint32_t vertex_ring_size;     /* sprite vertex ring (main memory, gcmMapMainMemory); default 4 MB */
    uint32_t program_ring_size;    /* fragment-program instance ring (RSX local memory); default 256 KB */
    uint32_t force_offscreen;      /* 1 = always render into an offscreen back buffer and scale at present */
    uint32_t present_filter;       /* CMGFX_FILTER_LINEAR or _POINT for the scaled present */
    uint32_t local_limit;          /* bytes of RSX local memory textures and render targets may take;
                                      0 = no cap (the whole local heap). A test option: see
                                      cmgfx_set_local_limit. */
    uint32_t main_limit;           /* main memory mapped for textures beyond the rsxInit block when
                                      local memory is full; default 128 MB */
} cmgfx_config;

typedef struct cmgfx_stats {
    uint64_t frames;
    uint64_t draw_calls;           /* rsxDrawVertexArray calls */
    uint64_t sprites;
    uint64_t vertex_chunk_switches;
    uint64_t fence_waits;          /* times the PPU had to wait for the RSX (ring reuse) */
    uint64_t fence_wait_us;
    uint64_t program_uploads;      /* fragment program instances written to the ring */
    uint64_t timeouts;             /* RSX waits that gave up (fence, finish, flip, wrap): RSX hung */
    uint64_t cmd_wraps;            /* command buffer wrap-arounds */
    uint32_t local_bytes_in_use;   /* RSX local memory held by textures / targets */
    uint32_t textures_alive;       /* textures and render targets, wherever their data is */
    uint32_t main_bytes_in_use;    /* texture data in main memory (GCM_LOCATION_CELL) */
    uint32_t textures_in_main;     /* textures whose data is in main memory */
    uint32_t main_mapped_bytes;    /* main memory mapped for textures (arenas, without the rsxInit block) */
    uint32_t local_fallbacks;      /* textures placed in main memory because local memory was full */
    uint32_t forced_collects;      /* full RSX finishes to free pending textures under memory pressure */
} cmgfx_stats;

/* Where cmgfx's own messages go (init, memory placement, timeouts); NULL = stdout. The game
   sends them to its run log, which on the PS3 can be read while the program runs. */
void cmgfx_set_log(void (*fn)(const char *text));

void cmgfx_config_defaults(cmgfx_config *cfg);
int  cmgfx_init(const cmgfx_config *cfg);
/* Flat form for internal calls: defaults plus the back buffer size and vsync
   (GraphicsDeviceManager.PreferredBackBufferWidth/Height, SynchronizeWithVerticalRetrace). */
int  cmgfx_init_default(uint32_t backbuffer_width, uint32_t backbuffer_height, uint32_t vsync);
void cmgfx_shutdown(void);
void cmgfx_display_size(uint32_t *w, uint32_t *h);
void cmgfx_backbuffer_size(uint32_t *w, uint32_t *h);
void cmgfx_get_stats(cmgfx_stats *out);

/* Ends the frame: scales the offscreen back buffer if there is one, queues the flip
   (vsync or not, from the config), waits for the previous flip, frees resources whose
   last use the RSX has passed, and makes the back buffer the render target again. */
void cmgfx_present(void);

/* Blocks until the RSX has executed everything queued so far. */
void cmgfx_finish(void);

/* PC: 1 after the window was closed. PS3: always 0 (the XNA layer handles
   SYSUTIL_EXIT_GAME through sysutil itself). */
int cmgfx_quit_requested(void);

/* GraphicsDevice.Clear: options = CMGFX_CLEAR_*, color = packed XNA colour. */
void cmgfx_clear(uint32_t options, uint32_t color, float depth, uint32_t stencil);

/* GraphicsDevice.Viewport (x, y from the top-left of the current target). */
void cmgfx_set_viewport(int32_t x, int32_t y, int32_t w, int32_t h, float min_depth, float max_depth);
void cmgfx_get_viewport(int32_t *x, int32_t *y, int32_t *w, int32_t *h);

/* GraphicsDevice.SetRenderTarget: NULL = back buffer. Resets the viewport to the whole
   target, as XNA 4.0 does. Switching away from a render target inserts an RSX barrier so
   its pixels can be sampled afterwards. */
int  cmgfx_set_render_target(cmgfx_texture *rt);
cmgfx_texture *cmgfx_get_render_target(void);

/* BlendState (flat form for internal calls). factor = BlendFactor (packed XNA colour). */
void cmgfx_set_blend_state(int32_t color_src, int32_t color_dst, int32_t color_func,
                           int32_t alpha_src, int32_t alpha_dst, int32_t alpha_func,
                           uint32_t factor, uint32_t write_channels);
/* Presets with the XNA field values. */
void cmgfx_set_blend_opaque(void);            /* One, Zero, Add (blending disabled) */
void cmgfx_set_blend_alpha(void);             /* One, InverseSourceAlpha (premultiplied) */
void cmgfx_set_blend_additive(void);          /* SourceAlpha, One */
void cmgfx_set_blend_nonpremultiplied(void);  /* SourceAlpha, InverseSourceAlpha */

/* SamplerState for a texture unit. max_aniso is used by the anisotropic filter;
   max_mip_level = most detailed mip level allowed (XNA MaxMipLevel). */
void cmgfx_set_sampler_state(uint32_t unit, int32_t filter, int32_t address_u, int32_t address_v,
                             int32_t address_w, int32_t max_aniso, float mip_lod_bias,
                             int32_t max_mip_level);

/* GraphicsDevice.Textures[unit] (unit 0 is overwritten by sprite drawing). */
void cmgfx_set_texture(uint32_t unit, cmgfx_texture *tex);

/* ---- textures ------------------------------------------------------------------- */
/* Creates a texture from a .rsxt image (docs/CONTENT.md section 6). The bytes are
   copied into RSX local memory; the caller keeps ownership of data. */
cmgfx_texture *cmgfx_texture_create_rsxt(const void *data, uint32_t size, int *err);

/* Creates a texture from raw RSX-ready level data: gcm_format is a CELL_GCM_TEXTURE_*
   value including LN for linear layouts, pitch is 0 for swizzled data, remap is the
   GCM remap word (0xAAE4 = identity). */
cmgfx_texture *cmgfx_texture_create_raw(uint32_t width, uint32_t height, uint32_t levels,
                                        uint32_t gcm_format, uint32_t pitch, uint32_t remap,
                                        const void *data, uint32_t size, int *err);

/* RenderTarget2D(device, w, h): SurfaceFormat.Color, no depth, no mips, linear,
   A8R8G8B8 in RSX local memory. Usable as a texture. */
cmgfx_texture *cmgfx_render_target_create(uint32_t width, uint32_t height, int *err);

/* Frees the texture once the RSX has passed its last possible use (deferred). */
void cmgfx_texture_destroy(cmgfx_texture *tex);

/* Where texture data goes (docs/RSX-BACKEND.md section 4): RSX local memory first. When it
   does not fit (the local heap is exhausted, or the cap below would be exceeded), textures
   whose destruction is pending are freed after an RSX finish and local memory is tried
   again; then the texture goes to main memory mapped for the RSX (GCM_LOCATION_CELL).
   Render targets always stay in local memory. On the PC the placement is bookkeeping only
   (OpenGL decides), so the same logs and statistics come out of a capped run. */

/* Caps the RSX local memory textures and render targets may take (bytes; 0 = no cap).
   Applies to allocations made after the call. Used to test the main-memory fallback. */
void cmgfx_set_local_limit(uint32_t bytes);
/* 1 if the texture's data is in main memory, 0 if it is in RSX local memory. */
int  cmgfx_texture_in_main_memory(const cmgfx_texture *tex);

uint32_t cmgfx_texture_width(const cmgfx_texture *tex);
uint32_t cmgfx_texture_height(const cmgfx_texture *tex);
uint32_t cmgfx_texture_levels(const cmgfx_texture *tex);
uint32_t cmgfx_texture_gcm_format(const cmgfx_texture *tex);
int      cmgfx_texture_is_render_target(const cmgfx_texture *tex);

/* Copies pixels of a render target (or the back buffer if rt == NULL) to out as
   0xAARRGGBB words, after waiting for the RSX. For tests and screenshots; slow on
   hardware (PPU reads of RSX local memory). */
int cmgfx_read_pixels(cmgfx_texture *rt, uint32_t x, uint32_t y, uint32_t w, uint32_t h,
                      uint32_t *out);
/* Same for the display buffer flipped by the last cmgfx_present (what is on screen). */
int cmgfx_read_front(uint32_t x, uint32_t y, uint32_t w, uint32_t h, uint32_t *out);

/* ---- sprite batch ----------------------------------------------------------------- */
/* SpriteBatch.Begin(...) (state is taken from the device: blend, unit-0 sampler, program).
   transform = 16 floats in XNA Matrix field order (M11, M12, ..., M44), NULL = identity.
   Sprites are batched per texture; a draw call is issued when the texture changes, the
   vertex ring chunk is full, or at cmgfx_sprite_end. */
int  cmgfx_sprite_begin(const float *transform);

/* SpriteBatch.Draw. (x, y) = position (or destinationRectangle.X/Y); (w, h) = drawn size
   in pixels (source size x scale, or destinationRectangle size); source rectangle in
   texels; origin in source-rectangle texels (scaled by w/src_w, h/src_h); rotation in
   radians, clockwise on screen; effects = CMGFX_SPRITE_FLIP_* (flips texture coordinates
   only, as XNA 4.0 does); color = packed XNA colour multiplied with the texel. */
void cmgfx_sprite_draw(cmgfx_texture *tex, float x, float y, float w, float h,
                       float src_x, float src_y, float src_w, float src_h,
                       uint32_t color, float rotation, float origin_x, float origin_y,
                       uint32_t effects);

void cmgfx_sprite_end(void);

/* Draws tex (whole texture) into the rectangle of the current target, with the given
   filter, opaque, no transform. Used by the scaled present; the state set with
   cmgfx_set_blend_* / sampler unit 0 / program is saved and restored. */
void cmgfx_blit(cmgfx_texture *tex, float x, float y, float w, float h, int32_t filter);

/* ---- external fragment programs (Effect hook) --------------------------------------- */
/* Wraps a cgcomp fragment program image (.fpo, rsxFragmentProgram + tables, big-endian).
   The image is copied. Contract with the sprite vertex program: inputs TEXCOORD0
   (float2 uv) and COLOR0 (vertex colour); the sprite texture is on TEXUNIT0; other
   samplers read the textures set with cmgfx_set_texture on their units. */
cmgfx_program *cmgfx_program_create(const void *fpo, uint32_t size, int *err);
void cmgfx_program_destroy(cmgfx_program *p);

/* Returns a parameter handle (>= 0) for a uniform of the program, or -1. */
int32_t cmgfx_program_find_param(const cmgfx_program *p, const char *name);
/* Returns the texture unit of a sampler uniform, or -1. */
int32_t cmgfx_program_find_sampler(const cmgfx_program *p, const char *name);
/* Sets 1-4 floats of a parameter (EffectParameter.SetValue). Takes effect for the
   sprites drawn after the call. The values are patched into a private copy of the
   microcode on the PPU; each draw batch gets its own copy in an RSX-local ring, so
   rsxSetFragmentProgramParameter (broken in this PSL1GHT build) is never used. */
void cmgfx_program_set_param(cmgfx_program *p, int32_t param, const float *v, uint32_t count);
void cmgfx_program_set_float(cmgfx_program *p, int32_t param, float v);

/* Selects the fragment program for sprite drawing; NULL = the default sprite program
   (texel x vertex colour). */
void cmgfx_set_program(cmgfx_program *p);

#ifdef __cplusplus
}
#endif

#endif /* CMGFX_H */
