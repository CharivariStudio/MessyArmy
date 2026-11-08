# C++ rules for loum_native

The rules every change under `Loum/Native/src` and `Loum/Native/tests` follows (decisions 33
and 34 in `Docs/Architecture.md`). Two things check them:

- **clang-tidy** (`.clang-tidy`), on every build and in CI, as errors: everything a tool can see.
  The rules it covers are marked *(tidy)*.
- **The `cpp-reviewer` agent** (`.claude/agents/cpp-reviewer.md`): everything that needs judgment,
  such as ownership, lifetime and the ABI's promises. Run it after any change here: in Claude Code,
  "review my native changes with cpp-reviewer".

Flecs, Tracy, Blosc2, zstd and lz4 (`extern/`, pinned submodules) are third-party: they get neither
our warnings, nor clang-tidy, nor these rules, and our code reaches them through their C APIs only
(`flecs.h`, `tracy/TracyC.h`, `blosc2.h`, zstd's `xxhash.h`). Sanitizers do run on them, since they
read hostile files (decision 385); a check that fires inside one is turned off for that file alone,
saying why, in `CMakeLists.txt`.

Each rule has an id, so a review can name the one a line breaks. A rule is only broken on purpose
with a comment at the line saying which and why (`// B3: ...`), plus `NOLINT(check)` when tidy
would refuse it.

## B: the C boundary

- **B1.** `include/` holds C headers only: C11, no C++ type in them, every function `LOUM_API
  LOUM_NODISCARD` returning `loum_status`. Values come back through out-parameters.
- **B2.** Every argument is checked, in every build, before anything reaches Flecs: handles, ids,
  null pointers, lengths, flags and ranges. A bad call returns a status; it is never undefined
  behaviour. Flecs' own asserts are compiled out in Release and don't count.
- **B3.** No pointer into Flecs' or our memory is returned to C#, except a `loum_chunk`'s
  pointers, valid until its loop ends (`iter_end`, or its query or world freed), since the world
  is deferred while any loop runs (decisions 183 and 185); nothing in a chunk may point into the
  iterator itself.
- **B4.** Every `extern "C"` function's body is `return boundary([&]() -> Status { ... });`. No
  exception crosses into C#, and `loum::Status` becomes `loum_status` nowhere else.
- **B5.** No callback goes from native code into C#.
- **B6.** A struct shared with C# has a `static_assert` on its size, and its C# twin is checked
  field by field against the header (NativeSignatureTests). Changing any header bumps
  `LOUM_ABI_VERSION`; C# reads it from the header, generated (decision 58).

## H: the headers' constants

C# never types a C value: before compilation, a build step (`Loum/Tools/HeaderConstants`) reads
the headers and writes the `LoumStatus` enum and every `LOUM_*` constant (decisions 58 and 60).
So the headers keep the form it reads:

- **H1.** A constant is `#define LOUM_NAME <integer>` (or `(-<integer>)`), in decimal, one per
  line, with an optional trailing `/* comment */`, which becomes its C# doc. Statuses are the one
  `enum`, opened by `enum {` alone on its line, one `LOUM_NAME = <integer>,` per line. No computed
  values (`1 << 4`), no octal or hex, no macro with parameters, no second enum, no name twice,
  and no two statuses with one value. Any `LOUM_*` macro with something after its name, or `enum`
  line, in another form is a build error at its line, never skipped. *(build errors LOUM1201 to
  LOUM1204; NativeSignatureTests compares the generated constants with clang's own reading of
  every header)*
- **H2.** A new status also gets a message in `Status.Describe`, the one hand-written part (prose
  for C# users). *(test: NativeSignatureTests names the status)*

## O: ownership and lifetime

- **O1.** Owning pointers are `std::unique_ptr` (or a container). A raw `new`/`delete` is only
  allowed where ownership is handed to C code, such as a Flecs context freed by its callback, each
  marked with a comment and a `NOLINT(cppcoreguidelines-owning-memory)`. *(tidy)*
- **O2.** No function returns a pointer or reference into an object's internal state. State
  owned by a table or a registry is reached through a callable that gets it for the length of the
  call (`FixedTable::with`). Raw pointers exist only as Flecs' C API parameters and at the ABI.
- **O3.** A callable given such a reference doesn't keep it: no capture of it into anything that
  outlives the call.
- **O4.** An object Flecs may point into, such as a running `ecs_iter_t`, never moves while Flecs
  uses it.
- **O5.** Every Flecs resource we start is ended on every path: an iterator is finished or run to
  the end, a `defer_begin` has its `defer_end`, even when a world or a query is freed early.

## A: allocation

- **A1.** Nothing allocates per tick: iteration, `get`, `set`, `has` and the like run on memory
  reserved earlier. Memory is reserved when a world, component or query is created, and sized by
  a parameter when the need varies (`max_loops`). The C# `AllocationTests` check it on every
  test run, through Flecs' allocation count (`loum_ecs_allocations`, decision 49) and ours
  (`loum_native_allocations`: `src/allocations.cpp` counts every `operator new`, decision 51, and
  what Blosc2, zstd and lz4 ask of the C library, decision 385).
- **A2.** Allocation that can fail is checked: `new (std::nothrow)` checked for null, or done
  inside `boundary`, which turns `std::bad_alloc` into `LOUM_OUT_OF_MEMORY`.

## E: errors

- **E1.** Inside the library a status is `loum::Status`, never an integer, and every function
  returning one is `[[nodiscard]]`. *(tidy, partly)*
- **E2.** Functions are `noexcept` unless they can throw `std::bad_alloc`, and those are only
  called inside `boundary`.
- **E3.** A status that is ignored on purpose is cast to `void` with a comment saying why.

## I: indexing and arithmetic

- **I1.** Every runtime index into an array, span or C array is checked against its bound in the
  same function, or comes from a range-for or a loop bounded by the container's size. (Tidy's
  index checks are off: their only fix is `.at()`, which throws in noexcept code.)
- **I2.** Conversions between signed and unsigned, or to a narrower type, are explicit
  `static_cast`s on values already checked to fit. *(compiler: -Wconversion -Wsign-conversion)*
- **I3.** No C cast, no `reinterpret_cast` except to read Flecs' untyped memory, commented.
  *(tidy, compiler: -Wold-style-cast)*

## D: determinism

- **D1.** No `float` or `double` in sim code. *(tidy can't see intent; the reviewer checks)*
- **D2.** Never iterate a hash container (`std::unordered_map`, `std::unordered_set`): use an
  ordered container or a fixed table scanned in order.
- **D3.** No contraction or fast math: `-ffp-contract=off -fno-fast-math` stay on every target.

## S: style

- **S1.** Naming: types `CamelCase`; functions, variables, members, enum values and namespaces
  `lower_case`; private members end in `_`. Short names only for loop counters (`i`, `j`, `k`).
  *(tidy)*
- **S2.** Trailing return types (`auto find() -> Status`), braces around every statement body,
  and includes for exactly what a file uses. *(tidy)*
- **S3.** Modern C++20 over C idioms: `std::span` and `std::string_view` over pointer + length
  inside the library, `constexpr` where possible, `std::array` over C arrays, `enum class` over
  plain enums. *(tidy, mostly)*
- **S4.** A comment says why, not what: the reason for a check, a lifetime, or a decision's
  number. Each file starts with what it's for.
- **S5.** Layout is clang-format's (`.clang-format`): format with `dotnet run --file
  Loum/Tools/Format/Format.cs` (or the IDE, which reads the same file); CI fails on code that
  isn't. *(clang-format)*

- **S6.** `const` by default: every variable, reference, pointee, member function and reference
  parameter that isn't written is `const`, and so is every pointer in the C headers that the
  function only reads (`const void* value`). *(tidy: locals, pointees, member functions, pointer
  parameters; the reviewer: reference parameters and the C headers)*

## T: tests

- **T1.** Every status a native function can return has a test from C# that provokes it.
- **T2.** The tests run against two native builds: the Release library (what ships: no Flecs
  asserts, only our checks guard it) and the debug one (`-p:LoumNativePreset=clang-debug`: Flecs'
  asserts on, so a call our checks wrongly let through aborts). CI runs both, and on Linux a
  third: AddressSanitizer and UBSan on Flecs and ours (`dotnet run --file
  Loum/Tools/Sanitize/Sanitize.cs`, decision 53), where a memory error or undefined behaviour
  aborts the run.
- **T3.** What C# can't reach (the forms of `operator new` our code never calls, internal
  helpers) is tested in `loum_native_tests` (`tests/`, decision 128): a function per behaviour,
  named as a sentence of what holds, calling `check()`. `Loum.Tests` runs it against each of the
  builds of T2, so it needs no step of its own.
