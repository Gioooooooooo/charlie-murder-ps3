/*
 * cmgfx_texture.c - textures from .rsxt images, raw textures, render targets, binding
 * a texture with a sampler state to a texture unit, deferred destruction.
 */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "cmgfx_internal.h"

#define D cmgfx_dev

#define RSXT_HEADER_SIZE 32

static u32 rd16(const u8 *p) { return ((u32)p[0] << 8) | p[1]; }
static u32 rd32(const u8 *p) { return ((u32)p[0] << 24) | ((u32)p[1] << 16) | ((u32)p[2] << 8) | p[3]; }

int cmgfx_texture_valid(const cmgfx_texture *t)
{
    return t && t->magic == CMGFX_TEX_MAGIC && !t->pending_free;
}

/* bytes per element and block size of a GCM base format (LN/UN stripped) */
static int format_layout(u32 base, u32 *bytes, u32 *block)
{
    switch (base) {
    case CMGFX_GCM_B8:       *bytes = 1;  *block = 1; return 1;
    case CMGFX_GCM_A1R5G5B5:
    case CMGFX_GCM_A4R4G4B4:
    case CMGFX_GCM_R5G6B5:   *bytes = 2;  *block = 1; return 1;
    case CMGFX_GCM_A8R8G8B8: *bytes = 4;  *block = 1; return 1;
    case CMGFX_GCM_DXT1:     *bytes = 8;  *block = 4; return 1;
    case CMGFX_GCM_DXT23:
    case CMGFX_GCM_DXT45:    *bytes = 16; *block = 4; return 1;
    }
    return 0;
}

/* Size of a mip chain in the .rsxt layout (docs/CONTENT.md section 6): swizzled levels
   are packed back to back; linear levels share the level-0 pitch. */
static u32 chain_size(u32 w, u32 h, u32 levels, u32 bytes, u32 block, u32 pitch, int swizzled)
{
    u32 total = 0;
    for (u32 i = 0; i < levels; i++) {
        u32 lw = w >> i, lh = h >> i;
        if (!lw) lw = 1;
        if (!lh) lh = 1;
        u32 bw = (lw + block - 1) / block, bh = (lh + block - 1) / block;
        total += swizzled ? bw * bh * bytes : pitch * bh;
    }
    return total;
}

/* Surfaces (render targets) are 64 KB aligned and padded to 64 KB, as tiled surfaces need on
   hardware; with 128-byte alignment RPCS3 did not write the last bytes of a surface back. */
#define SURFACE_ALIGN (64u * 1024u)

static cmgfx_texture *texture_new(u32 size, u32 align, int *err)
{
    cmgfx_texture *t = (cmgfx_texture *)calloc(1, sizeof(*t));
    if (!t) {
        if (err) *err = CMGFX_ERR_NOMEM;
        return NULL;
    }
    t->mem = rsxMemalign(align, size);
    if (!t->mem) {
        free(t);
        if (err) *err = CMGFX_ERR_NOMEM;
        return NULL;
    }
    rsxAddressToOffset(t->mem, &t->offset);
    t->magic = CMGFX_TEX_MAGIC;
    t->size = size;
    t->location = GCM_LOCATION_RSX;
    D.stats.local_bytes_in_use += size;
    D.stats.textures_alive++;
    return t;
}

cmgfx_texture *cmgfx_texture_create_raw(u32 width, u32 height, u32 levels, u32 gcm_format,
                                        u32 pitch, u32 remap, const void *data, u32 size, int *err)
{
    if (err) *err = CMGFX_OK;
    if (!D.initialized) {
        if (err) *err = CMGFX_ERR_STATE;
        return NULL;
    }
    u32 base = gcm_format & ~(CMGFX_GCM_LN | CMGFX_GCM_UN);
    u32 bytes, block;
    int swizzled = !(gcm_format & CMGFX_GCM_LN);
    if (!data || !width || !height || width > 4096 || height > 4096 || !levels || levels > 13 ||
        !format_layout(base, &bytes, &block) || (swizzled && pitch != 0) ||
        (!swizzled && pitch < ((width + block - 1) / block) * bytes)) {
        if (err) *err = CMGFX_ERR_FORMAT;
        return NULL;
    }
    if (swizzled && (block != 1 || (width & (width - 1)) || (height & (height - 1)))) {
        /* swizzled textures must be uncompressed powers of two (DXT is always LN here) */
        if (err) *err = CMGFX_ERR_FORMAT;
        return NULL;
    }
    u32 need = chain_size(width, height, levels, bytes, block, pitch, swizzled);
    if (size < need) {
        if (err) *err = CMGFX_ERR_FORMAT;
        return NULL;
    }
    cmgfx_texture *t = texture_new(need, 128, err);
    if (!t)
        return NULL;
    memcpy(t->mem, data, need);
    __asm__ volatile("sync" ::: "memory");
    t->width = width;
    t->height = height;
    t->levels = levels;
    t->gcm_format = gcm_format;
    t->pitch = pitch;
    t->remap = remap;
    return t;
}

cmgfx_texture *cmgfx_texture_create_rsxt(const void *data, u32 size, int *err)
{
    const u8 *p = (const u8 *)data;
    if (err) *err = CMGFX_OK;
    if (!p || size < RSXT_HEADER_SIZE || memcmp(p, "RSXT", 4) != 0 || rd16(p + 4) != 1) {
        if (err) *err = CMGFX_ERR_FORMAT;
        return NULL;
    }
    u32 hdr = rd16(p + 6);
    u32 fmt = p[8], levels = p[9], dim = p[10], flags = p[11];
    u32 w = rd16(p + 12), h = rd16(p + 14);
    u32 pitch = rd32(p + 16), remap = rd32(p + 20), data_size = rd32(p + 24);
    if (hdr < RSXT_HEADER_SIZE || dim != 2 || hdr + data_size > size ||
        ((flags & 1) != 0) != ((fmt & CMGFX_GCM_LN) == 0)) {
        if (err) *err = CMGFX_ERR_FORMAT;
        return NULL;
    }
    cmgfx_texture *t = cmgfx_texture_create_raw(w, h, levels, fmt, pitch, remap, p + hdr, data_size, err);
    if (t && t->size != data_size) {
        /* the header's data size must be exactly the chain size */
        cmgfx_texture_destroy(t);
        if (err) *err = CMGFX_ERR_FORMAT;
        return NULL;
    }
    return t;
}

cmgfx_texture *cmgfx_texture_alloc_target(u32 w, u32 h, int *err)
{
    if (err) *err = CMGFX_OK;
    if (!w || !h || w > 4096 || h > 4096) {
        if (err) *err = CMGFX_ERR_ARG;
        return NULL;
    }
    u32 pitch = (w * 4 + 63) & ~63u;
    u32 size = (pitch * h + SURFACE_ALIGN - 1) & ~(SURFACE_ALIGN - 1);
    cmgfx_texture *t = texture_new(size, SURFACE_ALIGN, err);
    if (!t)
        return NULL;
    memset(t->mem, 0, size);   /* defined initial contents (transparent black) */
    __asm__ volatile("sync" ::: "memory");
    t->width = w;
    t->height = h;
    t->levels = 1;
    t->gcm_format = CMGFX_GCM_A8R8G8B8 | CMGFX_GCM_LN;
    t->pitch = pitch;
    t->remap = CMGFX_REMAP_IDENTITY;
    t->is_render_target = 1;
    return t;
}

cmgfx_texture *cmgfx_render_target_create(u32 w, u32 h, int *err)
{
    if (!D.initialized) {
        if (err) *err = CMGFX_ERR_STATE;
        return NULL;
    }
    return cmgfx_texture_alloc_target(w, h, err);
}

void cmgfx_texture_destroy(cmgfx_texture *t)
{
    if (!cmgfx_texture_valid(t) || t == D.offscreen_bb)
        return;
    if (t == D.run_tex)
        cmgfx_sprite_flush();
    if (t == D.target) {
        if (D.batch_active)
            cmgfx_sprite_end();
        cmgfx_set_render_target(NULL);
    }
    for (int i = 0; i < CMGFX_MAX_TEXTURE_UNITS; i++)
        if (D.textures[i] == t)
            D.textures[i] = NULL;
    if (t == D.run_tex)
        D.run_tex = NULL;
    t->pending_free = 1;
    t->free_fence = cmgfx_fence_emit();
    t->next_free = D.free_list;
    D.free_list = t;
}

u32 cmgfx_texture_width(const cmgfx_texture *t)  { return cmgfx_texture_valid(t) ? t->width : 0; }
u32 cmgfx_texture_height(const cmgfx_texture *t) { return cmgfx_texture_valid(t) ? t->height : 0; }
u32 cmgfx_texture_levels(const cmgfx_texture *t) { return cmgfx_texture_valid(t) ? t->levels : 0; }
u32 cmgfx_texture_gcm_format(const cmgfx_texture *t) { return cmgfx_texture_valid(t) ? t->gcm_format : 0; }
int cmgfx_texture_is_render_target(const cmgfx_texture *t) { return cmgfx_texture_valid(t) && t->is_render_target; }

/* ---- binding -------------------------------------------------------------------- */

static u8 gcm_wrap(s32 a)
{
    switch (a) {
    case CMGFX_ADDRESS_WRAP:   return GCM_TEXTURE_REPEAT;
    case CMGFX_ADDRESS_MIRROR: return GCM_TEXTURE_MIRRORED_REPEAT;
    default:                   return GCM_TEXTURE_CLAMP_TO_EDGE;
    }
}

static u8 gcm_aniso(s32 n)
{
    if (n >= 16) return GCM_TEXTURE_MAX_ANISO_16;
    if (n >= 12) return GCM_TEXTURE_MAX_ANISO_12;
    if (n >= 10) return GCM_TEXTURE_MAX_ANISO_10;
    if (n >= 8)  return GCM_TEXTURE_MAX_ANISO_8;
    if (n >= 6)  return GCM_TEXTURE_MAX_ANISO_6;
    if (n >= 4)  return GCM_TEXTURE_MAX_ANISO_4;
    if (n >= 2)  return GCM_TEXTURE_MAX_ANISO_2;
    return GCM_TEXTURE_MAX_ANISO_1;
}

/* XNA TextureFilter -> GCM (min filter with mips, min filter without mips, mag filter) */
static void gcm_filter(s32 f, u8 *min_mip, u8 *min_nomip, u8 *mag)
{
    switch (f) {
    case CMGFX_FILTER_POINT:
        *min_mip = GCM_TEXTURE_NEAREST_MIPMAP_NEAREST; *min_nomip = GCM_TEXTURE_NEAREST; *mag = GCM_TEXTURE_NEAREST; break;
    case CMGFX_FILTER_LINEAR_MIP_POINT:
        *min_mip = GCM_TEXTURE_LINEAR_MIPMAP_NEAREST; *min_nomip = GCM_TEXTURE_LINEAR; *mag = GCM_TEXTURE_LINEAR; break;
    case CMGFX_FILTER_POINT_MIP_LINEAR:
        *min_mip = GCM_TEXTURE_NEAREST_MIPMAP_LINEAR; *min_nomip = GCM_TEXTURE_NEAREST; *mag = GCM_TEXTURE_NEAREST; break;
    case CMGFX_FILTER_MIN_LINEAR_MAG_POINT_MIP_LINEAR:
        *min_mip = GCM_TEXTURE_LINEAR_MIPMAP_LINEAR; *min_nomip = GCM_TEXTURE_LINEAR; *mag = GCM_TEXTURE_NEAREST; break;
    case CMGFX_FILTER_MIN_LINEAR_MAG_POINT_MIP_POINT:
        *min_mip = GCM_TEXTURE_LINEAR_MIPMAP_NEAREST; *min_nomip = GCM_TEXTURE_LINEAR; *mag = GCM_TEXTURE_NEAREST; break;
    case CMGFX_FILTER_MIN_POINT_MAG_LINEAR_MIP_LINEAR:
        *min_mip = GCM_TEXTURE_NEAREST_MIPMAP_LINEAR; *min_nomip = GCM_TEXTURE_NEAREST; *mag = GCM_TEXTURE_LINEAR; break;
    case CMGFX_FILTER_MIN_POINT_MAG_LINEAR_MIP_POINT:
        *min_mip = GCM_TEXTURE_NEAREST_MIPMAP_NEAREST; *min_nomip = GCM_TEXTURE_NEAREST; *mag = GCM_TEXTURE_LINEAR; break;
    case CMGFX_FILTER_LINEAR:
    case CMGFX_FILTER_ANISOTROPIC:
    default:
        *min_mip = GCM_TEXTURE_LINEAR_MIPMAP_LINEAR; *min_nomip = GCM_TEXTURE_LINEAR; *mag = GCM_TEXTURE_LINEAR; break;
    }
}

void cmgfx_bind_texture(u32 unit, cmgfx_texture *t)
{
    const cmgfx_sampler *s = &D.sampler[unit];
    gcmTexture g;
    memset(&g, 0, sizeof(g));
    g.format = (u8)t->gcm_format;   /* PSL1GHT ORs in 0x80 and the border bit itself */
    g.mipmap = (u8)t->levels;
    g.dimension = GCM_TEXTURE_DIMS_2D;
    g.cubemap = GCM_FALSE;
    g.remap = t->remap;
    g.width = (u16)t->width;
    g.height = (u16)t->height;
    g.depth = 1;
    g.location = (u8)t->location;
    g.pitch = t->pitch;
    g.offset = t->offset;

    u8 min_mip, min_nomip, mag;
    gcm_filter(s->filter, &min_mip, &min_nomip, &mag);
    u32 maxlod = t->levels - 1;
    u32 minlod = s->max_mip_level > 0 ? (u32)s->max_mip_level : 0;
    if (minlod > maxlod)
        minlod = maxlod;
    s32 bias = (s32)(s->mip_bias * 256.0f);
    if (bias < -4096) bias = -4096;
    if (bias > 4095) bias = 4095;

    rsxInvalidateTextureCache(D.ctx, GCM_INVALIDATE_TEXTURE);
    rsxLoadTexture(D.ctx, (u8)unit, &g);
    rsxTextureControl(D.ctx, (u8)unit, GCM_TRUE, (u16)(minlod << 8), (u16)(maxlod << 8),
                      s->filter == CMGFX_FILTER_ANISOTROPIC ? gcm_aniso(s->max_aniso) : GCM_TEXTURE_MAX_ANISO_1);
    rsxTextureFilter(D.ctx, (u8)unit, (u16)(bias & 0x1fff), t->levels > 1 ? min_mip : min_nomip, mag,
                     GCM_TEXTURE_CONVOLUTION_QUINCUNX);
    rsxTextureWrapMode(D.ctx, (u8)unit, gcm_wrap(s->address_u), gcm_wrap(s->address_v),
                       gcm_wrap(s->address_w), 0, GCM_TEXTURE_ZFUNC_LESS, 0);
}
