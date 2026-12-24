/* charlie_web.h - what the C files of the web build share. */
#ifndef CHARLIE_WEB_H
#define CHARLIE_WEB_H

/* cmaudio_web.c: mixes until this much sound is waiting for the speakers, besides what worklet.js keeps back */
void cma_web_pump(int ahead_ms);
/* cmgfx_web.c: time spent since the start on sending frames to WebGL, and textures */
void cmgfx_web_ms(double* draw, double* upload);

#endif
