/*
 * xna_celllink.h - the files shared with CellLink. See xna_celllink.c.
 */
#ifndef XNA_CELLLINK_H
#define XNA_CELLLINK_H
#include <stdint.h>

#define CELLLINK_NOT_DELETED (-1)      /* a ticket that cannot be deleted is not used */
#define CELLLINK_NOT_WRITTEN (-2)
#define CELLLINK_MAX_FOUND 4096        /* CellLink's answer to a search, celllink_found.txt */

/* Starts the thread on the first call; folder ends with a slash. 0 = there is none, and the calls below do nothing. */
int celllink_start(const char* folder);
/* Soon writes this status; after the last one the thread ends. */
void celllink_status(const void* data, int size, int last);
/* 1 = the last status is written */
int celllink_wait(int ms);
/* The size of a ticket, which is copied to data (2049 bytes; that size means too large); 0 = none, or a problem */
int celllink_ticket(void* data, int size);
/* Writes celllink_search.txt soon, and from then on looks for CellLink's answer; size 0 ends the search and
 * deletes the file. An answer that the game has not taken is dropped. */
void celllink_search(const void* data, int size);
/* The size of CellLink's answer to the search, copied to data (CELLLINK_MAX_FOUND + 1 bytes; that size means
 * too large); 0 = none yet. The file is deleted before it is handed over. */
int celllink_found(void* data, int size);
/* 1 = CellLink has written this console's identity (checked every 10 s): it can answer a search */
int celllink_managed(void);

#if defined(CELLLINK_TEST)
extern void (*celllink_before_delete)(void);      /* between reading and deleting a ticket */
#else
#include "cil_runtime.h"
void xna_celllink_status(cil_array* text, int32_t length);
void xna_celllink_close(cil_array* text, int32_t length);
int32_t xna_celllink_ticket(cil_array* buf);
void xna_celllink_search(cil_array* text, int32_t length);
int32_t xna_celllink_found(cil_array* buf);
int32_t xna_celllink_managed(void);
#endif
#endif
