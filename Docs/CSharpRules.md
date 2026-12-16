# C# rules for Loum and Messy

The rules every C# change follows: `Loum` (engine), `Messy.Game` (rules), `Messy.Content`, the
presenter, the tools under `Loum/Tools` (generators, analyzers) and the tests. They gather what
`Docs/Architecture.md` decided ("Determinism", "Enforcing the rules", the binding's decisions), with
an id each, so a review can name the one a line breaks. `Loum/extern/` is out of scope: SoftwareBrewer, the
team's library, compiled as it's written by a project of its own (decision 518); a fix to it is a commit there.

What checks each rule today, marked after it:
- *(compiler)*: the type system or a compiler setting refuses it now.
- *(test)*: a test catches it.
- *(analyzer, planned)*: a `Loum.Analyzers` rule is decided but not written yet. **Until it is,
  the `csharp-reviewer` agent is the check** (`.claude/agents/csharp-reviewer.md`).
- *(review)*: only review can judge it.

A rule is broken only on purpose, with a comment at the line saying which and why (`// D2: ...`).

## D: determinism (the sim: `Loum.Core`, `Loum.Authoring`, `Loum.Ecs`, `Messy.Game`)

- **D1.** No `float` or `double`; integers in sim units. `decimal` only in `Loum.Authoring`, to
  parse the game data exactly. `Loum.Presentation` may use floats, to convert for presenters.
  *(analyzer, planned)*
- **D2.** Never iterate a `Dictionary` or `HashSet` (`foreach`, `.Keys`, `.Values`, LINQ); lookups
  are fine. Iterate in a fixed order. *(analyzer, planned)*
- **D3.** Randomness only from `SimRandom` named streams. No `System.Random`, `DateTime.Now`,
  `Stopwatch`, `Environment.TickCount`, `Guid.NewGuid`. *(analyzer, planned: BannedApiAnalyzers)* Inside a
  query's loop a draw is keyed, `_random.For(unit, tick, Draws.Lay).Chance(10)`, made in the row's loop, its purpose a
  `readonly` field the system declares once, a pair by both units with `.And(other)`, since rows come in another order
  after a load (decisions 409 and 418); a pair is ordered, (A, B) drawing apart from (B, A), so a symmetric event, two
  units becoming friends, orders its pair itself, by `SimId` say; and a `KeyedRandom` is passed only by `ref`, since a
  copy draws the same words.
  *(compiler: LOUM2004, in the loop, in local functions in it, in local functions, methods, getters, setters (by
  `=`, `??=` or a deconstruction too), indexers, constructors, operators and conversions of the same file it runs, a key made outside the row's loop drawn from, passed
  on by `ref`, aliased or ref-reassigned there, a key made once a chunk and looped over in a function of the same file
  or a lambda given it, a purpose that isn't a `readonly` field, and
  anywhere a stream's draw, or a same-file method drawing one or looping over a key it's given, taken as a delegate,
  or a stream drawn in a lambda;
  LOUM2005 for copies: a parameter not by `ref`, a `ref readonly` local, a variable set from another through a
  condition, a switch, a `with`, a cast or a `ref` return, a return by value. Left to
  review and to the continuation test, as LOUM2004 can't see them: a method in another file or another type, a
  partial's other half among them; rows copied out of the loop, into a `List` say, and drawn over in a loop of their
  own; a key made in an outer loop inside the row's, a pass over every row say, and drawn from per row in it; a key
  stored in a field of a `ref struct` and drawn from there; a constructor's field initialisers, or a primary
  constructor's; a user `Deconstruct`, and a conversion a compound assignment applies on its way; and, as reflection
  is, `MemoryMarshal.GetReference` or `Unsafe.AsRef` writing through a read-only span or a `ref readonly`. A purpose
  chosen at run time is refused by design. A query iterated by hand, `GetEnumerator` and `MoveNext`,
  is refused by LOUM2002, and a `KeyedRandom` not made by `For`, `default` or `new`, throws on its first draw.)*
  Beside reflection, `MemoryMarshal` and `Unsafe`, a misuse made on purpose that the compiler can't stop: a `World` a
  system's factory took and handed to a watcher, `World w = null; sim.Add(s => { w = s.World; return new Sys(s); });
  sim.Watch(_ => new MyWatcher(w));`, or a query built from it, so a watcher writes what no save or replay explains
  (decision 417). *(run time (#90): while a watcher is made or watches, a query of the whole world neither builds
  nor loops, a builder kept from a system's setup included, an `InvalidOperationException` its watcher throws, the
  tick left whole; a query from its `WatchSetup.View` is the watcher's, and a query of the whole world isn't freed then either. Not caught, left to review: such a `World`
  or query used outside a watcher's time, by an object of the game's own that keeps it; and a system's `SimRandom`,
  `EventReader<T>` or `EventPublisher<T>` handed to a watcher, whose draws move the system's stream, whose reads take
  the system's events and move the place a save holds, and whose events reach next tick's readers.)*
- **D4.** No threads in the sim: no `Parallel`, `Task.Run`, `Thread`. The exceptions are Loum's
  worker pool (`Loum/Core/Workers.cs`, decisions 182 and 183), which splits Loum's passes by rows,
  its path workers (`Loum/Core/PathSearches.cs`, decision 415), which search a map's routes across
  ticks and never read the world, each answer taken on the tick it's due whatever thread found it,
  and which in a dev build also check an edited map against one built anew from a copy of its costs
  (`Loum/Core/PathSearchesCheck.cs`, decision 430), nothing a tick waits for or reads,
  and the language server's reader thread (`Loum/Authoring/LanguageServer.cs`, decision 234), a
  tool beside the sim that only waits on the editor's input, and the Explorer's front
  (`Loum/Ecs/ExplorerFront.cs`, decision 362), another, whose threads only read requests and
  wait: the world is read on the sim's thread alone. And a save's write (`SaveData.WriteAsync`,
  decision 383), which runs off the sim's thread on what its capture already copied, never the world.
  *(analyzer, planned)*
- **D5.** Every sort breaks every tie: `SortBySimId()`, never LINQ `OrderBy` in the sim.
  *(analyzer, planned)*
- **D6.** Never order, compare or save by a Flecs id: `Entity` isn't comparable, its raw `Id` is
  `internal`; `SimId` is the stable id. *(compiler)*
- **D7.** No text parsing, formatting or culture-dependent string work in the sim (`*.Parse`,
  `string.Format`, `string.Compare`, `CurrentCulture`). *(analyzer, planned)*

## A: architecture

- **A1.** Namespaces point one way (decision 113): `Loum.Presentation` → `Loum.Core` →
  `Loum.Authoring` → `Loum.Values` and `Loum.Ecs`, never back. `Messy.Game` uses `Loum.Core`,
  `Loum.Authoring`, `Loum.Ecs` and `Loum.Values`, never `Loum.Interop`. `Loum.*` never references
  `Messy.*`. *(analyzer, planned)*
- **A2.** No Godot or Unity reference outside the presenter. *(compiler: project references)*
- **A3.** In code that ships, native memory is read by address in `Loum/Interop/ChunkMemory.cs`
  only: no `unsafe`, pointer, `fixed`, `&x` or memory-reinterpreting API anywhere else
  (`Unsafe.SizeOf` and `MemoryMarshal.AsBytes` allowed), so imports take spans and `out`s
  (decision 56); and `[LibraryImport]` only in `Loum.Interop`. Tests and tools are outside the
  rule: the native-hardening tests call the raw ABI through `RawNative`. *(test:
  UnsafeSurfaceTests; analyzer, planned, for the imports' place)*
- **A4.** `internal` by default; `public` only for what another assembly calls, and then as small
  as the need. A door for generated code is `[EditorBrowsable(Never)]` (decision 43), and only generated
  code uses one: `QueryRegistration`, which would let a watcher build a query that writes by hand (decision 417),
  among them. Only test projects reference `Loum.TestSupport`, whose doors reach Loum's internals (decision 382).
  *(compiler: LOUM2006, a door used by code written by hand in the sim's and the presenter's profiles and in every
  project outside `Loum/`, a game's tools and tests among them, `Messy/Cli`'s census included (#90), where it's the
  one Loum analyzer on; review in Loum's own tools and tests, where a view's builder still refuses a term that writes
  when run)*
- **A5.** Gameplay never reaches the native side or a kernel directly: it asks `Loum.Core`
  services. *(compiler: `internal`)*
- **A6.** A system's name is its responsibility, then `System` (decision 516): `MapSystem`, `MovementSystem`,
  `ConstructionSystem`, `DecaySystem`. It's never the section or the entity it touches alone, which reads as data and
  clashes with the bake's handles (`Buildings`, the handles' class in `Messy.Content`). Its name points to the trait
  whose behaviour it runs, so the trait leads to the system and the system to the trait: `constructible` is
  `ConstructionSystem`'s. Its summary names every trait whose components it reads or writes (`placed`'s `Position`,
  `mobile`'s `Mobile` and `Walk`), and the commands it handles. Renaming a system reseeds its stream (decision 62).
  *(review)*

## S: state and components

- **S1.** All sim state lives in Flecs components: no mutable `static`, no C# `event` or
  delegate-typed field; a system holds only `readonly` fields of queries, ids and event readers
  (decision 162: a reader's place is the sim's, saved with it). What can change between two ticks on
  an `ISystem`, a field that isn't `readonly` or an array or collection anyone can write to, is
  refused unless marked `[NotSimState("why")]`: a buffer, or a table fixed at setup (decisions 386
  and 394). What the sim itself holds is `SimState`, on its own entity.
  *(compiler: LOUM2003 on a system's fields, off in tests and tools; analyzer, planned, for the rest;
  review for what a service's own class keeps)*
- **S1b.** A value pointing into a game's data is a `Ref<T>`, a gauge's or a zone's or an effect's place a
  `GaugeRef`, `ZoneRef` or `EffectRef`, so a save names it and a data edit can't make it point at
  another: a plain `int` is always a number (decisions 394 and 398). *(review: nothing can detect it)*
- **S2.** Every component is an `unmanaged` struct with exactly one of `[Fixed]`, `[State]`,
  `[SharedFixed]`, `[SharedState]`, `[Tag]` (decision 42), `[Derived]` for a value a system computes
  from the rest, written as a `[State]` is but never saved, a load computing it again (decision
  382; the engine's only, an error elsewhere since a game's would load as zero, until a game needs
  one), or `[Sparse]` for data few entities hold that changes often, kept apart from the tables and
  never queried (decision 259), registered by the generator. What a save holds, the `[State]`,
  `[SharedState]` and `[Sparse]`, and every event kind, has a field list the generator writes, so a
  pointer, a fixed buffer or a `[StructLayout]` in one doesn't compile (decision 387). *(compiler: the
  generator's LOUM1001-1008; a sparse one in a query, LOUM1112; test: `[Derived]` columns come back
  equal, `RebuildTests`)*
- **S3.** `[Fixed]` and `[SharedFixed]` are never written after the data built them; a
  `[SharedState]` changes only through `World.SetShared`; never write a shared value from a query.
  *(test: SetShared refuses; query generator, planned)*
- **S4.** No strings at runtime: ids, channels and stats are integer handles, named through
  `Messy.Content`'s generated constants. *(analyzer, planned)*
- **S5.** Structural changes inside a query loop follow decision 29 (they apply when the loop
  ends); no spawn or creation inside one. *(test: native refuses)*

## B: the binding and native calls

- **B1.** Every native call's status is checked (`Status.Check`, or compared and handled); none is
  ignored except with a comment saying why. *(review)*
- **B2.** A chunk or a row (decision 510), its spans, its references and any pointer from native
  memory live only inside their loop: `ref struct`s, never stored, never kept in a variable
  declared before the loop nor returned, never handed to a method that keeps them. *(compiler:
  fields, closures, refs to shared values; analyzer LOUM2001: inside a chunk's or a row's loop,
  nothing that points into memory is stored outside it or returned, and outside memory-holding
  variables are read-only; LOUM2002: queries iterated by foreach only; runtime: a chunk refuses to
  be read after its loop, a row loop its next chunk; review: a method that keeps a span it
  was given)* The one exception is `Loum/Ecs/ChunkSet.cs` (decisions 183 and 185): it keeps a
  pass's native chunks while their loops stay open, so workers read parts of them, and forgets
  them when it ends the loops. A query's loop by row keeps its chunk's first references for the
  chunk's rows: generated code, the loop itself, ending with it.
- **B3.** Every import and C# twin of a native struct matches its header: NativeSignatureTests
  reads the headers through the pinned clang and checks each function's parameters and each
  struct's offsets. The constants aren't typed in C# at all: the `LoumStatus` enum and every
  `LOUM_*` constant, `AbiVersion` included, are written from the headers before compilation
  (decisions 58 and 60, CppRules H). A buffer and its length cross as one span, behind a wrapper.
  *(test)*
- **B4.** No delegate or function pointer is passed to native code. *(analyzer, planned)*
- **B5.** A type owning a native resource is `IDisposable`, frees it once, and tolerates being
  disposed after its world (see `World`, `Query`). Nothing is freed while memory it owns may still
  be in use: `World` and `Query` refuse `Dispose` during their loops (decision 55). *(review,
  test)*

## G: generators (`Loum/Tools/Loum.Generators`)

- **G1.** Incremental pipelines carry plain, equatable values: never an `ISymbol`, `Location`,
  `SyntaxNode` or `Compilation` in a step's output (the cache would keep the whole compilation).
  *(review)*
- **G2.** Generated output is deterministic: sorted by a stable key, never by discovery order.
  *(test: snapshots)*
- **G3.** Every rule a generator enforces is a diagnostic with an id (`LOUM1xxx`), a message
  saying what to do, an entry in `AnalyzerReleases.Unshipped.md`, and a snapshot test.
  *(review, test)*
- **G4.** Generators and analyzers target `netstandard2.0` and reference no runtime assembly of
  ours. *(compiler)*
- **G5.** A snapshot is accepted only after reading its `.received` file. *(review)*

## X: style

- **X1.** Code reads like the code around it: file-scoped namespaces, `_camelCase` private
  fields and PascalCase constants (local ones too) and `static readonly` fields, no unused `using`,
  `readonly` where a field never changes, internal classes `sealed`, braces around a body that
  spans lines (decision 134); `var` wherever C# takes it, with a name that says what it holds;
  `sealed` public classes unless designed for inheritance, expression bodies for one-liners.
  .NET's recommended analyzers hold too (decision 133), and a string comparison names its
  `StringComparison` (CA1307). Layout is CSharpier's, 120 columns (decision 122): never laid out
  by hand. *(compiler: `.editorconfig` and the analyzers, as build errors;
  review for names, public `sealed` and expression bodies)*
- **X2.** Nullable is on and warnings are errors: no `!` without a comment saying why it can't be
  null. *(compiler for the unchecked use, CS8629 included; analyzer, planned, for the comment
  beside a `!`, decision 90)*
- **X3.** Comments say why, not what; a decision is cited by its number (on the presenter's surface, in
  `<remarks>`: X8). Public and internal types and members have a `<summary>`. *(compiler: CS1591, for the public
  ones of Loum, Messy.Game and the kit; review for the rest)*
- **X4.** Misuse throws `InvalidOperationException` (or `ArgumentException`) with a message saying
  what to do instead; a refused native call throws `LoumNativeException`. *(review)*
- **X5.** No allocation per tick in system code: no closures over loop state or temporary
  collections in per-tick paths, and a query only where it allocates nothing (ZLinq over a
  chunk's spans, without `ToArray`); spans and pooled buffers instead. A checked native call on a
  per-tick path takes its message as constants (`Status.Check(status, "Getting", typeof(T))`),
  never an interpolated string, which would be built on every call. *(review; the binding's hot paths by
  `AllocationTests`, decision 49)*
- **X6.** LINQ is ZLinq, written out: `items.AsValueEnumerable().Where(...)`, a joined string by
  `.JoinToString(", ")`, an API that needs an `IEnumerable<T>` given `.ToArray()` (decisions 137
  and 138). The Roslyn components and `HeaderConstants.cs` keep `System.Linq`.
  *(compiler: BannedApiAnalyzers bans `System.Linq.Enumerable` and `ImmutableArrayExtensions`,
  Roslyn's `ImmutableArray` having LINQ of its own; BannedSymbols.txt)*

- **X7.** A system times its own parts with `using (Profile.Zone()) { ... }` (decision 371), where
  Tracy shows a system worth splitting: around a loop or a phase, never once per entity (a zone is
  two native calls). It takes its name from its call site, so it's never wrapped in a helper of
  ours, whose one line every zone would then share. Outside `-c Profile` it does nothing.
  *(review)*

- **X8.** On the presenter's surface, a doc comment is written for the developer who integrates the sim (decision
  514). The surface is what `BannedSymbols.Godot.txt` leaves open to a presenter (`Loum.Presentation` and its
  namespaces, `Loum.Values`' types a presenter carries, the kit, `Messy.Content`'s handles, `Messy.Game`'s commands,
  their refusals and the values they carry); DocFX's filter, `Docs/Presenter/filterConfig.yml` (#337), lists it
  (Messy's presenter services, internal, are the Manual's alone). There:
  - the `<summary>` says what the member is and when to use it, in words for someone who doesn't know the sim's
    inside, and reads alone: no issue or decision number;
  - a member that exists in dev builds only says so first, its summary starting "Dev builds only:", since the
    reference reads the Debug build;
  - a type or a member that exists in the editor's builds only (`#if TOOLS`) says so first the same way, its summary
    starting "Editor only:", a member of a type that is itself editor only leaving it to its type;
  - a member that returns a value has a `<returns>` only when its summary doesn't already say what it returns;
  - an override of Godot's says what this node does there, never `<inheritdoc/>`, which comes out empty: no
    GodotSharp XML sits beside the assemblies;
  - a constructor C# would write itself is written out, empty, to carry its summary: the reference lists it all the
    same;
  - the why and the history go to `<remarks>`, the numbers with them. The site shows `<remarks>` folded under a
    closed "Remarks" and muted (`Docs/Presenter/template/`), so they can hold the maintainers' detail without
    crowding the page;
  - an `<example>`, a compiled snippet, wherever the use isn't plain from the signature.

  Elsewhere, comments stay as X3 has them. *(compiler: CS1591 on the kit, `MessyArmy/addons/loum_godot/`, as on Loum; review
  for the rest)*

## T: tests

- **T1.** A behaviour has a test named as a sentence of what holds
  (`A_freed_query_is_refused`); one behaviour per test. *(review)*
- **T2.** Native behaviour is tested against both native builds (CppRules T2); every status a
  call can return is provoked (CppRules T1). *(test)*
- **T3.** Generators: behaviour tests on the real output (in `Loum.Tests`) and snapshot tests
  (decision 41). *(review)*
- **T4.** A test asserts something that can fail: no assertion that holds whatever the code does.
  *(review)*
