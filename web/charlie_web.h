/* charlie_web.h - what the C files of the web build share. */
#ifndef CHARLIE_WEB_H
#define CHARLIE_WEB_H

/* cmaudio_web.c: mixes until this much sound is waiting for the speakers */
void cma_web_pump(int ahead_ms);
/* cmgfx_web.c: time spent sending frames to WebGL since the last call */
double cmgfx_web_submit_ms(void);

#endif
