# Binding trial: the C# sim on our own Flecs binding

Tests option C of the gameplay-language comparison: the sim in C#, Flecs 4.1.6 for storage
through **our own narrow binding** (not Flecs.NET), and a C++ kernel for movement. Not part of
`Messy.sln`. Run on 2026-10-26 on the committed `Core/GD.yaml`.

- `native/`: one native library, `messy_native`, holding Flecs 4.1.6 (`distr/flecs.c`), our C
  layer `messy_ecs.h` (31 flat functions, opaque handles, plain types; it hides Flecs' own structs
  such as `ecs_iter_t`, which is returned by value and changes between versions), and
  `kernels.cpp`. Build: `cmake --preset msvc|clang|gcc && cmake --build --preset <same>` (MSVC
  needs a VS developer environment, GCC needs `C:\msys64\ucrt64\bin` on `PATH`).
- `Messy.Ecs/`: the C# binding. `netstandard2.1`, C# 9 (what Unity supports), P/Invoke into the
  native library only. **No delegate or function pointer ever crosses into native code**, so
  Unity's IL2CPP has nothing to pre-generate. Queries are iterated in blocks, with each term as a
  `Span<T>` straight on Flecs memory.
- `Trial/`: the five checks of `Samples/FlecsTrial`, reusing the C# `Authoring` to load the data.
  `Cli/` runs them (`dotnet run --project Samples/BindingTrial/Cli -c Release -- <GD.yaml>`, with
  `-p:NativeBuild=msvc|clang|gcc` to pick the native build), `Godot/` runs them in Godot 4.6.3.

## Results: everything passes

1. **Runtime-defined stats:** 14 stat entities from data, instances own copies, span queries
   decay them correctly.
2. **IsA chain + `Stacking.Apply`:** 455 values equal to `SimWorld`.
3. **Relations:** `OnDeleteTarget`, `ChildOf` and deferred deletes, all handled natively, with no
   callback into C#. The sim learns about such changes through its own event queue.
4. **Save / load / checksum:** our save format, also reloaded in reverse order, continues
   identically, with movement running in the C++ kernel, one call per block. The trap (draws in
   Flecs order) diverges, as expected.
5. **Godot 4.6.3:** checks 1-4 pass, with the same checksum.

**Checksum after 1000 ticks: `FE177CCBAF40B02D`**, the same as the C# and C++ trials, with the
native library built by MSVC 19.44, Clang 21.1.6 and GCC 16.1. These are three different DLLs
(their MD5s differ), checked by copying the DLL every build.

## Findings

- **Speed:** every need stat decayed once per tick for 10,000 units (50,000 values) takes
  31-32 µs/tick in the trial, against 108 µs with Flecs.NET and 25 µs in native C++. A closer
  measurement, with each variant run 7 times interleaved and the best kept:
  - the binding itself (`foreach` + `Field`, ~57 native calls) costs 0.8-0.9 µs/tick, about 3%;
  - with the JIT optimizing from the start (`TieredCompilation=0`), the C# loop on Flecs memory
    runs in 22-24 µs, the same as a C++ kernel called once per block (23.0). C# on managed
    arrays is 19.8;
  - the remaining gap in the trial (28-30 µs) is .NET's tiered compilation warming up, not the
    binding. `AggressiveOptimization` removes it on hot loops; Unity's IL2CPP has no JIT anyway.
  - Flecs.NET's 108 µs comes from calling a lambda per entity; we cross once per block.
  - Layout, measured at **100,000 units** (500,000 values per tick, 15 blocks). "Lean" means an
    8-byte `StatRaw` per unit, with `StatLimits` stored once on the prefab and read once per
    block through `IsA` (`chunk.Shared<T>`):

    | Variant | µs/tick |
    |---|---|
    | fat (32-byte `StatV`), C# loop | 292-299 |
    | fat, C++ kernel | 211-216 |
    | lean, C# scalar loop | 282-284 |
    | **lean, C# with `Vector<long>`** | **79-80** |
    | lean, C++ kernel | 94 |

    The lean layout reads 4 MB per tick instead of 16. C++ gains from it at once (the compiler
    vectorizes), but scalar C# doesn't: the .NET JIT doesn't auto-vectorize, so the loop is
    limited by computation, not memory. Explicit SIMD (`System.Numerics.Vector<long>`, in
    netstandard2.1) makes C# the fastest variant. On 500,000 values, including ones past both
    limits, SIMD and the C++ kernel give exactly the scalar result: integer SIMD is exact, so it
    stays deterministic whatever the vector width (SSE, AVX2, NEON).
  - Caveat for Unity: Mono and IL2CPP don't accelerate `Vector<T>` the way CoreCLR does (Godot),
    so there a C++ kernel is the portable way to get SIMD. `messy_kernel_decay` and
    `messy_kernel_decay_lean` exist only for this comparison.
- **Size:** 219 lines of C and 328 lines of C# cover what the trial needs. A production binding
  will need more (debug JSON, more of the API), but it stays small because it only binds what we
  use.
- **Iteration is a `foreach` over `ref struct`s:** `foreach (var chunk in query)` with a
  `ref struct` enumerator and a `ref struct` `Chunk` holding the spans. It allocates nothing, and
  the compiler calls `Dispose`, which frees the native iterator, even on `break` or an exception.
  The compiler also forbids keeping a chunk or its spans past the loop, and the trial checked it:
  a `List<Chunk>` is CS9244, capturing a chunk in a lambda is CS8175, a `Span` in a class field is
  CS8345. A mutable struct under `using` turned out to work too (Roslyn mutates the `using` local
  in place, although the spec calls it read-only), but that relies on a compiler behaviour, not
  the language.
- **Godot:** the same native-library resolver as the C++ trial (`SetDllImportResolver`, since
  `Assembly.Location` is empty).
