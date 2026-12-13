# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

Messy is an early-stage, engine-agnostic game simulation core in C# (factions, families, units with
needs, traits). The core is meant to be consumed by a Unity or Godot presentation layer later, so it
must not depend on any engine.

## Transition: the old code is in `Legacy/`

The repo is moving to the layout in "Repo layout" of `Docs/Architecture.md`. The new projects
exist (`Messy.slnx`: `dotnet build Messy.slnx`, `dotnet test Messy.slnx`; `dotnet build` also
builds the native library, fetching the pinned toolchain of `Loum/Native/Toolchain.props` on first
use; coverage, C# and native: `dotnet run --file Loum/Tools/Coverage/Coverage.cs`, which CI runs
on Linux with 95 % floors for each on master pushes, not on PRs, decision 126 and 473's note). `Loum/Authoring/` holds
the loader (one reader over the generated field lists of `[SectionData]` and `[TraitData]` structs,
decisions 88 to 103, and of the `[BlockData]` blocks nested in them, decision 501; a word is now a trait declared in
C#, decision 321); Messy's traits are ported into `Messy/Game/` one at a time as the Flecs
sim implements them; the sections it doesn't read yet are listed as new, unchecked (the legacy
checker retired with d1-1, decision 290). The game
data is already in its new place, **`Messy/Data/`**, split by aspect (decision 70: `conventions.yaml`,
the header of conventions; `game.yaml`, `map.yaml`, `traits.yaml`, `units.yaml`, `buildings.yaml`,
`resources.yaml`, `requests.yaml`; `Generated/footprints.yaml`), and `Messy/Data/GD.backlog.md`; read
`Core/GD.yaml` below as that folder. Until the new code replaces it, the old code lives under `Legacy/`
with its relative paths unchanged: every other `Core/`, `Authoring/`, `Runner/` and `Tests/` path
below is under `Legacy/`. This file gets rewritten for the new layout once the code has moved.

## How work is tracked

On Forgejo (`ncadmin/Messy`, decision 375): a milestone per slice, an issue per step with its plan
in the body, `decision` issues for design questions, and the `status/*` labels (`plan`, `ready`,
`in progress`, `review`, `blocked`). Write with `tea`, `--login forgejo --repo ncadmin/Messy`
(`tea api` for what it lacks). No work starts before its plan is approved (`status/ready`). A worker
takes one ready issue, in its own worktree and a branch from master, runs every check and reviewer
(after a change to the presenter's surface or `Docs/Presenter/`, build the docs: `dotnet docfx
Docs/Presenter/docfx.json --warningsAsErrors` from the repo root, after a Debug build),
pushes its branch and opens a PR with `Closes #N`, as early as it wants CI, which runs on PRs and on
master, never on a branch alone (a PR or push that changes only `Docs/**` or Markdown gets no run, except the
Markdown a build reads, listed beside `paths:` in `.forgejo/workflows/ci.yml`; master requires no status, so such a
PR is merged on its review alone, decision 473; on master pushes alone, `native-debug` builds the presenter's docs
from its Debug build and keeps the site as the artifact `presenter-docs`, decision 514); it never merges, and
nothing reaches master without the user's go. A PR waits for its own CI run only when that run checks what the
worker's local checks can't (a test or build step whose result hangs on the runner: its paths, a fresh machine, what
another job left); otherwise it's merged on its local checks and review, master's run, Windows included, checking it
after (decision 473, amended 2026-12-13), so the worker says in its PR which case it is. A design choice it meets is
a `decision` issue, not the worker's to make: it stops and reports it, as it does when a pinned download fails, never
fetching from another source. A
decision reaches master as soon as it's answered, so a branch never adds
one, only "Built in" notes under its own, and parallel branches don't meet in `Docs/Architecture.md`.

## Build and run

- From a fresh clone: `./setup.sh` (Linux, macOS) or `./setup.ps1` (Windows). It fetches the
  submodules (`Legacy/Core/SoftwareBrewer` is required to build Legacy), installs the pinned .NET
  SDK into `.dotnet/` (found by any `dotnet` through `global.json`'s `sdk.paths`), checks the Linux
  system libraries and runs the first build. Rerunning it is cheap.
- C# (outside `Legacy/` and `Samples/`): follow `Docs/CSharpRules.md`. The build enforces its
  style through `.editorconfig` and .NET's recommended analyzers, as errors (decisions 121, 133
  and 134); a rule turned off says why beside it. LINQ is ZLinq written out,
  `.AsValueEnumerable()` before the first operator (decision 138): `System.Linq`'s operators are
  banned (`BannedSymbols.txt`), except in the Roslyn components. Layout is CSharpier's (decision 122, a pinned
  local tool): `dotnet csharpier format .` before committing, or its Rider plugin on save; CI
  checks it. Most of our own analyzers are still to write, so
  after any C# change run the `csharp-reviewer` agent and fix what it reports before calling the
  change done.
- Generators (`Loum/Tools/Loum.Generators`): their snapshot tests are in
  `Loum/Tools/Loum.Generators.Tests`. When generated code changes on purpose, the test writes a
  `.received` file next to its `.verified` one in `Snapshots/`: read it, and if it's right, rename
  it to `.verified` (that's the approval). Never accept one unread. The presenter's public API is a snapshot too
  (#341, `Messy/Tests/Presenter/PresenterApiTests.cs`, Debug only, its types those of `Docs/Presenter/filterConfig.yml`
  but `Messy.Content`'s, after a build of `Messy.csproj`): a change to it writes `Messy/Tests/Snapshots/`'s
  `.received`, approved the same way.
- The presenter's DI (decision 477): a node receives a client service by `[Inject]` (`addons/loum_godot/README.md`,
  "Giving a node a service"), bound in `Messy/Presenter/Composition.cs`; a service only some scenes have, from a node of
  its scene, `[ProvideToScene(typeof(T))]` on the provider and `[InjectFromScene]` on a partial property (decision 486,
  "A scene's services"); Loum.Godot.Generators
  (`Loum/Tools/Loum.Godot.Generators`, its snapshot tests beside the other generators') writes the node's
  constructor. Pure.DI is our fork until upstream ships `Builders<T, TAttribute>`: `Packages/Pure.DI.2.5.8-messy.1.nupkg`,
  mapped by `nuget.config` (only `Pure.DI` comes from `Packages/`). To rebuild it, in a clone of
  `DevTeam/Pure.DI` on the `builders-attribute-filter` branch: `dotnet run --project ./build -- "-p:version=2.5.8-messy.N"
  "-p:tests=false" pack` (its full tests: `-- check`), then the package from `.packages/` into `Packages/`, its version
  in `Directory.Packages.props` and its commit in `THIRD_PARTY_NOTICES.md`. Once upstream releases it: the official
  version from nuget.org, `Packages/` and its `nuget.config` mapping removed.
- The presenter's audio and scenes (decisions 479 and 480): sounds through `ISoundPlayer`/`IMusicPlayer`
  (`Messy/Presenter/Audio/`, FMOD's `FmodPlayerService` bound in `Composition.cs`, `GodotPlayerService` beside it),
  their keys generated by **Project > Tools > Loum > Write sounds** (or the Loum dock) into `Messy/Presenter/Audio/Generated/Sounds.g.cs` from
  `banks/Desktop/Master.strings.bank` (rerun by the editor when a bank is reimported, unless unticked in the dock; headless,
  `./godot --headless --path . res://addons/loum_godot/Editor/EditorTools.tscn -- sounds`), never edited by hand. FMOD
  Studio 2.03.x builds the banks (the engine is 2.03.13), from the project at `github.com/Algost/FMODMessyArmy`; FMOD's
  native libraries and the banks are in Git LFS (`git lfs install` once). Each machine that builds banks from Godot sets
  its paths in `override.cfg` (not committed): `[Fmod]` `Banks/Import/fmod_studio_path` and `fmod_project_path`.
  An export holds the banks' imported copies, not their sources: the player loads them by their `.import` remap.
  Export with the committed preset, `./godot --headless --path . --export-release Linux Build/Messy.x86_64`
  (`Build/` ignored; Godot's export templates 4.7.2 .NET installed once, from its Export dialog).
  Scenes through `ISceneService` (`Preload`, `Load`, `Unload`, `Switch`, `TryGet`), a set keyed in
  `Messy/Presenter/MessyScenes.cs`, each in its layer (`World` or `Overlay`); a loading screen is the caller's scene,
  bound to a switch's progress. The game starts at `Bootstrap.tscn`, which loads `Loading.tscn` (the transition, a bar
  over everything, kept for the whole game: `LoadingScreen.Open` and `Close`), preloads the main menu and the sounds
  behind it, loads the console and `MainMenu.tscn` as overlays, closes the loading screen and frees itself; Play opens
  it, switches to the game, `Main.tscn` in the world, the menu unloaded (#227), and closes it.
- The presenter's looks (decision 504; #296): what each entry shows is a resource per entry,
  `Messy/Presenter/Looks/<section>/<key>.tres`, a `[GlobalClass]` class per section (and per entry adding slots),
  `BuildingLook`, and the service `MessyLooks`, all written by **Project > Tools > Loum > Write looks** (the Loum dock's
  button; headless, `./godot --headless --path . res://addons/loum_godot/Editor/EditorTools.tscn -- looks`; by hand,
  `dotnet run --project Messy/Cli -- looks Messy/Data` from the repo root), Loum's `LookCommand`, and rerun by the
  editor after a build when the data changed (unless unticked in the dock): commit them with the data; a test fails
  when they aren't what the data writes. Never edited by hand, but for the artist's asset slots, set in Godot's
  inspector, which the command keeps; the data's values show read-only there with an Edit in YAML button. A node takes
  the kit's `ILooks` by `[Inject]` (bound in `Composition.cs`) and reads `looks.Of(Buildings.Warehouse)`, a
  `BuildingLook` (its `Prefab` a `PackedScene`), `Preload` for a loading screen. How: `addons/loum_godot/README.md`,
  "Reading the looks" and "Write looks' own"; the designers': `Docs/DesignerGuide.md`, section 4. Units' colours
  still come from `ContentLooks`. The inspector checked in the real editor, headless, local only:
  `./godot --headless -e --path . -- --inspect-looks` (exits 0, or 1 saying which slot isn't shown as it should be).
- The in-game console (#224; its core, #225): `Loum/Presentation/Console/`, engine-agnostic (`CommandConsole`). A
  partial class's `[ConsoleCommand("camera.goto")]` methods are its commands, written into it by
  Loum.Presentation.Generators (`Loum/Tools/Loum.Presentation.Generators`, its snapshot tests beside the other
  generators', errors LOUM1501 to 1512): no reflection, the help from the doc comments, a mistake a build error.
  Whoever holds the class adds it, `console.Add(this)`, and removes it when it's gone, so a command lives as long as
  its owner. A parameter of the game's own type needs a parser marked `[ConsoleParser(typeof(T))]`, added at run
  time (`console.Context.Parsers.Add(...)`); a command returns `void`, `string`, `ConsoleResult`, or a `ValueTask`
  (or `Task`) of one for an answer that comes later; `DevOnly = true` compiles it out of Release (`LOUM_NAMES`).
  The sim's commands come without code (#226): Loum.Generators writes each assembly's command catalogue from its
  handlers, `Messy.Game.LoumCommands.Catalogue` (errors LOUM1601 to 1605), each command by its type's name in
  snake_case (`move_unit`, or `[ConsoleName]`), its fields in order, its rejections' reasons by the enum its record
  names, `[Refusals(typeof(MoveRefusal))]`; `[DevOnly]` and `[ConsoleHidden]` on the record. `SimCommands` puts them
  in the console, sent through the `SimSession`: a line stays pending until its tick has run, then says `ran` or
  `rejected: <reason>` (Messy's `Unreachable` too, a move no route answers being refused on its tick), a rejection
  a game gives after the tick a line of its own; the kit's `SimHost` answers them
  after every step, as it must: they're read from that step's `Snapshot.Rejections` (decision 515, #350), any number
  of readers each pairing a rejection with its order by the sequence `Send` returned, its reason typed
  (`r.Is(out MoveRefusal why)`, `Snapshot.Rejected(order, out PlaceRefusal why)`). In the game (#227): the kit's `Console/ConsoleView.tscn`, loaded once by the Bootstrap, opened by the
  key under Esc (the `loum_console` action), Godot's warnings and errors mirrored in a dev build; `IConsole` bound in
  the kit's global setup; `SimHost`'s own `pause` and `step`; Messy's `can_place` (#280: `yes` or `no: <refusal>`,
  answered on the client from the session's map, `BuildingPlacement`, through `SimHost.GameCommands`); Messy's
  `PositionParser` (tiles typed, `40,30.5`). How to add a command: `addons/loum_godot/README.md`, "Adding a console command". The smoke run opens it, runs `pause`,
  `step`, a `set_terrain` and a `can_place`, and checks two rejections said by their reasons.
- The presenter's docs (decision 514; #337): a site under `Docs/Presenter/`, built by DocFX (a pinned local tool,
  `dotnet-tools.json`), its Scripting API read from the Debug assemblies of `.godot/mono/temp/bin/Debug/` (the Godot
  assembly's editor tools are compiled in Debug only, `TOOLS`), never from the projects. Read it: `dotnet build
  Messy.csproj`, then, from the repo root, `dotnet docfx Docs/Presenter/docfx.json --serve` (http://localhost:8080;
  the site in `artifacts/docs/`, the metadata in `artifacts/docs-api/`, which a renamed or removed type leaves a stale
  page in until it's deleted). From the repo root because DocFX resolves an `<example>`'s `<code source>` against the
  working folder (`codeSourceBasePath`), not `docfx.json`'s; a missing region shows empty, with no warning
  (`DocExamplesTests` catches it). `--warningsAsErrors` is what CI runs (#342: `native-debug`, master pushes only,
  the site kept as the artifact `presenter-docs`). What the reference shows is
  `Docs/Presenter/filterConfig.yml`'s allow list, the presenter's surface beside `BannedSymbols.Presenter.txt`.
- The presenter docs' examples (decision 514, #339) are compiled, never run: each a `#region` in
  `Docs/Presenter/Snippets/`, pulled by a doc comment's `<example>` (`<code source="Docs/Presenter/Snippets/Session.cs"
  region="StartAndStep"/>`, the path from the repo's root) or a Manual page. `Snippets.csproj` (in `Messy.slnx`, under
  the presenter profile's bans) builds those on `Loum.Presentation`, Messy.Game and Messy.Content; those needing Godot,
  the kit or the presenter's services (an `[Inject]` node, `ISoundPlayer`, `MessyScenes`) are in `Kit/`, compiled in
  `Messy.csproj` but for Godot's export builds. `DocExamplesTests` fails when an `<example>` names a file or region
  that isn't there (DocFX renders a missing region empty, silently).
- Third-party notices (#57): `THIRD_PARTY_NOTICES.md` holds each shipped dependency's copyright lines and licence
  text, copied from its own files. Every Release build of `Messy.csproj` and `Messy/Cli` checks it
  (`Loum/Tools/Notices`): a package, native submodule or .NET runtime that ships with no `Checked:` line at its
  version fails the build (LOUM1301 to LOUM1305); add or update its entry from the dependency's own licence file.
- Performance (decision 49 in `Docs/Architecture.md`): per-tick work gets a case in
  `Loum/Tests/Ecs/AllocationTests.cs` (zero managed bytes, zero native allocations). Benchmarks,
  1k to 1M units, by hand: `dotnet run -c Release --project Loum/Tools/Loum.Benchmarks -- --filter '*'`
  (`'*Tick*'` for some, `'*Routes*'` for the Mosaic against JPSW on a 512 by 512 map; add `--job short` for a
  quick run; BenchmarkDotNet starts each case with the `dotnet` on `PATH`, so where the system's has no .NET 11
  runtime, put the repo's first: `export PATH="$PWD/.dotnet:$PATH"`). What an edit of the map costs (decision 432), a table's rows, each in its own process: `dotnet run -c
  Release --project Loum/Tools/Loum.Benchmarks -- edits mosaic 512` (then `2048`, the same generator's map, and
  `-- edits jpsw 512`): a wall of 20 tiles sealing a corridor and one tile shut in the middle of a piece, each and
  its undoing, with the storage tiles rebuilt, what their tables took and what's rebuilt whole took. Cache misses, Linux:
  `perf stat -e cache-misses,cache-references,instructions,cycles` before that command. Where
  native memory goes (Flecs, our C++, the .NET runtime), Linux: `heaptrack` (a distribution
  package: `sudo pacman -S heaptrack`, `sudo apt install heaptrack heaptrack-gui`) on a benchmark
  run kept in one process (heaptrack doesn't follow child processes, and `dotnet test` runs the
  tests in one): `heaptrack dotnet artifacts/bin/Loum.Benchmarks/release/Loum.Benchmarks.dll
  --filter '*Spawn*' --inProcess --job dry`, after a Release build (the `dotnet` it runs must have the .NET 11
  runtime: `.dotnet/dotnet` where the system's hasn't). Its "leaks" in libcoreclr,
  libclrjit or ICU are the .NET runtime's, freed by the OS at exit: only `loum_native.so` is ours.
- Profiling (decisions 369 to 373): `-c Profile` is optimised like Release, keeps names and builds
  Tracy in. Open its viewer first, `dotnet run --file Loum/Tools/Tracy/Tracy.cs` (built from the
  `Loum/Native/extern/tracy` submodule the first time), then run, e.g. `dotnet run -c Profile
  --project Messy/Cli -- run Messy/Data --explorer` (paced, so there's time to look). Every tick,
  system and worker's share is a zone, Flecs' own steps inside them, every native allocation in
  Tracy's memory view; game code times its parts with `using (Profile.Zone()) { ... }`
  (CSharpRules X7). Tracy collects only while its viewer is connected, on localhost only. Headless (decision 493):
  `dotnet run --file Loum/Tools/Tracy/Tracy.cs -- --capture artifacts/tracy/run.tracy` builds Tracy's `capture` and
  `csvexport` instead, waits for the Profile run, records it to that file and writes its zones' statistics to
  `run.csv` beside it (the `.tracy` file opens in the viewer); `-- --capture run.tracy --port 8197` with the run given
  `TRACY_PORT=8197` records that run alone, where another Profile process (tests, CI's runner) holds 8086.
- Native C++ (`Loum/Native`): follow `Loum/Native/CppRules.md`. The Mosaic library (decision 478,
  `ncadmin/mosaic` on the homelab's Forgejo) is a submodule, `Loum/Native/extern/mosaic`, pinned at a tag (`v2.0.3`),
  which `setup.sh` fetches: third-party to Loum as Flecs is, built by its own CMake into a static library (C++23, the
  pinned clang 21.1.6, its own warnings), outside our clang-tidy, format and coverage floor, its own gate holding it
  (`ci/run-all.sh` in its repo; never change it here: a fix is a commit there, then a new pin). It is the Mosaic,
  wrapped in `loum_mosaic.h` (`src/kernels/mosaic.cpp`); the Mosaic's own tests are the library's (#230). Builds in one checkout share
  `artifacts/native/<preset>`: the native step locks it, so a second build waits (`another build is building
  the native library in this folder`), and a truncated Ninja deps log is deleted and rebuilt once (#182). What C# can't reach is tested in
  `Loum/Native/tests` (`loum_native_tests`, decision 128), which `dotnet test` runs. `dotnet build` runs clang-tidy on
  it (a finding fails the build); format with `dotnet run --file Loum/Tools/Format/Format.cs`
  (CI checks it with `-- --check`). After any change to its C++ (sources, headers, CMake files),
  run the `cpp-reviewer` agent and fix what it reports before calling the change done, and on Linux
  the tests under AddressSanitizer and UBSan: `dotnet run --file Loum/Tools/Sanitize/Sanitize.cs`
  (CI runs it on master pushes, not on PRs). A change to its MSBuild files alone (`Native.targets`,
  `Native.props`) is C#'s side: the `csharp-reviewer` reviews it.
- Build: `dotnet build Legacy/Messy.sln` (net11.0, nullable enabled).
- Check the game data: `dotnet run --project Messy/Cli -- check Messy/Data` (the new loader: every
  error and warning with its place, then what has no code yet, grouped, with every place it's used, then the artist's
  to-do, each look's asset slots set neither in the data nor in its `.tres`, which Messy's program gives it from
  `LookCommand.ToDo` when the data has no error and the looks are written: never an error, the exit code and counts
  unchanged, the language server and the bake without it, decision 505; then each named trait's storage, `table`, or
  `bits` with what makes it so, a zone, a `while`, an effect or the game's `[assembly: TraitStorage<T>(Storage.Bits)]`,
  decision 511).
  Run it after any edit of the data. A section's entries are written under `types:`, beside its
  `look_schema:` and its own `traits:` block (decision 285). Run the sim headless: `dotnet run --project Messy/Cli -- run Messy/Data [--factions
  goblin,orc] [--ticks 1200] [--every 200] [--seed 1] [--events] [--unit 1] [--template factions.skeleton] [--threads 4] [--path-workers 3] [--search jpsw] [--save-at 600 a.sav] [--load a.sav] [--checksums out.txt] [--move 1 40,30.5 [--at 20]] [--edit 36,0,1,64 rock [--at 22]] [--place warehouse 30,30 [--at 20]] [--build 30,30 2,3 [--at 21]] [--explorer [27750] [--stats-clock sim]] [--dev] [--watch] [--map <file>] [--orders 300 [--orders-out o.csv]]` (decisions 157, 163, 178, 182, 374, 383, 384, 396, 422, 432, 433, 487 to 490 and 491:
  the start spawned, each stat's average (a need's among them), each gauge's units per zone and each watched
  template's average with its zone (decision 243) every few ticks; `--events`, each zone change,
  units' and templates'; `--unit`, that unit's traits at the end, its zones' among them; `--template factions.skeleton`,
  that template's, its averages' zones among them;
  `--threads`, how many threads Loum's passes split over, 1 for none; `--path-workers`, how many threads besides
  search paths between the ticks (decision 415), 1 unless said, 0 for searches on the sim's thread when their
  answers are due: the result is the same whatever either is;
  `--search`, which search answers the walk's routes (decision 433): `mosaic` unless said, the Mosaic (decisions 426
  to 434: the map cut into pieces of one cost, searched over their portals; the Mosaic library, decision 478), or `jpsw`, JPSW on the tile grid, kept
  frozen to compare the two, which refuses a unit with a body (decision 474), so its runs on Messy's data take the
  copy `dotnet run --project Messy/Cli -- points Messy/Data artifacts/data-points` writes, its units points (#213: the
  `bodies:` section and every `body` key dropped, the copy refused unless it's the data but for them); a save holds a
  hash of the Mosaic's tables (decision 428), which `save info` prints,
  so one made under a search is refused under the other, and loads with `--dev` and a warning;
  `--save-at`, a save after that many of the run's ticks written to that file, the run going on;
  `--load`, the save's sim run on for `--ticks` more, its seed, units and tick its own, so `--seed` and `--factions`
  with it are refused, and a file that wouldn't load is refused with its reason (decisions 383, 388 and 407); its
  table's widths and averages come from the units the save holds, so they're the saving run's only while no unit is
  born or dies;
  `--move`, that unit sent to that point, in tiles, by a command sent before tick `--at` (the first by default), and
  each walker's position after each row, each arrival and each rejected order (decisions 374, 415, 420 and 425: a unit
  takes the cheapest route round what its kind of movement can't cross, a terrain's `cost` in the data setting the route
  and the pace, the cheapest there is under `--search jpsw`, the cheapest through the pieces' portals under the Mosaic,
  or, when the unit stands within 64 tiles each way of its goal, the cheapest in that square round the goal if that's
  less (decision 447);
  under the Mosaic a tile a tree or a boulder masks is crossed at its open sub-tiles, five a side, no step touching a
  trunk's shape, and an order onto a blocked sub-tile is moved like one onto rock, one onto a point a shape covers to
  its sub-tile's centre (decisions 440, 454 and 460); under
  `--search jpsw` such a tile is closed whole;
  its first waypoint comes 2 ticks after the order runs, searched meanwhile on Loum's path workers, so it sets off
  then; its route is pulled straight where the line costs no more in its own effort, a stretch of each tile at that
  tile's cost, decision 420's note, and under the Mosaic where the kernel says the line is clear, decision 459; and
  each turn it pulls to cut across its corner in a few short straight pieces where they're clear and cost no more,
  decisions 468 and 469, `map:`'s `turn_cut` and `turn_cut_most`, each cut no dearer than its sharp turn but a
  walk with cuts up to about 3 % later than without, accepted, decision 494);
  `--edit`, a rectangle of tiles, its first tile then its width and height, turned to that terrain by a `SetTerrain`
  sent before tick `--at` (the first by default; an `--at` goes with the `--move` or `--edit` it follows), the map's
  routes edited with its tiles (decisions 430 and 432): the edit said the tick it runs, or its rejection, then each
  walker `rerouted` where its way to its waypoint is cut and it asks on, and each `stopped` for want of a route; each
  unit on a tile the edit closed to it `moved from` it to the nearest place it crosses, or that `stays at` it where
  its kind crosses no tile left (decision 442); an
  order no route answers any more is rejected `Unreachable` the tick it runs; a walker whose later legs alone change
  takes another way on and nothing is said, no route being kept; a way on asked before an edit is asked again of the
  edited map, due on its tick (decision 450); `--place`, a building placed with its footprint's centre on that tile by a `PlaceBuilding` sent before tick `--at`
  (#280, decision 498), said `place warehouse 30,30` the tick it stands or `rejected:` with its reason (`OffMap`,
  `NotBuildable`, `Blocked`, `NoSuchBuilding`), then each walker rerouted round it and each unit it moved off, as an
  edit's; a key the data hasn't is refused before the run; `--build`, the units given set to build the site standing on
  that tile (#282), an `AssignBuilder` each sent before tick `--at` (the one after `--place`'s unless said), each order
  rejected said `build order N rejected:` with its reason (`NotABuilder`, `NoSuchUnit`, `Unreachable`), the site's
  points built with each row, `site 30,30  487/1000 points` (`, not started` while its builders don't fill its
  families), and `site 30,30 built` the tick it is, `no site under construction at` a tile where none stands; a unit no
  mobile one, or a tick before the building stands, refused before the run; a save holds the map's grid, its placed map objects (decision 449) and its buildings, each where it
  stands and which by key in a table of its own (`BuildingTile`, #280; its entity by its template's table), so
  a save taken after an edit, `--save-at`, loads back onto the edited map, a hot reload (`--watch`) keeps the edit, and
  a save of format 4, from before, gets the seed's map; a data edit of `map.size` doesn't change a loaded map;
  `--checksums`, the sim's checksum every 100 ticks from tick 100 (the one `save info` shows), one `tick checksum`
  line each, to that file and nowhere else, CI's runs at 4 threads adding `--rows-per-worker 2` so a few units' passes
  split (a run whose passes then never split fails), and every one of them a `--move`, an `--edit` across its way, a `--place` across its way on (#280) and a `--build` of that warehouse by three units (#282),
  so the builds are compared through an edit of the map too (decision 432), one Debug run with `--path-workers 3`
  among them, and one under `--search jpsw`, on `points`' copy, compared apart, Linux's against Windows' (its
  checksums aren't the Mosaic's); `dotnet run --project Messy/Cli -- checksums <file or folder>...` compares
  such files, a folder's `.txt` ones among them, and fails naming two that differ and the first tick they part at, as CI
  does with its builds' (decision 384);
  `--explorer`, dev builds only, serves the Flecs Explorer read-only on 127.0.0.1 (decisions 261
  and 357 to 368): open https://www.flecs.dev/explorer and connect it to localhost and the port;
  its statistics pane shows ticks per second, the tick's time and the world's counts, its windows
  on the wall clock, or on sim time with `--stats-clock sim` (decision 372), frozen once the run
  stops ticking;
  the run ticks at the data's speed and keeps serving after its last tick until Ctrl+C;
  `--load a.sav` across a data edit loads tolerantly, what it matched by name printed a line a note, and `--dev`, dev
  builds only, loads as a hot reload does (decision 396): a unit whose template is gone is dropped, with a warning naming
  the template and how many, where a plain load refuses the save; and `--dev`, with a save, `--edit` or `--place`, has each
  edit of the map checked against a fresh build of its routes on a path worker (decision 430), a difference printed as
  a warning naming the tick, the kind and the storage tile, as `--watch` does too;
  `--map`, dev builds only (decisions 487 to 490), plays a map read from a file in the Mosaic library's test format
  (`tests/maps/SOURCE.md` in `Loum/Native/extern/mosaic`, what `mosaic-maps` writes) in place of the seed's generator:
  each set of costs a terrain, the data's key where one has those costs, else made up (`cost_3`); the data's kinds of
  movement and bodies; object kind k the data's map object at place k with the file's shapes, the file's masks having to
  be what those shapes give (`Footprints.Of`); a file it can't play refused saying its line; read-only, so `--edit`, `--place`,
  `--save-at`, `--load` and `--watch` are refused with it and every `SetTerrain`, `PlaceBuilding` and `RemoveBuilding`
  rejected `ReadOnlyMap`; map files are never committed;
  `--orders`, dev builds only (decision 491), that many move orders drawn before the first tick from the seed, the same
  pairs under either search on the same data (`points`' copy for JPSW): each goal a tile every kind crosses whole and
  no footprint masks, in its start's four-connected stretch of such tiles, 16 tiles away at least; the start's units
  take them in turn, each its next on arrival; a line an order (ticks, effort walked, `Map.Route`'s cost, the box's);
  `--orders-out`, a CSV row each, for the library's optimum tool (mosaic#10); the run stops once all are done;
  `--watch`, dev builds only (decision 422), paces the run at the data's speed and reloads the sim from the data folder
  whenever a file in it changes, once the writes settle, printing the report; a data error or a refusal keeps the old sim
  and says why; with `--explorer`, the new sim serves on the same port. Every
  component shows field by field, every bitset by its bits' names, companions as
  `factions::orc::companion`, stats as `stats::hunger::value`, a zone as the int it holds, its
  place from 1, 0 for none; in its query box, a name's colons are escaped: `Loum\:\:Core\:\:SimId`). A save, from its file
  alone: `dotnet run --project Messy/Cli -- save info a.sav` (decisions 383 and 401: its builds, content hash, data version,
  mods, seed, tick, checksum, length, its map's route tables' hashes, and each saved table, the map's grid by its side and a hash, from the header) and `save dump a.sav` (decision 377: every value as text, each name
  whole, the map's grid a row a line by key, decision 449, and its buildings a row each, where each stands and which by
  key, #280); a broken file is refused with its reason (decision 401). `save info a.sav Messy/Data` says too whether it
  passes what a load checks before spawning a unit, `checks before spawning units: passed` or the refusal (exit 1): the
  file's end checksum, the build, the data, its size, its names and lists, and its units' room from each template
  with a slot of the SimId lookup for every id given (decisions 376, 383, 408, 419 and 509); what needs the game's
  systems or the units (their columns, the checksum, the map's route tables) only a load says.
  An entry's traits, its named traits as a tree and its `is` chain, each line with
  its source: `dotnet run --project Messy/Cli -- traits Messy/Data units.grunt` (decision 168).
  Messy's maps for the Mosaic library's tests (#217, decision 478): `dotnet run --project Messy/Cli -- mosaic-maps
  Messy/Data <folder>` writes `seed1.map` to `seed6.map`, the maps `run --seed 1` to `6` start on, and the routes
  benchmark's `bare512.map` and `wooded512.map`, in the library's test format (its `tests/maps/SOURCE.md`), and prints
  each body's tables hash the Mosaic gives, which the library's frozen copy of the kernel it was ported from must give
  too.
  `dotnet build` bakes our content into `Messy.Content` (`Loum/Tools/Bake/Bake.targets`
  runs `Messy/Cli bake`, decisions 115 and 123), so a data error fails the build at its YAML line
  (decisions 116 and 124), and a data warning (what doesn't bind, left out: decisions 281, 306 and
  307) fails a Release build only, Debug listing it and passing; `dotnet run --project Messy/Cli -- bake Messy/Data <file.cs>
  <namespace>` does the same by hand, printing for MSBuild (decision 125). The bake also writes a handle per
  entry beside `BakedContent` (`Messy.Content.Factions.Goblin`, an `EntryKey`); code names an entry
  by it, `data.Id(Factions.Goblin)`, never by a string (decisions 117 and 129 to 132); and one per
  stat, nested by its trait (`Stats.Hunger.Value`, a `StatKey`), read with `data.Stat(...)`
  (decisions 301 and 304): every stat is a named trait's, declared in the data under `stats:`. Each named trait is a
  component in Messy.Game's committed `Messy/Game/Generated/TraitComponents.g.cs` (decision 511, namespace
  `Messy.Game.TraitComponents`: `[TraitComponent("builder", "rate")] Builder`, never edited by hand), which a query
  reads as one term, `[Read<Builder>]`, its stats a `Bounded` each, `b.Builder.Rate.Value` (`Write<Builder>`, a
  `BoundedRef`); a trait stored as a table matched by its tag, one stored as bits by its bit; `[Grants<Building>]` on a
  [Tag] or a [State] grants a trait to what holds it; `[Tag(Storage = Storage.Bits)]` holds a code tag as a bit. The
  file is written before Messy.Game compiles (#327) by Loum's trait components' tool (`Loum/Tools/TraitComponents`,
  `TraitComponents.targets`, imported by Messy.Game with the data's properties in `Messy/Bake.props`), which reads the
  data's names with Loum's declarations alone: a trait added to the data and named in code builds in one build, in a
  terminal, Rider or Godot, Debug or Release (`Wrote ...: commit the file`), and nothing reruns while the data doesn't
  change; CI (`CI` true) refuses a stale committed file. The bake only checks it, a difference an error naming the file
  and the data. By hand: `dotnet run --project Loum/Tools/TraitComponents -- Messy/Data
  Messy/Game/Generated/TraitComponents.g.cs Messy.Game.TraitComponents write` (or `refuse`). A fresh clone needs
  nothing, the file being committed. With jobs in the data, the same file holds their handles after the trait
  components (decision 512, #326): `public static class Jobs { public const string Build = "build"; }`, the constant
  `[Job(Jobs.Build)]` takes (`Messy.Content.Jobs.Build` is the entry's `EntryKey`, as any section's), written in the
  same one build; none while the data has no job.
  Every key in the data is snake_case (decision 131). Messy's declarations of the data are in `Messy/Game/Data/`, a file each,
  named by its key: `Sections/` (`[SectionData]`, `BuildingEntry` in `Buildings.cs`; namespace `Messy.Game`), `Traits/`
  (`[TraitData]`, `mobile` in `Mobile.cs`; `Messy.Game.Traits`) and `Blocks/` (`[BlockData]`; `Messy.Game.Blocks`);
  `Docs/DesignerGuide.md` is the designers' guide to writing the data. The rest of `Messy/Game/` is sorted by kind of
  code (#314), a type a file, with its refusal enum or small helpers: `Components/` (`Position`, `Walk`, `Mobile`,
  `OrderWalk`, a site's `Construction`, the jobs `MoveJob`, `ImproveNeedJob` and `BuildJob`),
  `Commands/` (`MoveUnit`, `SetTerrain`, `PlaceBuilding`, `RemoveBuilding`, `AssignBuilder`), `Events/` (a game's
  events, `[HookEvent]`: `SiteBuilt`), `Queries/`, `Systems/` (`Mapping`,
  `Walking`, `Constructing`, `SeeingToNeeds`, added in order by `MessySystems`), `Rules/` (`Placement`, `PlacementRules`, `MapRules`),
  `Tables/` and `Models/` (the sim's state outside the components: `MessyMap`'s files, `MessyTerrains`,
  `MessyObjects`, `SentWalks`); the wiring, `MessyGame`, `MessyStart` and `MessySystems`, at its root. Folders only: each type keeps
  its namespace (`Messy.Game`, `Messy.Game.Commands`, `Messy.Game.Systems`, `Messy.Game.Tables`), since saves name
  types by their full names. A system draws from a
  random stream seeded by its full type name (decision 62), so renaming one or moving its namespace changes every seed's
  game: `SystemNamesTests` lists the names, to change on purpose with the pinned checksums and routes it moves.
- Designers' language server (decisions 81 and 229 to 233): `serve <data folder>`, LSP over
  stdin and stdout, the same diagnostics as `check` as you type, completion and hover. Every
  `dotnet build` of `Messy/Cli` publishes it self-contained to `artifacts/server/<platform>/` when
  its sources changed, stamped with them; a stale one says so in each data file. Editor setup
  (VS Code extension, Rider's LSP4IJ template in `Loum/Tools/Editors/rider`) and the team demo: `Loum/Tools/Editors/`.
- The Godot presenter (#104, #116; Godot 4.7.2 .NET, pinned in `project.godot` and `Messy.csproj`):
  `dotnet build Messy.csproj` once, then `./godot --path .` and F5, or straight into the game,
  `./godot --path . res://Messy/Presenter/Main.tscn`. `./godot` (`godot.ps1` on Windows) starts `godot-mono` (or
  `$GODOT`) on the repo's .NET, `.dotnet/`, or, where setup installed none there, the system's if it has the pinned
  major version's runtime (#272; `LOUM_DOTNET_DIR` above both), through `DOTNET_ROOT`: Godot finds .NET that way or by the `dotnet` on
  `PATH`, never by `global.json`, and with a system .NET 10 alone it can't load the game (`Could not load ...
  System.Runtime, Version=11.0.0.0`). Every Godot command below goes through it. The Godot project's root is
  the repo's, so the whole repo shows in the FileSystem dock (see "Repo layout" in `Docs/Architecture.md`); a
  `.gdignore` hides `Legacy/`, `Samples/`, `artifacts/`, `Loum/Native/extern/` and the snapshots of the
  generators and of `Loum/Tests`. Godot rewrites `project.godot`'s header on every save: keep its own. The map is 2:1
  isometric, the sim keeping its square grid: `Loum.Presentation.Isometric` is the one conversion
  between the sim's milli-tiles and the map's pixels, both ways (`screen = ((x − y) × W/2, (x + y) ×
  H/2)`, a click floored once to milli-tiles), and every view goes through it. The map is a
  `TileMapLayer`, cell `(x, y)` the sim's tile `(x, y)`, drawn from
  `Messy/Presenter/Art/Tiles/Terrain.tres` (isometric, Diamond Down, 256×128 tiles: the tile size
  is set there and nowhere else); `TerrainTiles` in `MapView.cs` is the one table from a terrain's
  key to its tile: grass and dirt the first tile of the user's sheets, water and rock flat
  diamonds until their art comes. A `SetTerrain` command edits the map in play (decision 432): the map view
  draws the changed cells again, from the snapshot's map changes, and the debug overlays follow (`ClientMap.Edits`). Trees and boulders the sim
  placed (#131, decisions 437 and 444), each standing anywhere to the milli-tile, are each
  their scene, by key (`ObjectScenes.cs`, the one table, `Art/Objects/`), drawn at that point and Y-sorted
  by it with the units, flat diamonds on the sub-tiles their shapes block there until their art comes,
  a tile cut into the data's `map: { sub_tiles: 5 }` a side (decision 445: 2, 4, 5 or 8). A scene is drawn
  round its origin, the point it stands on, and the collision shapes of its `StaticBody2D` are its footprint: the kit's
  editor tool, **Project > Tools > Loum > Write footprints** (or its button in the Loum dock; #143, decision 437, `addons/loum_godot/Editor/`,
  enabled in `project.godot`, which names Messy's side, `MessyEditorGame.cs`, under
  `loum/editor/game`), reads them, converts them through `Isometric.ShapeVertex` and hands the
  vertices to `Messy/Cli footprints <data folder> -` (Loum's `FootprintCommand`, published
  self-contained in `artifacts/server/<platform>/` by any build of the Godot project, the platform
  named in `artifacts/server/platform.txt`), which rewrites `Messy/Data/Generated/footprints.yaml`
  whole, the `footprints:` section keyed by map object (decision 441), each entry its shapes and the
  rows they block at a tile's centre (decision 444, `check` refusing rows that aren't what the shapes
  give; the sim masks with `Loum.Values.Footprints.Of`), never a hand-written data file; never on Play;
  after a change of `sub_tiles`, run it again. Each scene's root is a `MapObjectMarker`, a kit
  `FootprintNode` (#149, decision 443, `[Tool]`), whose box **Footprint From Colliders** (ticked unless
  unticked; `Unknown.tscn` unticked) has the editor draw the sub-tiles its colliders block over the
  art (`FootprintPreview`, an internal child, editor only), warn on the node (no collider, a shape
  the tool refuses, a scene in no list, a footprint out of date against the generated file, and that
  the build fails when one the map places loses its footprint), and on saving the scene write that
  one element through the same door (`FootprintSave`, `"shapes": []` when it has no collider, which
  removes its footprint), in the background, one save after another, a progress window blocking the
  editor while it takes more than 0.3 s (5 s at most; Write footprints, a minute), said in the Output panel, the
  bake waiting meanwhile for the editor's lock on `artifacts/data-writes.lock`, at most 5 s (decision 448, the
  CLI's `wait-for-writes`); Write footprints leaves unticked elements as they are. Headless, scriptable: `./godot --headless --path . res://addons/loum_godot/Editor/EditorTools.tscn
  -- footprints` (exit 0 when done). The smoke run fails naming the object when a ticked scene's
  shapes and its committed shapes differ, and checks the save on a copy of the data (moved: written;
  unticked: kept; no collider: warned and removed; two saves in turn, the last one's kept). How to write the kit's next editor tool: `addons/loum_godot/README.md`. Each unit is a disc of its faction's look color, Y-sorted by its
  foot, with a marker of the way it faces (one of 8); left click selects the unit whose disc is
  under the pointer, the front one where two overlap, right click sends it there (`MoveUnit`);
  middle drag or the arrow keys pan, kept on the map's diamond, the wheel zooms at the pointer. Dev
  builds only (#111): the selected unit's route shows as a line through its waypoints to its goal,
  the next waypoint ringed (`SimSession.Route`, absent from Release); F1 toggles every walker's
  route, F2 an overlay of what each tile costs a walker, darker the dearer, the tiles it can't
  cross hatched, each sub-tile a footprint blocks darker, F3 the Mosaic's structure (decision 434, `MosaicView.cs`, through
  `SimSession.Structure` and `SimSession.Chain`): each piece tinted by its region's cost and
  outlined, leaf by leaf, a tile a footprint masks by its sub-tiles, the blocked ones bare (m5b), the storage tiles' edges faint, the portals short bars, the selected unit's leg and
  its chain through the portals, the pieces it can't reach hatched. `-- --seed 7` after Godot's
  own arguments picks the seed, in a dev build `-- --map <file>` a map file in place of the seed's (decisions 487 to
  490, as `run --map`), and in a dev build `-- --search jpsw` the search (decision 433):
  the Mosaic unless said, JPSW showing F3 the tile grid alone, and refusing Messy's units, which have bodies, unless
  the game is baked from `points`' copy (`dotnet build Messy.csproj -p:LoumBakeData=artifacts/data-points`, then a
  plain build to bake Messy/Data back, as the JPSW smoke run does). The kit's nodes are in
  `addons/loum_godot/`, Messy's in `Messy/Presenter/`; both use only `Loum.Presentation`,
  `Messy.Content` and `Messy.Game`'s commands, their refusals and the values they carry (the presenter profile's
  `BannedSymbols.Presenter.txt`). The presenter is a client of the sim (decision 506): the sim's state reaches it as
  data through the session (snapshot, the map's state then its changes, query answers), never as the sim's objects, read-only
  or not: the views read the session's copy of the map, `SimSession.Map` (`Loum.Presentation.ClientMap`), and each
  frame's changes, `Snapshot.Map`; F2's costs come from `SimSession.Costs`, dev builds only. Each unit's job is
  `Snapshot.Jobs` (a `UnitJob`, its kind and its target's slot; decision 512), its moments `Snapshot.JobsStarted` and
  `JobsEnded`, each unit's named traits `Snapshot.Traits` (`Of(Traits.Builder)`, then `Has(slot, trait)`), a job's kind
  `Looks.JobKind(Jobs.Build)` and its look `Looks.JobLook(kind)`. The ban list refuses
  `MessyMap`, `MessyObjects`, `MessyTerrains`, `MessySystems` and `MessyGame.Map` in the presenter, but in the smoke
  runs' files, which `.editorconfig` names apart (`Smoke.cs`, `SmokeBodies.cs`, `MessySimHost.Smoke.cs`); the map's
  data rules an editor tool needs are `Messy.Game.MapRules`'. The headless smoke run, local only (Godot isn't on the CI
  runners; in a fresh clone, `./godot --headless --path . --import` once first): `./godot --headless --path .
  res://Messy/Presenter/Main.tscn -- --smoke` (the game's scene: the project's main scene is the `Bootstrap`, decision 480),
  and again under JPSW with `dotnet run --file Messy/Tools/SmokeJpsw/SmokeJpsw.cs`, which bakes the game from
  `points`' copy (JPSW refuses bodies, #213), runs `-- --smoke --search jpsw`, and bakes Messy/Data back, failing,
  on Ctrl+C, and on Linux and macOS on SIGTERM or SIGHUP too (after a hangup its output in
  `artifacts/smoke-jpsw-bake-back.log`); a hard kill can't, nor a Ctrl+C during the bake back, which says so: the game
  stays baked from the copy until the next `dotnet build`. CI builds the tool, never runs it. The smoke run
  loads the game's scene, checks the map's cells lie on the projection's tiles, selects a
  unit by a left click pushed to the viewport and sends it by a right click at another zoom and
  pan, asks its route and checks it ends at the clicked milli-tile, presses F3 and F1 and checks
  what each drew under the search it runs (pieces, portals and the unit's chain under the Mosaic,
  the grid alone under JPSW), checks the session's copy of the map is the sim's, tile by tile, masks and objects
  (decision 506), counts the map objects drawn and the sub-tiles F2 hatches, ticks until the unit stands there, sends it along a line between
  two trunks that cut one tile (under the Mosaic it must thread between them, its route sampled every milli-tile
  against every shape, under JPSW go round the tile), then edits the map (a wall with one
  gap, the unit sent through it, the gap walled as it walks: the map view and the session's copy must show the
  edits, the unit stop before the wall, an order across be refused, and F3 show the map as edited), and exits 0, or 1 saying what failed
  (under `systemd-run --user --scope -q -p MemoryMax=4G` beside other builds). The scenes' smoke run (#246), local too:
  `./godot --headless --path . res://Messy/Presenter/ScenesSmoke.tscn` starts the real Bootstrap, checks the loading
  screen, the console and the menu loaded and the screen hidden, a second `Load` refused, a scene that can't load
  changing nothing (its own errors in the output), a switch naming a scene twice thrown, then types the console's
  `play` (the menu's, gone with it): the screen shown, a second `play` refused, the game in place of the menu, the
  screen hidden; exits 0, or 1 saying what failed. After new art,
  `./godot --headless --path . --import` imports it; commit its `.import` file.
- Tests: `dotnet test Legacy/Tests` (xUnit). `GameDataFileTests` fails if `Core/GD.yaml` has errors.
- C++ in an IDE: Rider has no CMake C++ support, so the native code opens in **CLion**, on the
  `Loum/Native` folder (C# stays in Rider, on `Messy.slnx`). Run `dotnet build` once first: it
  fetches the pinned toolchain CLion uses, and makes `Loum/Native/.tools/bin/clang-format.exe`
  and `clang-tidy.exe` point at it on every OS. The repo shares CLion's project settings
  (`Loum/Native/.idea/codeStyles`, `inspectionProfiles`, `editor.xml`): Clang-Format with
  `$PROJECT_DIR$/.tools/bin/clang-format.exe` (never re-pick it: the shared path is the same for
  everyone), and CLion's own "Unused include directive" off, since it calls an include
  unused when what it provides arrives through other headers, the opposite of our rule
  (clang-tidy's include-what-you-use). Two settings can't be shared, so set them once:
  - Settings → Build, Execution, Deployment → CMake: disable CLion's own Debug, Release and
    RelWithDebInfo profiles and enable the `ide-*` presets (debug; optimised with debug info;
    release), each with its own folder under `artifacts/native/`. Never the `clang*` presets:
    `dotnet build` owns those folders. The `ide-*` presets name the pinned CMake
    (`cmakeExecutable`), so CLion needs no CMake of its own.
  - The clang-tidy settings (Ctrl+Shift+A, "clang-tidy"): use an external clang-tidy,
    `<repo>/Loum/Native/.tools/bin/clang-tidy.exe`, the same on every OS (`dotnet build` keeps
    `.tools/bin` pointing at the pinned toolchain). CLion keeps it app-wide. With it, the editor
    shows what the build's clang-tidy would refuse, includes too.
  Change these in the GUI: CLion rewrites `.idea` files edited behind its back.
- A Rider MCP server is configured in `.mcp.json`. When Rider is open, its build, inspection and refactoring tools are available.
- Rider's inspections follow `.editorconfig` (#177): its own where they'd contradict our rules are off there. Rider
  can miss a change git makes to that file (a pull, a branch switch) and keep the old one: if the false errors come
  back, touch or save `.editorconfig` (`touch .editorconfig`), or File > Reload All from Disk, and Rider re-reads it.

## Layout and architecture

- `Docs/Architecture.md` holds the decisions on how the sim talks to the engine (commands,
  presentation events, view snapshot, generated handles, threading, save and load, determinism
  rules). Follow it, and update it when a decision changes. The plan: the reusable engine is
  named **Loum** and the game stays **Messy**. The sim stays C#: `Authoring` and `Core/Core/Sim`
  grow into the `Loum` assembly (namespaces `Loum.Core`, `Loum.Authoring` for the game data's
  loader, `Loum.Ecs` for our Flecs binding, `Loum.Interop` for every native import,
  `Loum.Presentation` for presenters, `Loum.Values` for the sim's unit types like `Rate`; the
  direction is decision 113) and
  `Messy.Game`. Speed-critical algorithms are C++ kernels in one native library
  (`loum_native`). `Samples/BindingTrial` is the working prototype of that stack, still under
  `Messy.*` names.
- An entity spawned, removed or changed in play goes through the sim's Spawning system (decision 507, #307,
  `Loum/Core/Spawning.cs`): a command's handler asks `setup.Spawning()` (`Spawn(entry)`, `Spawn(entry, value)`,
  `Despawn(id)`; a unit's state added in play, decision 510, #320: `Add(id, value)` for a [State], `Add<T>(id)` for a
  [Tag], `Remove<T>(id)`; a [Tag] held as bits flipped in place; a named trait's component never added nor removed),
  the `SimId` given at once, the entity made, removed or changed at its first slot right after the commands, in id
  order, one id's requests in the order asked, then each changed unit's `[Grants]` computed again (decision 511); a
  system's pass asks the same, on the sim's thread only, applied at its second slot, after the game's systems and before
  Loum's own passes, which see it on that tick (decision 512, #326), a pass spawning from a loop over its rows asking in
  `SimId` order, its ids given in asking order. The tests' `SimUnits.Spawn`, `Add` (a [State] a system gives in play) and `Delete` go through it, applied at once
  between two ticks. A system's pass sends a unit with `Walking.Send(tick, unit, to)` (decision 513, #326), given on the
  next tick before that tick's player's orders, which replace it, and saved while it waits (`SentWalks`).
- A unit's job goes through the sim's `Assigning` (decision 512, #326, `Loum/Core/Assigning.cs`; named for what it does,
  `Jobs` being the bake's handles): a job is an entry of Loum's `jobs:` section (`look`, `requires`, `grants`) and a
  `[State, Job(Jobs.Build)]` component implementing `IJob` (`SimId Target`), each refused without the other when the sim
  is built (LOUM1015 for a `[Job]` that isn't a [State] implementing `IJob`). Its system registers it at setup,
  `setup.Assigning().Register<BuildJob>()`, then its handler checks `CanTake<BuildJob>(unit)` (the entry's `requires`)
  and asks `Assign(unit, job)`, the old job ending `replaced`; any other order of the player's asks `Cancel(unit)`
  (Messy's `MoveUnit`), Loum's own `Unassign` command too; the job's system `Complete(unit)` (from a pass, applied at
  Spawning's second slot). Every ask goes through Spawning's slots, the index (`Of(unit)`, `On(target)`) and the events
  (`JobStarted`, `JobEnded`) following as it applies; the index is rebuilt by a load, never saved; the entry's `grants`
  is held while the job is. Loum's console commands are `Loum.LoumCommands.Catalogue` (`unassign`), a game's console
  taking them with `CommandCatalogue.Combine`.
- A generated query loops by row (decision 510, #320): `foreach (var b in query)`, `b.Position` a `ref readonly` into
  its chunk (`ref` for a `Write` term, `b.HasX` for an optional one, `b.Entity`), at a chunk loop's cost (each column's
  reference taken once a chunk and stepped a row, the step in `Loum/Interop/ChunkMemory.cs` through the hidden
  `RowWalk`); by chunk, for a pass that needs a term's span at once, `foreach (var chunk in query.Chunks)`. A query
  naming a named trait or a [Tag] held as bits (decision 511) loops by row only, over the runs of rows holding what it
  asks, a trait's stats taken once a chunk from its table or its type's companion (`loum_ecs_iter_columns`).

- `Core/Core.csproj` (root namespace `Messy`) compiles **every `.cs` file under `Core/`**, which
  includes the `Core/SoftwareBrewer` submodule's sources. There is no separate project reference.
- `Core/SoftwareBrewer` is a git submodule (`forgejo.nchomelab.ovh/ncadmin/SoftwareBrewer`) and also a
  **Unity package** (`.asmdef`, `.meta` files). Unity-only code is wrapped in `#if UNITY_5_3_OR_NEWER`
  so it compiles out under plain .NET. Keep that guard on any engine-specific code added there. Changes
  to it are commits in the submodule repo, not in Messy.
- `Runner/` is a console exe for headless runs (`check`, `bake`). It references Authoring.
- `Authoring/` (`Messy.Authoring`, YamlDotNet) loads and checks `GD.yaml`. It stays out of Core so the
  runtime never depends on YAML. `Vocabulary.cs` lists every word the data may use, each marked
  Implemented or Planned: add a word there when `GD.yaml` gains one, and mark it Implemented when its
  trait or system lands in Core. `Checker*.cs` enforce the `GD.yaml` header rules. `Baker*.cs` turn
  checked data into `Messy.Core.Defs`; a new word also needs a case there (and a `*Def` type).
- `Tests/` is the xUnit project.
- `Core/GD.yaml` is the game data spec for the vertical slice: families, factions, units,
  buildings, resources, states, requests and the director. Its header defines the conventions
  (design units vs integer sim units, shapes, effects, conditions). Only Authoring reads it; Core
  gets it as `GameDefs`. `Core/GD.backlog.md` lists the design gaps it doesn't cover yet; update it
  when one is settled.
- `Core/Core/Defs/` holds the baked definitions: immutable, shared, in integer sim units, ids as
  indexes (`Id<T>`), `is` as parent links, requests already merged with their templates. Runtime
  traits are created per entity from them; a `*Def` never holds runtime state.
- `Core/Core/Sim/` is the shared runtime: `SimWorld` (hosts built from `GameDefs`, entities,
  `Step()` = systems in order, then states, then queued events, then `while` grants),
  `SimRandom` (seeded named streams), stats and modifiers (`Stacking.Apply` is the header's rule;
  modifiers on a host reach every host below it in the chain), `EventQueue` and `EffectRunner`
  (systems register handlers for the effects they own), `ConditionEvaluator`, `StateTracker`
  (levels with margin, enter/exit events, faction averages) and `WhileSystem`. Trait systems plug
  in as `ISimSystem`s.

### Core model (`Core/Core/`)

- **Data and model split.** `Data/I*Data` holds static, authored definitions (name, icon, colour,
  family type). `Model/I*` holds runtime entities that expose their data through `IData<T>.Data`
  and a `ushort` id through `IMessyId`. `IMessyData<T>` combines the two.
- **Engine-agnostic fields.** `IAssetRef` and `ILocalizedText` only carry identity. The core never
  loads assets or locales; each engine layer downcasts to its own concrete type. `ILocalizedText.Resolve`
  must never throw, because it runs headless and before a locale is selected.
- **Traits** (from `SoftwareBrewer.Traits`): entities implement `ITraitHost` and own a
  `TraitContainer`. A container holds at most one trait per concrete type, and queries fall through
  a `Parent` chain: unit → faction → family. Inherited traits stay attached to their own host.
  Inheritance shares capabilities and modifiers, never per-entity state.
- **Capabilities** (`Traits/Capabilities.cs`): gameplay code queries capability interfaces
  (`ICombatModifier`, `IExplorer`, `IUnlockProvider`) through the extension methods in
  `CapabilityQueries`, never concrete trait types. Several traits can feed the same capability.
- **Determinism**: the sim uses integer math (e.g. percent bonuses) so results match across
  platforms. Avoid floats in simulation logic.
- **Properties** (from `SoftwareBrewer.Properties`): observable values such as `IPropertyMinMax<int>`
  / `MinMaxProp<int>` with `MinLimit`/`MaxLimit`. They're used for health, happiness and diplomacy scores.
- Trait containers and event buses are single-threaded.
