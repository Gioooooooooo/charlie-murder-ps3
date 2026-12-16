/*
 * xbox_pad.h - Xbox 360/One controller support via USB on PS3
 *
 * Registers as a USB LDD for Xbox controllers, reads input reports, and injects
 * them as a virtual pad via ioPadLddDataInsert.  The PS3 system (XMB, games,
 * everything) sees a standard controller.
 *
 * Call xbox_pad_init() once at startup (after ioPadInit), xbox_pad_shutdown() at exit.
 */
#ifndef XBOX_PAD_H
#define XBOX_PAD_H

#include <ppu-types.h>

#ifdef __cplusplus
extern "C" {
#endif

/* Initialise the Xbox USB pad driver.  Returns 0 on success. */
int xbox_pad_init(void);

/* Shut down the driver and unregister virtual pads. */
void xbox_pad_shutdown(void);

/* Number of Xbox controllers currently connected (0-4). */
int xbox_pad_count(void);

#ifdef __cplusplus
}
#endif

#endif /* XBOX_PAD_H */
