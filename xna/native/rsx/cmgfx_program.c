/*
 * cmgfx_program.c - external fragment programs (the Effect hook) and their constants.
 *
 * RSX fragment programs have no constant registers: constants are 16-byte blocks inside
 * the microcode, right after the instruction that reads them, and every use of a
 * uniform has its own block (cgcomp lists them in a const offset table). Each 32-bit
 * word of the microcode, constants included, is stored with its 16-bit halves swapped.
 *
 * libgcm/PSL1GHT patch constants with inline transfers into the program's memory
 * (rsxSetFragmentProgramParameter). That path is not usable here (see
 * docs/RSX-BACKEND.md: in this PSL1GHT build it never reads the values for float1-4
 * parameters, and in RPCS3 the transfer was dropped and later desynced the FIFO). Instead
 * the PPU patches a private copy of the microcode and copies it into a ring in RSX local
 * memory whenever the constants changed; each draw batch points the RSX at its own copy.
 * Ring chunks are recycled only after a fence written behind the draws that used them.
 */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <malloc.h>

#include "cmgfx_internal.h"

#define D cmgfx_dev

static u32 swap_halves(u32 v) { return (v << 16) | (v >> 16); }

void cmgfx_program_release(cmgfx_program *p)
{
    if (p->static_mem) {
        /* may still be referenced by queued draws */
        cmgfx_finish();
        rsxFree(p->static_mem);
    }
    free(p->image);
    p->magic = 0;
}

int cmgfx_program_init_image(cmgfx_program *p, const void *fpo, u32 size)
{
    memset(p, 0, sizeof(*p));
    if (!fpo || size < sizeof(rsxFragmentProgram))
        return CMGFX_ERR_FORMAT;
    p->image = memalign(16, size);
    if (!p->image)
        return CMGFX_ERR_NOMEM;
    memcpy(p->image, fpo, size);
    p->image_size = size;
    p->fp = (rsxFragmentProgram *)p->image;

    void *uc = NULL;
    u32 ucsz = 0;
    rsxFragmentProgramGetUCode(p->fp, &uc, &ucsz);
    u8 *lo = (u8 *)p->image, *hi = lo + size;
    if (!uc || !ucsz || (u8 *)uc < lo || (u8 *)uc + ucsz > hi) {
        free(p->image);
        p->image = NULL;
        return CMGFX_ERR_FORMAT;
    }
    p->ucode = (u8 *)uc;
    p->ucode_size = ucsz;

    /* samplers -> texture units */
    u16 na = rsxFragmentProgramGetNumAttrib(p->fp);
    rsxProgramAttrib *attrs = rsxFragmentProgramGetAttribs(p->fp);
    for (u16 i = 0; attrs && i < na; i++)
        if (attrs[i].type >= PARAM_SAMPLER1D && attrs[i].type <= PARAM_SAMPLERRECT && attrs[i].index < 16)
            p->sampler_mask |= 1u << attrs[i].index;

    /* does any uniform live in the microcode? */
    u16 nc = rsxFragmentProgramGetNumConst(p->fp);
    rsxProgramConst *consts = rsxFragmentProgramGetConsts(p->fp);
    for (u16 i = 0; consts && i < nc; i++) {
        if (consts[i].index == 0xffffffffu || consts[i].is_internal)
            continue;
        rsxConstOffsetTable *t = rsxFragmentProgramGetConstOffsetTable(p->fp, consts[i].index);
        if (t && t->num)
            p->has_consts = 1;
    }

    if (!p->has_consts) {
        /* one fixed copy in RSX local memory is enough */
        p->static_mem = rsxMemalign(64, ucsz);
        if (!p->static_mem) {
            free(p->image);
            p->image = NULL;
            return CMGFX_ERR_NOMEM;
        }
        memcpy(p->static_mem, p->ucode, ucsz);
        __asm__ volatile("sync" ::: "memory");
        rsxAddressToOffset(p->static_mem, &p->static_offset);
    }
    p->magic = CMGFX_PROG_MAGIC;
    p->dirty = 1;
    return CMGFX_OK;
}

cmgfx_program *cmgfx_program_create(const void *fpo, u32 size, int *err)
{
    if (err) *err = CMGFX_OK;
    if (!D.initialized) {
        if (err) *err = CMGFX_ERR_STATE;
        return NULL;
    }
    cmgfx_program *p = (cmgfx_program *)calloc(1, sizeof(*p));
    if (!p) {
        if (err) *err = CMGFX_ERR_NOMEM;
        return NULL;
    }
    int rc = cmgfx_program_init_image(p, fpo, size);
    if (rc != CMGFX_OK) {
        free(p);
        if (err) *err = rc;
        return NULL;
    }
    return p;
}

void cmgfx_program_destroy(cmgfx_program *p)
{
    if (!p || p->magic != CMGFX_PROG_MAGIC || p == &D.default_fp)
        return;
    if (D.program == p) {
        if (D.batch_active)
            cmgfx_sprite_flush();
        D.program = NULL;
        D.state_emitted = 0;
    }
    cmgfx_program_release(p);
    free(p);
}

int32_t cmgfx_program_find_param(const cmgfx_program *p, const char *name)
{
    if (!p || p->magic != CMGFX_PROG_MAGIC || !name)
        return -1;
    u16 nc = rsxFragmentProgramGetNumConst(p->fp);
    rsxProgramConst *consts = rsxFragmentProgramGetConsts(p->fp);
    rsxProgramConst *c = rsxFragmentProgramGetConst(p->fp, name);
    if (!c || !consts)
        return -1;
    int32_t idx = (int32_t)(c - consts);
    return (idx >= 0 && idx < nc) ? idx : -1;
}

int32_t cmgfx_program_find_sampler(const cmgfx_program *p, const char *name)
{
    if (!p || p->magic != CMGFX_PROG_MAGIC || !name)
        return -1;
    rsxProgramAttrib *a = rsxFragmentProgramGetAttrib(p->fp, name);
    if (!a || a->type < PARAM_SAMPLER1D || a->type > PARAM_SAMPLERRECT)
        return -1;
    return (int32_t)a->index;
}

void cmgfx_program_set_param(cmgfx_program *p, int32_t param, const float *v, u32 count)
{
    if (!p || p->magic != CMGFX_PROG_MAGIC || param < 0 || !v)
        return;
    u16 nc = rsxFragmentProgramGetNumConst(p->fp);
    rsxProgramConst *consts = rsxFragmentProgramGetConsts(p->fp);
    if (!consts || param >= nc)
        return;
    rsxProgramConst *c = &consts[param];
    if (c->index == 0xffffffffu)
        return;                         /* uniform not referenced by the code */
    rsxConstOffsetTable *t = rsxFragmentProgramGetConstOffsetTable(p->fp, c->index);
    if (!t || !t->num)
        return;
    if (count > 4)
        count = 4;
    u32 words[4] = { 0, 0, 0, 0 };
    for (u32 i = 0; i < count; i++) {
        union { float f; u32 u; } cv;
        cv.f = v[i];
        words[i] = swap_halves(cv.u);
    }
    /* a uniform used with fewer components than 4 keeps the rest of its block */
    if (D.batch_active && D.program == p)
        cmgfx_sprite_flush();           /* sprites queued so far keep the old values */
    for (u32 k = 0; k < t->num; k++) {
        u32 off = t->offset[k];
        if (off + 16 > p->ucode_size)
            continue;
        u32 *dst = (u32 *)(p->ucode + off);
        for (u32 i = 0; i < count; i++)
            dst[i] = words[i];
    }
    p->dirty = 1;
}

void cmgfx_program_set_float(cmgfx_program *p, int32_t param, float v)
{
    cmgfx_program_set_param(p, param, &v, 1);
}

void cmgfx_set_program(cmgfx_program *p)
{
    if (p && p->magic != CMGFX_PROG_MAGIC)
        return;
    if (p == &D.default_fp)
        p = NULL;
    if (p == D.program)
        return;
    if (D.batch_active)
        cmgfx_sprite_flush();
    D.program = p;
    D.state_emitted = 0;
}

/* Points the RSX at an up-to-date copy of the program's microcode. */
void cmgfx_program_bind(cmgfx_program *p)
{
    u32 offset;
    if (!p->has_consts) {
        offset = p->static_offset;
    } else {
        int stale = !p->uploaded || p->dirty ||
                    (D.pring.generation - p->upload_generation) >= D.pring.nchunks - 1;
        if (stale) {
            int switched;
            void *dst = cmgfx_ring_alloc(&D.pring, (p->ucode_size + 63) & ~63u, 64, &offset, &switched);
            if (!dst) {
                CMGFX_LOG("fragment program of %u bytes does not fit a ring chunk\n", p->ucode_size);
                return;
            }
            memcpy(dst, p->ucode, p->ucode_size);
            __asm__ volatile("sync" ::: "memory");
            p->uploaded = 1;
            p->upload_offset = offset;
            p->upload_generation = D.pring.generation;
            p->dirty = 0;
            D.stats.program_uploads++;
        } else {
            offset = p->upload_offset;
        }
    }
    rsxLoadFragmentProgramLocation(D.ctx, p->fp, offset, GCM_LOCATION_RSX);
}
