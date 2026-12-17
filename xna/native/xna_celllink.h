/*
 * xna_celllink.h - the files shared with CellLink. See xna_celllink.c.
 */
#ifndef XNA_CELLLINK_H
#define XNA_CELLLINK_H
#include <stdint.h>

#define CELLLINK_NOT_DELETED (-1)      /* a ticket that cannot be deleted is not used */
#define CELLLINK_NOT_WRITTEN (-2)

/* Starts the thread on the first call; folder ends with a slash. 0 = there is none, and the calls below do nothing. */
int celllink_start(const char* folder);
/* Soon writes this status; after the last one the thread ends. */
void celllink_status(const void* data, int size, int last);
/* 1 = the last status is written */
int celllink_wait(int ms);
/* The size of a ticket, which is copied to data (2049 bytes; that size means too large); 0 = none, or a problem */
int celllink_ticket(void* data, int size);

#if defined(CELLLINK_TEST)
extern void (*celllink_before_delete)(void);      /* between reading and deleting a ticket */
#else
#include "cil_runtime.h"
void xna_celllink_status(cil_array* text, int32_t length);
void xna_celllink_close(cil_array* text, int32_t length);
int32_t xna_celllink_ticket(cil_array* buf);
#endif
#endif
