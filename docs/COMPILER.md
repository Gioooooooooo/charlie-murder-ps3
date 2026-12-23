# cil2c: CIL to C compiler, runtime and corlib

cil2c turns a .NET program (the game's CIL assembly, or a test program) plus our own C#
libraries into one portable C file. The C file is compiled with MSVC on the PC (fast test
loop) and with `ppu-gcc` (PSL1GHT) for the PS3 PPU, and linked with the C runtime in
`runtime/`. There is no JIT, no Microsoft runtime and no emulator.

```mermaid
flowchart LR
  P["program.dll / game.exe<br/>(CIL)"] --> C2C["cil2c<br/>compiler/Cil2C"]
  L["Cil2C.Corlib.dll<br/>bcl/corlib (C#)"] --> C2C
  X["XNA layer (C#)<br/>xna/Xna"] --> C2C
  C2C --> GEN["program.c<br/>(one C99 file)"]
  GEN --> CL["cl.exe (PC)"]
  GEN --> GCC["ppu-gcc (PS3)"]
  RT["runtime/*.c<br/>GC, exceptions, strings, I/O"] --> CL
  RT --> GCC
```

| Directory | What |
| --- | --- |
| `compiler/Cil2C/` | the compiler (C#, .NET 9, `System.Reflection.Metadata` only) |
| `runtime/` | the C runtime: `cil_runtime.h/.c` (types, exceptions, strings, formatting, arrays), `cil_gc.c` (collector), `cil_io.c` (files), `platform/` (the only OS-specific code) |
| `bcl/corlib/` | `Cil2C.Corlib`, our replacement for mscorlib/System/System.Core, in C# |
| `tests/cil2c/` | 19 test programs and the differential runner `run_tests.py` |
| `ps3/cil2c-smoke/` | builds one test program for the PS3 and runs it in RPCS3 |

## Using it

```powershell
# compiler and corlib
dotnet build compiler\Cil2C\Cil2C.csproj -c Release -o <out>\cil2c-bin
dotnet build bcl\corlib\Cil2C.Corlib.csproj -c Release -o <out>\corlib-bin
# program -> C -> exe (MSVC)
dotnet <out>\cil2c-bin\cil2c.dll -o prog.c prog.dll <out>\corlib-bin\Cil2C.Corlib.dll
cl /O2 /std:c11 /I runtime prog.c runtime\*.c runtime\platform\*.c
# the whole test suite (.NET vs cil2c+MSVC, both csc -optimize+ and -optimize-)
python tests\cil2c\run_tests.py
# link report against the game
dotnet <out>\cil2c-bin\cil2c.dll --link-report --md report.md <path>\game.exe <out>\corlib-bin\Cil2C.Corlib.dll
# one test program on the PS3 (RPCS3), output diffed against .NET
.\ps3\cil2c-smoke\run.ps1 -Test 02_int_arith
```

`cil2c -o out.c <program> <libraries...>`: the first assembly must have an entry point.
`--include file.h` (repeatable) adds `#include "file.h"` to the generated C, for prototypes of
C functions bound with `[RuntimeImport]` outside `runtime/`. `--split N` writes `<out>.h`,
`<out>_data.c` (static fields, string literals, type descriptors, thunks, glue, `main`) and N
files `<out>_NN.c` with the method bodies instead of one file; every symbol then has external
linkage, and the C compiler can build the files in parallel (the game uses 24). `--warm-up N` is
for browsers, which compile a function at its first call: up to 55 ms for the game's longest, a
jolt in the middle of play. Every method with more than N characters of C is then called once
before the program starts, and returns at once (the web build uses 2000). Environment variables of a
generated program: `CIL2C_GC_THRESHOLD=<bytes>` (collection threshold, default 4 MB),
`CIL2C_GC_STATS=1` (print collector statistics at exit).

## Design decisions

* **Type references bind by name.** A TypeRef is resolved by namespace + name (nested types
  by their path) against every input assembly, ignoring the assembly it names. The game
  references `mscorlib 2.0.5.0`, the tests reference `System.Runtime`/`System.Console`; both
  bind to `Cil2C.Corlib`. Members bind by name and signature, comparing signatures with type
  identity (so overloads resolve exactly). A name defined in two inputs is an error at use.
* **Whole program, reachability driven.** Starting from the entry point, cil2c compiles a
  method when something calls it, takes its address, or needs it for a vtable or interface
  map of a type that is instantiated (`newobj`, `box`, `newarr`). Unused corlib code is not
  emitted. Type descriptors exist only for types that need one.
* **All generics are monomorphized**, for value types and reference types alike. Every
  instantiation is known in a closed program, the generated code needs no runtime generic
  dictionaries, and `constrained.` calls and `EqualityComparer<T>.Default` resolve statically.
  Cost: code size (the 11_collections test is 1.6 MB of C). Sharing reference-type
  instantiations (`List<A>` and `List<B>` as one body) is a later size optimization.
  Generic virtual methods are not supported (the game has none).
* **Devirtualization:** `callvirt` of a method that is not virtual, `final`, or declared on a
  sealed type is a direct call (plus the null check `callvirt` implies).
* **One C translation unit** per program: every method is `static`, so the C compiler can
  inline across the whole program.
* **The evaluation stack becomes typed C locals**, one per (depth, kind): `s0i` (int32),
  `s1l` (int64), `s0n` (native int), `s0f`/`s0d` (float/double), `s2o` (object or pointer),
  `s0v3` (a struct type). ECMA-335 III.1.7.5 guarantees the same stack shape at every
  instruction on every path, so merges need no copies.

### Name mangling (`compiler/Cil2C/Mangle.cs`)

Identifiers keep `[A-Za-z0-9]`; any other UTF-16 unit `c` becomes `_` + 2 hex digits
(`c < 0x100`) or `_u` + 4 hex digits. Structure markers are `_` + a non-hex capital:
`__` namespace separator, `_N` nested type, `_G`/`_J`/`_Z` generic arguments
open/separator/close, `_Y` SZ array of, `_W<rank>` multi-dimensional array of, `_P` pointer,
`_R` byref, `_T<n>`/`_V<n>` type/method generic parameter, `_M` method name, `_S` signature,
`_H` static field, `_K` assembly qualifier (only for names defined twice). Prefixes:

| C name | What |
| --- | --- |
| `m_<type>_M<name>_S<ret>_J<param>...` | compiled method |
| `ub_...` | unboxing thunk of a value-type instance method (vtable/itable/delegate entry) |
| `ct_<type>` | C struct of a class (`base` member first) or of a value type |
| `bx_<type>` | boxed value type `{ cil_object hdr; ct_T v; }` |
| `td_<type>` | type descriptor (`cil_type`) |
| `vt_`, `it_`, `itfs_`, `refs_` | vtable, interface method table, interface map, GC reference offsets |
| `sf_<type>_H<field>` | static field; `cc_<type>`/`ccr_<type>` static-constructor flag/runner |
| `f_<field>` | instance field member |
| `str_<n>` | string literal (a static, permanent `System.String` object) |

## Object model

* Every object starts with `const cil_type* type`. In front of it (negative offset) is the
  collector's header `cil_gchdr { next; size << 2 | flags }`.
* A class is a C struct whose first member is its base class struct (`base`), down to
  `cil_object`, so up-casts are free and fields have fixed offsets on every target.
* Value types are plain C structs (primitive types and enums are C scalars). Boxed: `bx_T`.
* `System.String`: `{ header; int32 length; uint16 chars[] }`, UTF-16, always NUL-terminated.
  Literals are static objects in the data segment marked permanent.
* SZ arrays: `{ header; int32 length; int32 reserved; elements }`, elements 8-byte aligned.
  Multi-dimensional arrays (`T[,]`): `length` is the total count, and the elements are
  preceded by the dimension lengths (`CIL_MD_DIMS`), padded to 8 bytes.
* `cil_type` (generated, const): name, base, element/underlying type, flags, size, box
  offset, GC reference offsets, interface map, vtable, enum names/values, rank.
* Virtual calls index the vtable (`CIL_VSLOT`). Interface calls look the interface up in
  the object's interface map (a short linear list) and index its method table.
* Arrays implement `IList<T>`, `ICollection<T>`, `IEnumerable<T>`, `IReadOnlyList<T>`,
  `IReadOnlyCollection<T>`, `IEnumerable` through `System.SZArrayHelper<T>` in the corlib
  (static methods named `<Interface>_<Method>`, e.g. `IListT_get_Item`), only when the program
  uses one of those interfaces with that element type.

## CIL to C, by opcode family (`MethodCompiler*.cs`)

| CIL | C |
| --- | --- |
| `ldarg/starg/ldloc/stloc`, `ldarga/ldloca` | C parameters `aN` and locals `lN`; address-of gives a managed pointer (`void*`) |
| `ldc.*`, `ldnull`, `ldstr` | literals (NaN/Inf and `INT_MIN` spelled exactly); `ldstr` is the address of a static string object |
| `add sub mul` | done in the unsigned type of the operand width and converted back: wrap-around without C undefined behaviour |
| `div rem` (and `.un`) | `cil_div_i4` etc.: `DivideByZeroException`, `OverflowException` for `MinValue / -1` and `MinValue % -1` (like .NET on x64) |
| `add.ovf` `sub.ovf` `mul.ovf` (and `.un`) | checked helpers, `OverflowException` |
| `and or xor not neg shl shr shr.un` | C operators; shift counts masked to the operand width (31/63) |
| `conv.*` | int-int: C casts; float to int: `cil_f2i4/u4/i8/u8` with .NET 9 saturation (NaN gives 0); `conv.ovf.*`: range-checked; `conv.r.un` via the unsigned type |
| `ceq cgt clt` (`.un`) and conditional branches | C comparisons; `.un` is unsigned for integers and unordered (true on NaN) for floats |
| `br*`, `switch`, `leave` | `goto` / C `switch`; `leave` runs the `finally` blocks it crosses (see below) |
| `call`, `callvirt`, `newobj` | direct call, vtable call, interface-map call; `newobj` allocates (`cil_gc_alloc`) and calls the constructor; value-type `newobj` builds in a temp |
| `constrained.` | resolved at compile time: value type with its own implementation: direct call on the address; otherwise box then call; reference type: dereference |
| `ldfld stfld ldflda`, `ldsfld stsfld ldsflda` | struct member access (null-checked for objects); static fields are C globals behind the static-constructor check |
| `ldobj stobj cpobj initobj sizeof` | struct copy / `memset` / `sizeof` |
| `box unbox unbox.any` | allocate `bx_T`; type-checked unbox (an enum and its underlying type unbox to each other); `Nullable<T>` boxes to null or a boxed `T` and unboxes from both; `box T; brtrue` (C# `x != null` on a type parameter) allocates nothing |
| `castclass isinst` | `cil_castclass` / `cil_isinst` (class chain, interface map, array covariance); the `InvalidCastException` message names both types like .NET |
| `newarr ldlen ldelem* stelem* ldelema` | bounds-checked element access; `stelem.ref` checks array covariance (`ArrayTypeMismatchException`) |
| `T[,]::.ctor/Get/Set/Address` | `cil_new_mdarray`, `cil_md_elem_addr` (bounds-checked per dimension) |
| `ldftn ldvirtftn` | address of the method (through the unboxing thunk for value types); `ldvirtftn` reads the vtable / interface map |
| `throw rethrow endfinally` | runtime `cil_throw`; see exceptions |
| `ldtoken <field>` + `RuntimeHelpers.InitializeArray` | the field's RVA data is decoded at compile time from little-endian into a typed C array, so array initializers are correct on the big-endian PS3 |
| `ldind.* stind.*`, `cpblk initblk` | typed pointer access, `memmove`/`memset` |
| `volatile. unaligned. tail. readonly. nop` | ignored (single-threaded runtime: `volatile.` needs nothing yet) |

Not supported (compile-time error naming the method and IL offset): exception filters
(`when`), `calli`, `localloc`, `jmp`, `arglist`, `mkrefany`/`refanyval`, `ldtoken` of methods,
generic virtual methods, explicit-layout structs, non-zero array lower bounds. The game uses
none of them. `ldtoken` of a type (`typeof(T)`) pushes a `System.RuntimeTypeHandle` whose
`value` is the address of T's type descriptor; `Type.GetTypeFromHandle` reads its name.

### Delegates

A delegate object is `System.Delegate`'s fields `{ _target, _methodPtr, _invocationList,
_invocationCount }`. `newobj D::.ctor(object, native int)` stores target and C function
pointer. cil2c writes `D::Invoke` itself: a multicast delegate calls every element of its
list in order and returns the last result; otherwise it calls the function pointer with the
target as first argument when the target is non-null (instance methods, closed static
methods) or without it (static methods). `Delegate.Combine/Remove` are C# in the corlib (so
`+=`/`-=` and events with the C# `Interlocked.CompareExchange` accessor loop work).
`BeginInvoke`/`EndInvoke` throw `NotSupportedException`.

### Intrinsics (C bodies cil2c writes instead of the IL)

`EqualityComparer<T>.Create` picks `GenericEqualityComparer<T>` when `T : IEquatable<T>`
(no boxing in `Dictionary`), else `ObjectEqualityComparer<T>`; `Activator.CreateInstance<T>()`
(C# `new T()`) is `default(T)` or `newobj T()`; `newobj String(...)` calls the static
`String.Ctor(...)` overload with the same parameters; `RuntimeHelpers.InitializeArray` as above.

## Exceptions

Lowered with `setjmp`/`longjmp`, one frame per protected region on the C stack:

```c
cil_push_frame(&fr0); if (setjmp(fr0.jb) != 0) goto EH0;   /* at the try's first instruction */
...                                                         /* try body */
cil_pop_frame(&fr0); fincont0 = 1; goto finally0; LV0: ;     /* leave: pop, run finally, continue */
EH0: ex0 = fr0.exc;                                         /* landing pad: dispatch by type */
     if (cil_isinst(ex0, &td_MyException)) { s0o = ex0; goto catch_handler; }
     cil_throw(ex0);                                        /* no match: to the next frame */
```

* `cil_throw` pops the innermost frame and `longjmp`s to it. A frame belongs to exactly one
  try region, so an exception thrown inside a catch or finally handler goes to the enclosing
  region's frame (the region's own frame was already consumed).
* `leave` pops every crossed region (innermost first) and runs each crossed `finally` by
  setting the region's continuation number and jumping to the handler; `endfinally` switches
  on that number (0 = the handler was entered by an exception: rethrow it). `fault` handlers
  always rethrow.
* `catch (T)` tests are in IL order; `rethrow` re-throws the caught object.
* Methods with protected regions declare their locals and parameters `volatile` (values
  changed after `setjmp` must survive `longjmp`); the evaluation stack is empty at region
  boundaries, so stack temps need not be.
* The runtime raises managed exceptions for null dereference (explicit `cil_nullchk`),
  index out of range, invalid cast, divide by zero, overflow, array type mismatch; they are
  constructed by generated glue with the corlib's constructors, so `Message` texts match .NET.
* An exception escaping a static constructor becomes `TypeInitializationException`.
* Unhandled: `Unhandled exception. <ToString()>` on stderr, exit code `0xE0434352` like .NET.
  There are no stack traces (`Exception.StackTrace` does not exist yet).

## Static constructors

Types without `beforefieldinit` (an explicit `static Foo()`) get precise semantics: the check
`if (!cc_T) ccr_T();` precedes every static method call and `newobj` from outside the type
and every static field access. `beforefieldinit` types are initialized on first static field
access. `ccr_T` sets the flag before running the constructor (recursion and cycles see the
type as initialized, like .NET on one thread).

## Garbage collector (`runtime/cil_gc.c`)

* Non-moving mark and sweep. Each object is one `malloc` block on a linked list.
* Roots: static fields (tables emitted by cil2c, value-type statics with their reference
  offsets), slots registered with `cil_gc_add_root`, and the C stack, scanned
  **conservatively** from the stack base recorded in `main` to the current stack pointer,
  after `setjmp` + `__builtin_unwind_init` spill callee-saved registers. Interior pointers
  (managed pointers into arrays/fields, `Span` pointers) keep their object alive.
* Heap objects are traced **precisely**: `cil_type.refs` lists the offsets of reference
  fields (including inside embedded structs); arrays of references and of structs with
  references are walked element by element. The offsets are emitted as sums of single-level
  `offsetof` terms: MSVC (C mode) evaluates `offsetof(T, a.b)` with a nested designator to 0
  in a static initializer, which broke the maps of derived classes and embedded structs. A
  misaligned reference aborts with the name of the type being traced.
* A collection runs when the bytes allocated since the last one exceed max(threshold, live
  bytes). The tests run with a 256 KB threshold so that every test collects often.
* In the web build no program can read the stack. `cil_gc_collect` only makes a note there, and the host
  calls `cil_gc_safepoint` between frames, when only the static fields and slots are roots.
* Single-threaded today. Plan for threads: all PPU threads stop at safepoints (polls on
  loop back-edges and in allocation; lv2 has no signals), each thread registers its stack
  range, `cil_gc_alloc` takes a lock. Not implemented: finalizers, weak references, moving
  or generations.

## Binding C# to C: `[RuntimeImport]` (stable interface for bcl/ and xna/)

This is how corlib and the XNA layer call native code. It does not change without updating
this section.

```csharp
using Cil2C.Runtime;   // RuntimeImportAttribute is defined in Cil2C.Corlib (bcl/corlib/Core.cs)

static class Native
{
    [RuntimeImport("cil_file_read")]
    internal static extern int Read(int handle, byte[] buffer, int offset, int count);
}
```

* Put `[Cil2C.Runtime.RuntimeImport("c_symbol")]` on an `extern` method (static or
  instance, including property accessors and constructors). The method has no IL body.
  Assemblies other than the corlib declare the attribute by referencing `Cil2C.Corlib`
  (cil2c matches the attribute by its full name `Cil2C.Runtime.RuntimeImportAttribute`).
* cil2c emits a direct call `c_symbol(args...)`. The symbol is used verbatim: no mangling,
  no prefix. It can be any C function or macro visible to the generated file: runtime
  functions (declared in `runtime/cil_runtime.h`), C library functions (`Math.Sin` is
  `[RuntimeImport("sin")]`), `static inline` functions in a header, or functions of another
  C library whose header is added with `cil2c --include`.
* Arguments are passed by value in IL order. An instance method gets `this` first: a
  pointer to the object for classes, a pointer to the value for structs.
* C types of parameters and results:

| C# type | C type |
| --- | --- |
| `bool` | `uint8_t` (0 or 1) |
| `char` | `uint16_t` (UTF-16 code unit) |
| `sbyte byte short ushort int uint long ulong` | `int8_t uint8_t int16_t uint16_t int32_t uint32_t int64_t uint64_t` |
| `float double` | `float double` |
| `IntPtr UIntPtr`, `void*` | `intptr_t uintptr_t`, `void*` |
| enum | its underlying integer type |
| `string` | `cil_string*` (`length`, `chars[]` UTF-16, NUL-terminated) |
| any array | `cil_array*` (elements at `CIL_ARRAY_DATA(a)`, `length`) |
| `object`, interfaces, `System.Array` | `cil_object*` (resp. `cil_array*`) |
| other classes | pointer to the class struct; declare it as `void*` or `cil_object*` in C |
| `ref T` / `out T` / `T*` | `T*` (C type of `T`) |
| a struct | the struct by value (`ct_<mangled>`); prefer `ref` (a pointer) in imports |

* Allocation in C: `cil_gc_alloc(&td, size)`, strings with `cil_new_string`,
  `cil_string_from_utf8`, arrays with `cil_new_array`. Any allocation may collect. Object
  pointers held in C locals and parameters are safe (the stack is scanned); pointers stored in
  C globals or `malloc`ed memory are not roots unless registered with `cil_gc_add_root`.
* To raise a managed exception from C: `cil_throw_kind(CIL_EX_...)` or
  `cil_throw(exception_object)`. These `longjmp`: do not hold C resources across them.
* Calling managed code from C: through a delegate's `_methodPtr`/`_target` (see Delegates),
  or by giving the C side a managed method's address with `ldftn` (a C# function pointer).
  There is no reverse-P/Invoke attribute yet.

## Portability rules (PC little-endian x64, PS3 big-endian PPU64)

* Generated code and runtime are C99 (MSVC builds them as C11): designated initializers,
  flexible array members, compound literals; no compiler extensions except behind
  `platform/cil_platform.h` (`CIL_THREAD_LOCAL`, `CIL_NORETURN`, `CIL_INLINE`,
  `CIL_UNREACHABLE`, `CIL_SPILL_REGISTERS`).
* Endian neutral: memory is only read through its own type. Constant data from the
  little-endian assembly (array initializers, metadata constants, IL operands) is decoded by
  cil2c and emitted as C literals. Float bit patterns go through same-size unions.
  `BinaryReader`/`BinaryWriter` compose little-endian bytes with shifts.
* Pointer-size neutral: native int is `intptr_t`; `cil_div_i` etc. pick the 32/64-bit helper.
* Compile flags: MSVC `/O2 /std:c11`; `ppu-gcc -O2 -std=gnu99 -mcpu=cell -fno-strict-aliasing`
  (objects are accessed through their struct and through `cil_object`/`cil_array` views).
* `ps3\build.ps1 -Action runtime-check` compiles every `runtime\**\*.c` with
  `ppu-gcc -O2 -std=c99 -mcpu=cell`: 4 files, 0 failed, no warnings (2026-12-13). The test
  runner builds the runtime with MSVC `/W4 /WX`.

## The corlib (`bcl/corlib`)

Written for the game's measured needs ([API-SURFACE.md](API-SURFACE.md)) and the tests:
`Object`, `ValueType`, `Enum` (ToString incl. `[Flags]`, `HasFlag`), primitives (ToString,
`ToString(format)` for G/D/X/F/N/P and simple custom `0.00`/`#,##0` patterns, Parse/TryParse,
CompareTo, Equals, `IComparable`/`IEquatable`/`IFormattable`), `String` (ordinal
comparison, ASCII case mapping, search, Split/Join/Replace/Trim/Pad, `string.Format`,
span-based `Concat` that Roslyn emits for `string + char`), `StringBuilder`,
`DefaultInterpolatedStringHandler` (`$"..."`), `Nullable<T>`, delegates (`Action`, `Func`,
`Predicate`, `Comparison`, `Converter`, `EventHandler`), `Math`/`MathF`, `Random` (same
sequence as .NET for a given seed), exceptions with .NET's messages, `List<T>`,
`Dictionary<K,V>` (with `Keys`/`Values` and struct enumerators, .NET enumeration order),
`Queue<T>`, `Stack<T>`, `HashSet<T>`, comparers, `Array.Copy/Clear/IndexOf/Resize/Reverse/Sort`,
`Collection<T>`, `ReadOnlyCollection<T>`, `Enumerable.Contains`, `TimeSpan`, `DateTime`
(UtcNow/Ticks), `CultureInfo` (invariant), `Interlocked`, `Monitor` (no-ops), `Thread`
(`Start` runs the body to completion on the calling thread; `Sleep`), file-based
`ResourceManager` (`.resources` versions 1 and 2), minimal reflection (`Type`, `Assembly`,
`MethodInfo.Invoke` of static members registered with `Cil2C.Runtime.ReflectionTable`),
`Stream`/`MemoryStream`/`FileStream`/`File`/`Path`/`BinaryReader`/`BinaryWriter`/UTF-8
`Encoding`, `Environment`, `GC`, and the attributes the game's metadata carries.

## Tests (`tests/cil2c`)

`run_tests.py` compiles each program with the SDK's `csc` against the net9.0 reference pack,
twice (`-optimize+` and `-optimize-`, which give different IL), runs it on .NET 9 (invariant
culture) for the expected output and exit code, compiles it with cil2c and MSVC, runs the
native program with `CIL2C_GC_THRESHOLD=262144` and compares stdout and exit code.
C# language version 12: C# 13 turns `params` calls into `params ReadOnlySpan<T>` overloads
backed by `[InlineArray]` structs, which cil2c does not lay out yet (the game is C# 3).

Result on 2026-12-13: **38/38 passed** (19 programs x 2 configurations).

| Test | Covers |
| --- | --- |
| 01_hello | Console paths, primitive ToString, UTF-16 strings, exit code from `Main` |
| 02_int_arith | int32/int64/unsigned arithmetic, shifts, div/rem edge cases, checked arithmetic and conversions |
| 03_float | float/double arithmetic, float-to-int saturation, checked conversions, shortest round-trip formatting, Math |
| 04_control_flow | branches, `switch` tables, string `switch` (hash-based in release), goto, recursion, local functions, patterns |
| 05_classes | inheritance, virtual/new slots, abstract, base calls, properties, casts, `InvalidCastException` |
| 06_structs | value semantics, ref/out/in, ref returns, nested structs, struct arrays, structs with references (GC) |
| 07_boxing_enums | boxing/unboxing, enum ToString incl. `[Flags]`, `Nullable<T>` (lifted ops, boxing to null), `is` patterns |
| 08_arrays | all element types, RVA initializers, jagged, bounds/covariance exceptions, Array helpers, `int[,]` |
| 09_strings | string API, `string + char` span lowering, `string.Format`, interpolation, number formats, StringBuilder |
| 10_generics | generic classes/structs/methods, constraints, `constrained.` on value/reference types, per-instantiation statics, `new T()` |
| 11_collections | List/Dictionary/Queue/Stack/HashSet as the game uses them, struct enumerators, version checks, struct keys |
| 12_delegates | static/instance/closure/virtual/struct delegates, multicast, events, curried lambdas |
| 13_exceptions | nested try/catch/finally, finally on return/break/continue, rethrow, throw from finally/catch, runtime exceptions, `using` |
| 14_gc_stress | ~400 MB allocated through a 256 KB threshold while a tree, a ring of arrays, structs with references and a list stay live |
| 15_static_init | precise vs `beforefieldinit` static constructors, init order, generic statics, `TypeInitializationException`, volatile statics |
| 16_iterators | `yield return` state machines, `finally` in iterators with early `break` (Dispose), LINQ-style chains |
| 17_interfaces | explicit implementations, re-implementation, interfaces on structs, `IComparable<T>` sorting |
| 18_algorithms | game-like entity simulation (virtual Update, lists, dictionaries, floats), seeded Random, sieve, binary trees |
| 19_io_misc | BinaryWriter/BinaryReader over files and MemoryStream, Path, TimeSpan, ObjectModel collections |

## PS3

`ps3\cil2c-smoke\run.ps1 -Test <name>` compiles a test program with cil2c, builds it with
`ppu-gcc` + PSL1GHT into `ps3\build\cil2c-smoke\cil2c-smoke.elf`, boots it in RPCS3 and compares
the TTY output with .NET's output. On the PPU the runtime prints an end marker
(`cil2c: exit code N`) after the program's output. Results: see the table below.

PS3_RESULTS_PLACEHOLDER

## Link report against the game

`cil2c --link-report game.exe Cil2C.Xna.dll Cil2C.Corlib.dll` (2026-12-13), with the XNA layer of
`xna/Xna`: every reference binds, and every non-generic method body compiles on its own.

| Referenced assembly | TypeRefs bound | MemberRef rows bound | IL sites bound |
| --- | ---: | ---: | ---: |
| `mscorlib` | 79 / 79 | 429 / 429 | 8,078 / 8,078 |
| `System` | 4 / 4 | 7 / 7 | 9 / 9 |
| `System.Core` | 1 / 1 | 1 / 1 | 1 / 1 |
| `int[,]` accessors | | 3 / 3 | 34 / 34 |
| `Microsoft.Xna.Framework*` (8 assemblies) | 94 / 94 | 307 / 307 | 16,315 / 16,315 |
| **total** | **178 / 178** | **747 / 747** | **24,437 / 24,437** |

The whole program (game + corlib + XNA layer) compiles to 8,985 methods and 1,590 type
descriptors; it builds with MSVC and `ppu-gcc` and runs ([BOOT.md](BOOT.md)).
## Known gaps and next steps

1. **Threads**: real threads behind `Thread`, real `Monitor`, atomic `Interlocked`, GC
   safepoints and per-thread stack registration, thread-local exception frames (already
   `__thread`).
2. `[InlineArray]` + `Unsafe`/`MemoryMarshal` intrinsics (C# 13 `params` spans), `Span<T>`
   indexers.
3. Code size: share reference-type generic instantiations; interface dispatch is a linear
   search of the interface map (fine for the 1 to 6 interfaces a type has; cache later).
4. GC: the conservative stack scan sorts all object addresses per collection
   (O(n log n)); a page map would make it O(stack). One `malloc` per object costs ~16 bytes
   of header plus malloc overhead; a size-class allocator is the next step for the PS3's 213 MB.
5. `ValueType.Equals`/`GetHashCode` without overrides compare the raw bytes (as .NET does for
   tightly packed structs without references); structs with padding, floats or references
   need field-wise generated code.
6. No stack traces, no finalizers, no weak references, culture is invariant only,
   `Exception.StackTrace` missing.
