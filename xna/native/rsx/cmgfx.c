/*
 * cmgfx.c - device: RSX/video initialisation, render targets, viewport, clear, blend and
 * sampler state, fences and rings, present/flip.
 */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <stdarg.h>
#include <malloc.h>
#include <unistd.h>

#include <sysutil/video.h>
#include <sys/systime.h>

#include "cmgfx_internal.h"
#include "cmgfx_sprite_vpo.h"
#include "cmgfx_sprite_fpo.h"

cmgfx_device cmgfx_dev;
#define D cmgfx_dev

#define MB (1024u * 1024u)
#define FENCE_TIMEOUT_US 3000000u

static u32 align_up(u32 v, u32 a) { return (v + a - 1) & ~(a - 1); }

static void (*log_fn)(const char *text);

void cmgfx_set_log(void (*fn)(const char *text)) { log_fn = fn; }

void cmgfx_log(const char *fmt, ...)
{
    char buf[512];
    va_list ap;
    memcpy(buf, "cmgfx: ", 7);
    va_start(ap, fmt);
    vsnprintf(buf + 7, sizeof(buf) - 7, fmt, ap);
    va_end(ap);
    if (log_fn)
        log_fn(buf);
    else
        fputs(buf, stdout);
}

u64 cmgfx_timebase(void)
{
    u64 tb;
    __asm__ volatile("mftb %0" : "=r"(tb));
    return tb;
}

static vu32 *label_ptr(u8 index) { return (vu32 *)gcmGetLabelAddress(index); }

/* ---- fences -------------------------------------------------------------------- */

u32 cmgfx_fence_emit(void)
{
    cmgfx_cmd_reserve(256);
    u32 v = ++D.fence_value;
    if (v == 0)                          /* 0 means "no fence" */
        v = ++D.fence_value;
    rsxSetWriteBackendLabel(D.ctx, CMGFX_LABEL_FENCE, v);
    return v;
}

int cmgfx_fence_passed(u32 value)
{
    if (value == 0)
        return 1;
    return (s32)(*label_ptr(CMGFX_LABEL_FENCE) - value) >= 0;
}

void cmgfx_fence_wait(u32 value)
{
    if (cmgfx_fence_passed(value))
        return;
    rsxFlushBuffer(D.ctx);
    u64 t0 = cmgfx_timebase();
    u64 limit = D.tb_freq / 1000000u * FENCE_TIMEOUT_US;
    D.stats.fence_waits++;
    while (!cmgfx_fence_passed(value)) {
        usleep(10);
        if (cmgfx_timebase() - t0 > limit) {
            CMGFX_LOG("fence wait timeout (want %u, label %u)\n", value, *label_ptr(CMGFX_LABEL_FENCE));
            D.stats.timeouts++;
            break;
        }
    }
    D.stats.fence_wait_us += (cmgfx_timebase() - t0) * 1000000u / D.tb_freq;
}

void cmgfx_finish(void)
{
    if (!D.initialized)
        return;
    cmgfx_cmd_reserve(256);
    u32 v = ++D.finish_value;
    rsxSetWriteBackendLabel(D.ctx, CMGFX_LABEL_FINISH, v);
    rsxFlushBuffer(D.ctx);
    u64 t0 = cmgfx_timebase();
    u64 limit = D.tb_freq / 1000000u * FENCE_TIMEOUT_US;
    while (*label_ptr(CMGFX_LABEL_FINISH) != v) {
        usleep(20);
        if (cmgfx_timebase() - t0 > limit) {
            CMGFX_LOG("finish timeout (want %u, label %u)\n", v, *label_ptr(CMGFX_LABEL_FINISH));
            D.stats.timeouts++;
            break;
        }
    }
}

/* Makes everything rendered so far visible to texture reads (render target -> texture):
   the FIFO waits until the backend has written the label, then the texture cache is
   invalidated. */
static void rt_barrier(void)
{
    cmgfx_cmd_reserve(256);
    u32 v = ++D.barrier_value;
    rsxSetWriteBackendLabel(D.ctx, CMGFX_LABEL_BARRIER, v);
    rsxSetWaitLabel(D.ctx, CMGFX_LABEL_BARRIER, v);
    rsxInvalidateTextureCache(D.ctx, GCM_INVALIDATE_TEXTURE);
}

/* ---- command buffer ---------------------------------------------------------------- */

/* The command buffer is used as one ring, [cb_begin, cb_limit), wrapped by cmgfx itself
   between PSL1GHT calls: cmgfx_cmd_reserve() writes a JUMP back to cb_begin, points PUT at
   cb_begin and waits until the RSX has executed everything up to the jump (GET ==
   cb_begin), so the PPU never overwrites commands the RSX has not read yet.

   The context callback cannot do this. In this PSL1GHT build the rsxSet* functions keep
   the old `current` in a register across the callback (the context fields are declared
   __restrict) and write the command there, then set current = old + size: any callback
   that moves `current` is undone, and the stream runs past the end of the buffer. With the
   system callback (32 KB segments) this sent the RSX into the vertex ring in RPCS3 ("FIFO
   error: possible desync"). The callback installed here is only a safety net: it gives the
   command that hit the limit some extra room and logs it. */
static u32 *cb_begin, *cb_limit, *cb_hard_end;
static u32 cb_begin_off;

#define CMD_SLACK (64u * 1024u)   /* reserve() wraps when less than this is left */

static void cmd_wrap(void)
{
    gcmControlRegister *ctrl = gcmGetControlRegister();
    u32 *cur = D.ctx->current;
    *cur = 0x20000000u | cb_begin_off;           /* JUMP to cb_begin */
    __asm__ volatile("sync" ::: "memory");
    ctrl->put = cb_begin_off;
    u64 t0 = cmgfx_timebase();
    while (ctrl->get != cb_begin_off) {
        usleep(20);
        if (cmgfx_timebase() - t0 > D.tb_freq * 3) {
            CMGFX_LOG("command buffer wrap: RSX did not reach the start (GET 0x%08x PUT 0x%08x)\n",
                      ctrl->get, ctrl->put);
            D.stats.timeouts++;
            break;
        }
    }
    D.ctx->current = cb_begin;
    D.ctx->end = cb_hard_end;
    D.stats.cmd_wraps++;
}

void cmgfx_cmd_reserve(u32 bytes)
{
    if ((u8 *)D.ctx->current + bytes + CMD_SLACK > (u8 *)cb_limit)
        cmd_wrap();
}

static s32 cmd_buffer_callback(gcmContextData *ctx, u32 count)
{
    CMGFX_LOG("command buffer: %u words did not fit before a reserve point (current %p)\n",
              count, (void *)ctx->current);
    ctx->end = cb_limit;                         /* the emergency room after cb_hard_end */
    return 0;
}
/* ---- rings --------------------------------------------------------------------- */

static void ring_setup(cmgfx_ring *r, void *base, u32 offset, u32 location, u32 size, u32 nchunks)
{
    memset(r, 0, sizeof(*r));
    r->base = (u8 *)base;
    r->offset = offset;
    r->location = location;
    r->nchunks = nchunks;
    r->chunk_size = (size / nchunks) & ~127u;
    r->size = r->chunk_size * nchunks;
}

int cmgfx_ring_fits(const cmgfx_ring *r, u32 bytes, u32 align)
{
    return align_up(r->pos, align) + bytes <= r->chunk_size;
}

/* Allocates bytes in the current chunk. When the chunk is full it is closed with a fence
   (emitted after every command that reads it, which the caller must have issued) and the
   next chunk is reused once the RSX has passed the fence that closed it last time. */
void *cmgfx_ring_alloc(cmgfx_ring *r, u32 bytes, u32 align, u32 *offset_out, int *switched)
{
    u32 pos = align_up(r->pos, align);
    if (switched)
        *switched = 0;
    if (bytes > r->chunk_size)
        return NULL;
    if (pos + bytes > r->chunk_size) {
        r->fence[r->chunk] = cmgfx_fence_emit();
        r->chunk = (r->chunk + 1) % r->nchunks;
        r->generation++;
        cmgfx_fence_wait(r->fence[r->chunk]);
        r->fence[r->chunk] = 0;
        pos = 0;
        if (switched)
            *switched = 1;
        if (r == &D.vring)
            D.stats.vertex_chunk_switches++;
    }
    r->pos = pos + bytes;
    u32 at = r->chunk * r->chunk_size + pos;
    *offset_out = r->offset + at;
    return r->base + at;
}

/* ---- state helpers ------------------------------------------------------------- */

static u32 xna_to_argb(u32 p)
{
    u32 r = p & 0xff, g = (p >> 8) & 0xff, b = (p >> 16) & 0xff, a = p >> 24;
    return (a << 24) | (r << 16) | (g << 8) | b;
}

static u16 gcm_blend_factor(s32 b)
{
    switch (b) {
    case CMGFX_BLEND_ONE:                       return GCM_ONE;
    case CMGFX_BLEND_ZERO:                      return GCM_ZERO;
    case CMGFX_BLEND_SOURCE_COLOR:              return GCM_SRC_COLOR;
    case CMGFX_BLEND_INVERSE_SOURCE_COLOR:      return GCM_ONE_MINUS_SRC_COLOR;
    case CMGFX_BLEND_SOURCE_ALPHA:              return GCM_SRC_ALPHA;
    case CMGFX_BLEND_INVERSE_SOURCE_ALPHA:      return GCM_ONE_MINUS_SRC_ALPHA;
    case CMGFX_BLEND_DESTINATION_COLOR:         return GCM_DST_COLOR;
    case CMGFX_BLEND_INVERSE_DESTINATION_COLOR: return GCM_ONE_MINUS_DST_COLOR;
    case CMGFX_BLEND_DESTINATION_ALPHA:         return GCM_DST_ALPHA;
    case CMGFX_BLEND_INVERSE_DESTINATION_ALPHA: return GCM_ONE_MINUS_DST_ALPHA;
    case CMGFX_BLEND_BLEND_FACTOR:              return GCM_CONSTANT_COLOR;
    case CMGFX_BLEND_INVERSE_BLEND_FACTOR:      return GCM_ONE_MINUS_CONSTANT_COLOR;
    case CMGFX_BLEND_SOURCE_ALPHA_SATURATION:   return GCM_SRC_ALPHA_SATURATE;
    }
    return GCM_ONE;
}

static u16 gcm_blend_func(s32 f)
{
    switch (f) {
    case CMGFX_FUNC_ADD:              return GCM_FUNC_ADD;
    case CMGFX_FUNC_SUBTRACT:         return GCM_FUNC_SUBTRACT;
    case CMGFX_FUNC_REVERSE_SUBTRACT: return GCM_FUNC_REVERSE_SUBTRACT;
    case CMGFX_FUNC_MIN:              return GCM_FUNC_MIN;
    case CMGFX_FUNC_MAX:              return GCM_FUNC_MAX;
    }
    return GCM_FUNC_ADD;
}

/* Emits the current blend state (called when a sprite batch emits its state). */
void cmgfx_apply_blend(void)
{
    const cmgfx_blend *b = &D.blend;
    int replace = b->color_src == CMGFX_BLEND_ONE && b->color_dst == CMGFX_BLEND_ZERO &&
                  b->color_func == CMGFX_FUNC_ADD && b->alpha_src == CMGFX_BLEND_ONE &&
                  b->alpha_dst == CMGFX_BLEND_ZERO && b->alpha_func == CMGFX_FUNC_ADD;
    if (replace) {
        rsxSetBlendEnable(D.ctx, GCM_FALSE);
    } else {
        rsxSetBlendEnable(D.ctx, GCM_TRUE);
        rsxSetBlendFunc(D.ctx, gcm_blend_factor(b->color_src), gcm_blend_factor(b->color_dst),
                        gcm_blend_factor(b->alpha_src), gcm_blend_factor(b->alpha_dst));
        rsxSetBlendEquation(D.ctx, gcm_blend_func(b->color_func), gcm_blend_func(b->alpha_func));
        rsxSetBlendColor(D.ctx, xna_to_argb(b->factor), 0);
    }
    u32 mask = 0;
    if (b->write_channels & CMGFX_WRITE_RED)   mask |= GCM_COLOR_MASK_R;
    if (b->write_channels & CMGFX_WRITE_GREEN) mask |= GCM_COLOR_MASK_G;
    if (b->write_channels & CMGFX_WRITE_BLUE)  mask |= GCM_COLOR_MASK_B;
    if (b->write_channels & CMGFX_WRITE_ALPHA) mask |= GCM_COLOR_MASK_A;
    rsxSetColorMask(D.ctx, mask);
}

void cmgfx_set_blend_state(s32 cs, s32 cd, s32 cf, s32 as, s32 ad, s32 af, u32 factor, u32 channels)
{
    D.blend.color_src = cs; D.blend.color_dst = cd; D.blend.color_func = cf;
    D.blend.alpha_src = as; D.blend.alpha_dst = ad; D.blend.alpha_func = af;
    D.blend.factor = factor; D.blend.write_channels = channels;
    if (D.batch_active) {
        cmgfx_sprite_flush();
        D.state_emitted = 0;
    }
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

void cmgfx_set_sampler_state(u32 unit, s32 filter, s32 au, s32 av, s32 aw, s32 max_aniso,
                             float mip_bias, s32 max_mip_level)
{
    if (unit >= CMGFX_MAX_TEXTURE_UNITS)
        return;
    if (D.batch_active)
        cmgfx_sprite_flush();
    cmgfx_sampler *s = &D.sampler[unit];
    s->filter = filter;
    s->address_u = au;
    s->address_v = av;
    s->address_w = aw;
    s->max_aniso = max_aniso;
    s->mip_bias = mip_bias;
    s->max_mip_level = max_mip_level;
    if (D.batch_active)
        D.bound_tex_unit0_offset = 0;   /* rebind unit 0 with the new sampler */
}

void cmgfx_set_texture(u32 unit, cmgfx_texture *tex)
{
    if (unit >= CMGFX_MAX_TEXTURE_UNITS)
        return;
    if (D.batch_active)
        cmgfx_sprite_flush();
    D.textures[unit] = cmgfx_texture_valid(tex) ? tex : NULL;
}

/* ---- render targets and viewport ------------------------------------------------ */

void cmgfx_apply_target(void)
{
    cmgfx_cmd_reserve(1024);
    u32 offset, pitch, w, h;
    if (D.present_pass || (!D.target && !D.offscreen_bb)) {
        offset = D.color_offset[D.cur_fb];
        pitch = D.color_pitch;
        w = D.display_w;
        h = D.display_h;
    } else {
        cmgfx_texture *t = D.target ? D.target : D.offscreen_bb;
        offset = t->offset;
        pitch = t->pitch;
        w = t->width;
        h = t->height;
    }
    gcmSurface sf;
    memset(&sf, 0, sizeof(sf));
    sf.colorFormat = GCM_SURFACE_A8R8G8B8;
    sf.colorTarget = GCM_SURFACE_TARGET_0;
    sf.colorLocation[0] = GCM_LOCATION_RSX;
    sf.colorOffset[0] = offset;
    sf.colorPitch[0] = pitch;
    for (int i = 1; i < GCM_MAX_MRT_COUNT; i++) {
        sf.colorLocation[i] = GCM_LOCATION_RSX;
        sf.colorOffset[i] = offset;
        sf.colorPitch[i] = 64;
    }
    sf.depthFormat = GCM_SURFACE_ZETA_Z24S8;
    sf.depthLocation = GCM_LOCATION_RSX;
    sf.depthOffset = D.depth_offset;
    sf.depthPitch = D.depth_pitch;
    sf.type = GCM_SURFACE_TYPE_LINEAR;
    sf.antiAlias = GCM_SURFACE_CENTER_1;
    sf.width = w;
    sf.height = h;
    sf.x = 0;
    sf.y = 0;
    rsxSetSurface(D.ctx, &sf);
    D.target_w = w;
    D.target_h = h;
}

void cmgfx_set_viewport(s32 x, s32 y, s32 w, s32 h, float mn, float mx)
{
    if (!D.initialized)
        return;
    if (D.batch_active)
        cmgfx_sprite_flush();
    if (w <= 0 || h <= 0)
        return;
    cmgfx_cmd_reserve(1024);
    D.vp_x = x; D.vp_y = y; D.vp_w = w; D.vp_h = h;
    D.vp_min = mn; D.vp_max = mx;
    /* Top-left origin: NDC y = +1 maps to row y (memory row 0 is the top of the image). */
    float scale[4]  = { w * 0.5f, h * -0.5f, (mx - mn) * 0.5f, 0.0f };
    float offset[4] = { x + w * 0.5f, y + h * 0.5f, (mx + mn) * 0.5f, 0.0f };
    rsxSetViewport(D.ctx, (u16)x, (u16)y, (u16)w, (u16)h, mn, mx, scale, offset);
    rsxSetScissor(D.ctx, (u16)x, (u16)y, (u16)w, (u16)h);
    for (int i = 0; i < 8; i++)
        rsxSetViewportClip(D.ctx, i, (u16)D.target_w, (u16)D.target_h);
    D.state_emitted = 0;   /* projection depends on the viewport */
}

void cmgfx_get_viewport(s32 *x, s32 *y, s32 *w, s32 *h)
{
    if (x) *x = D.vp_x;
    if (y) *y = D.vp_y;
    if (w) *w = D.vp_w;
    if (h) *h = D.vp_h;
}

int cmgfx_set_render_target(cmgfx_texture *rt)
{
    if (!D.initialized)
        return CMGFX_ERR_STATE;
    if (rt && (!cmgfx_texture_valid(rt) || !rt->is_render_target))
        return CMGFX_ERR_ARG;
    if (D.batch_active)
        return CMGFX_ERR_STATE;   /* XNA: not allowed between Begin and End */
    int leaving_texture = (D.target != NULL) || (D.offscreen_bb != NULL && rt != NULL);
    if (rt != D.target || leaving_texture) {
        if (leaving_texture)
            rt_barrier();
        D.target = rt;
        cmgfx_apply_target();
    }
    cmgfx_set_viewport(0, 0, (s32)D.target_w, (s32)D.target_h, 0.0f, 1.0f);
    return CMGFX_OK;
}

cmgfx_texture *cmgfx_get_render_target(void) { return D.target; }

void cmgfx_clear(u32 options, u32 color, float depth, u32 stencil)
{
    if (!D.initialized)
        return;
    if (D.batch_active)
        cmgfx_sprite_flush();
    cmgfx_cmd_reserve(256);
    u32 mask = 0;
    if (options & CMGFX_CLEAR_TARGET) {
        mask |= GCM_CLEAR_R | GCM_CLEAR_G | GCM_CLEAR_B | GCM_CLEAR_A;
        rsxSetClearColor(D.ctx, xna_to_argb(color));
    }
    if (options & (CMGFX_CLEAR_DEPTH | CMGFX_CLEAR_STENCIL)) {
        if (options & CMGFX_CLEAR_DEPTH)   mask |= GCM_CLEAR_Z;
        if (options & CMGFX_CLEAR_STENCIL) mask |= GCM_CLEAR_S;
        if (depth < 0.0f) depth = 0.0f;
        if (depth > 1.0f) depth = 1.0f;
        rsxSetClearDepthStencil(D.ctx, ((u32)(depth * 16777215.0f) << 8) | (stencil & 0xff));
    }
    if (!mask)
        return;
    rsxSetColorMask(D.ctx, GCM_COLOR_MASK_R | GCM_COLOR_MASK_G | GCM_COLOR_MASK_B | GCM_COLOR_MASK_A);
    rsxClearSurface(D.ctx, mask);
    D.state_emitted = 0;   /* colour mask is part of the blend state */
}

/* ---- init / present ------------------------------------------------------------- */

void cmgfx_config_defaults(cmgfx_config *c)
{
    memset(c, 0, sizeof(*c));
    c->backbuffer_width = 0;
    c->backbuffer_height = 0;
    c->vsync = 1;
    c->command_buffer_size = 1 * MB;
    c->io_size = 32 * MB;
    c->vertex_ring_size = 4 * MB;
    c->program_ring_size = 256 * 1024;
    c->force_offscreen = 0;
    c->present_filter = CMGFX_FILTER_LINEAR;
    c->local_limit = 0;
    c->main_limit = 128 * MB;
}

static void wait_label_now(u8 index, u32 value)
{
    rsxSetWriteBackendLabel(D.ctx, index, value);
    rsxFlushBuffer(D.ctx);
    while (*label_ptr(index) != value)
        usleep(30);
}

int cmgfx_init(const cmgfx_config *cfg_in)
{
    if (D.initialized)
        return CMGFX_ERR_STATE;
    memset(&D, 0, sizeof(D));
    if (cfg_in)
        D.cfg = *cfg_in;
    else
        cmgfx_config_defaults(&D.cfg);
    cmgfx_config *c = &D.cfg;
    if (!c->command_buffer_size) c->command_buffer_size = 1 * MB;
    if (!c->io_size) c->io_size = 32 * MB;
    if (!c->vertex_ring_size) c->vertex_ring_size = 4 * MB;
    if (!c->program_ring_size) c->program_ring_size = 256 * 1024;
    c->io_size = align_up(c->io_size, MB);
    c->vertex_ring_size = align_up(c->vertex_ring_size, MB);
    D.tb_freq = sysGetTimebaseFrequency();
    if (!D.tb_freq)
        D.tb_freq = 79800000u;

    /* 1. GCM context: command buffer at the start of an I/O-mapped main memory block */
    D.host_mem = memalign(MB, c->io_size);
    if (!D.host_mem)
        return CMGFX_ERR_NOMEM;
    s32 rc = rsxInit(&D.ctx, c->command_buffer_size, c->io_size, D.host_mem);
    if (rc != 0 || !D.ctx) {
        CMGFX_LOG("rsxInit failed (%d)\n", rc);
        return CMGFX_ERR_SYSTEM;
    }
    *label_ptr(CMGFX_LABEL_FENCE) = 0;
    *label_ptr(CMGFX_LABEL_BARRIER) = 0;
    *label_ptr(CMGFX_LABEL_FINISH) = 0;
    /* one ring over the whole command buffer, with cmgfx's own wrap callback; the first
       4 KB of the block stay reserved as the system set them up */
    cb_begin = D.ctx->begin;
    cb_limit = (u32 *)((u8 *)D.host_mem + c->command_buffer_size - 64);
    cb_hard_end = (u32 *)((u8 *)cb_limit - 16 * 1024);
    rsxAddressToOffset(cb_begin, &cb_begin_off);
    D.ctx->end = cb_hard_end;
    /* as rsxSetupContextData does: the 32-bit descriptor 16 bytes into the function's OPD */
    D.ctx->callback = (gcmContextCallback)((u64)cmd_buffer_callback + 16);
    cmgfx_mem_init();   /* texture placement: local memory, then main memory (cmgfx_memory.c) */

    /* 2. video mode */
    videoState state;
    videoResolution res;
    if (videoGetState(0, 0, &state) != 0 || state.state != 0)
        return CMGFX_ERR_SYSTEM;
    if (videoGetResolution(state.displayMode.resolution, &res) != 0)
        return CMGFX_ERR_SYSTEM;
    D.display_w = res.width;
    D.display_h = res.height;
    D.color_pitch = align_up(D.display_w * 4, 64);

    videoConfiguration vcfg;
    memset(&vcfg, 0, sizeof(vcfg));
    vcfg.resolution = state.displayMode.resolution;
    vcfg.format = VIDEO_BUFFER_FORMAT_XRGB;
    vcfg.pitch = D.color_pitch;
    vcfg.aspect = state.displayMode.aspect;
    /* idle the RSX before changing the video configuration */
    rsxSetWriteBackendLabel(D.ctx, CMGFX_LABEL_FINISH, 1);
    rsxSetWaitLabel(D.ctx, CMGFX_LABEL_FINISH, 1);
    wait_label_now(CMGFX_LABEL_FINISH, 2);
    D.finish_value = 2;
    if (videoConfigure(0, &vcfg, NULL, 0) != 0)
        return CMGFX_ERR_SYSTEM;
    videoGetState(0, 0, &state);
    gcmSetFlipMode(c->vsync ? GCM_FLIP_VSYNC : GCM_FLIP_HSYNC);

    /* 3. display buffers (scanned out) and the depth buffer, RSX local memory */
    for (int i = 0; i < 2; i++) {
        D.color_mem[i] = rsxMemalign(64 * 1024, align_up(D.color_pitch * D.display_h, 64 * 1024));
        if (!D.color_mem[i])
            return CMGFX_ERR_NOMEM;
        rsxAddressToOffset(D.color_mem[i], &D.color_offset[i]);
        gcmSetDisplayBuffer(i, D.color_offset[i], D.color_pitch, D.display_w, D.display_h);
    }
    D.bb_w = c->backbuffer_width ? c->backbuffer_width : D.display_w;
    D.bb_h = c->backbuffer_height ? c->backbuffer_height : D.display_h;
    D.depth_w = D.bb_w > D.display_w ? D.bb_w : D.display_w;
    D.depth_h = D.bb_h > D.display_h ? D.bb_h : D.display_h;
    D.depth_pitch = align_up(D.depth_w * 4, 64);
    D.depth_mem = rsxMemalign(64 * 1024, align_up(D.depth_pitch * D.depth_h, 64 * 1024));
    if (!D.depth_mem)
        return CMGFX_ERR_NOMEM;
    rsxAddressToOffset(D.depth_mem, &D.depth_offset);

    /* 4. sprite vertex ring: main memory mapped into the RSX I/O space */
    void *vmem = memalign(MB, c->vertex_ring_size);
    if (!vmem)
        return CMGFX_ERR_NOMEM;
    u32 voff;
    if (gcmMapMainMemory(vmem, c->vertex_ring_size, &voff) != 0)
        return CMGFX_ERR_SYSTEM;
    ring_setup(&D.vring, vmem, voff, GCM_LOCATION_CELL, c->vertex_ring_size, 16);

    /* 5. fragment program instance ring: RSX local memory */
    void *pmem = rsxMemalign(64, c->program_ring_size);
    if (!pmem)
        return CMGFX_ERR_NOMEM;
    u32 poff;
    rsxAddressToOffset(pmem, &poff);
    ring_setup(&D.pring, pmem, poff, GCM_LOCATION_RSX, c->program_ring_size, 8);

    /* 6. default sprite programs */
    u32 vp_size;
    D.vp = (rsxVertexProgram *)cmgfx_sprite_vpo;
    rsxVertexProgramGetUCode(D.vp, &D.vp_ucode, &vp_size);
    rsxProgramAttrib *a;
    a = rsxVertexProgramGetAttrib(D.vp, "position");
    D.attr_pos = a ? a->index : 0;
    a = rsxVertexProgramGetAttrib(D.vp, "color");
    D.attr_color = a ? a->index : 3;
    a = rsxVertexProgramGetAttrib(D.vp, "texcoord");
    D.attr_tex = a ? a->index : 8;
    static const char *rows[4] = { "row0", "row1", "row2", "row3" };
    for (int i = 0; i < 4; i++) {
        D.vp_row[i] = rsxVertexProgramGetConst(D.vp, rows[i]);
        if (!D.vp_row[i]) {
            CMGFX_LOG("sprite vertex program has no constant %s\n", rows[i]);
            return CMGFX_ERR_FORMAT;
        }
    }
    rc = cmgfx_program_init_image(&D.default_fp, cmgfx_sprite_fpo, (u32)cmgfx_sprite_fpo_size);
    if (rc != CMGFX_OK)
        return rc;

    /* 7. offscreen back buffer when the logical size differs from the display */
    D.initialized = 1;
    if (c->force_offscreen || D.bb_w != D.display_w || D.bb_h != D.display_h) {
        int err = 0;
        D.offscreen_bb = cmgfx_texture_alloc_target(D.bb_w, D.bb_h, &err);
        if (!D.offscreen_bb) {
            D.initialized = 0;
            return err ? err : CMGFX_ERR_NOMEM;
        }
    }

    /* 8. default state: XNA device defaults (BlendState.Opaque, SamplerState.LinearWrap) */
    cmgfx_set_blend_opaque();
    for (u32 i = 0; i < CMGFX_MAX_TEXTURE_UNITS; i++)
        cmgfx_set_sampler_state(i, CMGFX_FILTER_LINEAR, CMGFX_ADDRESS_WRAP, CMGFX_ADDRESS_WRAP,
                                CMGFX_ADDRESS_WRAP, 4, 0.0f, 0);
    D.cur_fb = 0;
    D.first_flip = 1;
    D.target = NULL;
    cmgfx_apply_target();
    cmgfx_set_viewport(0, 0, (s32)D.target_w, (s32)D.target_h, 0.0f, 1.0f);

    CMGFX_LOG("command buffer: ring %p-%p (RSX offset 0x%08x), wraps with %u KB left\n", (void *)cb_begin,
              (void *)cb_limit, cb_begin_off, CMD_SLACK / 1024);
    CMGFX_LOG("init: display %ux%u, back buffer %ux%u%s, vertex ring %u KB at I/O 0x%08x, "
              "program ring %u KB at local 0x%08x, depth %ux%u\n",
              D.display_w, D.display_h, D.bb_w, D.bb_h, D.offscreen_bb ? " (offscreen)" : "",
              D.vring.size / 1024, D.vring.offset, D.pring.size / 1024, D.pring.offset,
              D.depth_w, D.depth_h);
    return CMGFX_OK;
}

int cmgfx_quit_requested(void) { return 0; }

void cmgfx_display_size(u32 *w, u32 *h)
{
    if (w) *w = D.display_w;
    if (h) *h = D.display_h;
}

void cmgfx_backbuffer_size(u32 *w, u32 *h)
{
    if (w) *w = D.bb_w;
    if (h) *h = D.bb_h;
}

void cmgfx_get_stats(cmgfx_stats *out)
{
    if (out)
        *out = D.stats;
}

void cmgfx_collect(int force)
{
    if (force)
        cmgfx_finish();
    cmgfx_texture **pp = &D.free_list;
    while (*pp) {
        cmgfx_texture *t = *pp;
        if (force || cmgfx_fence_passed(t->free_fence)) {
            *pp = t->next_free;
            cmgfx_mem_free(t);
            D.stats.textures_alive--;
            t->magic = 0;
            free(t);
        } else {
            pp = &t->next_free;
        }
    }
}

static void flip(void)
{
    if (!D.first_flip) {
        u64 t0 = cmgfx_timebase();
        while (gcmGetFlipStatus() != 0) {
            usleep(200);
            if (cmgfx_timebase() - t0 > D.tb_freq * 2) {
                CMGFX_LOG("flip wait timeout\n");
                D.stats.timeouts++;
                break;
            }
        }
    }
    cmgfx_cmd_reserve(256);
    gcmResetFlipStatus();
    gcmSetFlip(D.ctx, (u8)D.cur_fb);
    rsxFlushBuffer(D.ctx);
    gcmSetWaitFlip(D.ctx);
    D.cur_fb ^= 1;
    D.first_flip = 0;
}

void cmgfx_present(void)
{
    if (!D.initialized)
        return;
    if (D.batch_active)
        cmgfx_sprite_end();
    if (D.target)
        cmgfx_set_render_target(NULL);

    if (D.offscreen_bb) {
        /* scale the logical back buffer into the display buffer, letterboxed */
        rt_barrier();
        D.present_pass = 1;
        cmgfx_apply_target();
        cmgfx_set_viewport(0, 0, (s32)D.display_w, (s32)D.display_h, 0.0f, 1.0f);
        cmgfx_clear(CMGFX_CLEAR_TARGET, 0xff000000u, 1.0f, 0);
        float sx = (float)D.display_w / (float)D.bb_w;
        float sy = (float)D.display_h / (float)D.bb_h;
        float s = sx < sy ? sx : sy;
        float w = D.bb_w * s, h = D.bb_h * s;
        cmgfx_blit(D.offscreen_bb, ((float)D.display_w - w) * 0.5f, ((float)D.display_h - h) * 0.5f,
                   w, h, (s32)D.cfg.present_filter);
    }

    flip();
    D.stats.frames++;
    cmgfx_collect(0);

    D.present_pass = 0;
    cmgfx_apply_target();
    cmgfx_set_viewport(0, 0, (s32)D.target_w, (s32)D.target_h, 0.0f, 1.0f);
}

void cmgfx_shutdown(void)
{
    if (!D.initialized)
        return;
    if (D.batch_active)
        cmgfx_sprite_end();
    cmgfx_cmd_reserve(256);
    gcmSetWaitFlip(D.ctx);
    cmgfx_finish();
    cmgfx_collect(1);
    rsxFinish(D.ctx, 1);
    D.initialized = 0;
}

int cmgfx_read_pixels(cmgfx_texture *rt, u32 x, u32 y, u32 w, u32 h, u32 *out)
{
    if (!D.initialized || !out)
        return CMGFX_ERR_STATE;
    const u8 *base;
    u32 pitch, tw, th;
    if (rt) {
        if (!cmgfx_texture_valid(rt) || !rt->is_render_target)
            return CMGFX_ERR_ARG;
        base = (const u8 *)rt->mem;
        pitch = rt->pitch;
        tw = rt->width;
        th = rt->height;
    } else if (D.offscreen_bb && !D.present_pass) {
        base = (const u8 *)D.offscreen_bb->mem;
        pitch = D.offscreen_bb->pitch;
        tw = D.bb_w;
        th = D.bb_h;
    } else {
        base = (const u8 *)D.color_mem[D.cur_fb];
        pitch = D.color_pitch;
        tw = D.display_w;
        th = D.display_h;
    }
    if (x + w > tw || y + h > th)
        return CMGFX_ERR_ARG;
    if (D.batch_active)
        cmgfx_sprite_flush();
    cmgfx_finish();
    for (u32 row = 0; row < h; row++)
        memcpy(out + row * w, base + (y + row) * pitch + x * 4, w * 4);
    return CMGFX_OK;
}

/* Reads the display buffer that was flipped last (what is on screen). */
int cmgfx_read_front(u32 x, u32 y, u32 w, u32 h, u32 *out)
{
    if (!D.initialized || !out || x + w > D.display_w || y + h > D.display_h)
        return CMGFX_ERR_ARG;
    cmgfx_finish();
    const u8 *base = (const u8 *)D.color_mem[D.cur_fb ^ 1];
    for (u32 row = 0; row < h; row++)
        memcpy(out + row * w, base + (y + row) * D.color_pitch + x * 4, w * 4);
    return CMGFX_OK;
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