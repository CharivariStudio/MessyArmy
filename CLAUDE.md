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

On Forgejo (`Charivari/Messy`, decision 375): a milestone per slice, an issue per step with its plan
in the body, `decision` issues for design questions, and the `status/*` labels (`plan`, `ready`,
`in progress`, `review`, `blocked`). Write with `tea`, `--login forgejo --repo Charivari/Messy`
(`tea api` for what it lacks). No work starts before its plan is approved (`status/ready`). A worker
takes one ready issue, in its own worktree and a branch from master, runs every check and reviewer
(after a change to the presenter's surface or `Docs/Presenter/`, build the docs: `dotnet docfx
Docs/Presenter/docfx.json --warningsAsErrors` from the repo root, after a Debug build),
pushes its branch and opens a PR with `Closes #N`, as early as it wants CI, which runs on PRs and on
master, never on a branch alone (a PR or push that changes only `Docs/**` or Markdown gets no run, except the
Markdown a build reads, listed beside `paths:` in `.forgejo/workflows/ci.yml`; master requires no status, so such a
PR is merged on its review alone, decision 473; the presenter's docs are built and published by
`.forgejo/workflows/docs.yml` on a master push that can change them, decision 514); it never merges, and
nothing reaches master without the user's go. A PR waits for its own CI run only when that run checks what the
worker's local checks can't (a test or build step whose result hangs on the runner: its paths, a fresh machine, what
another job left); otherwise it's merged on its local checks and review, master's run, Windows included, checking it
after (decision 473, amended 2026-12-13), so the worker says in its PR which case it is. A design choice it meets is
a `decision` issue, not the worker's to make: it stops and reports it, as it does when a pinned download fails, never
fetching from another source. A
decision reaches master as soon as it's answered, so a branch never adds
one, only "Built in" notes under its own, and parallel branches don't meet in `Docs/Architecture.md`.
A decision written there gets its anchor, where the presenter's reference links it, from `dotnet run --file
Loum/Tools/DecisionAnchors/DecisionAnchors.cs` (CI's `fast` job runs it with `-- --check`).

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
- Using the presenter's API (the session, commands, the map, looks, scenes, audio, `[Inject]`, the console, the
  editor tools) is the presenter's Manual, `Docs/Presenter/manual/` (decision 514; #340), a page per task: read it
  there, or on the docs site below. The paragraphs here keep what an agent runs.
- The presenter's DI (decision 477): `[Inject]`, and a scene's services by `[ProvideToScene]` and `[InjectFromScene]`
  (decision 486), are the Manual's `services.md`. The services are bound in `Messy/Presenter/Composition.cs`;
  Loum.Godot.Generators (`Loum/Tools/Loum.Godot.Generators`, its snapshot tests beside the other generators') writes
  the node's constructor. Pure.DI is our fork until upstream ships `Builders<T, TAttribute>`: `Packages/Pure.DI.2.5.8-messy.1.nupkg`,
  mapped by `nuget.config` (only `Pure.DI` comes from `Packages/`). To rebuild it, in a clone of
  `DevTeam/Pure.DI` on the `builders-attribute-filter` branch: `dotnet run --project ./build -- "-p:version=2.5.8-messy.N"
  "-p:tests=false" pack` (its full tests: `-- check`), then the package from `.packages/` into `Packages/`, its version
  in `Directory.Packages.props` and its commit in `THIRD_PARTY_NOTICES.md`. Once upstream releases it: the official
  version from nuget.org, `Packages/` and its `nuget.config` mapping removed.
- The presenter's audio and scenes (decisions 479 and 480): sounds and music by their keys (`ISoundPlayer`,
  `IMusicPlayer`, `Messy/Presenter/Audio/`), the banks' FMOD project and `override.cfg`, are the Manual's `audio.md`;
  the scenes (`ISceneService`, `Messy/Presenter/MessyScenes.cs`), the Bootstrap's sequence and the loading screen,
  `scenes-and-loading-screen.md`. The keys' file, `Messy/Presenter/Audio/Generated/Sounds.g.cs`, is never edited by
  hand: Write sounds rewrites it, headless `./godot --headless --path . res://addons/loum_godot/Editor/EditorTools.tscn
  -- sounds`. FMOD's native libraries and the banks are in Git LFS (`git lfs install` once). Export with the committed
  preset, `./godot --headless --path . --export-release Linux Build/Messy.x86_64` (`Build/` ignored; Godot's export
  templates 4.7.2 .NET installed once, from its Export dialog).
- The presenter's looks (decision 504; #296): reading and preloading them (`ILooks`, `MessyLooks`) is the Manual's
  `looks.md`, what Write looks writes and the inspector `editor-tools.md`; the designers': `Docs/DesignerGuide.md`,
  section 4. Their files, `Messy/Presenter/Looks/` (a `.tres` per entry, the classes and the service in `Generated/`),
  are written by Write looks (headless, `./godot --headless --path . res://addons/loum_godot/Editor/EditorTools.tscn
  -- looks`; by hand, `dotnet run --project Messy/Cli -- looks Messy/Data` from the repo root): commit them with the
  data, a test failing when they aren't what the data writes; never edited by hand, but for the artist's asset slots,
  set in Godot's inspector. The inspector checked in the real editor, headless, local only:
  `./godot --headless -e --path . -- --inspect-looks` (exits 0, or 1 saying which slot isn't shown as it should be).
- The in-game console (#224; its core, #225): `Loum/Presentation/Console/`, engine-agnostic (`CommandConsole`); a
  `[ConsoleCommand]` method's class written by Loum.Presentation.Generators (`Loum/Tools/Loum.Presentation.Generators`,
  its snapshot tests beside the other generators', errors LOUM1501 to 1515), the sim's commands' catalogue,
  `Messy.Game.LoumCommands.Catalogue`, by Loum.Generators (#226, errors LOUM1601 to 1612). `SimCommands` answers after
  every step, as the kit's `SimHost` has it, reading that step's `Snapshot.Rejections` (decision 515, #350); Messy
  refuses a move no route answers on its own tick. Adding a command or a parser, how the sim's commands are named, sent
  and answered (`ran`, `rejected: <reason>`), reading the rejections, the console in the game (#227), `SimHost`'s
  `pause` and `step` and Messy's `can_place` (#280, the `CanPlace` query since #383): the Manual's `console.md` and
  `commands-and-rejections.md`. The
  smoke run opens it, runs `pause`, `step`, a `set_terrain` and a `can_place`, and checks two rejections said by their
  reasons.
- The presenter's docs (decision 514; #337): a site under `Docs/Presenter/`, built by DocFX (a pinned local tool,
  `dotnet-tools.json`), its Scripting API read from the Debug assemblies of `.godot/mono/temp/bin/Debug/` (the Godot
  assembly's editor tools are compiled in Debug only, `TOOLS`), never from the projects. Read it: `dotnet build
  Messy.csproj`, then, from the repo root, `dotnet docfx Docs/Presenter/docfx.json --serve` (http://localhost:8080;
  the site in `artifacts/docs/`, the metadata in `artifacts/docs-api/`, which a renamed or removed type leaves a stale
  page in until it's deleted). From the repo root because DocFX resolves an `<example>`'s `<code source>` against the
  working folder (`codeSourceBasePath`), not `docfx.json`'s; a missing region shows empty, with no warning
  (`DocExamplesTests` catches it). `--warningsAsErrors` is what CI runs (#409: `.forgejo/workflows/docs.yml`, on a
  master push of `Docs/Presenter/**` or the code it reads, or by hand, never on a PR; the site kept as the artifact
  `presenter-docs` and served at https://messy-docs.nchomelab.ovh/, master's docs, by git-pages on the homelab). What
  the reference shows is `Docs/Presenter/filterConfig.yml`'s allow list, the presenter's surface beside
  `BannedSymbols.Presenter.txt`. The
  Manual (#340) is `Docs/Presenter/manual/`, its sidebar `manual/toc.yml`, a page per task, each with its Mermaid
  diagrams and a "Design notes" at its end, the only place for decision and issue numbers; check a diagram on Forgejo
  too (`tea api --login forgejo -X POST /markdown`, the block back as `language-mermaid`). Each type's API page links
  back to its Manual page through DocFX overwrite files, `Docs/Presenter/apilinks/<page>.md`: a new type of the surface
  gets its entry there.
- The presenter docs' examples (decision 514, #339) are compiled, never run: each a `#region` in
  `Docs/Presenter/Snippets/`, pulled by a doc comment's `<example>` (`<code source="Docs/Presenter/Snippets/Session.cs"
  region="StartAndStep"/>`, the path from the repo's root) or a Manual page. `Snippets.csproj` (in `Messy.slnx`, under
  the presenter profile's bans) builds those on `Loum.Presentation`, Messy.Game and Messy.Content; those needing Godot,
  the kit or the presenter's services (an `[Inject]` node, `ISoundPlayer`, `MessyScenes`) are in `Kit/`, compiled in
  `Messy.csproj` but for Godot's export builds. A Manual page pulls one with
  `[!code-csharp[](../Snippets/Session.cs#StartAndStep)]`, the path from the page. `DocExamplesTests` fails when an `<example>` or a Manual page names a file or region that
  isn't there (DocFX renders a missing region empty, silently), or a link back names no Manual page.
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
  its undoing, with the storage tiles rebuilt, what their tables took and what's rebuilt whole took. What a rollback
  costs through a save in memory (decision 517, #405), a process a run, under a memory cap, Linux: `dotnet run -c
  Release --project Loum/Tools/Loum.Benchmarks -- rollback 100000` (a thread count after it, the sim's default unless
  said): the capture and its write, the restore and its load's parts, the replay of 1, 3 and 6 ticks, each checked
  against the first run's checksums, a copy of the rows' raw bytes as a native restore's floor, the medians and worsts
  of 20 runs, and the restored sim's resident memory. Cache misses, Linux:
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
  The Godot game (#416): Godot's editor binary loads `.godot/mono/temp/bin/Debug/` only, so `dotnet run --file
  Messy/Tools/ProfileGame/ProfileGame.cs -- [--capture f.tracy] [--port 8197] [--data <folder> | --no-build] --
  <Godot's arguments>` builds `Messy.csproj -c Profile`, puts it in Debug's place for one `./godot` run with
  `TRACY_PORT` set, and puts Debug back (on Ctrl+C, SIGTERM and SIGHUP too; after a hard kill, its next run or the next
  `dotnet build Messy.csproj` does); it refuses to start while a Godot editor has the project open. Each frame is the
  host's zone, `MessySimHost._Process`, and a zone per view, `UnitsView._Process`, written `using var zone =
  FrameProfile.Zone(this);` (`Loum.Presentation`); headless, `--max-fps 60 --quit-after 3600` paces and ends the run.
  The Manual's `getting-started.md` says how. CI builds the tool, never runs it.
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
  goblin,orc] [--ticks 1200] [--every 200] [--seed 1] [--events] [--unit 1] [--template factions.skeleton] [--threads 4] [--path-workers 3] [--search jpsw] [--input-delay 3] [--save-at 600 a.sav] [--load a.sav] [--checksums out.txt] [--move 1 40,30.5 [--at 20]] [--edit 36,0,1,64 rock [--at 22]] [--place warehouse 30,30 [--at 20]] [--build 30,30 2,3 [--at 21]] [--explorer [27750] [--stats-clock sim]] [--dev] [--watch] [--map <file>] [--orders 300 [--orders-out o.csv]]` (decisions 157, 163, 178, 182, 374, 383, 384, 396, 422, 432, 433, 487 to 490 and 491:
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
  `--input-delay`, each command run that many ticks after the next, through a relay (decision 517, #384);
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
  a save of format 4, from before, gets the seed's map; a save from before the systems' rename (#354, decision 516)
  names their old streams and tables: a strict load refuses it, a tolerant one drops them (the map's grid, its placed
  objects and buildings, the sent walks) and loads onto the seed's map; a data edit of `map.size` doesn't change a loaded map;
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
  A save holds its command log (decision 414, #304, format 6): its start, every command run since tick 0, rejected ones
  among them, and those waiting, which a load runs on their tick; `save info` says its length, first and last tick and
  what waits (`history from tick N` when a load across a data edit or another build, or of a format 5 save, began it
  there), `save dump` each command a line (tick, player, sequence, kind, fields by name). `dotnet run --project Messy/Cli -- save replay a.sav Messy/Data
  [--threads 4] [--rows-per-worker 2] [--path-workers 3] [--search jpsw]` plays it again from its seed, start and log with
  Messy's systems, `replay matches` (exit 0), or where it parts from the log, or its end's checksum against the save's
  (exit 1); refused on another build or data, saying which, or a history not from tick 0 (`NoHistory`). The checksum
  skips the log (decision 402).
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
  events, `[HookEvent]`: `SiteBuilt`), `Queries/`, `Systems/` (`MapSystem`,
  `MovementSystem`, `ConstructionSystem`, `NeedsSystem`, added in order by `MessySystems`; a system named
  `<Responsibility>System`, decision 516), `Rules/` (`Placement`, `PlacementRules`, `MapRules`),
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
  generators and of `Loum/Tests`. Godot rewrites `project.godot`'s header on every save: keep its own. How the game
  shows the sim is the Manual's: the session, the snapshot and a frame, `session-and-snapshot.md`; the map, the 2:1
  isometric projection (`Loum.Presentation.Isometric`, the one conversion, every view going through it), the tiles,
  the map objects' scenes, the units, the camera and the dev builds' debug views (F1 routes, F2 costs, F3 the Mosaic's
  structure), `map-and-isometric-view.md`; a map object's footprint and the editor tools, `editor-tools.md`. The tile
  size is set in `Messy/Presenter/Art/Tiles/Terrain.tres` and nowhere else; `TerrainTiles` in `MapView.cs` and
  `ObjectScenes.cs` are the one tables from a terrain's and a map object's key to its art. Footprints:
  `Messy/Data/Generated/footprints.yaml` is never a hand-written data file, written by Write footprints (#143, decision
  437, `addons/loum_godot/Editor/`, enabled in `project.godot`, which names Messy's side, `MessyEditorGame.cs`, under
  `loum/editor/game`) and by saving a map object's scene whose root's **Footprint From Colliders** is ticked
  (`Unknown.tscn`'s isn't), through `Messy/Cli footprints <data folder> -` (Loum's `FootprintCommand`, published
  self-contained in `artifacts/server/<platform>/` by any build of the Godot project, the platform named in
  `artifacts/server/platform.txt`); never on Play; after a change of `sub_tiles`, run it again. The bake waits for the
  editor's lock on `artifacts/data-writes.lock`, at most 5 s (decision 448, the CLI's `wait-for-writes`). Headless,
  scriptable: `./godot --headless --path . res://addons/loum_godot/Editor/EditorTools.tscn -- footprints` (exit 0 when
  done). The smoke run fails naming the object when a ticked scene's shapes and its committed shapes differ, and checks
  the save on a copy of the data (moved: written; unticked: kept; no collider: warned and removed; two saves in turn,
  the last one's kept). `-- --seed 7` after Godot's
  own arguments picks the seed, in a dev build `-- --map <file>` a map file in place of the seed's (decisions 487 to
  490, as `run --map`), and in a dev build `-- --search jpsw` the search (decision 433):
  the Mosaic unless said, JPSW showing F3 the tile grid alone, and refusing Messy's units, which have bodies, unless
  the game is baked from `points`' copy (`dotnet build Messy.csproj -p:LoumBakeData=artifacts/data-points`, then a
  plain build to bake Messy/Data back, as the JPSW smoke run does). The kit's nodes are in
  `addons/loum_godot/`, Messy's in `Messy/Presenter/`; both use only `Loum.Presentation`,
  `Messy.Content` and `Messy.Game`'s commands, their refusals and the values they carry (the presenter profile's
  `BannedSymbols.Presenter.txt`). The presenter is a client of the sim (decisions 506 and 517): it writes by command,
  draws from the snapshot (its change moments among it) and asks by query (`session.TilesOf()`, the Manual's
  `asking-the-sim.md`), the map's fixed facts read once (`session.Map`, #383), never the sim's objects, read-only or
  not (the Manual's `getting-started.md` and `session-and-snapshot.md`). The ban list refuses
  `MessyMap`, `MessyObjects`, `MessyTerrains`, `MessySystems` and `MessyGame.Map` in the presenter, but in the smoke
  runs' files, which `.editorconfig` names apart (`Smoke.cs`, `SmokeBodies.cs`, `MessySimHost.Smoke.cs`); the map's
  data rules an editor tool needs are `Messy.Game.MapRules`'. The headless smoke run, local only (Godot isn't on the CI
  runners; in a fresh clone, `./godot --headless --path . --import` once first): `./godot --headless --path .
  res://Messy/Presenter/Main.tscn -- --smoke` (the game's scene: the project's main scene is the `Bootstrap`, decision
  480; the smoke run picks its own seed, `Smoke.Seed` in `Messy/Presenter/Smoke.cs`, 11, unless `--seed N` is given:
  one whose map has a tile two trunks cut with room for a body to thread between them, re-picked when a system's
  rename reseeds the maps, #396), and again under JPSW with `dotnet run --file Messy/Tools/SmokeJpsw/SmokeJpsw.cs`
  (the same seed), which bakes the game from
  `points`' copy (JPSW refuses bodies, #213), runs `-- --smoke --search jpsw`, and bakes Messy/Data back, failing,
  on Ctrl+C, and on Linux and macOS on SIGTERM or SIGHUP too (after a hangup its output in
  `artifacts/smoke-jpsw-bake-back.log`); a hard kill can't, nor a Ctrl+C during the bake back, which says so: the game
  stays baked from the copy until the next `dotnet build`. CI builds the tool, never runs it. The smoke run
  loads the game's scene, checks the map's cells lie on the projection's tiles, selects a
  unit by a left click pushed to the viewport and sends it by a right click at another zoom and
  pan, asks its route and checks it ends at the clicked milli-tile, presses F3 and F1 and checks
  what each drew under the search it runs (pieces, portals and the unit's chain under the Mosaic,
  the grid alone under JPSW), checks what's drawn is what the map's queries answer and those answers the sim's map,
  tile by tile, masks and objects (decision 517, #383), counts the map objects drawn and the sub-tiles F2 hatches,
  ticks until the unit stands there, sends it along a line between two trunks that cut one tile (under the Mosaic it
  must thread between them, its route sampled every milli-tile against every shape, under JPSW go round the tile),
  then edits the map (a wall with one
  gap, the unit sent through it, the gap walled as it walks: the map view and the map's queries must show the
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
- An entity spawned, removed or changed in play goes through the sim's `SpawnSystem` (decision 507, #307,
  `Loum/Core/SpawnSystem.cs`): a command's handler asks `setup.SpawnSystem()` (`Spawn(entry)`, `Spawn(entry, value)`,
  `Despawn(id)`; a unit's state added in play, decision 510, #320: `Add(id, value)` for a [State], `Add<T>(id)` for a
  [Tag], `Remove<T>(id)`; a [Tag] held as bits flipped in place; a named trait's component never added nor removed),
  the `SimId` given at once, the entity made, removed or changed at its first slot right after the commands, in id
  order, one id's requests in the order asked, then each changed unit's `[Grants]` computed again (decision 511); a
  system's pass asks the same, on the sim's thread only, applied at its second slot, after the game's systems and before
  Loum's own passes, which see it on that tick (decision 512, #326), a pass spawning from a loop over its rows asking in
  `SimId` order, its ids given in asking order. The tests' `SimUnits.Spawn`, `Add` (a [State] a system gives in play) and `Delete` go through it, applied at once
  between two ticks. A system's pass sends a unit with `MovementSystem.Send(tick, unit, to)` (decision 513, #326), given on the
  next tick before that tick's player's orders, which replace it, and saved while it waits (`SentWalks`).
- A unit's job goes through the sim's `Assigning` (decision 512, #326, `Loum/Core/Assigning.cs`; named for what it does,
  `Jobs` being the bake's handles): a job is an entry of Loum's `jobs:` section (`look`, `requires`, `grants`) and a
  `[State, Job(Jobs.Build)]` component implementing `IJob` (`SimId Target`), each refused without the other when the sim
  is built (LOUM1015 for a `[Job]` that isn't a [State] implementing `IJob`). Its system registers it at setup,
  `setup.Assigning().Register<BuildJob>()`, then its handler checks `CanTake<BuildJob>(unit)` (the entry's `requires`)
  and asks `Assign(unit, job)`, the old job ending `replaced`; any other order of the player's asks `Cancel(unit)`
  (Messy's `MoveUnit`), Loum's own `Unassign` command too; the job's system `Complete(unit)` (from a pass, applied at
  `SpawnSystem`'s second slot). Every ask goes through `SpawnSystem`'s slots, the index (`Of(unit)`, `On(target)`) and the events
  (`JobStarted`, `JobEnded`) following as it applies; the index is rebuilt by a load, never saved; the entry's `grants`
  is held while the job is. Loum's console commands and queries are `Loum.LoumCommands.Catalogue` (`unassign`,
  `crew_of`), a game's `SimCommands` taking it beside its own (#382).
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
