/*
 * hello_rsx - smallest useful RSX test for the Charlie Murder PS3 port.
 *
 *  - rsxInit with a 32 MB main-memory I/O area (command buffer lives there)
 *  - two XRGB colour buffers + one Z24S8 depth buffer in RSX local memory
 *  - a 64x64 A8R8G8B8 checkerboard texture in RSX local memory
 *  - a vertex buffer in a separate 1 MB main-memory block mapped with gcmMapMainMemory
 *  - Cg vertex/fragment programs compiled by cgcomp at build time; all per-frame
 *    values are vertex-program constants (the fragment program is never patched)
 *  - DualShock via ioPadGetData: CROSS = next clear colour, CIRCLE = next tint,
 *    START = quit. Everything is logged to the TTY with printf.
 *  - frame 120 is read back and saved as /dev_hdd0/tmp/hello_rsx_frame.bmp
 */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <malloc.h>
#include <unistd.h>
#include <math.h>

#include <ppu-types.h>
#include <rsx/rsx.h>
#include <sysutil/video.h>
#include <sysutil/sysutil.h>
#include <io/pad.h>

#include "vshader_vpo.h"
#include "fshader_fpo.h"

#define CB_SIZE      0x100000            /* 1 MB command buffer            */
#define HOST_SIZE    (32 * 1024 * 1024)  /* main memory mapped for the RSX */
#define VB_MEM_SIZE  (1024 * 1024)       /* extra block for gcmMapMainMemory */
#define TEX_W        64
#define TEX_H        64
#define LABEL_INDEX  255
#define FRAME_BUFFER_COUNT 2
#define DUMP_FRAME   120                 /* frame that is read back and saved */

typedef struct { float x, y, z, w, u, v; } Vertex;

static gcmContextData *context;
static u32 display_width, display_height;
static u32 color_pitch, depth_pitch;
static u32 *color_buffer[FRAME_BUFFER_COUNT];
static u32 color_offset[FRAME_BUFFER_COUNT];
static u32 *depth_buffer;
static u32 depth_offset;
static u32 label_value = 1;
static int running = 1;
static int first_flip = 1;
static u32 cur_fb = 0;

static rsxVertexProgram *vpo;
static rsxFragmentProgram *fpo;
static void *vp_ucode;
static u32 fp_offset;
static rsxProgramConst *vp_rot;
static rsxProgramConst *vp_tint;
static u32 attr_position, attr_texcoord, tex_unit;

static u32 tex_offset;
static u32 vb_offset;

static const u32 clear_colors[] = { 0x00203060, 0x00602020, 0x00206020, 0x00505050, 0x00000000 };
static const float tints[][4] = {
    { 1.0f, 1.0f, 1.0f, 1.0f }, { 1.0f, 0.5f, 0.2f, 1.0f },
    { 0.3f, 1.0f, 0.4f, 1.0f }, { 0.4f, 0.6f, 1.0f, 1.0f },
};
#define N_CLEAR (sizeof(clear_colors) / sizeof(clear_colors[0]))
#define N_TINT  (sizeof(tints) / sizeof(tints[0]))

static void wait_finish(void)
{
    rsxSetWriteBackendLabel(context, LABEL_INDEX, label_value);
    rsxFlushBuffer(context);
    while (*(vu32 *)gcmGetLabelAddress(LABEL_INDEX) != label_value)
        usleep(30);
    label_value++;
}

static void wait_rsx_idle(void)
{
    rsxSetWriteBackendLabel(context, LABEL_INDEX, label_value);
    rsxSetWaitLabel(context, LABEL_INDEX, label_value);
    label_value++;
    wait_finish();
}

static void sysutil_cb(u64 status, u64 param, void *usrdata)
{
    (void)param; (void)usrdata;
    if (status == SYSUTIL_EXIT_GAME) {
        printf("hello_rsx: SYSUTIL_EXIT_GAME\n");
        running = 0;
    }
}

static int init_screen(void)
{
    void *host_addr = memalign(1024 * 1024, HOST_SIZE);
    if (!host_addr) { printf("hello_rsx: memalign(host) failed\n"); return -1; }
    s32 rc = rsxInit(&context, CB_SIZE, HOST_SIZE, host_addr);
    printf("hello_rsx: rsxInit(cb=0x%x, io=0x%x, host=%p) -> %d, context=%p\n",
           CB_SIZE, HOST_SIZE, host_addr, rc, context);
    if (rc != 0 || !context) return -1;

    videoState state;
    videoResolution res;
    if (videoGetState(0, 0, &state) != 0 || state.state != 0) {
        printf("hello_rsx: videoGetState failed\n");
        return -1;
    }
    if (videoGetResolution(state.displayMode.resolution, &res) != 0) {
        printf("hello_rsx: videoGetResolution failed\n");
        return -1;
    }
    display_width = res.width;
    display_height = res.height;
    color_pitch = display_width * 4;
    depth_pitch = display_width * 4;

    videoConfiguration vcfg;
    memset(&vcfg, 0, sizeof(vcfg));
    vcfg.resolution = state.displayMode.resolution;
    vcfg.format = VIDEO_BUFFER_FORMAT_XRGB;
    vcfg.pitch = color_pitch;
    vcfg.aspect = state.displayMode.aspect;

    wait_rsx_idle();
    rc = videoConfigure(0, &vcfg, NULL, 0);
    printf("hello_rsx: videoConfigure %ux%u pitch %u -> %d\n",
           display_width, display_height, color_pitch, rc);
    if (rc != 0) return -1;
    videoGetState(0, 0, &state);
    gcmSetFlipMode(GCM_FLIP_VSYNC);

    for (int i = 0; i < FRAME_BUFFER_COUNT; i++) {
        color_buffer[i] = (u32 *)rsxMemalign(64, color_pitch * display_height);
        if (!color_buffer[i]) { printf("hello_rsx: rsxMemalign(color) failed\n"); return -1; }
        rsxAddressToOffset(color_buffer[i], &color_offset[i]);
        gcmSetDisplayBuffer(i, color_offset[i], color_pitch, display_width, display_height);
        printf("hello_rsx: color buffer %d at %p, RSX offset 0x%08x\n", i, color_buffer[i], color_offset[i]);
    }
    depth_buffer = (u32 *)rsxMemalign(64, depth_pitch * display_height);
    if (!depth_buffer) { printf("hello_rsx: rsxMemalign(depth) failed\n"); return -1; }
    rsxAddressToOffset(depth_buffer, &depth_offset);
    printf("hello_rsx: depth buffer at %p, RSX offset 0x%08x\n", depth_buffer, depth_offset);
    return 0;
}

static void set_render_target(u32 index)
{
    gcmSurface sf;
    memset(&sf, 0, sizeof(sf));
    sf.colorFormat = GCM_SURFACE_X8R8G8B8;
    sf.colorTarget = GCM_SURFACE_TARGET_0;
    sf.colorLocation[0] = GCM_LOCATION_RSX;
    sf.colorOffset[0] = color_offset[index];
    sf.colorPitch[0] = color_pitch;
    for (int i = 1; i < GCM_MAX_MRT_COUNT; i++) {
        sf.colorLocation[i] = GCM_LOCATION_RSX;
        sf.colorOffset[i] = color_offset[index];
        sf.colorPitch[i] = 64;
    }
    sf.depthFormat = GCM_SURFACE_ZETA_Z24S8;
    sf.depthLocation = GCM_LOCATION_RSX;
    sf.depthOffset = depth_offset;
    sf.depthPitch = depth_pitch;
    sf.type = GCM_SURFACE_TYPE_LINEAR;
    sf.antiAlias = GCM_SURFACE_CENTER_1;
    sf.width = display_width;
    sf.height = display_height;
    sf.x = 0;
    sf.y = 0;
    rsxSetSurface(context, &sf);
}

static void wait_flip(void)
{
    while (gcmGetFlipStatus() != 0)
        usleep(200);
    gcmResetFlipStatus();
}

static void flip(void)
{
    if (!first_flip)
        wait_flip();
    else
        gcmResetFlipStatus();
    gcmSetFlip(context, cur_fb);
    rsxFlushBuffer(context);
    gcmSetWaitFlip(context);
    cur_fb ^= 1;
    first_flip = 0;
}

static int init_shaders(void)
{
    u32 vp_size, fp_size;
    void *fp_ucode;

    vpo = (rsxVertexProgram *)vshader_vpo;
    fpo = (rsxFragmentProgram *)fshader_fpo;

    rsxVertexProgramGetUCode(vpo, &vp_ucode, &vp_size);
    rsxFragmentProgramGetUCode(fpo, &fp_ucode, &fp_size);

    /* The fragment program must sit in memory the RSX can fetch from. */
    void *fp_buffer = rsxMemalign(64, fp_size);
    if (!fp_buffer) return -1;
    memcpy(fp_buffer, fp_ucode, fp_size);
    rsxAddressToOffset(fp_buffer, &fp_offset);

    rsxProgramAttrib *a;
    a = rsxVertexProgramGetAttrib(vpo, "position");
    attr_position = a ? a->index : 0;   /* POSITION  = attribute 0 */
    a = rsxVertexProgramGetAttrib(vpo, "texcoord");
    attr_texcoord = a ? a->index : 8;   /* TEXCOORD0 = attribute 8 */
    a = rsxFragmentProgramGetAttrib(fpo, "texture");
    tex_unit = a ? a->index : 0;

    vp_rot = rsxVertexProgramGetConst(vpo, "rot");
    vp_tint = rsxVertexProgramGetConst(vpo, "tint");

    printf("hello_rsx: VP %u bytes (ucode %u B), FP %u bytes at RSX offset 0x%08x\n",
           (u32)vshader_vpo_size, vp_size, (u32)fshader_fpo_size, fp_offset);
    printf("hello_rsx: attribs position=%u texcoord=%u, texture unit=%u, rot=%p tint=%p\n",
           attr_position, attr_texcoord, tex_unit, (void *)vp_rot, (void *)vp_tint);
    return (vp_rot && vp_tint) ? 0 : -1;
}

static int init_texture(void)
{
    u32 *tex = (u32 *)rsxMemalign(128, TEX_W * TEX_H * 4);
    if (!tex) return -1;
    for (int y = 0; y < TEX_H; y++)
        for (int x = 0; x < TEX_W; x++)
            tex[y * TEX_W + x] = (((x >> 3) ^ (y >> 3)) & 1) ? 0xFFFFFFFF : 0xFF202020;
    rsxAddressToOffset(tex, &tex_offset);
    printf("hello_rsx: %dx%d checkerboard in RSX local memory at offset 0x%08x\n", TEX_W, TEX_H, tex_offset);
    return 0;
}

static int init_vertices(void)
{
    /* A block of ordinary main memory, made visible to the RSX through the
       I/O address map. Size and alignment must both be multiples of 1 MB. */
    void *mem = memalign(1024 * 1024, VB_MEM_SIZE);
    if (!mem) return -1;
    s32 rc = gcmMapMainMemory(mem, VB_MEM_SIZE, &vb_offset);
    printf("hello_rsx: gcmMapMainMemory(%p, 1 MB) -> %d, I/O offset 0x%08x\n", mem, rc, vb_offset);
    if (rc != 0) return -1;

    Vertex *v = (Vertex *)mem;
    const float s = 0.6f;
    v[0] = (Vertex){ -s, -s, 0.0f, 1.0f, 0.0f, 2.0f };
    v[1] = (Vertex){  s, -s, 0.0f, 1.0f, 2.0f, 2.0f };
    v[2] = (Vertex){  s,  s, 0.0f, 1.0f, 2.0f, 0.0f };
    v[3] = (Vertex){ -s,  s, 0.0f, 1.0f, 0.0f, 0.0f };
    return 0;
}

static void draw_frame(u32 clear_color, const float *tint, float angle)
{
    set_render_target(cur_fb);

    float w = (float)display_width, h = (float)display_height;
    float scale[4]  = { w * 0.5f, h * -0.5f, 0.5f, 0.0f };
    float offset[4] = { w * 0.5f, h * 0.5f, 0.5f, 0.0f };
    rsxSetViewport(context, 0, 0, display_width, display_height, 0.0f, 1.0f, scale, offset);
    rsxSetScissor(context, 0, 0, display_width, display_height);
    for (int i = 0; i < 8; i++)
        rsxSetViewportClip(context, i, display_width, display_height);

    rsxSetColorMask(context, GCM_COLOR_MASK_R | GCM_COLOR_MASK_G | GCM_COLOR_MASK_B | GCM_COLOR_MASK_A);
    rsxSetDepthTestEnable(context, GCM_FALSE);
    rsxSetDepthWriteEnable(context, GCM_FALSE);
    rsxSetCullFaceEnable(context, GCM_FALSE);
    rsxSetBlendEnable(context, GCM_FALSE);
    rsxSetShadeModel(context, GCM_SHADE_MODEL_SMOOTH);
    rsxSetUserClipPlaneControl(context, GCM_USER_CLIP_PLANE_DISABLE, GCM_USER_CLIP_PLANE_DISABLE,
                               GCM_USER_CLIP_PLANE_DISABLE, GCM_USER_CLIP_PLANE_DISABLE,
                               GCM_USER_CLIP_PLANE_DISABLE, GCM_USER_CLIP_PLANE_DISABLE);

    rsxSetClearColor(context, clear_color);
    rsxSetClearDepthStencil(context, 0xffffff00);
    rsxClearSurface(context, GCM_CLEAR_R | GCM_CLEAR_G | GCM_CLEAR_B | GCM_CLEAR_A |
                             GCM_CLEAR_S | GCM_CLEAR_Z);

    /* texture */
    gcmTexture t;
    memset(&t, 0, sizeof(t));
    t.format = GCM_TEXTURE_FORMAT_A8R8G8B8 | GCM_TEXTURE_FORMAT_LIN;
    t.mipmap = 1;
    t.dimension = GCM_TEXTURE_DIMS_2D;
    t.cubemap = GCM_FALSE;
    t.remap = (GCM_TEXTURE_REMAP_TYPE_REMAP << GCM_TEXTURE_REMAP_TYPE_B_SHIFT) |
              (GCM_TEXTURE_REMAP_TYPE_REMAP << GCM_TEXTURE_REMAP_TYPE_G_SHIFT) |
              (GCM_TEXTURE_REMAP_TYPE_REMAP << GCM_TEXTURE_REMAP_TYPE_R_SHIFT) |
              (GCM_TEXTURE_REMAP_TYPE_REMAP << GCM_TEXTURE_REMAP_TYPE_A_SHIFT) |
              (GCM_TEXTURE_REMAP_COLOR_B << GCM_TEXTURE_REMAP_COLOR_B_SHIFT) |
              (GCM_TEXTURE_REMAP_COLOR_G << GCM_TEXTURE_REMAP_COLOR_G_SHIFT) |
              (GCM_TEXTURE_REMAP_COLOR_R << GCM_TEXTURE_REMAP_COLOR_R_SHIFT) |
              (GCM_TEXTURE_REMAP_COLOR_A << GCM_TEXTURE_REMAP_COLOR_A_SHIFT);
    t.width = TEX_W;
    t.height = TEX_H;
    t.depth = 1;
    t.location = GCM_LOCATION_RSX;
    t.pitch = TEX_W * 4;
    t.offset = tex_offset;
    rsxInvalidateTextureCache(context, GCM_INVALIDATE_TEXTURE);
    rsxLoadTexture(context, tex_unit, &t);
    rsxTextureControl(context, tex_unit, GCM_TRUE, 0 << 8, 12 << 8, GCM_TEXTURE_MAX_ANISO_1);
    rsxTextureFilter(context, tex_unit, 0, GCM_TEXTURE_NEAREST, GCM_TEXTURE_NEAREST,
                     GCM_TEXTURE_CONVOLUTION_QUINCUNX);
    rsxTextureWrapMode(context, tex_unit, GCM_TEXTURE_REPEAT, GCM_TEXTURE_REPEAT, GCM_TEXTURE_REPEAT,
                       0, GCM_TEXTURE_ZFUNC_LESS, 0);

    /* programs */
    float aspect = h / w;
    float rot[4] = { cosf(angle), sinf(angle), aspect, 1.0f };
    rsxLoadVertexProgram(context, vpo, vp_ucode);
    rsxSetVertexProgramParameter(context, vpo, vp_rot, rot);
    rsxSetVertexProgramParameter(context, vpo, vp_tint, tint);
    rsxLoadFragmentProgramLocation(context, fpo, fp_offset, GCM_LOCATION_RSX);

    /* vertices from mapped main memory */
    rsxBindVertexArrayAttrib(context, attr_position, 0, vb_offset, sizeof(Vertex), 4,
                             GCM_VERTEX_DATA_TYPE_F32, GCM_LOCATION_CELL);
    rsxBindVertexArrayAttrib(context, attr_texcoord, 0, vb_offset + 16, sizeof(Vertex), 2,
                             GCM_VERTEX_DATA_TYPE_F32, GCM_LOCATION_CELL);
    rsxInvalidateVertexCache(context);
    rsxDrawVertexArray(context, GCM_TYPE_QUADS, 0, 4);
}

/* Reads the colour buffer back on the PPU, logs a few pixels and writes a BMP.
   This is the proof-of-render path for emulators: on RPCS3 it needs
   "Write Color Buffers" enabled so the emulated RSX writes surfaces back to
   guest memory. On hardware the RSX writes local memory directly. */
static void put_le32(u8 *p, u32 v) { p[0] = v; p[1] = v >> 8; p[2] = v >> 16; p[3] = v >> 24; }
static void put_le16(u8 *p, u16 v) { p[0] = v; p[1] = v >> 8; }

static void dump_frame(u32 index, u32 frame)
{
    wait_finish();
    const u32 *fb = color_buffer[index];
    u32 w = display_width, h = display_height, stride = color_pitch / 4;
    printf("hello_rsx: readback frame %u: centre=0x%08x corner=0x%08x quad(1/2,3/8)=0x%08x\n",
           frame, fb[(h / 2) * stride + w / 2], fb[8 * stride + 8], fb[(h * 3 / 8) * stride + w / 2]);

    const char *paths[] = { "/dev_hdd0/tmp/hello_rsx_frame.bmp", "/dev_hdd0/hello_rsx_frame.bmp" };
    u32 row = (w * 3 + 3) & ~3u;
    u8 hdr[54];
    memset(hdr, 0, sizeof(hdr));
    hdr[0] = 'B'; hdr[1] = 'M';
    put_le32(hdr + 2, 54 + row * h);
    put_le32(hdr + 10, 54);
    put_le32(hdr + 14, 40);
    put_le32(hdr + 18, w);
    put_le32(hdr + 22, h);
    put_le16(hdr + 26, 1);
    put_le16(hdr + 28, 24);
    put_le32(hdr + 34, row * h);
    u8 *line = (u8 *)malloc(row);
    if (!line) return;
    for (unsigned p = 0; p < sizeof(paths) / sizeof(paths[0]); p++) {
        FILE *f = fopen(paths[p], "wb");
        if (!f) { printf("hello_rsx: cannot open %s\n", paths[p]); continue; }
        fwrite(hdr, 1, sizeof(hdr), f);
        for (int y = (int)h - 1; y >= 0; y--) {
            memset(line, 0, row);
            for (u32 x = 0; x < w; x++) {
                u32 c = fb[y * stride + x];
                line[x * 3 + 0] = c & 0xff;
                line[x * 3 + 1] = (c >> 8) & 0xff;
                line[x * 3 + 2] = (c >> 16) & 0xff;
            }
            fwrite(line, 1, row, f);
        }
        fclose(f);
        printf("hello_rsx: wrote %ux%u frame to %s\n", w, h, paths[p]);
        break;
    }
    free(line);
}

int main(int argc, char **argv)
{
    (void)argc; (void)argv;
    setvbuf(stdout, NULL, _IONBF, 0);   /* every printf goes straight to the TTY */
    printf("hello_rsx: start (built " __DATE__ " " __TIME__ ")\n");

    if (init_screen() != 0 || init_shaders() != 0 || init_texture() != 0 || init_vertices() != 0) {
        printf("hello_rsx: init failed\n");
        return 1;
    }
    sysUtilRegisterCallback(SYSUTIL_EVENT_SLOT0, sysutil_cb, NULL);
    ioPadInit(7);
    printf("hello_rsx: init done, entering loop (CROSS=clear colour, CIRCLE=tint, START=quit)\n");

    padInfo pinfo;
    padData pdata;
    u32 prev_buttons[7] = { 0 };
    u32 ci = 0, ti = 0;
    u32 frame = 0;
    u32 connected_prev = 0xffffffff;

    while (running) {
        ioPadGetInfo(&pinfo);
        u32 connected = 0;
        for (int i = 0; i < 7; i++) {
            if (!pinfo.status[i]) continue;
            connected |= 1u << i;
            if (ioPadGetData(i, &pdata) != 0 || pdata.len == 0) continue;
            u32 b = (pdata.BTN_CROSS ? 1 : 0) | (pdata.BTN_CIRCLE ? 2 : 0) | (pdata.BTN_START ? 4 : 0);
            u32 pressed = b & ~prev_buttons[i];
            prev_buttons[i] = b;
            if (pressed & 1) {
                ci = (ci + 1) % N_CLEAR;
                printf("hello_rsx: pad %d CROSS -> clear colour 0x%08x\n", i, clear_colors[ci]);
            }
            if (pressed & 2) {
                ti = (ti + 1) % N_TINT;
                printf("hello_rsx: pad %d CIRCLE -> tint %u\n", i, ti);
            }
            if (pressed & 4) {
                printf("hello_rsx: pad %d START -> quit\n", i);
                running = 0;
            }
        }
        if (connected != connected_prev) {
            printf("hello_rsx: pads connected mask 0x%02x\n", connected);
            connected_prev = connected;
        }

        draw_frame(clear_colors[ci], tints[ti], frame * 0.02f);
        if (frame == DUMP_FRAME)
            dump_frame(cur_fb, frame);
        flip();
        sysUtilCheckCallback();

        frame++;
        if (frame == 1 || frame % 300 == 0)
            printf("hello_rsx: frame %u\n", frame);
    }

    printf("hello_rsx: exiting after %u frames\n", frame);
    gcmSetWaitFlip(context);
    rsxFinish(context, 1);
    ioPadEnd();
    return 0;
}
