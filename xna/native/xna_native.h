/*
 * xna_native.h - C side of the XNA layer's [RuntimeImport] methods (xna/Xna/Native.cs).
 *
 * One implementation (xna_native.c) for all targets: graphics go to cmgfx (RSX on the PS3,
 * OpenGL on the PC, WebGL in a browser), pads to ioPad (PS3), XInput + keyboard (PC) or
 * web/charlie_web.c (browser), files through the cil2c runtime's root folder
 * (runtime/cil_io.c). Parameter types follow docs/COMPILER.md ("Binding C# to C"):
 * bool -> uint8_t, string -> cil_string*, arrays -> cil_array*, IntPtr -> intptr_t,
 * out T -> T*.
 *
 * Test automation (all targets), read from <title>/cm_autotest.txt (key=value lines) and, on
 * the PC and in a browser, from environment variables of the same name in upper case with a
 * CM_ prefix:
 *   shots=60,600,1200    frames whose presented image is saved as <title>/shots/shot_NNNNN.bmp
 *   exit=1800            leave the game loop after that frame
 *   input=600-605:START;900-910:A+LEFT   buttons held on pad 0 during frame ranges
 *                        (from-to/P/L:X = pressed L frames out of every P, e.g. mashing X;
 *                        LL/LR/LU/LD = left stick, LT/RT = triggers)
 *   log_every=300        print frame number and frame rate every N frames
 *   vram_limit=96        cap the RSX local memory for textures (MB): textures beyond it go to
 *                        mapped main memory (cmgfx_set_local_limit), to test that fallback
 *   lockstep=1           exactly one Update per frame, no catch-up: frame numbers in the script
 *                        are game steps, so a run replays the same on any machine or build
 *   novsync=1            do not wait for vblank (with lockstep: faster than real time)
 *   seed=1234            seed of new System.Random() instead of the clock
 *   trace_files=1        log every file the game opens (maps, saves, data): "io: open ..."
 */
#ifndef XNA_NATIVE_H
#define XNA_NATIVE_H

#include <stdint.h>
#include "cil_runtime.h"
#include "cmgfx.h"        /* some imports bind straight to cmgfx_* functions */
#include "xna_crypto.h"
#include "xna_celllink.h"

/* platform / loop */
void xna_platform_init(void);
int64_t xna_ticks(void);
void xna_sleep_us(int32_t us);
uint8_t xna_quit_requested(void);
void xna_frame_end(int32_t frame);
uint8_t xna_automation_lockstep(void);
int32_t xna_host_loop(void);      /* a browser calls the frames, and Game.Run returns (web/): 1 at the display's rate, 2 by the clock */
void xna_log(cil_string* message);
cil_string* xna_title_path(void);
cil_string* xna_save_path(void);
void xna_make_dir(cil_string* path);

/* device */
int32_t xna_gfx_init(int32_t width, int32_t height, int32_t vsync);
void xna_gfx_clear(uint32_t options, uint32_t color, float depth, int32_t stencil);
void xna_gfx_present(void);
void xna_gfx_set_render_target(intptr_t target);
void xna_gfx_set_texture(uint32_t unit, intptr_t tex);

/* textures */
intptr_t xna_tex_load_rsxt(cil_array* data, int32_t size, int32_t* err);
intptr_t xna_tex_load_file(cil_string* path, int32_t* width, int32_t* height, int32_t* err);
intptr_t xna_rt_create(int32_t width, int32_t height, int32_t* err);
void xna_tex_destroy(intptr_t tex);
int32_t xna_tex_width(intptr_t tex);
int32_t xna_tex_height(intptr_t tex);

/* sprites */
void xna_sprite_begin(cil_array* transform);
void xna_sprite_draw(intptr_t tex, float x, float y, float w, float h,
                     float src_x, float src_y, float src_w, float src_h,
                     uint32_t color, float rotation, float origin_x, float origin_y, int32_t effects);

/* effects */
intptr_t xna_program_load(cil_string* path);
int32_t xna_program_find_param(intptr_t program, cil_string* name);
void xna_program_set_float(intptr_t program, int32_t param, float value);
void xna_program_set_vec4(intptr_t program, int32_t param, float x, float y, float z, float w);
void xna_set_program(intptr_t program);

/* pads */
int32_t xna_pad_get(int32_t index, uint32_t* buttons, float* lx, float* ly, float* rx, float* ry,
                    float* lt, float* rt);
#if defined(__EMSCRIPTEN__)
/* web/charlie_web.c: keyboard and gamepads as the page sees them; 1 = connected */
int xna_web_pad(int32_t index, uint32_t* buttons, float* axes);
int cmgfx_web_hidden(void);       /* the tab: nothing is drawn */
#endif
void xna_pad_vibrate(int32_t index, float left, float right);

/* network (xna_net.c) */
int32_t xna_net_open(void);
void xna_net_close(void);
int32_t xna_net_port(void);
int32_t xna_net_random(cil_array* buf);
int32_t xna_net_install_key(cil_array* key);
void xna_net_send(uint32_t ip, int32_t port, cil_array* data, int32_t len);
void xna_net_broadcast(cil_array* data, int32_t len);
int32_t xna_net_receive(cil_array* buf, uint32_t* ip, int32_t* port);
cil_string* xna_net_player_name(void);
void xna_net_wait(int32_t us);

#endif /* XNA_NATIVE_H */
