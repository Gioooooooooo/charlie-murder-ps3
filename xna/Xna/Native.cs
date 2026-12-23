// Native entry points of the XNA layer. Every method is a [RuntimeImport]: cil2c emits a
// direct call to the C function, which lives in xna/native/xna_native.c (shared glue over
// cmgfx, pads, files and timing; see xna/native/xna_native.h for the C prototypes).
using System;
using Cil2C.Runtime;

namespace Microsoft.Xna.Framework
{
    internal static class Native
    {
        // ---- platform / loop
        [RuntimeImport("xna_platform_init")] internal static extern void PlatformInit();
        [RuntimeImport("xna_ticks")] internal static extern long Ticks();
        [RuntimeImport("xna_sleep_us")] internal static extern void SleepMicroseconds(int us);
        [RuntimeImport("xna_quit_requested")] internal static extern bool QuitRequested();
        [RuntimeImport("xna_frame_end")] internal static extern void FrameEnd(int frame);
        [RuntimeImport("xna_automation_lockstep")] internal static extern bool AutomationLockstep();
        [RuntimeImport("xna_host_loop")] internal static extern int HostLoop();      // 0 = this program has a loop of its own
        [RuntimeImport("xna_log")] internal static extern void Log(string message);
        [RuntimeImport("xna_title_path")] internal static extern string TitlePath();
        [RuntimeImport("xna_save_path")] internal static extern string SavePath();
        [RuntimeImport("xna_make_dir")] internal static extern void MakeDir(string path);

        // ---- network: UDP, addresses and ports in host byte order
        [RuntimeImport("xna_net_open")] internal static extern int NetOpen();
        [RuntimeImport("xna_net_close")] internal static extern void NetClose();
        [RuntimeImport("xna_net_port")] internal static extern int NetPort();
        [RuntimeImport("xna_net_random")] internal static extern int NetRandom(byte[] buffer);      // 0 = the system has none
        [RuntimeImport("xna_net_install_key")] internal static extern int NetInstallKey(byte[] key);
        [RuntimeImport("xna_net_send")] internal static extern void NetSend(uint ip, int port, byte[] data, int length);
        [RuntimeImport("xna_net_broadcast")] internal static extern void NetBroadcast(byte[] data, int length);
        [RuntimeImport("xna_net_receive")] internal static extern int NetReceive(byte[] buffer, out uint ip, out int port);
        [RuntimeImport("xna_net_player_name")] internal static extern string NetPlayerName();
        [RuntimeImport("xna_net_wait")] internal static extern void NetWait(int us);      // a sleep, for loops that wait for the network inside a frame

        // ---- the files shared with CellLink (xna_celllink.c): a thread of its own reads and writes them
        [RuntimeImport("xna_celllink_status")] internal static extern void CellLinkStatus(byte[] text, int length);
        [RuntimeImport("xna_celllink_close")] internal static extern void CellLinkClose(byte[] text, int length);      // the last status: waits until it is written
        [RuntimeImport("xna_celllink_ticket")] internal static extern int CellLinkTicket(byte[] text);      // a ticket's size, 0 = none, or a problem < 0
        [RuntimeImport("xna_celllink_search")] internal static extern void CellLinkSearch(byte[] text, int length);      // length 0: the search is over
        [RuntimeImport("xna_celllink_found")] internal static extern int CellLinkFound(byte[] text);      // the answer's size, 0 = none yet
        [RuntimeImport("xna_celllink_managed")] internal static extern int CellLinkManaged();      // 1 = CellLink knows this console

        // ---- device
        [RuntimeImport("xna_gfx_init")] internal static extern int GfxInit(int width, int height, int vsync);
        [RuntimeImport("xna_gfx_clear")] internal static extern void Clear(uint options, uint color, float depth, int stencil);
        [RuntimeImport("xna_gfx_present")] internal static extern void Present();
        [RuntimeImport("xna_gfx_set_render_target")] internal static extern void SetRenderTarget(IntPtr target);
        [RuntimeImport("cmgfx_set_viewport")] internal static extern void SetViewport(int x, int y, int w, int h, float minDepth, float maxDepth);
        [RuntimeImport("cmgfx_get_viewport")] internal static extern void GetViewport(out int x, out int y, out int w, out int h);
        [RuntimeImport("cmgfx_set_blend_state")] internal static extern void SetBlendState(int colorSrc, int colorDst, int colorFunc, int alphaSrc, int alphaDst, int alphaFunc, uint factor, uint writeChannels);
        [RuntimeImport("cmgfx_set_sampler_state")] internal static extern void SetSamplerState(uint unit, int filter, int addressU, int addressV, int addressW, int maxAniso, float mipBias, int maxMipLevel);
        [RuntimeImport("xna_gfx_set_texture")] internal static extern void SetTexture(uint unit, IntPtr tex);

        // ---- textures
        [RuntimeImport("xna_tex_load_rsxt")] internal static extern IntPtr LoadRsxt(byte[] data, int size, out int err);
        [RuntimeImport("xna_rt_create")] internal static extern IntPtr CreateRenderTarget(int width, int height, out int err);
        [RuntimeImport("xna_tex_destroy")] internal static extern void DestroyTexture(IntPtr tex);
        [RuntimeImport("xna_tex_width")] internal static extern int TextureWidth(IntPtr tex);
        [RuntimeImport("xna_tex_height")] internal static extern int TextureHeight(IntPtr tex);

        // ---- sprites
        [RuntimeImport("xna_sprite_begin")] internal static extern void SpriteBegin(float[] transform);
        [RuntimeImport("xna_sprite_draw")] internal static extern void SpriteDraw(IntPtr tex, float x, float y, float w, float h,
            float srcX, float srcY, float srcW, float srcH, uint color, float rotation, float originX, float originY, int effects);
        [RuntimeImport("cmgfx_sprite_end")] internal static extern void SpriteEnd();

        // ---- effects (translated pixel shaders; 0 = default sprite program)
        [RuntimeImport("xna_program_load")] internal static extern IntPtr ProgramLoad(string path);
        [RuntimeImport("xna_program_find_param")] internal static extern int ProgramFindParam(IntPtr program, string name);
        [RuntimeImport("xna_program_set_float")] internal static extern void ProgramSetFloat(IntPtr program, int param, float value);
        [RuntimeImport("xna_program_set_vec4")] internal static extern void ProgramSetVector(IntPtr program, int param, float x, float y, float z, float w);
        [RuntimeImport("xna_set_program")] internal static extern void SetProgram(IntPtr program);

        // ---- input: returns 1 if connected. Buttons use the XNA Buttons flag values.
        [RuntimeImport("xna_pad_get")] internal static extern int PadGet(int index, out uint buttons, out float lx, out float ly,
            out float rx, out float ry, out float lt, out float rt);
        [RuntimeImport("xna_pad_vibrate")] internal static extern void PadVibrate(int index, float left, float right);
    }
}
