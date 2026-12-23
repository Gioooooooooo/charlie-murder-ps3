/*
 * cmaudio.h - XACT runtime and mixer of the XNA layer (xna/Xna/Audio.cs binds these with
 * [RuntimeImport]; the generated game code sees them through xna_native.h).
 *
 * The game's XACT project is converted at build time (content/audio_banks.py, docs/AUDIO.md):
 * the XMA waves are decoded by FFmpeg into IMA ADPCM (or 16-bit PCM), the sound banks and
 * global settings are flattened into record tables. The runtime loads <name>.cmgs/.cmwb/.cmsb
 * for the .xgs/.xwb/.xsb paths the game passes.
 *
 * One mixer for all targets (stereo float, 48 kHz, 256-frame blocks): IMA ADPCM / PCM16
 * decoding, linear-interpolation resampling with the XACT pitch, the XAudio2 state-variable
 * filter, volumes (sound, track, category, RPC curves), cue fades and instance limits.
 * Streamed wave banks are read by a stream thread into per-voice rings.
 * Output: PSL1GHT libaudio on the PS3 (cmaudio_ps3.c), waveOut on the PC (cmaudio_pc.c), an
 * AudioWorklet in a browser (web/cmaudio_web.c).
 *
 * Cue instances are identified by an id (slot + generation); a freed slot makes the old id
 * read as stopped. Settings (cm_autotest.txt keys, or on the PC and in a browser CM_<KEY>
 * environment variables):
 *   audio=0              no audio (every cue stops at once)
 *   audio_device=null    mix in real time without an output device
 *   audio_dump=<file>    write the mixed output as a 16-bit 48 kHz stereo WAV (PC)
 *   audio_log_cues=0|1|2 cue names in the log: none, first play of each cue (default), every play
 *   audio_log_every=N    mixer statistics every N AudioEngine.Update calls (default 300)
 *   audio_filters=0      ignore the XACT track filters
 *   audio_volume=F       master volume (default 1)
 */
#ifndef CMAUDIO_H
#define CMAUDIO_H

#include <stdint.h>
#include "cil_runtime.h"

/* cue state bits returned by cmaudio_cue_state */
#define CMAUDIO_PLAYING  1
#define CMAUDIO_PAUSED   2
#define CMAUDIO_STOPPING 4
#define CMAUDIO_STOPPED  8

/* control operations */
#define CMAUDIO_OP_PAUSE     0
#define CMAUDIO_OP_RESUME    1
#define CMAUDIO_OP_STOP      2   /* immediate */
#define CMAUDIO_OP_STOP_AUTH 3   /* as authored (cue fade-out) */

intptr_t cmaudio_engine_create(cil_string* settings_path);
void cmaudio_engine_update(intptr_t engine);
int32_t cmaudio_category_find(intptr_t engine, cil_string* name);
void cmaudio_category_set_volume(intptr_t engine, int32_t category, float volume);
void cmaudio_category_control(intptr_t engine, int32_t category, int32_t op);
void cmaudio_global_set(intptr_t engine, cil_string* name, float value);
float cmaudio_global_get(intptr_t engine, cil_string* name);

intptr_t cmaudio_wavebank_create(intptr_t engine, cil_string* path, int32_t streaming);
intptr_t cmaudio_soundbank_create(intptr_t engine, cil_string* path);

int32_t cmaudio_cue_find(intptr_t soundbank, cil_string* name);   /* -1: no such cue */
int32_t cmaudio_cue_play(intptr_t soundbank, int32_t cue);         /* instance id, 0: not played */
void cmaudio_cue_play_name(intptr_t soundbank, cil_string* name);  /* SoundBank.PlayCue */
int32_t cmaudio_cue_state(int32_t id);
void cmaudio_cue_control(int32_t id, int32_t op);

#endif /* CMAUDIO_H */
