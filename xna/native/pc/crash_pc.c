/*
 * crash_pc.c - PC debugging aid: on a fatal exception (access violation, stack overflow, ...)
 * print the exception code, the faulting address and a symbolised stack trace (DbgHelp + the
 * program's PDB) to stderr. With CM_TRACE_THROWS=1 in the environment, also print where every
 * managed exception is thrown (the game catches and ignores many). Not part of the PS3 build.
 */
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <dbghelp.h>
#include <stdio.h>
#include <stdlib.h>
#include "cil_runtime.h"

#pragma comment(lib, "dbghelp.lib")

static void print_frame(HANDLE proc, DWORD64 addr, int i)
{
    char buf[sizeof(SYMBOL_INFO) + 256];
    SYMBOL_INFO* sym = (SYMBOL_INFO*)buf;
    DWORD64 disp = 0;
    IMAGEHLP_LINE64 line;
    DWORD ldisp = 0;
    memset(buf, 0, sizeof(buf));
    sym->SizeOfStruct = sizeof(SYMBOL_INFO);
    sym->MaxNameLen = 255;
    memset(&line, 0, sizeof(line));
    line.SizeOfStruct = sizeof(line);
    if (SymFromAddr(proc, addr, &disp, sym)) {
        if (SymGetLineFromAddr64(proc, addr, &ldisp, &line))
            fprintf(stderr, "  #%02d %s+0x%llx (%s:%lu)\n", i, sym->Name, (unsigned long long)disp, line.FileName, line.LineNumber);
        else
            fprintf(stderr, "  #%02d %s+0x%llx\n", i, sym->Name, (unsigned long long)disp);
    } else {
        fprintf(stderr, "  #%02d 0x%llx\n", i, (unsigned long long)addr);
    }
}

static LONG WINAPI crash_filter(EXCEPTION_POINTERS* ep)
{
    HANDLE proc = GetCurrentProcess(), thread = GetCurrentThread();
    CONTEXT ctx = *ep->ContextRecord;
    STACKFRAME64 sf;
    int i;
    fflush(stdout);
    fprintf(stderr, "\nFATAL: exception 0x%08lx at 0x%p", ep->ExceptionRecord->ExceptionCode, ep->ExceptionRecord->ExceptionAddress);
    if (ep->ExceptionRecord->ExceptionCode == EXCEPTION_ACCESS_VIOLATION && ep->ExceptionRecord->NumberParameters >= 2)
        fprintf(stderr, " (%s address 0x%llx)", ep->ExceptionRecord->ExceptionInformation[0] ? "writing" : "reading",
                (unsigned long long)ep->ExceptionRecord->ExceptionInformation[1]);
    fprintf(stderr, "\n");
    SymSetOptions(SYMOPT_LOAD_LINES | SYMOPT_UNDNAME | SYMOPT_DEFERRED_LOADS);
    SymInitialize(proc, NULL, TRUE);
    memset(&sf, 0, sizeof(sf));
    sf.AddrPC.Offset = ctx.Rip; sf.AddrPC.Mode = AddrModeFlat;
    sf.AddrFrame.Offset = ctx.Rbp; sf.AddrFrame.Mode = AddrModeFlat;
    sf.AddrStack.Offset = ctx.Rsp; sf.AddrStack.Mode = AddrModeFlat;
    for (i = 0; i < 40; i++) {
        if (!StackWalk64(IMAGE_FILE_MACHINE_AMD64, proc, thread, &sf, &ctx, NULL, SymFunctionTableAccess64, SymGetModuleBase64, NULL))
            break;
        if (!sf.AddrPC.Offset) break;
        print_frame(proc, sf.AddrPC.Offset, i);
    }
    fflush(stderr);
    return EXCEPTION_EXECUTE_HANDLER;
}

static void trace_throw(cil_object* ex)
{
    static int ready, count;
    void* frames[14];
    int i, n;
    if (count++ > 200) return;
    if (!ready) {
        ready = 1;
        SymSetOptions(SYMOPT_LOAD_LINES | SYMOPT_UNDNAME | SYMOPT_DEFERRED_LOADS);
        SymInitialize(GetCurrentProcess(), NULL, TRUE);
    }
    n = CaptureStackBackTrace(2, 14, frames, NULL);
    fprintf(stderr, "throw: %s\n", ex->type->name);
    for (i = 0; i < n; i++) print_frame(GetCurrentProcess(), (DWORD64)frames[i] - 1, i);
    fflush(stderr);
}

void xna_pc_install_crash_handler(void)
{
    ULONG guarantee = 64 * 1024;   /* room to report a stack overflow */
    SetThreadStackGuarantee(&guarantee);
    SetUnhandledExceptionFilter(crash_filter);
    if (getenv("CM_TRACE_THROWS")) cil_on_throw = trace_throw;
}
