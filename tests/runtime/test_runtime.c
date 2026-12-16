/* Inputs that a damaged file or a hostile packet could bring to the C runtime. Built with
   AddressSanitizer by run_tests.py, so a read or write out of bounds ends the program. */
#include "cil_runtime.h"
#include <stdio.h>
#include <stdlib.h>

static const cil_type t_string = { "System.String", NULL, NULL, NULL, CIL_TF_STRING };
static const cil_type t_byte = { "System.Byte", NULL, NULL, NULL, CIL_TF_VALUETYPE, 1 };
static const cil_type t_bytes = { "System.Byte[]", NULL, &t_byte, NULL, CIL_TF_ARRAY, 1 };
static const cil_type t_exception = { "Exception", NULL, NULL, NULL, 0, sizeof(cil_object) };
const cil_type* const cil_td_string = &t_string;

static int g_kind;      /* the last exception */
cil_object* cil_glue_new_exception(int kind) { g_kind = kind; return (cil_object*)cil_gc_alloc(&t_exception, sizeof(cil_object)); }
cil_object* cil_glue_new_exception_msg(int kind, cil_string* msg) { (void)msg; return cil_glue_new_exception(kind); }
cil_string* cil_glue_to_string(cil_object* o) { (void)o; return NULL; }

static int g_failed;
static void check(int ok, const char* what) { if (!ok) { printf("FAIL: %s\n", what); g_failed = 1; } }

/* the exception that `action` throws, 0 = none */
static int thrown(void (*action)(void))
{
    cil_exframe f;
    g_kind = 0;
    cil_push_frame(&f);
    if (setjmp(f.jb) != 0) return g_kind;
    action();
    cil_pop_frame(&f);
    return 0;
}

static cil_array* g_array;
static void negative_string(void) { cil_new_string(-1); }
static void negative_fill(void) { cil_string_fill('x', -5); }
static void negative_array(void) { cil_new_array(&t_bytes, -1); }
static void huge_array(void)
{
    int i;
    for (i = 0; i < 64; i++) g_array = cil_new_array(&t_bytes, INT32_MAX);
}
static void element_at_end(void) { cil_elem_addr(g_array, 10, 1); }
static void element_before(void) { cil_elem_addr(g_array, -1, 1); }

static void utf8(const char* bytes, int32_t length)
{
    size_t n = strlen(bytes);
    char* copy = (char*)malloc(n + 1);      /* the end of the block is guarded */
    cil_string* s;
    memcpy(copy, bytes, n + 1);
    s = cil_string_from_utf8(copy);
    free(copy);
    check(s->length == length, bytes);
}

static int resolves(const char* path, int32_t nul_at)
{
    cil_string* s = cil_string_from_utf8(path);
    char* p;
    if (nul_at >= 0) s->chars[nul_at] = 0;
    p = cil_io_resolve(s);
    free(p);
    return p != NULL;
}

int main(void)
{
    int base = 0;
    cil_rt_init(&base);

    utf8("abc", 3);
    utf8("\xC3\xA9t\xC3\xA9", 3);
    utf8("\xF0\x9F\x98\x80", 2);
    utf8("\xC3", 1);                                        /* cut short */
    utf8("\xE2\x82", 2);
    utf8("\xF0\x9F\x98", 3);
    utf8("\xF0\xF0\xF0\xF0\xF0\xF0\xF0", 5);
    utf8("\x80\x80\x80\x80\x80\x80\x80\x80\x80", 9);        /* nothing starts here */

    check(thrown(negative_string) == CIL_EX_ARGUMENTOUTOFRANGE, "a string of -1 characters");
    check(thrown(negative_fill) == CIL_EX_ARGUMENTOUTOFRANGE, "a string of -5 equal characters");
    check(thrown(negative_array) == CIL_EX_OVERFLOW, "an array of -1 elements");
    g_array = cil_new_array(&t_bytes, 10);
    check(thrown(element_at_end) == CIL_EX_INDEX && thrown(element_before) == CIL_EX_INDEX, "elements outside an array");
    cil_gc_add_root((void**)&g_array);
    if (getenv("TEST_OUT_OF_MEMORY")) check(thrown(huge_array) == CIL_EX_OUTOFMEMORY, "more memory than there is is an exception");
    g_array = NULL;

    cil_io_set_root("root");
    check(resolves("map/data/a.zax", -1) && resolves("a/../b", -1) && resolves("./b", -1) && resolves("..a/b..", -1), "ordinary paths");
    check(resolves("/dev_hdd0/game/a", -1) && resolves("C:\\game\\..\\a", -1), "absolute paths");
    check(!resolves("map/data/x.zax", 9), "a path with a NUL");
    check(!resolves("../a", -1) && !resolves("a/../../b", -1) && !resolves("a\\..\\..\\b", -1) && !resolves("a/..\\/../b", -1) && !resolves("..", -1),
          "paths that leave the root");
    printf(g_failed ? "runtime test: failed\n" : "runtime test: passed\n");
    return g_failed;
}
