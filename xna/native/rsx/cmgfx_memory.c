/*
 * cmgfx_memory.c - where texture and render target data lives.
 *
 * RSX local memory first (rsxMemalign). When a texture does not fit there (the local heap is
 * exhausted, or the cap set with cmgfx_set_local_limit would be exceeded):
 *   1. the textures whose destruction is pending (cmgfx_texture_destroy defers the free
 *      until the RSX is past their last use) are freed after a full RSX finish, and local
 *      memory is tried again. The game unloads a level's texture sheets and loads the next
 *      ones in the same Update, so without this the memory it just released would still be
 *      held when the new textures arrive;
 *   2. the texture goes to main memory mapped into the RSX I/O address space, and the RSX
 *      reads it from there (GCM_LOCATION_CELL).
 * Render targets always stay in local memory.
 *
 * gcmMapMainMemory maps 1 MB aligned blocks of whole megabytes, and the I/O address space is
 * limited (gcmGetMaxIoMapSize), so textures are not mapped one by one: they are
 * sub-allocated (128-byte aligned, first fit, free ranges coalesced) from a few arenas:
 *   arena 0   the part of the rsxInit block after the command buffer: already mapped by
 *             rsxInit and otherwise unused (31 MB with the default 32 MB block and 1 MB
 *             command buffer);
 *   arena 1.. memalign(1 MB, n MB) + gcmMapMainMemory, n = max(16, the texture's size in
 *             MB), at most cfg.main_limit bytes in all; unmapped (gcmUnmapIoAddress) and
 *             freed when their last texture is freed.
 */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <malloc.h>

#include "cmgfx_internal.h"

#define D cmgfx_dev
#define MB (1024u * 1024u)
#define ARENA_MIN (16u * MB)
#define MAIN_ALIGN 128u

static u32 align_up(u32 v, u32 a) { return (v + a - 1) & ~(a - 1); }

/* ---- arenas ------------------------------------------------------------------------ */

static int arena_setup(cmgfx_arena *a, u8 *base, u32 io, u32 size, int owned)
{
    cmgfx_span *s = (cmgfx_span *)malloc(sizeof(*s));
    if (!s)
        return 0;
    s->off = 0;
    s->size = size;
    s->next = NULL;
    a->base = base;
    a->io = io;
    a->size = size;
    a->used = 0;
    a->owned = owned;
    a->free = s;
    return 1;
}

static void arena_clear(cmgfx_arena *a)
{
    cmgfx_span *s = a->free;
    while (s) {
        cmgfx_span *n = s->next;
        free(s);
        s = n;
    }
    memset(a, 0, sizeof(*a));
}

/* First fit. Sizes and offsets are multiples of MAIN_ALIGN, so a range is never split
   at its start. */
static int span_alloc(cmgfx_arena *a, u32 size, u32 *off_out)
{
    for (cmgfx_span **pp = &a->free; *pp; pp = &(*pp)->next) {
        cmgfx_span *s = *pp;
        if (s->size < size)
            continue;
        *off_out = s->off;
        if (s->size == size) {
            *pp = s->next;
            free(s);
        } else {
            s->off += size;
            s->size -= size;
        }
        a->used += size;
        return 1;
    }
    return 0;
}

static void span_free(cmgfx_arena *a, u32 off, u32 size)
{
    cmgfx_span *prev = NULL, *s = a->free;
    while (s && s->off < off) {
        prev = s;
        s = s->next;
    }
    a->used -= size;
    if (prev && prev->off + prev->size == off) {
        prev->size += size;
        if (s && prev->off + prev->size == s->off) {   /* fills the hole between two ranges */
            prev->size += s->size;
            prev->next = s->next;
            free(s);
        }
        return;
    }
    if (s && off + size == s->off) {
        s->off = off;
        s->size += size;
        return;
    }
    cmgfx_span *n = (cmgfx_span *)malloc(sizeof(*n));
    if (!n) {
        CMGFX_LOG("main memory: lost %u bytes of arena %d (no memory for the free list)\n", size,
                  (int)(a - D.arenas));
        return;
    }
    n->off = off;
    n->size = size;
    n->next = s;
    if (prev)
        prev->next = n;
    else
        a->free = n;
}

static cmgfx_arena *arena_map(u32 need)
{
    cmgfx_arena *a = NULL;
    for (int i = 1; i < CMGFX_MAX_ARENAS; i++)
        if (!D.arenas[i].base) {
            a = &D.arenas[i];
            break;
        }
    if (!a) {
        CMGFX_LOG("main memory: all %d arenas in use\n", CMGFX_MAX_ARENAS - 1);
        return NULL;
    }
    u32 exact = align_up(need, MB);
    u32 size = exact < ARENA_MIN ? ARENA_MIN : exact;
    if (D.stats.main_mapped_bytes + size > D.cfg.main_limit)
        size = exact;
    if (D.stats.main_mapped_bytes + size > D.cfg.main_limit) {
        CMGFX_LOG("main memory: %u MB more would pass the %u MB limit for textures\n", size / MB,
                  D.cfg.main_limit / MB);
        return NULL;
    }
    u8 *mem = (u8 *)memalign(MB, size);
    if (!mem && size > exact) {
        size = exact;
        mem = (u8 *)memalign(MB, size);
    }
    if (!mem) {
        CMGFX_LOG("main memory: no free %u MB block for textures\n", size / MB);
        return NULL;
    }
    u32 io = 0;
    s32 rc = gcmMapMainMemory(mem, size, &io);
    if (rc != 0) {
        CMGFX_LOG("main memory: gcmMapMainMemory(%p, %u MB) failed (0x%08x), I/O map space left %u MB\n",
                  (void *)mem, size / MB, (u32)rc, gcmGetMaxIoMapSize() / MB);
        free(mem);
        return NULL;
    }
    if (!arena_setup(a, mem, io, size, 1)) {
        gcmUnmapIoAddress(io);
        free(mem);
        return NULL;
    }
    D.stats.main_mapped_bytes += size;
    CMGFX_LOG("main memory: arena %d mapped, %u MB at %p, I/O offset 0x%08x (%u MB mapped for textures)\n",
              (int)(a - D.arenas), size / MB, (void *)mem, io, D.stats.main_mapped_bytes / MB);
    return a;
}

static void arena_unmap(cmgfx_arena *a)
{
    s32 rc = gcmUnmapIoAddress(a->io);
    D.stats.main_mapped_bytes -= a->size;
    CMGFX_LOG("main memory: arena %d empty, unmapped (%d) and freed %u MB (%u MB mapped for textures)\n",
              (int)(a - D.arenas), (int)rc, a->size / MB, D.stats.main_mapped_bytes / MB);
    free(a->base);
    arena_clear(a);
}

/* ---- placement ------------------------------------------------------------------------ */

void cmgfx_mem_init(void)
{
    for (int i = 0; i < CMGFX_MAX_ARENAS; i++)
        arena_clear(&D.arenas[i]);
    D.local_limit = D.cfg.local_limit;
    if (!D.cfg.main_limit)
        D.cfg.main_limit = 128 * MB;

    u32 cb = align_up(D.cfg.command_buffer_size, MB);
    u32 tail = D.cfg.io_size > cb ? D.cfg.io_size - cb : 0;
    u32 io = 0;
    if (tail && gcmAddressToOffset((u8 *)D.host_mem + cb, &io) == 0)
        arena_setup(&D.arenas[0], (u8 *)D.host_mem + cb, io, tail, 0);

    gcmConfiguration conf;
    memset(&conf, 0, sizeof(conf));
    gcmGetConfiguration(&conf);
    CMGFX_LOG("memory: RSX local %u MB; textures that do not fit go to main memory: %u MB of the "
              "rsxInit block (I/O 0x%08x), then up to %u MB mapped on demand (I/O map space left %u MB)\n",
              conf.localSize / MB, D.arenas[0].size / MB, D.arenas[0].io, D.cfg.main_limit / MB,
              gcmGetMaxIoMapSize() / MB);
    if (D.local_limit)
        CMGFX_LOG("memory: local memory for textures and render targets capped at %u KB\n", D.local_limit / 1024);
}

void cmgfx_set_local_limit(u32 bytes)
{
    D.local_limit = bytes;
    D.cfg.local_limit = bytes;
    CMGFX_LOG("memory: local memory for textures and render targets capped at %u KB (%u KB in use)\n",
              bytes / 1024, D.stats.local_bytes_in_use / 1024);
}

static int local_alloc(cmgfx_texture *t, u32 size, u32 align)
{
    if (D.local_limit && D.stats.local_bytes_in_use + size > D.local_limit)
        return 0;
    void *m = rsxMemalign(align, size);
    if (!m)
        return 0;
    t->mem = m;
    rsxAddressToOffset(m, &t->offset);
    t->location = GCM_LOCATION_RSX;
    t->arena = NULL;
    D.stats.local_bytes_in_use += size;
    return 1;
}

static int main_alloc(cmgfx_texture *t, u32 size)
{
    u32 sz = align_up(size, MAIN_ALIGN), off = 0;
    cmgfx_arena *a = NULL;
    for (int i = 0; i < CMGFX_MAX_ARENAS && !a; i++) {
        cmgfx_arena *c = &D.arenas[i];
        if (c->base && c->size - c->used >= sz && span_alloc(c, sz, &off))
            a = c;
    }
    if (!a) {
        a = arena_map(sz);
        if (!a)
            return 0;
        if (!span_alloc(a, sz, &off)) {   /* cannot happen: the arena is new and big enough */
            arena_unmap(a);
            return 0;
        }
    }
    t->mem = a->base + off;
    t->offset = a->io + off;
    t->location = GCM_LOCATION_CELL;
    t->arena = a;
    t->arena_off = off;
    t->alloc_size = sz;
    D.stats.main_bytes_in_use += sz;
    D.stats.textures_in_main++;
    return 1;
}

int cmgfx_mem_alloc(cmgfx_texture *t, u32 size, u32 align, int allow_main)
{
    if (local_alloc(t, size, align))
        return 1;
    if (D.free_list) {
        D.stats.forced_collects++;
        cmgfx_collect(1);
        if (local_alloc(t, size, align))
            return 1;
    }
    if (!allow_main || align > MAIN_ALIGN)
        return 0;
    if (!main_alloc(t, size))
        return 0;
    D.stats.local_fallbacks++;
    return 1;
}

void cmgfx_mem_free(cmgfx_texture *t)
{
    if (t->arena) {
        cmgfx_arena *a = t->arena;
        span_free(a, t->arena_off, t->alloc_size);
        D.stats.main_bytes_in_use -= t->alloc_size;
        D.stats.textures_in_main--;
        if (a->owned && a->used == 0)
            arena_unmap(a);
    } else if (t->mem) {
        rsxFree(t->mem);
        D.stats.local_bytes_in_use -= t->size;
    }
    t->mem = NULL;
    t->arena = NULL;
}

int cmgfx_texture_in_main_memory(const cmgfx_texture *t)
{
    return cmgfx_texture_valid(t) && t->location == GCM_LOCATION_CELL;
}
