/*
 * cmgfx_sprite.c - SpriteBatch: vertices written straight into the vertex ring (main
 * memory, I/O mapped), one GCM_TYPE_QUADS draw per run of sprites with the same texture.
 *
 * Vertex format (20 bytes, big-endian as the RSX reads it):
 *   float x, y      position in pixels of the current render target (attribute POSITION)
 *   float u, v      texture coordinates (TEXCOORD0)
 *   u8 r, g, b, a   colour (COLOR0, unsigned normalized)
 */
#include <stdio.h>
#include <string.h>
#include <math.h>

#include "cmgfx_internal.h"

#define D cmgfx_dev

typedef struct sprite_vertex {
    float x, y, u, v;
    u32 rgba;
} sprite_vertex;

#define QUAD_BYTES (4 * sizeof(sprite_vertex))

static const float identity[16] = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };

/* rows of the column-vector matrix for out = rows . (x, y, 0, 1), from the XNA
   row-vector matrices: C = transform * projection, row_j = column j of C */
static void build_rows(float rows[4][4])
{
    float w = (float)D.vp_w, h = (float)D.vp_h;
    /* Matrix.CreateOrthographicOffCenter(0, w, h, 0, 0, 1). XNA's SpriteBatch also shifts
       by half a pixel for Direct3D 9's pixel centres; the RSX samples pixel centres at
       +0.5 like OpenGL, so no shift is applied. */
    float p[16] = { 2.0f / w, 0, 0, 0,
                    0, -2.0f / h, 0, 0,
                    0, 0, -1.0f, 0,
                    -1.0f, 1.0f, 0, 1.0f };
    const float *m = D.xform;
    float c[16];
    for (int i = 0; i < 4; i++)
        for (int j = 0; j < 4; j++) {
            float s = 0;
            for (int k = 0; k < 4; k++)
                s += m[i * 4 + k] * p[k * 4 + j];
            c[i * 4 + j] = s;
        }
    for (int j = 0; j < 4; j++)
        for (int i = 0; i < 4; i++)
            rows[j][i] = c[i * 4 + j];
}

static void emit_state(void)
{
    gcmContextData *ctx = D.ctx;
    rsxSetDepthTestEnable(ctx, GCM_FALSE);
    rsxSetDepthWriteEnable(ctx, GCM_FALSE);
    rsxSetCullFaceEnable(ctx, GCM_FALSE);
    rsxSetAlphaTestEnable(ctx, GCM_FALSE);
    rsxSetStencilTestEnable(ctx, GCM_FALSE);
    rsxSetShadeModel(ctx, GCM_SHADE_MODEL_SMOOTH);
    rsxSetUserClipPlaneControl(ctx, GCM_USER_CLIP_PLANE_DISABLE, GCM_USER_CLIP_PLANE_DISABLE,
                               GCM_USER_CLIP_PLANE_DISABLE, GCM_USER_CLIP_PLANE_DISABLE,
                               GCM_USER_CLIP_PLANE_DISABLE, GCM_USER_CLIP_PLANE_DISABLE);
    cmgfx_apply_blend();

    rsxLoadVertexProgram(ctx, D.vp, D.vp_ucode);
    float rows[4][4];
    build_rows(rows);
    for (int i = 0; i < 4; i++)
        rsxSetVertexProgramParameter(ctx, D.vp, D.vp_row[i], rows[i]);

    /* only the three sprite attributes are fetched */
    for (u32 a = 0; a < 16; a++)
        if (a != D.attr_pos && a != D.attr_color && a != D.attr_tex)
            rsxBindVertexArrayAttrib(ctx, (u8)a, 0, 0, 0, 0, GCM_VERTEX_DATA_TYPE_F32, GCM_LOCATION_CELL);

    D.bound_tex_unit0_offset = 0;
    D.state_emitted = 1;
}

void cmgfx_sprite_flush(void)
{
    if (!D.batch_active || D.run_count == 0)
        return;
    cmgfx_cmd_reserve(16 * 1024);   /* state + 16 texture units + program + draw */
    gcmContextData *ctx = D.ctx;
    if (!D.state_emitted)
        emit_state();

    cmgfx_program *prog = D.program ? D.program : &D.default_fp;
    cmgfx_texture *t = D.run_tex;
    cmgfx_bind_texture(0, t);
    for (u32 u = 1; u < CMGFX_MAX_TEXTURE_UNITS; u++)
        if ((prog->sampler_mask & (1u << u)) && cmgfx_texture_valid(D.textures[u]))
            cmgfx_bind_texture(u, D.textures[u]);
    cmgfx_program_bind(prog);

    u32 off = D.run_start;
    rsxBindVertexArrayAttrib(ctx, (u8)D.attr_pos, 0, off, sizeof(sprite_vertex), 2,
                             GCM_VERTEX_DATA_TYPE_F32, GCM_LOCATION_CELL);
    rsxBindVertexArrayAttrib(ctx, (u8)D.attr_tex, 0, off + 8, sizeof(sprite_vertex), 2,
                             GCM_VERTEX_DATA_TYPE_F32, GCM_LOCATION_CELL);
    rsxBindVertexArrayAttrib(ctx, (u8)D.attr_color, 0, off + 16, sizeof(sprite_vertex), 4,
                             GCM_VERTEX_DATA_TYPE_U8, GCM_LOCATION_CELL);
    rsxInvalidateVertexCache(ctx);
    __asm__ volatile("lwsync" ::: "memory");   /* vertex stores before the put pointer moves */
    rsxDrawVertexArray(ctx, GCM_TYPE_QUADS, 0, D.run_count);
    D.stats.draw_calls++;
    D.run_count = 0;
}

void cmgfx_sprite_reset(void)
{
    D.batch_active = 0;
    D.run_count = 0;
    D.run_tex = NULL;
}

int cmgfx_sprite_begin(const float *transform)
{
    if (!D.initialized || D.batch_active)
        return CMGFX_ERR_STATE;
    memcpy(D.xform, transform ? transform : identity, sizeof(D.xform));
    D.batch_active = 1;
    D.state_emitted = 0;
    D.run_count = 0;
    D.run_tex = NULL;
    return CMGFX_OK;
}

void cmgfx_sprite_end(void)
{
    if (!D.batch_active)
        return;
    cmgfx_sprite_flush();
    D.batch_active = 0;
    D.run_tex = NULL;
}

void cmgfx_sprite_draw(cmgfx_texture *tex, float x, float y, float w, float h,
                       float src_x, float src_y, float src_w, float src_h,
                       u32 color, float rotation, float origin_x, float origin_y, u32 effects)
{
    if (!D.batch_active || !cmgfx_texture_valid(tex))
        return;
    if (tex != D.run_tex) {
        cmgfx_sprite_flush();
        D.run_tex = tex;
    }
    if (!cmgfx_ring_fits(&D.vring, QUAD_BYTES, 4))
        cmgfx_sprite_flush();           /* draw what is in this chunk before it is fenced */
    u32 off;
    sprite_vertex *v = (sprite_vertex *)cmgfx_ring_alloc(&D.vring, QUAD_BYTES, 4, &off, NULL);
    if (!v)
        return;
    if (D.run_count == 0)
        D.run_start = off;

    /* XNA 4.0 SpriteBatch geometry: origin normalised by the source size, corners
       (0,0) (1,0) (1,1) (0,1) relative to the origin, scaled to (w, h), rotated, moved */
    float onx = src_w != 0.0f ? origin_x / src_w : 0.0f;
    float ony = src_h != 0.0f ? origin_y / src_h : 0.0f;
    float c = 1.0f, s = 0.0f;
    if (rotation != 0.0f) {
        c = cosf(rotation);
        s = sinf(rotation);
    }
    float x0 = -onx * w, y0 = -ony * h;
    float x1 = x0 + w, y1 = y0 + h;

    float inv_w = 1.0f / (float)tex->width, inv_h = 1.0f / (float)tex->height;
    float u0 = src_x * inv_w, u1 = (src_x + src_w) * inv_w;
    float v0 = src_y * inv_h, v1 = (src_y + src_h) * inv_h;
    if (effects & CMGFX_SPRITE_FLIP_H) { float t = u0; u0 = u1; u1 = t; }
    if (effects & CMGFX_SPRITE_FLIP_V) { float t = v0; v0 = v1; v1 = t; }

    u32 rgba = __builtin_bswap32(color);   /* packed XNA colour -> bytes R, G, B, A */

    v[0].x = x + x0 * c - y0 * s;  v[0].y = y + x0 * s + y0 * c;  v[0].u = u0; v[0].v = v0; v[0].rgba = rgba;
    v[1].x = x + x1 * c - y0 * s;  v[1].y = y + x1 * s + y0 * c;  v[1].u = u1; v[1].v = v0; v[1].rgba = rgba;
    v[2].x = x + x1 * c - y1 * s;  v[2].y = y + x1 * s + y1 * c;  v[2].u = u1; v[2].v = v1; v[2].rgba = rgba;
    v[3].x = x + x0 * c - y1 * s;  v[3].y = y + x0 * s + y1 * c;  v[3].u = u0; v[3].v = v1; v[3].rgba = rgba;

    D.run_count += 4;
    D.stats.sprites++;
}

void cmgfx_blit(cmgfx_texture *tex, float x, float y, float w, float h, s32 filter)
{
    if (!cmgfx_texture_valid(tex) || D.batch_active)
        return;
    cmgfx_blend saved_blend = D.blend;
    cmgfx_sampler saved_sampler = D.sampler[0];
    cmgfx_program *saved_prog = D.program;

    cmgfx_set_blend_opaque();
    cmgfx_set_sampler_state(0, filter, CMGFX_ADDRESS_CLAMP, CMGFX_ADDRESS_CLAMP, CMGFX_ADDRESS_CLAMP,
                            1, 0.0f, 0);
    D.program = NULL;
    cmgfx_sprite_begin(NULL);
    cmgfx_sprite_draw(tex, x, y, w, h, 0, 0, (float)tex->width, (float)tex->height,
                      0xffffffffu, 0.0f, 0.0f, 0.0f, 0);
    cmgfx_sprite_end();

    D.blend = saved_blend;
    D.sampler[0] = saved_sampler;
    D.program = saved_prog;
    D.state_emitted = 0;
}
