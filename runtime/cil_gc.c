/*
 * cil_gc.c - non-moving mark & sweep collector.
 *
 *  - Every object is a separate malloc block: [cil_gchdr][object]. All blocks are on
 *    one singly linked list (g_objects); cil_gchdr.info holds size << 2 | mark bits.
 *  - Roots: static fields (tables emitted by cil2c), extra registered slots, and the
 *    C stack of the (single) mutator thread, scanned conservatively: every aligned
 *    word between the current stack pointer and the stack base recorded at startup
 *    is tested against the heap. Interior pointers count (byrefs into arrays/fields).
 *  - Heap objects are traced precisely using the reference offsets in cil_type.
 *  - Sweep frees unmarked blocks. Collection happens when the bytes allocated since
 *    the last collection exceed a threshold (max(4 MB, live bytes)).
 *
 * WebAssembly keeps locals where no program can read them, so there is no stack to scan. The web
 * build collects only in cil_gc_safepoint, which the host calls between frames, when no compiled
 * method is running and the roots are the statics; until then the heap grows.
 *
 * Not thread-safe yet: the PS3 port needs safepoints for multiple PPU threads.
 */
#include "cil_runtime.h"
#include <stdio.h>
#include <stdlib.h>

#define CIL_GC_LARGE ((size_t)64 << 10)
#define GC_SIZE(h) ((size_t)((h)->info >> 2))

static cil_gchdr* g_objects;
static size_t g_count;
static size_t g_live_bytes;            /* after the last collection + allocated since */
static size_t g_since;                 /* bytes allocated since the last collection */
static size_t g_threshold = (size_t)4 << 20;
static size_t g_min_threshold = (size_t)4 << 20;
static char* g_stack_base;

static void** const* g_ref_roots;
static size_t g_n_ref_roots;
static const cil_vtroot* g_vt_roots;
static size_t g_n_vt_roots;
static void** g_extra_roots[64];
static size_t g_n_extra;

static void** g_mark_stack;
static size_t g_mark_top, g_mark_cap;

#if !defined(__EMSCRIPTEN__)
static cil_gchdr** g_sorted;           /* objects sorted by address, rebuilt per collection */
static uintptr_t g_heap_lo, g_heap_hi;
#endif

static size_t g_collections, g_freed_objects, g_freed_bytes;

size_t cil_gc_stack_depth(void)
{
    volatile char here = 0;
    const char* p = (const char*)&here;
    if (!g_stack_base) return 0;
    return (size_t)(g_stack_base > p ? g_stack_base - p : p - g_stack_base);
}

void cil_gc_set_stack_base(void* base)
{
    const char* s;
    g_stack_base = (char*)base;
    s = cil_platform_getenv("CIL2C_GC_THRESHOLD");
    if (s && *s) {
        long v = atol(s);
        if (v > 0) g_min_threshold = g_threshold = (size_t)v;
    }
}

void cil_gc_set_roots(void** const* refs, size_t nrefs, const cil_vtroot* vts, size_t nvts)
{
    g_ref_roots = refs; g_n_ref_roots = nrefs;
    g_vt_roots = vts; g_n_vt_roots = nvts;
}

void cil_gc_add_root(void** slot)
{
    if (g_n_extra == sizeof(g_extra_roots) / sizeof(g_extra_roots[0])) {
        fputs("cil gc: too many extra roots\n", stderr);
        abort();
    }
    g_extra_roots[g_n_extra++] = slot;
}

void* cil_gc_alloc(const cil_type* t, size_t size)
{
    cil_gchdr* h;
    if (g_since + size > g_threshold) cil_gc_collect();   /* web: at the next safepoint */
    h = (cil_gchdr*)calloc(1, sizeof(cil_gchdr) + size);
    if (!h) {
        cil_gc_collect();
        h = (cil_gchdr*)calloc(1, sizeof(cil_gchdr) + size);
        if (!h) {
            /* A size nobody can serve (a length from a damaged file or packet) is an error of the
               caller, as in .NET. When even small objects do not fit, nothing can go on. */
            if (size >= CIL_GC_LARGE) cil_throw_kind(CIL_EX_OUTOFMEMORY);
            fputs("cil gc: out of memory\n", stderr);
            abort();
        }
    }
    h->info = (uintptr_t)size << 2;
    h->next = g_objects;
    g_objects = h;
    g_count++;
    g_since += size;
    g_live_bytes += size;
    ((cil_object*)(h + 1))->type = t;
    return h + 1;
}

int64_t cil_gc_total_memory(void)
{
    return (int64_t)g_live_bytes;
}

/* ---------------------------------------------------------------- mark */

static const cil_type* g_scanning;     /* object being traced, for the diagnostic below */

static void mark(void* p)
{
    cil_gchdr* h;
    if (!p) return;
    if ((uintptr_t)p & (sizeof(void*) - 1)) {
        /* every object is pointer-aligned: a reference field that is not means a wrong GC map */
        fprintf(stderr, "cil gc: misaligned reference %p while tracing a %s\n", p,
                g_scanning ? g_scanning->name : "(root)");
        abort();
    }
    h = (cil_gchdr*)p - 1;
    if (h->info & (CIL_GC_MARK | CIL_GC_PERMANENT)) return;
    h->info |= CIL_GC_MARK;
    if (g_mark_top == g_mark_cap) {
        g_mark_cap = g_mark_cap ? g_mark_cap * 2 : 1024;
        g_mark_stack = (void**)realloc(g_mark_stack, g_mark_cap * sizeof(void*));
        if (!g_mark_stack) { fputs("cil gc: out of memory (mark stack)\n", stderr); abort(); }
    }
    g_mark_stack[g_mark_top++] = p;
}

static void mark_value(const char* base, const cil_type* vt)
{
    uint32_t k;
    for (k = 0; k < vt->n_refs; k++) mark(*(void* const*)(base + vt->refs[k]));
}

static void scan_object(cil_object* o)
{
    const cil_type* t = o->type;
    uint32_t k;
    g_scanning = t;
    if (t->flags & CIL_TF_ARRAY) {
        cil_array* a = (cil_array*)o;
        int32_t i;
        if (t->flags & CIL_TF_ELEM_REF) {
            void** d = (void**)CIL_ARRAY_ELEMS(a);
            for (i = 0; i < a->length; i++) mark(d[i]);
        } else if (t->element && t->element->n_refs) {
            const char* d = (const char*)CIL_ARRAY_ELEMS(a);
            for (i = 0; i < a->length; i++) {
                const char* e = d + (size_t)i * t->size;
                uint32_t r;
                for (r = 0; r < t->element->n_refs; r++) {
                    void* p = *(void* const*)(e + t->element->refs[r]);
                    if ((uintptr_t)p & (sizeof(void*) - 1)) {
                        size_t w;
                        fprintf(stderr, "cil gc: %s: element %d of %d, element size %u, ref offset %u holds %p; element words:",
                                t->name, (int)i, (int)a->length, (unsigned)t->size, (unsigned)t->element->refs[r], p);
                        for (w = 0; w + 4 <= t->size; w += 4) fprintf(stderr, " %08x", *(const uint32_t*)(e + w));
                        fprintf(stderr, "\n");
                        abort();
                    }
                    mark(p);
                }
            }
        }
    } else if (t->flags & CIL_TF_VALUETYPE) {
        mark_value((const char*)o + t->box_offset, t);
    } else {
        for (k = 0; k < t->n_refs; k++) mark(*(void**)((char*)o + t->refs[k]));
    }
}

#if !defined(__EMSCRIPTEN__)
static int cmp_hdr(const void* a, const void* b)
{
    uintptr_t x = (uintptr_t)*(cil_gchdr* const*)a, y = (uintptr_t)*(cil_gchdr* const*)b;
    return x < y ? -1 : (x > y ? 1 : 0);
}

/* Conservative test: does word w point into (or at) a live heap object? */
static void mark_conservative(uintptr_t w)
{
    size_t lo = 0, hi = g_count;
    cil_gchdr* h;
    uintptr_t start;
    if (w < g_heap_lo || w >= g_heap_hi) return;
    /* find the last object whose start is <= w */
    while (hi - lo > 1) {
        size_t mid = lo + (hi - lo) / 2;
        if ((uintptr_t)(g_sorted[mid] + 1) <= w) lo = mid; else hi = mid;
    }
    h = g_sorted[lo];
    start = (uintptr_t)(h + 1);
    if (w >= start && w < start + GC_SIZE(h)) mark((void*)start);
}

static CIL_NO_ASAN void scan_range(const char* lo, const char* hi)
{
    uintptr_t p = ((uintptr_t)lo + sizeof(void*) - 1) & ~(uintptr_t)(sizeof(void*) - 1);
    for (; p + sizeof(void*) <= (uintptr_t)hi; p += sizeof(void*))
        mark_conservative((uintptr_t)*(void* const*)p);
}

#endif

static CIL_NOINLINE void collect_inner(void* regs)
{
#if !defined(__EMSCRIPTEN__)
    void* here = NULL;
    char* sp = (char*)&here;
#endif
    cil_gchdr* h;
    cil_gchdr** link;
    size_t i, live = 0;

#if !defined(__EMSCRIPTEN__)
    /* sorted object table for the conservative lookup */
    g_sorted = (cil_gchdr**)malloc((g_count ? g_count : 1) * sizeof(cil_gchdr*));
    if (!g_sorted) { fputs("cil gc: out of memory (object table)\n", stderr); abort(); }
    for (i = 0, h = g_objects; h; h = h->next) g_sorted[i++] = h;
    qsort(g_sorted, g_count, sizeof(cil_gchdr*), cmp_hdr);
    if (g_count) {
        g_heap_lo = (uintptr_t)(g_sorted[0] + 1);
        g_heap_hi = (uintptr_t)(g_sorted[g_count - 1] + 1) + GC_SIZE(g_sorted[g_count - 1]);
    } else {
        g_heap_lo = g_heap_hi = 0;
    }
#endif

    /* roots */
    for (i = 0; i < g_n_ref_roots; i++) mark(*g_ref_roots[i]);
    for (i = 0; i < g_n_vt_roots; i++) mark_value((const char*)g_vt_roots[i].addr, g_vt_roots[i].type);
    for (i = 0; i < g_n_extra; i++) mark(*g_extra_roots[i]);
#if !defined(__EMSCRIPTEN__)
    if ((char*)regs < sp) sp = (char*)regs;
    if (g_stack_base) {
        if (sp < g_stack_base) scan_range(sp, g_stack_base + sizeof(void*));
        else scan_range(g_stack_base, sp);          /* upward-growing stack */
    }
#else
    (void)regs;
#endif

    /* trace */
    while (g_mark_top) scan_object((cil_object*)g_mark_stack[--g_mark_top]);

    /* sweep */
    link = &g_objects;
    while ((h = *link) != NULL) {
        if (h->info & CIL_GC_MARK) {
            h->info &= ~CIL_GC_MARK;
            live += GC_SIZE(h);
            link = &h->next;
        } else {
            *link = h->next;
            g_freed_bytes += GC_SIZE(h);
            g_freed_objects++;
            g_count--;
            free(h);
        }
    }
#if !defined(__EMSCRIPTEN__)
    free(g_sorted);
    g_sorted = NULL;
#endif

    g_live_bytes = live;
    g_since = 0;
    g_threshold = live > g_min_threshold ? live : g_min_threshold;
    g_collections++;
}

#if defined(__EMSCRIPTEN__)
static int g_wanted;
void cil_gc_collect(void) { g_wanted = 1; }

int cil_gc_safepoint(void)
{
    if (!g_wanted) return 0;
    g_wanted = 0;
    collect_inner(NULL);
    return 1;
}
#else
void cil_gc_collect(void)
{
    jmp_buf regs;                     /* callee-saved registers end up in here */
    CIL_SPILL_REGISTERS();
    if (setjmp(regs) == 0)
        collect_inner(&regs);
}
#endif

void cil_gc_print_stats(void)
{
    fprintf(stderr, "cil gc: %lu collections, %lu objects freed (%lu bytes), %lu objects live (%lu bytes)\n",
            (unsigned long)g_collections, (unsigned long)g_freed_objects, (unsigned long)g_freed_bytes,
            (unsigned long)g_count, (unsigned long)g_live_bytes);
}
