/* cil_runtime.c - exceptions, type checks, arrays, strings, console, number formatting. */
#if defined(_MSC_VER) && !defined(_CRT_SECURE_NO_WARNINGS)
#define _CRT_SECURE_NO_WARNINGS   /* snprintf/strtod are fine */
#endif
#include "cil_runtime.h"
#include <stdio.h>
#include <stdlib.h>

CIL_THREAD_LOCAL cil_exframe* cil_cur_frame;

/* ------------------------------------------------------------------ lifecycle */

void cil_rt_init(void* stack_base)
{
    cil_platform_init();
    cil_gc_set_stack_base(stack_base);
}

void cil_rt_shutdown(void)
{
    const char* s = cil_platform_getenv("CIL2C_GC_STATS");
    if (s && *s && *s != '0') cil_gc_print_stats();
    cil_platform_flush();
}

/* ------------------------------------------------------------------ exceptions */

static void write_utf16(int fd, const uint16_t* s, int32_t n);

static int g_in_unhandled;

static CIL_NORETURN void cil_unhandled(cil_object* ex)
{
    static const char prefix[] = "Unhandled exception. ";
    cil_platform_flush();
    cil_platform_write(2, prefix, sizeof(prefix) - 1);
    if (!g_in_unhandled) {
        cil_string* s;
        g_in_unhandled = 1;
        s = cil_glue_to_string(ex);          /* may throw again: guarded above */
        if (s) write_utf16(2, s->chars, s->length);
    } else {
        cil_platform_write(2, ex->type->name, strlen(ex->type->name));
    }
    cil_platform_write(2, "\n", 1);
    cil_platform_exit(-532462766);           /* 0xE0434352, what .NET returns on Windows */
}

void (*cil_on_throw)(cil_object* ex);

void cil_throw(void* ex)
{
    cil_exframe* f;
    if (!ex) ex = cil_glue_new_exception(CIL_EX_NULLREF);   /* `throw null` */
    if (cil_on_throw) cil_on_throw((cil_object*)ex);
    f = cil_cur_frame;
    if (!f) cil_unhandled((cil_object*)ex);
    cil_cur_frame = f->prev;      /* the frame is consumed by the landing */
    f->exc = (cil_object*)ex;
    longjmp(f->jb, 1);
    CIL_UNREACHABLE();   /* newlib (PSL1GHT) does not declare longjmp noreturn */
}

void cil_throw_kind(int kind)
{
    cil_throw(cil_glue_new_exception(kind));
}

void cil_abstract_method(void)
{
    cil_throw_kind(CIL_EX_NOTSUPPORTED);
}

/* ------------------------------------------------------------------ type checks */

int cil_is_assignable(const cil_type* from, const cil_type* to)
{
    const cil_type* t;
    uint32_t i;
    if (from == to) return 1;
    if (to->flags & CIL_TF_INTERFACE) {
        for (i = 0; i < from->n_itfs; i++)
            if (from->itfs[i].itf == to) return 1;
        return 0;
    }
    if (to->flags & CIL_TF_ARRAY) {
        if (!(from->flags & CIL_TF_ARRAY)) return 0;
        if ((from->flags & CIL_TF_MDARRAY) != (to->flags & CIL_TF_MDARRAY) || from->rank != to->rank) return 0;
        if ((from->flags & CIL_TF_ELEM_REF) && (to->flags & CIL_TF_ELEM_REF))
            return cil_is_assignable(from->element, to->element);   /* array covariance */
        return from->element == to->element;
    }
    /* System.Object: the only class without a base */
    if (to->base == NULL && !(to->flags & CIL_TF_VALUETYPE)) return 1;
    for (t = from->base; t; t = t->base)
        if (t == to) return 1;
    return 0;
}

void* cil_isinst(void* o, const cil_type* t)
{
    if (!o) return NULL;
    return cil_is_assignable(((cil_object*)o)->type, t) ? o : NULL;
}

const int cil_nonnull_marker = 1;

static CIL_NORETURN void throw_cast(const cil_type* from, const cil_type* to)
{
    char buf[600];
    snprintf(buf, sizeof(buf), "Unable to cast object of type '%.250s' to type '%.250s'.", from->name, to->name);
    cil_throw(cil_glue_new_exception_msg(CIL_EX_INVALIDCAST, cil_string_from_utf8(buf)));
}

void* cil_castclass(void* o, const cil_type* t)
{
    if (!o) return NULL;
    if (!cil_is_assignable(((cil_object*)o)->type, t)) throw_cast(((cil_object*)o)->type, t);
    return o;
}

void* cil_unbox(void* o, const cil_type* t)
{
    const cil_type* ot;
    if (!o) cil_throw_kind(CIL_EX_NULLREF);
    ot = ((cil_object*)o)->type;
    if (ot != t) {
        /* an enum and its underlying primitive unbox to each other */
        const cil_type* a = ot->underlying ? ot->underlying : ot;
        const cil_type* b = t->underlying ? t->underlying : t;
        if (a != b) throw_cast(ot, t);
    }
    return (char*)o + ot->box_offset;
}

const cil_fnptr* cil_itf_lookup(void* o, const cil_type* itf)
{
    const cil_type* t;
    uint32_t i;
    if (!o) cil_throw_kind(CIL_EX_NULLREF);
    t = ((cil_object*)o)->type;
    for (i = 0; i < t->n_itfs; i++)
        if (t->itfs[i].itf == itf) return t->itfs[i].methods;
    cil_throw_kind(CIL_EX_INVALIDCAST);
}

/* ------------------------------------------------------------------ arrays */

/* The bytes of n elements. In a size_t of 32 bits (WebAssembly) the product can wrap: a wrong length from a
   damaged file would then get a few bytes, and every index would be right for it. */
static size_t bytes_of(uint64_t n, size_t element)
{
    if (n * element > SIZE_MAX / 8) cil_throw_kind(CIL_EX_OUTOFMEMORY);
    return (size_t)(n * element);
}

cil_array* cil_new_array(const cil_type* arrtype, intptr_t n)
{
    cil_array* a;
    if (n < 0 || n > INT32_MAX) cil_throw_kind(CIL_EX_OVERFLOW);
    a = (cil_array*)cil_gc_alloc(arrtype, offsetof(cil_array, data) + bytes_of(n, arrtype->size));
    a->length = (int32_t)n;
    return a;
}

void cil_stelem_ref(void* arr, intptr_t i, void* v)
{
    void** slot = (void**)cil_elem_addr(arr, i, sizeof(void*));
    if (v && !cil_is_assignable(((cil_object*)v)->type, ((cil_object*)arr)->type->element))
        cil_throw_kind(CIL_EX_ARRAYTYPEMISMATCH);
    *slot = v;
}

int32_t cil_array_length(cil_array* a)
{
    return cil_arr_len(a);
}

/* ------------------------------------------------------------------ strings */

cil_string* cil_new_string(int32_t len)
{
    cil_string* s;
    if (len < 0) cil_throw_kind(CIL_EX_ARGUMENTOUTOFRANGE);
    s = (cil_string*)cil_gc_alloc(cil_td_string, offsetof(cil_string, chars) + bytes_of((uint64_t)len + 1, sizeof(uint16_t)));
    s->length = len;
    return s;
}

static cil_string* str_ascii(const char* p, size_t n)
{
    cil_string* s = cil_new_string((int32_t)n);
    size_t i;
    for (i = 0; i < n; i++) s->chars[i] = (uint8_t)p[i];
    return s;
}

cil_string* cil_string_from_utf8(const char* p)
{
    /* never more UTF-16 units than bytes, also for damaged UTF-8 */
    const unsigned char* s = (const unsigned char*)p;
    size_t i = 0, n = strlen(p);
    cil_string* r;
    if (n > INT32_MAX) cil_throw_kind(CIL_EX_OUTOFMEMORY);
    r = cil_new_string((int32_t)n);
    n = 0;
    while (s[i]) {
        uint32_t c = s[i];
        if (c < 0x80) { i += 1; }
        else if ((c & 0xE0) == 0xC0 && s[i + 1]) { c = ((c & 0x1F) << 6) | (s[i + 1] & 0x3F); i += 2; }
        else if ((c & 0xF0) == 0xE0 && s[i + 1] && s[i + 2]) { c = ((c & 0x0F) << 12) | ((s[i + 1] & 0x3F) << 6) | (s[i + 2] & 0x3F); i += 3; }
        else if (c >= 0xF0 && s[i + 1] && s[i + 2] && s[i + 3]) {
            c = ((c & 0x07) << 18) | ((s[i + 1] & 0x3F) << 12) | ((s[i + 2] & 0x3F) << 6) | (s[i + 3] & 0x3F);
            i += 4;
            c -= 0x10000;
            r->chars[n++] = (uint16_t)(0xD800 + (c >> 10));
            c = 0xDC00 + (c & 0x3FF);
        } else { i += 1; c = 0xFFFD; }
        r->chars[n++] = (uint16_t)c;
    }
    r->length = (int32_t)n;
    return r;
}

static int32_t slen(cil_string* s) { return s ? s->length : 0; }

static cil_string* concat_n(cil_string** parts, int count)
{
    int64_t total = 0;
    int i;
    cil_string* r;
    uint16_t* d;
    for (i = 0; i < count; i++) total += slen(parts[i]);
    if (total > INT32_MAX) cil_throw_kind(CIL_EX_OUTOFMEMORY);
    r = cil_new_string((int32_t)total);
    d = r->chars;
    for (i = 0; i < count; i++)
        if (parts[i]) { memcpy(d, parts[i]->chars, sizeof(uint16_t) * (size_t)parts[i]->length); d += parts[i]->length; }
    return r;
}

cil_string* cil_string_concat2(cil_string* a, cil_string* b) { cil_string* p[2]; p[0] = a; p[1] = b; return concat_n(p, 2); }
cil_string* cil_string_concat3(cil_string* a, cil_string* b, cil_string* c) { cil_string* p[3]; p[0] = a; p[1] = b; p[2] = c; return concat_n(p, 3); }
cil_string* cil_string_concat4(cil_string* a, cil_string* b, cil_string* c, cil_string* d) { cil_string* p[4]; p[0] = a; p[1] = b; p[2] = c; p[3] = d; return concat_n(p, 4); }

cil_string* cil_string_concat_array(cil_array* values)
{
    /* the array keeps the parts alive while concat_n allocates */
    return concat_n((cil_string**)CIL_ARRAY_DATA(values), cil_arr_len(values));
}

uint8_t cil_string_equals(cil_string* a, cil_string* b)
{
    if (a == b) return 1;
    if (!a || !b || a->length != b->length) return 0;
    return memcmp(a->chars, b->chars, sizeof(uint16_t) * (size_t)a->length) == 0;
}

int32_t cil_string_hashcode(cil_string* s)
{
    uint32_t h = 2166136261u;   /* FNV-1a over UTF-16 code units */
    int32_t i;
    for (i = 0; i < s->length; i++) { h ^= s->chars[i]; h *= 16777619u; }
    return (int32_t)h;
}

uint16_t cil_string_get_chars(cil_string* s, int32_t index)
{
    if (!s) cil_throw_kind(CIL_EX_NULLREF);
    if ((uint32_t)index >= (uint32_t)s->length) cil_throw_kind(CIL_EX_INDEX);
    return s->chars[index];
}

cil_string* cil_string_substring(cil_string* s, int32_t start, int32_t length)
{
    cil_string* r;
    if (!s) cil_throw_kind(CIL_EX_NULLREF);
    if (start < 0 || length < 0 || start > s->length - length) cil_throw_kind(CIL_EX_ARGUMENTOUTOFRANGE);
    r = cil_new_string(length);
    memcpy(r->chars, s->chars + start, sizeof(uint16_t) * (size_t)length);
    return r;
}

cil_string* cil_string_fill(uint16_t c, int32_t count)
{
    cil_string* r = cil_new_string(count);
    int32_t i;
    for (i = 0; i < count; i++) r->chars[i] = c;
    return r;
}

cil_string* cil_string_from_chars(cil_array* chars, int32_t start, int32_t length)
{
    cil_string* r;
    if (!chars) cil_throw_kind(CIL_EX_NULLREF);
    if (start < 0 || length < 0 || start > chars->length - length) cil_throw_kind(CIL_EX_ARGUMENTOUTOFRANGE);
    r = cil_new_string(length);
    memcpy(r->chars, (uint16_t*)CIL_ARRAY_DATA(chars) + start, sizeof(uint16_t) * (size_t)length);
    return r;
}

/* ------------------------------------------------------------------ console */

static void write_utf16(int fd, const uint16_t* s, int32_t n)
{
    char buf[512];
    size_t k = 0;
    int32_t i;
    for (i = 0; i < n; i++) {
        uint32_t c = s[i];
        if (c >= 0xD800 && c <= 0xDBFF && i + 1 < n && s[i + 1] >= 0xDC00 && s[i + 1] <= 0xDFFF) {
            c = 0x10000 + ((c - 0xD800) << 10) + (s[i + 1] - 0xDC00u);
            i++;
        } else if (c >= 0xD800 && c <= 0xDFFF) {
            c = 0xFFFD;
        }
        if (k + 4 > sizeof(buf)) { cil_platform_write(fd, buf, k); k = 0; }
        if (c < 0x80) buf[k++] = (char)c;
        else if (c < 0x800) { buf[k++] = (char)(0xC0 | (c >> 6)); buf[k++] = (char)(0x80 | (c & 0x3F)); }
        else if (c < 0x10000) { buf[k++] = (char)(0xE0 | (c >> 12)); buf[k++] = (char)(0x80 | ((c >> 6) & 0x3F)); buf[k++] = (char)(0x80 | (c & 0x3F)); }
        else { buf[k++] = (char)(0xF0 | (c >> 18)); buf[k++] = (char)(0x80 | ((c >> 12) & 0x3F)); buf[k++] = (char)(0x80 | ((c >> 6) & 0x3F)); buf[k++] = (char)(0x80 | (c & 0x3F)); }
    }
    if (k) cil_platform_write(fd, buf, k);
}

void cil_console_write(cil_string* s)
{
    if (s) write_utf16(1, s->chars, s->length);
}

void cil_console_newline(void)
{
    cil_platform_write(1, "\n", 1);   /* text-mode stdout gives CRLF on Windows, like .NET */
}

/* ------------------------------------------------------------------ number formatting */

cil_string* cil_fmt_u8(uint64_t v)
{
    char buf[24];
    char* p = buf + sizeof(buf);
    do { *--p = (char)('0' + (int)(v % 10)); v /= 10; } while (v);
    return str_ascii(p, (size_t)(buf + sizeof(buf) - p));
}

cil_string* cil_fmt_i8(int64_t v)
{
    char buf[24];
    char* p = buf + sizeof(buf);
    uint64_t u = v < 0 ? 0ull - (uint64_t)v : (uint64_t)v;
    do { *--p = (char)('0' + (int)(u % 10)); u /= 10; } while (u);
    if (v < 0) *--p = '-';
    return str_ascii(p, (size_t)(buf + sizeof(buf) - p));
}

cil_string* cil_fmt_i4(int32_t v) { return cil_fmt_i8(v); }
cil_string* cil_fmt_u4(uint32_t v) { return cil_fmt_u8(v); }

cil_string* cil_fmt_char(uint16_t c)
{
    cil_string* s = cil_new_string(1);
    s->chars[0] = c;
    return s;
}

/*
 * Floating point: the shortest digit string that round-trips (like .NET Core 3.0+),
 * found by trying increasing precisions with printf("%.*e") and reading back with
 * strtod. Layout follows .NET's "G" rules for double/float.ToString() in the
 * invariant culture: scientific notation when the decimal exponent is >= max(digits, 15)
 * (7 for float) or < -5, exponent written as E+XX / E-XX with at least two digits.
 */
static cil_string* fmt_float(double v, int is_single)
{
    char buf[64], digits[32], out[64];
    int prec, nd = 0, exp10 = 0, k = 0, i, digpos, nmax;
    const char* p;
    if (isnan(v)) return str_ascii("NaN", 3);
    if (isinf(v)) return v > 0 ? str_ascii("Infinity", 8) : str_ascii("-Infinity", 9);
    if (v == 0) return signbit(v) ? str_ascii("-0", 2) : str_ascii("0", 1);

    for (prec = 1; prec <= 17; prec++) {
        double back;
        snprintf(buf, sizeof(buf), "%.*e", prec - 1, v);
        back = strtod(buf, NULL);
        if (is_single ? ((float)back == (float)v) : (back == v)) break;
    }
    p = buf;
    if (*p == '-') { out[k++] = '-'; p++; }
    for (; *p && *p != 'e' && *p != 'E'; p++)
        if (*p >= '0' && *p <= '9') digits[nd++] = *p;
    if (*p) exp10 = atoi(p + 1);
    while (nd > 1 && digits[nd - 1] == '0') nd--;
    digits[nd] = 0;

    nmax = is_single ? 9 : 17;   /* .NET Core 3.0+: max(digits, MaxRoundTripDigits) */
    if (nd > nmax) nmax = nd;
    digpos = exp10 + 1;
    if (digpos > nmax || digpos < -3) {
        int e = exp10, ae;
        out[k++] = digits[0];
        if (nd > 1) { out[k++] = '.'; for (i = 1; i < nd; i++) out[k++] = digits[i]; }
        out[k++] = 'E';
        out[k++] = e < 0 ? '-' : '+';
        ae = e < 0 ? -e : e;
        if (ae >= 100) out[k++] = (char)('0' + ae / 100);
        out[k++] = (char)('0' + (ae / 10) % 10);
        out[k++] = (char)('0' + ae % 10);
    } else if (digpos <= 0) {
        out[k++] = '0'; out[k++] = '.';
        for (i = 0; i < -digpos; i++) out[k++] = '0';
        for (i = 0; i < nd; i++) out[k++] = digits[i];
    } else {
        for (i = 0; i < digpos; i++) out[k++] = i < nd ? digits[i] : '0';
        if (nd > digpos) { out[k++] = '.'; for (i = digpos; i < nd; i++) out[k++] = digits[i]; }
    }
    return str_ascii(out, (size_t)k);
}

cil_string* cil_fmt_r8(double v) { return fmt_float(v, 0); }
cil_string* cil_fmt_r4(float v) { return fmt_float((double)v, 1); }

/* ------------------------------------------------------------------ System.Object / ValueType / Enum helpers */

cil_string* cil_type_name_of(intptr_t td)
{
    return cil_string_from_utf8(((const cil_type*)cil_nullchk((void*)td))->name);
}

cil_string* cil_object_typename(cil_object* o)
{
    return cil_string_from_utf8(((cil_object*)cil_nullchk(o))->type->name);
}

int32_t cil_object_hashcode(cil_object* o)
{
    /* the GC never moves objects, so the address is a stable identity hash */
    uintptr_t a = (uintptr_t)o;
    return (int32_t)(uint32_t)((a >> 3) ^ (a >> 35));
}

uint8_t cil_valuetype_equals(cil_object* a, cil_object* b)
{
    /* bitwise comparison of the boxed values (exact for primitives and for
       structs without padding, floats or references to equal-but-distinct objects) */
    if (!b || a->type != b->type) return 0;
    return memcmp((char*)a + a->type->box_offset, (char*)b + b->type->box_offset, a->type->size) == 0;
}

int32_t cil_valuetype_hashcode(cil_object* a)
{
    const unsigned char* p = (const unsigned char*)a + a->type->box_offset;
    uint32_t h = 2166136261u, i;
    for (i = 0; i < a->type->size; i++) { h ^= p[i]; h *= 16777619u; }
    return (int32_t)h;
}

int64_t cil_enum_value(cil_object* e)
{
    const cil_type* t = ((cil_object*)cil_nullchk(e))->type;
    const cil_type* u = t->underlying ? t->underlying : t;
    const void* p = (const char*)e + t->box_offset;
    int is_unsigned = (u->flags & CIL_TF_UNSIGNED) != 0;
    switch (t->size) {
    case 1: return is_unsigned ? (int64_t)*(const uint8_t*)p : (int64_t)*(const int8_t*)p;
    case 2: return is_unsigned ? (int64_t)*(const uint16_t*)p : (int64_t)*(const int16_t*)p;
    case 4: return is_unsigned ? (int64_t)*(const uint32_t*)p : (int64_t)*(const int32_t*)p;
    default: return *(const int64_t*)p;
    }
}

cil_string* cil_enum_tostring(cil_object* e)
{
    const cil_type* t = e->type;
    const cil_type* u = t->underlying;
    int64_t v = cil_enum_value(e), rest;
    uint32_t i;
    int is_unsigned = u && (u->flags & CIL_TF_UNSIGNED);
    for (i = 0; i < t->n_enum; i++)
        if (t->enum_values[i] == v) return cil_string_from_utf8(t->enum_names[i]);
    /* [Flags]-style combination: "A, B" when every set bit is covered by named values
       (names listed from the highest value down, like .NET) */
    if (v != 0 && (t->flags & CIL_TF_FLAGS)) {
        char buf[1024];
        size_t k = 0;
        int first = 1;
        uint32_t j;
        rest = v;
        buf[0] = 0;
        for (j = t->n_enum; j-- > 0;) {
            int64_t ev = t->enum_values[j];
            if (ev != 0 && (rest & ev) == ev) rest &= ~ev;
        }
        if (rest == 0) {
            /* emit in ascending order of value */
            for (i = 0; i < t->n_enum; i++) {
                int64_t ev = t->enum_values[i];
                size_t len;
                if (ev == 0 || (v & ev) != ev) continue;
                len = strlen(t->enum_names[i]);
                if (k + len + 3 >= sizeof(buf)) break;
                if (!first) { buf[k++] = ','; buf[k++] = ' '; }
                memcpy(buf + k, t->enum_names[i], len);
                k += len;
                first = 0;
            }
            buf[k] = 0;
            return cil_string_from_utf8(buf);
        }
    }
    return is_unsigned ? cil_fmt_u8((uint64_t)v) : cil_fmt_i8(v);
}

/* ------------------------------------------------------------------ object helpers */

cil_object* cil_object_clone(cil_object* o)
{
    cil_gchdr* h = (cil_gchdr*)cil_nullchk(o) - 1;
    size_t size = (size_t)(h->info >> 2);
    void* r;
    if (h->info & CIL_GC_PERMANENT) cil_throw_kind(CIL_EX_NOTSUPPORTED);
    r = cil_gc_alloc(o->type, size);
    memcpy(r, o, size);
    return (cil_object*)r;
}

uint8_t cil_object_same_type(cil_object* a, cil_object* b)
{
    return ((cil_object*)cil_nullchk(a))->type == ((cil_object*)cil_nullchk(b))->type;
}

/* ------------------------------------------------------------------ Array.Copy / Array.Clear (bounds checked by the corlib) */

void cil_array_copy(cil_array* src, int32_t si, cil_array* dst, int32_t di, int32_t n)
{
    const cil_type* st = ((cil_object*)cil_nullchk(src))->type;
    const cil_type* dt = ((cil_object*)cil_nullchk(dst))->type;
    size_t es = st->size;
    if (n <= 0) return;
    if (st == dt || (!(st->flags & CIL_TF_ELEM_REF) && !(dt->flags & CIL_TF_ELEM_REF) && st->element == dt->element)) {
        memmove((char*)CIL_ARRAY_ELEMS(dst) + (size_t)di * es, (char*)CIL_ARRAY_ELEMS(src) + (size_t)si * es, (size_t)n * es);
        return;
    }
    if ((st->flags & CIL_TF_ELEM_REF) && (dt->flags & CIL_TF_ELEM_REF)) {
        /* different reference element types: check every element (src != dst here) */
        void** s = (void**)CIL_ARRAY_ELEMS(src) + si;
        void** d = (void**)CIL_ARRAY_ELEMS(dst) + di;
        int32_t i;
        for (i = 0; i < n; i++)
            if (s[i] && !cil_is_assignable(((cil_object*)s[i])->type, dt->element)) cil_throw_kind(CIL_EX_INVALIDCAST);
        memmove(d, s, (size_t)n * sizeof(void*));
        return;
    }
    cil_throw_kind(CIL_EX_ARRAYTYPEMISMATCH);
}

void cil_array_clear(cil_array* a, int32_t index, int32_t n)
{
    const cil_type* t = ((cil_object*)cil_nullchk(a))->type;
    if (n > 0) memset((char*)CIL_ARRAY_ELEMS(a) + (size_t)index * t->size, 0, (size_t)n * t->size);
}

void* cil_array_data(cil_array* a)
{
    return CIL_ARRAY_ELEMS(cil_nullchk(a));
}

cil_array* cil_new_mdarray(const cil_type* arrtype, int32_t rank, const int32_t* lengths)
{
    int64_t total = 1;
    int32_t i;
    cil_array* a;
    for (i = 0; i < rank; i++) {
        if (lengths[i] < 0) cil_throw_kind(CIL_EX_OVERFLOW);
        total *= lengths[i];
        if (total > INT32_MAX) cil_throw_kind(CIL_EX_OUTOFMEMORY);
    }
    a = (cil_array*)cil_gc_alloc(arrtype, offsetof(cil_array, data) + CIL_MD_PREFIX(rank) + bytes_of(total, arrtype->size));
    a->length = (int32_t)total;
    a->reserved = rank;
    for (i = 0; i < rank; i++) CIL_MD_DIMS(a)[i] = lengths[i];
    return a;
}

void* cil_md_elem_addr(void* a, int32_t rank, const int32_t* idx)
{
    cil_array* arr = (cil_array*)cil_nullchk(a);
    const int32_t* dims = CIL_MD_DIMS(arr);
    size_t off = 0;
    int32_t i;
    for (i = 0; i < rank; i++) {
        if ((uint32_t)idx[i] >= (uint32_t)dims[i]) cil_throw_kind(CIL_EX_INDEX);
        off = off * (size_t)dims[i] + (size_t)idx[i];
    }
    return (char*)arr->data + CIL_MD_PREFIX(rank) + off * arr->hdr.type->size;
}

void cil_md_stelem_ref(void* a, int32_t rank, const int32_t* idx, void* v)
{
    void** slot = (void**)cil_md_elem_addr(a, rank, idx);
    if (v && !cil_is_assignable(((cil_object*)v)->type, ((cil_object*)a)->type->element))
        cil_throw_kind(CIL_EX_ARRAYTYPEMISMATCH);
    *slot = v;
}

int32_t cil_array_get_length(cil_array* a, int32_t dim)
{
    const cil_type* t = ((cil_object*)cil_nullchk(a))->type;
    int32_t rank = (t->flags & CIL_TF_MDARRAY) ? (int32_t)t->rank : 1;
    if (dim < 0 || dim >= rank) cil_throw_kind(CIL_EX_INDEX);
    return (t->flags & CIL_TF_MDARRAY) ? CIL_MD_DIMS(a)[dim] : a->length;
}

int32_t cil_array_rank(cil_array* a)
{
    const cil_type* t = ((cil_object*)cil_nullchk(a))->type;
    return (t->flags & CIL_TF_MDARRAY) ? (int32_t)t->rank : 1;
}

/* ReadOnlySpan<T>/Span<T>(ref T): the corlib struct is { void* _pointer; int32_t _length; } */
typedef struct cil_span { void* pointer; int32_t length; } cil_span;
void cil_span_init(void* span, void* ref)
{
    ((cil_span*)span)->pointer = ref;
    ((cil_span*)span)->length = 1;
}

/* ------------------------------------------------------------------ more strings and formatting */

cil_string* cil_string_concat_chars(const uint16_t* a, int32_t na, const uint16_t* b, int32_t nb,
                                    const uint16_t* c, int32_t nc, const uint16_t* d, int32_t nd)
{
    /* the sources may point into strings on the heap: they are reachable from the caller's
       stack (conservatively scanned), so allocating here cannot free them */
    int64_t total = (int64_t)na + nb + nc + nd;
    cil_string* r;
    uint16_t* p;
    if (total > INT32_MAX) cil_throw_kind(CIL_EX_OUTOFMEMORY);
    r = cil_new_string((int32_t)total);
    p = r->chars;
    if (na) { memcpy(p, a, sizeof(uint16_t) * (size_t)na); p += na; }
    if (nb) { memcpy(p, b, sizeof(uint16_t) * (size_t)nb); p += nb; }
    if (nc) { memcpy(p, c, sizeof(uint16_t) * (size_t)nc); p += nc; }
    if (nd) { memcpy(p, d, sizeof(uint16_t) * (size_t)nd); }
    return r;
}

int32_t cil_string_compare_ordinal(cil_string* a, cil_string* b)
{
    int32_t n = a->length < b->length ? a->length : b->length, i;
    for (i = 0; i < n; i++)
        if (a->chars[i] != b->chars[i]) return (int32_t)a->chars[i] - (int32_t)b->chars[i];
    return a->length - b->length;
}

cil_string* cil_fmt_hex(uint64_t v, int32_t digits, uint8_t upper)
{
    char buf[80];
    char* p = buf + sizeof(buf);
    const char* hex = upper ? "0123456789ABCDEF" : "0123456789abcdef";
    int n = 0;
    if (digits > 64) digits = 64;
    do { *--p = hex[v & 15]; v >>= 4; n++; } while (v);
    while (n < digits) { *--p = '0'; n++; }
    return str_ascii(p, (size_t)(buf + sizeof(buf) - p));
}

/*
 * Fixed-point formatting ("F<n>", "N<n>"): exact decimal digits of the double from
 * printf("%.*e") with far more digits than needed, then round at the requested position
 * (half to even on exact ties), which is what .NET 9 does with the exact value.
 * Negative values keep their sign even when they round to zero ("-0.00"), like .NET.
 */
cil_string* cil_fmt_r8_fixed(double v, int32_t decimals, uint8_t group)
{
    char buf[200], digs[160], out[700];
    int nd = 0, exp10 = 0, keep, intlen, i, k = 0, ngroup;
    int neg = signbit(v) != 0;
    double a = fabs(v);
    const char* p;
    if (isnan(v)) return str_ascii("NaN", 3);
    if (isinf(v)) return neg ? str_ascii("-Infinity", 9) : str_ascii("Infinity", 8);
    if (decimals < 0) decimals = 0;
    if (decimals > 100) decimals = 100;
    if (a == 0) {
        digs[0] = '0'; nd = 1; exp10 = 0;
    } else {
        snprintf(buf, sizeof(buf), "%.*e", 120, a);
        for (p = buf; *p && *p != 'e'; p++) if (*p >= '0' && *p <= '9') digs[nd++] = *p;
        exp10 = atoi(p + 1);
    }
    /* value = 0.d1 d2 d3 ... * 10^(exp10 + 1) */
    keep = exp10 + 1 + decimals;           /* significant digits to keep */
    if (keep < 0) { nd = 1; digs[0] = '0'; exp10 = 0; }
    else if (keep < nd) {
        /* round half to even on an exact tie (what .NET 9 does: 0.5 -> "0", 1.5 -> "2", 2.5 -> "2") */
        int up = digs[keep] > '5';
        if (digs[keep] == '5') {
            int tail = 0;
            for (i = keep + 1; i < nd; i++) if (digs[i] != '0') { tail = 1; break; }
            up = tail || (keep > 0 && ((digs[keep - 1] - '0') & 1));
        }
        nd = keep;
        if (up) {
            for (i = nd - 1; i >= 0; i--) { if (digs[i] == '9') digs[i] = '0'; else { digs[i]++; break; } }
            if (i < 0) { memmove(digs + 1, digs, (size_t)nd); digs[0] = '1'; nd++; exp10++; }
        }
        if (nd == 0) { digs[0] = '0'; nd = 1; exp10 = 0; if (up) { digs[0] = '1'; exp10 = -decimals; } }
    }
    intlen = exp10 + 1;                    /* digits before the decimal point */
    if (neg) out[k++] = '-';
    if (intlen <= 0) out[k++] = '0';
    else {
        ngroup = intlen;
        for (i = 0; i < intlen; i++) {
            out[k++] = i < nd ? digs[i] : '0';
            ngroup--;
            if (group && ngroup > 0 && ngroup % 3 == 0) out[k++] = ',';
        }
    }
    if (decimals > 0) {
        out[k++] = '.';
        for (i = 0; i < decimals; i++) {
            int pos = intlen + i;          /* index into digs */
            out[k++] = (pos >= 0 && pos < nd) ? digs[pos] : '0';
        }
    }
    return str_ascii(out, (size_t)k);
}

double cil_parse_r8(cil_string* s, uint8_t* ok)
{
    char buf[128];
    char* end;
    int32_t i, a = 0, b;
    double d;
    *ok = 0;
    if (!s) return 0;
    b = s->length;
    while (a < b && (s->chars[a] == ' ' || (s->chars[a] >= 9 && s->chars[a] <= 13))) a++;
    while (b > a && (s->chars[b - 1] == ' ' || (s->chars[b - 1] >= 9 && s->chars[b - 1] <= 13))) b--;
    if (b - a <= 0 || b - a >= (int32_t)sizeof(buf)) return 0;
    for (i = a; i < b; i++) {
        uint16_t c = s->chars[i];
        if (c > 127) return 0;
        buf[i - a] = (char)c;
    }
    buf[b - a] = 0;
    if (strcmp(buf, "NaN") == 0) { *ok = 1; return NAN; }
    if (strcmp(buf, "Infinity") == 0 || strcmp(buf, "+Infinity") == 0) { *ok = 1; return INFINITY; }
    if (strcmp(buf, "-Infinity") == 0) { *ok = 1; return -INFINITY; }
    for (i = 0; buf[i]; i++)   /* only plain decimal syntax (no hex floats, no "inf"/"nan" words) */
        if (!((buf[i] >= '0' && buf[i] <= '9') || buf[i] == '.' || buf[i] == '-' || buf[i] == '+' || buf[i] == 'e' || buf[i] == 'E')) return 0;
    d = strtod(buf, &end);
    if (end == buf || *end) return 0;
    *ok = 1;
    return d;
}
