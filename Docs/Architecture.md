# Architecture: the sim and the engine

How the Messy simulation is built and how it talks to Godot, or any other engine. These are
decisions; most of them aren't implemented yet (see Status at the end). Change this file when one
changes.

**Naming:** **Loum** is the reusable engine (the `Loum` assembly with its namespaces `Loum.Core`,
`Loum.Authoring`, `Loum.Ecs` and `Loum.Presentation`, plus `loum_native`, `loum_godot` and the
`loum` CLI), meant to
carry over to the RTS. **Messy** is the game: `Messy.Game` (its rules),
`Messy.Content` (constants generated from its data) and `Core/GD.yaml`. A second game would reuse
all of Loum and bring its own `<Game>.Game` and `<Game>.Content`. The trial prototypes in
`Samples/` predate the naming and still use `Messy.*` names.

## Goals

- **Deterministic**: same data, seed and commands give the same state on every platform, so
  lockstep multiplayer, replays and headless tests all work.
- **Engine-free**: switching engines rewrites only the engine adapter. The sim, `GD.yaml`, the
  tests and the `loum` CLI stay as they are.
- **Data-driven**: content comes from `GD.yaml`, loaded with hot reload; mods are supported in
  release builds.
- **Writable by a C# team**: gameplay is C#; C++ stays in a small native library where it pays.

## What's C# and what's C++

**Everything the team writes is C#:** the sim (`Loum.Core`, `Messy.Game`), the `GD.yaml`
loader (`Loum.Authoring`), our Flecs binding (`Loum.Ecs`), the only door to the native library
(`Loum.Interop`), the presenter-facing API
(`Loum.Presentation`), `Messy.Content`, the `loum_godot` kit and the Godot presenter, the `loum` CLI and the tests.

**C and C++ live in one native library, `loum_native`, and nowhere else:**
- **Flecs** (C): stores every component. A submodule, compiled from source.
- **Our layer** (a C ABI, written in C++20): `loum_native.h` (export macro, status codes, the
  library's ABI version), `loum_ecs.h` (our flat layer over Flecs) and one header per kernel
  family (`loum_path.h`, `loum_wfc.h`...). They're the only things C# calls, through
  `Loum.Interop`.
- **The kernels** (C++20): pathfinding, flow fields, ORCA, spatial queries, and map generation
  with Wave Function Collapse; Box2D as a candidate.

C# reaches native code only through the `Loum.Ecs` namespace, once per block of entities, and
native code never calls back into C#.

## Languages and projects

Decided on 2026-10-26 (option C of the comparison, see Status): **the sim is C#**, storage is
**Flecs** through **our own narrow binding**, and the speed-critical algorithms are **C++
kernels**. All three live in one process with the C# presenter.

```
Godot presenter + loum_godot kit                                 C#
   │  commands ↓   ↑ snapshot + events
Loum, one assembly                                               C#
├─ Loum.Presentation  presenter units, command envelope
├─ Loum.Core          tick, rules, save, checksum                ◀── Messy.Game: plugs in
├─ Loum.Authoring     loads GD.yaml, creates the prefabs         ◀── GD.yaml
├─ Loum.Ecs           our Flecs binding                          ◀── Messy.Game: queries, spans
└─ Loum.Interop       loads the library, every native import     used by Loum.Ecs, kernel APIs
   │  native boundary: P/Invoke, once per block, no callbacks
loum_native, one native library                                  C / C++
├─ Flecs              stores every component                     C
├─ loum_*.h           C ABI over C++20: wraps Flecs, kernels      C++
└─ kernels            JPS, ORCA, WFC                             C++

Messy.Content         generated from GD.yaml at build time       C#, generated
                      constants and typed commands, used by
                      the presenter and by Messy.Game
```

| Project | Language | Holds |
|---|---|---|
| `Loum/Native/` → `loum_native` | C and C++20 | Flecs (C, submodule), our C layer `loum_ecs.h`, the C++ kernels (pathfinding, flow fields, ORCA, spatial queries, map generation with WFC; Box2D as a candidate) |
| `Loum` | C#, `net11` | one assembly, four namespaces: `Loum.Core` (the generic sim engine), `Loum.Authoring` (loads and checks `GD.yaml`, with YamlDotNet), `Loum.Ecs` (our Flecs binding), `Loum.Presentation` (what any presenter uses: presenter units, snapshot and events, the generic command envelope) |
| `Messy.Game` | C# | Messy's own rules |
| `Loum.Generators` | C# (Roslyn, `netstandard2.0`) | the generators: a game's constants from its data, queries, component registration |
| `Messy.Content` | C# (generated) | our content, baked from `Messy/Data` by the build (`BakedContent.Data`, decisions 115 and 123) and its handles (`Factions.Goblin`, decisions 117 and 129 to 132); then typed commands and command/event kinds |
| `loum_godot` | C# (Godot addon) | the Godot kit |
| `loum` (CLI), `Tests` | C# | headless runs, checks, xUnit |

### Repo layout

Decided on 2026-10-27. **A fresh start:** the projects are created new.
`GD.yaml`, the backlog, the docs and the trials move over as they are. Only the generic part of
`Authoring` moves into `Loum/Authoring/` (YAML reading, diagnostics with lines, design units,
the document); Messy's words, header rules and bake cases are ported into `Messy/Game/` one word
at a time, as the Flecs sim implements each one, with `Legacy/` and its tests as the reference
(decided 2026-10-27). The word registry is designed on the first real word. The sim is rewritten on
Flecs, with today's `Core/Core/Sim` and the trials as a reference. The old `Core` (its model,
`Traits`, `Fields`, `Enums`), `Runner` and the `SoftwareBrewer` submodule are dropped; they stay
in git history. `IAssetRef` and `ILocalizedText` are rewritten in `Loum.Core`, and families
become plain data instead of the `FamilyType` enum.

```
Messy/                             the repo, and the Godot project root (res://)
├─ project.godot
├─ Messy.csproj                    Godot's C# project: the kit and the presenter
├─ Messy.slnx                      every C# project, for Rider
├─ Directory.Build.props           analyzer profiles (sim, presenter) by folder
├─ Directory.Packages.props        package versions, in one place
├─ global.json                     pins the .NET SDK
├─ addons/loum_godot/              the kit (C#), part of Loum; Godot wants it here
├─ artifacts/                      every build output; .gdignore
├─ Docs/                           Architecture.md
├─ Samples/                        the trials, kept as they are; .gdignore
│
├─ Loum/                           the engine; knows nothing of Messy
│  ├─ Loum.csproj                  one assembly; excludes Tools/, Native/, Tests/
│  ├─ Core/                        Loum.Core: tick, SimId, rules, save, checksum
│  ├─ Authoring/                   Loum.Authoring: loads, checks, bakes GD.yaml
│  ├─ Ecs/                         Loum.Ecs: our Flecs binding
│  ├─ Values/                      Loum.Values: the sim's unit types (Rate), used by data and components
│  ├─ Interop/                     Loum.Interop: loads loum_native, every native import
│  ├─ Presentation/                Loum.Presentation: snapshot, events, envelope
│  ├─ Tools/
│  │  ├─ Loum.Generators/          Roslyn: content, queries, components
│  │  ├─ Loum.Analyzers/           the rules, plus BannedSymbols files
│  │  ├─ Loum.TestSupport/         for tests only: a sim's columns, Loum's and a game's tests share (decision 382)
│  │  ├─ Loum.TestGame/            for tests only: a game of its own for Loum's save tests (decision 394)
│  │  └─ Coverage/                 Coverage.cs: the C# and native coverage report
│  ├─ Native/                      loum_native, CMake presets
│  │  ├─ Toolchain.props           the pinned clang, CMake and Ninja (URL + SHA-256)
│  │  ├─ Native.targets            fetches them, builds loum_native in dotnet build
│  │  ├─ include/                  loum_native.h, loum_ecs.h, loum_save.h, one header per kernel family
│  │  ├─ src/ecs/                  our C layer over Flecs
│  │  ├─ src/save.cpp              a save's blocks and buffers: Blosc2 and XXH64 behind loum_save.h
│  │  ├─ src/kernels/              JPS, flow fields, ORCA, PIBT, WFC
│  │  ├─ extern/flecs/             submodule, pinned; .gdignore
│  │  ├─ extern/c-blosc2/, zstd/, lz4/  submodules, pinned: a save's columns; .gdignore
│  │  ├─ extern/mosaic/            submodule, pinned: the Mosaic library, our routes (decision 478); .gdignore
│  │  └─ tests/                    native tests, run under ASan
│  └─ Tests/                       Loum.Tests.csproj: one xUnit project
│     ├─ Core/                     mirrors Loum/Core
│     ├─ Authoring/
│     ├─ Ecs/
│     └─ Analyzers/                the analyzer tests
│
└─ Messy/                          the game
   ├─ Data/
   │  ├─ GD.yaml                   the source of all content
   │  ├─ GD.backlog.md
   │  └─ buildings.points.yaml     written by the editor plugin
   ├─ Game/                        Messy.Game.csproj: rules, systems, effects
   ├─ Content/                     Messy.Content.csproj: generated only
   ├─ Cli/                         Messy.Cli: check, bake, run (Loum's commands, Messy's declarations)
   ├─ Presenter/                   scenes, art, UI and their scripts
   └─ Tests/                       Messy.Tests.csproj: checksum, golden saves, lockstep
```

- **The repo root is the Godot project**, so the team sees and edits everything from Godot:
  the game's rules, its data, its tests, and the engine. A double-clicked `.cs` opens in Rider;
  `GD.yaml` opens in Godot's text editor.
- **Godot's `Messy.csproj` compiles only the kit and the presenter** (`addons/` and
  `Messy/Presenter/`). An SDK project takes every `.cs` under its folder by default, so it would
  also take in `Loum/` and the other Messy projects: `DefaultItemExcludes` removes those folders,
  and it references them as projects instead. This is the one setting to get right.
- **Node scripts live in the main assembly:** the kit's nodes (`SimRunner`, `EntityViews`,
  `BuildingView`) and its editor plugin are in `addons/loum_godot/`, where Godot finds plugins,
  and compiled by `Messy.csproj`. The kit belongs to Loum even though it sits at the root.
- **Godot scans less:** every C# build output goes to `artifacts/` (`UseArtifactsOutput`), and
  `.gdignore` files hide `artifacts/` (written by the build, since the folder isn't in git),
  `Samples/` (it holds its own Godot projects), `Legacy/` and the Flecs sources.
- **`.uid` files:** Godot writes one next to every `.cs` it sees. Only scripts that scenes attach
  need theirs in git, so `.gitignore` drops `*.cs.uid` except under `addons/` and
  `Messy/Presenter/`.
- **Exports:** our `Messy/Data/*.yaml` isn't exported, since a release runs the content baked
  into `Messy.Content` (decision 82) and only mods are YAML at run time; an export filter excludes `Loum/`, `Docs/`, the tests and the sources outside the game.
- **The direction stays one way:** Messy depends on Loum, never the reverse (the analyzer's
  `Loum.*` → `Messy.*` check). When the RTS starts, `git filter-repo` keeps `Loum/` and
  `addons/loum_godot/` with their history to make Loum's own repo.
- **A path is a namespace:** `Loum/Ecs/` is `Loum.Ecs` and `Messy/Game/` is `Messy.Game`, so
  the namespace-scoped analyzer rules match the folders. `Loum.csproj` sits at the top of
  `Loum/` and excludes `Tools/`, `Native/` and `Tests/` (the same `DefaultItemExcludes` as the
  root project). `Directory.Build.props` picks the profile by path: sim for `Loum/` (minus
  `Tools/` and `Tests/`) and `Messy/Game/`, presenter for `addons/loum_godot/` and
  `Messy/Presenter/`.
- **One test project per half**, its folders mirroring the code (`Loum/Tests/Core/` tests
  `Loum/Core/`). The analyzer tests are a folder of `Loum.Tests`, which references both `Loum` and
  `Loum.Analyzers`. Test projects get no sim profile, or the rules under test would fire on the
  tests themselves.
- **Coverage from the start** (decided 2026-10-28): `dotnet run --file
  Loum/Tools/Coverage/Coverage.cs` writes one HTML report (`artifacts/coverage/report`) and
  prints a summary per assembly. C# is measured by coverlet (tests and generated code left out,
  `coverage.runsettings`); our native sources by Clang's source-based coverage, through the
  `clang-coverage` preset (`LOUM_COVERAGE`, on our sources only, never Flecs). The tool builds
  that preset and points the tests at it with `LOUM_NATIVE_DIR`, which the binding's loader
  honours; every process that loads it (the C# tests, later the native tests) writes a
  `.profraw`, merged by `llvm-profdata` and exported as lcov for ReportGenerator (pinned in
  `dotnet-tools.json`). `-- --no-native` skips the native part. No threshold yet: a gate on
  `Loum` comes once `Loum.Core` exists.
- **`net11` everywhere but the two compiler plugins:** `Loum.Analyzers` and
  `Loum.Generators` target `netstandard2.0`, since they're loaded by whichever process
  hosts the compiler (Visual Studio runs it on .NET Framework). They still use the latest C#,
  and they never ship.
- **`dotnet build` builds the native library** (decided 2026-10-28), so it always matches its
  sources: `Loum/Native/Native.targets`, imported by `Loum.csproj`, runs CMake's `clang` preset
  (`clang-release` for a Release build: what a release ships, Flecs' core, OS layer and
  reflection only, stripped, decisions 363, 365 and 366) before
  the C# compile and copies `loum_native` next to every project that references Loum
  (tests, the CLI, Godot's output). An unchanged library costs CMake's up-to-date check.
  `-p:LoumBuildNative=false` skips it, `-p:LoumNativePreset=` picks another preset; the `msvc`
  and `gcc` presets stay for the checksum tests, run by hand.
- **The toolchain installs itself, even for artists** (decided 2026-10-28). Nobody installs a
  compiler: `Toolchain.props` pins clang (llvm-mingw on Windows, LLVM's official release on
  Linux, both clang 21.1.6), CMake and Ninja by URL and SHA-256. The first build fetches what's
  missing into a per-user cache (`%LOCALAPPDATA%/Loum/toolchain`, `~/.local/share/Loum/toolchain`),
  checks each hash (a mismatch installs nothing), extracts and stamps it; a bump is one line
  changed, fetched by everyone's next build. The `clang` preset reads the compiler from the
  cache (`cmake/loum-clang.cmake`), never from `PATH`. What a machine still needs: Git and
  Godot .NET, plus on Linux the system's C library and libstdc++ (`setup.sh` checks them). Windows downloads 225 MB once; Linux 1.9 GB once, of which
  only the compiler, the archiver, the coverage tools and clang's runtimes are kept (~420 MB of
  8 GB; a trimmed archive on our Forgejo can replace it by changing one URL and hash). A tool is
  fetched again when its URL or keep list changes. Written as an inline MSBuild task in C#, no script language.
- **One step from a fresh clone: `./setup.sh` or `./setup.ps1`** (decided 2026-10-30). The .NET
  SDK is pinned too and lives in the repo: the script fetches the submodules, installs the SDK
  of `global.json` into a git-ignored `.dotnet/` with Microsoft's `dotnet-install` (unless a
  matching SDK is already found), checks the Linux system libraries (naming the package command
  for Arch, Debian/Ubuntu, Fedora or openSUSE) and runs the first `dotnet build`. Nothing goes
  into the home folder or the shell profile: `global.json`'s `sdk.paths` (`.dotnet`, then
  `$host$`) makes any `dotnet` on the machine from .NET 10 on, such as a distro's, use the repo's SDK,
  and its `errorMessage` points to the script when none is found. With no `dotnet` at all, the
  script says to run `.dotnet/dotnet` or put it on `PATH`. Run again, it skips what's done.
- **CI runs on our own runners, both OSes, on every push to master and every PR's commits** (decided
  2026-10-30; since 2026-11-08 not on a branch alone, which tested each PR twice and let a burst of
  20 PRs queue 40 runs).
  `.forgejo/workflows/ci.yml` does what a new teammate does (`setup.sh` / `setup.ps1`), then
  tests in Debug and Release (names on and off). Runners: this Linux machine
  (`.forgejo/runners/linux.sh`: pinned `forgejo-runner` 13.2.0 checked by SHA-256, a systemd user
  service, label `linux`, jobs on the host) and a Windows VM (`.forgejo/runners/windows.ps1`:
  Git, Node.js and Go from winget, the same runner version built with Go since Forgejo ships no
  Windows binary, started at logon, label `windows`). The VM itself is one command too:
  `.forgejo/runners/windows-vm.sh` (quickemu) checks the host's QEMU modules, fetches the VirtIO
  drivers and the Windows ISO (through the browser when Microsoft refuses the scripted download),
  sizes the VM, and adds a first-logon step to quickget's answer file that keeps Windows awake
  and logged on, waits for winget and runs `windows.ps1`; then `start`, `view`, `stop`,
  `snapshot` and `restore` run it day to day, and `replace` sets the VM aside (its disk, firmware
  and TPM state; the ISOs are reused) to build a new one from the current scripts, with `back` and
  `drop-old` to return to it or delete it. Both are registered on the repo only: a
  host runner runs whatever a workflow says. Normal runs reuse the cached repo SDK and the
  runner's toolchain cache; every Monday (or by hand, "fresh") a run starts with no SDK and an
  empty toolchain folder, to catch first-run bugs. What each runner keeps between runs
  (2026-10-30): the toolchain; the .NET SDK (Linux: the cache action; Windows: a folder of the
  runner through `LOUM_DOTNET_DIR`, since the cache action packs with Git's tar there, which
  fails); NuGet's packages; and a mirror of each of Flecs and Tracy that git's environment config
  substitutes for GitHub (Flecs 15 s down to 1; Tracy, up to 194 s). Since 2026-11-08 (#51) a
  mirror goes to GitHub only when it lacks the commit the checkout pins, no longer on every run, so
  an outage there fails only a run with a new pin or a mirror's first clone; a fresh run uses no
  mirror, and clones from GitHub as a new machine does. The coverage report is uploaded on master's
  runs only (decision 126), which saves a PR's Linux job about a minute. The VM's time zone
  is the host's: quickemu hands Windows the host's local time, read in the VM's own zone, so the
  Setup default (US Pacific) left it 8 hours off, and every step's times with it. It doesn't scan
  the runner's and toolchain's folders with Defender. Both are set by `windows-firstlogon.ps1`.
  Two jobs a runner, the VM at 12 GB (decided 2026-11-08, #51): two Linux jobs peak at 9.4 to 11 GB,
  so 16 GB for the VM would leave about 3 GB of 30 for anything else at the worst moment, and two
  Windows jobs were computed to need about 10 GB from one job's samples; a real overlap took 7.8 GB
  (below). Set aside: the VM at 16 GB (too little left) and Linux at one job (runs finishing only as
  fast as Linux, about every 6 minutes).
- **Two CI jobs at a time on each runner** (2026-11-08, #51): `capacity: 2` in the runners'
  templates, and set by hand in each runner's own `config.yml`, which holds its token.
  - **No build server runs in CI:** `MSBUILDDISABLENODEREUSE`, `DOTNET_CLI_USE_MSBUILD_SERVER` and
    `UseSharedCompilation` in the job's environment. The servers used to outlive a job, hold
    `dotnet.exe` open and keep the Windows runner from cleaning its work folder, so a last step
    stopped them; beside another job, that step would stop its servers too. A job takes longer
    without them, by an amount the machine's load hides (over three pairs of runs, Linux 28 to 63 s
    of 300, Windows 0 to 117 s of 230 to 320), and weighs less: Linux's peak goes from 7.1 GB to at
    most 5.5 GB, its average from 3.2 GB to 1.7 GB.
  - **What fits, on real overlaps** (2026-11-08, the VM at 12 GB, each runner at two jobs): a Linux
    job peaks at 4.6 to 5.6 GB, in its tests under the sanitizers. Two together peaked at 9.8 GB when
    they started in the same second, with other builds on the machine: what was available fell to
    169 MB for a moment, swap rose by about 2 GB and came back, and nothing was killed. Two Windows
    jobs committed at most 7.8 GB of the VM's 13 GB limit, with at least 5.5 GB of its 12.3 GB free.
    Side by side each job takes longer (Linux 331 to 456 s against 299 s alone, Windows 297 to 405 s
    against 274 s), but two runs together finished in 399 to 456 s against about 600 s one after the
    other: a quarter to a third less, not the half first hoped for.
  - **The rule for shared state:** a CI step that writes outside its job's own folders
    (`GITHUB_WORKSPACE` and `RUNNER_TEMP`, each per job, which covers a fresh run's SDK and
    toolchain) says beside it why two jobs at once are safe: per job, read-only once written, or
    under a lock. An exclusive open is the lock (`flock`, or `FileShare.None`): it goes with its
    process, however that ends. The mirrors are locked through their step. Windows' SDK has a
    folder per version, so a new `global.json` never writes where a job beside it runs, and
    `setup.ps1` holds a lock while it installs. The toolchain's fetch holds one too, and leaves a
    tool it finds done; changing a tool's `Url` or `Keep` under the same name still replaces its
    folder under any job using it, for as long as branches disagree on it, and a new name avoids
    that. Linux's `.dotnet` is restored into the job's own folder, and the cache action only logs
    a save that loses a race for its key. NuGet's global packages folder is read-only once
    written, under NuGet's own lock per package. `dotnet tool restore` rewrites
    `~/.dotnet/toolResolverCache` each time, unlocked, and stays shared: two at once, 40 times each,
    failed none on either OS (with the tools that read it running beside them on Linux, the only
    OS where CI runs them), and a `DOTNET_CLI_HOME` per job, which would avoid it, took 2 to 5
    minutes of nuget.org in place of 0.1 s.
- **Generated code stays out of git:** `Messy.Content` is a project shell whose sources come from
  the generator at build time.

### The native library

- **One artifact**, `loum_native` (`.dll` / `.so` / `.dylib`; statically linked as `__Internal`
  on iOS): Flecs compiled from source, Blosc2 with zstd and lz4 for a save's columns (decision 385),
  our C layer, and the C++ kernels, all built with our flags.
- **C++20 without modules** for the kernels, built with **CMake** and `CMakePresets.json` (one
  preset per platform and compiler). Third-party code (Flecs, Tracy, Blosc2, zstd, lz4, later Box2D...) comes in as **git
  submodules** pinned to a release tag. Upgrading one is a deliberate change that the checksum
  tests must pass.
- **The C layer (`include/`)** is the only entry point of the native library: `loum_ecs.h`
  wraps Flecs, and each kernel family has its own header (`loum_path.h`, `loum_wfc.h`), all
  including `loum_native.h`. C# reaches every one of them through `Loum.Interop`. It exposes flat
  functions, opaque handles and plain types only.
  It hides Flecs' own structs (for example `ecs_iter_t`, returned by value and changing between
  versions), so C# never depends on their layout, and nothing in it calls back into C#.
- **A C ABI over modern C++, checked in every build** (decided 2026-10-28). The headers are C,
  the only thing P/Invoke calls; the code behind them is C++20 (`src/**/*.cpp`): each
  `extern "C"` function is a thin `noexcept` shim that checks its arguments, then calls C++ that
  takes references, `std::span` and `std::string_view`.
  - **Every function returns a `loum_status`**, values come back through out-parameters, and
    `Loum.Interop` turns anything but `LOUM_OK` into an exception. The checks run in Release too,
    where Flecs' asserts are compiled out: a dead entity, a size that isn't the component's, an
    id that isn't a component or a null pointer is refused, never undefined behaviour (which
    in lockstep would surface as a desync minutes later). They cost a few nanoseconds per
    single-entity call; queries iterate chunks with no per-entity check.
  - **Worlds are checked handles**, not pointers: a slot and a generation in a registry, so a
    freed, stale or made-up handle is `LOUM_BAD_WORLD` instead of a use after free.
  - **No pointer into Flecs' memory is returned**, except the chunk's pointers, which are the
    point of zero-copy iteration and live until their loop ends (decisions 183 and 185: the
    world is deferred meanwhile, and nothing in a chunk points into the iterator; C#'s `ref
    struct` chunks and `ChunkSet` enforce it); `get` copies into the caller's buffer. Strings
    and arrays cross as pointer + length.
  - **The compiler holds the line:** our sources build with `-Wall -Wextra -Wpedantic
    -Wconversion -Wsign-conversion -Wshadow -Wold-style-cast -Werror` (`/W4 /WX` on MSVC);
    Flecs gets neither these warnings nor coverage. The C++ runtime is linked statically, so the
    library ships alone. clang-tidy and clang-format hold the rest (see "Strict C++, checked
    twice"). Still to add: a `clang-asan` preset (ASan + UBSan) running the binding tests.
- **Kernels are pure functions over arrays**: blocks of component memory in, results out, no
  state of their own, no callbacks. They're easy to test in isolation and to replay from their
  inputs.
- **How the game loop reaches a kernel.** Gameplay never calls a kernel itself:
  1. a `Messy.Game` system **asks** a `Loum.Core` service, for example
     `sim.Navigation.RequestPath(worker, target)`, and the request is queued;
  2. the service's phase in `Loum.Core` (movement, for paths and avoidance) **drains the queue
     once per tick, sorted by `SimId`**, and hands the whole batch to a kernel wrapper in
     `Loum.Interop` (`Kernels.FindPaths(...)`, `Kernels.Avoid(...)`), which turns spans into
     pointers;
  3. **one P/Invoke per batch** (or per block for per-entity kernels like avoidance) reaches the
     kernel's export (`loum_path_*` in `loum_path.h`), which runs the C++ kernel;
  4. the kernel **writes its results in place** in the Flecs components (`Path`, `Velocity`,
     `Pos`), and the next C# systems read them as spans. Nothing is copied back.
  The engine, not the game, decides when and in which order a kernel runs, so the result is the
  same on every machine, and the queue keeps `Messy.Game` free of native calls. The kernel
  wrappers are `internal` to the `Loum` assembly, so `Messy.Game`, a separate assembly, can't
  call them: the compiler enforces it.

### Our Flecs binding: the `Loum.Ecs` namespace

A namespace of the `Loum` assembly, not a project of its own (decided 2026-10-26): the binding
and the engine always ship together, and one assembly is simpler. On the C++ side, the same name is
`namespace loum::ecs`, with the `loum_ecs_*` prefix on the C functions, since a C ABI has no
namespaces. Two analyzer rules keep what a separate assembly guaranteed: `Entity`'s raw Flecs id
is only accessible inside `Loum.Ecs`, and native imports only inside `Loum.Interop` (`unsafe`
inside both, since `Loum.Ecs` turns Flecs pointers into spans).

Chosen over Flecs.NET, which lags Flecs (4.0.4 against 4.1.6), has no Android natives, and calls
back into C# everywhere.

- **`net11`** (`net10` until decision 472), like the rest of the C# (decided 2026-10-26), so it can use `LibraryImport`
  (source-generated P/Invoke). P/Invoke into the native library only; **no delegate or function
  pointer crosses into native code**. That keeps the binding simple, NativeAOT-friendly, and
  ready for Unity's IL2CPP should Unity ever be a target. The trial's version targets
  `netstandard2.1` and works unchanged.
- **Only what we use:** worlds, components registered from C# structs (size and alignment),
  entities, pairs, prefabs and `IsA`, deletion policies (`ChildOf` for gameplay; see "Corner cases"), deferral,
  queries, lookups.
- **Typed and narrow for gameplay** (decided 2026-10-27). `Messy.Game` sees an `Entity` with no
  readable id, components named by type (`Get<T>`, `GetMut<T>`, `Has<T>`), relations by type,
  and structural changes only queued (`sim.Structure.Remove<Hungry>(unit)`, applied between
  systems). Everything raw is `internal` to the `Loum` assembly: `ulong` ids, immediate
  `Add`/`Remove`/`Set`/`Destruct`, deferral and pointers. `Loum.Core` uses it to build prefabs
  and apply queued changes; the compiler keeps everyone else out.
- **A `World` is a class holding the raw pointer** (decided 2026-10-28): `sealed class World :
  IDisposable`; `Dispose` frees the Flecs world, any later use throws `ObjectDisposedException`,
  and a world nobody disposed is freed by its finalizer, which reports the leak in debug
  builds. No `SafeHandle`, so native calls cost nothing extra. `Sim` owns its `World`;
  gameplay never creates or frees one.
- **Prefabs and bulk spawns** (decided 2026-10-28): a `GD.yaml` entry becomes a prefab
  (`loum_ecs_prefab_new`: tagged `EcsPrefab`, `(IsA, base)` for its `is`), and units are spawned
  in blocks: `loum_ecs_spawn(world, prefab, count, out, out_length)` creates `count` instances
  in one call (`ecs_bulk_init`) and writes their ids into the caller's `Span<Entity>`, ready
  for `Loum.Core` to hand out `SimId`s in order. Tested: a bulk spawn copies the chain's
  per-entity components into each instance like a single spawn does, and shared ones stay on
  the prefabs, read through the whole `is` chain; a later change to a prefab reaches shared
  data, never copied state.
- **Pair ids are built natively** (decided 2026-10-28): `loum_ecs_pair(world, first, second,
  out)` builds the id of (`NeedValue`, hunger) after checking both halves are live entities,
  neither a pair nor a wildcard. The bit layout of a pair is Flecs' and never copied into C#,
  so a Flecs upgrade can't make us build wrong ids silently. In C#, `world.Pair<T>(target)`
  returns the id, and `Set`/`Get`/`Has`/`Remove` take an optional target
  (`world.Set<NeedValue>(unit, hunger, value)`). Systems build their pair ids once and keep
  them; queries take the two halves as separate term fields anyway. Tested: a pair's
  `OnInstantiate` follows its first, so (`NeedValue`, hunger) is copied at spawn and
  (`NeedLimits`, hunger) is read from the prefab, like plain components.
- **An `Entity` is just its id** (decided 2026-10-28): `readonly struct Entity { internal
  readonly ulong Id; }`, 8 bytes, so components can hold one (`Digests.Waste`, a target) and
  saves write its `SimId`. Operations go through the world or the sim
  (`sim.Get<NeedValue>(unit, hunger)`), never through the entity itself. A short-lived
  `ref struct` (world + entity) for fluent code can come later without changing it.
- **Queries are types, written by a generator** (`Loum.Generators`):
  ```csharp
  [Write<NeedValue>("$need"), Read<NeedLimits>("$need")]
  readonly partial struct NeedsQuery;     // built once, when the system is registered: NeedsQuery.Build(world)

  foreach (var chunk in _needs)           // one chunk per table (and per value of $need)
  {
      Span<NeedValue> values = chunk.NeedValue;  // a written term: a span on Flecs memory
      NeedLimits limits = chunk.NeedLimits;      // a shared term: one value for the chunk
  }
  ```
  Each term is a named property, so a term the query didn't declare doesn't compile. `Write`
  gives a `Span<T>`, `Read` a `ReadOnlySpan<T>`. Whether a term is a span or one value comes from
  the component's declaration: `[SharedFixed]` and `[SharedState]` components live on prefabs
  (Flecs' `OnInstantiate: Inherit`) and are read as one value per chunk, never written from a
  query (`[Write<T>]` on one is a generator error); every other component is copied onto each
  instance at spawn (`OnInstantiate: Override`). A `$name` variable makes Flecs match several terms on the same
  target, and `chunk.<Name>` says which one this chunk holds. Iteration follows Flecs' tables, so
  a system whose result depends on order sorts by `SimId`. The compiler disposes the native
  iterator, even on `break` or an exception, and forbids keeping a chunk or its spans past the
  loop.
- **Five component marks, by who changes the value and where it lives** (decided 2026-10-30,
  decision 42; `[Fixed]` and `[SharedFixed]` were `[Trait]` and `[SharedTrait]` until decision 155):

  | | per unit (copied to each instance at spawn) | per prefab (one value, inherited) |
  |---|---|---|
  | from data, never changes | `[Fixed]` | `[SharedFixed]` |
  | changes during play | `[State]` | `[SharedState]` |

  plus `[Tag]`, presence only (a Flecs tag, size 0; a field is a generator error). `[Fixed]` and
  `[SharedFixed]` are read-only everywhere: `[Write<T>]` on one is a generator error. Modifiers
  never need to write them: the base stays in the trait, authored modifiers are `[SharedFixed]`
  on the prefab they're declared on (Flecs inheritance carries them down the `is` chain), a unit's
  own are `[State]`, and the effective value is computed from them (the stats system decides how).
  `[SharedState]` (a faction-wide upgrade, a faction or camp modifier) changes only through
  `world.SetShared(prefab, value)`, which refuses any other kind, so every unit of the prefab and
  of those below sees the change at once; never from a query, where one prefab value would be
  rewritten per unit, in iteration order. Both shared kinds live on prefabs only: `loum_ecs_set`
  refuses one on any other entity (`LOUM_NOT_A_PREFAB`), since a unit's own copy would stop
  following its prefab. **Saves store what play changed**: `[State]` per unit,
  `[SharedState]` per prefab; `[Fixed]` and `[SharedFixed]` come back from `GD.yaml`, so a data
  fix in a new version reaches existing saves. Ruled out: two marks (`[Component]`, `[Shared]`),
  where nothing stops a system writing data; and a single writable `[Shared]`, which would make
  every prefab value part of the save. Each mark is on an `unmanaged` struct; anything else is a
  generator error.
- **A query's targets are short strings, checked by the generator** (decided 2026-10-30, decision
  46): `"$need"` is a variable (one chunk per value, read back as `chunk.Need`), a bare `"food"` a
  fixed target, which becomes an `Entity` parameter of `Build` (`EatQuery.Build(world, food:
  content.Food)`), since data keys exist only once `GD.yaml` is loaded. Nothing stays a string at
  runtime. The generator checks each is an identifier and that a variable links two terms or more
  (a lone `$nede` is a typo). Ruled out: marker types per variable (more ceremony, the same
  checks), and no fixed targets (a native call per skipped chunk).
- **Four term attributes** (decided 2026-10-30, decision 47): `[Read<T>]`, `[Write<T>]`,
  `[With<T>]` (must match, no data read) and `[Without<T>]`, each with an optional target, plus
  `Optional = true` and `Name = "..."` on `Read` and `Write`. The component's mark decides what
  the chunk gives: a `Span` for a written `[State]`, a `ReadOnlySpan` for a read per-unit kind, a
  `ref readonly` value for a shared kind; an optional term adds `Has<Name>`. The generator refuses
  what decision 42 forbids (writing anything but `[State]`, reading a `[Tag]`, an unmarked
  component), a lone variable, more than 16 terms or 8 variables, two chunk members of one name
  (rename one with `Name`), a query with no term that must match, and a variable used only in
  optional or `Without` terms, which Flecs never binds (`LOUM1101` to `LOUM1110`). The generated
  code names its own parts `__loum...`, which no declared name may start with, so a target or
  variable never clashes with them; `world`, `Chunk`, `Count`, `Entities` and `object`'s members
  are taken, and two targets that would make the same parameter (`Food`, `food`) are an error.
  Ruled out: one attribute per access mode (six, repeating the target and name), and filters as
  named arguments of `Read` (a term reading nothing declared as `Read`).
- **A query is a `readonly partial struct`** (decided 2026-10-30, decision 48): the generator
  writes `Build(world, fixed targets)`, which makes the terms in declaration order, the loop and
  a typed chunk; the struct holds one reference to the binding's `Query`, so copies are the same
  query, freed with its world or by `Dispose`, and a default value throws a clear error (so does a
  default enumerator or chunk). It may not be file-local, a record struct or a ref struct (a
  system keeps it in a field). Generated
  code in a game's assembly builds through a hidden door, as components register (decision 43):
  `Query`, its loop and chunk, `QueryBuilder`, `QueryVar`, `Access` and `Source` are public with
  internal constructors, and `QueryRegistration.Start(world)` is the `[EditorBrowsable(Never)]`
  way in. Ruled out: a `sealed partial class` (an allocation and a `null` for no gain at startup)
  and a typed view on `Query` (dispatch to reach typed properties).
- **Components are registered by the generator:** one registration per assembly, from every
  struct with one of the five marks, with size, alignment and inherit-or-copy rule (the save
  schema and layout hash come with the save system). `Loum.Core` calls the engine's, then the
  game's, at startup.
- **Generated code registers through one hidden door** (decided 2026-10-30, decision 43):
  `World.Register<T>` stays internal; generated code in any assembly calls the public
  `Loum.Ecs.ComponentRegistration.Register<T>(world, kind)`, hidden from IntelliSense
  (`[EditorBrowsable(Never)]`), and an analyzer will forbid it in handwritten code. Each
  assembly referencing `Loum.Generators` gets `<AssemblyName>.LoumComponents.Register(World)`
  (`Messy.Game.LoumComponents`), registering its marked structs in order of full name, so ids
  don't depend on file order. A struct breaking a rule is a compile error on it (`LOUM1001` to
  `LOUM1006`: two marks, not unmanaged, a tag with fields, generic, not visible to its assembly, a
  `[Derived]` outside the engine) and is left out. Tags are Flecs tags (`component_new` with size 0), added with `World.Add<T>`
  (`loum_ecs_add` refuses an id that holds data). Ruled out: `InternalsVisibleTo` from `Loum` to
  each game (the engine would name its games) and a public `Register<T>` (unmarked types could be
  registered).
- **Generators are tested twice** (decided 2026-10-30, decision 41): behaviour tests in
  `Loum.Tests` run the generator on the test assembly itself and check its real output on real
  worlds; snapshot tests in `Loum/Tools/Loum.Generators.Tests` (Verify) run it on small sources
  and compare its code and diagnostics with the `.verified` files in `Snapshots/`, committed, so a
  change to generated code is a readable diff in review. A test whose output changed writes a
  `.received` file next to it (git-ignored): review it, then rename it to `.verified` to accept
  it. Ruled out: either kind alone.
- **A query reaches C as a plain array of terms** (decided 2026-10-28), written by the generator:
  ```c
  typedef struct loum_term {
      uint64_t first, second;   /* component, and pair target or 0 */
      int32_t second_var;       /* LOUM_NO_VAR, or the variable's index: $need */
      int32_t inout, oper, source;
  } loum_term;
  loum_status loum_ecs_query_new(loum_world, const loum_term* terms, int32_t count, uint64_t* out);
  ```
  Ids, not names: nothing to resolve at startup, nothing to misspell. The C side fills
  `ecs_query_desc_t`, so C# never depends on Flecs' structs. Variables are indexes (at most
  `LOUM_MAX_VARS`, 8), named `v0`..`v7` on the native side, so no string crosses and they exist in
  Release too; `loum_ecs_query_str` prints a query in Flecs' query language for debugging.
- **C# builds queries with a typed builder** (decided 2026-10-28):
  `var b = world.Query(); var need = b.Var(); b.With<NeedValue>(need).With<NeedLimits>(need).Build()`.
  `With` takes a plain component, a fixed target or a variable, plus an `Access` (read, write,
  both) and a `Source` (`Default`: the entity or up its `is` chain for shared components;
  `Self`); `Optional` and `Without` complete it. Flecs' string query language was ruled out:
  it finds components by name, and names exist in dev builds only. The generators (b) emit
  these same calls from a system's declaration, so the builder is the one way queries are made.
- **A query is an entity of its world** (decided 2026-10-28): `loum_ecs_query_new` attaches the
  query to a new entity and returns its id. Every call checks it like any entity, alive and
  holding a query, else `LOUM_NOT_A_QUERY`; freeing the world frees its queries, and
  `loum_ecs_query_free` deletes the entity. No second registry, no raw `ecs_query_t*` across the
  boundary. Queries are cached (`EcsQueryCacheAuto`): systems build theirs once and run them
  every tick. Tested: a variable matches the same need in both terms, limits on the prefab
  match (and `Source.Self` doesn't), the prefab itself never does, and a freed query or a bad
  term is refused.
- **One native call per chunk** (decided 2026-10-28): `loum_ecs_iter_next` fills a `loum_chunk`
  (row count, entities, one pointer per term, `set_mask`, `self_mask`, the value of each
  variable; 216 bytes, kept in the C# `Query` object), and the generated properties read it with
  no further call. `LOUM_MAX_TERMS` (16) and `LOUM_MAX_VARS` (8) are checked by the generator. A
  term whose `self_mask` bit says owned (a per-unit component read with `Shared`) throws instead
  of reading row 0. Until the generators exist, `chunk.Field<T>(term)` (a span, owned terms) and
  `chunk.Shared<T>(term)` (one value) read it by term index, checking the term's component, and
  `chunk.Var(need)` gives a variable's value.
- **A query runs one loop at a time, kept natively** (decided 2026-10-30): the running Flecs
  iterator lives in the world's native context (`Iterations`, the world's Flecs `ctx`), one per
  query, so C# still holds only the query's id: `loum_ecs_iter_begin`, `_next`, `_end`. A second
  loop over a query inside its own loop is `LOUM_QUERY_BUSY`, `next` or `end` without a running
  loop `LOUM_NOT_ITERATING`; loops over different queries nest. Ruled out: iterator handles in a
  second registry (nesting one query in itself, which systems don't need, for a second set of
  lifetimes) and a buffer on C#'s stack holding `ecs_iter_t` (C# would hold Flecs' memory, and a
  copy of it would corrupt the loop silently). The C# enumerator begins on the first `MoveNext`
  and ends in `Dispose`, so `break` and exceptions end the loop; freeing the query or its world
  inside the loop ends it first.
- **Native state is reached through a callable, never a returned pointer** (decided 2026-10-30):
  the running loops live in a generic `FixedTable<Key, T>` (`Loum/Native/src/ecs/fixed_table.hpp`)
  whose entries are only reached by `with(key, missing, fn)`, `add`, `remove` and `clear`: each
  hands the entry to the callable as a reference for the length of the call, so nothing that
  points to it is ever returned, checked for null or kept. The lambdas are template parameters,
  inlined, with no `std::function`. Ruled out: `Iterations` doing all the work with no access at
  all (stricter, but not reusable for the next kind of per-world state), and returning
  `std::optional<std::reference_wrapper<T>>` (the same handle as a pointer, only wordier).
- **An entity a query uses can't be deleted** (decided 2026-10-30, decision 35): each world
  counts how many live queries use each entity, a term's component or fixed target
  (`QueryUses` in `world_state.hpp`), counted in `query_new` and released in `query_free`, both
  at startup where allocating is fine. `loum_ecs_entity_delete` of a used entity is
  `LOUM_IN_USE`, in every build: Flecs refuses it only in Debug (its delete lock is compiled out
  in Release), and the query would keep a dead id. Deleting a query's own entity frees the query.
  Ruled out: forbidding deleting components and data entities at all, which hot reload will need.
- **A world is lent for one call, never returned** (decided 2026-10-30, decision 36): the
  registry's `find` is private; `registry().with(handle, [&](ecs_world_t&, WorldState&) {...})`
  lends the world and our state for it (the loops and the query uses, kept together as the
  world's Flecs context) for the length of the call, and `with_query` does the same for a query.
  Every `extern "C"` function is `with_world(handle, ...)`, which also runs `boundary`. A world
  is used from one thread at a time: the registry's atomics make a stale handle detectable, not
  a destroy on another thread safe.
- **What a loop deleted is no component until the loop ends** (decided 2026-10-30, decision 37):
  a delete inside a loop waits for the last loop to end (decision 29), so Flecs still finds the
  entity alive; used as a component id or a pair target meanwhile, Flecs would queue an add after
  the delete and crash applying it (Release segfaults). Each world keeps the deletes made while
  loops run in a sorted list reserved with it (`loum_ecs_world_new`'s `max_pending_deletes`, 1024
  by default, up to 65536; C# `new World(maxPendingDeletes: ...)`), emptied when the last loop
  ends. `set`, `get`, `has`, `add`, `remove` and `pair` refuse such an entity with
  `LOUM_DEAD_ENTITY`; the check is a binary search, only while loops run. `IsAlive`
  keeps decision 29's meaning, alive until the loop ends, and a set on the deleted entity itself
  stays allowed (Flecs drops it). One delete past the list is `LOUM_ITERATING`: delete after the
  loop. Ruled out: making a deleted entity read as dead at once everywhere (reverses part of
  decision 29) and refusing deletes inside loops (each system would keep a command buffer).
- **Components are capped** (decided 2026-10-30, decision 38): at most `LOUM_MAX_COMPONENT_SIZE`
  (64 KiB), far above any real component, so a wrong size can't make Flecs make allocations it
  doesn't check, and `LOUM_MAX_COMPONENT_ALIGNMENT` 16: Flecs allocates its columns by size only,
  so it can promise no more than `malloc` does (`max_align_t`). 64, the first cap chosen, came back
  misaligned in the review's probes; a test checks 16 on real chunks.
- **A query has at least one And term** (2026-10-30, found by the sixth review): with only
  `Without` and `Optional` terms it would match every entity with no component, Flecs' own
  included, in the table `entity_new` grows at once even during a loop, under a running chunk.
  `query_new` refuses it (`LOUM_BAD_ARGUMENT`). Nor is a prefab a term's component (the seventh):
  Flecs locks the ids a query uses, and the next spawn of that prefab aborted the debug library; a
  prefab as a pair's target stays allowed. The seventh pass also checked, by reading Flecs and
  under ASan and UBSan, that nothing allowed during a loop moves memory a running chunk points
  into.
- **A query is never a component id or pair half** (2026-10-30): like a term (decision 35's
  review), so a query freed while loops run, whose entity lingers until they end, can't be used
  as a pair target, which Flecs would abort on, or bring back alive in Release.
- **What the first review found** (2026-10-30): beyond decisions 35 and 36, the `cpp-reviewer`'s
  first pass found three calls that crashed or corrupted Flecs, now refused in every build: a
  made-up id with a flag bit (Flecs' `ecs_id_is_valid` aborts on it, in Release too: ids are now
  checked by `is_data_id` before any Flecs call), Flecs' own entities (anything under its `flecs`
  scope is now never reached: `is_ours`), and names Flecs resolves to an existing entity ("*",
  "#123", a name in use: now `LOUM_BAD_ARGUMENT` or `LOUM_ALREADY_EXISTS`). Tested in
  `NativeGuardsTests`. The second and third passes closed what those fixes left open: deleting a
  scope cascades to what's under it (since gone with scopes, decision 44; a query's uses then included every scope above them, recorded
  when the query is made, so a delete is one lookup), a name under a prefab, a component or Flecs'
  scope, Flecs' path escapes (names are now an allow-list: ASCII letters, digits, `_`, `-`), a
  query as another query's term, and a freed query that stayed findable until the loops ended.
  They also found that every test run loaded the Release native library, so Flecs' asserts had
  never run under the tests: CI now also runs the tests against the debug one (rule T2).
- **Strict C++, checked twice** (decided 2026-10-30, decisions 33 and 34): the rules of
  `loum_native` are written down once, with ids, in `Loum/Native/CppRules.md`, and two things
  check them:
  - **clang-tidy**, every family on (`bugprone`, `cert`, `clang-analyzer`, `concurrency`,
    `cppcoreguidelines`, `misc`, `modernize`, `performance`, `portability`, `readability`) as
    errors, run by CMake on our sources while they compile, so `dotnet build` fails on a finding
    like on a warning (`.clang-tidy`). It includes the strictest style checks: trailing return
    types, braces everywhere, long names, include-what-you-use, our naming convention. Three
    checks are off, each with its reason in the file: swappable parameters (the C ABI's shape)
    and the two index checks, whose only fix, `.at()`, throws in `noexcept` code; rule I1 (every
    runtime index checked in the same function) replaces them.
  - **The `cpp-reviewer` agent** (`.claude/agents/cpp-reviewer.md`), for what needs judgment:
    ownership, lifetime, Flecs call states, the ABI's promises. It reads `CppRules.md`, reviews
    the native changes and reports by rule id, without editing. Claude Code runs it after any
    native change; anyone can ask for it.
  Layout is `clang-format`'s (`.clang-format`, the existing style: 4 spaces, 120 columns, short
  blocks on one line), applied by `dotnet run --file Loum/Tools/Format/Format.cs` and checked by
  CI (`-- --check`); CLion and Rider read the same file. Both tools come from the pinned LLVM
  (`Toolchain.props`), never from `PATH`, so everyone gets the same findings and layout. clang-tidy runs on Linux only (2026-10-30): on Windows it read llvm-mingw's libc++ and MinGW
  headers and raised findings inside the library's own templates (`cert-err58-cpp` in
  `invoke.h`) and a parse error the reference toolchain doesn't, so the Windows build skips it
  with a note, and the Linux build and CI job enforce it for everyone. It had still caught one real
  defect there, `PendingDeletes::add` able to throw from `vector::insert` inside `noexcept`,
  since rewritten to shift values within slots sized once. A rule is broken only on purpose, with a comment naming it and a
  `NOLINT(check)`. `const` is a rule too (S6, 2026-10-30): tidy checks locals, pointees, member
  functions and pointer parameters; the reviewer checks reference parameters and the C headers,
  which tidy can't see. Ruled out: the agent alone (nothing enforced), clang-tidy alone (blind to
  ownership and lifetime), and a lighter tidy profile without the style checks.
- **CLion's settings are shared, with one path for the tools on every OS** (decided 2026-10-30,
  decision 39): `Loum/Native/.idea/codeStyles`, `inspectionProfiles` and `editor.xml` are
  committed (the rest of `.idea` stays personal): Clang-Format with the pinned clang-format, and
  CLion's own "Unused include directive" off (it calls an include unused when what it provides
  arrives through other headers, against clang-tidy's include-what-you-use). The formatter's path
  must be the same for everyone, or a Windows developer fixing it for Windows breaks it for Linux:
  `dotnet build` makes `Loum/Native/.tools/bin` (git-ignored) hold `clang-format.exe` and
  `clang-tidy.exe` for the pinned toolchain, links on Linux (which ignores the extension), a
  junction to the toolchain's `bin` on Windows (its tools load their DLLs from there), and the
  shared setting says `$PROJECT_DIR$/.tools/bin/clang-format.exe`. The `ide-*` presets name the
  pinned CMake (`cmakeExecutable`), so CLion needs none of its own. Left per machine: the
  enabled CMake profiles and CLion's app-wide clang-tidy path. Ruled out: sharing the engine
  with CLion's bundled clang-format (a newer LLVM, which lays some code out differently from CI's
  check) and keeping a Linux path that Windows developers mustn't commit.
- **Statuses are typed inside, fixed-width at the boundary** (decided 2026-10-30): the C header
  declares `typedef int32_t loum_status` and the values as enum constants (`enum { LOUM_OK = 0,
  ... }`): a C enum's size is up to the compiler (`-fshort-enums` makes it one byte), so the type
  stays an exact 32 bits, while the names are compiler constants, not preprocessor text. The C++
  code uses its own `enum class loum::Status : std::int32_t` (`src/status.hpp`), each value
  defined as its C constant, so the compiler refuses `return 5;` or a status mixed with a count.
  Every `extern "C"` function's body runs in `boundary([&]() -> Status { ... })`, the one place
  that converts to `loum_status`; it also turns an escaping exception into `LOUM_OUT_OF_MEMORY` or
  `LOUM_FAILED`, so none ever reaches C#. Ruled out: plain macros (no scope, no type) and enum
  constants alone (the C++ code would still return bare integers).
- **Loop slots are reserved with the world** (decided 2026-10-30): `loum_ecs_world_new(max_loops,
  &world)` reserves `max_loops` slots (1 to `LOUM_MAX_LOOPS`, 256; 0 for `LOUM_DEFAULT_LOOPS`,
  16; C# `new World(maxLoops: 16)`), in one allocation alongside the world's own. A loop then
  never allocates: a slot holds the `ecs_iter_t` (368 bytes), which never moves while it runs, and
  Flecs' scratch memory comes from its per-world stack allocator. One loop more than
  `max_loops` is `LOUM_TOO_MANY_LOOPS`. Finding a loop scans the slots in order, which is faster
  than a map at this size and deterministic. Ruled out: a slot allocated per query at
  `query_new` (memory for every query, and still a lookup by id), a map that reuses idle entries
  (still allocates on a query's first loop), and a compile-time count (a rebuild to change it,
  the same for every world). The state can't live on a stack: between `iter_next` calls control
  is back in C#, so no native frame survives, and holding it in C# was ruled out above.
- **While a loop runs, structural changes wait for it** (decided 2026-10-30): `iter_begin` defers
  the world (`ecs_defer_begin`), as Flecs' own systems run. Values an entity already has are
  written at once, even through `Set` (Flecs writes them in place while deferred); adds, removes
  and deletes are queued and apply in order when the last loop ends, so `Has` and `IsAlive`
  inside the loop still see the old state. Spawning (Flecs' bulk spawn can't be deferred) and
  creating components, prefabs or queries are `LOUM_ITERATING`: they happen after the loop or at
  startup. Ruled out: refusing every structural change during a loop, which would make each
  system keep its own command buffer.
- **Names exist in dev builds only** (decided 2026-10-28): components, prefabs and data keys
  get a Flecs name built from their path (`Messy::Game::NeedValue`, `units::goblin`, `hunger`)
  when `LOUM_NAMES` is defined (every configuration but `Release` and Godot's `ExportRelease`),
  and are anonymous otherwise; `loum_ecs_component_new` takes `NULL` for no name. This is safe
  because **nothing ever finds an entity by its name**: the C API has no lookup by name, so
  names can't change behaviour, checksums or saves. Run-time entities (units, items) are never
  named. Later, the generator can write an id → name table beside a release build, to read
  its logs.
- **Names are flat** (decided 2026-10-30, decision 44): `Messy::Game::NeedValue` is one name on
  one root entity, never a path. Flecs splits names on its separator, `.` by default, which our
  names never hold (they're an allow-list), so no scope entity is made for `Messy` or `units`.
  Scopes kept causing trouble: a component or a tag under one, or one used in a query or a pair,
  became a Flecs module and Singleton and the debug library aborted; deleting a scope cascaded to
  what's under it. With flat names none of that exists, so the checks that guarded it went too
  (plain scopes, the ancestors in `QueryUses` and in pending deletes). The explorer shows the same
  names. Ruled out: keeping scopes and refusing them everywhere (each new feature touching names
  would need checking again).
- **A prefab keeps its list of per-unit components once it has spawned** (decided 2026-10-30,
  decision 45): Flecs caches how it builds an instance of a prefab, with the components the prefab
  had at its first spawn, so a `[Fixed]` or `[State]` added to it later silently never reaches
  later instances. Deriving a prefab goes through the same cache, so the first spawn or the first
  prefab derived from it marks the prefab and every base above it (an internal tag, under Flecs'
  scope and never inherited); after that, adding a new per-unit component to it or removing one it
  has is `LOUM_ALREADY_SPAWNED` (re-adding what it has, or removing what it lacks, changes nothing
  and is allowed). Changing a value it already has stays allowed (later spawns copy
  the new value), and shared components change freely. Prefabs are built from `GD.yaml` before
  anything spawns, so the normal flow never meets it; a hot reload or an upgrade that adds a
  per-unit component to a prefab does, and gets the error instead of units silently missing it.
  Ruled out: documenting the rule only (the mistake would stay silent).
- **Flecs rules from the trials:** no `.` in entity names (Flecs reads it as a path separator);
  Flecs ids are never used for ordering or saves (`SimId` is); Flecs' own JSON is for debugging
  only, saves use our format; no Flecs systems or observers, since our systems run their queries
  themselves, in a fixed order.
- **`Loum.Interop` is the only door to `loum_native`** (decided 2026-10-28). The library holds
  the Flecs layer and every kernel, so loading it isn't the binding's job: `Loum.Ecs` and the
  kernel APIs (`Loum.Map`...) both call `Loum.Interop`, which holds every `[LibraryImport]`
  (`internal`, one partial `Native` file per C header), the span-to-pointer wrappers, and the
  single resolver (.NET allows one per assembly). The resolver looks in `LOUM_NATIVE_DIR`
  (coverage, a debug build of the library), then the directory the host set
  (`LoumNative.SetDirectory`, before the first world), then .NET's default probing (tests, the
  CLI). On the first load it checks `loum_abi_version()` (one version for the whole library,
  in `loum_native.h`) against the C# constant, so a stale library fails with a clear message.
  Godot passes its directory, since it only resolves native libraries listed in `deps.json` and
  `Assembly.Location` is empty; Unity uses the Plugins import settings.

### Engine and Game

- `Loum.Core` runs the data language and the world: tick, `SimId`, RNG, the word registry, `is`
  chains as Flecs prefabs, stats and `modifiers`, events, effects (`add`, `kill`, `drop`),
  conditions, states, `while`, the grid, pathfinding and steering (through the kernels), `aura`,
  `mobile`, `destructible`, save/load, the checksum, and the presenter contract (commands, events,
  snapshot, channels).
- `Messy.Game` holds the rules only Messy needs: the colony traits (`needs`, `restores`,
  `edible`, `digests`, `storage`, `carrier`, harvesting, `workplace`, `producer`, `use`,
  construction, `slots`, `respawn`, `unlocks`, `lucky_*`), the unit AI, the director and
  requests, recruitment and relations, the camp layout rules, and Messy's command and event
  kinds.
- `Loum.Core` never references `Messy.Game`. `Messy.Game` plugs in through registration
  points: systems in order, trait words, effects, conditions, event and command kinds, channels.
- **The tick core first** (decided 2026-10-31, decision 61). `Loum.Core` starts as the smallest
  piece the rest plugs into: `Sim` owns the world (the game's components registered first),
  counts ticks and runs `Step()`; systems run in order; `SimRandom` gives each system its own
  stream. Next slices, each decided on its own: loading `GD.yaml` into prefabs, the needs system,
  commands with events and the snapshot, save and load.
- **A system is a plain class** (decided 2026-10-31, decision 62). It builds its queries in its
  constructor from a `SystemSetup` (the world, its random stream) and runs once per tick in
  `Run(in Tick)`; the game adds systems with `sim.Add(setup => new NeedsSystem(setup))`, before
  the first `Step`, and the order of the `Add` calls is the order they run, the same on every
  machine. A system holds only what it built at setup (queries, ids, its stream). Each stream is
  seeded from the sim's seed and the system's type (hashed once, at setup: no strings at run
  time), so adding a system never shifts another's rolls; so each system type is added once, as
  its own concrete non-generic type (an interface would give several systems one stream, a
  generic type's name carries assembly versions). Renaming a system type reseeds its stream. Generated systems and delegates were
  set aside: more magic between the code and what runs, or state hidden in closures.
- **Pure.DI wires the game, with a boundary around the sim** (decided 2026-10-31, decision
  64). Each program (the game, the headless runner, the tools) has a Pure.DI composition root:
  a source generator writes the wiring as plain `new` calls at build time, so a missing or
  circular dependency is a build error, and there's no reflection to behave differently in
  .NET, Godot or Unity. It wires the game's services freely (sounds, UI, input, presenters,
  saves) and builds the systems too: their constructor dependencies come from the composition,
  and the generated factories go to `sim.Add`, so a system is still its own concrete type
  (decision 62). A system receives only sim-safe things: its `SystemSetup`, read-only game
  definitions and other sim services, never a sound, UI or presentation service; it talks to
  those through presentation events. The build enforces the boundary through project references
  (decision 65): `Messy.Game` holds a sim-only composition (the systems and sim services), and
  the game-side services live in their own project (a future `Messy.Presentation`) with the
  main composition, which takes the sim composition's factories to fill `sim.Add`. `Messy.Game`
  never references that project, so a system can't even name a sound service: the compiler
  refuses it, no analyzer needed. One shared composition checked by an analyzer rule was set
  aside (a rule to write and keep), and so was a convention checked only in review. Pure.DI
  arrives with the first real system, the needs system (decision 66), so the sim composition is
  built and tested around real code, how a system gets its `SystemSetup` at `sim.Add` included;
  plumbing alone, ahead of it, was set aside. Reflex was the starting
  wish but is Unity-only; Microsoft.Extensions.DependencyInjection and DryIoc were set aside
  (they check the wiring at run time), and so was a container inside the sim that systems
  resolve from (hidden dependencies, lookups at run time).
- **Logging: the standard `ILogger`, ZLogger behind it** (decided 2026-10-31, decision 67).
  Loum and `Messy.Game` reference only `Microsoft.Extensions.Logging.Abstractions`; each
  program's composition root picks ZLogger and where it writes (console, file, the engine's
  log). A system gets an `ILogger<T>` through the sim composition: a logger only writes out, so
  it's sim-safe, and logging never changes the sim's state. The allocation guards (decision 49)
  run with logging on, so a log call in a tick must stay zero-allocation (ZLogger's interpolated
  logs are) or the test fails. It arrives with the needs system, as Pure.DI does. No logging in
  the sim (diagnostic events only) was set aside as heavy for a simple trace, and so was a Loum
  logging interface wrapping ZLogger (a wrapper over what is already the .NET standard).
- **The needs slice goes in three reviewed steps** (decided 2026-11-02, decision 136), each
  committed after review and a green CI, as the loading slice and the bake did (decisions 86 and
  118): n1, `SimId`, the stable id `Loum.Core` gives every spawned entity in spawn order (a
  `[State]`, the sim's counter), which saves, sorts (D5, D6) and the decay's phase need; n2, the
  `NeedsSystem`: decay by "Rates are continuous" with `phase = SimId % every`, clamped to
  `NeedLimits` each tick, exact over `every` ticks, zero allocations per tick, benchmarked 1k to
  1M; n3, the wiring: `Messy.Game`'s sim composition (Pure.DI, decision 64) builds the system and
  fills `sim.Add`, its `ILogger` from ZLogger picked by `Messy/Cli` (decision 67), and a first
  `run` command running a start headless for N ticks. States, `restores` and requests come after,
  each a slice of its own. Two steps (what an id is and how a need moves in one review) and no
  `SimId` yet (a phase of 0 crosses every threshold together; a spawn index is a `SimId` with no
  save or sort story) were set aside.
- **ZLinq instead of LINQ, everywhere** (decided 2026-11-02, decision 137). Cysharp's ZLinq runs
  LINQ over struct enumerators, spans included, without allocating, so the same query style
  works in a tick as in the loader. It replaces `System.Linq`; how (drop-in or explicit, what a
  Roslyn component does, how a stray `System.Linq` is caught) is decided with its step. It changes
  no ordering rule: no `Dictionary` or `HashSet` iterated in the sim (D2), every sort breaking its
  ties (D5).
- **ZLinq written out, `System.Linq.Enumerable` banned** (decided 2026-11-02, decision 138). A
  query says it's ZLinq: `chunk.NeedValue.AsValueEnumerable().Count(n => n.Value < 2_000)`; one
  that has to be an `IEnumerable<T>` (an API taking one) ends in `.ToArray()`, and a joined string
  uses `JoinToString`. BannedApiAnalyzers bans `System.Linq.Enumerable` and
  `System.Linq.ImmutableArrayExtensions` (an `ImmutableArray`'s own LINQ, which Roslyn's APIs
  return), so a forgotten `.AsValueEnumerable()` is a build error at its line. Plain C#, no generator: a reader, Rider and
  a review see which LINQ a line is on (a ZLinq query is a struct, not an `IEnumerable<T>`). The
  Roslyn components (generators and analyzers, `netstandard2.0`, loaded inside the compiler, where
  a package dependency would have to ship inside the analyzer) and `HeaderConstants.cs` (MSBuild's
  inline task) keep `System.Linq`, said beside their exemption. It lands as its own step before
  n1. ZLinq's drop-in generator (plain LINQ syntax routed to ZLinq by which extension method C#
  picks: a generator and a precedence rule to debug, and no sign on the line) and drop-in without
  the ban (a call on an `IEnumerable<T>` quietly staying on `System.Linq`) were set aside.
- **`SimId` is a `long`, a component, counted by the sim from 1, never reused** (decided
  2026-11-02, decision 139). `readonly record struct SimId(long Value) : IComparable<SimId>` in
  `Loum.Core`, a `[State]` on every entity the sim spawns (the start's units now; buildings,
  items, waste later); prefabs and keys are data and have none. Only the sim makes one (its
  constructor is internal) and writes it; a system reads it, and a query that would write it is
  to be refused with the query generator's S3 rule. The `Sim` holds the next one,
  from 1 (`default`, 0, is none), never reused: a `long` lasts 290,000 years at a million spawns
  a second, and saves will hold the counter. A component, so state stays in Flecs (S1) and a
  query reads it beside `NeedValue` (the decay's phase); comparable, so a sort by it (D5) is a
  plain sort. Why not the Flecs id (D6): Flecs recycles ids, so they stop following spawn order;
  its own entities shift them, dev builds' names adding scope entities release builds don't
  have; an update may renumber them; and a save loads into a new world, which needs an id of its
  own to map. An `int` (2.1 billion spawns reachable, and widening it breaks saves) and a C# table
  from `Entity` to `SimId` (state outside the components, a lookup for every phase, kept in step
  with every destroy) were set aside.
- **A spawn writes its `SimId`s in the same native call** (decided 2026-11-02, decision 140).
  `loum_ecs_spawn` takes one column of starting values (a component, its size, `count` values),
  which `ecs_bulk_init` puts in each instance as it creates it (`ids[1]`, `data[1]`), checked as
  `loum_ecs_set` checks a value; `Loum.Core` fills it with the next `count` ids from the sim's
  counter. One call per batch as before, and no instance moved to another table afterwards. The
  same column is what a start will use to give each spawn its own values (a position, an owner:
  the open map-layout item). A `World.Set` per unit after the spawn (each a table move: a
  million at a 1M spawn) and a `SimId` on the prefab rewritten per instance (a call per unit
  still, and an id on data that has none) were set aside.
- **Finding an entity by its `SimId` comes with its first user, as a dense array** (decided
  2026-11-02, decision 141). Commands from the presenter and loading a save need it; neither
  exists yet, and n1 only hands ids out. When they come, it's an array indexed by `SimId - 1`
  (ids are dense: 1, 2, 3...): one read, no hash, no native call, 8 bytes per entity ever
  spawned, pageable or compacted at a save. It isn't a second copy of Flecs' entity index: that
  maps a Flecs id to its table and row, and every `World` call already uses it; this maps our
  stable id to Flecs' handle, which exists only because Flecs ids aren't stable (decision 139).
  Making Flecs ids themselves stable (`ecs_set_entity_range`, `ecs_make_alive`: our determinism
  resting on how bulk spawns and recycling treat the range, Flecs' index growing with every id
  ever spawned, its 32-bit ceiling) was set aside, and so were a `Dictionary` now (no caller,
  five times the memory, a destroy rule guessed) and a scan of the `SimId` columns (O(n) a
  lookup).
- **A value with limits is a `Bounded`, which keeps itself in range** (decided 2026-11-02,
  decision 142). `Loum.Values` holds one type for every stat with limits (needs now; health,
  morale later): `Bounded`, whose `Value` has no public setter and changes only through
  `Change(delta, in Limits)` (since decision 150, `Change(delta)` on the chunk's view, against the
  unit's own effective limits), clamped with `Math.Min`/`Math.Max` (no throw path in a tick, the
  data check keeping `Min <= Max`); and `Limits(Min, Max, Decay)`, shared on the prefab. Messy's
  needs are pairs of them, `(Bounded, hunger)` and `(Limits, hunger)`. No code can leave a value
  out of range, whoever writes it (the decay, a bed's `restores`, an effect, eating), so a state
  reading between two systems never sees one: "values clamp each tick" becomes "a value is always
  within its limits", as SoftwareBrewer's `MinMaxProp` clamped on every set, in a span. Only the
  needs system clamping, once a tick (a value out of range between writers), and a helper every
  writer is asked to call (a convention only review holds) were set aside.
- **The decay runs division-free, in SIMD** (decided 2026-11-02, decision 143). "Rates are
  continuous" is computed as `q + ((c + s) mod e < r ? 1 : 0)`: `q`, `r` the rate's quotient and
  remainder, `c = r·t mod e` once per chunk per tick, `s = r·(SimId mod e) mod e` the unit's
  phase offset, kept in its `Bounded` (written at spawn); the same decrements, exactly. (With a
  rate per unit, decision 145, `c + s` becomes a running remainder per unit, the same decrements.) A tick is
  then adds, compares and min/max, four units per AVX instruction. Measured, one need at 1M units
  (Ryzen 9 7950X, Release): the formula with its two 64-bit divisions 2.52 ms, the offset
  branch-free 1.38 ms, the offset in SIMD 0.18 ms; six needs, about 15 ms against 1.1 ms of a
  50 ms tick. Performance follows robustness by default: the layout that allows the fast path is
  chosen before saves exist (a field added later is a migration), the loop body can change any
  time. The formula as written (the divisions on every unit, every tick) and the offset without
  SIMD were set aside.
- **The SIMD decay reads memory directly, in the audited file** (decided 2026-11-02, decision
  144; replaced by decision 150: split columns, portable SIMD, no `unsafe`). The kernel takes one `Span<Bounded>` (the phase is inside; with decision 145, also the
  chunk's `ReadOnlySpan<Effective>`, its length checked equal once per chunk), computes its bound once from that length, and runs `Vector256.LoadUnsafe` /
  `StoreUnsafe` with no check per load, the tail a scalar loop with the same math: 0.17 ms per need
  at 1M units against 0.30 bounds-checked. Turning the chunk's `Span<Bounded>` into longs is a
  reinterpretation either way, which A3 keeps in one audited place, so the kernel sits there,
  `UnsafeSurfaceTests` allowing it by name, under the same guards as `ChunkMemory.cs`: a test of
  `Bounded`'s layout (its size and field offsets, so a new field can't silently change the stride),
  the kernel against the scalar version on every length from 0 to 9 and random rates, and
  review. What's left to fail is a later edit of that one file, which those tests watch. SIMD
  bounds-checked on every load (it needs the same reinterpretation, for a check the tests already
  make) and a C++ kernel (a struct twin and an ABI function for code C# runs well, and a team that
  writes C#; the path if a profile ever shows the decay hot, by "Moving to native") were set aside.
- **Every modifiable stat has an effective value per unit, recomputed only when a modifier
  changes** (decided 2026-11-02, decision 145). Modifiers are everywhere and come and go at any
  time: on a unit (a trait, an illness), on any prefab of its chain (a faction's research, a
  family trait), from the world (an aura, the weather). Each stat a system reads per tick is a
  derived per-unit component, `(Effective, hunger)` (`Q`, `R`, `Every`, `Min`, `Max` for a need):
  the base from the data (decision 42's `[SharedFixed]`, `Limits` on the prefab) stacked with
  every modifier by the `GD.yaml` rule, `(base + Σflat) × (100 + Σpercent) / 100`, a rate kept as
  an exact fraction (`amount × (100 + p)` over `every × 100`, no rounding). A modifier service,
  which effects call, adds and removes modifiers: on a unit into its `[State]` sum, on a prefab
  into the sum kept on it and every prefab below (Flecs inheritance gives the nearest value, not
  a sum), and marks the units concerned; timed ones go in a queue by tick that an expiry system
  pops. A stats system recomputes the marked units in one batch, at spawn too, and nothing on
  other ticks; the needs system reads only `Effective` and writes `Bounded`, one SIMD path that
  knows nothing about modifiers. `Effective` isn't saved: a load recomputes it, so a data fix
  still reaches saves. With a rate per lane, decision 143's chunk-wide `c` becomes a running
  remainder in `Bounded` (`Value`, `Acc`): `Acc += R`, and past `Every` it loses `Every` and the
  unit one more point; the same decrements, division-free; the phase is `Acc`'s first value, from
  `SimId`, and a rate change rescales it once (`Acc × new Every / old Every`), except from a
  period of 1, a whole rate's (0 among them), whose remainder is always 0: there the phase is
  taken again, else identical units would leave it in step for good. Measured at 1M
  units: 1.1 ms per need against 0.18 ms for one shared rate (memory-bound, 56 bytes a unit
  against 16), identical results for equal rates; narrower fields can come later behind the same
  tests. Sketched in the needs slice's notes, to settle in their own questions: how a unit is
  marked (a tag moves it between tables, a bitset by `SimId` doesn't), how a prefab's sum is kept
  down the chain, which stats are modifiable. Set aside: the rate on the prefab only (no unit
  could differ, against decision 42); two levels, effective per prefab plus per unit for units
  with their own modifiers (with modifiers everywhere, many units leave the fast path, a timed
  buff moves a unit between tables twice, and every stat gets two paths and two invalidations);
  and computing base plus modifiers in each system every tick (every tick pays for every
  modifier, chain lookups included).
- **A unit is marked for recompute by a byte of its own** (decided 2026-11-02, decision 146).
  `[State] StatsDirty { bool Value }`, a column of its own (one byte a unit, not a field of
  `Effective`, whose 48-byte stride would make the scan read the whole component), is `true` on
  every prefab, so each instance starts marked whatever spawned it, and a load does too
  (`Effective` isn't saved). The modifier service marks by setting the byte and counting; the
  stats system returns at once when the count is 0 (most ticks), otherwise makes one pass over the
  bytes, recomputes the units marked (the first time and after a period of 1: `Acc` from
  `SimId`'s phase; after another: rescaled)
  and clears them. Marking every goblin for a faction's research is one pass writing bytes; no
  unit changes table. Set aside: a Flecs tag (a unit moves tables when marked and again when
  cleared, every component copied: 2M row moves for 1M goblins, and tables split for no gameplay
  reason) and a bitset by `SimId` (state outside Flecs against rule 1 of "Moving to native",
  needing decision 141's lookup array, and a bitset out of step leaves a unit never recomputed,
  silently).
- **n2 splits in two, n2 and n2b** (decided 2026-11-02, decision 147), since decisions 145 and
  146 grew it. n2: `Bounded` (`Value`, `Acc`), `Effective` and `StatsDirty` in place of
  `NeedValue` and `NeedLimits`; the stats system, recomputing the marked units from the base
  (the phase the first time); the needs system with its SIMD kernel in the audited file, with the
  layout, oracle, allocation and 1k-to-1M benchmark tests. n2b, before n3: the modifier service
  (a unit's and a prefab's modifiers, the sums down the chain, marking), timed modifiers and the
  expiry system, after their own questions (how a prefab's sum is kept, which stats are
  modifiable). Each step reviewed and committed after a green CI, none shipping code without a
  caller. Set aside: all of it in n2 (one large review, open questions blocking the decay) and
  n2 without the stats system (`Effective` filled by throwaway code meanwhile).
- **The stat machinery is Loum's, generic over any `(Bounded, $stat)` pair** (decided
  2026-11-02, decision 148). `Bounded` in `Loum.Values`; the stats system and the decay system in
  `Loum.Core`; the storage in `Loum.Ecs` (`Limits`, `StatsDirty`, the columns of decision 150 and
  their chunk views, `BoundedSpan`), so `Loum.Values` stays a leaf that uses nothing else of Loum
  (decision 113) and `Loum.Ecs` uses it, not the reverse; the kernel in the audited file (decision
  144). One decay system serves every stat that decays (a need, a building's durability, the
  RTS's morale), so a second one adds data, not code; Messy's needs word only bakes its pairs
  (`(Limits, hunger)` and `(Bounded, hunger)` on the prefab), and Messy has no `NeedsSystem`.
  These aren't words, so "Promotion rules" doesn't hold them in `Messy.Game`: they hold no game
  rule, only the clamp, the decay and `GD.yaml`'s stacking rule (a game needing another stacking
  rule is a question for then). Set aside: the systems in `Messy.Game`, promoted later (nothing
  in them is Messy's, and a second decaying stat would copy them meanwhile), and everything in
  `Messy.Game` (undoing decision 142, and a second audited file).
- **The sim runs Loum's stat systems itself, around the game's** (decided 2026-11-02, decision
  149). `Sim` builds them in its constructor and `Step` runs, in order: Loum's before (empty in
  n2; the expiry system in n2b), the game's in `Add` order (decision 62, unchanged), Loum's after
  (the stats system, then the decay system). The game adds only its own rules; `Add` refuses
  Loum's system types. Loum's systems roll no dice, so they get no stream and add nothing to the
  save; a throw in one faults the sim as any system's does. The game's systems in tick T read the
  state at the end of T−1, decay included; a modifier added in T counts in T. A game can't forget
  them or misorder them, and each failure that could cause is silent (an empty `Effective`
  clamps every need to 0, a missing decay leaves needs still, a decay before the recompute
  clamps new units): decision 146's guarantee holds for every game. If a game ever needs another
  place in the tick, a setting can come then, no game's code changing. Set aside: the game
  adding them with `sim.Add` (the order each game's to get right, forever, every mistake silent)
  and the same with the sim checking the order at the first `Step` (a rule every game meets by
  hand, for a freedom no game needs).
- **A stat is stored as split columns, hidden in Loum** (decided 2026-11-02, decision 150). With
  a rate per unit (decision 145) the decay is bound by memory, and SIMD over struct columns needs
  shuffles: measured at 1M units, one need, the real Flecs layout (`Bounded` 16 B, `Effective`
  40 B): plain C# 1.75 ms, AVX2 loads and a transpose 1.23 ms (x86 only), AVX2 gather 4.51 ms.
  Each stat is therefore seven pair columns private to Loum (`Value`, `Acc`, `Q`, `R`, `Every`,
  `Min`, `Max`), and the decay runs portable `Vector256` over their spans, bounds-checked, with no
  `unsafe`: 1.04 ms, on every CPU. The game sees one stat: a `Bounded` term in a query is turned
  by Loum.Generators into the stat's columns (a special case for Loum's own stat type, not a
  general split feature), the chunk giving a view whose `Change(delta)` clamps to the unit's own
  effective limits, so no caller can pass wrong ones; `world.Get` assembles a read-only copy; a
  word's `Bake` sets a stat with one call (`bake.SetStat(start, limits)`), which also sets the
  stat's other columns and `StatsDirty`. Only the stats system writes `Q`, `R`, `Every`, `Min`
  and `Max`. Built in n2 as: the kernel on `Vector<long>`, `Vector<int>` since decision 151 (the CPU's
  widest: AVX2's eight int lanes, NEON's four), a scalar tail with the same math, checked against plain math on every length from
  0 to 9; and one query per stat key in each Loum stat system, not one with a `$stat` variable.
  Flecs gives each loop a 992-byte scratch page and each step of a query's plan takes 152 bytes,
  so a query of more than about six steps with a variable allocates on every loop, which decision
  49 refuses; a fixed target makes the query cached, and allocation-free. A game query with
  several stats and a variable can reach that limit: `AllocationTests` is what finds it. Measured
  in `StatsBenchmarks`, on Flecs' own storage, two stats a unit: 1.3 µs at 1k units, 9.5 µs at
  10k, 0.10 ms at 100k, 3.9 ms at 1M (about 2 ms a stat; the kernel on plain arrays is 1.25 ms a
  stat once its data no longer fits the CPU's cache, the earlier 1.04 ms having mostly fit it).
  Decision 144's audited kernel, its `UnsafeSurfaceTests` exception and its layout test
  go; the oracle tests stay. Chosen now, before saves exist, since a layout changed later is a
  migration. Set aside: struct columns with a plain loop (1.75 ms; switching later changes the
  game-facing types) and struct columns with AVX2 in the audited file (1.23 ms on x86 only, two
  implementations of the math, pointers).
- **A stat's columns are 32-bit** (decided 2026-11-02, decision 151). The decay reads every
  column of every stat each tick, so its time is memory: halving the bytes (28 a stat instead of
  56) and doubling the lanes (eight per AVX2 instruction) took `StatsBenchmarks`, 1M units with
  two stats each on Flecs' storage, from 3.9 ms to 1.14 ms (0.87 µs at 1k, 4.3 µs at 10k, 48 µs at
  100k): six needs at 1M, about 3.4 ms of a 50 ms tick. `WordBake.SetStat` refuses limits, a decay
  amount or a period past ±(2^30 - 1) (`Limits.Bound`), and the reader refuses a rate past it at
  its YAML line (a word has no `Check` yet), so a value minus a tick's whole
  points minus one, and a remainder plus its rate, never leave an int: the decay needn't saturate,
  and the oracle test, run at the bound, fails with a bound one larger. A need runs to 10,000; a
  stat needing more (a treasury) would be another type. Chosen before saves exist, a width
  changed later being a migration. Measured for later, not chosen: splitting the decay across
  threads (units are independent, so determinism holds) gives 1.9 times at most, from 1.09 to
  0.57 ms on plain arrays with 8 threads, memory bandwidth capping it from four threads on; and
  decaying each stat every N ticks in turn, exact at its ticks, divides the cost per tick by N at
  the price of bars moving in steps. Set aside: keeping 64-bit columns (2.4 times the time, for
  a range no stat of the slice needs).
- **A modifier on a stat names what it changes: the value as read, the decay or a limit**
  (decided 2026-11-02, decision 152). `GD.yaml` already writes moodlets: a starving unit's
  `{ stat: needs.happiness, flat: -20 }` while it starves, faction happiness averaging values
  "modifiers included". So a stat path alone (`needs.happiness`) modifies the value as read,
  `(base + Σflat) × (100 + Σpercent) / 100` kept within the limits, and never the stored value:
  the decay runs on the base, and when a modifier ends the value is exactly where the base is.
  `needs.hunger.decay` modifies the rate and `needs.hunger.max` or `.min` a limit (decision 145).
  The stats system keeps a value's two sums per stat, recomputed only when a modifier changes;
  `chunk.Bounded[i].Value` returns the modified value (states, the UI and the faction average all
  read it), one multiply and one divide on read, nothing added to the decay pass; `Change` and
  `add: { stat, amount }` change the base, permanently. Set aside: only decay and limits
  modifiable, a moodlet applied to the stored value and given back at its end (wrong once a clamp
  falls between, 10 - 20 clamping to 0 and coming back as 20, and the faction average drifting),
  and one fixed effect per kind of stat (a trait making hunger fall faster and a state lowering
  happiness both target a need and couldn't both be written).
  Built in s3 as a key every block of words may hold, `modifiers:`, like `include:` (a word must
  name its sections, and modifiers go everywhere), so no word is named `modifiers` (LOUM1219); a
  stat is stored as nine columns, the value modifiers' two sums among them. The levels pass reads
  the value as read only in chunks with a value modifier, found with one SIMD scan per chunk:
  `LevelsBenchmarks`, two states at 1M units: 1.9 ms before modifiers; 3.3 ms with no value
  modifier (the scan, then the stored values); 4.9 ms when every unit has one (49 µs at 10k).
- **A prefab's modifiers reach its units by a walk up the chain at recompute** (decided
  2026-11-02, decision 153). Each prefab keeps only the modifiers applied to it, `(PrefabMods,
  hunger)`, a `[SharedState]` the modifier service sets; adding or removing one is one write and
  the units below marked. The stats system, per marked chunk, finds its prefab (the chunk's `IsA`)
  and sums each prefab's own up the `is` chain (unit type, faction, family: three lookups per
  table, not per unit), adds each unit's own, and writes each unit's final sums and effective
  values into its columns, so reading a value (decision 152) never walks the chain. Nothing
  derived is stored, so nothing can go out of step: a save keeps each prefab's own modifiers and
  a load sums again. Every option costs nothing on a tick without change; on a recompute tick the
  pass over the marked units dominates. Set aside: each prefab storing its chain's sum (one
  lookup instead of three per table, for a derived copy updated at every level and every prefab
  below, stale if one update is missed, and a save rule to choose) and copying a prefab's
  modifiers into every unit (a faction's research written into a million units and taken back
  from each, and every later spawn having to receive it).
- **Everything is composed of traits, and an entity is the list of its traits** (decided
  2026-11-02, decision 154). The vision: clicking any entity shows the list of its traits, and
  that list says all it does, where each trait came from, and nothing acts outside it.
  - A trait is one word with its values on an entity: a `need`, `mobile`, a `modifier`, a
    `drain`. A modifier is one kind of trait, listed like the others. `traits:` on an entry and
    `grants:` in a `while` hold the same words.
  - Named traits are defined once in a `traits:` section and compose others with `include`
    (`glutton: { include: [big_appetite], modifiers: [...] }`); an entry, a grant or an effect
    (`add: { trait: glutton }`) uses them like any word, and the inspector shows the tree. The
    loader refuses cycles at their line, as `is` cycles; the same trait reached twice from one
    source counts once. No parameters at first (`glutton` and `strong_glutton` are two traits;
    named traits take values since decision 277).
  - Static traits come from the data through the `is` chain, baked on prefabs: shared data read
    through `IsA`, per-unit data copied at spawn, modifiers summed up the chain (decision 153).
    Other words override down the chain, the nearest winning (a unit type's `mobile` over its
    family's), and the inspector shows what was overridden.
  - Dynamic traits are added and removed in play by a source: a `while` (until its condition
    stops holding, on the granter, which the state system already evaluates), an effect (for
    good), a gained trait. The engine stores one instance per source per host, a child entity
    pointing at the source's words, flattened at bake (nesting costs only at load); removing a
    source is one delete, undoing exactly what it applied (a modifier: subtract from the host's
    sums, kept by the service). Adding a source a host already has from it is a no-op; the same
    permanent trait added again by the same source stacks with a count ("attack +1 ×300, orc
    deaths"). A trait on a prefab (a faction's research) is one instance on that prefab,
    whatever the number of units below.
  - Each word declares whether it can be added in play (`modifiers` and `drain` can; `needs`
    can't yet, a stat's columns appearing being a table move), and the loader refuses the rest in
    anything added in play, through every `include`, at its line: freedom grows word by word.
  - Nothing per tick: effects go into the sums, the list is built only when an entity is
    inspected. Set aside: sums only (an effect with no line in the list, and a missed or doubled
    removal corrupting the sums silently), one entity per added word (about three times the
    entities and the work when a mass event flips a level, for the same list, flattened anyway),
    every trait as a child entity on every unit (a dozen per unit for a list the prefab chain
    already gives), and a fixed effect per stat kind or a separate modifier concept (two ways to
    compose, against the vision).
- **"Trait" is the gameplay word; the component mark becomes `[Fixed]`** (decided 2026-11-02,
  decision 155). Decision 42's `[Trait]` and `[SharedTrait]`, per-unit or per-prefab data from
  the data that never changes, are renamed `[Fixed]` and `[SharedFixed]`, opposite `[State]` and
  `[SharedState]`, so "trait" means only what designers and players see (decision 154). A
  mechanical rename across Loum, the generators and their diagnostics, the tests, snapshots and
  docs, in one commit. Set aside: keeping the mark and naming the gameplay concept otherwise
  ("perk": against the data's `traits:` and the game's language, and positive where `starving`
  isn't) and both keeping the word (they meet in the code, a trait definition stored as marked
  components, and every text about either turns ambiguous).
- **Traits and modifiers come with their first user, the states slice** (decided 2026-11-02,
  decision 156). Nothing Messy runs today would call them: the data's static modifiers (brute's
  attack, worker's build rate) are on stats not yet in code, and every modifier on a need comes
  from a state's `while`. So, in order: r0, the `[Fixed]` rename (decision 155), one mechanical
  commit; n3, the wiring (Pure.DI, ZLogger, a `run` command), so the sim runs sooner; then a
  states slice, in reviewed steps: named traits, `include` and the inspector's list; modifiers
  and their sums (decisions 152 and 153); sources and dynamic instances (decision 154); and the
  states, levels and `while` grants using them, each piece built with the code that calls it
  (decision 147). Set aside: n2b's three steps first, tested through test words only (a design
  mistake found only when states use them, after the commits), and n2b in one step (the largest
  diff yet, with no caller).
- **n3 is the `run` command; Pure.DI and ZLogger come with Messy's first system** (decided
  2026-11-02, decision 157). Since decision 149 the sim runs Loum's stat systems itself, so
  `Messy.Game` has no system for a composition to build, and wiring Pure.DI now would be the
  plumbing ahead of real code that decision 66 set aside. n3 is `Messy/Cli run`: the start
  spawned from the real data, N ticks headless, a table of each need's average every few ticks,
  read by a census system the command adds with `sim.Add` through a generated `Read<Bounded>`
  query, the stat API's first use outside tests. Pure.DI (decision 64) and ZLogger (decision 67)
  arrive with the states slice, whose systems need a composition and loggers. Set aside: n3 as
  planned (a composition of zero systems, its shape guessed) and no n3 (the first sight of the
  sim running a slice later, and a larger states slice).
- **The states slice goes in four steps, ending with happiness reacting to hunger** (decided
  2026-11-02, decision 158), each reviewed and committed after a green CI. s1, states and levels:
  the `states:` section read and checked, each unit's level per state with the margin, computed
  by a Loum system after the decay, visible in `run` as the units per level; s2, named traits:
  the `traits:` section, `include`, flattening at bake and each entity's list of its traits and
  their sources (decision 154); s3, modifiers: the `modifiers` word, the sums, the value as read
  and the chain walk (decisions 152 and 153); s4, `while` grants: conditions (`level` first),
  sources and dynamic instances, a grant added on entering a level and removed on leaving it,
  visible in `run` as starving units' happiness dropping and coming back. Events and effects
  (`on_enter_starving`, `add:`, `kill:`), faction averages and the other conditions are a later
  slice. States and traits are machinery, Loum's by decision 148's reasoning, so `Messy.Game`
  may still have no system after s4: where Pure.DI and ZLogger then arrive is asked at s4. Set
  aside: the whole states header in one slice (events, an effect runner and faction aggregates,
  each its own design area, the largest slice yet) and the traits machinery first (nothing
  visible until its last step, built ahead of its caller, against decision 156).
- **A unit's level in a state is a column, updated by one Loum pass per state** (decided
  2026-11-02, decision 159). `(StateLevel, hunger_level)`, a `[State]` holding the level's index,
  per unit and state; after the decay, a pass per state moves it up while the value reaches the
  next bound and down while it's below the current bound minus the margin, so a value at a bound
  can't flicker, and records each unit that changed level this tick. That record is what s4's
  grants read, and later the `enter_`/`exit_` events, gameplay and presentation alike: a
  presenter playing an animation when a unit starts starving gets `enter_starving` for its
  `SimId`, from the record, and shows lasting state (an icon, a bar's colour) from the level the
  snapshot copies out of the column ("Output: events and the snapshot"), so a missed event still
  costs only the animation. No table moves; a pass like the decay's, a level and a value per unit.
  A system needing "every starving unit" scans the column; a tag can be added for one state if
  that turns out frequent. Set aside: a tag per level (a table move on every change, tables split
  by level combinations, a million moves in a famine's tick, and "who just started" needing a
  diff of memberships) and no storage, the level computed on read (the margin needs the previous
  level: without it a unit at a bound flickers, and an animation would fire every tick).
  Built in s1 as a scalar pass per state over a fixed-target query (cached, allocation-free):
  `LevelsBenchmarks`, two states, no change: 2.4 µs at 1k units, 20 µs at 10k, 0.19 ms at 100k,
  1.9 ms at 1M, about 1 ms a state at 1M, the decay's order; SIMD can come if a profile asks.
- **A stat is named in the data by a path, a `Stat` resolved at load** (decided 2026-11-02,
  decision 160). `stat: needs.hunger`, the data's existing form, reads into `Loum.Authoring`'s
  `Stat` type: `word.key` for a keyed word, `word.field` for a plain field (`destructible.health`,
  when that word is ported), and for a modifier a last part, `.decay`, `.max` or `.min` (decision
  152). The reader, which knows every word's keys and fields, resolves it and reports a typo at
  its line with a suggestion ("`needs.hungr` isn't a need: did you mean `hunger`?"); each place
  says which kinds it accepts (a state wants a stat with a value, so refuses `needs.hunger.decay`).
  Words declare which of their keys or fields are stats, so the loader knows what a path may name
  before any sim exists. At bake a `Stat` becomes the key's entity, the target of the stat's
  pairs: no string reaches the sim. One type for every stat reference: states now, modifiers in
  s3, drains and conditions later. Set aside: a field per reference typed to its word (`need:
  hunger`, against the data's `stat: needs.happiness` and repeated for every word with stats)
  and a string resolved when the sim is built (a typo found late, without its line, against
  decision 116).
- **A unit's first level is entered like any other** (decided 2026-11-02, decision 161). A
  state's level column starts at -1, no level, on every prefab; the first pass places the unit by
  its value (no margin from no level) and records the change, none → starving, so any spawner is
  covered as with the stats' first pass (decision 146). One rule: a unit is always in a level it
  entered, so s4's grant applies alike to a unit spawned starving and one that became so, and
  later `enter_starving` fires for a recruit arriving starving (a presenter tells it apart by the
  spawn event of the same tick; whether some effects skip spawn is the events slice's). Set aside:
  placing it silently, grants without events (two kinds of change for every reader of the record,
  a missed case being a grant new units never get) and the level set at bake from the start value
  (not the value at spawn once modifiers exist, and the grants still to apply per unit).
- **The sim's events are typed streams: systems publish structs, others read them** (decided
  2026-11-02, decision 162). The first kind is `LevelChanged(Unit, State, From, To)`, from s1's
  level pass; deaths, spawns, eating, harvests and requests follow, each an unmanaged struct
  registered once as components are. A stream keeps two ticks of events and then drops them, so
  a reader sees each event once whether it runs after the publisher in the same tick or before it
  in the next: nothing misses an event because of system order. Events keep their publishing
  order, the systems' order (decision 62), and a system reads what one of Loum's passes over rows published
  by `SimId` (decisions 402 and 405), so they're deterministic; a game's own system publishing per row sorts
  first (D5). Buffers are reused: no allocation per tick, a mass event growing
  them once. The presentation adapter drains the kinds marked for presentation after `Step()`
  ("Output: events and the snapshot"), so a presenter starting an animation when a unit starts
  starving is one more reader. Lasting status stays in columns (decision 159); a tag per level
  can come for one state if a system needs that set often. Written in C#: every publisher and
  reader is C# today, so native buffers would add a crossing per publish and audited reads for
  the team to keep, for no gain; the streams are kept movable (unmanaged structs, block reads, no
  callbacks: rules 2 and 3 of "Moving parts to native") and move when a native system publishes
  or reads them, the C# version then the oracle. Set aside: events as Flecs entities (an entity
  created and deleted per event, a million in a famine's tick, and reading a tick's events a
  query over transient entities), Flecs observers (gameplay run mid-write in an order Flecs
  picks, the direct calls rule 3 refuses, and not movable to native) and a list only for level
  changes (each later kind of event its own mechanism).
- **`run` shows each state's levels, and `--events` the level changes** (decided 2026-11-02,
  decision 163). Each row gains a column per state counting its units per level (`fed 3 ·
  hungry 3`); `--events` prints each `LevelChanged` with its tick, unit and levels, the event
  stream's first reader beside s4's grants, so s1 shows the mechanism end to end on the real
  data, its exact ticks checkable by tests. Off by default: a thousand units make many lines. A
  panel of every unit's status needs no tags: the levels are in decision 159's columns, which the
  snapshot copies out. Set aside: counts only (the event stream unread until s4, nothing in s1
  showing it) and a table per state (the tick and units repeated, no information the counts lack).
- **A new unit's first level comes from its starting value, before its first decay** (decided
  2026-11-02, decision 164). Placed after tick 1's decay, identical units starting at a bound
  split by phase: heat starts at 50 %, warm's bound, so the goblin whose phase loses a point on
  tick 1 started cold and the others warm, for the 40 seconds the margin then kept them apart, a
  difference no designer wrote and that s4's grants would turn into a penalty for one recruit.
  A placing instance of the levels pass now runs after the stats system and before the decay,
  only on ticks something spawned (`World.Spawned`, as the stats system), placing units with no
  level yet: their first level is the one their value, modifiers included once s3 adds them,
  starts in. Decision 161 otherwise stands: the level is entered from none, with its event. The
  phase itself stays (decisions 143 and 145): identical units lose their points spread over the
  period, so they don't all cross a threshold on the same tick. Set aside: keeping the placement
  after the decay (identical units in different states, and a hidden rule never to start a stat
  at a bound, which `GD.yaml` already breaks) and removing the phase, every remainder starting at
  0 (simpler, but identical units crossing thresholds together, variety then to come from the
  data or randomness at spawn, as RimWorld randomizes starting needs; and a stat starting at a
  bound would still be placed below it after the first decay).
- **An entry's own words win over what it includes; two included traits writing the same key are
  an error** (decided 2026-11-02, decision 165; its whole replacement became field by field in
  decision 278). With `include: [big_eater]` and its own
  `needs: { hunger: {...} }`, the entry's hunger replaces the included one whole, as a unit type's
  word replaces its family's down the `is` chain. Two included traits both writing `needs.hunger`
  are refused at the `include` line ("`big_eater` and `glutton` both write `needs.hunger`"), so
  no hidden order decides, unless the entry writes that key itself, which settles it; the same key
  reaching an entry through two traits that share a base trait comes from one place, and isn't a
  collision. Modifiers stack instead, as up the chain (decision 153). Set aside:
  merging field by field (a word's values in no one place, the inspector explaining each field,
  against the replacement `is` already does) and the last one listed winning (an order that
  silently matters).
- **An entity's static traits are built from the data when inspected; pairs come for the traits a
  condition queries** (decided 2026-11-02, decision 166). The list walks the entity's prefab, its
  entry, up the `is` chain, each level's own block then each `include` expanded, each line with
  its source, overridden words shown as replaced (decision 165); s4's instances follow. Nothing is
  stored per unit or prefab and the data never changes in play, so it's always right and costs no
  tick. When a condition first queries trait membership (`{ has: brute }`), the bake adds
  `(HasTrait, brute)` to the prefabs made of that trait, and only that one, so the query is
  Flecs' through inheritance. As RimWorld's defs, The Sims 4's tuning and Dwarf Fortress' raws:
  definitions referenced, per-entity effects as instances, explanations built when shown. Set
  aside: a pair per trait on every prefab now (a copy of the data in the world, tables depending
  on it, for a query nothing in the data asks for yet).
- **A named trait is written flat: its words under its key, `look` and `include` beside them**
  (decided 2026-11-02, decision 167). `traits: { glutton: { look: { name: Glutton, ... },
  include: [big_appetite], modifiers: [...] } }`: a trait reads as the bundle of words it is, and
  its `look` gives the inspector a name, a description and an icon, as every entry's does. `look`
  and `include` are the only keys that aren't words: the loader reserves both, so no word may be
  named either. Set aside: nested under `traits:` like other entries (`traits.glutton.traits`, a
  level that means nothing) and flat without `look` (the inspector showing only keys until
  localization exists).
- **s2 shows an entry's trait tree with a `traits` command, from the data alone** (decided
  2026-11-02, decision 168). `Messy/Cli traits <data folder> units.grunt` prints the entry's
  traits: its own words, each `include` expanded as a tree, then up the `is` chain, each line with
  its source and overridden words shown as replaced, so designers check a composition right after
  editing, with no sim. The command prints `data.TraitTree(id)`, the API the inspector and
  presenters call later, with s4's dynamic instances added after the static ones; `run --inspect
  <SimId>` can join in s4. Set aside: only the API until a presenter (nothing visible in s2, and
  `include` and overrides unchecked without code) and `run --inspect` now (a sim and a unit id
  for a question about the data alone).
- **A stat path to a word not implemented yet is new, not an error** (decided 2026-11-02,
  decision 169). `{ stat: combatant.attack, percent: 10 }` on `brute`, before any `combatant`
  word exists, is read and skipped in the sim, and reported as new at its line, as a planned word
  under `traits:` is (decision 108): `check` lists it in the developer's to-do with every place
  it's used, and the writer sees it at the line (the language server's "new" marker, decision 81),
  with a suggestion when the name is close to an implemented word (`neds.hunger`: "did you mean
  `needs`?"), since a typo and a planned word look alike. A path to an implemented word that
  names no stat stays an error (`needs.hungr`, a word whose keys aren't stats; removed with a
  warning since decision 281). Once the word is
  ported with the stat, the modifiers work with no data change. Set aside: always an error (the
  data stops loading until combat and building exist, against how planned words are treated) and
  read and ignored with no report (a misspelt word's name never reported).
- **A modifier's `flat` is written in its stat's own design unit** (decided 2026-11-02, decision
  170). On a need, `{ stat: needs.happiness, flat: -20 }` is −20 %, written as the need's
  `start: 50` is, and the loader converts it with the stat's kind (−2 000 basis points); on a
  stat in points (health), points; on `.decay`, the rate's amount; `percent` is a percentage of
  what it modifies. Designers never see sim units (decision 99). Set aside: `flat` in sim units
  (`flat: -2000` for −20 %, against every other number of the data) and a unit per modifier
  (`flat: -20 %`, a second way to write units, when the stat already says its own).
- **Loum's type for an entry's words is `Words`** (decided 2026-11-02, decision 171). Loum's
  `traits:` section gives the bake a handle class `Traits` (`Traits.Glutton`), which clashed with
  the type of every entry's `traits` field; that type is renamed `Words` (`public Words Traits;`),
  as the data itself says a `traits:` block is a map of words, so the handle class keeps its
  section's name with no special case. Set aside: another class name for Loum's section's handles
  (`NamedTraits`, a special case beside `BakedContent`) and qualifying the clash wherever it
  meets (the files using traits and content together).
- **A unit's own modifier sums are a column on every unit with the stat** (decided 2026-11-02,
  decision 172). `(OwnMods, hunger)`, a `[State]` of eight ints (value, decay, min and max, each a
  flat and a percent sum), set to zeros with the stat's other columns at bake. The grant service
  (s4) adds or subtracts a source's modifiers and marks the unit (decision 146); the stats system,
  recomputing, adds them to its chain's (decision 153). No table move when a grant comes or goes,
  and nothing per tick reads it: the decay and the levels pass don't. 32 bytes a stat a unit,
  about 190 MB at 1M units with six needs, mostly zeros; 16-bit sums are an option if memory ever
  limits. Set aside: the column only on units with own modifiers (a table move on the first grant
  and the last removal, a unit flickering in and out of a level moving each time) and summing a
  unit's instances at recompute (a walk of its children per marked unit, a million in a famine).
- **A grant takes effect in the tick its zone is entered; a chain advances one step a tick**
  (decided 2026-11-03, decision 173). Loum's part of a tick becomes: the stats system, the
  placing zones pass, the decay, the zones pass, then the grants service (setting the own
  modifiers of the units the zones passes marked, decision 181) and the stats system again, which
  recomputes only the units marked. A goblin entering `starving` on tick N reads its happiness 20
  lower by the end of tick N, in the snapshot and for every game system on N+1; the happiness
  zone that -20 leads to is entered on N+1's zones pass, and a grant of that zone shows on N+2.
  Bounded work a tick, the same order every run, and two gauges feeding each other can't loop
  within a tick; a zone trails a value a grant moved by one tick, 50 ms at 20 ticks a second.
  Set aside: settling within the tick, zones and grants repeated until nothing changes (the
  number of loops unbounded, two grants pushing each other's stat oscillating, needing a cap and
  a rule at the cap, a tick's cost unpredictable against decision 49) and applying grants at the
  next tick's stats system (game systems on N+1 and the snapshot of N showing a starving unit
  without its -20: two ticks of lag on every grant, a presenter showing the two out of step).
- **A `while` grant is held by the zone it comes from: no instance, the sums recomputed**
  (decided 2026-11-03, decision 175). A unit's active `while` grants are exactly those of the
  zones its `GaugeZone` columns say it's in: no child entity, no record of its own. On a zone
  change the grants service recomputes the unit's `OwnMods` (decision 172) from every zone it's
  now in, a few modifiers for each of its gauges, rather than adding and subtracting: the sums
  can't drift, whatever is missed, doubled or loaded. The inspector lists each grant with its
  zone ("starving (`needs.hunger`): happiness -20") from the same columns. A famine's tick writes
  columns and creates no entity. Decision 154's instance entity stays for the sources that need
  one, a permanent effect (`add: { trait: glutton }`) or a gained trait, a later slice; this
  amends decision 172's "adds or subtracts" for zones. Set aside: an instance entity per grant
  as decision 154 wrote it (a million entities made in a famine's tick and deleted when fed, the
  sim's worst spike, for a record repeating `GaugeZone`, the two able to disagree) and adding on
  entering and subtracting on leaving with no record (one missed exit leaving a modifier forever,
  silently: decision 154's "sums only").
- **A zone is a named trait; conditions are `has`, `any`, lists and `not`** (decided 2026-11-03,
  decision 176). Each zone of a gauge names a named trait that must exist in `traits:`, an error
  at its line if not: `zones: { freezing: 0, cold: 20, warm: 50 }` with `traits: { freezing: {
  look: {...}, modifiers: [...], drain: [...] } }`. A unit in the zone has that trait: its words
  apply (decision 175: the zone column is the record, the sums recomputed on a change), the
  inspector lists it with its look, and every zone the player sees has a name and an icon. A
  zone's trait is held only through its zone: including it anywhere else is an error at its line
  (a unit warm by its heat and freezing by an include would make `has` ambiguous). So a gauge has
  no `while`, and conditions no `zone:`: a zone is both an ordered part of its gauge, its bound,
  margin, events (`enter_freezing`) and `min`/`max` (`{ min: hungry }`, the one condition that
  needs a gauge's order), and a trait, which `has` answers. Trait ids being unique replaces
  "zone names are unique across gauges". Variation by kind of unit goes in the zone's trait (a
  `while` with `is: troll` inside it) or in a modifier on the unit. The conditions' form, recorded
  now and built in the conditions slice: a list is AND, `any: [...]` is OR, `not:` negates, each
  nestable; `has: glutton` is true when the unit has that trait, from its chain, its includes or
  a zone; `is:` stays the `is` chain. `has` on a static trait is settled per prefab at bake
  (decision 166); on a zone, it is the zone check; a condition is evaluated when something it
  reads changes, never every tick. Amends decision 174 (a gauge's `while`, `zone:` conditions).
  Set aside: a zone as a trait by name with an optional definition (a typo silently cutting the
  link, zones shown with no name), keeping `zone:` beside `has:` (two words for one check), and
  keeping a gauge's `while` with `zone:` conditions (two ways to say what a unit has, zones with
  no look); for OR, reusing `is:` for traits (what a unit is and what it has mixed).
- **Pure.DI and ZLogger arrive with `Messy.Game`'s first own system** (decided 2026-11-03,
  decision 177), as decision 158 left it to s4 to ask. Everything s4 adds is Loum machinery, the
  grants service and the stats system's second pass, built by `Sim` as the stats, decay and zones
  systems are (decisions 173, 175 and 176), so `Messy.Game` still has no system after s4. The
  likely first is eating or `restores`, the first gameplay a need drives: Pure.DI then composes a
  real system with real dependencies, and ZLogger comes with the first thing worth logging, its
  zero-allocation check (decision 67) tried on a real call. Set aside: both in s4 with nothing to
  compose (built ahead of their caller, against decision 156, as decision 157 set aside a
  composition of zero systems) and ZLogger alone to trace grants (`run --events` already shows
  every zone change, and Loum would take a logging dependency for a trace).
- **A live unit's trait list, shown by `run --unit`** (decided 2026-11-03, decision 178).
  `sim.TraitsOf(entity)` is the unit's entry tree (decision 166) and a line per zone trait it
  holds, its source the zone (`freezing (zone of needs.heat)`) and its own words below it, as the
  tree shows a named trait; `run --unit <SimId>` prints it after the last tick. Built on demand,
  nothing per tick: decision 176's promise, a zone being a trait in the unit's list, seen on the
  real data before any engine exists. Set aside: the API alone with the command left to the
  presentation layer (seen only in tests until then) and neither in s4 (176 unchecked end to end
  until the inspector).
- **No `Percent` type until a points-based stat arrives** (decided 2026-11-03, decision 179). A
  %-stat's value stays a bare int in basis points. Every stat is a %-stat today (decision 160),
  so no code can mix two units yet and a type would guard nothing; when `destructible.health`
  (points) arrives beside the needs, a unit type is designed with both kinds in view, maybe a
  `Stat<TUnit>` rather than a `Percent`, named apart from a modifier's proportional `percent:`.
  It would cost nothing at run time, and save nothing either: the columns stay raw ints for the
  zones pass's SIMD scan. Set aside: `Percent` now at the API edges (a generator change and every
  `[Percent]` field touched, against a mistake that can't happen yet, its name picked before the
  second kind shows what it should be) and everywhere, columns included (the same, plus wrappers
  through the SIMD code).
- **A zone's trait is written inline in its zone** (decided 2026-11-03, decision 180; amends
  decision 176). `zones: { freezing: { from: 0, look: { name: Freezing }, modifiers: [...],
  drain: [...] }, cold: { from: 20, look: { name: Cold } } }`: each zone a map, its bound `from`
  beside its trait's words and `look`, flat as a named trait is (decision 167), `include` taking
  named traits for what zones share. The zone's trait is a trait like any other, in `traits`'
  ids (a handle `Traits.Freezing`, `has: freezing`, its look by `traits`' `look_schema`), so a
  zone's name and a named trait's id can't be the same; messages name it where it's written,
  `gauges.needs.heat.zones.freezing`. Decision 176's name link and its check go: nothing links
  by name, so no typo cuts it. Including a zone's trait elsewhere stays an error at the include
  (a unit warm by its heat and freezing by an include). No short form (`cold: 20`): every zone
  the player sees has at least a name. The rest of 176 stands. Set aside: the zone naming a
  separate entry in `traits:` (decision 176's form: a name link to check, a rule against using
  it elsewhere, a gauge's effects written far from its bounds) and a short form for zones
  without effects (a zone shown with no name).
- **The zones pass marks a unit that changed zone; the grants service walks the marked chunks**
  (decided 2026-11-03, decision 181). Where the zones pass writes a unit's new zone it also sets
  its `StatsDirty` byte (decision 146), in the same loop, with no lookup, and counts it. The
  grants service then passes over the units' chunks, skipping a chunk with no mark by one SIMD
  scan as the zones pass does, and for each marked unit reads its `GaugeZone` columns side by side
  and writes its `OwnMods` (decision 175); the stats system's second pass (decision 173)
  recomputes the same units and clears the marks: one byte, one job, end to end. A famine's tick
  is one sequential pass and a little work per changed unit, the decay's order at 1M units; a
  quiet tick, a scan finding nothing. The first stats pass clears every mark it computes, a
  spawn's too, so the grants service sees only the zones passes' marks: a new unit gets its sums
  from the placing pass's. The `ZoneChanged`
  events stay for their other readers. The second pass computes only the stats some zone grants:
  a zone change changes nothing else, and the units spawned during the tick were computed by the
  first pass. Built in s4b: `GrantsBenchmarks`, every unit changing zone in one tick, its grants
  set and its granted stat computed again: 26 µs at 1k units, 0.26 ms at 10k, 2.5 ms at 100k,
  36 ms at 1M (59 ms when the second pass computed every stat); a quiet tick, about 7 ns. The
  phase (decision 143) spreads identical units' crossings over ticks, so 1M changes in one tick
  is the worst case, not a famine's usual one. The mark's write in the zones pass costs about
  0.5 ms a tick at 1M units with no change (3.3 to 3.8 ms, `ZonesBenchmarks`), the loop holding
  one more span; splitting the loop to win it back was set aside for now (more code for 1 % of a
  tick). Set aside: a lookup per event (about eight native calls a
  changed unit, millions in a famine's tick, the sim's worst spike against decision 49) and a
  grants mark of its own (another column on every unit, and two marks to keep in step, to skip
  a harmless recompute).
- **Loum's per-unit passes run on worker threads by default, above a threshold** (decided
  2026-11-03, decision 182). An ECS's strength is that columns and declared reads and writes make
  work easy to spread over cores; Loum takes it by default. Its passes over every unit (the decay,
  the zones, the grants, the stats) work row by row on separate rows, so they split by chunk without
  changing a result: the main thread lists the chunks, workers only read and write their spans, and
  nothing changes the world's structure meanwhile, so Flecs is still used by one thread at a time
  (decision 59). Events keep their order: each worker publishes into its own buffer, merged in
  worker order, each worker's rows after the one before (decision 185), so every machine gets the
  same streams. A pass splits only when it has enough units, at least M rows a worker (decision 187:
  M is 2,048, so a pass of 4k units stays on one thread and Messy at 10k splits). The runner sizes
  the pool, 2 or more by default; a test compares 1 and N threads on the same seed. Threads are
  allowed in Loum's pool only (`Loum/Core/Workers.cs`, rule D4); game code keeps the ban, and gets
  the same chunk shape when it needs to split. Measured before: memory bandwidth caps the gain
  (about 1.9 times with 8 threads on the decay, decision 150), so the threshold and the merge matter
  more than the thread count. Built as its own slice (p1): the scheduler, the chunk shape for the
  four passes, the event merge, the 1-vs-N test, and benchmarks at 1 and N threads. The sim thread,
  separate from rendering, is the engine runner's default too. Set aside: designing the chunk shape
  now but one thread until a profile asks (nothing spread meanwhile) and no threads inside a tick,
  only the sim thread (every system written meanwhile reshaped later, against what an ECS is for).
- **The worker pool is Loum's own, in C#; only the sim's thread calls Flecs** (decided 2026-11-03,
  decision 183). A fixed pool of threads, sized by the runner and made with the sim, each started
  the first time a pass needs it. For a pass above the threshold, the sim's thread runs the query's
  loop, keeps every chunk (its pointers valid until the loop ends, structural changes waiting
  meanwhile), cuts all their rows into one contiguous range per worker, in chunk order and across
  tables (decision 185), hands the workers their ranges, and waits at a barrier; the workers read
  and write only their own rows and publish into their own event buffers, then the sim's thread
  merges the buffers in worker order (worker 0, the sim's thread, publishes directly). A worker
  never calls Flecs: a call that changes the world's structure (adding, removing, creating,
  deleting) moves rows, grows columns and updates Flecs' index without locks, so two at once corrupt
  its memory silently, while writing a value into a row already allocated changes no count, index or
  address. Such changes go through the event buffers, applied by the sim's thread after the barrier.
  Decision 59 holds as written. A kernel called by a worker gets that worker's scratch memory and
  starts no thread of its own. Set aside: Flecs' own worker threads through its pipeline and stages
  (Flecs would run our systems and decide their order, against decision 59 and our pass order) and a
  pool in `loum_native` driven from C# (no gain, the workers already run on Flecs' memory, and the
  scheduling would sit in C++ the team doesn't read). EnTT was weighed too: its registry has the
  same limit (views iterate in parallel, structural changes don't) and no scheduler, and its
  compile-time typed components, sparse sets and lack of prefabs and relationships fit a C# binding
  with runtime components worse than Flecs.
- **Loum cuts a pass's rows itself, across tables** (decided 2026-11-03, decision 185). The
  sim's thread collects the chunks with the loop it already runs, then splits their rows into N
  equal contiguous ranges: the balance is even whatever the tables' sizes, no new Flecs call is
  needed, and the workers' event buffers, merged in worker order, give exactly the sequential
  order. Set aside: Flecs' `ecs_worker_iter`, which cuts each table into N pieces (a table of 3
  units into 8 slivers, so many small tables balance badly), needs a native function of ours
  run N times by the sim's thread, and orders results by table then worker, which complicates
  the merge.
- **The zones pass splits one gauge at a time** (decided 2026-11-03, decision 186). Each gauge's
  query writes the unit's one `StatsDirty` mark, so two gauges in one dispatch could have two
  workers write the same unit's mark at once. One dispatch and one barrier per gauge keep each
  unit with one worker, and the events merged after each barrier come out in the sequential order
  (gauge, chunk, row) with nothing more. It costs a few microseconds a gauge, and only on ticks
  above the threshold, where the pass takes milliseconds. The decay, the grants and the stats
  write each stat's own columns, so their stats may go out together (decision 189). Set aside: every
  gauge in one dispatch accepting the double write of `true` (correct on every .NET platform, but
  a data race by the language's rules that no tool can catch in .NET, silent if the write ever
  stops being the same value, and the events re-sorted by gauge) and the mark deferred to the
  sim's thread after the barrier (no race and one barrier, but a buffer per worker, more code,
  and a famine's million marks written again on one thread).
- **Half the cores, 2 to 4 threads, and a minimum of rows per worker** (decided 2026-11-03, decision
  187). The pool's default is half the machine's cores, at least 2 and at most 4, the sim's thread
  among them, working rather than waiting: memory bandwidth caps the gain from 4 threads on
  (decision 150), and the rest is left to rendering and the system. The runner and `run --threads`
  change it; 1 is the sequential run the 1-vs-N test compares with. A pass uses `min(threads, rows /
  M)` workers, M a minimum of rows per worker, so a pass just past the threshold wakes 2 workers and
  a million rows wake them all. M is 2,048 rows, set by p1's benchmarks (`SplitBenchmarks`, the
  decay, Loum's cheapest pass a row, on 4 threads of a Ryzen 9 7950X): waking a worker costs about 1
  µs, so splitting loses a little at 4k rows (2.29 µs against 2.07 with M at 1,024) and pays from 8k
  (2.50 against 3.60), 16k (3.47 against 7.45) and 64k (9.19 against 31.2). Messy at 10k units
  splits too. A constant of Loum's; the sim's internal constructor takes another for tests, so the
  1-vs-N test splits a small world (a thread count changes no result, so it isn't part of
  `SimStart`, which a save keeps). Set aside: every core but one (more threads with no measured
  gain, against rendering), a fixed 2 (half the gain on a 4-core machine or more), and one threshold
  for the whole pass (just past it, every worker woken for little work).
- **The pool counts its workers' managed allocations** (decided 2026-11-03, decision 188).
  `Allocations.ManagedBytes` read the current thread's count only, so a worker's allocation would
  pass `AllocationTests` unseen; the native counts are atomic and process-wide already. Each worker
  reads its thread's count before and after its share; after the barrier the pool adds the
  differences to the dispatching thread's own total, and `ManagedBytes` is the current thread's
  count plus that total. Exact (only the passes this thread split, nothing from other threads of the
  process), two reads a worker a dispatch, no allocation. Set aside:
  `GC.GetTotalAllocatedBytes(precise: true)` (it counts xUnit, the JIT and other tests running
  meanwhile, so a test fails now and then, unless the allocation tests run alone) and allocation
  tests at 1 thread only (the workers' own code, their buffers, waits and handover, left unchecked).
- **One dispatch per query or several queries per dispatch: chosen by benchmark** (decided
  2026-11-03, decision 189). A chunk's pointers hold only while its loop is open, and a world has
  a fixed number of loop slots (16 by default, 256 at most, set before the data says how many
  stats there are). One dispatch per query keeps one loop open at a time, with no limit on
  stats, but pays a barrier per stat (about 30 a tick), its workers spinning a few microseconds
  between dispatches so the next reaches them at once. Several queries per dispatch keep their
  loops open together and pay one barrier a pass. p1 builds parts that carry their query, so a
  dispatch takes one query or several, and measures both on the decay, the grants and the stats
  at 1 and N threads; the faster wins. If several per dispatch wins, they go in groups that fit
  the world's free slots, never all at once, so no game hits a limit on its stats (robustness
  first). Measured in p1 (4 threads): several per dispatch saves about 0.7 µs a barrier avoided
  (the decay of 2 stats at 10k units, 2.15 µs against 2.83), nothing measurable from 100k units
  on (14 against 14 µs, 0.71 against 0.71 ms at 1M): 10 to 20 µs a tick for Messy's ten or so
  stats between 8k and 50k units. Taken anyway, as the faster: the decay, the grants and the
  stats go in groups of as many queries as `World.FreeLoops` allows, so most passes pay one
  barrier and a world with few slots still runs every stat. Set aside: all of a pass's queries
  at once in a world made with 256 slots (a cap near 250 stats).
- **What p1 measured** (decisions 182 to 189, 4 threads of a Ryzen 9 7950X against 1, M at
  2,048). The decay of 2 stats: 4.28 to 2.15 µs at 10k units, 48 to 14 µs at 100k (3.4 times,
  the 7 MB in the L3 cache), 1.13 to 0.71 ms at 1M (1.6 times: its 72 MB a tick come from RAM,
  whose bandwidth one thread already mostly fills). The zones pass of 2 gauges, whose loop moved
  into a method of its own over spans: 3.74 ms at 1M units on one thread before p1, 2.32 after,
  0.59 on 4; with a value modifier on every unit, 5.31, 4.00 and 0.99. A famine's grants and
  stats: 249 to 82 µs at 10k units, 37.8 to 11.1 ms at 1M. Open after p1: a stat's per-unit
  columns narrowed (a profile shared by the units of a prefab in the same zones, in place of
  Q, R, every, min and max; 16-bit columns where a stat's range allows), against decision 151.
- **A stat's per-unit columns are its state and a profile number; 16-bit where the stat fits**
  (decided 2026-11-03, decision 190; changes decision 151). Per stat, a unit keeps `value`,
  `acc` and `profile`, a row of a small table per stat holding the stat's effective rules in one
  situation: Q, R and every (the decay), min and max (the limits), flat and percent (applied when
  the value is read, decision 152). A row is computed exactly as the stats system computes the
  columns today: the base of the data, the prefab chain's modifiers (decision 153) and the
  grants of the zones the unit is in (decision 172), so its key is the prefab and the zone in
  each gauge that grants this stat, and units with the same key share it. `OwnMods` goes: a
  unit's own sums only ever came from its zones, which the profile holds. The width is chosen
  per stat when the data is baked: 16-bit `value` and `acc` when the bake proves the value stays
  within ±32,767 and every within 65,535 ticks under every grant the stat can get (a need,
  0 to 10,000), 32-bit otherwise (health, a treasury, an hourly rate), so each kernel has a 16-
  and a 32-bit version. The decay scans a part's profile column and, when every row shares one
  profile, broadcasts it for full SIMD, else looks each row up (the table stays in cache); the
  zones pass and the game's `BoundedSpan` read min, max, flat and percent through the profile,
  with the same API; a zone change gives the unit its new profile number, and a rate change
  rescales `acc` as today. A need goes from 68 bytes stored and 36 moved by the decay a tick to
  6 and 10: at 1M units with two needs, 72 MB moved a tick becomes 20, within the cache. Set
  aside: the profile alone (36 MB moved at 1M, without the second halving), 16-bit columns
  alone (every derived column still copied into each unit), and Flecs' shared prefab values
  overridden per unit when modified (a grant gained or lost moves the unit to another table: a
  famine's million row moves in one tick, against decision 49). Still to decide: how and where
  profile rows are made (question 192: the bake or the sim's thread, never a worker) and the
  bake's 16-bit proof (question 193).
- **Three concepts: stat, trait, condition; a trait comes from a template, a condition or an
  effect** (decided 2026-11-03, decision 194; the target of decision 154, said in its terms). A stat
  is a number an entity holds; a trait is what it has, changing its stats or behaviour; a condition
  is a test over stats and traits (decision 176's language). An entity has a trait for one of three
  reasons: its template gives it (the data's `is` chain, baked on prefabs, which are only templates
  instanced by reference); a condition holds (any trait may be held `while: <condition>`, not only a
  gauge's zones); or an effect added it (a decree, a doctrine, a request's outcome, an item), on a
  unit or on a whole template such as a faction, until an effect removes it. A gauge's zones stay as
  the convenience for ranges of one stat: a family of traits held while the stat is in a range, one
  at a time, with a margin against flicker. Traits and conditions come from the data or are
  generated in play (procedural quests, generated rewards, rules the game composes: widened the same
  day, see decision 199), each with fixed values once made; a value recomputed continuously (an aura
  by distance) is left for later. So a unit's effective stats are always its stats' bases plus the
  modifiers of the set of traits it has, and the trait sets in play are open combinations of a list
  that only grows: profile rows (decision 190) are made when a set first appears, and a trait added
  to a template rewrites the rows of that template's units, not the units. Built over several
  slices, each with its questions (conditional traits, effects adding traits, rows in play). Set
  aside: traits only through gauges (every set known at the bake, but no decree, doctrine or
  condition beyond a stat's range) and conditional traits without effects.
- **The three concepts are built before the profiles, through one change point** (decided
  2026-11-03, decision 195). A profile row's key is a trait set, and two of the three sources of
  traits (conditions beyond zones, effects) don't exist yet: profiles built now would be keyed
  on zones and reworked when they come, for a gain that shows from about 100k units, while
  Messy's 1k to 10k fit the cache and split over the workers already. So decisions 190 and 194
  are targets; questions 192 and 193 wait for the trait sources; conditional traits, then
  effects adding and removing traits (on a unit, then on a template), come first, on today's
  columns. One constraint keeps the switch cheap: every change to an entity's trait set goes
  through one place that marks "this entity's traits changed" (as `StatsDirty` marks a recompute
  today), and only the stats system computes a unit's effective numbers, read by the decay, the
  zones pass, `BoundedSpan` and `World.GetStat` alone; profiles then become one more consequence
  of that mark. Set aside: profiles now (keyed on zones, reworked twice) and profiles never (72
  MB a tick at 1M units, against decision 49's budget at scale).
- **c1, the first conditional-traits slice: `while` at any level** (decided 2026-11-03, decision
  196; the receiver moved onto each grants block: decision 212). `while: [{ when: Condition, scope,
  grants }]` as `GD.yaml` writes it: a condition read on a subject and grants held by a receiver
  while it's true, either of them at any level of the template chain (the unit itself, its unit
  type, its faction, its family, the camp, or a named one such as `goblin`). Conditions: `has`,
  `is`, `min`/`max` over a gauge's zones, `not`, `any` and lists; a template's zone reads the
  average of its living units' value as read, as the data header says, so `{ has: happy, scope:
  faction }` is "the faction's average happiness is in happy". Grants: named traits and modifiers;
  on a template, they reach every unit below it. Evaluated on change, through decision 195's mark,
  never by polling; grants show in the receiver's trait list with their source (decision 178). Left
  for later slices: `held` (items in slots), `recruited`, and effects adding traits. Set aside: c1
  on a unit about itself only (the goblin market, the example the data already has, waiting for a
  second slice) and every condition polled each tick (a cost per unit and condition every tick,
  against decision 195).
- **Gauges are lowered by the bake into thresholds and generic `while`s: one mechanism in the
  engine** (decided 2026-11-03, decision 198; built in c1). Designers keep gauges and zones;
  under the hood a gauge is its ordered thresholds, each with the gauge's margin and one bit of
  memory (on at its bound, off below the bound minus the margin), and one conditional trait per
  zone (`starving while not T20`, `hungry while T20 and not T50`, `fed while T50`). Ordered
  thresholds make the zones exclusive, the margin narrower than every zone (decision 174)
  keeping them ordered, and the bits give today's rule exactly (up at a bound, down below it
  minus the margin). A threshold is a condition like any other: `when: { stat: needs.hunger,
  below: 20 }` in a `while` is lowered the same way, with a margin (the gauge's, one written
  beside it, or a default), and shared with any gauge or `while` testing the same one. The
  engine has two pieces: the threshold pass (the zones pass made generic), the only per-tick
  work, since only values change every tick, vectorised and split over the workers, a gauge's
  thresholds still stored as one zone index; and the `while` service, run on change: a
  threshold flipping or a trait coming or going re-evaluates the conditions reading it and adds
  or removes their grants (the grants service made generic). A template's stat (the average of
  its units, decision 196) has thresholds the same way. Today's zones keep their behaviour and
  tests. Set aside: `while` built beside today's zones and unified later (two mechanisms
  meanwhile, then a migration) and zones kept as their own mechanism with `while` reading
  traits only (no threshold in a condition, against the three concepts).
- **A template's stat is watched every tick in the threshold pass, only where something reads
  it** (decided 2026-11-03, decision 197). A condition on a template's average (the goblin
  market's `{ has: happy, scope: faction }`) must switch the moment the average crosses its
  threshold, and the average moves every tick with no event saying so: it can only be watched,
  not read on demand. The threshold pass adds each unit's value as read into a sum per watched
  (template, stat) and counts the living units; each worker keeps its own sums, added after the
  barrier (no shared write, the same result everywhere); the sim's thread divides and checks
  the template's thresholds (a few dozen). Watched means read by a gauge or a condition, which
  the bake knows: today, faction happiness alone. Any other average is computed on demand when
  an entity is inspected, for display only. Set aside: every N ticks in a pass of its own (a
  lagging, stepping average and one more pass over every unit), a running sum updated on each
  change (as costly, since the decay moves every value every tick, with drift to guard), and
  every template stat watched (work for averages nothing reads). Changed in e1-0b: what's
  watched is declared, no longer inferred from what reads it: a template averages what an
  `average` line in a `shared` block gives it (decisions 310 and 314), only for a stat with zones
  (decision 330), and a read with no average there is left out with a warning (decision 329). The
  sums and the pass are this decision's; `ThresholdsSystem.Settle` then averages level by level
  (decision 313).
- **An entity holds its `while`s as bits, the data's in a fixed array and generated ones in an
  overflow list** (decided 2026-11-03, decision 199; widens decision 194 to traits and
  conditions generated in play, and replaces decision 154's child entity per source for
  conditional traits). Every `while` is numbered in one registry: the bake numbers the data's,
  wherever written (a zone, a named trait an effect may add, a building), and a `while`
  generated in play (a procedural quest, a generated reward, a rule the game composes) gets the
  next number on the sim's thread between two passes; the registry is saved. Per entity, two
  bits a `while`: `present` (it has the trait carrying it: from its template, an effect or
  another `while`'s grant) and `holds` (present and its condition true: its grants apply). The
  data's `while`s are a fixed bit array on every entity, so a flip is a bit write on any worker
  and a famine is a million of them, split; an entity given a generated `while` gains an
  overflow component, a short list of (number, present, holds), the one structural change, on
  its first generated `while` only. A flip recomputes the entity's sums whole from what holds
  (decision 175's rule: nothing added or subtracted, nothing drifts), and the inspector's trait
  list is read from the bits (decision 178): they are the entity's trait set (decision 194),
  ready for profile rows. Chains (a `while` granting a trait carrying another) flip one bit at a
  time; the loader refuses cycles at their line, as for `include`. Left to c1's implementation:
  the overflow list's capacity and what happens past it. Set aside: spare bits on every entity
  for generated ones (memory on every entity whether anything is generated, and a cap a
  procedural game reaches), a list per entity for every `while` (the common case slowed: a
  famine searching each unit's list), and a child entity per grant held (a structural change a
  flip: two million in a famine's tick, against decision 49).
- **A flip reaches the `while`s reading it through a dependency index, one step a tick**
  (decided 2026-11-03, decision 200). For each input of a condition (a threshold, a trait, a
  template's average), the index lists the `while`s reading it and their scope (the same
  entity, or every entity below a template). After the threshold pass, the inputs that flipped
  re-evaluate those `while`s only: a unit's on that unit, a template's on the entities below it,
  both split over the workers like a pass. An effect adding or removing a trait flips its
  `while`s' `present` bits the same way, on a unit or a template. A chain (a grant whose trait a
  `while` reads) advances one step a tick, as decision 173's grants do: the tick's cost stays
  bounded whatever the data or a generator makes, and the order is the same everywhere; at 20
  ticks a second a five-step chain takes a quarter of a second. The index grows in play like the
  registry (decision 199): a generated `while` adds its inputs on the sim's thread between two
  passes, a generated threshold joins the threshold pass with its bit in a fixed array or an
  overflow list; the workers only read it. It isn't saved: it's rebuilt from the saved registry.
  Set aside: resolving chains to a fixed point within the tick (a tick's cost set by the longest
  chain, against decision 173) and re-evaluating every `while` of an entity with any flip (a
  faction's flip re-reading every `while` of every unit in it).
- **c1's steps and first users** (decided 2026-11-03, decision 201). No unit, faction or family used
  `while` (only buildings and resources, sections not built yet), so `GD.yaml` gains two, with named
  traits for their grants: `families.brute` holds `berserk` (attack +20 %) while furious, its own
  zone; `factions.skeleton` holds `fear` (joy decaying 50 % faster) while the skeleton faction is
  furious on average. Their values are placeholders; a skeleton's fear of dogs waits for positions
  (a TODO beside it). Steps, each reviewed and committed: c1a, zones lowered (decision 198) with the
  registry (the holds bits come with the first `while` that isn't a zone's, decision 203), the zones
  pass made the threshold pass and the grants service the `while` service, every zones and grants
  test passing unchanged; c1b, `while` read by the loader (conditions, thresholds, scopes, errors at
  their line, cycles refused); c1c, change-driven evaluation on the unit itself (decision 200) and
  the trait list showing each `while` with its source; c1d, templates (decisions 196 and 197). Left
  to their first caller: `while`s generated in play with the overflow list (decision 199), and
  `scope: camp` (no camp entity yet). The old checker accepts `include` in `grants`, checking its
  shape only. Set aside: the goblin market first (the buildings section, a larger slice) and test
  data only (against decision 147, nothing to see in `run`).
- **A threshold's margin is optional and 0 without one, as a gauge's** (decided 2026-11-03,
  decision 202). `when: { stat: needs.hunger, below: 20, margin: 2 }`; without `margin`, the
  threshold flips exactly at its bound, as a gauge without one does (`GaugeEntry.Margin`). One
  rule for both, nothing implicit; a threshold that flickers shows in `run --events` and the
  trait list. Set aside: a margin required on every threshold (two rules, and a margin for
  nothing on a value that only moves one way) and a default derived from the stat (a hidden
  number the data doesn't show).
- **An entity's `while` bits are one component sized by the bake** (decided 2026-11-03, decision
  203). A gauge's zones need no bits (its zone index says which of its `while`s holds, decision
  198); every other `while` of the data has a `present` and a `holds` bit in one component per
  world whose size the bake computes, a whole number of 64-bit words (two words for 64
  `while`s), registered by size at load: `loum_ecs_component_new` already takes a size and an
  alignment, so nothing native changes. The binding gains, in C#, a component known by its id
  rather than a C# type (no `ComponentIndex<T>`), a query term on it, and a chunk read as a span
  of words with the row's stride, kept in `Loum.Ecs` and checked as other terms are. Exactly the
  data's size, no cap, no blocks; a flip is a bit write in that column, split over the workers.
  Set aside: 64-`while` blocks as pairs `(WhileBits, block k)` (the stats' pattern and no binding
  work, but a rounding to 64 and one more term per block) and a fixed C# type with a cap (a
  limit in the code, and its full size on every entity).
- **A condition is evaluated as a postfix list of operations** (decided 2026-11-03, decision
  204). The bake, or a generator in play (decision 199), turns each condition into an array of
  small structs (a code and an operand) in postfix order: `[{ is: brute }, { any: [{ has:
  furious }, { stat: needs.hunger, below: 20 }] }]` is `IS brute · HAS furious · THRESHOLD
  hunger<20 · OR · AND`, read by a small interpreter with a stack of booleans. Nothing allocated,
  contiguous in memory, the same on every worker; a generated condition is one more array, so
  the data, mods and generation share one path; and the list prints back as the YAML it came
  from, for the inspector and the tests. Fast enough since it runs on change only (decision
  200). A baked fast path may follow: for our own data's conditions only, the bake would emit a
  C# method each (the JIT turning `has furious` into a bit test), mods and generated conditions
  staying interpreted, and a test running every data condition through both over many states.
  c1c builds the interpreter alone with a benchmark of a famine's spike (a million evaluations,
  about 20 to 40 ns each interpreted against about 5 baked, to measure); the fast path comes
  right after if that benchmark asks for it, the interpreter then its oracle. Set aside: a tree
  of C# objects (pointers chased and virtual calls over a million units), C# generated per
  condition as the only form (no path for conditions made at load or in play), and both paths
  from the start (a generator written before a measurement says it's needed).
- **A scope is a relative level or a qualified id** (decided 2026-11-03, decision 205). A
  condition reads its subject and a `while`'s grants go to its receiver, both named by the same
  words: `self` (the entity), `type` (its unit type, `units.grunt`), `faction` and `family`,
  always the levels of the entity's own chain, so one `while` serves every faction; or a named
  template written with its section, `factions.goblin`, `families.brute`, as a gauge is named
  (`needs.hunger`), checked at load and never ambiguous (`skeleton` is both a faction and a
  unit). `camp` is reserved and refused until a camp exists. The data header's `goblin` example
  becomes `factions.goblin`. Set aside: bare ids (ambiguous once two sections share an id, so
  adding an id elsewhere could break a scope) and qualified ids only (no way to say "this
  unit's faction" once for every faction).
- **`is` names an entry with its section** (decided 2026-11-03, decision 206). `{ is:
  factions.goblin }`, `{ is: [units.troll, factions.orc] }`: one rule with the scopes (decision
  205), never ambiguous (`goblin`, `skeleton` and `troll` are each both a faction and a unit),
  checked at load. `GD.yaml`'s bare `is` (in buildings, resources and requests, sections not read
  yet) are rewritten, and the old checker takes the qualified form. `recruited` keeps a bare
  faction id: it only ever names a faction. Set aside: bare ids with the ambiguous ones refused
  (two rules, and an id added in another section breaking an existing `is`) and bare ids with
  the nearest level winning (an implicit rule: `is: skeleton` silently the unit).
- **A threshold is written `at_least` or `below`** (decided 2026-11-03, decision 207). `when: {
  stat: needs.hunger, below: 20, margin: 2 }` is on under 20 % and off again from 22 %; `{ stat:
  needs.joy, at_least: 80 }` is on from 80 % included. Each word says whether its bound is in:
  the two sides of a gauge's bound (`from: 20` is on at 20), so a threshold and a zone's boundary
  are one thing to the engine. The margin always lies outside the condition: `at_least 80,
  margin 2` turns off below 78. One of the two, never both, in the stat's design unit; a range
  is a list of two (`[{ ..., at_least: 20 }, { ..., below: 50 }]`). Set aside: `above` and
  `below` (`above: 20` read as > 20 by some and >= 20 by others) and operators as keys (`"<":
  20`, quoted symbols a designer reads less easily).
- **A game names its relative scopes on its sections** (decided 2026-11-03, decision 208).
  Loum knows `self` (the entity) and `type` (its own entry); every other level of a chain is the
  game's: `[Section("factions", Scope = "faction")]` makes `faction` mean the entry of that
  section in the subject's chain. The generator checks the word as the rest of the declaration
  (snake_case, never `self`, `type` or `camp`, LOUM1220), the game's shapes combined refuse two
  sections declaring one word (`DataShapes.Combine`), and a game without factions
  names its own (`tribe`, `clan`) without touching Loum. Set aside: a word derived from the
  section's key (`families` → `familie`: plurals aren't a rule) and a list in `GameDefinition`
  (away from the section it describes, checked at run time).

- **An entity's traits are a bitmap: `has` is one bit test** (decided 2026-11-03, decision 209;
  built in c1c). One bit per named trait of the data, zones' included, in a component the bake
  sizes as decision 203's; a template (a faction) has its own, read by a condition scoped to it.
  The bits are set where traits change and nowhere else: from the template at spawn, by the
  threshold pass when a zone changes, by the `while` service when a grant comes or goes, later
  by effects. That is the entity's trait set (decision 194) and its one change point (decision
  195): a flipped bit is what the dependency index (decision 200) and, later, profile rows
  listen to. A trait generated in play (decision 199) gets the next number on the sim's thread
  between two passes, and its bit lives in an overflow list on the entities that get it, the
  data's in the fixed bitmap, as for `while`s. Set aside: `has` computed from each trait's
  sources at every evaluation (no memory, but a cost per source and no change point to listen
  to, against decision 195) and a bitmap for traits changing in play only, the template's read
  from its sources (a few bits saved for two paths to test).
- **A unit has the traits its templates hold** (decided 2026-11-03, decision 210; built in
  c1c). `has: rage` on a unit tests its own bit, then its unit type's, its faction's and its
  family's: four tests at most, a chain being short and fixed. As decision 154 says, a trait on
  a template is one instance there, whatever the units below: a template gaining or losing one
  writes no unit's bitmap, and only the `while`s reading it are re-evaluated, through the
  dependency index (decision 200), split over the workers. The inspector lists it with its
  source (`rage`, held by `brute (families)`), and its modifiers reach the units as a template's
  always do (decision 153). Set aside: the template's bits copied into each unit's (one bit
  test, but a million writes when a family flips, and two places to keep in step) and `has`
  reading its scope's own bits only (a unit with the modifiers of a trait it doesn't have,
  against decision 154 and the inspector).
- **A grants block counts its holders, and stacks only when the data says so** (decided
  2026-11-03, decision 211; built with templates in c1d). Several holders can feed one receiver
  only through a template (two markets granting to their faction, every unit to its faction) or,
  later, effects. The receiver keeps a count per (`while`, block): +1 when a holder's `while`
  starts holding, -1 when it stops. By default the block's grants apply once while the count is
  above 0 (two markets, +10 %); `stacks: 5` in a block applies them once per holder up to that
  many (two markets, +20 %), always with a maximum, so a thousand holders can't run a stat
  away. The trait's bit means "held at least once" either way (decision 209), so `has` and the
  bitmap don't change; the inspector shows "held through 2 markets", or "×2" for a stacking
  block. Stacking multiplies the grant in the sums, and a later profile row (decision 190) keys
  on the count too, fine for templates, a few dozen. Set aside: once only (a design wanting
  "the more markets, the more bonus" with no way to say it) and stacked always (unbounded by
  default, dangerous with many holders).
- **A `while`'s receivers are on its grants: one condition, several receivers** (decided
  2026-11-03, decision 212; changes decisions 196 and 205's item-level `scope`). `grants` is a
  block or a list of blocks, each with an optional `scope`, `self` by default: `grants: [ {
  scope: faction, modifiers: [...] }, { include: [busy_market] } ]`. A single map stays one
  block for `self`, so `grants: { include: [berserk] }` reads as before; the `scope` beside
  `when` goes, the receiver written once, next to what it receives. The engine keeps one `while`
  with its (receiver, grants) pairs, its condition evaluated once for all. Set aside: grants
  keyed by receiver (`grants: { faction: {...} }`, scope words beside a block's words at one
  level, ambiguous) and the item-level `scope` kept (the condition repeated, and evaluated
  again, for each receiver).
- **Thresholds are evaluated in c1c, with a test user in the data** (decided 2026-11-03,
  decision 213). c1c lowers each threshold of a `while` into a hidden zone the threshold pass
  checks every tick (decision 198), with its bit of memory per entity for the margin (decision
  202), shared by every `while` testing the same one, so conditions are whole from c1c on.
  `GD.yaml`'s goblin faction gains its first user: `{ stat: needs.joy, at_least: 90, margin: 2
  }` grants `cheerful` (happiness +5 %, a placeholder). A `while` written on a template is held
  by each unit below it, its `self` the unit, as the brute's and this one say. Set aside:
  thresholds when a datum first uses one (the user's choice: conditions whole sooner, a test
  user written for it) and a step of their own between c1c and c1d.
- **An entity shows what's active; the data's encyclopedia shows everything** (decided
  2026-11-03, decision 214). On a unit, a building or anything in play, the inspector lists only
  the traits it holds now: its template's, its zones', and those of the `while`s that hold, each
  with its source (`cheerful`, while joy at least 90 %, from `goblin`); a `while` that doesn't
  hold isn't shown. Everything the game holds, conditions included, is the encyclopedia's: a
  view of the data per entry, every `while` with its condition and its grants, which is the
  trait tree (decision 166) the `traits` command already prints. `Sim.TraitsOf` returns the
  active lines, `GameData.TraitTree` the entry's whole tree. Set aside: a dimmed section of
  `while`s that don't hold on the entity (what could be, mixed into what is) and every `while`
  in the entity's list with its state.
- **After c1, effects; then movement** (decided 2026-11-03, decision 215). Effects adding and
  removing traits (a decree, a doctrine, a request's outcome, on a unit or a template) come right
  after c1: the third source of decision 194, in decision 195's order, bringing the traits generated
  in play and their overflow lists (decisions 199 and 209), so stat, trait and condition work end to
  end. The movement slice follows, the first gameplay seen in Godot. Set aside for now: profiles and
  16-bit columns first (reworked when effects arrive, decision 195) and splitting the game's own
  systems over the workers as Loum's passes split (Messy.Game's queries generated for it, useful
  once Messy has heavy systems).
- **The `while` service finds what flipped by comparing a unit's trait bits with those it last
  saw** (decided 2026-11-04, decision 216; built in c1c). Each unit keeps a `Seen` copy of its
  trait bits (decision 209) as of its last evaluation; the service XORs the two, a 64-bit word at a time, and
  re-evaluates only the `while`s the dependency index (decision 200) lists for the bits that
  differ, then copies the bits it evaluated against into `Seen`. Writers (the threshold pass, the
  service's own grants, effects later) only write the trait bits, the one change point of
  decision 195, so no writer can forget to report a flip. A grant that flips a trait shows in the
  next tick's comparison: a chain advances one step a tick by itself. On a tick after a grant
  flipped something, the service compares every unit, not only the marked ones: one pass, on
  those ticks alone. A spawned unit is evaluated whole on its first tick, every `while` it has, so a
  condition true with nothing flipped (`not: { has: furious }`) holds from the start. The fixed
  traits of a unit's templates are one shared bitmap on its prefab, their chain's union, read once
  a chunk (every row of a chunk has the same prefab): `has` is two bit tests, and a template
  changing in play (c1d, effects) rewrites the few prefabs below it, never a unit's bits (decision
  210). Decision 199's `present` bit isn't stored: a `while` is present while the subject has what
  carries it, its entry (an `is` bit of its template) or its named trait (a trait bit), and that
  test is its compiled condition's first step, so a trait granted or lost re-evaluates the
  `while`s it carries through the same index, with no second copy to keep in step. Set aside: a
  `Changed` column each writer sets (as exact and as costly, but each writer
  must remember it, and one that forgets misses a re-evaluation silently) and re-evaluating
  every `while` of a marked unit (no memory, against decision 200's index, and chains still need
  their own signal).
- **A threshold is a hidden trait bit, checked per stat in the threshold pass** (decided
  2026-11-04, decision 217; built in c1c-3, settles decision 213). Each distinct threshold of the
  data (stat, `at_least` or `below`, bound, margin), shared by every `while` testing it, gets a
  hidden trait's bit in the unit's trait bits (decision 209). After the gauges, one loop per stat
  with thresholds checks all of them against the value as read (decision 152): a bit on turns off
  once the value is past its bound by the margin, a bit off turns on at its bound, so the bit is
  both the condition and the margin's memory. One bit per threshold per unit, one pass per stat
  whatever its number of thresholds, and a flip is seen by the `while` service's comparison
  (decision 216) with nothing more to wire. No event: a threshold shows through the `while`s it
  turns on, in the inspector and `run`; events for one can come if a designer needs to watch it.
  Set aside: a hidden gauge per threshold (an `int` per unit and a pass per threshold, and hidden
  zone events to filter) and thresholds merged into their stat's gauge as more cuts (its zones
  and events changing for reasons the designer didn't write, and nothing for a stat without a
  gauge).
- **Every cycle through `while`s is refused, conditions included** (decided 2026-11-04, decision
  218; completes decision 199's "the loader refuses cycles"). The graph's nodes are traits; a
  `while` links each trait it reads (`has`, at any scope) and the named trait carrying it to every
  trait its grants give, their includes with them; a trait links to what it includes. A cycle with
  a `while` in it is an error at the `include` closing it, as an `include` cycle is: it catches
  the `while` that flickers (`{ not: { has: focus } }` granting `focus`, on and off every tick, and
  every unit visited every tick) and the pair that latches (`a` granting `b`, `b` granting `a`,
  on forever once started). A `while` generated in play is checked against the same graph when
  it's added, and refused if it closes a cycle. A deliberate latch is written with its cause
  (`while furious`), the margin giving the hysteresis. A loop through values (a `while` reading a
  stat its grants change) isn't a cycle of traits: left to a warning, later. Set aside: refusing
  only cycles through a `not` (latches kept as self-sustaining states, which only end when the data
  changes) and detecting flicker in play (a runtime cost, harder to keep deterministic, and the
  bug found in play rather than at load).
- **A trait counts once, whatever its sources** (decided 2026-11-04, decision 219; extends
  decision 211's "once by default" from several holders to every source). A unit given one trait
  by its template, a zone and two `while`s holds it once: one bit (decision 209), one bonus, one
  line in the inspector listing its sources. Its own sums are the modifiers of each trait it
  holds in play (its zones' and grants' bits, each trait's own modifiers once, its includes
  having their own bits), the traits its template already has skipped since the template counts
  them (decision 153), plus the modifiers a grant block writes itself, with no trait, per
  `while` holding. Zones and grants are then one rule: the sums are read from the bits. Stacking
  stays `stacks: N` on a grants block, written and capped (decision 211, c1d). Set aside: each
  source adding its modifiers (stacking by default, against decision 211, and the bit and the
  bonus disagreeing on what's held) and once per `while` plus the template once (two `while`s
  granting one trait still doubling it).
- **A threshold is false on a unit without its stat, and an error when no unit below the
  `while`'s template could have it** (decided 2026-11-04, decision 220; built in c1c-3). A
  `while` written on a template is held by every unit below it (decision 213), and a mixed
  template may cover unit types without the stat: on those the threshold's bit stays off, so `{
  not: { stat: ... } }` is true there. When the sim is built, a threshold whose stat no prefab
  below its template has, from what their bakes gave them, is an error at the `while`'s line
  (`needs.joy` is on no unit below `families.brute`: this threshold can never be true), catching
  the typo or the stat removed from a unit type. A condition generated in play gets the same
  meaning: no stat, no bit. Set aside: an error as soon as one unit below lacks the stat (a mixed
  template could never carry such a `while`, the data duplicated per type) and always silently
  false (a typo leaving a dead `while` with no message).
- **A `while` that would flicker through its own stat is an error, computed exactly** (decided
  2026-11-04, decision 221; built in c1c-3, completes decision 218's loop through values). For a
  `while` whose condition reads a stat (a threshold, or a zone of its gauge) and depends on it
  (through `all` and `not`, parity resolved over the whole condition; under an `any`, another item
  may keep it), the value modifiers (flat and percent) its grants put on that stat, its granted
  traits' included, are simulated around the bound for each unit type that can hold it, with that
  type's chain's own value modifiers on the stat (a granted trait the chain has already adds
  nothing, decision 219): if they push the value as read back out of the condition by more than
  the margin, it would switch every tick, and that's an error at its line with the numbers (`joy −5 % at 90 %
  pushes it below 88 %: it would switch every tick; widen the margin or change the grant`).
  Modifiers pushing the other way, or by less than the margin, are fine and say nothing; decay
  modifiers aren't checked (a slow loop, "starving makes hunger fall slower", is a design). What
  changes in play (a zone's or another grant's modifiers) and the stat's limits aren't known at
  load and are left out. A condition generated in play gets the same check when it's added. Set aside: a warning whenever
  a `while`'s grants touch the stat it reads (noisy on legitimate designs, with no way to silence
  one known to be fine) and nothing at load (a flicker found in play, and every unit visited
  every tick).
- **A stat joins the sums when a rule first changes it, generated ones included** (decided
  2026-11-04, decision 222; built with effects, decision 215). The `while` service sums, and the
  stats system's second pass computes, only the stats some trait held in play or some grant block
  changes (decision 173); the data's are known at the start. A trait or `while` generated in play
  that changes a stat none did before adds that stat's sums query and its place in the second pass
  on the sim's thread between two passes, as generated rules are added (decisions 199 and 200), so
  marked ticks pay only for the stats something can change. That path runs only in play: it gets
  its own tests (a generated rule on a new stat, its first tick, a save and load after it). Set
  aside: every stat summed from the start (one more pass per stat on every marked tick, for stats
  nothing may ever change) and generated rules limited to the stats the data's rules change (a
  hidden limit on generation).
- **Chains settle within the tick, at most 8 steps deep** (decided 2026-11-04, decision 223;
  replaces decision 200's one step a tick). Decision 200 spread chains over ticks because a chain
  could be any length or circular; with cycles refused (decision 218), the longest chain is known
  at load: the deepest path of `while`s in the graph of traits. After the evaluation pass, the
  units whose grants flipped are evaluated again, until nothing flips: a grant shows the tick its
  cause does, and a condition never sees a cause and its grant out of step (the red team's
  phantom: `[ { has: a }, { has: tense } ]` holding one tick as serene's `a` lagged). The loader
  refuses a chain deeper than 8 steps at the grant closing it, so a tick's worst cost is known; a
  generated rule faces the same check when it's added and is refused past it, the generator
  asking first (`CanAdd`) so it never meets the refusal blind. The cross-tick "pending" flag goes,
  and its save caveat with it. Set aside: one step a tick (flat cost, but one-tick phantom states
  a designer has to know about) and settling uncapped (a generated chain of 50 steps costing 50
  passes in one tick).
- **The `while` service compares what a unit has, its template's traits included** (decided
  2026-11-04, decision 224; completes decision 216 for decision 210's templates). `Seen` holds the
  unit's own trait bits OR its template's, as last evaluated, and the comparison uses the same OR,
  so it keeps its size. A template changing in play (c1d, effects: a decree on a faction) changes
  its companion only (decision 238 amends "rewrites the few prefabs below it") and asks for one
  pass over their units; each unit's comparison then
  finds the flip as it finds its own, through the same index and the same settling (decision
  223). One change point for every source of a trait, and a trait generated onto a template needs
  nothing more. Set aside: a separate path evaluating the template's readers directly (a second
  way to notice a change, `Seen` no longer what the unit was evaluated against) and copying the
  template's traits into each unit (decision 210's set-aside: a million writes when a family flips).
- **An entity's overflow list has a fixed capacity, set per game** (superseded by decision 254:
  invented traits have no limit) (decided 2026-11-04, decision
  225; settles what decision 199 left to c1's implementation; built with effects). The overflow
  component holds N entries of (number, held) inline, sized like the other components of words,
  N in the sim settings, 8 by default. Grants are written by the workers during the evaluation,
  which neither allocate (decision 49) nor change an entity's components, so the list can't grow
  there: past N, a generated grant is refused, `CanAdd` saying so beforehand, as for a cycle or a
  chain's depth (decisions 218 and 223). No allocation, the same on every worker, deterministic,
  the worst memory known; a game needing more raises N in its data. Set aside: an inline part
  spilling into a world-wide store (no cap, but a second storage path, grants deferred to the
  sim's thread, and a part of the save only procedural play exercises; it can come later behind
  the same component) and a fixed reserve of bits on every entity (decision 199's set-aside).
- **The trait list and the inspector show design units; the dump keeps sim units** (decided
  2026-11-04, decision 226; built in c1c-3; a stat has no unit since decision 284, so it prints
  as a number until its `look` says more). Each value is printed in its field's design unit,
  which its declaration already says (`[Percent]`, `[Rate]`, `[Count]`): a threshold `at_least:
  90 %, margin: 2 %`, a need `start 50 %, decay 0.5 % every 1 s`, so the trait tree (decision
  166), the `while` lines (decision 214) and `run --unit` read like the YAML, as decision 204 asks
  of a condition printed back. The bake's dump stays in exact integers, its job being comparison
  (decision 116). Set aside: sim units everywhere (`9000` read for 90 %, rates as puzzles in the
  inspector Godot will show) and both side by side (long lines, a developer's format shown to
  players).
- **A rate reads as written, then per second** (decided 2026-11-04, decision 227; built with
  decision 226). The trait list prints a rate as the data writes it and its per-second figure
  beside it: `decay 1 % every 2 s (0.5 %/s)`, the ticks turned back into seconds with the sim's
  tick rate, at most two decimals. The designer finds the line they wrote, and two rates compare
  at a glance. Set aside: as written alone (`1 % every 2 s` against `3 % every 5 s` not
  comparable at a glance) and per second alone (not what was written, and a slow rate reading
  `0.003 %/s`).
- **A rate's time is rebuilt from its ticks, in the largest exact unit** (decided 2026-11-04,
  decision 235; settles how decision 227's "as written" is printed). The printer turns a rate's
  ticks back into seconds with the sim's tick rate, then into minutes when the time is a whole
  number of them: 6000 ticks at 20 per second print `5 m`, 200 print `10 s`, 90 s stays `90 s`.
  A value from the data, one a modifier changed in play and one procedural content generated
  print alike, and the runtime keeps no text for display. Only the spelling can differ from the
  YAML's (`every: 60s` prints `1 m`), never the time. Set aside: each value's YAML text kept and
  printed verbatim (strings carried for display, and a second path anyway for values with no
  text) and seconds always (`5m` reading `300 s`, harder to find in the data).
- **A rate's per-second figure keeps two significant digits** (decided 2026-11-04, decision 236;
  amends decision 227's "at most two decimals"). The figure beside a rate is rounded to two
  significant digits, with at least two decimals, trailing zeros dropped: today's rates read
  `0.05`, `0.1`, `0.2` and `0.033 %/s`, and a slow one, 1 % every 10 m, `0.0017 %/s`, never `0`.
  Every line stays per second, the unit the data's other rates use, so two rates compare at a
  glance. Set aside: at most two decimals (a rate slower than 1 % every 200 s reading `0 %/s`)
  and per minute (round figures today, but large ones for fast rates later, and a unit apart from
  the data's per-second rates).
- **Templates and their units settle in one loop, within the tick** (decided 2026-11-04,
  decision 237; extends decision 223 across levels, built in c1d). A tick's evaluation runs: the
  threshold pass (units' zones, and the sums of the watched averages, decision 197); then the
  templates (a few dozen, on the sim's thread: their averages divided and checked, their
  `while`s evaluated on their companions, decision 228); then the units whose `while`s read a
  trait that flipped, through the dependency index. A unit's grant to its template (decision
  211's holders) changing the template's count sends the loop back to the templates. Every step,
  a template's or a unit's, counts toward the same limit of 8 (decision 223), so the inspector
  never shows a furious faction whose units don't fear yet, nor a market holding whose faction
  hasn't gained. The loader already counts these steps: its graph of traits (decision 218) links
  a `has` at any scope and a grant to any receiver, so a cycle or a chain across levels is refused
  at its line as one within a unit is; it can refuse a loop only two scopes sharing a trait make
  look like one, the safe side. Set aside: templates first and grants up to them a tick later
  (two rules, a chain going up then down taking several ticks) and templates at the end of the
  tick (a faction and its units disagreeing for a tick at each flip).
- **Units read their templates' live traits through a link to the companions** (decided
  2026-11-04, decision 238; settles decisions 224 and 228 together, built in c1d; its link
  replaced by Flecs relationships in r2, decision 255). Each prefab
  holds, in a shared component set when the sim is built, the companion of each entry up its
  chain (unit type, faction, family). Once per chunk the `while` service reads those few
  companions' live bits and ORs them with the prefab's static `Template`; a condition with a
  scope (`has: furious, scope: faction`) reads its level's companion and that entry's static
  traits alone. The companion is the one place a template's live state lives: nothing copied,
  nothing to keep in step, a save holding the companions only. A few reads a chunk, not a unit:
  about 3,000 a tick for a million units. Set aside: copying a companion's bits into the prefabs
  below it (decision 224 as first written: live state on the static prefab, rebuilt after a load,
  and per-level copies still needed for scopes) and a table on the C# side from prefab and level
  to companion (sim structure outside Flecs, against decision 72, out of the kernels' reach).
- **A template with no living unit has no average: no zone, no threshold bit** (decided
  2026-11-04, decision 239; completes decision 197, built in c1d). When a watched template's count
  of living units is 0 (the last one died, or none spawned yet), its gauge gives it no zone trait
  and a threshold on its average leaves its bit off, so `{ not: ... }` of it is true: decision
  220's rule for a unit without the stat, no value, no bit. The first unit back makes the next
  tick's average, and the zones return through the usual path. The inspector and `run` show "no
  units" in place of a number. A `while` holding through `not` on an empty template grants to no
  unit, so it changes nothing anyone sees. Set aside: the last average kept (a wiped-out faction
  furious forever, a value from units that no longer exist, saved frozen) and the stat's start
  value (an invented figure, and which one when the unit types below start differently).
- **Units' grants up to a template are counted per worker, summed after the barrier** (decided
  2026-11-04, decision 240; settles how decision 211's counts are kept, built in c1d). During the
  `while` evaluation each worker adds its +1s (a holder's `while` starting to hold) and -1s
  (stopping) into its own small array, one slot per (template, grants block) the bake knows can
  be fed from below. After the barrier, the sim's thread adds the arrays into the companions'
  counts, and the templates take their turn in decision 237's loop. Decision 197's pattern for
  averages: no shared write, no atomics, the same counts on any number of threads. A holder that
  dies or despawns while holding gives its -1, and one spawned already holding its +1; a test
  recounts every block from the units' `Holds` bits after spawns, deaths and flips and compares.
  Set aside: atomic increments on the companion (every worker contending for one faction's
  counter when a famine flips a million units, and a worker writing another entity) and a
  recount every tick (every unit read for each block even when nothing changed, and a full scan
  again for each turn of decision 237's loop).
- **A scope a holder's chain lacks is false there; an error when no holder can reach it**
  (decided 2026-11-04, decision 241; completes decision 208 as decision 220 does for stats, built
  in c1d). A `while` written on a template is held by every unit below it (decision 213), and a
  mixed template (a family over unit types with a faction and others without) may cover holders
  whose chain has no entry of the scoped section. On those, a condition scoped there is false, so
  `{ not: ... }` of it is true, and a grant to that receiver goes nowhere. When the sim is built,
  a `while` with a scope no holder below its template can reach is an error at its line (`scope:
  faction`: no unit below `families.beast` has a faction), catching the typo or the misplaced
  `while`. One rule for what isn't there, a stat or a level: no value, no bit. Set aside: an error
  as soon as one holder lacks the level (a mixed template never carrying a `while` that reads its
  factions, the data duplicated per faction) and falling back to the nearest level that exists
  (`scope: faction` silently reading a family, the line no longer saying which entity it means).
- **c1d builds the flow down from templates; the flow up comes with buildings** (decided
  2026-11-04, decision 242; splits decision 201's c1d). c1d builds what the data uses today:
  companions (decision 228), watched averages and their zones (decisions 197 and 239), templates
  evaluated before their units in the tick (decision 237), units reading their templates through
  the link (decision 238) and scopes a chain lacks (decision 241), with `factions.skeleton`'s
  `fear` while the faction is furious on average as its user in `run`. Grants up to a template
  (decision 211's holders, decision 240's per-worker counts, decision 237's loop back up) wait for
  their first user, the goblin market (`grants: { scope: faction }`), when buildings come; until
  then the loader reads them and reports them as not in the sim yet, as now. Set aside: both flows
  in c1d (the up flow, its counts and the deaths and spawns they must get right, with no user in
  `run`: decision 147's set-aside) and a placeholder upward grant in `GD.yaml` (a rule invented
  for the code, to remove when the market comes). Built in e1-0d: a threshold at a template's
  scope, new until then, has its first user (decision 336), a unit's `{ stat: morale.value,
  below: 40, scope: faction }` reading its faction's own stat or average; grants up still wait
  for buildings.
- **`run` shows templates as it shows units: table, events and a trait list** (decided
  2026-11-04, decision 243; extends decisions 157, 163 and 178, built in c1d). The table every
  few ticks gains one column per watched average, named by its template and stat (`skeleton
  happiness`), with its value and zone (`8.5 % furious`, or `no units`, decision 239); only
  watched averages get one, so the table stays narrow. `--events` prints each template's zone
  changes beside the units' (`tick 640: factions.skeleton enters furious`). `--template
  factions.skeleton` prints that template's trait list at the end, in `--unit`'s format: its
  zones and the `while`s it holds, each with its source; `--unit` already shows a granted `fear`
  with its. Set aside: `--template` alone (when the faction turned furious, or whether it
  flickered, unseen without rerunning) and the events alone (no value between changes, and the
  template's traits not shown). Changed in e1-0b: every average is declared (decision 314),
  `GD.yaml`'s happiness line giving one to every family, faction and unit type, so the table shows
  the averages of the factions the run plays and their families, in the data's order, and of
  `--template`'s template, and `--events` their zone changes only; a template asked for with
  `--template` and not played shows `no units`. Changed in e1-0d: `--template` lists each of the
  template's own stats (decision 334) after its averages (`SimContent.TemplateTraitsOf`,
  `GameData.OwnStatLine`): its zone's line with `own morale.value, 66` as its source,
  `morale.value: 60` for a stat with no zones or before its first tick, `pride.value: not held`
  for one gained in play while its trait isn't held. The table gains no column: a type's own stat
  is no average (decision 335), its value counted in the level above's average and shown by
  `--template`.
- **Every entry with a prefab gets a companion, made when the sim is built** (decided 2026-11-04,
  decision 244; settles which templates decision 228 means). Every unit type, faction and family
  gets its companion, read or not, so the link (decision 238) is whole: each level up a chain has
  one, and no read checks for a missing one. A decree on any faction or a `scope: type` read later
  needs no new rule. The cost is a few dozen nearly empty entities: their bits, and an average's
  slots only where one is watched. Gauges' prefabs hold units' zones, no template's state: they
  get none. Made before the prefabs, in the data's order, so each prefab links to them as it's
  made. For saves: a companion's state (`Loum::LiveTraits`) is saved and the companion named by
  its entry's key; the link holds Flecs ids, so it's static on the prefab and rebuilt with it
  whenever a sim is made or loaded, never saved (decision 72). Set aside: companions only for the entries something reads in
  play (holes in the link, and which entities exist, so what a save holds, changing with each
  reader added to the data) and companions made on first use (entities created mid-tick, maybe
  from a worker, their ids depending on the order of play).
- **c1d is built in three steps** (decided 2026-11-04, decision 245; with decision 242's scope).
  c1d-1, companions and the link (decisions 228, 238 and 244): a companion per entry at sim build
  and each prefab's shared link to those up its chain, no behaviour changed, tested by structure
  (every link present, the same ids on every run). c1d-2, watched averages and their zones
  (decisions 197 and 239): the threshold pass's per-worker sums, the sim's thread dividing and
  giving each companion its zones, `no units` when empty, and `run`'s columns and template events
  (decision 243), the skeleton faction turning furious in `run`. c1d-3, units reading their
  templates (decisions 237, 238 and 241): scoped conditions reading the companions once a chunk,
  templates evaluated before their units, a scope a chain lacks false there and an error when no
  holder reaches it, and `--template`, skeletons gaining `fear` while their faction is furious.
  Each step reviewed and committed, all tests passing. Set aside: two steps (structure and
  behaviour reviewed together in the first) and one (c1's largest diff, a mistake in the
  companions found only once everything depends on them).
- **A scoped read notices a flip through a snapshot per prefab** (decided 2026-11-04, decision
  246; completes decision 224 for scopes, built in c1d-3). A condition scoped to a template
  (`has: furious, scope: faction`) tests that level's bits alone, which are in neither the unit's
  bits nor `Seen`. The `while` service keeps the view of each companion it last evaluated units
  against: one snapshot per companion, which every prefab linking it shares (as built, the same as
  one per prefab, since every chunk is looked at in the first pass). When a companion's view
  differs from it, the units of every prefab whose link reaches that companion at a scope, and
  whose `while`s read a flipped trait there, are re-evaluated, through the dependency index keyed
  by scope and trait, within decision 237's loop; then the snapshot takes the new views. A chunk
  finds its companions in its prefab's link (decision 238), read shared; since r2, up its scopes'
  relationships, each companion's flips beside its view in its `View` (decisions 255 and 268). A few words a companion,
  a few dozen companions. Set aside: each unit's `Seen` widened to every scoped
  level (four times the bits a million times over, for what a prefab's units all share) and every
  unit below a template re-evaluated on any change of its companion (decision 200's set-aside:
  `while`s that don't read the faction re-evaluated too).
- **An average's zone is the template's own; it never flows down to its units** (decided
  2026-11-04, decision 247; amends decision 238 and c1d-2). The zone of a template's watched
  average lives in its `TemplateAverage` only, not in `Loum::LiveTraits`. A unit's own `has:
  furious` stays the unit's own zone (the brute rages when it is furious, not when its faction is
  on average); a read at the template's scope (`has: furious, scope: faction`) sees it: a scoped
  view is the template's static traits, the live traits up its chain, and its own averages'
  zones with what they include. `Loum::LiveTraits` keeps what a template gains in play and passes
  down to its units, as decision 238 means (a decree, a market's grant; empty in c1d). Set aside:
  everything live flowing down (a unit's `has: furious` meaning its faction's mood too, against
  the data) and nothing live flowing down (a decree on a faction seen only through a scope in
  every unit's condition, static and live traits under two rules).
- **e1, the first effects step: zone events running `add` effects** (decided 2026-11-04, decision
  248; starts decision 215's effects). The sim fires the hooks of the events it already raises: a
  unit entering or leaving a zone (`on_enter_<zone>`, `on_exit_<zone>`) and a template's average
  doing so (`on_faction_enter_<zone>`, `on_faction_exit_<zone>`, decisions 197 and 239). Their
  effects run on the subject or at a scope: a one-shot change of a stat's current value (`add: {
  stat, amount }`); a permanent modifier (`add: Modifier`), a trait generated in play (decision
  199, its overflow list, decision 225, its stat joining the sums, decision 222); and adding or
  removing a named trait, the decree of decision 194. `leave`, `kill`, `drop`, `unlock` and
  `offer`, and the other events (die, shit, eaten, requests), stay read and reported as new until
  their systems exist. Its user in `GD.yaml` is written with it (the next questions). Set aside:
  requests first (the director, offers and choices before any effect runs, a far larger step) and
  death first (health and something that kills, combat or `kill` itself, before its users run).
  Built in e1-1a (decision 337): the zone events' hooks and the one-shot `add: { stat, amount }`,
  on units and on types; a template's own events are `on_enter_<zone>` and `on_exit_<zone>` in its
  `shared` block (decision 271), `on_faction_enter_<zone>` gone. A verb no form has yet (`leave`,
  `kill`, `drop`, ...) is reported new by name, and a game's event no system declares yet (`on_die`,
  `on_shit`) is reported new, its effects not read (decision 342). `add: { traits }` and `remove`
  come with e1-1b, the permanent modifier with e1-2.
- **An effect gives or takes named traits with `add` and `remove`, several at once** (decided
  2026-11-04, decision 249; e1's vocabulary). `add: { traits: [decree_of_iron, proud] }` gives the
  subject (or its `scope`) each named trait, until an effect takes it: `remove: { traits:
  [proud] }`. `traits` is always a list, as `include` is, so one event adds or removes several at
  once and one trait is `[proud]`. `add` stays the verb of everything an effect gives (a stat's
  value, a resource, a relation, a modifier); `remove` is the one new word, its mirror, taking
  `scope` and `chance` as every effect does. Set aside: `include` and `exclude` as effects (one
  word for static composition and for "gain it now, until removed") and `grant` and `revoke` (two
  new words, and `grant` already the name of what a `while` gives while its condition holds).
  Built in e1-1b: `AddTraits` and `RemoveTraits`, Loum's forms (decision 341), their `traits` an
  `IdList<TraitEntry>`, a new field kind: a list of a section's ids, at least one, each once, in the
  ids' order (`Field.IdList`, the builder's `IdList`). A name leading nowhere leaves the effect out
  with a warning (decision 306); an empty list, a single name or one named twice is an error. What
  an `add` gives follows a grant's rule (decision 154): never a zone's trait, nor one holding what
  can't be gained in play or tuning another's stat. Both are applied at the end of the effects pass
  (decision 347); `run --events` lists each as written, `tick 40  factions.goblin  add: { traits:
  [riot] }`.
- **`remove` takes a level's own traits, never inherited ones and never a condition's** (decided
  2026-11-04, decision 250; with decision 249, the user's rule). Each level of a chain (family,
  faction, unit type, unit) has its own traits, its data's plus what effects added there less what
  they removed there; what its conditions hold (zones, `while` grants); and what it inherits, the
  level above's effective traits. Its effective traits are the union of the three, so `is` stays a
  plain union from top to bottom. `remove` at a level touches only its own: `remove: { traits:
  [proud], scope: faction }` changes nothing when `proud` comes from the family, while `scope:
  family` strips the family's own `proud`, data included, and every level below loses it unless it
  has `proud` itself. A removal never beats a condition: to stop a `while`'s grant, remove the named
  trait carrying the `while` (a `while` written straight in an entry's block has no name: a
  designer who wants it removable writes it in a named trait). At one level the latest effect wins
  between adding and removing the same trait. A unit's own data is its unit type's, so on a unit
  `remove` only takes back what effects gave it: only companions keep a "removed from its own" set.
  A template's effective traits change in play, so a unit's inherited part is its unit type's
  effective traits, computed on the sim's thread from the companions as decision 238's views are.
  Set aside: `remove` taking back only what effects gave (a template's data trait never removable
  at its level) and `remove` beating whatever source (a suppressed set every check honours,
  conditions overridden, precedence between levels to settle).
  Built in e1-1b: a unit's `Loum::EffectTraits` words hold what effects gave it, and `remove`
  clears them only, so a trait its data or a `while` gives stays; a type's side is decision 346's. A
  `remove` naming a trait nothing removable gives (no `add` names it, no `shared` block includes it
  by name) can never apply: a warning, the effect left out when none of its traits can be taken. A
  zone's trait can't be removed (an error). The later effect wins at one level: the pass applies
  what it noted in order.
- **e1's user in `GD.yaml`: a goblin's famine scar and the goblin faction's riot** (decided
  2026-11-04, decision 251). `units.goblin` gets `on_enter_starving: [ add: { stat:
  needs.happiness, amount: -10 }, add: { stat: needs.happiness.max, flat: -1 } ]`, a one-shot
  change and a permanent modifier stacking at each famine; `factions.goblin` gets
  `on_faction_enter_furious: [ add: { traits: [riot], scope: faction } ]` beside its `kill`
  (still reported as not in the sim) and `on_faction_exit_furious: [ remove: { traits: [riot],
  scope: faction } ]`; a named trait `riot` drains joy faster (`needs.joy.decay` +50 %). Values
  are placeholders (TODO). Each of e1's three effects shows in `run`. Set aside: a one-shot `add`
  alone (the permanent modifier and the decree seen in tests only, against decision 147).
  Built in e1-1a: the scar's one-shot is written on `units.goblin`, `on_enter_starving: [ add: {
  stat: happiness.value, amount: -10 } ]` (stats named by their trait since decision 304), its
  permanent part with e1-2 (decision 337). The factions' `on_faction_enter_furious` lines are now
  `shared: { on_enter_furious: [...] }` (decision 271), their `kill` and `leave` reported new; the
  riot comes with e1-1b.
  Built in e1-1b: the riot. `factions.goblin`'s `shared` adds `riot` on `on_enter_furious`, beside
  its `kill`, and removes it on `on_exit_furious`; `riot` makes joy drain faster (`joy.value.decay`
  +50 %, a placeholder, as `fear`'s). A run of goblins and orcs shows it on the tick the faction's
  average turns furious (tick 16403 with seed 1), every goblin holding it.
- **Effects run in the tick, after the threshold pass and before the `while` service** (decided
  2026-11-05, decision 252; e1). The threshold pass publishes the tick's zone events, units' and
  templates'; the effects pass then runs each event's hooks on the sim's thread, in the events'
  order (already deterministic), a few events a tick, not a pass over every unit. A trait an
  effect adds or removes is seen by the `while` service in the same tick, so a faction's riot
  reaches every goblin on the tick it turns furious, as decision 237 does for averages. A stat an
  effect changes is checked against its zones in the next tick's threshold pass: an effect never
  fires another event within its tick, so each tick runs effects once and no loop of events can
  form within it. Set aside: effects as a system at the start of the next tick (a riot a tick late,
  units and faction disagreeing at each flip, against decision 237) and events and effects settled
  in a loop within the tick (a threshold pass per turn, a limit, and a loader check for loops
  between events and effects).
  Built in e1-1a: `EffectsSystem` runs between the second `ThresholdsSystem` and the while
  service. It reads the tick's `ZoneChanged` (each unit's exit, then its enter), its
  `TemplateZoneChanged`, then each declared event (decision 342), in their published order. A
  type's own stat lost in the `while`s now leaves its zone at the next `TypeStats.Step`, no longer
  in its settle step, so every zone event of a tick is published before the effects pass. Its
  `on_exit` fires the tick after the loss either way: published after the pass, the event was read
  by the next one. What an effect changes is a stat's own column: the next threshold pass zones it.
- **A permanent modifier is a data trait per effect line, its repeats a count on its holders**
  (decided 2026-11-05, decision 253; e1, under decision 254). The bake knows every `add: Modifier`
  line of the data, so each is a hidden data trait, numbered at load as thresholds are (decision
  217): its bit says the entity has it. Applied again, it counts: a `DontFragment` pair `(Stacks,
  line)` on the entities holding it (decision 259), memory only where it's held, about 50 ns per
  application; the sums take the modifier times the count, and the inspector shows `famine scar ×5`
  with its source. Saved as any Flecs component. Set aside: a dense count column sized by the bake
  (every unit paying for every line, held or not: about 400 MB for 100 lines at 1M units) and each
  application its own invented trait (sets churning at every famine, nine scars listed as nine
  traits).
  Built in e1-2a: the count's store, for named traits first (decision 349): `Loum::Stacks`, a
  `(Stacks, source)` pair in Flecs' `DontFragment` storage (decision 259), its source a line and a
  trait (decision 350). The permanent modifier's hidden line traits come with e1-2b.
  Built in e1-2b: each `add: { stat, flat | percent }` line of the hooks is a hidden trait after
  the thresholds' (`TraitBits.FirstLine`, numbered in the hooks' order by `SimContent`), holding
  its one modifier (`AddModifier.Modifier`); the line compiles as an `add` of it, with one source,
  so e1-2a's store, passing down, sums and listing count it (decision 351: only effects give it,
  so once per stack). The tables an effect's trait indexes (sources, caps, reach) run by trait bit.
  Nothing names it, so nothing takes it back. A save holds its bit and its `(Stacks, source)` pair,
  the source keyed by its line (decision 340). Tested by `PermanentModifierTests`, and a tick of
  1,000 units gaining stacks of two lines allocates nothing (`AllocationTests`, 1 and 4 threads).
  Every line's bit is among what effects give, so its stat is summed in play wherever it lands.
- **Traits have no limit: the data's in a bitmap sized by the bake, invented ones in shared sets**
  (decided 2026-11-05, decision 254; replaces decision 225; reviewed after the Flecs audit and
  confirmed, decision 262). Every trait the data declares (named, zones', thresholds', and each
  effect line's) keeps its bit in each entity's bitmaps, sized by the bake, so the data may
  declare any number and every entity may hold all of them at today's speed. Traits invented in
  play, the only unbounded kind, live in shared, interned sets: each entity holds the number of
  its set of invented traits and the number it last evaluated against (0, no invented trait, for
  most), 8 bytes; a set row holds its sorted invented trait ids and its modifier sums; a new
  combination is made on the sim's thread after the workers' barrier, in row order, and a set no
  entity uses any more is reclaimed. The condition compiler knows whether a step reads a data or
  an invented trait, so each test stays one test. A save names an entity's invented traits by key;
  set numbers are rebuilt at load. Measured on a prototype at 1M units with 300 data traits (one
  thread): the data's paths cost what today's do (famine 10 to 34 ms, the set id adding 2 to 3 ms),
  mass changes of shared invented traits 15 to 40 ms, a unique invented trait for every unit about
  0.4 s once and 252 MB. Set aside: one bitmap that grows (every entity paying for every invented
  trait alive, a migration to widen), a per-entity list of invented ids (two storage paths per
  entity and a spill store), interned sets for every trait (twice the memory and no faster once
  combinations are individual, and 0.5 µs a new combination on mass changes), per-trait holders
  (a unit's traits scattered, incremental sums that drift), Flecs tags (a famine moving every row,
  0.4 to 2 s; about 10 tables made per unit, 6 KB each, so individual combinations would need tens
  of GB) and Flecs `DontFragment` tags (no fragmentation, but 3 to 9 times a bit per flip, and a
  storage per trait: a million unique invented traits over 6 GB). The comparison, its schemas and
  every measurement: the "Unbounded Trait Storage" page.
- **Units read their templates through Flecs traversal, not a link of our own** (decided
  2026-11-05, decision 255; the Flecs audit's first question; amends decision 238; built in r2).
  Each scope a
  condition reads (`type`, and each section declaring a scope word: `faction`, `family`) becomes a
  traversable Flecs relationship from a prefab to the companion of its nearest entry at that
  level, inherited by its units; a template's composed view (its static traits, the live ones up
  its chain, its averages' zones: decisions 238 and 247) is a component on its companion; and the
  `while` service's query reads it with a term traversing up that relationship, Flecs giving each
  table its template's view. This replaces the `Loum::Companions` link component, the companion
  lookup and `SetLinks`; the views' composition and the flip snapshot (decision 246) stay. Loum's
  binding gains traversal terms over a relationship (the C ABI's `LOUM_SOURCE_UP` and `trav`, and
  `QueryBuilder.With<T>(relationship)` in C#, always read), open to game code later (a unit
  reading its building's or owner's components). Flecs assumes a relationship's chains never loop
  and stay shallow, aborting or recursing without end otherwise, so the binding checks every link
  C# adds: a pair closing a loop, or making a chain longer than `LOUM_MAX_CHAIN` links (63,
  prefabs' bases counted, as Flecs walks them too), is refused, and so is a prefab derived past
  that many bases; a pair added during a loop is refused, since the check couldn't see it. A
  relationship keeps any number of targets an entity (Flecs' `Exclusive`, one target, which would
  make the check one walk up a single chain, is set aside until a relationship needs it). Measured at
  1M units: 0.25 ms for both, traversal and link: the gain is less code and a Flecs capability
  exposed, not speed. Set aside: keeping c1d-3's link (custom code doing what Flecs does) and
  traversal exposed for game code while Loum keeps its link (two ways to one thing). The audit:
  the "Flecs Feature Audit" page.
- **Queries over one template's units group by unit type with Flecs' `group_by`** (decided
  2026-11-05, decision 256; the audit's second question). A pass that targets one template's units
  (an effect at a scope, `add: { stat, amount, scope: faction }` applying to each of its units; a
  presenter's or a command's selection) uses a query grouped by the `type` relationship of decision
  255, the finest level: a template's units are the groups of the unit types below it. Loum's
  binding gains `group_by` and visiting one group. Averages keep their sums in the threshold pass
  (decision 197): they ride on the read that pass already does, +0.18 ms at 1M units whatever is
  watched, where a pass per watched template would read each unit again per level (about +0.3 to
  0.5 ms per level per million units on one thread, levels overlapping); decision 258 then sums
  them through that same pass grouped by type. Set aside: a separate pass per watched template (a
  cost for no gain) and `group_by` later (e1's effects at a scope scanning every unit meanwhile).
- **Flecs change detection serves readers of rarely written data, starting with the presenter's
  snapshot** (decided 2026-11-05, decision 257; the audit's third question). A reader of what
  changes seldom (zones at a crossing, traits at an event, positions when units move) skips the
  tables nothing wrote since it last read: the presenter's view snapshot first, built with it in
  the movement slice (decision 215), then the inspector and maybe save diffs. Loum's per-tick
  passes keep their per-unit `StatsDirty` marks: the decay writes every stat table every tick, and
  the marks skip by unit where change detection skips by table. Set aside: change detection in
  place of the marks (coarser, and saving the stat passes nothing since every table is written
  every tick) and exposing it now with no user (decision 147's set-aside).
- **Averages are summed by a threshold pass grouped by unit type, rolled up on the sim's thread**
  (decided 2026-11-05, decision 258; amends decisions 197 and 256 after measuring; built in r2).
  The zone pass
  iterates its query grouped by the `type` relationship (decisions 255 and 256): each table comes
  with its unit type as its group, the workers add its units' values as read into that type's
  slot, and after the barrier the sim's thread adds the types' sums up to each watched template,
  faction and family, a few dozen additions. Every gauge query is grouped so, watched or not (r2's
  review): the order units are visited in, and their zone changes published in, is Flecs' group
  order, the same on every run, and never hinges on what a far-away `while` reads. This replaces c1d-2's feed table per prefab and its
  lookup per chunk with what Flecs gives. Measured in raw Flecs at 1M units: the zone pass 0.831
  ms, +0.043 ms with c1d-2's feeds, +0.044 ms grouped and rolled up, the sums identical. Also
  measured and set aside: Flecs `CanToggle` bits as the `StatsDirty` marks (turning one on or off
  is a world call from the sim's thread, about 14 ns a unit: 29 ms for a famine's million marks
  set, visited and cleared, against 0.38 ms for the bytes a pass stores in the row it's in; ahead
  only for a few marks, 0.09 ms against 0.19 ms at 0.1 %). Set aside: keeping c1d-2's feeds (the
  same speed, custom code doing what Flecs provides).
- **Data few units hold at a time is a Flecs `DontFragment` component** (decided 2026-11-05,
  decision 259; the audit's fifth question). A carried item, an equipped one, a relic on display,
  a current target or workplace: per-unit data most units lack at any moment is stored apart from
  the tables, in Flecs' sparse set per component, so taking or dropping it moves no row and no
  combination of rare data becomes a table of its own. It stays in Flecs (decision 72), saved like
  the rest, and queries can still filter on it ("units carrying wood"). Loum's binding exposes it
  with its first user (hauling in the movement slice, or slots). Measured in raw Flecs: about 50
  ns a change and 3 to 6 ns a `has`, against a row move per change and a table per combination
  for ordinary components (0.4 to 2 s for a million moves). Set aside: ordinary components (rows
  moving at every pickup, tables multiplying) and choosing per feature (the same question reopened
  by each system).
  Built in e1-2a: its first user, stacks (decisions 349 to 351). `[Sparse]` marks a component
  (`ComponentKind.Sparse`, the components generator registering it), made sparse once at
  registration (`loum_ecs_component_sparse`: Flecs' `DontFragment`, refused for a tag, and for a
  component something holds or a query uses); a pair of it is set, read and removed as any pair
  and moves no row (`SparseComponentTests`). A query refuses one (`QueryBuilder`): it's looked up
  on its entity, on the sim's thread only (decision 182).
- **`Exclusive`, `CanToggle`, wildcards and hierarchies are Loum's tools for their gameplay,
  exposed with their first user** (decided 2026-11-05, decision 260; the audit's sixth question,
  decision 259's rule for the rest). An `Exclusive` relationship for what an entity has one of at a
  time (a unit's job, home, owner, the building it works at; a new target replaces the old);
  `CanToggle` for switching a component off for one entity without moving it (a stunned or
  sleeping unit's behaviour; not as marks, decision 258); wildcard queries for any pair of a
  relationship (`(Owner, *)`, every stat of a unit at once); hierarchies (`ChildOf`) for what
  contains what (camp, buildings, slots, items: deleting a building drops its slots' items). When
  that gameplay comes, the binding exposes the feature with its tests, sized by a real use, and no
  ad-hoc mechanism is built where Flecs has one. Set aside: exposing them all now (work and tests
  with no user, decision 147's set-aside) and deciding each when it comes (the question reopened by
  every system).
- **Debug builds serve the Flecs Explorer, with reflection** (decided 2026-11-05, decision 261;
  the audit's seventh question). Debug builds enable Flecs' REST, statistics and `meta` addons:
  the Explorer, Flecs' web inspector, shows every entity, table and query with their timings, and
  each component's values field by field. The REST server answers between two ticks, on the sim's
  thread, since Loum never runs Flecs' own loop: nothing reads the world while a pass writes it.
  It listens on localhost only, and Release builds compile it out, so the game opens no port.
  Loum's component generator emits each component's field names and types for `meta`, with its
  snapshot tests. Built right after e1, before the movement slice. Set aside: the Explorer
  without reflection (values as raw bytes) and no live inspector until Godot's (`run --unit` and
  `--template` only).
  Built in x1: the Explorer, read-only and opened per sim (decisions 357 to 363); in x2, Flecs'
  statistics around each tick while serving (decisions 358 and 364 to 368); Tracy comes with x3.
  It is served in dev builds, where names exist (`LOUM_NAMES`: Debug, later the profiling build):
  a release build's C# has no `Sim.ServeExplorer` body, and its library no Flecs REST, HTTP or
  statistics code (decisions 363 and 365).
- **The Flecs audit confirms decision 254's trait storage** (decided 2026-11-05, decision 262). For
  data traits, which flip by the million in a famine, no Flecs feature beats a bit: plain tags cost
  10 to 100 times more, `DontFragment` 3 to 9 times, `CanToggle` was slow even as marks. Traits
  flowing down from templates are now reached through traversal (decision 255), which changes how
  units reach their templates' views, not how a trait is stored. Traits invented in play keep
  E's interned sets: the only storage measured to hold a unique invented trait per unit at scale
  (0.4 s once and 252 MB for a million), with conditions reading arrays and no world call inside
  the passes. Set aside: invented traits as `DontFragment` tags (over 6 GB for a million unique
  ones, a sparse lookup per test) and both by spread (two paths for one kind of trait, and a rule
  for moving a trait between them).
- **Build order after the audit: its rework, then e1, then the Explorer** (decided 2026-11-05,
  decision 263). r1: Loum's binding gains traversal over a relationship and `group_by`
  (decisions 255 and 256). r2: c1d moves onto them: units reach their templates' views through
  traversal instead of c1d-3's link, and the averages are summed by the grouped zone pass instead
  of c1d-2's feeds (decision 258), the same behaviour behind c1d's tests. Then e1 in its own steps
  (decisions 248 to 253), its live traits flowing down through the views r2 moved; then the
  Explorer with reflection (decision 261). E's interned sets for invented traits (decision 254)
  wait for their first user, procedural content: e1 invents no trait. Each step reviewed and
  committed on its own. Set aside: e1 first on the current code (its flow-down written against the
  link, then rewritten) and the binding first with c1d's rework after e1 (the link and traversal
  side by side meanwhile).
- **A named trait effects add again counts a stack** (decided 2026-11-05, decision 264; amends
  decision 249's "once"). `add: { traits: [famine_scar] }` on an entity whose effects already gave
  it adds one stack: the trait's modifiers apply once per stack, and the trait list shows "Famine
  scar ×5" with its look. The count lives in decision 253's sparse pairs on the holders only, kept
  per effect line (decision 265). A trait may cap its stacks with `stacks: 5`, as a grants block can (decision 211);
  without it, stacks are unbounded. `remove` takes every stack. Only what effects gave stacks: a
  trait an entity has from its data or a `while` doesn't start counting when an effect adds it.
  Anonymous `add: Modifier` lines stay as decision 253 has them, for effects nobody needs to name.
  Set aside: named traits given once (nothing that stacks with a name or a look) and named traits
  only (a one-off permanent modifier needing a trait declared for it, against few words).
  Built in e1-2a: a named trait's `stacks: N` (`TraitEntry.Stacks`, a count of at least 1) caps
  the whole (decision 351), `run --unit` showing `famine_scar ×3  on_enter_starving ×3`; an `add`
  at the entity's own cap still gives the trait (decision 348) with no stack more (decision 354); a
  `remove` takes every source's.
- **Stacks are kept per effect line, so the trait list names every source** (decided 2026-11-05,
  decision 265; refines decisions 253 and 264). Each `add` effect line of the data is numbered at
  load (decision 253); an entity's stacks are kept as `(Stacks, line)` sparse pairs, one per line
  that gave it something, usually one. A trait's count is the sum over its lines, a `stacks: 5`
  cap bounds that sum, and `remove` clears every line of the trait. The trait list shows exact
  sources: `Famine scar ×5  on_enter_starving ×3, on_die ×2`. A save holds `(line key, count)`.
  `Loum::EffectTraits` keeps the entity's bit per trait effects gave (the source effects add to
  its traits, decision 215, beside zones and grants that `Own` is rebuilt from). Set aside: listing
  the hooks that can give the trait (vague when several do, no count per source) and remembering
  the last effect only (stacks from different hooks misattributed).
  Built in e1-1b: `Loum::EffectTraits` (`TraitBits.Effects`) on each unit, a bit per named trait
  effects gave, and `Loum::TypeEffectTraits` on each companion: the while service makes a unit's
  `Own` whole from its zones, its grants and these, each with what it includes
  (`WhileService.Whole`). The `(Stacks, line)` pairs come with e1-2.
  Built in e1-2a: kept per line and trait (decision 350); a save holds the pairs as any Flecs
  component.
- **The scopes' relationships are `Exclusive`: a unit has one type, one faction, one family**
  (decided 2026-11-05, decision 266; r2's first question; decision 260's `Exclusive` with its
  first user). The `type` relationship and each scope section's (decision 255) take one target an
  entity. Adding a prefab's own pair replaces the one it copied from its base (`units.grunt` gets
  `(type, goblin)` from `factions.goblin` when it's derived), and a unit can never hold a second
  faction by mistake, which up reads would resolve to the lower id and `group_by` to the first
  target. A relationship is exclusive only when created so: r1's default stays any number of
  targets an entity. Set aside: non-exclusive relationships with the copied pair removed before
  the prefab's own is added (each base's targets kept in C#, and nothing stopping two targets).
- **A named scope's view is read from the sim's array, relative scopes' through Flecs** (decided
  2026-11-05, decision 267; r2's second question; refines decision 255). A scope relative to the
  unit (`type`, `faction`, `family`) is a query term reading its companion's view up the scope's
  relationship: a different companion per chunk, which is what Flecs hands out. A named scope
  (`scope: factions.goblin`) is one companion for every chunk: the `while` service reads its view
  from the array the sim's thread composes each refresh, at a place fixed when the sim is built,
  and spends no term on it. The `while` query's terms then grow with the engine's scope sections,
  never with how many templates the data names; every companion's view is also in its `View`
  component for any other reader, from the sim's build on and kept whether or not a condition
  reads a scope. Set aside: a fixed-source term per named scope (one way to
  read views, but a term per template the data names, against the binding's 16, so a data edit
  could stop the sim building; and a constant handed again to every chunk).
- **A companion's `View` holds its view, then its flipped bits** (decided 2026-11-05, decision
  268; r2's third question; carries decision 246 onto decision 255's terms). One words component
  on each companion, twice a view's words: the composed view (decision 238), then the bits that
  differ from what its units were last evaluated against. One up term per scope hands a chunk
  both halves from one companion; the sim's thread writes both at each refresh and clears the
  flipped half once the evaluation settled, a few dozen companions. Another reader (the presenter)
  reads the first half. Set aside: two components (two up terms per scope, Flecs walking the
  relationship twice for one companion) and the flipped bits kept in C# (the component carrying
  the companion's place for the array lookup r2 removes).
- **A relationship's Flecs traits are flags given when it's made** (decided 2026-11-05, decision
  269; r2's fourth question). `loum_ecs_relationship_new` takes a flags argument
  (`LOUM_RELATIONSHIP_EXCLUSIVE`, decision 266), refusing any flag it doesn't know, and C#'s
  `World.CreateRelationship(name, RelationshipTraits.Exclusive)` a `[Flags]` enum, `None` by
  default. Each further trait Flecs offers a relationship (symmetric, transitive, one of a set)
  becomes one more flag with its first user (decision 260), the signature never changing again.
  Set aside: a `bool exclusive` argument (a new argument and signature per later trait, calls of
  bare `true` and `false`) and a function per kind (one per combination once a second trait
  comes).
- **An event fires the hooks of every trait its subject holds** (decided 2026-11-05, decision 270;
  e1-1's first question). An event's hooks (`on_enter_starving: [ ... ]`) are words of a traits
  block, an entry's or a named trait's, and an event on a subject runs those of every trait it
  holds at that moment: its chain's entries, the named traits they include, and what it holds in
  play (a zone's includes, a `while`'s grant, what an effect gave), decision 194's rule that
  everything is a trait. So `famine_scar: { on_exit_starving: [...] }` makes the scarred react on
  their own, and a riot can end itself. In the pass it's one mask a subject: its bits, and the
  traits carrying a hook for the event, run in bit order, the data's. A template's events
  (`on_faction_enter_furious`) consult the template's own traits, never its units'. Set aside: its
  data's hooks only (a trait gained in play could never react) and its own entry's block only
  (nothing inherited, against `is` everywhere else).
  Built in e1-1a: each block keeps its own hooks (`TraitsData.Hooks`), never merged down a chain,
  so a family's, a faction's, a unit type's and a named trait's `on_enter_starving` all run. A
  block's hooks are carried where its `while`s are (decision 216): a named trait's bit, an entry's
  bit, a section block's bit, in each prefab's template words. `HookTable` holds, per event, a
  mask of those carriers and each carrier's effects. A unit's hooks for an event are those its own
  and template bits hold under the mask, in bit order: named traits (zones' among them), then the
  chain's entries, then section blocks. A trait its type holds through `shared` isn't in a unit's
  bits, so its hooks fire on the type (decision 331).
- **A type's block says what is instanced and what is shared: `traits` and `shared`** (decided
  2026-11-05, decision 271; from e1-1's second question; amends decisions 197, 248 and 270). What
  an entry writes in `traits` is instanced: each unit of the type gets its own (its stats and
  their zones, its hooks), as Flecs' `Override` copies to each instance. A `shared` block beside
  it is the type's own, one for all, which every instance points to, as the companion holds a
  template's state in play (decision 228) and Flecs' `Inherit` a prefab's static data. A hook
  fires on whoever owns the block it's in: in `traits` on each instance (`on_enter_furious` when a
  goblin's own happiness enters furious), in `shared` once on the type (when the faction's
  happiness does). So event names are only `on_enter_<zone>` and `on_exit_<zone>`, decision
  248's `on_faction_enter_<zone>` going, with no `scope` on a hook. An average is a shared stat
  the type declares, no longer inferred from the `while`s reading it (decision 197); its form,
  and what a `shared` block may hold, are e1-0's questions. `scope: faction` means the faction's
  shared side wherever it's written: a condition reads it, an effect writes it. Set aside: the
  template in the event's name (`on_faction_enter_furious`, a name pattern per level), a hook's
  `scope` with an `effects` list (a map form and a word for the list), and distinct zone names
  for averages (a second gauge per averaged stat, and the same question left for everything else
  a type shares).
  Built in e1-1a: an `on_` key in `shared` is read as a hook (`DataReader.ReadShared`), fired by
  the type's own `TemplateZoneChanged`, its average's zone or its own stat's (decision 334). A
  type's hooks for an event are its section's `shared` block's, then its entry's, then those of
  the named traits in its `Live` (`HookTable.HookSet.ByCompanion`, then its carriers). In a unit's
  `traits` tree, a level above's `shared` hook is marked `, replaced`: it fires on that type, never
  on the entry. `GD.yaml`'s four factions write theirs as `shared: { on_enter_furious }`.
- **A type shares its traits with its units; its stats' zones stay its own** (decided 2026-11-05,
  decision 272; e1-0's first question; states decisions 238, 247 and 250 in decision 271's terms).
  Every instance holds its type's shared traits: those its `shared` block includes and those
  effects add there, so a riot on the faction is every goblin's, calm ones included, with its
  modifiers on their own stats. A shared stat's zones are that stat's state, the type's alone: the
  faction's average entering `furious` is the group's mood, which starts the riot; a goblin's own
  `furious` is its own, and alone it starts nothing. Neither is the other: an average can be
  furious with a few calm goblins. A unit reads its faction's zone with `scope: faction`. Set
  aside: nothing passing down (a decree reaching no unit, the riot added to each goblin or read
  through a scope) and everything passing down (calm goblins counted furious with their faction,
  their own hooks fired by the group's mood).
  Built in e1-0c: a type's companion holds what its `shared` blocks include from the build
  (`Companions.Live`, decision 333) and what its `shared` `while`s grant (decision 287); its
  `Passed` is its `Live` with its chain's, which a unit's chunk reads once up its `Type`
  relationship: a `has:` sees it (`StepCode.Bit`), and its modifiers reach each unit's stats through
  one sum per stat, `PassedMods` (decision 332). A unit's `has: furious` without a scope stays its
  own zone. What effects add to a type is e1-1's.
  Built in e1-1b: what effects add at a type (decision 348) is in its companion's `Live`, so it
  passes down as its `shared` includes do, `has:` and modifiers alike: the riot drains every
  goblin's joy.
- **A shared average is written under its stat's own path** (decided 2026-11-05, decision 273;
  e1-0's second question). `shared: { needs: { happiness: average } }` gives the type a
  `needs.happiness` of its own, its instances' values averaged (decisions 197 and 239's rules: the
  values as read, truncated, none with no unit), zoned by the stat's gauge with its margin. The
  type's stat has the path its units' has, so `has: furious, scope: faction` and a `shared`
  `on_enter_furious` read it with no new name, and `shared` mirrors `traits`: the same words, one
  for the type. A shared stat with a value of its own (a faction's reputation, `start` and
  `decay`) will be written the same way. Set aside: a list of averaged stats (`average:
  [needs.happiness]`, a key with its own shape, and a second form for shared stats with values)
  and a map per average (`average: { stat: ... }`, the same second form).
- **A `shared` block holds everything `traits` does, each with its meaning for the type** (decided
  2026-11-05, decision 274; e1-0's third question). So the two blocks stay one language: averages
  and shared stats with values of their own, hooks, `include`, `modifiers`, `while` and the other
  words, each settled now rather than with its first user (e1-0's next questions), so nothing a
  designer writes in `traits` is refused or left unexplained in `shared`. Set aside: only what e1
  uses, the rest listed as not implemented (two blocks of one language with different
  vocabularies meanwhile) and only averages and hooks (decision 250's removal of a template's own
  data trait with nothing to remove).
- **A block's words act on its owner; a shared block reaches only the type's shared stats**
  (decided 2026-11-05, decision 275; e1-0's fourth question). As decision 271 has it for hooks, a
  block's modifiers act on the stats of whoever owns the block: in `traits` each instance's, in
  `shared` the type's own (an average's value as read included: a monument lifting the faction's
  mood moves its zone, no goblin's happiness changing). A named trait acts on each holder, so a
  shared trait (decision 272) reaches every goblin's stats. And a `shared` block refers only to the
  stats in its scope, those the type declares there: a shared modifier, condition or effect naming
  a stat the type doesn't share (each goblin's `joy`) is an error at its line. Set aside: shared
  modifiers acting on every unit too (the same as `traits`' for the units, and no way to touch the
  type's own mood alone) and on the units only (a block acting on someone other than its owner).
  Built in e1-0d, as decision 332 amends it: a `shared` modifier on a stat its type holds as its
  own acts on that stat and on no unit's, a chain's lines on a stat stopping at the first level
  owning it (decision 332's note); one on a stat neither the type nor a unit below holds is left
  out with decision 307's warning, not refused.
- **A stat lives as long as what declares it, and a trait's stat is named with its trait** (decided
  2026-11-05, decision 276; d1's first question, Loum's data model; amends decisions 251 and 273's
  paths). A stat is Loum's, as it already is in the backend. An entry's `stats:` block declares the
  entity's own stats, named alone (`happiness`) and living as long as the entity: a need is a
  stat, so Messy's `needs` word goes and `needs.happiness` becomes `happiness`. A stat a word or a
  named trait declares comes and goes with it, and is named with it: `combatant.attack`,
  `builder.rate`, `berserk.rage` (from `berserk: { stats: { rage: ... } }`). So a stat's name says
  where it comes from and how long it lives, `builder.rate` and `harvester.rate` stay two stats,
  and no name has to be unique across the game. A word's C# says which of its fields are stats
  (what modifiers, effects and conditions may name); its other values are its configuration
  (`workplace`'s `workers` and `radius`, `producer`'s recipes). A stat's own fields follow its
  name: `happiness.max`, `combatant.attack.decay`. Decision 273's average is written `shared: {
  stats: { happiness: average } }`. What a linked stat does when its trait goes and comes back,
  and what reads one that's gone, are d1's next questions. Set aside: names standing alone
  everywhere (`build_rate`, `harvest_rate`: unique across the game, and nothing saying where a stat
  comes from), every stat in the entity's `stats:` (a combatant written in two places, and a link
  needing a word of its own) and stats in game words only (any game declaring a word before its
  first stat).
- **A need is a named trait carrying its stat; a block writes a named trait with values, as a
  word** (decided 2026-11-05, decision 277; d1's third question, from the user's proposal; amends
  decisions 167 and 276). A named trait may declare a stat of its own with `stat:` (its `start`,
  `decay` and limits), named like the trait (`hunger`: `{ stat: hunger, below: 20 }`,
  `hunger.decay`), and that stat's zones beside it with their `margin`, each zone still a trait
  (decision 180). So everything about a need is written in one place, its look, its value and its
  zones with their words, and the `gauges:` section goes. Other stats a trait declares keep
  decision 276's form (`berserk.rage`); `start`, `min`, `max` and `decay` are a stat's fields,
  never a stat's name. A type has a need by holding its trait: a skeleton without `hunger` has no
  hunger. A block may write a named trait with values as it writes a word, `orc: { traits: {
  hunger: { stat: { decay: { amount: 1, every: 5s } } } } }` (decision 297), what it doesn't write coming from above
  (decision 278): named traits and words are written the same way, and decision 167's "no
  parameters at first" goes. `include` still brings a named trait, and a key tunes one the level
  has (decision 283). Set aside: modifiers on the trait's stat (no way to set where a value starts, and the
  intent written indirectly) and a trait per variant (`orc_hunger: { is: hunger }`: `is` on
  traits, and what names `hunger` not reaching the variant).
- **A value written lower wins field by field; what happens adds up** (decided 2026-11-05,
  decision 278; d1's override question; reverses the whole replacement of decision 165, keeping
  its collision rule). Down the chain (a trait's definition, then the family, the faction, the
  unit type) and from an included trait to the entry including it, the nearest level's value wins
  for each field: a map (a stat's settings, a `look`, a word's values) merges key by key, a number
  or a plain list (`gathers: [tree, stump]`) is replaced. What happens still adds up: `modifiers`
  stack (decision 153), every trait's hooks fire (decision 270), `include`s join and `while`s each
  hold; overriding them would let one modifier written on a unit type drop its family's. Effects
  add traits by name, never values, so every override is known at bake and written on the
  prefabs, as Flecs' prefabs already shadow a base's component: nothing in play. `remove`
  (decision 250) uncovers the level above's values. Two traits included at one level writing the
  same field stay an error unless the level writes it (decision 165). A trait's zones can't be
  overridden yet, a load error: a type with bounds of its own would need the threshold pass's
  bounds per type (possible since r2 groups by type) and a faction would average stats zoned
  differently; they open when a type needs them. The `traits` command and the inspector show each
  field's source. Set aside: whole replacement as decision 165 had it (a type rewriting a trait's
  start, zones and look to change one rate) and field by field for stats only (two rules to know).
- **A linked stat starts over when its trait comes back** (decided 2026-11-05, decision 279; d1's
  second question). A stat a trait declares (decision 276) is that trait's state: its value goes
  with the trait, and gaining the trait again writes its `start` (with decision 278's overrides),
  as a new unit's stats start, a new berserk a new rage. A value meant to outlast its trait is
  declared in the entity's own `stats:`, which lives as long as the entity. Only traits gained in
  play are concerned: decision 250 never removes a unit's data traits. A save holds only the
  stats that exist, and the decay and the stats pass need no test per unit for a stat that's gone,
  its value written again when the trait comes back; how a gone stat is stored is settled with the
  build. Set aside: picking up where it was (a frozen value tested per unit in the decay's loop,
  kept in saves, "gone" meaning two things) and a choice per stat (`keep: true`, a word and both
  costs).
- **A linked stat is read where its trait is proven held; one play takes away is absent** (decided
  2026-11-05, decision 280; d1's fourth question). A condition or an effect may name a linked stat
  (decision 276) only where the loader proves its trait held: in the trait's own block (its zones,
  `while`s and hooks), under `has: <trait>` in the same condition, or in a block whose owner holds
  the trait from its data with no `remove` line of the data able to take it there (`units.goblin`
  reading `combatant.attack`). Anywhere else it doesn't bind, reported at its line (what the
  loader does with it is d1's next question). Conditions generated in play meet the same rule in
  the condition compiler (decision 254), which refuses an unguarded one, a check saying so
  beforehand, as for a generated grant's cycle (decisions 218 and 223): the generator's C# adds
  the guard, and its tests catch a miss. Invented traits carry modifiers on existing stats but
  never declare one (a stat's columns are registered before the world is sealed), so every
  linked stat's trait is known at load. What play takes away anyway (a generated rule removing a
  family's data trait, decision 250) is absent, as a trait not held is for `has:`: a condition on
  it is false and `not` of it true, an `add` to it does nothing, and a modifier on it applies
  again once it's back; a modifier needs no guard. Set aside: guarded and kept true in play (a
  generated `remove` refused when a proven read relies on its trait: procedural rules losing
  freedom, and the bake listing what each level relies on) and absent only, with no check
  (nothing ever warning).
- **What doesn't bind is removed, with a warning that fails only Release** (decided 2026-11-05,
  decision 281; d1's fifth question, the user's proposal; amends decisions 116 and 169). A
  reference that leads nowhere or that the loader can't prove (a named trait, entry, zone or
  trait's stat the data doesn't declare, while an unknown word stays new, the developer's to-do
  of decision 76; an unguarded
  linked stat as decision 280 has it, a hook on a zone its owner can never be in, a modifier on a
  stat its owner can never hold) is removed whole, the `while`, the effect line, the modifier or
  the `include` entry, never a piece of a condition (dropping one from an `all` makes it true more
  often, under `not` turns it around), and reported as a warning at its line. Every data warning
  follows the rule, each one meaning the loader set something aside. MSBuild's
  `MSBuildWarningsNotAsErrors` exempts `LOUMDATA` in Debug only (checked on our SDK when built): a
  Debug build lists the warning and passes, a dev game loading the YAML (decision 117) prints it
  and runs without the item, and a Release build fails, so CI, which tests both, goes red and
  nothing unbound reaches master; C# warnings fail every build as before. `check` and the
  language server show it as you type, `run` prints the count at start, and a shipped game
  loading a mod (decision 83) logs it. What the loader can't read stays an error in every build (a
  wrong shape, a value that doesn't convert exactly, a cycle, two included traits writing one
  field as decision 165 has it), and "new" stays a message (decision 169). Set aside: an info in
  Debug and a warning in Release (easier to miss in Debug) and a warning failing every build, as
  decision 116 had it (no Debug build until every warning is fixed). Built in d1-5: checked on our
  SDK, `MSBuildWarningsNotAsErrors` doesn't win over an explicit `MSBuildWarningsAsErrors`, so
  `Messy.Content` lists `LOUMDATA` there in Release only, a Debug build listing the warning and
  passing (the global `TreatWarningsAsErrors` reaching the C# compiler only, as decision 124
  found); `run` prints the count of warnings after them, and goes on without what they left out.
- **A linked stat's zone is left when its trait goes, and its exit hook fires** (decided
  2026-11-05, decision 282; d1's sixth question). When a trait carrying a stat with zones goes, the
  unit leaves the zone it was in: the zone's trait goes with its modifiers, and `on_exit_<zone>`
  fires, published by the next tick's threshold pass, which finds the stat gone (decision 252's
  order). It mirrors the return: the stat starts over (decision 279), and the pass places it from
  no zone, firing `on_enter_<zone>` as at spawn. So a hook undoing what its `on_enter` did always
  runs; a cure that should differ from drinking writes its own effects on the cure. Set aside:
  leaving silently (an `on_enter`'s riot never ending when its trait goes) and silent both ways
  (the same, and a returning trait's hooks waiting for its value to change zone).
- **`include` brings a named trait; a key tunes one the level has** (decided 2026-11-05, decision
  283; d1's seventh question, the user's proposal; settles what decision 277 left open). A level
  has a named trait through `include`, its own or a level above's; a key with the trait's name
  writes values over it, field by field (decision 278), whether the level includes it or holds it
  from above: `orc: { is: brute, traits: { include: [hunger], hunger: { decay: ... }, happiness:
  { start: 70 } } }`, `happiness` coming from `brute`. A key naming a named trait the level
  doesn't have doesn't bind (decision 281): removed with a warning, so a tune never silently adds a
  trait. Adding a trait and tuning it are two intents, each with its form. A word stays a key that
  brings it and sets its values at once: it has no definition in the data to include, its values
  existing only where it's written. `include` stays reserved (decision 167), and the data's
  `include`s and `grants: { include: [...] }` keep their form. Set aside: keys only (a tune of a
  trait not held adding it silently, and every `include` rewritten), `include` and a key as two
  forms of one meaning (a rule for both at one level, a trait leaving its list once tuned) and a
  `tune` block (one more word, and a trait's values away from it).
- **A stat is a number with two decimals; its bounds are fixed unless `fixed: false`** (decided
  2026-11-05, decision 284; d1's eighth question, with the user's spelling; amends decision 226
  for stats). Every stat, the data's and the words' (`combatant.attack`), is a number with at
  most two decimals, stored ×100 in its 32-bit columns, the math integer as before: a word's C#
  marks a field `[Stat]`, with no unit, and a word's configuration keeps its units (`5s`, counts).
  How a stat is shown ("50 %", a bar) is presentation, for its `look` later; until then the
  inspector prints the number. A stat's `min` (0 unless written) and `max` (none unless written:
  about ±10 million at most, `Limits.Bound` over 100) are fixed: nothing in play crosses them, so
  a need stays within 0 to 100 forever. Modifiers on `.min` and `.max` move the effective limits
  inside them, clamped (decision 251's famine scar lowering happiness's max), and `fixed: false`
  lets them move freely: `mana: { start: 50, max: 100, fixed: false }`, raised by items. With
  fixed bounds the bake knows each stat's whole range, so it could store its value columns
  narrower (16 bits for 0 to 100); they stay 32 bits until a benchmark shows mixed widths pay in
  the passes' SIMD loops. Set aside: a unit per stat (`unit: percent`: precision and display,
  neither the stat's business), the unit in each value (a flat `-20%` beside `percent: 20`), whole
  numbers (no half point, values moving in steps of 1), two decimals for the data's stats only
  (two rules), a moving bound written with a `start` (`max: { start: 200 }`: no word, but a
  reading to learn), fixed bounds that can't move at all (decision 251's scar needing them open)
  and every bound open as before (nothing saying a need stays within 0 to 100, every stat 32
  bits).
- **A section's block sits beside its entries, which go under `types:`** (decided 2026-11-05,
  decision 285; d1's ninth question, from the user's draft; built in d1-1, `shared:` reported as
  new until e1-0). A section may write `traits` and
  `shared` beside `types:`, which holds its entries. Every entry of the section holds that block
  as if it sat just above the section's entries in the chain, so under decision 278 orc's values
  come from orc's own block, then the factions' block, then brute's, then the families' block.
  One line gives each faction its own average (`factions: { shared: { stats: { happiness: average
  } } }`), and `buildings: { traits: { destructible: { ... } } }` makes every building
  destructible, each one tuning it (`dungeon: { traits: { destructible: { health: 1000 } } }`).
  No entry name is reserved: `types`, `traits` and `shared` are the section's keys. Every section
  of `GD.yaml` moves under `types:`; the entries' keys don't change, so neither do the generated
  handles (`Factions.Goblin`). Set aside: entries in place with the block under a reserved name
  (`every`: a block that looks like an entry) and no section blocks (six factions each writing
  their average, every building its `destructible`). Built in d1-1 as: the load folds the block
  into each entry's expanded words, the entry's level (its words, then its includes') filling
  first, so the bake, the game's reads (`Words`) and the checks see it with nothing new to learn;
  an entry of the section that writes no `traits:` is given an empty block of its own to hold it.
  The block sits once in a chain, above the section's topmost entry of it: an entry whose `is`
  names an entry of its own section (a template may) holds it through that one, so the nearer
  entry's words still win over it and its modifiers count once.
  The block's `while`s are numbered once (written blocks, at index -1), carried by one template
  bit per section with prefabs (after the entries' bits), set on the section's prefabs and copied
  down the chain with what the block includes; `while` sources read `from all units`. The dump
  writes it as `units[traits]`, a path no entry's key can take, and the bake gives it with
  `GameDataBuilder.Block<T>`. A section whose entries hold no words, and named traits (decision
  291), are refused a block at its key.
- **Only a named trait's own stat has zones** (decided 2026-11-05, decision 286; d1's tenth
  question). A stat with states is a trait: its zones sit beside its `stat:` (decision 277), and a
  designer who wants zones on `mana` makes `mana` a named trait. An entity's own `stats:` and a
  word's stats stay plain numbers; a state on them is a `while` threshold (decision 213), `{ when:
  { stat: destructible.health, below: 30 }, grants: { include: [wounded] } }`. So zones are
  written in one place, and every need keeps decision 277's form. Set aside: zones on any stat,
  inside its map (decision 277's zones moving into `stat:`, a word's stat field taking two shapes,
  zones in three kinds of places) and zones on an entity's own stats too (two places, and a longer
  rule for which stats have them).
- **A shared `while` is evaluated on the type and grants to it** (decided 2026-11-05, decision 287;
  e1-0's fifth question, under decision 274). A `while` in `shared` reads the type's shared side
  only (decision 275) and grants into the type's traits, which its units hold (decision 272):
  `goblin: { shared: { while: [ { when: { has: furious }, grants: { include: [riot] } } ] } }`
  keeps `riot` on the faction while its average is furious, so every goblin, calm ones included,
  has it: one `while` where hooks need an `on_enter` and an `on_exit` kept in step. The
  companions' `while`s, a few dozen, are evaluated on the sim's thread when the views refresh
  (decision 246), after the averages settle and before the units' evaluation, so units see a grant
  on the tick it's made (decision 237); a shared `while` reading another's grant settles in the
  same refresh, bounded as `while` chains are (decision 223). Decision 251 keeps its hooks for
  e1's sake. A `while` in `traits` with `scope: faction` stays what it is: each unit's own grant,
  read from the faction. Set aside: refused in `shared` (against decision 274, and a riot needing
  two hooks kept in step).
  Built in e1-0c: `shared` reads `while` (one reading a threshold, a type's own stat coming with
  e1-0d, or granting to another receiver is new: `WhileRule.EvaluatedOnType`); each is numbered
  after the written ones (`WhileRegistry.AddShared`, its `TypeSlot`), compiled without a carrier
  (`TypeSteps`). `TypeWhiles.Evaluate` runs at the views' refresh, before the units' evaluation:
  each companion evaluates the `while`s running on it against the views, its own view without a
  scope, a scope's view by its place, in the data's order, round after round until nothing flips (at
  most `MaxChain`), what holds written to `Companions.Holds` and its grants into `Live`, made whole
  only when a `while` flips, as a unit's bits are; then `TypeWhiles.Pass` composes what passes down,
  so units see a grant on its tick. The loader judges a `shared` `while` on its type: a zone without
  a scope is the type's own average's (decision 329), a scope its chain lacks a warning (`` `brute
  (families)` has no `faction` ``). `GD.yaml`'s skeleton `fear` moved there (`factions.skeleton`'s
  `shared: { while: [ { when: { has: furious }, grants: { include: [fear] } } ] }`): `run` is
  identical before and after on three option sets, and on a copy where the skeletons stay furious,
  where removing `fear` changes 20 lines, so the comparison exercises it.
- **A trait with its own stat in `shared` gives the type that stat; its units hold the trait
  without it** (decided 2026-11-05, decision 288; e1-0's sixth question). `orc: { shared: {
  include: [morale] } }` gives the orc faction one `morale` on its companion, with its decay,
  limits and zones, which stay the type's as a shared stat's do (decision 272): the faction
  `broken` is the group's state, no orc's. The trait passes down to every orc (decision 272), its
  own words acting on each holder (decision 275); a zone's words act on the faction and reach the
  orcs through a shared `while` (decision 287: `{ when: { has: broken }, grants: { include:
  [demoralized] } }`). A unit reads the value with `scope: faction`; its own `{ stat: morale }`
  doesn't bind (decision 281), since it holds the trait but not the stat, so decision 280's
  "proven held" means held where the stat lives. The inspector shows the trait on a unit as the
  faction's. A shared stat with a value of its own (`shared: { stats: { reputation: { start: 0 }
  } }`) is likewise a real stat on the companion, as decisions 273 to 275 have it: its columns,
  decay and limits, `shared` modifiers acting on it, effects with `scope: faction` writing it,
  saved with the companion. Set aside: each holder's (`shared` including a trait meaning nearly
  what `traits` does, the faction and each orc with a morale) and refused in `shared` (no zones
  ever on a type's own stat, decision 286).
  Built in e1-0d: a named trait declaring stats, included in a type's `shared` block or granted
  by a `while` the type runs, gives the type its own stat (`GameData.OwnStatsOf`, by stat: one
  held from load counting before the same gained in play). It starts, decays and is bounded as its trait declares it, with what the type's `shared`
  blocks tune of it field by field, the entry's over its section's (`GameData.OwnStat`: `shared: {
  include: [morale], morale: { stats: { value: { start: 60 } } } }`); a tune in a `shared` block
  of a trait the block doesn't include doesn't bind, with a warning (`BindTunes`). One gained in
  play starts from its start each time it's gained and leaves its zone when lost (decision 305's
  rule). A unit type including the trait in its own `traits` keeps each unit's own stat beside
  the type's. `shared: { stats: ... }` with no trait stays new. The sim's side is decision 334's
  note.
- **A word says whether it can be shared; until it does, a use in `shared` is the developer's
  to-do** (decided 2026-11-05, decision 289; e1-0's seventh question, kept data-driven at the
  user's request). `[Word]` gains a sharing setting beside `On`, with three states. Not set, the
  default: a use in `shared` is new, as an unknown word is (decisions 76 and 108), read and
  checked, listed in `check`'s developer to-do with every place it's used ("`storage` in
  `shared`: not implemented"), so a designer writes what they want and asks for it by writing it.
  Yes: the word's system handles the companion, its linked stats living on the type (decision
  288), and the data works with no change. Never, the developer's answer when sharing means
  nothing (`mobile`: a faction doesn't walk): a use in `shared` doesn't bind (decision 281),
  removed with a warning saying the word acts on each unit and belongs in `traits`. Set aside:
  every word allowed in `shared` (unit systems running on a faction entity with no warning), no
  game words in `shared` (against decision 274) and a yes-or-no flag (a use not yet supported
  read as refused, no request reaching the developer).
  Built in e1-0d: a `Sharing.Yes` word in a type's `shared` block, or in a named trait the type
  holds from load, is read there and baked on the type's companion (`SimContent.BakeTypes`,
  `TraitBake.TargetType`): a stat it sets is the type's own (`StatColumns.SetOwn`, decision 334),
  decaying within its limits and never modified, since no data modifier names a word's stat. The
  reader tracks the words a `shared` block holds as it does a `traits` block's
  (`DataReader.Track`), so a keyed word's keys are numbered with the others'. The language server
  offers them in `shared`. A `Bake` writing a prefab's shared component (`[SharedFixed]`,
  `[SharedState]`) would fail on a companion, which isn't a prefab; no shareable word does yet.
  The test game's `moods` is the first such word (`TypeStatsTests`); Messy's words don't say yet.
- **The legacy checker retires with d1-1** (decided 2026-11-05, decision 290; d1-1's first
  question; done in d1-1). d1 rewrites `GD.yaml` step by step (sections under `types:`, stat paths, needs as
  traits, `gauges:` going), and the legacy checker reads the old shape: with families under
  `types:` it takes `types` for a family, and every reference to one breaks. So from d1-1 the new
  loader is the one check: it checks what it declares (families, factions, units, named traits,
  gauges), and lists the sections it doesn't declare yet (buildings, resources, map objects,
  requests, templates, categories, director) as new, with every place they're used. `GD.yaml`
  moves to d1's shape whole, those sections too, so the file stays one language; `CLAUDE.md`
  drops the second checker. Until those sections are ported, nothing checks their ids and fields.
  Set aside: declaring every remaining section and word first (a large step before d1, in the old
  vocabulary, declared again as d1 changes stats) and teaching the legacy checker each d1 change
  (work at every step on code being deleted).
- **Named traits go under `types:` too, with no section block** (decided 2026-11-05, decision 291;
  d1-1's second question; built in d1-1). Every section of entries writes them under `types:`, so a designer
  learns one rule: `traits: { look_schema: {...}, types: { berserk: {...} } }`. A named trait is a
  type of trait, each holder holding an instance of it, as the backend has it. A `traits:` block
  at that section's level is an error: a named trait has no section block, its words written in
  each, or in a common trait it includes. `gauges:` keeps its shape until d1-4 removes it. Set
  aside: named traits flat (`traits: { berserk: ... }`: two section shapes, named traits the one
  exception).
- **d1-2 merges words field by field; tuning a named trait comes with needs as traits, d1-4**
  (decided 2026-11-05, decision 292; d1-2's first question; orders decisions 278 and 283; built
  in d1-2). d1-2
  records which fields each word value writes and merges values field by field wherever words
  meet: an entry's own words over its includes, over its section's block (decision 285), down its
  `is` chain; each entry's words come out whole, and its prefab bakes them so. A required field may
  be written at any level of the chain, an error only when none writes it. `GD.yaml`'s first user:
  starting values shared in the units' block, each unit writing its own decay. Tuning a named trait
  by key (decision 283) waits for d1-4, where needs become traits with a stat of their own, its
  first user and what it mostly tunes. Set aside: both in d1-2 (tuning built on the test game's
  words alone, with no user in `GD.yaml` for two steps, against decision 147, and its rules for a
  trait's stat settled in d1-4 anyway). Built in d1-2 as: each word value keeps a mark of the
  fields it writes (one bit each, so a section or a word declares at most 64 fields, the
  generator's LOUM1221) and where it's written; `Fill` takes from further up only the fields a nearer value doesn't write, each
  field kind merging its own way (`FieldShape.Merge`); decision 165's collision is per field
  (`moods.calm.decay`); a word's required field is checked on each entry's held words, never
  where it's read, a field missing at one place said once; the dump writes only the fields written; the bake gives each value with its
  mark (`builder.Word(value, 0x1UL)`), so baked data merges as loaded data does.
- **A value with parts is replaced whole; a map keyed by ids or names merges key by key** (decided
  2026-11-05, decision 293; d1-2's second question; refines decision 278's "a map merges key by
  key"). A rate (`decay: { amount, every }`) and a range (`{ min, max }`) are one value each,
  written lower whole: `decay: { amount: 2 }` keeping an `every` from above would be a rate nobody
  wrote. A map keyed by ids or names (`slots: { relic: 1 }`, `workers: { worker: 1, brute: 1 }`)
  merges key by key, so a unit adds a slot to its section's without repeating them; a key written
  lower replaces that key's value, and taking one away is writing it 0. A map keyed by ids keeps
  the ids' order; one keyed by names, whose order is the data's (a gauge's zones rise), keeps the
  order written further up, a name written lower again taking its value in place, its new names
  after (built in d1-2). A keyed word's keys
  (`needs: { joy: {...} }`) merge so already (decision 165), each key's value field by field
  (decision 278). Set aside: every map key by key, rates included (a rate nobody wrote, silently)
  and every map replaced whole (a unit repeating its section's slots to add one, the section's
  value no longer counting once a unit writes its own).
- **The game's code reads what an entry holds, whole: its chain merged** (decided 2026-11-05,
  decision 294; d1-2's third question; built in d1-2: `TraitsData.Held` on every entry of a
  section whose entries hold words, read by `Words`; the prefab bakes, whole, the words and keys
  its own level gives, the rest staying its base's through IsA, so a shared state set on a base
  in play still reaches every prefab below it, decision 42). `Words`, what a game's code and checks read
  (`unit.Traits.Keyed<NeedData>()`), gives the entry's words merged field by field over its whole
  chain: its own level (its words, its includes', its section's block), then up its `is` chain.
  A grunt writing no `mobile` reads its family's; a unit writing only a need's `decay` reads the
  whole need. The code never sees half a value, the same words its prefab bakes, and "`is`
  inherits" holds in code as in the sim. What each level writes itself stays Loum's, for the
  trait tree. Set aside: the entry's own level (a field it doesn't write read as its default,
  `start: 0`, the code walking the chain itself) and both (more API, the second view with no
  reader).
- **The trait tree shows one line per field** (decided 2026-11-05, decision 295; d1-2's fourth
  question; amends decisions 166 and 168's lines; built in d1-2). Each field a level writes is a line of its own,
  with its source and its own replaced mark: `needs.joy.decay: 0.5 % every 5 s (0.1 %/s)  own`,
  `needs.joy.start: 100 %  all units`, `needs.joy.decay: 1 % every 10 s (0.1 %/s)  all units,
  replaced`. So each field's source shows, as decision 278 asks, a designer finds the very field
  they wrote, and a presenter gets one item per field to style. A word with one field reads
  `mobile.speed: 3`; a word or key written with no field keeps its name alone. The `traits`
  command, `run --unit` and their tests change with it. Set aside: a line per word or key with its
  replaced fields marked inside its text (a mark no presenter can style, a line replaced only when
  all its fields are) and a line per word or key showing what the entry holds, each field's source
  beside it (the replaced values gone from view, lines no longer what each level wrote).
- **Needs become traits first, on Loum's own stats; the rest of the stat model waits for its
  users** (decided 2026-11-05, decision 296; d1-3's first question; reorders decision 292's plan).
  d1-3 builds what needs as traits use: a named trait declaring its own stat and its zones
  (decisions 277, 284 and 286) and a key tuning a named trait (decision 283); `gauges:` and the
  keyed stat words (`Stats = true`, Messy's `needs` among them) retire, `GD.yaml`'s needs and the
  test game's stat words moving into traits, once. The rest of decisions 276 and 284 comes with
  its first user: stats a word declares (`[Stat]`, `combatant.attack`, when combat is ported), an
  entry's or a trait's other `stats:` (`mana`, `berserk.rage`), and d1-6's linked stats in play.
  Set aside: the stat model first, needs as traits after (its forms with no user in `GD.yaml`, or
  needs and gauges migrated twice) and both in one step (the largest step, one review for all).
  Built in d1-3 as: Loum's own keyed word `stats` (`StatData`: `start`, `min`, `max`, `decay`,
  `fixed`, a new `UnitKind.Decimal` and `bool` field kind), keyed by the stat's name and on any
  section, never written by its key yet (`stats:` is new, decision 296); `TraitEntry` gains
  `margin` and `zones`, its zones checked against its stat (the first at its `min`). A gauge is a
  named trait with zones (`GameData.Gauges`, in the traits' order), its entity a plain one
  (`SystemSetup.GaugeOf`; `EntityOf`, which served the gauge prefabs, goes), its stat the trait's own key; `GaugeEntry`, grouped sections and
  their handles are gone. A stat is named by its trait, `hunger`, `hunger.decay`; `x.y` naming a
  word with code is an error, one with none new, and a name no trait gives a stat an error with
  the closest. A tune is bound at load (`GameData.BindTunes`): the level, a level above or its
  section's block includes the trait (a block: itself, or above every entry holding it; a named
  trait: its own includes), else it's a warning and left out before the includes are expanded; a
  tune of a trait with no stat, or writing `zones` or `margin`, is an error, and its other keys
  are new. A named trait isn't named like a word or a reserved key (`stat`, `margin` and `zones`
  join LOUM1219). Each entry's held stats are checked (`min` not above `max`, `start` within
  them). `Limits.Fixed` clamps the computed limits to the bounds written unless `fixed: false`.
  `Stats = true`, `WordShape.Stats`, LOUM1218 and Messy's `NeedData` retire; `WordBake.SetStat`
  becomes Loum's own. The trait tree and messages show a stat as written, `hunger.stat.start: 100`,
  with no unit; `run`'s columns are each stat's average and each gauge's zones, `hunger zones`.
  The test game keeps `moods` as a plain keyed word; its stats in conditions and zones moved to
  named traits.
- **A trait's own stat is written under `stat:`, in its definition and in a tune** (decided
  2026-11-05, decision 297; d1-3's second question; amends decision 277's tune example). `hunger:
  { look: {...}, stat: { start: 100, max: 100, decay: {...} }, margin: 2, zones: {...} }`, and a
  level tunes it the same way, `hunger: { stat: { decay: { amount: 1, every: 5s } } }`, merged
  field by field (decision 278). So a stat has one shape wherever it's declared (a trait's
  `stat:`, later an entry's `stats: { mana: {...} }` or a word's stat field), `stat` is one
  reserved key, and a stat's fields stay apart from the trait's words. Its paths stay the
  stat's: `hunger`, `hunger.decay`. Set aside: the stat's fields at the trait's top level
  (`start`, `min`, `max`, `decay`, `fixed` reserved from words, a trait's stat mixed with its words,
  and written otherwise than a stat in `stats:`) and `stat:` in the definition but flat in a tune
  (a tune no longer the definition's shape, the merge needing a mapping). Built in d1-3: the
  reader reads a named trait's `stat:` and a tune's as the value of `stats` under the trait's
  name, so the definition and its tunes merge as any keyed word's values do (decision 292).
- **A trait that tunes another wins over it in a level's includes** (decided 2026-11-05,
  decision 298; d1-3's third question, from its review; amends decision 165's collision). A level
  writing `include: [ calm, soothing ]`, `soothing` including `calm` and tuning its `start`, gets
  `soothing`'s value: of two values for one field, the one from a trait reaching the other's
  through its includes is the more specific, and wins, as a level's own fields win over its
  includes (decision 278). It's decided by where each value comes from, so `calm` carried in a
  bundle (`include: [ needs, soothing ]`, `needs` including `calm`) or a tune deeper in a trait
  (`soothing` included by `deep`) follows the same rule. Two included values for one field stay
  an error when neither comes from a trait reaching the other's (`soothing` and `angry` both
  tuning `calm`), and so do two includes each winning a field of the other's (each tuning what
  the other brings), since a level's includes merge in one order: write it in the level. So
  `include: [ hunger, glutton ]` works as "have hunger" twice should, the tune `glutton` carries
  applying (decision 283). Built in d1-3: a level's includes merge in an order where, for each
  field two of them write, the one holding the more specific value comes first, each placed
  just before the first that waits for it, otherwise in the order written; each field is kept
  from the first, and the trait tree lists them in that order. Set
  aside: keeping the error (the designer dropping `calm` from the list, or writing the field in the
  level: an error for what reads as one intent).
- **Berserk's own stat is linked stats' first user** (decided 2026-11-06, decision 299; d1-4's
  first question, the user asking for first users before the hardest part left). `berserk`, granted
  to brutes while furious, declares its own stat, its rage (`stat: { start: 100, max: 100, decay:
  ... }`), with two zones: `spent` and `raging`, the attack bonus moving from the trait to
  `raging`, so berserk fades as its rage does. It's decision 279's own example ("a new berserk, a
  new rage") on data `GD.yaml` already grants, and it uses every hard piece of linked stats in
  play: a stat appearing and going with a trait granted by a `while` (its columns moving the
  unit's table), its zones placed from none when it comes back (decision 279), and left when it
  goes (decision 282). Set aside: a fever from filth (`while: { has: filthy }` granting `fever`,
  the backlog's "can poop make units sick?": the same mechanics, plus a sickness to design first)
  and both at once (the fever as a second user, its design not settled). Built in d1-4: `berserk:
  { stats: { rage: { start: 100, max: 100, decay: { amount: 5, every: 1s }, zones: { spent,
  raging } } } }`, `raging` carrying the +20 % attack.
- **`combatant.attack` is the first stat that isn't a trait's own** (decided 2026-11-06, decision
  300; d1-4's second question; how it's declared is decision 301). `attack` becomes a stat each
  unit holds, `combatant.attack` its path, moved by the brutes' +10 % and by berserk's `raging`
  zone (decision 299), so one flow runs both: a brute turning furious gains berserk, its rage
  starts at 100, `raging` lifts its attack, and the bonus goes as the rage fades. Nothing reads
  attack yet (no combat): `run --unit`, `traits` and tests show it. Set aside: `builder.rate`
  (moved in play by sleep's `exhausted` already, but the berserk chain then ending on a stat with
  no code) and both (two stats ported in one step). Built in d1-4: `combatant: { stats: { attack:
  { start: 10 } } }`, included by every unit (`units.traits`), orcs and trolls tuning it to 15;
  `run` shows its average, the brutes' +10 % in it.
- **The data declares every stat; the code reads one by a baked handle** (decided 2026-11-06,
  decision 301; d1-4's third question, the user's: "attack is just another stat on a trait";
  amends decisions 276, 296 and 297's word stats). `combatant` is a named trait whose stats,
  beside its own (decision 297), go under `stats:`, each named with the trait,
  `combatant: { stats: { attack: { start: 10, min: 0 } } }` for `combatant.attack`; a level tunes
  one as its own, `combatant: { stats: { attack: { start: 15 } } }`, field by field (decision 278).
  So a stat is declared one way, in the data, by a designer: no `[Stat]` field, and a word keeps
  configuration with a C# unit or meaning (`mobile.speed` in tiles/s, `digests.after`). Code
  needing a stat reads it by a handle the bake writes, as for entries (decision 117): removing
  the stat from the data fails the build where the code names it. Set aside: a word declaring a
  stat in C# (`[Stat] public long Attack`, the data staying `combatant: { attack: 10 }`: a
  second place stats are declared, and none a designer can add to a word).
- **d1-4 builds a trait's other stats and linked stats in play together** (decided 2026-11-06,
  decision 302; d1-4's fourth question). One step, one review, for the whole chain its first
  users make (decisions 299 to 301): `combatant.attack` declared in the data with its handle, and
  berserk's stat coming and going with its grant, its `raging` zone moving that attack. What
  doesn't bind (decision 281) follows as d1-5, closing d1. Set aside: the trait's other stats
  first (d1-4) and linked stats after (d1-5) (two smaller reviews, the chain whole only at the
  second) and linked stats first (on the test game's stats, `GD.yaml`'s chain a step later).
- **A linked stat's columns stay on every unit that can gain it, toggled by Flecs** (decided
  2026-11-06, decision 303; d1-4's fifth question; settles what decision 279 left to the build).
  A stat a trait declares, when the trait can be gained in play (a `while`'s grant), has its
  columns on every prefab whose units can gain it, known at bake, each column toggleable (Flecs'
  `CanToggle`): gaining the trait enables them on the unit, its value written from its `start`
  (decision 279), and losing it disables them. No table move, so a mass event (a famine, a
  thousand brutes turning furious in one tick) sets bits, as decisions 159 and 172 kept levels and
  grants; every query skips a disabled unit by itself, so the decay, stats and threshold passes
  keep their code, the binding's chunk iteration walking the enabled ranges Flecs yields. A save
  holds the columns with their enabled bits. Its build first checks that Flecs toggles pair
  components (`(StatValue, berserk)`) and measures the decay with toggles against today's
  benchmark; if either fails, it comes back with our own bit instead. Set aside: table moves
  (columns added and removed: rows copied in mass events, tables split by which linked stats a
  unit holds) and our own bit (a test per unit in every stat pass, the SIMD decay's among them).
- **A linked stat is held when its trait's bit is: the passes mask its loops** (decided
  2026-11-06, decision 305; d1-4's fifth question again, after decision 303's measure failed;
  replaces decision 303's storage). Flecs' toggles were measured as decision 303 required, its
  numbers kept on the Linked Stat Storage page: making `StatValue` toggleable costs nothing for
  stats that never toggle (1.02 ms for two stats at 1M units either way), but a linked stat on one
  unit in two takes 58.0 ms at 1M (500,000 ranges: Flecs walking them 7.3 ms, the binding's crossing
  per range 11.6 ms, the decay set up per range 39.1 ms), and play scatters them. So a linked
  stat's columns stay on every unit a `while` can grant its trait, known at bake, as decision 303
  had them, and the unit holds the stat while its trait's bit in its trait words is on, the bit the
  while service already sets (decision 209): nothing new stores "held". The passes over a linked
  stat read that bit as a mask, 8 units at a time: the decay blends the old value back where it's
  off, zones place only holders and a unit whose bit went off leaves its zone that tick (decision
  282), averages count only holders; stats that aren't linked keep today's loops. The trait coming
  back writes the stat's `start` and marks the unit (decision 279). A save holds the columns and
  the trait words, as today. Its build first prototyped the masked decay and measured it at 1M
  (`MaskedDecayBenchmarks`): one stat's loop takes 0.25 ms today, and masked 0.47 ms with one unit
  in two holding it, 0.25 ms with a contiguous half, 0.15 ms with none (a run of 8 with no holder
  skipped). The mask is read with SIMD when a unit has one trait word (up to 64 traits: two vector
  loads, a shift, a narrow to 8 lanes), lane by lane past that. So today's two stats with a
  scattered linked stat come to about 1.5 ms at 1M. The toggle code written for decision 303 went.
  Set aside: Flecs' toggles kept (fine at Messy's 800 units, 58 ms at Loum's 1M target, decision
  49) and table moves (holders only iterated, but a mass event copying a row per unit, about
  200 ms for 1M at once, which decisions 159 and 172 avoided). Built in d1-4: the linked stats are
  those a trait reached by a `while`'s grant to its subject declares (`GameData.LinkedTraits`).
  Their columns are baked, from the trait's definition, on each prefab whose template carries
  such a `while` (any, when a trait that can be granted carries it) and doesn't hold the trait
  from its data; a prefab holding it from its data holds the stat as any other, so a pass masks
  a part only where its template lacks the trait's bit: the decay (`DecayHeld`), the zones (a unit
  not holding the stat is in none, leaving the one it was in with a `ZoneChanged` to -1), the
  thresholds (off) and the watched averages (holders counted). Starting needs an edge the bit
  alone can't give, so each unit has one bit per linked stat, `TraitBits.Started` (registered
  only with linked stats, 8 bytes a unit), set when the while service starts the stat on a marked
  unit whose trait's bit came on (its value from the prefab's start, its remainder and period
  cleared, the second stats pass computing it whole) and cleared when the bit goes; "held" stays
  the trait's bit. A `while` grants a trait declaring stats to its subject only, a granted trait
  tuning another's stat is an error, and a threshold on a linked stat outside decision 280's
  proofs leaves its `while` out with a warning (decision 281).
- **Every stat is named, under `stats:`; a stat's zones are its own; handles nest by trait**
  (decided 2026-11-06, decision 304; d1-4's sixth question, the user's: "what if every stat has
  to be named?", after choosing handles nested by trait; amends decisions 276, 286 and 297). A
  named trait declares its stats under `stats:`, each with a name: `hunger: { stats: { value: {
  start: 100, max: 100, margin: 2, zones: {...} } } }`, `combatant: { stats: { attack: {...} } }`.
  No stat is unnamed: `stat:` goes, and with it the trait's own stat as a special case. A stat's
  path is always `trait.stat`, `.decay`, `.min` or `.max` after it (`hunger.value.decay`), so the
  reader never guesses whether `x.y` is a part or a stat. A stat's `margin` and `zones` are
  written in the stat they split, any stat of a named trait (decision 286's "only the trait's
  own" becoming "a named trait's stats, never an entry's"); a tune writes the stat's other fields,
  its zones staying the definition's (decision 278). The bake's handles nest by trait,
  `Stats.Hunger.Value`, `Stats.Combatant.Attack`, with no special member for a trait's own stat.
  `GD.yaml`'s needs each name their stat `value` (`hunger.value`, `happiness.value`: a need is one
  number, so its stat is its value, the user's choice in the build's plan). Set aside: a trait's own stat kept
  (`stat:` beside `stats:`, its handle `Stats.Hunger.Stat`: two forms, paths read by guessing, a
  special name in the handles). Built in d1-4: `StatData` gains `margin` and `zones`, decision
  286's checks moving from `TraitEntry` to the load, on each stat a named trait declares, on data
  with no other error; a stat's key is `trait.stat`, the reader keying a definition's `stats:` and
  a tune's by the trait's name. `stat:`, or `margin` and `zones` among a trait's words, is an
  error pointing to `stats:`, and no longer reserved from words (LOUM1219). A path is two or three
  parts: `hunger` alone or `hunger.decay` is an error listing the trait's stats, a word with code
  an error, an unknown trait new with the closest name. A gauge is a stat with zones
  (`data.Gauges` of stat keys, `data.Zones(key)`, `GaugeOf(key)`), its zones' traits named where
  written, `traits.hunger.stats.value.zones.starving`. The bake writes `Stats.Hunger.Value`, a
  `StatKey`, read with `data.Stat(...)`; a stat named like its trait or a member every class has
  is an error at load, and a section keyed `stats` is refused (LOUM1217). `run`'s columns are
  named by the stat, `hunger.value zones`; `GD.yaml`'s needs write `stats: { value: {...} }`.
- **A name that leads nowhere is dropped where it can be; `is` and required fields stay errors**
  (decided 2026-11-06, decision 306; d1-5's first question; settles decision 281's reach over an
  entry's own fields). Of the references naming nothing, what can be dropped without changing what
  an entry is doesn't bind: removed, with a warning at its line (decision 281). Inside a block of
  words, an `include` entry, a modifier, a `while` whose condition or grant names nothing (whole),
  a tune; on an entry, an id map's key (`recruits: { gruntt: 3 }`, the key alone) and an optional
  field (`watched: calm.vaule`, left unset). A stat path naming a trait the data doesn't have
  stays new (decision 308, amending this one's first answer). `is` stays an error, since dropping it would change what the entry is (a
  grunt of no faction, none of its family's needs), and so does a required field, with nothing to
  fall back on. Set aside: block items only (decision 281's list as written: a typo in `recruits`
  still blocking the whole dev game) and everything, `is` included (a dev game running with units
  that lost their chain). Built in d1-5: `DataReader.Unbound` says it, `{message} This modifier is
  left out (decision 281).`, each item naming what it leaves out: `This include`, `This key`,
  `This field`, `This modifier`, and the whole `This while` for a condition or a grant naming
  nothing (a grant's include too, never a partial grant). A stat that doesn't resolve once every
  key is known (`hunger.vlaue`, `hunger` alone) is said then, and what names it taken out
  (`GameData.Unbind`): a section's or a word's stat field left unset, a block's modifier, a
  `while` whose threshold or grant names it. An unknown section (`fations.goblin`) or scope word
  stays an error: those are code's names, not the data's. A tune of a stat its trait doesn't
  declare is `This tune`, and a stat resolves only against the stats named traits declare, so
  the key that tune wrote is no stat to name, and the bake writes it no handle. A required stat field naming no stat stays an error, and one
  naming something with no code yet is one too, saying so. A field left unset isn't
  written (a word's bit cleared), so its chain's value applies (decision 292), and a grant
  modifier whose path is new leaves its `while` out too, never a partial grant.
- **What no unit a block reaches can ever hold doesn't bind, said at load** (decided 2026-11-06,
  decision 307; d1-5's second question; moves decisions 220's and 241's checks from the sim's
  start to the load, and builds decision 281's "a modifier on a stat its owner can never hold"). A
  threshold on a stat, a scope's level and a modifier's stat are judged over every unit the block
  holding them can reach: an entry's own units and those below it, a section block's entries, a
  named trait's includers, any unit when a `while` can grant that trait. When none can ever hold
  the stat or have the level, the item doesn't bind: the `while` is removed whole, the modifier
  alone, with a warning at its line (decision 281). So a modifier on a stat that's never there no
  longer does nothing in silence, and a threshold typo no longer stops a dev game from starting;
  a baked build is checked at the bake. Set aside: modifiers at load and thresholds and scopes
  left to the sim's start (two places and two outcomes for one kind of mistake) and leaving it
  as it was (a modifier on a missing stat silent). Built in d1-5: `GameData.CheckHolders`, in
  `ExpandIncludes` once the zones are linked and before the includes are expanded: a block's
  holders are the entries with prefabs whose chain holds it (a template spawned by hand can hold
  a `while`, as the sim's check had it), every one when a `while` or a zone can give its named
  trait; a holder holds a stat when its chain includes the stat's trait, or a `while` it holds
  can grant it (decision 305). A block no entry holds isn't judged, as a named trait nothing
  includes isn't checked (decision 292). A grant's modifier no holder can use leaves its `while`
  out, as a grant naming nothing does (decision 306). The `while`s are judged again until none goes,
  what can be gained recomputed each time: one left out may be the only grant of a linked trait,
  and then what reads that trait's stat goes too; the modifiers are judged last. The builder
  throws on the same items. The sim's checks at its start (`CheckThresholdStats`, `CheckScopes`)
  went. A Debug bake that printed a warning isn't stamped, so the next build bakes and lists it
  again until it's fixed.
- **A stat path whose first part names nothing yet stays new** (decided 2026-11-06, decision 308;
  d1-5's third question; amends decision 306, which had it unbound). `builder.rate`,
  `explorer.reveal_radius` and a typo `hungr.value` are new, the closest name as a hint: a first
  part the data doesn't have yet is something planned, the developer's or the designer's to-do,
  as an unknown key in a block is (decision 76). Only a trait the data has naming a stat it
  doesn't declare (`hunger.vlaue`, `hunger` alone, `hunger.decay`) doesn't bind (decision 281).
  `GD.yaml` uses such paths on what isn't written yet (three `builder.rate`, one
  `explorer.reveal_radius`), which decision 306's first answer would have made warnings, failing
  Release. Set aside: new only when the first part is written somewhere as a key (a path's
  verdict hanging on a key elsewhere in the data) and unbound as decided first (Release failing
  on `GD.yaml` until those paths go).
- **e1 builds `shared` first, then hooks and effects, then stacks** (decided 2026-11-06, decision
  309; e1's first question after d1; carries decision 263's "e1 in its own steps"). e1-0: the
  `shared` block (decisions 271 to 275 and 287 to 289), its averages declared instead of inferred
  from the `while`s reading them (decision 197), its traits passing down, its `while`s granting
  to the type. e1-1: hooks and effects (decisions 248 to 252 and 270), on units and on types at
  once, since decision 271 puts a type's hooks in its `shared` block: the famine scar and the
  riot (decision 251). e1-2: stacks per effect line (decisions 253, 264 and 265). Each step
  reviewed and committed on its own. Set aside: unit hooks first (the famine scar sooner, but
  hooks built for units and reopened for types) and one step (the largest review yet).
- **A shared average names its stat by path: `shared: { average: [happiness.value] }`** (decided
  2026-11-06, decision 310; e1-0's question after d1, the user's point that a trait may declare
  several stats; amends decisions 273 and 276's form). `average` is a reserved key of a `shared`
  block, a list of stat paths, each as modifiers, conditions and effects name it: one line,
  growing with each stat (`[happiness.value, hunger.value]`). The type holds the stat's trait with
  only the stats it averages, so its zones are the type's (decision 272) and `has: furious, scope:
  faction` or a `shared` `on_enter_furious` read it with no new name; another stat of that trait
  isn't the type's, so `scope: faction` reading it doesn't bind (decision 288). Its units keep
  their own, the average not passing down. A path no unit of the type can hold doesn't bind
  (decisions 281 and 307). A type's own value stays `include: [morale]` (decision 288): two
  intents, two forms. Set aside: the trait's name with `average` (`happiness: average`: it names
  a trait, not one of its stats), `include` with a tune setting the stat to `average` (two lines,
  and `include` alone, forgotten its tune, a valid stat of the type's own with no warning) and the
  tune alone bringing the trait (a key adding a trait, against decision 283, in `shared` only).
  Built in e1-0b: `AverageData` in `Loum/Authoring/Averages.cs`, Loum's `[TraitData("average", Lines
  = true, Sharing = Sharing.Yes)]`, its `Stat` required, a path alone its short form. A line whose
  stat no unit below its level can hold, counting what a unit can gain in play, is left out with a
  warning (`` `average: fury.value`: `fury.value` is on no unit below `all factions`: there's
  nothing to average (decision 310). ``, `GameData.CheckAverageStats`), judged again with the
  `while`s until nothing more goes.
- **e1-0 builds the whole `shared` block** (decided 2026-11-06, decision 311; e1-0's scope). Every
  form decisions 272 to 275 and 287 to 289 settled, with decision 310's `average`: averages
  declared, a `shared` `while` evaluated on the type and granting to it, what `shared` includes or
  grants passing down to the units, a type's own stat (`include: [morale]`), `shared` modifiers
  acting on the type's stats, and `[Word]`'s sharing setting. `GD.yaml` uses what it has a use
  for (every faction's average replacing the inferred ones); the test game covers the rest. So
  nothing a designer writes in `shared` waits on code, as decision 274 meant. Set aside: only
  what `GD.yaml` uses (each other form built with its first user, as decision 296 did) and
  averages only (passing down pushed into e1-1 with the hooks).
- **An average is read, never written** (decided 2026-11-06, decision 312; e1-0's question on
  modifiers and averages, the user's: "average should not be targetable"; amends decision 275).
  Conditions and hooks read an average and its zones (`has: furious, scope: faction`, a `shared`
  `on_enter_furious`); no modifier acts on it. A trait passed down from `shared` (decision 272)
  moves each unit's own value, so the average moves through its units, once; the type holding
  the trait isn't a target for it. The `shared` block's own `modifiers` naming an averaged stat
  don't bind (decision 281): left out with a warning saying an average is its units' values, a
  modifier moving theirs. So decision 275's monument lifting the faction's mood is a trait
  passed down, every goblin's happiness rising. On a type's own stat (decision 288) modifiers act
  as decision 275 has them, since no unit holds it. What an effect writing an averaged stat at a
  type's scope does is e1-1's. Set aside: what passes down counting through the units with the
  block's own modifiers on the average (a value that is neither its units' nor the type's own)
  and every holder, the type included (a passed-down modifier counted twice in the average). Built
  in e1-0b: an average is read through its zones only, a `has:` or a zone range at a template's
  scope; `modifiers` in `shared` are new (`ModifierData` says `Sharing.NotYet`), so this decision's
  warning on one naming an averaged stat comes with e1-0d's `shared` modifiers.
- **A template's average is the average of the averages just below it; weighting by units is
  asked for by name** (decided 2026-11-06, decision 313; e1-0's question on how averages combine,
  the user's: every level's average readable, "a family's is the average of its factions'
  averages, a faction's of its units'"; amends decision 258's sums). By default each template
  directly below counts once: a unit type averages its units, a faction its unit types'
  averages, a family its factions', so each faction has one voice in its family whatever its
  size (10 orcs at 80 and 2 trolls at 20 make the brutes 50). A template with no living unit has
  no average (decision 239) and the level above skips it. An average line may instead ask for
  every unit to count once at its level (the brutes 70), with a keyword settled with the
  declaration's form. Which one `GD.yaml`'s happiness uses is the designer's choice, asked of
  them with that example. Computed after the zone pass, a few dozen templates, each level from
  the one below, truncated as decision 197 has it. Set aside: weighted only, as decision 258 sums
  (a large faction drowning a small one's mood in its family, with no way to give each a voice).
  Built in e1-0b: `ThresholdsSystem.Settle`, after the zone pass's sums, takes the templates deepest
  first (`SimContent.DeclareAverages` orders them by chain depth). By templates, each template
  directly below with a living unit counts once, and so do the template's own units when it has some
  (a unit type's are all its units), the parts' sum divided by their number, truncated; by units,
  every template below adds its units' sum and count, one division. A template's count is every
  living unit below it either way, so `no units` (decision 239) means none below. `AveragesTests`
  checks both on one family.
- **An average written on a level gives every template below it theirs** (decided 2026-11-06,
  decision 314; e1-0's question on declaring averages). `families: { shared: { average:
  [happiness.value] } }` gives every family, faction and unit type its average and zones, each
  family's made of its factions', each faction's of its unit types' (decision 313): one line
  makes the average readable at every level below where it's written (`has: furious, scope:
  faction`, a faction's `shared` `on_enter_furious`), and nothing above. A level below may write
  its own line, to weight it differently. Set aside: each level writing its own (three lines
  depending on each other, the family's alone an error) and the levels below computed for the
  one above but readable only where written (a line to read what the sim already computes). Built in
  e1-0b: `GameData.AveragesOf(section, index)`, fixed at load (decision 328): a template's own
  level's lines (its entry's `shared`, then its section's, the entry's winning a stat both name),
  then each level's up its chain; each template with one gets a `TemplateAverage` slot on its
  companion, unit types included. `GD.yaml` writes `families: { shared: { average: [ happiness.value
  ] } }`, and the averages inferred from the `while`s reading them (decision 197's watched ones) go.
- **An average line is a stat path, or a map with its stat and its mode: `{ stat: hunger.value,
  by: units }`** (decided 2026-11-06, decision 315; e1-0's question on decision 313's keyword, the
  user's idea of a keyword taking the stat and its mode). `average: [ happiness.value, { stat:
  hunger.value, by: units } ]`: the path is the short form of `{ stat: happiness.value, by:
  templates }`, the default, never needed; `by: units` counts every unit below the level once. A
  later mode (a median, a minimum) is one more value of `by`. The levels a line gives an average
  (decision 314) take the default unless they write their own line, so a family weighted by
  units leaves its factions averaging their unit types. Set aside: a second key (`weighted:
  [hunger.value]`, one more reserved word and a key per later mode) and a map keyed by path (the
  mode written on every line, decision 310's list turned into a map). Built in e1-0b: `AverageData {
  Stat Stat; AverageBy? By; }` with `enum AverageBy { Templates, Units }`, read by a new field kind,
  an enum (`EnumField`: its members in snake_case, a wrong value an error with the closest one; the
  generator maps it, LOUM1206 listing it and LOUM1227 refusing an enum with no member; the builder
  refuses a value outside its members); `by` counts on the line's own level only, the levels it
  reaches below taking `templates`.
- **A word's sharing is an enum on `[Word]`: `Sharing = Sharing.Never`** (decided 2026-11-06,
  decision 316; e1-0's question on decision 289's form). `enum Sharing { NotYet, Yes, Never }`
  beside `On` and `KeyedBy`, `NotYet` its zero and the default: a use in `shared` is new (the
  developer's to-do); `Yes`, the word's component sits on the type's companion and its system runs
  there as on any entity; `Never`, a use in `shared` doesn't bind, a warning saying the word acts
  on each unit. Messy has no game word yet: the test game covers it (`mobile` is `Never`). Set
  aside: two attributes on the struct (`[Shared]`, `[NeverShared]`: both at once needing a
  generator error) and two bools (both true a load error, a bool per later state). Built in e1-0b:
  `Sharing` on `[TraitData]`, the generator passing it to `TraitShape.Sharing`. A `shared` block
  reads only `average` for now (`TraitShape.ReadInShared`): another `Yes` trait is new there until
  e1-0d, a `NotYet` one new, a `Never` one a warning, left out; `include` and `while` there are new
  until e1-0c, an `on_` key until e1-1, an unknown key new with the closest trait as a hint
  (`DataReader.ReadShared`). The test game's `needs` is `Never` and its `moods` `Yes`.
- **A list key is sugar for one anonymous trait per line; `average` is a trait kind any block may
  carry** (decided 2026-11-06, decision 317; e1-0's ninth question, the user's model: "a modifier
  is just a trait, with its own system to apply it"; amends decision 310's "a reserved key of a
  `shared` block"). A trait kind is a trait with parameters and its own system: a modifier (`stat`,
  `flat` or `percent`; Loum's stats pass sums it), an average (`stat`, `by`; the roll-up after the
  zone pass, decision 313), a game word (`destructible`). `modifiers: [a, b]` and `average: [a,
  b]` in a block include one anonymous trait of that kind per line, with its parameters: they come
  and go with the block, every level's lines count down the chain as includes join (decision
  278), each acts on its holder. Since such a trait has no name (no `has:`, no `remove:`), it is
  always held with its block, so the bake folds it into its block (entering `starving` flips one
  bit, its -20 with it): storage, not meaning. Where one must be held alone it already is its own
  trait (a grant's block, an effect's `add: Modifier`, decision 253). So `average` may be written
  in any block, a `shared` block, a named trait, a zone, a grant: it acts on the
  templates below its holder, starting when its holder gains its block and ending when it loses
  it, placed from no zone and firing `on_enter`, leaving its zone and firing `on_exit`, as a linked
  stat does (decisions 282 and 305); the levels below join (decision 314). On a unit it has nothing
  below, a warning where only units can ever hold it (decision 307). `has: furious, scope: faction`
  is false while the faction has no average, as `has:` is for any trait not held; a threshold on
  the average's value needs it proven held (decision 280). The bake knows every `average` line, so
  which stats are summed is fixed at load; only which templates hold one changes in play, through
  the trait's bit. Set aside: `average` in `shared` blocks only (the one word with its own rule of
  where it may be written) and every modifier line its own bit (more bits and flips, nothing new
  anyone can do).
  Built in e1-0c: an `average` line a type can gain in play, in a named trait it gains through
  `shared` or in a `shared` `while`'s grant, is a source of its templates' averages
  (`AverageSource`, `GameData.AverageEntriesOf`); the threshold pass takes such an average only
  while one of its lines is held (`AverageInfo.Holds`: the level's companion holding the trait, or
  the `while` holding there), placed from no zone and back to none (`AverageZoneChanged`, renamed `TemplateZoneChanged` in e1-0d), the level
  above skipping it meanwhile; its `by` follows its own level's line held (`AverageInfo.Dynamic`,
  decision 315). `on_enter` and `on_exit` come with e1-1's hooks.
- **Line words: `modifiers` and `average` are declared words whose lines add up** (decided
  2026-11-06, decision 318; e1-0's tenth question; carries decision 317 into the code). `[Word]`
  gains a line kind (`Lines = true`): the word is a list, each item the word's struct, a scalar
  item the short form of its first field (`happiness.value` for `{ stat: happiness.value }`), and
  every level's lines add up down the chain (decision 278's "what happens adds up") where other
  words merge field by field. A word's own checks (a modifier's `flat` or `percent`, one of them)
  stay in its C#. `modifiers` moves onto it first, a refactor with no change in behaviour that
  every existing modifier test guards; `ReadModifiers` and the dump's, completion's and bake's
  own cases go, the generated field lists serving them. Then `average` is declared on it
  (`AverageLine`: `Stat`, `By`). `GD.yaml`'s `drain` takes the shape when it's ported. Set aside:
  the line kind for `average` only (two shapes for one meaning until `modifiers` moves) and
  `average` with a reader of its own (a second `ReadModifiers`, against the one backbone). Built in
  e1-0a: `[TraitData(Lines = true)]`, `TraitShape.Lines`; `TraitValues<T>.Lines` holds each line
  with its written fields and place, made with its first kept line, so a block whose lines all
  went holds none of the trait. `DataReader.ReadLine` reads a line whole: a required field missing
  is an error at the line ("A modifier needs `stat`."), a line with any error isn't kept, and a
  required field naming what has no code yet, or (once resolved) a stat no trait declares, leaves
  the line out (`DataReader.LineLeftOut`, "This modifier", the line's noun its key in the
  singular), in a grant the whole `while`. Lines add up through `TraitShape.AddLines`, a level's
  own then each reached named trait's once, then its section block's; `Fill`, `Writes` and
  `CheckWhole` skip them, so what an entry holds through its chain has none, each prefab keeping
  its own (decision 153), and `TraitBlock.Lines<T>()` reads a level's. A grant and a zone's trait
  hold `include` and line traits (decision 154 generalised). A Loum trait with no `On` goes in any
  block; the generator refuses one for a game (LOUM1210), a line trait keyed (LOUM1222) and one
  whose first field takes no scalar (LOUM1223). `modifiers` leaves the reserved keys, a game trait
  naming itself so refused (LOUM1219) and `DataShapes.Combine` refusing a second declaration. Lines
  dump one entry per line, a line per field; the bake writes `builder.Lines<T>([...])`. One change
  a designer sees: a key a modifier doesn't have is new, as in any trait, where it was an error.
- **e1-0 is built in four steps** (decided 2026-11-06, decision 319; e1-0's eleventh question).
  e1-0a: line words (decision 318), `modifiers` moved onto them, `GD.yaml` unchanged and every
  existing modifier test guarding the refactor. e1-0b: the `shared` block read (a section's and
  an entry's), `Sharing` on `[Word]` (decision 316), `average` as a line word, declared averages
  replacing the inferred ones (decisions 310 and 312 to 315), starting and ending with their
  holder (decision 317); `GD.yaml` writes its `average` line. e1-0c: what `shared` includes or
  grants passing down (decision 272), the `shared` `while` evaluated on the type (decision 287);
  skeleton's `fear` moves to its faction's `shared` `while`, `run` giving the same result. e1-0d:
  a type's own stats on its companion (decision 288), with their decay, limits and `shared`
  modifiers (decision 275), and `Sharing.Yes` words on the companion; the test game only. Each
  reviewed, checked and committed on its own. Set aside: two steps (line words, then the rest:
  one review mixing averages, passing down and companion stats) and one step.
- **The `modifiers` word's struct is the modifier; the `Modifier` record goes** (decided
  2026-11-06, decision 320; e1-0a's first question). `[Word("modifiers", Lines = true)] public
  partial struct ModifierData { StatPath Stat; long? Flat; long? Percent; }` with its own check
  (`flat` or `percent`, one of them): every reader reads a block's modifiers as it reads any word's
  values (`traits.Lines<ModifierData>()`), the builder takes them as any line word's
  (`builder.Lines<ModifierData>([...])`), and each removal (decisions 306 and 307) acts on the
  word's lines, one source of truth. Set aside: the record kept as a view built from the lines
  (two representations, each removal kept in step on both). Built in e1-0a: `ModifierData` with
  `Flat`, `Percent` and `Part` read from its fields, `ModifierData.Trait` its shape for Loum's own
  code; the sim's sums read it (`StatMods.With(in ModifierData)`); `builder.Modifier` goes, the
  builder giving any line trait's lines with `Lines<T>`, refusing a line missing a required field.
- **A word is a trait declared in C#: `[Word]` becomes `[TraitData]`** (decided 2026-11-06,
  decision 321; the user's question on the term, after decision 317; the attributes' spelling and
  `TraitBlock` from the rename's review). Everything a `traits:` block holds is a trait: one
  declared in C# with its parameters and its system (`[TraitData("destructible")]`, `modifiers`,
  `average`, `stats`), or a named trait declared in the data (`traits: { types: { hunger: ... }
  }`), still called a named trait where the two must be told apart. The code, the designers'
  guide, `GD.yaml`'s comments and the loader's messages say so: `WordShape` becomes `TraitShape`,
  `WordKey` `TraitKey`, `IWordData` `ITraitData`, `DataShapes.Words` and `GameData.Words`
  `TraitShapes`, and so on; a struct keeps its `Data` suffix. The attributes pair with the
  interfaces the generator adds, `[TraitData]` with `ITraitData<T>` and `[Section]` becoming
  `[SectionData]` with `ISectionData<T>`, and clash with nothing (xUnit, imported globally in test
  projects, has a `[Trait]` of its own). An entry's block, `Words`, becomes `TraitBlock` (`public
  TraitBlock Traits;`), "a block of traits" as the guide says it, since `Traits` would clash with
  the bake's handles of the named traits (`Messy.Content.Traits.Berserk`, decisions 117 and 129)
  wherever both namespaces are imported. "Word" is left to the bitmaps' 64-bit words (`WordsComponent`),
  which no longer share it. Decisions before this one keep their wording: "word" in them means a
  trait declared in C#. A pure rename, its own commit before e1-0a, every existing test guarding
  it. Set aside: keeping "word" (two terms for one thing, and data words beside bitmap words),
  "trait kind" (the same rename with every name longer, a named trait being a kind too), `[Trait]`
  (an alias in every xUnit project declaring traits), the block named `Traits` with an alias where
  both are imported, and the handles renamed instead (`NamedTraits.Berserk`, an exception to the
  handles' rule for one section).
- **A field naming a stat's part is a `StatPath`; one naming its value stays a `Stat`** (decided
  2026-11-06, decision 322; e1-0a's question on `ModifierData`'s stat). `StatPath` holds a resolved
  `Stat` and its `StatPart` (`hunger.value.decay`: the decay), a field kind of its own read by the
  reader's one rule for stat paths (decisions 304, 306 and 308), so `ModifierData` writes `public
  StatPath Stat;` and the data is unchanged. A field naming a stat's value (`Stat? Watched`) keeps
  `Stat` and refuses a part at load, as today: thresholds, averages, a one-shot `add` and `drain`
  name values, and their code never sees a part, the compiler guaranteeing it. A field that comes
  to need a part changes its type, and every reader of it is made to handle the part. Set aside:
  `StatPath` everywhere with `[Parts]` allowing a part (one type fewer, but a field's meaning
  checked at load only, a reader handling values silently given a limit when the attribute is
  added). A condition on a limit (`happiness.value.max`) is the threshold pass's work, whichever
  type. Built in e1-0a: `StatPathField`, required or not (a `Stat` field stays optional only), its
  completion offering the parts; the builder makes one with `StatPath(stat, part)` and refuses a
  stat of another builder's in a `Stat` or a `StatPath` field.
- **A field written as one key among several is a choice: a modifier's `flat` or `percent` is one
  field** (decided 2026-11-06, decision 323; e1-0a's question on where a modifier's "one of them"
  lives, the user's choice). `ModifierData` holds `Choice<AmountKind, long> Amount`, its kind and
  its value, read from whichever of `flat:` and `percent:` is written: a modifier can't hold both
  or neither, so the rule is the shape, not a check, and the data is unchanged. Not for speed
  (`ModifierData` lives at load; the sim reads per-trait flat and percent sums either way). How a
  choice is declared is e1-0a's next question. e1-1's effects bring the same shape with
  alternatives of different types (`add: { stat | resource | relation }`, `kill: { unit |
  building }`), settled there. A trait's own `Check` (decision 94's pattern for traits) waits for
  its first user. Set aside: two nullable fields with a trait `Check` (an invalid state held and
  then refused), a `[OneOf]` attribute (one attribute per shape of rule) and a special case in
  Loum's reader (the one backbone broken for Loum's own trait).
- **A choice's keys are its enum's members, each with its unit attribute** (decided 2026-11-06,
  decision 324; e1-0a's question on declaring a choice). `enum AmountKind { [Decimal(...)] Flat,
  [Count(...)] Percent }` and a field `Choice<AmountKind, long> Amount`: each member is a key in
  snake_case as a field's name is (`Flat` → `flat`), its unit and bounds the attribute fields
  already take, and code reads `modifier.Amount.Kind == AmountKind.Flat`. The field's own name is
  never written. The generator refuses a member without a unit attribute and a key colliding with
  another field of the struct. Two keys written are an error at the second ("`flat` and `percent`
  are one choice: write one of them"), none the required field's error listing the keys; down a
  chain the choice is one field, a level writing `percent` replacing a level above's `flat`; the
  dump, completion and hover show the key written. Set aside: the keys and their units in the
  field's attribute (strings for keys, the units as types). Built in e1-0a: `ChoiceField` and its
  `ChoiceKey`s, a field read from any of its `Names`; a field missing says what to write,
  `` `flat` or `percent` `` (`FieldShape.Wanted`); the generator maps `Choice<an enum, long>`, refusing a
  member without a number's unit attribute (LOUM1224) and a key another field takes (LOUM1213).
  The builder refuses a choice's value past its bounds converted to sim units (decision 151, as
  `builder.Modifier` did for modifiers).
- **A line trait shows one line per line, written as in the data** (decided 2026-11-06, decision
  325; e1-0a's question on the trait tree). `traits`, `run --unit` and the inspector show each line
  as an inline map in design units, `modifiers: { stat: happiness.value, flat: 5 }`, the short form
  when only its first field is written (`average: happiness.value`), with its source; lines add up,
  so none is marked `replaced`. Generic, no text per trait; the bake's internal dump, which nobody
  reads, stays a line per field. Set aside: a line per field as other traits show (indexes the
  data doesn't have, two lines a modifier) and a text each line trait writes (`modifier:
  happiness.value flat 5`, today's look, code per trait). Built in e1-0a: `TraitShape.LineTexts`,
  used by the trait tree, `run --unit`'s holding grants and decision 307's warnings (`` `modifiers:
  { stat: hunger.value, flat: 1 }`: `hunger.value` is on no unit... ``).
- **A game's line trait reaches the sim through trait bits, as modifiers do; never by a `Bake`**
  (decided 2026-11-06, decision 326; e1-0a's review, the user's choice, built with `drain`'s port).
  A `Bake` runs once when the sim is built, onto each entry's prefab, so a line trait baked would
  break decision 318 three ways: a level's lines overwrite each other in one component, a lower
  prefab's shadows its chain's through `IsA`, and lines in a zone or a grant, gained in play, have
  no prefab to bake onto. With `drain` (a goblin faction's 2 health a minute, the unit type's 1
  health and 12 joy a minute, `starving`'s 12 health a minute): a `Bake` per line drains 0 health and
  12 joy, starving or not; a `Bake` of each level's lines as one list, its chain folded in, drains 3
  and 12, starving too, and must refuse line traits in zones and grants. The one mechanism instead,
  modifiers': the bake indexes each trait's lines by its bit (entries, named traits, zones, grants),
  and the sim applies, in play, the lines of the traits each unit holds, so the goblin drains 3
  health a minute, 15 while starving, and 12 joy. How a trait's lines combine (drains adding up
  per stat), and so whether Loum keeps per-unit sums or a system reads the lines held, is that
  trait's, so the mechanism is built with its first user, `drain`; meanwhile a line trait with a
  `Bake` is refused (LOUM1226, and `TraitShape`'s constructor), and a game's line trait is read,
  checked and listed as not in the sim. Set aside: a `Bake` per line (the three silent failures),
  a list baked per level with the chain folded in (zones and grants lost, two kinds of line
  trait) and building the mechanism now (its read API guessed before a combining rule is known).
- **An entry's `shared` is a field its section declares, `public TraitBlock Shared;`** (decided
  2026-11-06, decision 327; e1-0b's first question). Beside `Traits`, as an entry's two blocks are
  written and read the same way: `faction.Shared.Lines<AverageData>()`. The game says which
  sections give their types a shared side (Messy: families and factions); a section's own
  `shared:` block beside `types:` (decision 285) is allowed only where the field is, and a
  `shared:` key elsewhere is an error naming the missing field. The generator's LOUM1209 checks
  it: a field named `Shared` of type `TraitBlock`, only in a section of entries, beside `Traits`.
  Set aside: a key Loum reserves on every entry holding traits (read through `data.SharedOf(id)`,
  a second way to reach an entry's blocks, and a block with no field, unlike `traits`). Built in
  e1-0b: Messy's `FamilyEntry` and `FactionEntry` declare `public TraitBlock? Shared;`, optional as
  a block nobody writes is. `DataReader.ReadShared` reads an entry's and a section's
  (`GameData.SharedOf`, `SharedBlockOf`); `shared:` beside `types:` or in an entry where the
  entries declare no `Shared` is an error naming the field. The bake writes
  `builder.SharedBlock<T>(...)` and each entry's `Shared`, the builder refusing a section without
  the field and a shared block holding what the reader wouldn't read there (an `include`, a
  `while`, a trait other than an average, `GameDataBuilder.HoldsShareable`); the dump marks the
  section's `factions[shared]`; completion offers `shared` and, inside it, what a `shared` block
  reads. The generator accepts an optional `TraitBlock? Traits` beside `Shared`.
- **e1-0b's averages are fixed at load; those gained in play come with e1-0c** (decided 2026-11-06,
  decision 328; e1-0b's second question; amends decision 319's e1-0b). In e1-0b an average comes
  from a `shared` block, an entry's or its section's, known at load: declared, averaged level by
  level (decisions 313 to 315), readable at every level below. What a type gains in play (a
  named trait carrying `average` included in `shared`, a `shared` `while`'s grant) is e1-0c's,
  with the holding bit per template, placed from no zone with `on_enter` and left with `on_exit`
  (decision 317); an effect adding one is e1-1's. Until then an `average` in a named trait is
  held by units only, which have nothing below, and left out with decision 307's warning. Set
  aside: the in-play part in e1-0b too (a start and end path nothing in the data reaches yet). Built
  in e1-0b: `GameData.CheckAverageLines` leaves out an `average` in every block only units hold (an
  entry's or a section's `traits:`, a named trait's, a `while`'s grant to the unit itself), with a
  warning: `` `average: calm.value`: only units hold this block, and a unit has nothing below it to
  average (decision 328): write it in a type's `shared`. `` Completion offers `average` only in a
  `shared` block (`TraitShape.SharedOnly`), its hover saying so.
  Built in e1-0c: the averages gained in play (decision 317's note); a named trait a type holds
  through `shared`, from load or in play (`GameData.TypeHeld`), isn't held by units only: its
  `average` lines act for that type, with no warning, and decisions 310 and 330 check them as a
  `shared` block's.
- **A read of a template's zone no level averages doesn't bind** (decided 2026-11-06, decision 329;
  e1-0b's third question; extends decision 307 to averages, now declared, decision 310). `has:
  furious, scope: faction` where no level gives the holders' faction an average of `furious`'s
  stat (`happiness.value`) can never be true: its `while` is left out with a warning saying no
  level averages it, as a threshold on a stat no unit holds is. In e1-0b averages are fixed at
  load, so it's proven there; from e1-0c the check counts what a template can gain in play, as
  linked stats' gains are counted. Set aside: kept and false while there's no average (a read that
  silently stops working when an `average` line goes). Built in e1-0b: `GameData.UnaveragedZone`,
  judged with the other unbound reads in `CheckHolders`: a `has:` or a zone range at `type`,
  `faction` or `family` where no holder's template there averages the zone's stat, or at a named
  template (`factions.goblin`) that doesn't, leaves its `while` out with a warning (`` `serene` is a zone of
  `calm.value`, which no level averages for the `faction` of any unit below `brute (families)`
  (decision 329) ``). `TestSims.Load` refuses any warning, so a test can't pass on a `while`
  silently left out.
- **An average of a stat with no zones waits for its reader** (decided 2026-11-06, decision 330;
  e1-0b's fifth question). What reads an average is its zones (`has: furious, scope: faction`, a
  `shared` `on_enter_furious`); a stat with none (`combatant.attack`) would be read only by a
  threshold at a template's scope, still new (decision 242), and the threshold pass takes
  averages walking the zoned stats only. So `average: [ combatant.attack ]` is listed as not
  implemented yet, the developer's to-do, until template thresholds come, as decision 296 built
  stats with their users. Set aside: its value computed now (a second summing pass, about 0.2 ms
  a tick per stat at 1M units, read only by debugging tools). Built in e1-0b:
  `GameData.CheckAverageLines` lists such a line as new (`average of a stat with no zones (decision
  330)`) and leaves it out, and `SimContent.DeclareAverages` takes the zoned stats only. Kept in
  e1-0d: template thresholds came (decision 336) reading an average with zones; one with none
  stays new.
- **A trait held through `shared` is one instance, the type's: its words run once on the type, its
  units pointing to it** (decided 2026-11-06, decision 331; e1-0c's first question, the user's
  principle: what `shared` holds, effects, traits and conditions, applies on the type, so it
  resolves fast, every unit pointing to one shared instance; carries decision 271's instanced and
  shared to every word, and amends decisions 275's and 288's "acting on each holder"). A named
  trait a type holds through its `shared` block, included there or granted by a `shared` `while`,
  is evaluated once, on the type, never by its units. Its `while`s read the type's own side
  (`riot: { while: [ { when: { has: starving }, grants: { include: [looting] } } ] }` reads the
  faction's hunger average's zone; with no `average` of hunger it can never hold, and is left out
  with a warning, decision 329) and grant into the type's traits, which pass down (decision 272).
  Its hooks fire once on the type (decision 271, e1-1). Its modifiers move each unit's own stats
  (decision 312) through one sum for the type, read by the units once per chunk (decision 238).
  `has: riot` holds on the type and on every unit below it. The same trait in `traits` stays each
  unit's own copy, its `while` reading each unit's state; a trait reached both ways runs both
  its `while`s, the instanced copies' and the type's, and counts its modifiers once on a unit, a
  trait being held or not (decision 219). So a companion evaluates the `while`s of the traits it holds (a
  few dozen evaluations), and a unit doesn't count a `while` present when its trait comes only from
  its type's shared side. Set aside: its words run on each unit (one meaning wherever the trait is
  included, but every unit evaluating what the type could evaluate once, against what `shared` is
  for) and on both (each grant made twice, a unit able to get one from each). Confirmed on a
  side-by-side example (`riot` in `traits` and in `shared`): where a word doesn't depend on each
  unit's own state (a modifier on a unit's stat, a condition reading the type), `shared` is an
  optimization, the units getting what their own copies would give; where it does (a `while`
  reading a zone, a trait's own stat, a hook), `shared` is the group's version, the type's hunger
  average, the type's own `morale`, one hook for the type, as decisions 271 and 288 have it.
  Built in e1-0c: `TypeShared` (`Static`, `Gainable`, `Rules`, taken by `GameData.TakeTypeShared`)
  says what each type holds through `shared` and which `while`s run on it, its blocks' and its
  traits'; the loader judges a named trait's `while`s on the types holding it too (`Holder.Type`,
  `TypeHolders`), a threshold there new, said once (evaluated from e1-0d, decision 336). In the
  sim a unit's `while` asks for what carries it with `StepCode.Carrier`, the unit's own and its
  prefab's bits only, so a shared trait's
  `while`s never run on a unit; its companion runs them (decision 287's note). A trait reached both
  ways counts its modifiers once, as a held bit, and runs its `while`s both ways. The `traits`
  command shows each level's `shared` blocks (`shared`, `orc (factions) shared`, `all factions
  shared`); `run --unit` and `--template` show what a type's holding `while`s grant, `held by orc
  (factions)`.
- **A modifier in `shared` acts where its stat lives** (decided 2026-11-06, decision 332; e1-0c's
  second question, after decision 331's example; amends decision 275's "in `shared` the type's
  own" and drops decision 312's warning on a `shared` modifier naming an averaged stat). A
  `modifiers` line in a `shared` block, or in a `shared` `while`'s grant, is an anonymous trait
  held through `shared` (decision 317), so it acts as a named trait carrying it does (decision
  331): on a unit's stat, every unit below, through one sum for the type the units read once per
  chunk (`shared: { modifiers: [ { stat: happiness.value, flat: 5 } ] }`: every goblin +5, their
  average rising with them, decision 312's monument in one line); on the type's own stat
  (decision 288, e1-0d), the type, which no unit holds it for. When the type and its units both
  hold the stat (`morale` included in `traits` and in `shared`), the type's own, `shared` being the
  type's block. A stat neither the type nor any unit below can hold doesn't bind (decision 281).
  Set aside: the type's own stats only (decision 275 as written: `modifiers: [m]` and `include:
  [a trait carrying m]` meaning different things in `shared`) and the units' stats only (a type's
  own stat out of reach of `shared` modifiers, against decision 288).
  Built in e1-0c: `modifiers` in `shared` are read (`ModifierData` is `Sharing.Yes`,
  `TraitShape.ReadInShared`). A block's own lines and a holding `while`'s grant lines go into the
  companion's `PassedMods` with each trait it passes down, one `StatMods` per stat
  (`StatMods.WriteTo`, `Read`), none its prefab counts already; the stats pass adds them once per
  chunk, up the unit's `Type` relationship (`StatsSystem`), the value as read following; a unit's
  own sums skip a trait its type passes down. What passes down from load is summed before the first
  tick (`TypeWhiles.PassFromLoad`), so a unit's first zone already counts it, as a prefab's lines
  are. A type's own stat waits for e1-0d: today a line on a
  stat no unit below holds is left out with decision 307's warning.
  Built in e1-0d: per stat, the first level of a chain owning it, from load or by a trait it holds
  now, takes the `shared` lines on it of its own level and of each level above it up to the next
  owner, with the modifiers of the traits held there and the grant lines of the `while`s holding
  there. `TypeWhiles.Pass` puts into `PassedMods` only what's held below that level
  (`TypeWhiles.Data.Ownable`, `Owned`), so `shared` lines on a stat a type owns never reach its
  units, and `TypeStats` adds to the type's own stat what its level and those above it hold, up to
  the next owner. `Companions.Passed` holds, after its bits and what flipped, for each stat a type
  may own (`SimContent.OwnableKeys`), the passed traits whose modifiers on it still reach the
  units; a unit's own sums skip those only (`WhileService`, by stat), so a trait a unit gains
  itself counts once on it either way: its own copy while its type's stops above it, the type's
  when it passes down. A change of that set flips those traits' bits, so a unit holding one has
  its rows marked, as for any passed bit. A line on a stat neither the type nor a unit below holds
  is still left out with decision 307's warning. `PassedMods`' last word now says its sums changed
  this tick, no longer `Passed`'s: the flag sits with the sums the stats pass reads, which reads no
  `Passed` (its query holds at most 16 terms). Tested by `TypeStatsTests` (a trait held both ways
  as the type's owning changes in play, two levels owning a stat).
- **Everything a type holds through `shared` lives on its companion, written or gained** (decided
  2026-11-06, decision 333; e1-0c's third question). A static `shared: { include: [riot] }` is
  held by the type's companion as a `shared` `while`'s grant is, never built into the prefabs below
  as a `traits` include is. Units read what their types hold through `shared` once per chunk, up
  their type's relationship (decision 238): its traits with their chain's, and one modifier sum
  per stat. So what passes down has one path, static or gained; a unit's own bits and its
  prefab's stay its instanced traits only, so no shared trait's `while` ever runs on a unit
  (decision 331); and a type losing one in play (decision 250's `remove`, e1-1) takes the path a
  grant ending takes: its bit cleared on the companion, its sum recomputed, the units below
  marked. Set aside: static ones built into the prefabs (no read in play, but two paths, a mask
  keeping shared traits' `while`s off the units, and no way to remove one in play short of
  rewriting prefabs, against decision 228, or a "removed" mask subtracted per chunk).
  Built in e1-0c: `Companions.Live` starts with the type's `shared` includes (`TypeShared.Static`),
  `Companions.Holds` empty; `TypeWhiles.Pass` composes each companion's `Passed` (what passes down,
  then what flipped since its units read it, then whether its sums changed this tick) and
  `PassedMods`. A unit's chunk reads `Passed` up its `Type` relationship: a flipped bit is visited
  for the `while`s reading it, and marks every row only for a trait a unit can hold itself, whose
  own sums skip what passes down; a change of the sums alone is the stats pass's, which computes
  whole the chunks below a type whose sums changed this tick (`StatMarks.Whole`), no unit visited
  or marked one by one. A unit's seen bits stay its own and its prefab's (decision 224), what
  passes down flipping through `Passed`: a trait it gains as its own while its type passes it down
  already runs that trait's `while`s on it (decision 331's carrier). A named trait declaring stats in `shared`
  is new until e1-0d, a game's trait in one by its sharing (`Never` a warning, else new), the
  include left out (`GameData.CheckSharedTraits`); a `while` a type runs granting one is new and
  kept for the units holding its trait, the type never gaining it (`ReachesStats`, the type's
  granted bits built without it), said by the loader and passed over by the builder, which has
  nothing to add (a kept note never fails a bake). Changed in e1-0d: such a trait is read and
  gives the type its own stat (decisions 288 and 334), a type's `while` granting it as any trait
  (`ReachesStats` went); a game's `Sharing.Yes` word is read and baked on the companion (decision
  289); only a `while` granting to another receiver stays new. `Passed` ends with what reaches the
  units of each stat a type may own, and the sums' flag is `PassedMods`' (decision 332's note). A section's `shared` lines and a holding
  `while`'s grant lines count once in a chain, as the traits are a union (`TypeWhiles.Pass`, two
  levels of one section in it). A type's flip passing down to 1,000 units allocates nothing
  (`AllocationTests`, 1 and 4 threads); at 1M units it costs about 12.5 ms of a tick on one thread
  and 3.5 ms on four (`SharedBenchmarks`, the whole tick 16 and 5 ms against a quiet one's 3.6 and
  1.6), as a scoped `while`'s flip does (12.7 and 3.3, `ScopedWhileBenchmarks`): every unit's
  stats below are computed again, nothing else, as rarely as a type's state changes. Profiled
  first (perf, 22.5 and 10.4 ms): a third of it visited every unit for no `while`, a fifth
  computed again own sums nothing had changed.
- **A type's own stat lives on its companion, computed by a pass of its own with the units' math**
  (decided 2026-11-06, decision 334; e1-0d's first question). A type's own stat (decision 288: a
  trait declaring stats held through `shared`, or `shared: { stats: ... }`) is the same columns a
  unit's stat is (its value, its decay's remainder, its effective rate, limits and value
  modifiers), on the type's companion, so the views, the inspector and a save read a stat as a
  stat. A small pass on the sim's thread, before the types' `while`s are evaluated, computes them:
  decay, limits and modifiers, then its zone with its margin, calling the functions the unit
  passes use (`StatsSystem.Compute`, the decay step, `ThresholdsSystem.Zone`): one math, two loops,
  a million units over the workers and a few dozen types on one thread, as `TemplateAverage`
  (decision 197) and `TypeWhiles` (e1-0c) are. Set aside: the unit passes running on companions
  too (each an instance of a prefab of its own: one loop, but every unit hot path telling a
  companion from a unit, its zone into its view rather than its trait bits, its modifiers from what
  it holds, the units' `while` evaluation and the per-type grouping of averages skipping it).
  Built in e1-0d: `TypeStats`, one pass in two steps. `Step` runs in the second
  `ThresholdsSystem`, before its gauges and averages: for each own stat held, its effective
  columns from its limits and modifiers (`StatsSystem.Compute`), one tick of decay
  (`DecaySystem.Decay`), then its zone with its margin (`ThresholdsSystem.Zone`) into the
  companion's `GaugeZone`, published as a `TemplateZoneChanged` (an own stat's zone or an
  average's). `Settle` runs last, after the `while`s and the units' second stats pass
  (`TypeStats.Settling`): the columns again from what holds now, no decay and no zone, so a type's
  own stat takes its new zone's traits and this tick's grants on the tick they change, as a unit's
  second stats pass gives them; a stat gained in play starts there from its start, one lost leaves
  its zone. Its modifiers: the `shared` lines of its chain up to the next owner (decision 332's
  note), a section's once, the traits held there and its own zones' traits, which act on the type
  and never pass down. Each own stat is a `TypeStats.Own`, holding its limits: `Limits` is a
  prefab's shared component and a companion isn't a prefab, so `StatColumns.SetOwn` writes the
  other columns only, at the build (`SimContent.BakeTypes`, after the prefabs). Whether a stat
  gained in play has started is the companion's own state, saved with it: its `StatEvery`, 0
  before its first computation (decision 150) and set back to 0 when the stat is lost, so it
  starts from its start again when gained, after a load too. A companion holding one is tagged
  `TypeOwnStats`, which the units' decay query excludes (a last, unread term, so the read terms
  keep their places); the units' stats query never matches a companion, which holds no `Limits`.
  A query over every holder of a stat's columns or a gauge's zone meets companions too, so one
  meant for units reads `SimId` as well, which only units have: `run`'s stat and zone columns
  count units alone. The stats a game word sets on a companion are listed in the order set
  (`TraitBake.TargetType`), its blocks baked section, held traits, then entry, so a key written
  twice is the nearest block's, whole. A type's own stat as its `shared` tunes leave it is checked
  at load as a unit's is (decision 284, `GameData.CheckStats`): its bounds crossing, or its start
  outside them, is an error at the tune; its limits are a unit's (`StatData.LimitsOf`, one place).
  A tune a trait it holds from load carries counts too, under its blocks' (`OwnStatTuners`), by
  decision 298's rule, two such tuning one field being an error at the include.
  Tested by `TypeStatsTests` (start, decay and limits,
  the lines, zones and their traits, a `shared` `while` on its zone, gained and lost in play, a
  game word's stat, 1 and 4 threads); a type's own stat changing zone, its `while`'s grant leaving
  1,000 units, allocates nothing (`AllocationTests`, 1 and 4 threads).
- **A type's own stat replaces its average of that stat** (decided 2026-11-06, decision 335; e1-0d's
  second question). A type holding a stat as its own (decision 288) has no average of it: an
  `average` line reaching it is taken at no level where the type holds the stat itself, its own
  value being what the type is. `has: furious, scope: faction` reads its own stat's zone, and the
  level above counts its own value as its part, as it counts a child's average (decision 313).
  Said nowhere as a warning, being meant; `traits` shows which one a level has. Set aside: refused
  (a faction whose mood is its own, inside a family averaging its factions, left out with a
  warning) and both kept, read apart (a word to name "the average", for a case nobody has asked for).
  Built in e1-0d: `GameData.TakeAverages` takes no average of a stat a type may hold as its own
  (gained in play too), so its companion has none of it. The level above, by templates, counts a
  child owning the stat by its own value as read (`AverageTypes.OwnChildren`, `TypeStats.TryValue`)
  as it counts a child's average, a child with no part yet skipped; by units it counts the units, as
  before. `TemplateViews` adds each companion's own zones to its view, so `has: low, scope:
  faction` reads them, never flowing down to a unit's own `has: low` (decision 247). The loader
  counts a type owning a stat where a `shared` modifier or a zone read needs one (`Reaches`,
  `UnaveragedZone`), and where an average needs a part: counting templates, a type below owning
  the stat is one, so decision 310's warning ("nothing to average") stays for a line counting
  units only (`CheckAverageStats`). The `traits` command lists an entry's own stats at its own level (`own stat:
  morale.value`, its source the trait declaring it, `, while held` for one gained in play), and
  marks `, replaced` the lines that don't act where they're shown: an average its own stat replaces,
  a `shared` modifier on a stat a level between owns, and a level above's `shared` fields (its own
  stats' tunes and words, what it includes declaring among them), which are that type's
  (`GameData.TraitTree`, its `Unused`).
- **A threshold at a template's scope reads the template's value, its own or its average** (decided
  2026-11-06, decision 336; e1-0d's third question; gives decision 242's template thresholds their
  first user). `{ stat: morale.value, below: 20, scope: faction }` from a unit, or unscoped in a
  `shared` `while`, reads the one value the template has of the stat (decision 335): its own stat's
  (decision 288), or its average's, which a stat with zones has computed every tick already. An
  average of a stat with no zones stays new (decision 330): computing it would be a pass of its own
  with no user. So a designer learns one rule, a scope reading the template's value. Set aside:
  its own stats only (an average with zones, computed already, left unreadable) and every average
  (a second summing pass, about 0.2 ms a tick per stat at 1M units, for no user yet).
  Built in e1-0d: each threshold says whether units evaluate it (unscoped in a block units hold)
  or templates do (scoped, or in a `while` a type runs), or both (unscoped in a trait both hold:
  `SimContent.ThresholdKeys`, `ThresholdInfo.Units` and `Templates`), so a scoped one is compiled
  as a leaf of its view, no longer left out. After the averages settle, `TypeStats.Thresholds`
  sets each companion's `Companions.Thresholds`, by the thresholds' hidden bits, each keeping its
  margin as a unit's does (decision 217), from `TypeStats.TryValue`: its own stat as read while
  held, else its average when it has a part (a zone), else none, the bit off. `TemplateViews` adds
  them to each view, so a unit reads its template's as a scoped `has:` does (decision 238), and a
  `shared` `while` its type's own. The loader leaves out, with a warning, a threshold where no
  holder's template has a value of the stat (`GameData.CanRead`, `ValueOf`: "no level gives the
  `factions.orc` of any unit below `brute (families)` a value of `grit.value`, its own or an
  average of a stat with zones (decisions 330 and 336)").
- **e1-1 is built in two steps, the permanent modifier with e1-2's stacks** (decided 2026-11-07,
  decision 337; e1-1's third question; amends decision 309's split). e1-1a: the hooks read in
  `traits` and `shared` (decisions 270 and 271), the effects pass between the thresholds and the
  `while`s (decision 252), on units' and types' zone events at once, and the one-shot `add: {
  stat, amount }` with `scope` and `chance`; `GD.yaml`'s `on_faction_enter_<zone>` hooks move into
  their `shared` blocks as `on_enter_<zone>`, and the famine scar's one-shot change is written.
  e1-1b: `add` and `remove` of named traits (decisions 249 and 250), on units and on types, what a
  type gains passing down (decision 272), saved; the riot (decision 251). e1-2: what counts per
  effect line, the permanent modifier `add: Modifier` (a data trait per line, decision 253) and the
  stacks (decisions 264 and 265), with the scar's permanent part. Until e1-2 a named trait added
  again is held once. Each reviewed, checked and committed on its own. Set aside: three steps (the
  permanent modifier held once in e1-1c, then reopened in e1-2 for its count: one structure built
  twice) and one step (the largest review yet).
  Built in e1-1a: the hooks are read, bound and checked; the effects pass runs the one-shot on
  units and types, its draws stateless (decisions 338 to 342). Loum declares the permanent
  modifier's form already, `AddModifier`, so `add: { stat, flat }` is read and checked, reported new
  until e1-2 (`EffectShape.Runs`, `EffectShape.Later`); the builder refuses a form not run yet, as
  the loader leaves it out. `add: { traits }` and `remove` have no form yet: the first is an error
  listing `add`'s forms, the second a verb reported new. `GD.yaml`: the four
  `on_faction_enter_<zone>` hooks are in their factions' `shared` as `on_enter_<zone>`, their
  `kill` and `leave` reported new, and `units.goblin` writes the scar's one-shot, `on_enter_starving:
  [ add: { stat: happiness.value, amount: -10 } ]`; the header's events, `scope` and `chance` lines
  follow decisions 338 to 340. Tested by `HooksTests` and `EffectShapeTests`; a tick where 1,000
  units fire hooks, with a range, a chance and a faction-wide one-shot, allocates nothing once the
  event buffers have grown (`AllocationTests`, 1 and 4 threads).
  Built in e1-1b: the named traits' `add` and `remove` on units and types, the riot (decisions 346
  to 348).
- **A one-shot `add` aimed at a type changes its stat where it lives** (decided 2026-11-07, decision
  338; e1-1a's first question; settles decision 271's "an effect writes it" against `GD.yaml`'s
  header, keeping decision 312). `add: { stat, amount }` in a `shared` hook (its subject the type),
  or with a type's `scope` (`scope: faction`), follows decision 332's rule for modifiers: the
  type's own stat when it owns it (decision 288), `shared: { on_enter_furious: [ add: { stat:
  morale.value, amount: 10 } ] }` raising the faction's morale once; else every unit below holding
  the stat, once each, a level between owning it taking it instead of the units below that level.
  An average is never written (decision 312): its units move and it follows. Its users are in
  `GD.yaml` already: a `faction_wish`'s outcomes, its issuer a faction (`on_success: [ add: { stat:
  happiness.value, amount: 15 } ]`, every goblin of it once), and `scope: camp` lines, which follow
  the same rule once the camp exists. A stat neither the type nor a unit below can hold doesn't
  bind (decision 281). The units below are reached on the event's tick, one pass over the type's
  chunks: about a passing flip's cost (12.5 ms at 1M units on one thread), on that tick only.
  `GD.yaml`'s header line "On a template or the camp, a stat change or a modifier applies to each
  of its units" becomes: a stat change or a modifier acts where its stat lives, the template's own
  stat or each of its units. A lasting change to every unit stays a trait the type holds
  (decisions 272 and 332). Set aside: the type's own stat only (an average refused: the request
  outcomes would have no form but a trait added and removed, a state for what is a reaction) and
  each unit always (the header as written: a type's own stat out of an effect's reach).
  Built in e1-1a: `EffectsSystem.AddAt`. At a type, its own stat when it owns it now
  (`TypeStats.Owns`: from load, or gained in play and started), kept within its limits. Otherwise
  every unit below holding the stat, through one query per stat a one-shot names (`HookTable.TypeStats`,
  units only: `SimId`). Each unit type below whose chain has a level between owning the stat gives
  it to the owner nearest the type on the way down (decision 332's rule: a line acts on the next
  owner down, `EffectsSystem.Owner`), once however many unit types are below it. A unit's one-shot
  keeps its value within its effective limits (`StatMin`, `StatMax`); a linked stat asleep on a
  unit (decision 305) takes nothing. `EffectApplied` is published only when the effect reached a
  holder of its stat. At load, a one-shot whose stat
  nothing it applies to can reach is a warning, left out (`GameData.CanWrite`; its holders from
  `HooksHolders`: a `shared` block's types, else the units holding the block and, for a named
  trait, the types holding it through `shared`). A block nothing holds yet isn't judged: a trait
  nothing includes is unused, not wrong; a form not run yet is left out of every block, held or
  not. A stat that doesn't resolve leaves its effect out (decision 306's rule, `Effect.Unbind`).
- **Every zone event fires its hooks, placements and losses included** (decided 2026-11-07, decision
  339; e1-1a's second question). `on_enter_<zone>` fires whenever a subject is now in the zone and
  wasn't: a change between zones, and a placement from no zone (a unit's first tick, decision 161;
  a stat gained in play, decision 305; a type's average getting its first part, decision 239; a
  type's own stat gained, decision 334). `on_exit_<zone>` fires whenever it no longer is: a change,
  and a loss to no zone (a stat lost with its trait, a type's last part gone). The hooks follow
  the zone events the sim already publishes, one to one, so `on_enter` and `on_exit` always pair
  and an `on_exit` can undo its `on_enter`: a faction whose average starts furious riots from its
  first tick, and its riot ends with `on_exit_furious` when its last goblin goes. Each unit placed
  at spawn runs its `on_enter_<zone>`, one mask test per event, only a unit holding a trait with
  that hook doing anything. Set aside: crossings between zones only (a goblin spawned starving
  never scarred until it starves again, a riot outliving its faction) and placements firing,
  losses not (half of each rule, the riot outliving its faction).
  Built in e1-1a: a `ZoneChanged` fires its subject's `on_exit_<from>`, then its `on_enter_<to>`,
  each side skipped at no zone; a `TemplateZoneChanged` does the same on the type. A unit's bits
  are read as the `while` service makes them later in the tick (`WhileService.Whole`, decision
  175's rule: each zone it's in with what the zone includes, then its holding `while`s' grants),
  each side of a change in its own zone: an exit in the zone left, an enter in the zone entered,
  whatever else that gauge did this tick (a unit placed, then moved by the decay, hears both);
  its other gauges, and a declared event, as they are now. So a zone's own block's hooks fire too
  (`zones: { starving: { on_exit_starving: [...] } }`), and a trait only the zone left includes
  fires on that exit, never on the next zone's enter. A linked stat (decision 305) is awake when
  its trait is stored, never from that view. A `while`'s grants are as its last evaluation left
  them: a grant reacts after the event (decision 345). A type fires its `shared` hooks only
  (decision 343).
  A type's own
  stat lost in the `while`s leaves its zone at the next `TypeStats.Step` rather than in its settle
  step, so all of a tick's zone events come before the effects pass; its `on_exit` fires on the
  same tick as before, the tick after the loss. The famine scar shows it in
  `run --events`: a goblin spawned starving is scarred on its first tick.
- **An effect's random draws are computed from the seed, its line, its subject and the tick**
  (decided 2026-11-07, decision 340; e1-1a's third question; carries decision 62 to effects). An
  effect's `chance` and a ranged `amount` (`{ min: 3, max: 6 }`) take no stream: each firing reads
  one ChaCha8 block, the generator `SimRandom` already uses (decision 63), keyed from the sim's
  seed, its stream from the effect line's key and the subject's (a unit's `SimId`, a type's entry),
  its position from the tick; its words are the firing's draws, `chance` first, then each ranged
  field in order. So a draw never depends on another: a line added or edited changes no other
  line's draws, a unit spawned or events met in another order change no other subject's, and
  effects could later run on workers unchanged. A save holds nothing for it. About 50 ns a firing
  with a draw, none without. Set aside: one stream for the effects pass (decision 62 as is: any line
  added shifting every later draw of the game, and the event order with it) and a stream per
  effect line (stable across lines but not across subjects, one position per line to save).
  Built in e1-1a: `SimRandom.Block(seed, stream, block, words)`, ChaCha8 as a pure function, the
  same words a `SimRandom` of the pair reads at that block (tested against RandN's stream). An
  effect line's key is `SimRandom.StreamOf` of its block's path, its event and its canonical dump
  (decision 119, in sim units: what the line is, never how it's spaced or which units it's
  written in), a twin by its count (`units.goblin.on_enter_starving/` then the line's dump, `#0`),
  so a line added or edited, anywhere, changes no other line's draws; an edited line draws anew. A
  firing draws on decision 418's layout (s4a; first built as the key xor the subject's times a constant, over four
  blocks from tick × 4): the line's key is the stream, the subject (a unit's `SimId`, a type's entry name) the unit,
  1 or 2 the purpose for a unit's firing or a type's, each in a ChaCha8 lane of its own, the counter `tick << 24 |
  block`, as many blocks as its draws need, each draw unbiased (Lemire's method with its rejection,
  `SimRandom.Scaled`: `chance` from [0, 100), a range inclusive).
- **An effect is declared as a word is, one struct per form** (decided 2026-11-07, decision 341;
  e1-1a's fourth question; carries decision 320 to effects). `[EffectData("add")] public partial
  struct AddAmount { StatPath Stat; Amount Amount; }` is `add: { stat, amount }`; e1-1b's
  `add: { traits }` and e1-2's `add: { stat, flat }` are structs of their own under the same verb,
  and a game's verbs (`drop`, `kill`, `leave`, `unlock`, `offer`) are its structs. Their field
  lists are generated as a word's (decisions 88 to 103), each field typed and required unless
  nullable. The loader picks a verb's form by the fields written, the one whose required fields
  are all there; none or two is an error at the effect listing the verb's forms. `scope` and
  `chance` are Loum's, read on every effect. Loum runs its own forms in the effects pass; a game's
  form runs through a static method of its struct, as a word bakes through `Bake`, and one with
  none is read, checked and reported new (decision 108's rule). Set aside: one struct per verb with
  every form's fields nullable (which go together said only by its `Check`, every reader switching
  on what's set, each new form reopening the verb).
  Built in e1-1a: `[EffectData(verb)]` and `IEffectData<T>`, the generator writing an
  `EffectShape<T>` as it writes a trait's shape (`DataShapes.Effects`); an effect's fields read as a
  line's are (decision 318), a required stat naming nothing leaving it out. The generator refuses a
  field named `scope` or `chance` (LOUM1228). `amount` is a field kind of its own,
  `Loum.Values.Amount` (`Field.Amount`, with a unit attribute): a number, or `{ min, max }` drawn
  each time. Loum's forms are `AddAmount` (`Stat Stat; [Decimal] Amount Amount`, the stat's value)
  and `AddModifier` (`StatPath Stat; Choice<AmountKind, long> Amount`). The reader takes an effect as
  a map of one key, its verb (`DataReader.ReadEffect`), takes out `scope` and `chance` (a whole
  percent), and picks the form whose fields the rest are (`EffectShape.Matches`). Two forms of one
  verb that some keys would both match (each one's required fields all among the other's) are
  refused when the game's parts are combined (`DataShapes.Combine`). The builder refuses a form not
  run yet, as the loader leaves it out. A verb no form has is
  reported new with the closest verb. In the dump an effect is written under its hook
  (`units.grunt.traits.on_enter_raging[0].add.stat`), baked as `builder.Effect(...)`, and the
  `traits` tree shows it under its hook as written (`add: { stat: grit.value, amount: 10, chance:
  50 }`). No game form runs yet: its static method comes with its first one.
- **An event is a struct the sim publishes, declared with its name** (decided 2026-11-07, decision
  342; e1-1a's fifth question). `[HookEvent("die")] public readonly record struct UnitDied(Entity
  Unit) : IHookEvent { public Entity Subject => Unit; }` declares `on_die`; its system raises it as
  any event is (`events.Publish(new UnitDied(unit))`, decision 149's events), and the effects pass
  fires the hooks on its subject. Loum's zone events are its own: `ZoneChanged` and
  `TemplateZoneChanged` give `enter_<zone>` and `exit_<zone>` for each zone of the data. What an
  event carries is typed, for its effects to read with their systems (the eater of `eaten`, a
  request's issuer). A hook naming no declared event is reported new with the closest one (an
  unknown trait's rule), so a game declares its events with the systems raising them; the language
  server completes every declared event. Set aside: names listed by the game and fired by string
  (strings in code, nothing typed carried) and nothing declared (a typo of a game's event unseen,
  no completion).
  Built in e1-1a: `[HookEvent(name)]` on a struct implementing `IHookEvent`, listed by the
  generator (`DataShapes.Events`, `HookEventShape<T>`); one not implementing it (LOUM1229), named
  `enter_` or `exit_` (LOUM1230) or holding a managed field (LOUM1231) is refused. The sim makes each declared event's stream, and the
  effects pass its reader, through `IHookEventVisitor`, with no reflection. A system raises one
  with `SystemSetup.Publisher<T>()` (`EventPublisher<T>.Publish`), and its hooks fire on its subject
  the same tick, a type's companion or a unit; a subject gone by then, or holding no traits (a
  building), fires none. The reader binds `on_<name>` to a declared event at
  once, and a zone's `enter_`/`exit_` once every zone is known (`GameData.BindEvents`, before
  the includes are expanded, so what a hook left out would add is no source of a trait). An
  undeclared one is reported new, its effects not read, with the closest declared event; one naming
  no zone is reported new with the closest zone. The builder makes hooks bound (`OnEnter`, `OnExit`,
  `On<TEvent>`), and `Build` refuses a zone hook on a trait that is no zone. The effects pass
  publishes `EffectApplied` (subject, unit id, effect number, amount); `SystemSetup.EffectText`
  gives an effect as written, and `run --events` lists each one after the tick's zone changes
  (`tick 1  unit 1  add: { stat: happiness.value, amount: -10 }  -10`). The language server
  completes `on_enter_<zone>`, `on_exit_<zone>` and the declared events in a block and in `shared`,
  a hook's verbs, and a verb's fields with `scope` and `chance`. A hook in a `while`'s grant is
  refused by the grant's own rule (decision 154). The test game declares `on_poke`.
- **A zone's own hooks fire on the units entering it, never on a type** (decided 2026-11-07,
  decision 343; e1-1a's sixth question; narrows decision 339 for types, keeping decisions 271 and
  338). The hooks written in a zone's own definition (`zones: { furious: { from: 0,
  on_enter_furious: [...] } }`), and those of the traits it includes, fire on each unit whose stat
  enters or leaves the zone. A type whose average or own stat enters it fires only its `shared`
  blocks' hooks and those of the named traits it holds through `shared` (decision 331), written
  for it: `shared: { on_enter_furious: [...] }`. A stat's zones are shared by every unit holding
  the stat, and decision 271 gives a type a block of its own for its reactions; fired on the type
  too, one hook would reach each unit twice, once for its own entry and once from its type's
  average through decision 338 (each grunt +5 for entering `raging`, +5 again from orc's average
  entering it). Set aside: units and types both (a type's reaction written in the zone definitions
  of every stat it averages, a unit hit twice by one line).
  Built in e1-1a: `EffectsSystem.FireType` holds no zone; the loader judged a zone's own block over
  the units already (`GameData.HooksHolders`).
- **A zone's own hook that can never fire is a warning; one that fires says whom, where it's written**
  (decided 2026-11-07, decision 344; e1-1a's seventh question; with decision 343). A zone's own
  hook on a stat no unit holds, the stat owned by types only (decision 334), can never fire: it's a
  warning at the hook, left out (decision 281), naming the types whose `shared` block it belongs
  in (`on_enter_rich`: no unit holds `wealth.value` ... Write it in the `shared` block of `goblin
  (factions)`). One that fires, on a stat a type also averages or owns, is legitimate (the famine
  scar), so the language server says it where it's written: the completion and hover of a hook key
  in a zone's definition read "on each unit holding it, never on a type whose average or own stat
  enters it: a type's are written in its `shared` block". Set aside: a warning on every zone hook
  on a stat a type averages (most zone hooks, the legitimate ones among them; a data warning fails
  a Release build, so noise the team learns to ignore) and the guide only (a hook that can never
  fire silent).
  Built in e1-1a: `GameData.OnlyTypesHold`, run on a zone's own block in each of `CheckHolders`'
  turns (`LeaveOutDeafHooks`, so what a hook left out would add is gained no more): when no unit
  (`Holders`: every unit, a zone being gainable anywhere) holds the zone's stat, from its data or
  in play (`HoldsStat`), and some type owns it (`OwnsStat`), each of the block's hooks is a warning
  and left out. A stat nothing holds isn't judged: unused, not wrong (decision 292's rule).
  `DataCompletion.ZoneHooks` is the zone's hook keys' text. Tested by `HooksTests` and
  `LanguageServerTests`.
- **A `while`'s grant reacts after the event; a hook that can never fire because of it is a
  warning** (decided 2026-11-07, decision 345; e1-1a's eighth question; keeps decision 252's
  order). The effects pass runs before the `while`s, so a trait a `while` gains with the event
  doesn't hear it, and one it loses with the event still does: with `while: [ { when: { has:
  furious }, grants: { include: [ riot ] } } ]`, `riot`'s `on_exit_furious` fires each time the
  goblin leaves furious, its `on_enter_furious` only when something else gave it `riot` first. A
  zone's includes are the zone's own and follow it exactly (decision 339). e1-1b's `add: { traits
  }` follows the same order: what reacts to an event comes after its hooks. Where it's provable,
  the hook is a warning, left out (decision 281): a named trait's `on_enter_<zone>`, the trait
  coming only from `while`s needing that zone (`has: <zone>` on the subject, alone or in an
  `all`, or in each of an `any`'s parts) and from nothing else (no chain's include, no zone's, no
  type's `shared`); the warning names those `while`s' blocks and the zone as where to write it.
  Set aside: re-evaluating the subject's `while`s in the event's view before its hooks (a second
  evaluation per event, decision 223's chain settling copied out of the `while` service: two
  places for one rule) and the order said only (a line that silently never fires).
  Built in e1-1a: `GameData.OnlyGrantedIn` and `GameData.Needs`, run on each named trait's own
  block in each of `CheckHolders`' turns (`LeaveOutDeafHooks`): a `while` not evaluated yet (a grant to another receiver, decision 242) or
  not needing the zone, any other source, or a type holding the trait through `shared` leaves the
  hook alone; a hook's `add: { traits }` in another block is such a source (decision 348,
  `AddedElsewhere`). Tested by `HooksTests`.
- **At a type, `remove` takes its `shared` level, never its units' data** (decided 2026-11-07,
  decision 346; e1-1b's first question; states decision 250 in decisions 271 and 272's terms). A
  type's own traits are those its `shared` block includes and those effects add there: `remove: {
  traits: [proud], scope: faction }` takes `proud` from the faction's own, data included, so every
  goblin below loses it unless it holds it itself. Its `traits:` block is its units' data, baked in
  their prefabs (decision 228), which `remove` never takes, as on a unit (decision 250): a designer
  who wants a faction-wide trait removable writes it in `shared`. The companion keeps the traits
  removed from its `shared` includes; its `Live` is those includes less them, with its grants and
  what effects added. Set aside: the units' `traits:` data too (a removed set that every unit's
  template bits and every prefab's baked sums subtract, "prefab = data, entity = play" broken) and
  what effects added only (a type's `shared` data never removable, against decision 250).
  Built in e1-1b: `Companions.Removed` (`Loum::RemovedTraits`), set by a `remove` at a type and
  cleared by an `add`. `TypeWhiles` rebuilds a companion's `Live` from its sources each round: what
  its `shared` blocks include by name (`TypeShared.Named`) less what's removed, each with what it
  includes (`SimContent.NamedReach`), what effects gave it, and its `while`s' grants. So removing
  `loud` takes `bold`, which only `loud` includes; a `remove` of `bold` at a type holding it only
  through `loud` can never apply, said at load. Tested by `TraitEffectsTests`.
- **What effects add or remove counts at the end of the effects pass** (decided 2026-11-07,
  decision 347; e1-1b's second question; decision 345's rule, for effects). Within a tick every
  hook sees the traits as the tick began: each `add: { traits }` and `remove` is noted in the
  pass's order and applied once its last hook has run, the later one winning at one level
  (decision 250); the `while` service sees them the same tick (decision 252). So a trait never
  hears an event of the tick that gave it, whatever the event's kind: with `on_enter_starving: [
  add: { traits: [famished] } ]` and `famished: { on_poke: [ add: { stat: joy.value, amount: -5 }
  ] }`, a goblin starving and poked on tick 10 keeps joy 50 that tick and drops to 45 at tick 11's
  poke. Set aside: applied at once (a trait added by a zone hook hearing that tick's declared
  events, one added by a declared hook never hearing that tick's zone events: an order inside the
  pass the designer never sees).
  Built in e1-1b: `EffectsSystem` notes each traits' effect as it fires, with the unit or the
  companion its scope reaches, and applies them in order once the declared events have run
  (`Settle`): on a unit, its effect bits, then its own bits made whole, the unit marked for the
  `while` service and the stats' second pass (`StatMarks`), or, holding no stat and so no mark,
  every unit visited that tick (`WhileService.VisitEvery`: a pass over every row, about a scoped
  flip's cost at 1M units, rare while only bare template entities hold no stat; a game whose
  stat-less entities hear events each tick would want them listed instead); on a companion, its
  effect and removed bits, its `Live` rebuilt by the types' side that tick. Each applied effect is published
  (`EffectApplied`, with no amount: `SystemSetup.EffectHasAmount`). The buffer is grown once: a tick
  where 1,000 units add and remove traits allocates nothing (`AllocationTests`, 1 and 4 threads).
- **An effect's `add` is a source of its own, whatever else holds the trait** (decided
  2026-11-07, decision 348; e1-1b's third question; decision 175's rule with decision 194's third
  source). `add: { traits: [famished] }` records that an effect gave the trait, even while its data,
  a zone or a `while` already gives it: when that other source ends, the trait stays until a
  `remove` takes the effect's part. A goblin starving from tick 10 to 20, a `while` granting it
  `famished` while starving, poked on tick 12 (`on_poke: [ add: { traits: [famished] } ]`), keeps
  `famished` after tick 20, as it would if poked on tick 8, before starving. `remove` never beats a
  condition (decision 250): while the `while` holds, it takes the effect's part only. How many
  stacks such an add makes, and its modifiers counted once (decision 331), are e1-2's (decision
  264). Set aside: an add ignored while another source holds the trait (the outcome depending on
  what held it at that moment: poked on tick 8 the goblin keeps it, on tick 12 it loses it).
  Built in e1-1b: the effect bits are a source beside zones and grants, so a grant ending keeps a
  trait an effect gave. What effects can give counts as gainable in play for the loader
  (`GameData.AddedTo` and `AddedInPlay`; at a type, `TakeTypeShared`'s fixed point, `GainAt`): a
  trait's own `while`s run on its holders, its linked stats get their columns (decision 305,
  `SimContent.CanGain`), a type's own stats (decision 334) theirs. A scoped add reaches the levels
  of the units that can hold its block (`GameData.UnitHolders`: their data, a zone of a stat they
  hold, what a grant or a hook gives them), a `shared` hook's or a type's trait's every add the
  type or its level at the scope. A hook the load leaves out once zones are bound (decisions 339,
  344 and 345) still counts its adds there: such data is reported, new or a warning. The types'
  side is kept when an effect can add at a type though no `shared` block exists
  (`GameData.TypesGain`). `run --unit`
  and `--template` list a trait effects gave with `effect` as its source (`effect, held by orc
  (factions)` when it's a type's above).
- **e1-2 is built in two steps, the binding's sparse pairs with their first user** (decided
  2026-11-07, decision 349; e1-2's first question; decision 337's rule for e1-2). e1-2a: Loum's
  binding exposes Flecs' `DontFragment` pairs (decisions 253 and 259), with stacks of named traits
  as their first user: what effects add again counts per source line (decisions 264 and 265), the
  `stacks: N` cap, the sums taking a trait's modifiers once per stack, `Famine scar ×5` with its
  sources, `remove` taking every stack. e1-2b: the permanent modifier `add: { stat, flat |
  percent }`, a hidden trait per effect line (decision 253) counted by e1-2a's store, and the famine
  scar's permanent part in `GD.yaml` (decision 251). Each reviewed, checked and committed on its
  own. Set aside: one step (C++ and C# in the largest review yet) and three, the binding's pairs
  alone first (built with no user, against decisions 259 and 260).
  Built in e1-2a: the binding's sparse components and stacks of named traits (decisions 350 to
  352); e1-2b follows.
  Built in e1-2b: the permanent modifier (decisions 253, 355 and 356). Its two lines in `GD.yaml`
  (orc's `on_die`, the troll's `on_used`) wait for their events, so its tests use a test event.
- **A stack count belongs to a line and a trait** (decided 2026-11-07, decision 350; e1-2a's second
  question; amends decision 265's key). An entity's stacks are `(Stacks, source)` pairs, a source
  being one effect line and one trait it gives: made at load for each `add: { traits }` line and
  each trait it names, so a line naming one trait (the usual case) has one, as decision 265 planned.
  `remove` takes a trait's every source and only its: a goblin poked three times by `on_poke: [ add:
  { traits: [famished, scarred] } ]`, then fed by `on_eat: [ remove: { traits: [famished] } ]`, keeps
  `scarred ×3`. The list shows each source: `Scarred ×3  on_poke ×3`. A save holds (line key, trait,
  count). Set aside: a count per line (one count shared by the traits a line gives, so removing
  one takes the others' stacks with it).
  Built in e1-2a: a source is a plain entity made with the hooks (`HookTable.SourcesOf`, by named
  trait, with each source's hook for what's shown), one per `add: { traits }` line and trait; the
  effects pass sets `(Stacks, source)` one higher at the end of the pass (decision 347), `remove`
  takes each source's pair (`EffectsSystem.Stack`, `Unstack`). A type's own list shows what
  effects gave it with its sources, beside what its `shared` holds. Tested by `StacksTests`.
- **A trait's modifiers count once for every source but effects, plus once per stack** (decided
  2026-11-07, decision 351; e1-2a's third question; settles what decision 348 left to e1-2, amends
  decision 264's "doesn't start counting"). While anything but an effect gives the trait (its
  data, a zone, a `while`, its type's `shared`), those count once together (decision 331's rule);
  each stack effects added counts once more: `1 + stacks`, or `stacks` when only effects give it.
  So every `add` adds exactly one, up to the trait's `stacks: N`, which bounds the whole: a goblin
  starving, a `while` giving it `famished` (−5 happiness), poked twice, is at −15, and at −10 once
  it stops starving. Set aside: the larger of the two (`max(1, stacks)`, a poke changing nothing
  while the `while` holds) and no stack while another source holds the trait (decision 264 as
  written: the pokes lost, −5 throughout).
  Built in e1-2a: a unit's own sums count a held trait once, as before; a unit an effect stacked a
  trait of the stat on is set aside by its worker, from its effect bits, and finished on the sim's
  thread after the barrier (decision 182, `WhileService.AddStacks`): each stacking trait's
  modifiers once more per stack, one less when effects alone give it (`HeldOtherwise`: its data,
  what its type passes down, a zone, a `while`). A type's sums take each trait its chain holds
  `1 + stacks` times while a level holds it otherwise, `stacks` when only effects do, its prefab's
  data counted there (`TypeWhiles.Pass`). The cap counts the same whole. A tick where 1,000 units
  swing in and out of a zone, taking two stacks and losing them, their type one, allocates nothing
  once each has happened (`AllocationTests`, 1 and 4 threads): a pair's storage grows with its
  holders once, as a buffer does. Three holes fixed with decision 353's cap, before e1-2a's commit:
  a type holding a trait from effects alone passed its stacks down while its units' own sums
  skipped the trait, so a unit's `while` giving it counted nothing (the larger of the two, set
  aside above: now its once and the type's stacks, `StacksTests`); and a type's stacks counted its
  whole chain's on every stat, a stat's owner's included, which decision 332 has act on the owner
  only (now each slice of stats counts the levels reaching it); and a type's own stat didn't count
  its own zone (decision 288) as holding a trait otherwise, so the zone's once was lost to its
  stacks (now `TypeStats` counts it).
- **The famine scar is a named trait that stacks** (decided 2026-11-07, decision 352; e1-2a's fourth
  question; amends decision 251's form, follows decision 264's example). `units.goblin`'s
  `on_enter_starving` gives `add: { traits: [famine_scar] }` beside its one-shot, and `famine_scar:
  { look: { name: Famine scar }, stacks: 5, modifiers: [ { stat: happiness.value.max, flat: -1 } ]
  }`: each famine lowers the goblin's happiness ceiling by one, up to five, and `run --unit` shows
  `Famine scar ×3  on_enter_starving ×3`. It is e1-2a's user in `GD.yaml`; e1-2b's anonymous
  modifier has orc's `on_die` (decision 251), waiting for its event, and its tests. Set aside: the
  scar as decision 251's anonymous modifier (e1-2a with no user in `GD.yaml`, the scar listed as
  its modifier's text, with no look and no cap).
  Built in e1-2a: `GD.yaml`'s `famine_scar` and `units.goblin`'s `on_enter_starving` adding it;
  the header's `add: { traits }` line says each add is a stack. `run --unit` shows it (tested by
  `RunCommandTests`).
- **A trait's cap bounds a unit's whole count, its type's stacks included** (decided 2026-11-07,
  decision 353; e1-2a's fifth question; settles what decision 351's "bounds the whole" left open).
  `stacks: N` is the most times a trait's modifiers count on an entity, whatever holds its stacks
  and in whichever order its sources came: a goblin's own stacks, its faction's and its family's
  passing down, and the once of what holds it otherwise, together. So `stacks: 5` always means at
  most five: a `while` arriving after five stacks changes nothing, and a goblin with three stacks
  under a faction holding two is at five. The cap guards against an event the designer doesn't
  count (a goblin on the edge of its food living through sixty famines would otherwise never be
  `satisfied` again); without `stacks`, stacks are unbounded (decision 264). Set aside: each
  entity's own count bounded alone (a goblin and its faction together past the cap) and only what
  an `add` gives bounded (a `while` arriving after the cap making one more).
  Built in e1-2a: `StackCounts.Times`, the one rule for how many times a held trait counts (at
  least once, at most its cap). A type's `Passed` has a slice for every stat and one for each stat
  a type may own (`Companions.PassedAt`), each saying what it counts of a trait with its once and
  what it passes as stacks only; a unit holding one of those otherwise counts its once itself
  (decision 351). `TypeWhiles.Pass` counts a trait that can stack per slice, from the levels
  reaching it (decision 332), at most its cap (`TypeWhiles.Passing`); a unit holding a trait of the
  stat that it or its type stacked is finished on the sim's thread (`WhileService.AddStacks`), its
  whole capped less what its template, its type and its own sums counted, one taken back where
  they reach past the cap. A change of what a type counts flips the trait for its units, whose
  sums are computed again. A type's own stats count its chain's stacks at most its cap
  (`TypeStats`). Tested by `StacksTests`.
- **An `add` keeps its stack up to the entity's own cap, whatever else holds the trait** (decided
  2026-11-07, decision 354; e1-2a's sixth question; follows decision 353). Each entity keeps its own
  stacks, at most `stacks: N` of them; the sums bound the whole (decision 353). So a stack is never
  lost when another source goes: `stacks: 5`, a goblin's faction holding three, the goblin living
  through four famines keeps four, five counting, and four once the faction's are taken. The trait
  list says when the stacks kept are more than count: `famine_scar ×4 (at most 5)`. Set aside: a
  stack refused while the whole is at the cap (the list adding up, but the goblin forgetting two
  famines when the faction's scars go; decision 264's rule as first built).
  Built in e1-2a: `EffectsSystem.Stack` checks the entity's own stacks only, with no lookup of
  what else holds it; the trait lists note a trait whose stacks counting there reach its cap
  (`SimContent.Capped`), a type's own list counting its chain's above it unlisted: its whole passes
  the cap only then. Tested by `StacksTests`.
- **A permanent modifier's line has no cap** (decided 2026-11-07, decision 355; e1-2b's first
  question; follows decision 264's "without it, stacks are unbounded"). `add: { stat, flat |
  percent }` is the short form for an uncapped effect: each application counts once more, forever.
  A capped effect is a named trait with `stacks: N`, as the famine scar is (decision 352), which
  also gives the list a name: `on_die: [ add: { traits: [vengeance], scope: faction } ]` with
  `vengeance: { stacks: 10, modifiers: [ { stat: combatant.attack, flat: 1 } ] }`. No word is added.
  Set aside: an optional `stacks: N` on the line (the word in a second place) and one required on
  every line, as decision 211 requires of a grants block (the safest, the wordiest).
  Built in e1-2b: a line's cap is 0, none (`HookTable.Caps`, by trait bit).
- **A permanent modifier is listed as a held modifier** (decided 2026-11-07, decision 356; e1-2b's
  second question). `run --unit` and `--template` show it in the form the trait tree gives a
  `modifiers` line, with its count and its sources: `modifiers: { stat: combatant.attack, flat: 1 }
  ×3  on_die ×3, held by orc (factions)`. What the unit holds is a modifier, written as the list
  writes every other; the source keeps "per death" visible. Set aside: the effect line as written
  (`add: ...`, an action shown as held) and its sum (`combatant.attack +3`, hiding each death's +1).
  Built in e1-2b: `GameData.ModifierLine`, from `SimContent`'s effect lines. Tested by
  `PermanentModifierTests`.
- **The Explorer is opened per sim, by `run --explorer`** (decided 2026-11-07, decision 357; the
  Explorer's first question; refines decision 261). A Debug sim serves only when asked: one method
  on the sim, called by `run Messy/Data --explorer [port]` (27750 by default) and later by Godot's
  Debug build. With it, `run` ticks at the data's speed, so the world can be watched changing, and
  keeps serving after its last tick until Ctrl+C, for its final state. It's opened at
  flecs.dev/explorer, which connects to localhost. No test opens a port, and two sims never share
  one. Set aside: every Debug sim serving (parallel tests fighting over the port, a socket per
  test) and an environment variable (a hidden switch that reaches tests too).
  Built in x1: `Sim.ServeExplorer(port)` (27750, Flecs' own, `Sim.ExplorerPort`),
  `Sim.AnswerExplorer()`, and each `Step` answering at its end while serving, an Explorer error
  never faulting the tick; `run --explorer [port]`, paced by a clock, serving after its last tick
  until Ctrl+C (a first Ctrl+C stops any `run` after its tick, a second at once). A port taken is
  refused at once by Loum's front (decision 362). Tested by `ExplorerTests`, `ExplorerFrontTests`,
  `SimExplorerTests` and `RunCommandTests`.
- **The Explorer comes with Flecs' statistics around the tick, and Tracy, in three steps** (decided
  2026-11-07, decision 358; the Explorer's second question; amends decision 261's "with their
  timings" and brings decision 49's frame profiler forward). x1, the Explorer: the REST server
  answering between ticks, reflection written by the component generator, `run --explorer`;
  Release compiles it out. x2, Flecs' statistics, only while serving: its stats module, its frame
  opened before Loum's passes and closed after them (`ecs_frame_begin`, `ecs_frame_end`), its
  stats and REST systems run in between (`ecs_run_pipeline`): counts over 1 s to 1 week, ticks
  per second, a frame time that is the whole tick. x3, Tracy: its client pinned as a submodule
  (C++, BSD), a small C ABI for zones, frame marks and plots, a zone per tick, per pass and per
  worker's share, Flecs' own work inside them through its perf trace hooks (`FLECS_PERF_TRACE`),
  collecting only while its viewer is connected. Each reviewed and committed on its own: what the
  world is (the Explorer), how it changes over time (its statistics), where the time goes
  (Tracy); a pass's time is Tracy's alone, Loum's passes being no Flecs systems. Set aside: the
  world only (no statistics, Tracy left for the tick loop), Flecs' statistics from one
  `ecs_progress` between ticks (its frame time only the Explorer's own work) and statistics
  recorded by Loum by hand (more code than Flecs' own, and less shown).
  Built in x1: x1 itself (decisions 357, 359 to 361). Built in x2: the statistics (decisions 364
  to 368): native `loum_ecs_explorer_frame_begin` and `_frame_end` (ABI 20), `Sim.Step` opening the
  frame before Loum's passes and closing it after them while serving, `stats/` answered. Built in
  x3: Tracy (decisions 369 to 371 and 373), Tracy v0.14.1 pinned as `Loum/Native/extern/tracy`.
- **The Explorer is read-only** (decided 2026-11-07, decision 359; x1's first question). Loum
  listens with its own HTTP server, which answers GET only, and hands each request to a Flecs REST
  server that opens no socket of its own (`ecs_rest_server_init`, `ecs_http_server_request`), on
  the sim's thread between ticks; an edit from the Explorer is refused. A run inspected behaves as
  one that isn't, and replays from its seed.
  Kept open, not set aside, to reconsider: edits between ticks (a value set, a component added or
  removed, an entity deleted, applied on the sim's thread between two ticks). Handy for trying a
  case live, but an edit can break what Loum's passes rely on (removing `OwnMods` makes the next
  tick throw), and a run with edits can't be replayed from its seed. A change worth keeping goes
  through the game's commands (the boundary's first rule, "Commands are the only way in"),
  checked and recorded, so an edit would come as a Debug command rather than a raw Flecs write.
  Built in x1: Loum's front (decision 362) refuses every method but GET (405); the native side
  answers only REST paths that read (`entity/`, `component/`, `type_info/`, `query`, `world`,
  `components`, `queries`, `tables`), every other one 404: Flecs' `stats/` would crash on a world
  without its stats module (x2 imports it), and its `commands/capture` writes the world through a
  GET. So do a `%` short of two hex digits, which has Flecs read another key than the filter did,
  and on `query`, `vars` (on a text that doesn't parse, Flecs replies with its log function still
  swapped for the process) and a negative `limit` or `offset` (Flecs replies with the query's
  iterator unfinished). A GET is answered on the sim's thread between ticks, never inside a loop (`LOUM_ITERATING`).
  A sim served and answering ticks exactly as one that isn't, queries made and freed by the
  Explorer included (`SimExplorerTests`, 1 and 4 threads): a Flecs id made afterwards may be a
  recycled one, which nothing of the sim keys on (decision 139's `SimId`).
- **The Explorer shows a bitset's bits by name** (decided 2026-11-07, decision 360; x1's second
  question). Each component of words (a unit's traits, what it last evaluated against, its
  `while`s, its effects, its template's bits, a type's live, passed and view bits) is described to
  Flecs, while serving, as 32-bit flag fields, two per word, each flag named after its bit: a named
  trait, an entry or a section by its key; a hidden bit by its kind and number (`threshold_3`,
  `modifier_0`, `while_2`), since a flag's name can't hold Flecs' path separator. A goblin's
  traits read `{ bits_0: calm | raging | grit, bits_1: hunger | starving, bits_2: famine_scar }`.
  Set aside: raw numbers (`[41, 0, 8]`, the values of the stats shown but not why they are so).
  Built in x1: the components generator writes `LoumComponents.Describe(World)`, each component's
  fields in declaration order (primitives, an enum as its underlying type, `Entity`, nested plain
  structs, a property's backing field by the property's name); a generic or pointer field, a fixed
  buffer or an explicit layout leaves its component out, shown without values. `GameDefinition`
  carries it. Native: `loum_ecs_meta_primitive`, `_bits` and `_struct`. Flecs deletes a type whose
  description fails, so a component with all its values: its members are first laid out on a
  scratch type by Flecs' own rule, and it is only described when they fill it exactly
  (`LOUM_WRONG_SIZE` otherwise, untouched); their layout is checked in 64 bits first, Flecs
  multiplying sizes in 32, and a reflection type lives as long as its world (deleting one is
  `LOUM_IN_USE`: the structs using it point into it). `SimContent.DescribeBits` describes each
  component of words as 32-bit flag fields, one with no named bit a plain number (Flecs makes no
  flags type of none). Flecs shows no value holding a bit it has no name for (the whole entity
  fails), and names each bit once: a bit whose name an earlier one in its field has is numbered
  after it (a trait keyed `is_factions_orc` beside the orc's entry bit: `is_factions_orc_2`), and
  one without a name is `bit_40` (`SimContent.FlagNames`). A type's
  passed block by slice and its sums by stat; all once, when the sim first serves. Flecs writes a
  64-bit integer as a JSON string.
- **In the Explorer, units are anonymous and companions named** (decided 2026-11-07, decision
  361; x1's third question). A unit shows by its Flecs id, with its `SimId`, its prefab (`IsA
  units::goblin`) and its components. The few dozen companions are named once, as the sim is built
  (`factions::orc::companion`), so a type's state in play is found by name. A run inspected keeps
  the tables of one that isn't. Set aside: units named while serving (`goblin_12`: a name
  component per unit, putting every unit in other tables than an uninspected run's, and a name
  index holding them all).
  Built in x1: `World.CreateEntity(name)`, native `loum_ecs_entity_new_named`. Named with the
  companions, the few entities a pair names, so it reads by name: the data's keys
  (`stats::hunger::value`), the gauges (`stats::hunger::value::gauge`), the stack sources
  (`famine_scar::source_0`) and Loum's spawned mark (`flecs.loum_spawned`), all in dev builds only
  as every name is (decision 44); a name another entity has already leaves the new one anonymous,
  so a name never fails a dev build where a release build runs. Flecs' query language reads `::`
  as nothing it knows: in the Explorer's query box a name's colons are escaped,
  `Loum\:\:Core\:\:SimId`.
- **Loum's own front listens for the Explorer, Flecs' REST server behind it** (decided 2026-11-07,
  decision 362; x1's fourth question, after the C++ review; amends how decision 359 listened: Flecs'
  HTTP server with Loum's reply). Flecs' HTTP parser writes each query parameter into an array of 32
  unchecked, on its receive thread, before any code of Loum's sees the request: a GET with more
  than 32 corrupts memory. So the socket is Loum's: a small HTTP/1.1 listener in C# on 127.0.0.1,
  GET only, its parsing bounded and memory-safe (a request's head at most 16 KiB, its target at
  most 8 KiB with 32 of `?`, `&` and `=`, printable ASCII), one request a connection. Its threads
  only read, refuse and wait (CSharpRules D4's third exception); each GET is handed to a Flecs
  REST server with no socket, on the sim's thread between ticks, and the native side checks the
  target again before Flecs parses it. A browser page may read the world from the Explorer's site
  (`https://www.flecs.dev`) or this machine only, where Flecs' answers every origin; and a request
  must name this machine as its host (`127.0.0.1:<port>` or `localhost:<port>`, the bare names
  too on port 80, which a browser leaves out; else 421), so a
  page rebinding its own name to 127.0.0.1, its requests sending no `Origin`, is refused too. A port taken
  fails at once, where Flecs' server binds on its own thread and quietly moves to the next one.
  Set aside: a patched Flecs parser (a patch carried through every upgrade, every site still
  reading) and the risk written down (a known memory corruption left in a dev tool).
  Built in x1: `ExplorerFront` (`Loum/Ecs/ExplorerFront.cs`), `World.OpenExplorer`, native
  `loum_ecs_explorer_open`, `_request`, `_reply` and `_close` (ABI 19), a process-wide lock around
  each REST call (Flecs' `/query` swaps the process' log function). Tested by `ExplorerFrontTests`
  and `ExplorerTests`.
- **A release build's library has no Flecs REST or HTTP code** (decided 2026-11-07, decision 363;
  x1's seventh question; amends decision 261's "Release builds compile it out" from C# alone). A
  Release build runs CMake's `clang-release` preset (`LOUM_EXPLORER` off: `FLECS_NO_REST`,
  `FLECS_NO_HTTP`), so the shipped library carries no HTTP code at all; every
  `loum_ecs_explorer_*` is `LOUM_UNAVAILABLE` there. loum_native is built twice, once a
  configuration, CI included. Set aside: compiling it out of the C# alone (one library for both,
  its REST code dormant in the shipped game).
  Built in x1: `Loum/Native/Native.props` picks the preset by configuration; the Release tests run
  against it.
- **Flecs' statistics run on the wall clock** (decided 2026-11-07, decision 364; x2's first
  question; its facts corrected the same day, building x2). While a sim serves the Explorer, each
  tick opens Flecs' frame with no length of its own (`ecs_frame_begin(world, 0)`): Flecs measures
  the time since the last one, so its 1 s to 1 week windows and its timers are real time. Its
  ticks per second and frame time are real time whatever length a frame is given: once its
  statistics are on, Flecs measures each frame itself (`world_time_total_raw`). A run paced at 20
  ticks a second reads about 20, and less when a tick costs more than the sim can afford; Godot at
  ×4 later reads about 80. Nothing of the sim reads Flecs' clock, so a run's results don't change.
  Frames are ticks: a paused sim, or one serving after its last tick, shows its last statistics as
  they stood. Set aside: sim time (1/20 s a tick: windows of exactly 1200 ticks a minute and the
  same samples run to run, but an unpaced run's "1 s" window over in a fraction of a real second;
  game time is the runner's own reports', `run --every`). First written with sim time's ticks per
  second "always the data's speed": wrong, they're measured either way. Built in x2: the
  statistics test counts a 1 s window's filled slots, which only the clock decides. The wall
  clock is the default; sim time is a choice since decision 372.
- **Flecs' statistics' clock is chosen when serving starts** (decided 2026-11-07, decision 372;
  after decision 364's correction). `Sim.ServeExplorer(port, ExplorerClock.Sim)`, or `run
  --explorer --stats-clock sim`, makes every frame a tick of the data's (1/20 s at 20 a second),
  so Flecs' windows and timers turn by game time: a "1 min" window is 1200 ticks, its samples the
  same run to run. At a rate whose tick isn't a whole number of microseconds (30 a second: 33,333
  µs), Flecs' timer now and then takes a tick more to turn, the same way every run. A tick under a
  microsecond can't be timed: sim time is refused there, never turned into the wall clock. `ExplorerClock.Wall`, the default, keeps decision 364. The Explorer keeps its
  frame length from `loum_ecs_explorer_open(world, frame_us)` (0 for the wall clock, 1 µs to a
  second else; ABI 21), so a tick's calls don't change. Ticks per second and a tick's time are
  the wall clock's either way, and nothing of the sim reads Flecs' clock. Set aside: the wall
  clock only (a run's game time read from Loum's own reports, `run --every`) and a switch from the
  Explorer's UI (a value edited in its inspector is a write, which decision 359 refuses and keeps
  open: the first path writing into the world from outside, opened for a statistics setting);
  switching mid-run (each window mixing the two clocks until it turns over).
- **A release library keeps Flecs' core, its OS layer and reflection only** (decided 2026-11-07,
  decision 365; x2's second question; amends decision 363's "no REST or HTTP code"). The
  `clang-release` preset builds Flecs as a custom build, `FLECS_CUSTOM_BUILD` with
  `FLECS_OS_API_IMPL` and `FLECS_META`, the same for Flecs and every source including its header;
  dev builds keep all of Flecs (built in x2: CMake's `LOUM_SHIPPED`, on in `clang-release`; a
  release library measures 1.90 MB, against x1's 2.98). Loum runs no Flecs system, pipeline or
  timer, and Flecs' JSON,
  script and statistics are for debugging (the trials' rules), so the shipped game carries none
  of them, and `ecs_init` imports none into each world. Measured with the pinned clang at -O2:
  Flecs' object code 4.0 MB to 2.0 MB, a world at start 352 entities and 208 tables to 268 and
  119, making and freeing one 1.06 ms to 0.57 ms. A list of what's kept, since Flecs' addons
  depend on each other (a list of removals doesn't compile: alerts and metrics need the
  pipeline); a Flecs upgrade's new addon stays out until chosen. Reflection stays: the
  description exports work and are tested in every build, about 200 dormant entities a world.
  Set aside: core and the OS layer alone (1.6 MB, 65 entities, 0.12 ms, but the reflection code
  split out behind a release stub, as the Explorer's is) and the library as decision 363 left it
  (statistics, script, JSON and units shipped, never run).
- **A release library is stripped, its paths mapped** (decided 2026-11-07, decision 366; x2's
  third question). The `clang-release` preset links with every symbol but the exports stripped
  (Linux `--strip-all`, macOS the linker's local strip; a Windows DLL keeps only its exports, its
  `.pdb` not shipped) and maps the sources' paths away (`-ffile-prefix-map`), so the shipped
  library names none of our C++ and no build machine's folder (built in x2, with `LOUM_SHIPPED`;
  `Native.targets` now configures a preset again when `CMakePresets.json` changes, so a changed
  setting reaches a build folder made before it). Measured on x1's library: 2.98 MB
  to 2.53 MB, 6,859 symbols to none, its 35 exports kept. No symbols file is kept: a sim bug is
  reproduced from what the player sends, a save or a replay (seed, data, start and commands, "Save
  and load"), on a dev build that has every name, the sim giving the same state on every build
  ("Determinism": the checksum tests on every runtime and compiler shipped, Release against Debug
  among them). What a replay can't reach, the engine's own crashes or one before the file is
  written, is crash reporting's, designed with shipping. Set aside: a symbols file per build
  (`llvm-objcopy` added to the pinned toolchain and a file stored per build, for addresses only)
  and the library unstripped (every internal name and signature shipped).
- **Flecs' stats module is in every dev world from its creation** (decided 2026-11-07, decision
  367; x2's fourth question; amends decision 358's "its stats module, only while serving", which
  now means its statistics run only while serving). Flecs keeps a module's ids in process-wide
  variables and defines a later world's with the same ones (`ECS_COMPONENT_DEFINE` passes
  `ecs_id(...)` as the new entity's id): a module imported at different moments in two worlds
  would take, in the second, an id one of its own entities already has, which Flecs then names
  and reads as the module's component. So every dev world imports `FlecsStats` right after
  `ecs_init`, before any entity of ours, and every world's ids are the same; its systems run only
  in the frames of a sim serving the Explorer. Measured with the pinned clang: making a world
  1.13 ms to 1.84 ms, its memory 800 KB more, a frame's statistics about 12 µs (a tick at 20 a
  second has 50 ms). Release builds have no stats module (decision 365). Built in x2:
  `Explorer::prepare`, called by the world registry right after `ecs_init`. Set aside: importing it
  only in a world created to serve (a flag on the world and on `new Sim`, any other sim refusing
  to serve) and importing it when serving starts (unsafe, as above).
- **Flecs' pipeline monitor is off: a served tick allocates nothing** (decided 2026-11-07,
  decision 368; x2's fifth question; keeps decision 49 whole while serving). Measured over 64 s,
  a frame every 4 ms: with all of Flecs' statistics, about 3 frames in 4 allocate, a 4.8 KB
  scratch copy of the pipeline's statistics (`ecs_pipeline_stats_copy_last`) freed in the same
  frame, for as long as the sim serves. That monitor times the sync points between Flecs'
  systems, and the only ones in our world are its statistics' own (Loum's passes are no Flecs
  systems; their time is Tracy's, x3). So each dev world disables its five systems
  (`flecs.stats.PipelineStats`'s children) when it imports the module; the systems' own
  timings, from another monitor, stay. A served tick then allocates nothing, but for each
  window's first turn (31 allocations at 1 s, 93 at 1 min, the hour's, day's and week's once) and
  Flecs sorting its pipeline again at the first frame (51): `AllocationTests` has a served case.
  Built in x2, in `Explorer::prepare`: the systems listed under `ecs_id(EcsPipelineStats)`.
  Set aside: keeping it, as an exception to decision 49 while serving (no served case, the rule
  written with "except"), and a patch to Flecs keeping the scratch between frames (carried
  through every upgrade).
- **Tracy is the profiling build's: `-c Profile`** (decided 2026-11-07, decision 369; x3's first
  question; the profiling build `LOUM_NAMES` foresaw). A third C# configuration, optimised like
  Release with names kept (`LOUM_NAMES`), on a native preset of its own, `clang-profile`:
  RelWithDebInfo (`-O2 -g`, so Tracy resolves sampled call stacks and shows source lines), all of
  Flecs (the Explorer serves there too), Tracy's client and Flecs' perf trace. Debug and Release
  stay as they are, without Tracy. A profiler's numbers are worth what they match: Debug's C# is
  unoptimised, its hot loops several times slower than what ships; `-O2` against `-O3` changes
  little. Godot's profiling export maps to `Profile` when it comes. Set aside: Tracy in every dev
  build (Debug's C# timings misleading, the native `clang` preset without debug info, every dev
  build carrying Tracy's client and its thread).
  Built in x3: `Messy.slnx` declares `Profile`; `Directory.Build.props` sets it optimised with
  `LOUM_PROFILE`; `Native.props` picks `clang-profile`, whose CMake `LOUM_PROFILE` compiles Tracy's
  client apart from our flags, on demand, on localhost only, broadcasting nothing, without its
  crash handler (installed as a viewer connects, it would take .NET's SIGSEGV, its null
  references, for a crash and abort the very run being profiled; a test checks the library holds
  none of it) and started by the first
  `loum_profile_*` call, never while the library loads (`loum_profile.h`, ABI 22). Each thread's
  zones live on the heap: a library loaded with `dlopen` gets little static thread storage, which
  Tracy's allocator already takes.
  Built on Windows (#15): the same preset under the pinned llvm-mingw, with what Tracy's own CMake
  asks of MinGW (Windows 10's API, `secur32`), and its debug info a PDB, found at its path in
  `artifacts/native/clang-profile` on the machine that built it, since Tracy resolves call stacks
  there through DbgHelp, which reads no DWARF. Windows' crash handler is a filter of unhandled
  exceptions, also compiled out and also checked by the test. A DLL has no such limit on thread
  storage, so the heap isn't needed there and costs nothing. Sampling and context switches need an
  elevated process (ETW's kernel logger), as `perf_event_paranoid` gates them on Linux; zones, plots
  and allocations don't. Windows kills Tracy's threads before a DLL stops, so what's still queued as
  a run exits wouldn't be sent, and the viewer's last questions would go unanswered, so a process's
  exit stops the profiler first, `loum_profile_stop` from `AppDomain.ProcessExit`, in the Profile
  build only, the shutdown Tracy's manual asks for (decided 2026-11-08, #30): an exit waits for the
  viewer as on Linux, and a hang inside Tracy's shutdown goes on normal exits. Set aside: accepting
  it and documenting it (a profile quietly missing its end). CI tests `-c Profile` on both.
  Built (#30): `loum_profile_stop` (ABI 24), `Tracy.StopAtExit` registered once Tracy has answered;
  after it, every other `loum_profile_*` checks its arguments and does nothing, and Tracy doesn't
  start. A call still inside Tracy a second later leaves Tracy unfreed, for the process's end to
  reclaim. A process that never calls it still stops as the library's statics are destroyed. Tracy's
  headless capture, on the Windows runner, saw a run's ticks, systems, Flecs' steps, plots and both
  memory pools, and with the stop the world's teardown whole, as on Linux: 48 of 48 `flecs.delete`,
  12 without it. It connects late there, so a run's first ticks go uncaptured (about 1,100 and
  5,100 ticks of 20,000 in two runs), which Linux's doesn't: cause not looked into.
- **Tracy's viewer is built from the pinned submodule** (decided 2026-11-07, decision 370; x3's
  second question). Tracy's viewer and the client in our library must be the same version: a tool,
  like Format and Sanitize, builds the viewer from the very submodule the client comes from, with
  the pinned toolchain, and opens it. The two match by construction, a Tracy upgrade is the
  submodule's bump alone, and the viewer runs on X11 as on Wayland. Linux needs the system's GUI
  development libraries, which `setup.sh` checks as it checks the C library; a build of a few
  minutes a machine. On Windows the viewer doesn't build under the pinned llvm-mingw as it is
  (`std::atomic<std::shared_ptr>`, which libc++ lacks; `memmem`, Tracy's for MSVC only; a missing
  `errno.h`), and Tracy's master has the same, so a small header in `Loum/Tools/Tracy`, passed with
  `-include`, supplies them (decided 2026-11-08, #29): the submodule stays untouched, built by
  construction from the client's version, and Windows needs nothing else. Set aside there: the official
  zip, pinned (it needs the Visual C++ Redistributable, and two paths in the tool), patching a copy of
  Tracy's sources (a patch through every upgrade) and MSVC (every Windows developer installing Visual
  Studio's build tools); the zip is the fallback if the header fails on a real Windows screen. Set aside: the release's viewer fetched like the toolchain (Tracy
  publishes Windows, Linux and macOS binaries since 0.14.0, checksums pinned, nothing to build; but
  Linux's is an AppImage that needs Wayland) and each developer installing it (a distribution's or
  Homebrew's version following upstream, not our pin).
  Built in x3: `dotnet run --file Loum/Tools/Tracy/Tracy.cs` builds the clang-profile library for
  the toolchain's paths, then the viewer (without link-time optimisation, whose linker plugin the
  pinned LLVM lacks), and opens it on 127.0.0.1; `setup.sh` warns when its GUI libraries are
  missing. Checked on Linux with Wayland: a Profile run's ticks, systems and Flecs' steps captured.
  Built on Windows (#15): `Loum/Tools/Tracy/TracyMingw.hpp`, `atomic<shared_ptr>` in it guarded by
  libc++'s feature macro so it goes by itself once libc++ has one; `Tracy.cs` also passes
  `-DNO_ISA_EXTENSIONS=ON` (Tracy's CMake gives every compiler there MSVC's `/arch:AVX2`), `secur32`,
  static linking and all the viewer's libraries fetched, and sets `CC`, `CXX` and `PATH` for its
  `embed` helper, which no CMake option reaches. Built on the Windows runner, whose fresh runs keep
  building it (too long for every push). It starts there but shows GLFW's error box in place of its
  window, most likely for want of OpenGL 3.2 in a VM: seeing it work takes a machine with a GPU.
- **Game code adds its own Tracy zones with `Profile.Zone()`** (decided 2026-11-07, decision 371;
  x3's third question). Loum zones each tick, each of its passes, each worker's share and each
  game system, named by its type, on its own. Inside a system, `using (Profile.Zone()) { ... }`
  adds one, named by its method and line from the call site (`Run:42`): no string written by
  hand. Tracy's sampling can't see into JIT-compiled C# (it reads no symbols for it), so a slow
  system's parts are found only this way, and game systems are where most of the C# time goes.
  Outside `-c Profile` the call is empty and the JIT removes it; it adds no source path to the IL.
  Set aside: Loum's automatic zones only (a slow system seen, not where its time goes).
  Built in x3: `Profile.Zone` and `ProfileZone` (a `ref struct`); `Loum.Core.Tracy` keys a game
  zone by the system it runs in, its method and line, and makes every Loum system's and job's
  location as it's first used, a game system's as it's added, each type's name read once (.NET
  rebuilds a type's name after a collection): a tick makes none. CSharpRules X7.
- **Tracy tracks native allocations, and plots the managed heap** (decided 2026-11-07, decision
  373; x3's fourth question). In the `Profile` build, the hooks `AllocationTests` already counts
  through (Flecs' OS layer and our C++'s `operator new`) tell Tracy each allocation and free, its
  size, call stack and zone, as two pools, Flecs' and ours; Tracy's memory view then shows where
  native memory goes, what heaptrack is used for today. Managed allocations are the GC's, which
  Tracy can't see: each tick plots the managed heap's size, the bytes allocated during the tick
  (decision 49's zero, drawn) and the collections of each generation, read without allocating.
  Only while a viewer is connected, at a push per native allocation (ticks make none: loading and
  serving do). Set aside: no memory tracking (a tick that allocates found by `AllocationTests`,
  not where) and .NET's sampled allocation events forwarded by an `EventListener` (a thread of its
  own, late events, heavier; `dotnet-trace` and the allocation tests serve C# better).
  Built in x3: `allocations.cpp`'s hooks tell `profile.cpp`, which reports to Tracy only once it
  runs, with 16 frames of call stack. The plots: the managed heap, the bytes allocated in the tick,
  and each generation's collections; a plot of the units alive was left out, having no count
  without a query each tick.
- **A unit is sent somewhere by a command, from Godot** (decided 2026-11-08, decision 374; before
  the movement slice's questions). The player selects a unit and clicks a point: the presenter
  sends `MoveUnit { unit, to }`, the unit by its `SimId` and the point in milli-tiles, converted
  once on the clicking machine ("Space and the map"), in the command envelope (tick, player,
  sequence). The sim checks it again when it runs: the unit alive and `mobile`, the point
  reachable, else the nearest reachable one or `CommandRejected` ("Exact destinations"). It is
  Messy's first command, so the command queue, the envelope and the command log a replay reads
  come with it; replays wait for it. How a sent unit's walk combines with its own goals (its work,
  a need to eat) is the movement slice's to settle.
  Built in m1 (`Loum/Core/Commands.cs`, `Messy/Game/Movement.cs`): `sim.Send(player, command)`, between two ticks on
  the sim's thread, stamps it for the next tick with the player's next sequence number, from 1, and returns its
  `CommandStamp`. The system handling a kind says so in its constructor, `setup.Handle<MoveUnit>(this)`, and is handed
  each of its tick's commands before any system runs, in (player, sequence) order among every kind's; a handler that
  isn't its system is refused, and a kind no system handles can't be sent. `CommandRejected(Player, Sequence, Reason)`
  is Loum's event, its stream made with the first handler, the reason the kind's own code: `MoveRefusal` for
  `MoveUnit`, `OffMap`, `NoWalkableTile`, `NoSuchUnit` or `NotMobile`. `MoveUnit { Unit, To }` checks its point as it
  runs: off the map it's rejected; on a blocked tile it goes to the nearest point of the nearest walkable tile, by
  distance in tiles, ties to the lower row then the lower column. The walk's pass then gives each order to its unit, a
  later one replacing an earlier, and rejects, in the order they ran, those no living mobile unit took. No unit
  index exists, so that pass looks each row's `SimId` up among the tick's orders, only on a tick with orders. The
  command log, replays and saving what's waiting are decision 414's, later.
  Built in #108: a point on a blocked tile goes to the tile whose nearest point is nearest the point, in milli-tiles
  (decision 416's note). The orders no living mobile unit took are told apart in one pass over the units that aren't
  mobile for the whole tick, each looked up among the tick's orders, where each such order scanned them all. Whether
  a kind of movement crosses any tile of the map is known once, when the map is made (`MessyMap.Crossable`), so an
  order of a kind that crosses none is refused without a search of the whole map (m3b knew it for all kinds together);
  `map.size`'s maximum of 2,048 (`MessyMap.MaxDataSize`) and `PathGrid.Reaches` were m3a's and m3b's.
- **Work runs on Forgejo, and a decision reaches master before the work on it** (decided 2026-11-08,
  decision 375). A milestone per slice, an issue per step with its plan in the body, `decision`
  issues for design questions in the same format as in a session, and the `status/*` labels saying
  where each stands. A worker agent takes one `status/ready` issue, in its own worktree and branch,
  and opens a PR. No work starts before its plan is approved, and nothing reaches master without
  the user's go. A decision goes into this file on master as soon as it's answered, so numbers are
  taken there, one at a time, and a branch only adds "Built in" notes under its own entries:
  parallel branches don't meet in this file. Set aside: Jira or Trello (more credentials and
  syncing, for what Forgejo already does beside its CI and PRs); one file per decision (a scripted
  move of about 280 entries, the 51 unnumbered needing numbers, and the document no longer read top
  to bottom); resolving conflicts at each merge (one per overlapping PR, each rewriting a PR before
  it's reviewed).
- **A save survives a code change by its fields' names, with versions and a snapshot for what names
  can't see** (decided 2026-11-08, decision 376; s Q1). A save holds each saved component's name,
  version and field list (name and kind, which the generator already emits, decision 360), then
  its values. When nothing changed a load copies each column straight; otherwise it matches fields
  by name: a field added starts as a new unit's would (decision 397), a field removed is dropped (decision 390). Names alone
  go wrong silently on a field renamed (read as one removed and one added), a value whose meaning
  changed (milli to micro, the same name and kind), a new field whose 0 is wrong, and a save from a
  newer build, so four things go with them. A **file format version** for the file's own layout: a
  save newer than the build is refused. A **component version**, from 1, bumped by hand only when a
  value's meaning changes, with its migration, keyed by component and version; a component newer
  than the build's is refused too. A **checked-in schema snapshot** of every saved component's
  fields and version, the generators' `.received` and `.verified` mechanism: any change fails a test
  until someone reads it and says which it is, added or removed as it is, or anything else, a rename
  or a meaning changed, bumped with its migration (decision 390). It sees only fields that changed, so a
  meaning changed under the same fields rests on the bump, with golden saves behind it. A **build
  stamp** in the header, the build's id, our content's hash and data version, and each mod's id,
  hash and data version in load order (decisions 82 and 379): a strict load refuses a mismatch
  (lockstep rejoin, desync dumps, replays, which only reproduce on the same build and mods), a
  tolerant one accepts it and reports the differences (players' saves). The identity tests need none of this, only determinism and the
  `SimId` order: a round trip (save, load, save: two files byte-identical; blind to what the save
  forgot) and the continuation test ("Save and load"). Set aside: a version number with migrations
  alone (a migration for every layout change, even a field added) and the same build only (every
  patch breaks every save; what it gives lockstep is kept as the strict load).
  Built in s4c: the round trip is `SaveKit.RoundTrip` (`Loum.TestSupport`), for any game, and the continuation does it
  too on each of its loads: save, load, save, the two files byte for byte alike, on the test game and on `Messy/Data` at
  600 ticks. A file whose load saves another, a dead count no cell reaches, is told apart at the byte where they part.
  Decision 421: until migrations exist, a version or a field's kind changed is refused.
  Built in s5a1 (`SaveLoadMatch.cs`): `SaveCheck.Tolerant`. On the same build and data it's `Strict`, the checksum
  compared and any difference a forged header; otherwise the load matches by name. Every component's and event kind's
  fields by their names, a field a component of words repeats for each stat by its stat's: one the build lacks is
  dropped, one the file lacks keeps what the spawn gave the row (the template's value; 0 for a sparse value or an
  event), and a component the build lacks is dropped whole. A version, a mark or a field's kind changed is
  `SaveRefusal.ComponentChanged` (decision 421). A load whose build or data differs also asks the first evaluation
  to visit every unit (decision 386's `VisitEvery`). What it matched comes back with the sim as `SimLoad.Report`, typed
  lines and keys, each once: `LoadNote(Change, Item, Key, Of)`, `Change` `Dropped`, `Remapped` or `New`, `Item` what
  `Key` names (`Build`, `System`, `Reader`, `Component`, `Field`, `Bit`, `Name`, `Zone`, `Effect`, `Key`, `EventKind`,
  `Event`), `Of` what it belongs to.
- **A save's values are binary, and the CLI dumps any save as text** (decided 2026-11-08, decision
  377; s Q2). Fixed-width and little-endian, one column per component, so a load whose layouts match
  is a straight copy of each column (decision 376). `save dump <file>` prints a save as text, on a
  save from any version, since the file names its own fields; golden saves are compared by their
  dumps, so a failing test reads as text. Numbers are exact either way, the sim holding integers.
  Estimated, s Q7 to measure: about 100M values at 1M units with six needs, about 400 MB and under a
  second to load, against about 2 GB and several seconds or more as text. Compression is s Q7's: the
  values are mostly zeros, and it wraps the columns either way. Harder for players to edit, not
  prevented. Set aside: text (no straight copy, a parser of our own) and both as save formats (two
  writers and two readers, tested to agree).
- **A unit's bits survive a data edit by their names in the save's header** (decided 2026-11-08,
  decision 378; s Q3). A component of words numbers its bits from `GD.yaml` (named traits, then
  thresholds and modifier lines), so an edit moves every later bit: a designer adding `brave` before
  `calm` would load a raging goblin as calm, with no error. The header lists each component's bits
  by name. Lists that match are a straight copy; otherwise each unit's bits are moved by name, about
  0.1 s at 1M units (estimated), on that load only. A bit gone is dropped and named in the load's
  report. Names carry their owner, `shaman_mod:units.shaman` with ours unprefixed, as art paths mark
  `messy:` (decision 102), so the report can say why a bit is gone, however mods end up combining;
  any change in the mod list moves bits, so with mods the move is routine. A bit new to the data loads as 0, and the next tick sets it if it holds, as for any unit
  crossing it, so an `on enter` can fire then for a unit already past the line. Hidden bits get
  stable names (replaced by decision 391), since `threshold_3` (decision 360) is only a position: a threshold by its stat and
  value, a `while` by its owner and condition, a modifier line by its owner and place in it, so a
  change from `+5` to `+6` keeps it on old units and the fix reaches old saves. Set aside: each
  unit's set bits as a list of keys (rebuilt on every load, and lists in a column format) and bit
  numbers that never move (an append-only table the build rewrites, which parallel branches would
  conflict on, a deleted trait's hole in every unit for good, and no one table across every mix of
  mods).
  Built in s5a1: a component of words whose bits' names differ is moved a set bit at a time, each to its name's place;
  one gone is dropped, a new one is 0, and each is noted once whichever components hold it. Measured at 1M units of the
  save benchmark, loaded on data with a trait inserted before every other, so every unit's every bit moves (`load-save
  1000000 false a.sav`, then `load-peak a.sav edited` and `load-peak a.sav plain`, Release, one thread, each in its own
  process under a 5 GB cap, three runs each): 1,075 to 1,103 ms against 1,005 to 1,030 ms for the same file loaded
  strictly, which also checks its checksum (9 ms): the move costs about 0.05 to 0.1 s, as estimated.
- **A key renamed in the data is a line in a log by data version** (decided 2026-11-08, decision
  379; s Q3b, with the 376 and 378 notes on mods). A key means one thing at a given version:
  `grunt` renamed `brute` in version 3 and a new, different `grunt` in version 5 make a saved
  `grunt` the `brute` from a version 2 save and the new unit from a version 6 one. `renames.yaml`,
  beside the data, holds one table per data version: `3: { units.grunt: units.brute }`, then
  `5: { units.brute: units.ogre, units.peon: ~ }`, `~` being gone on purpose. A load applies each
  version after the save's, in order, each table at once, so `a` to `b` and `b` to `c` in one
  release is right; a trait's rename carries its stats. The **data version** is a plain integer,
  not the version players see, one for our content and one per mod, bumped by the release step and
  in the save's header from the first save. The release step also writes `released_keys`, every key
  of that release; any build whose saves matter, a playtest included, runs it. `check` compares
  them, as data warnings (Debug lists them, a Release build fails): a released key gone with no
  line in the log gets the line to paste, and a line for a key that wasn't released gets "no
  released save can hold it". So before the first release the log is empty and renames are free,
  and after it the log grows only with real renames of released keys. A mod has its own log and
  version, about its own keys only (an id of ours in a mod stays an error, decision 83), and no
  `released_keys`, so no guard. Golden saves use small test data of their own, so a rename in
  `GD.yaml` doesn't touch them. Reading the log is its own issue, once load works and before mods
  or a first release ship. Set aside: `was:` on the entry, plain (it can't say which version a key
  meant, so it maps a reused key wrongly or forbids reusing it) and with a version (a map on each
  renamed entry, the history scattered over them); and no word until the first release (mod
  authors rename on their own schedule).
- **A save needs its mods: with one off or missing, it doesn't load** (decided 2026-11-08, decision
  380; s Q3c). A player who turned off `shaman_mod` is asked to enable it again, and without it the
  save doesn't load: what a mod added is never taken out of a running colony, by a fallback or
  otherwise. The refusal names each mod by its id and data version, for the presenter to offer
  enabling it or to say it isn't installed. So a save is tied to its mods, an abandoned one
  included, knowingly. A mod older than the save's data version is refused too, as a save newer
  than the build is (decision 376). A mod updated loads, with its log applied (decision 379), and a
  mod added to an old save loads and is reported, since a mod only adds (decision 83) and its bits
  and stats start new. Set aside: the closest ancestor still there, else dropped (30 `goblin_shaman`
  becoming `goblin`, each saved template's `is` chain in the header), and dropped (the colony simply
  loses them).
- **A template gone from content still on follows the log, and no line refuses the save** (decided
  2026-11-08, decision 381; s Q3d). Our version 7 deletes `units.peon`, or an update of `shaman_mod`
  deletes `units.seer`. `units.peon: units.grunt` in the log (decision 379) makes its units grunts;
  `units.peon: ~` removes them, and the report says so. With no line the save is refused, naming the
  key and its owner: "`shaman_mod` version 4 no longer has `units.seer`; its author must add a line
  to `renames.yaml`". So the author decides what a deleted thing becomes, never the sim. Our own
  content can't reach the refusal, `check` failing a Release build first; a mod's update can, its
  saves waiting for the author's fix with nothing lost; a dev save can too, the log being empty
  before a release, and a playtest build whose saves matter runs the release step. A stat or a bit
  gone is still dropped and reported (decisions 376 and 378). Set aside: no line drops its units, the
  player confirming (an author's forgotten line costing players those units for good, and a dev
  save running without them, which can mislead while debugging).
  Built in s5a1: a template's prefab or companion the save names and the data no longer makes is
  `SaveRefusal.TemplateRemoved`, its key the refusal's `Subject`, before anything is spawned; a rename reads as one gone
  (decision 396). Any other entity of the build gone, a stat's key, a gauge or a stack's source, is dropped with every
  column, pair and sparse value on it, noted `LoadItem.Name`: a row of its own in a named group is left out of the columns
  it held, and a sparse value it held is skipped. An entity new to the build, a new template's companion say, keeps
  every column the build gave it. A list a forged header names twice (a gauge's stat, a zone, an effect, a key, a
  bit), a bit list longer than its words, and a reader a system has once more than the build's, are `HeaderCorrupt`.
  Built in s5a2 (#96): a `Dev` load drops the template's units instead, with a warning (decision 396's note).
- **A save holds only what can't be recomputed, and every load rebuilds the rest** (decided
  2026-11-08, decision 382; s Q4). `Effective` isn't saved (decision 145), but it has since
  been split into columns all marked `[State]`, and `[State]` means saved. A new mark, `[Derived]`,
  is for a value a system computes from the rest: written by systems as `[State]` is, not saved,
  rebuilt by a load. A load copies the sources, marks every unit `StatsDirty` and runs the while
  service and the stats system over them, the path a tick already has. Of a stat's columns
  `StatValue`, `StatAcc` and `StatEvery` stay saved: the value, its place in its cycle, and the period
  that place counts in, 0 for "never computed" (corrected 2026-11-08, when s1's test showed that with
  it zeroed each remainder goes back to its phase; a data fix changing a period then keeps each
  remainder's place, by decision 145's rule). `StatQ`, `StatR`, `StatMin`, `StatMax`, `StatFlat`,
  `StatPercent` and `OwnMods` are `[Derived]`: 12 bytes a stat a unit instead of 68, so 72 MB against
  408 MB for stats at 1M units with six needs, before compression. Set aside for it: 8 bytes, with a
  rebuild mode keeping the remainder, a new home for a companion's "started" flag, and a rule for a
  remainder past a new `Every`. A `[Derived]` outside the engine is a generator error, since nothing
  would rebuild it and it would load as zero; that lifts when a game needs one (decided 2026-11-08). `Traits`, `SeenTraits`, `WhileHolds`,
  `EffectTraits` and `GaugeZone` are history, a zone with a margin depending on how it was reached,
  and stay saved. Each other component is sorted the same way when this is built, with its reason,
  and anything unsure stays saved. So the rebuild runs on every load, a bug in it showing at once,
  and a file can't contradict itself. If it's wrong every load is affected, so two tests guard it: at
  every save in the tests the rebuilt columns must equal what the running sim held (catching a column
  marked `[Derived]` that is really state, and a derived column drifting in normal play), and the
  continuation test (a unit still marked at the save being read before its recompute). The pass
  costs each load, s Q7 to measure at 1M units. Set aside: every `[State]`, rebuilt only if the
  content differs (a straight copy on the same build, but the rebuild runs rarely, and a patch fixing
  `StatsSystem` without touching the data would copy the old values back for good).
  Built in s1, proven before any save exists: `[Derived]` (`ComponentKind.Derived`), and
  `Sim.Rebuild`, internal until a load calls it: every unit marked, its own sums (the while
  service's last pass, with the evaluation left out: what that decides is saved, and running it
  would rewrite `SeenTraits` and evaluate a unit never placed), the stats pass over every stat, then
  the types' own stats. Its test keeps the columns, zeroes the derived ones, rebuilds and compares
  every column, saved ones too, on `Messy/Data` and on test data reaching every source of a
  modifier, at many ticks, at 1 and 4 threads; the run then goes on as one never rebuilt, and a new
  sim given only the saved columns rebuilds the same. The test reaches a sim's columns, its rebuild
  and its split constructor through `Loum.TestSupport`, a test-only assembly with
  `InternalsVisibleTo` from `Loum`: the engine names no game (decision 43), and a game's tests get
  only that assembly's public doors. A `[Derived]` outside the engine is `LOUM1006`, an error on its
  struct. With `StatEvery` zeroed each remainder goes back to its phase, and a type's stat gained in
  play back to its start, so it stays saved; a data fix changing a period keeps each remainder's
  place, tested from a period of 3 to one of 7, and a value is kept within new limits as it is in
  play. A type's stat it doesn't hold now sleeps: its
  derived columns aren't rebuilt, stale since it was lost and read by nothing until it starts again,
  when they're computed whole. A unit spawned between two ticks, which nothing does yet, is computed
  by the rebuild rather than by the next tick's first pass, the same but for a game's system reading
  it before then (amended by decision 451: on the same build and data it's left for its first tick to
  compute); a sim with every unit still marked has computed nothing, and rebuilds nothing.

  | Component | Mark | Why |
  |---|---|---|
  | `StatValue`, `StatAcc` | `[State]` | play's: the value, and how far through its cycle |
  | `StatEvery` | `[State]` | the period `StatAcc` counts in, and 0 for "never computed", "not started" on a companion |
  | `StatQ`, `StatR`, `StatMin`, `StatMax`, `StatFlat`, `StatPercent` | `[Derived]` | the base, the chain's modifiers, what the type passes down and `OwnMods` |
  | `OwnMods` | `[Derived]` | the unit's `Traits`, `WhileHolds` and `Stacks`, and what its type passes down (decision 175) |
  | `StatsDirty` | `[State]`, unsure | between ticks only a unit never computed holds it, which `StatEvery` says too today; one byte a unit, and a unit still marked at a save is the continuation test's |
  | `SimId` | `[State]` | given at spawn, never reused: nothing to compute it from |
  | `GaugeZone` | `[State]` | history: a zone with a margin depends on how it was reached |
  | `TemplateAverage` | `[State]` | its zone is history; its value and count, taken again each tick, are read before that |
  | `Stacks` | `[Sparse]`, saved | how many times effects added a trait: no other source |
  | `Traits`, `SeenTraits`, `WhileHolds`, `EffectTraits` | `[State]` | history, as this decision says: thresholds with margins, and an evaluation only on what flipped |
  | `StartedStats` | `[State]` | the edge a linked stat starts on: wrong, it overwrites a value with its start |
  | `TemplateTraits` | `[SharedFixed]`, was `[SharedState]` | from the data, written once at the build; play changes a companion's `LiveTraits` instead |
  | `LiveTraits`, `TypeHolds` | `[State]` | what a type's `while`s hold: two feeding each other settle by history |
  | `TypeThresholds` | `[State]` | history: each threshold's margin kept by its bit |
  | `TypeEffectTraits`, `RemovedTraits` | `[State]` | what effects gave and took: no other source |
  | `TemplateView`, `PassedTraits`, `PassedMods` | `[State]`, unsure | composed from the rest each tick, so derived in truth, but a few dozen entities' words save nothing, and a new sim's first composition marks every bit flipped: left for s3's round trip to look at |
  | `Limits`, `OwnPrefab`, `TypeOwnStats` | `[SharedFixed]`, `[SharedFixed]`, `[Tag]` | from the data, unchanged |
- **A save is captured on the sim's thread and written off it, and a load makes a new sim** (decided
  2026-11-08, decision 383; s Q5). The runner calls it between two `Step()`s; it isn't a command,
  changing nothing in the sim. `SaveData capture = sim.Capture();` copies the columns, refused during
  a `Step`, then `await capture.WriteAsync(path);` writes them from any thread; a later capture waits
  for the first write. Estimated at 1M units: about 150 MB, the sim stopped 20 to 30 ms, under a tick,
  for a second copy of the state held only until it's written, s Q7 to measure. `WriteAsync` writes a
  temporary file, flushes it and renames it, so a crash leaves the previous save whole, and a checksum
  at the end refuses a truncated or corrupted file with that reason. `SaveInfo.Read(path, data, mods)`
  reads the header first: the tick, build, mods, missing mods, the reason for any refusal, and what
  will change, reasons being typed values with keys, never sentences, for the presenter to translate.
  `Sim.Load(path, data, mods, SaveCheck.Tolerant)` makes a new sim, the caller disposing the old one,
  so nothing leaks from the one that was running, as hot reload already works. The CLI: `run <data>
  --save-at 600 a.sav`, `run <data> --load a.sav --ticks 600`, `save info a.sav <data>`, `save dump
  a.sav`. Save slots, names and when to autosave are the presenter's. Set aside: one blocking
  `sim.Save(path)` (the sim stopped for the disk too, about 0.3 s on an SSD and 1.5 s on a hard disk
  at 1M units, compression included).
  Built in s3e, on "changing nothing": after a spawn between two ticks, a capture writes `SimState.Spawned`, the same value
  the next tick writes (`Sim.NewWalk`), so a sim that took a save and one that didn't differ only until that tick's end, and
  nothing diverges. `Taking_a_save_changes_nothing` takes a save at such a moment.
  Built in s4b (`SaveLoad.cs`): `Sim.Load(path, data, SaveCheck.Strict, addSystems, threads)` returns a `SimLoad`, a
  sim or a `SaveRefusal` with a key (`Subject`, a system's type name), never both. A bad file never throws: whatever
  the file asks for that Flecs refuses, or that trips the rebuild, is `BlockCorrupt`, and the sim built on the way is
  disposed; what `addSystems` throws comes out, the sim disposed too. It blocks, on any thread. `Strict` is the only
  check; `OtherBuild` and `OtherData` refuse before anything is built (the builds and the content hash, taken from the
  data alone). No mods argument yet (decision 380). Measured at 1M units, two types with 8 stats each, every value
  random, a process for the save and one for each load (`load-save`, `load-peak`, Release, one thread): 1.02 to 1.04 s
  in order and with 1 % deleted (1.16 to 1.18 s before a column's runs were found once), its rebuild alone about 160 ms
  and its checksum 9 ms; the first tick after it 20 ms; the loaded sim's resident memory +702 to +774 MB, the peak no
  more than that, the file 17.3 MB.
  Built in s4c, the command line: `run <data> --load a.sav --ticks 600` runs the save's sim 600 more ticks, its table
  from the save's tick, the averages shown those of the factions holding units and their families, so a run saved at 20
  and loaded prints from there the lines, events among them, of the run that never stopped (its column widths and averages
  are worked out from the units the save holds, so they're the saving run's while no unit is born or dies, which nothing
  does yet); `--seed` or `--factions` with
  it is refused, the save holding both, and a refused load says its reason. `--save-at` counts the ticks of the run, a
  save of a loaded run naming the tick it reached. Messy adds no system of its own, so its `AddSystems` adds none.
  `save info a.sav <data>` (`SaveInfo.Read(path, data)`, `LoadRefusal`) says `checks before spawning units: passed` or
  the refusal, exit 1 then, from what a load checks before it spawns a unit (`Sim.BeforeUnits`): the end checksum, which
  reads the whole file, the build, the data and the rows against the machine (`Sim.Unloadable`, which the load calls
  too); then, on a sim built from the data with nothing spawned and none of the game's systems, the loader's own first
  steps: every name and list the file says, the dead count within its cells, and the units' room from each template
  (decision 419). What a load checks after that needs the game's systems (their streams and readers, `UnmatchedSystem`)
  or the units themselves (rows, columns and sparse values, `HeaderCorrupt` and `BlockCorrupt`, and the checksum,
  `ValuesMismatch`), so only a load says it.
- **Builds are compared twice: against checked-in values on test data, and against each other on
  the real data** (decided 2026-11-08, decision 384; s Q6). The checksum is a hash of the bytes a save
  writes, its values only, from the same writer pointed at a hash instead of a buffer, so there is no
  second list to keep up to date; derived columns are decision 382's test's. A `.verified` file lists
  a fixed run's checksums, small test data of its own (decision 379), 1,200 ticks, one every 100, and
  every `dotnet test` compares with it: Debug, Release, Profile, the native debug build, 1 and 4
  threads, Linux and Windows. It fails on your machine, and on a refactor that changes results by
  accident even if every build agrees; rules changed on purpose are a `.received` to read and rename,
  and two branches changing them regenerate it. A failure says "first different at tick 700", and
  `save dump` of both builds shows which column. CI also compares its builds on `Messy/Data`, where
  checked-in values would need regenerating on every data edit: each job writes `run Messy/Data
  --ticks 1200`'s checksums to a file, at 1 and 4 threads, for each configuration, and a final job
  compares them, catching what the test data doesn't reach. Also tested: golden saves (binary, from
  the test data, a `.dump.verified` beside each, added at each bump of the file format or a component
  version and at each release step, never regenerated); the round trip and the continuation, at 1 and
  4 threads; the rebuild; the schema snapshot; data edits and mods on test data (a bit added, deleted
  or renamed; a template renamed or removed by the log, or with no line; a mod off, older, updated or
  added); and a broken file (truncated, a flipped byte, a newer format), each refused with its reason.
  Set aside: either comparison alone (on one run the two are redundant, every build matching the same
  values already matching every other).
  Built in s4c: the round trip and the continuation at 1 and 4 threads (decision 386's note); a broken file through a
  load, cut short (`Truncated`), a flipped byte among the blocks (`ChecksumMismatch`, nothing built) or in the header
  (`HeaderCorrupt`), a newer format (`NewerFormat`), beside s4b's other build, other data and forged size (`TooLarge`).
  Built in s7: `ChecksumTests` (`Loum.Tests`) runs the test game, 12 cubs and 4 pups, for 1,200 ticks at 1 and 4
  threads against `Snapshots/Checksums.verified.txt`; a failure names the first different tick and which runs part, and
  writes saves of this build's runs at that tick to `save dump`. `run <data> --checksums out.txt` writes `Sim.Checksum()`
  every 100 ticks, `700 0123456789abcdef` a line, and `checksums <file or folder>...` (`Messy/Cli`) compares such files,
  naming two that differ and their first different tick. CI runs `Messy/Data` for 1,200 ticks at 1 and 4 threads after
  each configuration's tests, compares the job's 8 files, keeps them as an artifact, and a `compare` job checks Linux's
  against Windows'. Messy/Data's start is 6 units, under one worker's 2,048 rows, so its 4-thread runs add
  `--rows-per-worker 2` (`Sim`'s constructor and `Sim.Load` taking it), and split: a run at several threads given rows a
  worker fails when no pass split (`Sim.SplitPasses`).
- **A save's columns are compressed with Blosc2, in `loum_native`** (decided 2026-11-08, decision 385;
  s Q7 and s Q7b). Measured on the real save bytes at 1M units (goblins and orcs, 8 stats each, every
  value and remainder uniformly random in its column's range, 108 MB raw, before `StatEvery` was kept,
  which adds 30 MB raw and mostly repeats): Blosc2 with zstd level 1,
  bitshuffle and one thread, 25.5 MB, 38 ms to compress and 35 ms to decompress; zstd alone, level 1,
  34.0 MB, 108 and 38 ms; zlib, 52.3 MB, 312 and 209 ms; Brotli, 35.2 MB, 270 and 483 ms. Those values
  hold about 25 MB of information, so Blosc2 is at the floor and this can't separate its own settings;
  the save benchmark measures real saves, and the header names the settings, so they can change. C++
  is in Loum so that Loum can offer the best, and a library behind a small ABI isn't C++ the team has
  to write. Each column is its own Blosc2 chunk at its own value width, which fits decision 377's
  columns and lets `save dump` read one; a column past its 2 GB limit is split. c-blosc2, zstd and lz4
  are pinned submodules, Blosc2 needing both codecs and otherwise downloading them when configured.
  Blosc2 has no allocator hook, so a compile-time redirect on its sources counts its allocations and
  shows them in Tracy. The decompressed size is bounded by the header, so a hostile file can't ask for
  any memory as long as the reader bounds that size in turn (a 32-byte block can claim up to the
  limit, so a load checks it against the units the save says it holds), and decompression accepts
  only what our writer writes (decided 2026-11-08, on s2's
  findings): its header's form, codec and filters, inner blocks of 4 KB to 4 MB, and its stream
  layout, because the size alone let a 32-byte file crash the process, another reserve about 4 times
  a column's size and a small one hold a thread for hours, and Blosc2 would look a plugin up by the
  name a file gives. So a later change to compression settings, or a Blosc2 upgrade changing what it
  writes, bumps the file format version, and old saves load by their own rules. Set aside: the
  minimum, the empty-column case and the block limit alone. Blosc2 doesn't check that it could create
  zstd's contexts, so running out of memory there crashes the process, during a save or a load only:
  it stays recorded and goes upstream, a patched fork being the cost set aside for Flecs. A buffer has
  a lock, so a second writer from our own code can't be undefined behaviour (rule B2), its bulk calls
  never being per tick. `--gc-sections` is an option, `LOUM_GC_SECTIONS`, off for now: it would take the
  release library from 3.04 MB to 1.71 MB, and the two-native-calls-per-unit path 4.8 % slower, with
  per-chunk ticks within noise (measured on Linux), which isn't worth it yet. zstd's XXH64 is the checksum at a file's end (decision 383) and the checksum of the
  values (decision 384). The header stays uncompressed, so `SaveInfo.Read` is quick, and compressed
  bytes can differ between versions, so the round trip and the checksum compare the values before
  compression. Also measured, on a busy machine: the copy in plain C# about 10 ms, the `SimId` order
  check 13 ms, spawning the units 480 ms, the rebuild at most 1.15 s (the first tick's extra time, JIT
  and placing zones included), an ordinary tick 15 ms; so an autosave stops the sim about 25 ms, and a
  load is under 2 s. Not measured: rows out of `SimId` order, nothing despawning yet, and a real disk;
  the save benchmark covers both. Capture and the writer start in C#, as "Moving parts to native" has
  it, and save serialization is one of its candidates: block by block, behind a small API, in a native
  buffer from the start (no 108 MB array for the GC), so that moving them once stable, the C# version
  as the oracle, changes nothing for their callers. Set aside: zstd alone (one dependency and an
  allocator hook, but a third bigger and 3 times slower to compress); zlib and Brotli (built into .NET,
  but slower and bigger); none; and our own shuffle in front of zstd (SIMD code we'd own and test, not
  measured, the fallback if Blosc2 won't build cleanly under llvm-mingw).
  Built in s2: `loum_save.h` (ABI 23), `src/save.cpp` and `Loum.Core`'s `SaveBlock` and `SaveBuffer`;
  nothing in the sim calls them yet. c-blosc2 v3.5.0, zstd v1.5.7 and lz4 v1.10.0 are submodules our
  CMake compiles, zstd and lz4 as libraries of their own that Blosc2 is told it has found, so its
  FetchContent is never reached; no zlib, no plugins, none of zstd's legacy formats or threads. A
  block is checked before anything is made for it: it must say the size the caller expects and the
  size it was given, its inner blocks from 4 KB to 4 MB (Blosc2 reserves four times that for its work),
  and be of a form the writer writes, zstd and bitshuffle or a plain copy, its table of streams leading
  from one to the next, so a file reaches none of Blosc2's other codecs, filters, dictionaries, variable
  blocks or lazy chunks, and can't have one stream read for every block. The size the caller expects is
  the save header's, so as much a file's word, and a small block can claim up to the limit: the time and
  the target follow it, and s3's loader has to bound it. Each buffer has its own lock: any number of
  calls read it at once, and a call writing has it alone, as `loum_save.h` says. An empty column is its header alone, never handed to Blosc2, which
  reads a null table for a header claiming variable blocks. The bound holds whatever the room, Blosc2
  being shown no more than the bound: with more it can write past it, falling back to a plain copy only
  when it runs out. A block holds at most 16 MB under 2 GB, not Blosc2's limit: near that limit, its
  int32 count of what it has written wraps, and it writes past its target. Running out of memory inside
  Blosc2 mostly comes back as `LOUM_OUT_OF_MEMORY`, but it doesn't check `ZSTD_createCCtx` and
  `ZSTD_createDCtx`, so failing there is a crash: left as it is, with no fork of Blosc2 to carry, and
  for upstream to fix. The redirect is a header forced into their C sources
  (`src/third_party_redirect.h`): their `malloc`, `calloc`, `realloc`, `free`, `strdup`,
  `posix_memalign` and `_aligned_*` become `counted_memory.h`'s, in `loum_native_allocations` and
  Tracy's `loum` pool, and the allocators they don't call today are poisoned, so a version that starts
  to fails to compile instead of allocating uncounted. It also makes their `getenv` answer nothing:
  Blosc2 otherwise takes its compressor, level, filters and threads from the environment when it makes
  a context, and a save doesn't take those from the player's machine. Its `dlopen` and `popen` stay
  linked, for plugins, reached only for what was registered, and nothing is. Blosc2 picks its SIMD path
  by CPU and lets nothing else pick, so a file written on one path and read on another can't be made in
  a test: `loum_native_tests` checks instead that each path the machine can run writes the plain
  path's bytes and reads them back. A flip inside a block may decompress to other values, Blosc2
  keeping no checksum: decision 383's at the file's end refuses those. llvm-mingw needs `-mxsave` on
  Blosc2's `shuffle.c` alone, for its `_xgetbv`, which it calls only once the CPU says it has it; UBSan's
  alignment check is off for its three SIMD bitshuffle files, which store words at any address, as those
  paths' CPUs allow. A release library grows from 1.90 MB to 3.05 MB on Linux and from 1.15 MB to
  2.28 MB on Windows (decision 366's numbers). `LOUM_GC_SECTIONS`, a CMake option on in no preset yet,
  keeps only what the exports reach. Measured when it was added, on the release library, Linux then
  Windows: on everything 1.71 MB and 1.72 MB, on the three libraries alone 1.85 MB in both. What it
  removes, in KB: 764 and 103 of the C and C++ runtimes, 179 and 167 of Blosc2, 144 and 130 of Flecs,
  104 and 106 of zstd, 49 and 47 of lz4, 37 and 3 of ours. At 100k units on Linux, `Needs` goes from
  149.6 to 150.6 µs and `Move` from 46.2 to 46.6 µs, but `NeedsOneByOne`, two native calls per unit,
  from 23.75 to 24.90 ms, +4.8 %. `NativeSignatureTests` looks up every import, so a link dropping an
  export fails there. Shipped third-party licences aren't listed anywhere yet; when they are, these
  three's BSD notices go with them.
- **A loaded sim is the sim it continues: a save holds what its services remember** (decided
  2026-11-08, decision 386; s3 Q1). The while service keeps in memory what it has evaluated (`_seen`,
  `_visitAll`) and `TypeWhiles` whether it has composed (`_first`), so a new sim's first tick would
  treat everyone as just spawned and visit every unit: nothing in the game changes, but `SeenTraits`
  picks up bits no `while` reads (23 units on test data, after loading at ticks 512 and 1,000, gone
  within 40) and the first composition rewrites `PassedTraits` and `PassedMods`, which the round trip
  and the checksum compare (decision 384). So those flags live in the world, in one `[State]` component on a single
  sim entity with the tick and the `SimId` counter (decided the same day), saved like any other, and
  an analyzer can then refuse a mutable field on any system, Loum's own included: the first tick visits
  exactly who an uninterrupted run would, as any tick, about 15 ms at 1M units. Random streams and
  events stay outside, one stream per system drawn too often for a native call, events short-lived
  lists, and the save lists them explicitly. A
  load whose data differs marks every unit for a full visit (`VisitEvery`), since `while`s may have
  changed. A flag forgotten is the continuation test's to catch, and a test compares every column
  right after a load and after each of the next ticks. Set aside: only read bits in `SeenTraits` (a
  change to normal play, a full visit on every load, and the other two columns still to fix) and
  leaving them out of the checksum (blind to a real bug in those columns).
  Built in s3a: `SimState`, on one entity with no `SimId`, so no units-only query counts it, holds the
  seed (from s3b, what every stream and effect's draws come from, so a load reads it and takes none), the
  tick, the `SimId` counter, `World.Spawned` as of the last tick's end or rebuild (a C# counter, for a load
  to give back; a save takes it again, a unit perhaps spawned since), where the stats pass, the placing pass and the `while` service last saw it, a full visit asked
  for, and whether the views and the types have settled. The `while` service reads it once a tick for
  all of those; each is written only when it changes, so a quiet tick costs five native calls.
  `_whole` stays: it's set at the top of the second stats pass's `Run` and read by that pass's
  workers. `EffectsSystem`'s tick became a parameter. `StatMarks` is 0 and false between ticks, and
  `Any`, `SumsChanged` and `Evaluation`'s flags are set again before they're read. What `TypeWhiles`
  and `TemplateViews` keep of their last composition stays in memory, on classes that aren't systems,
  for s4 to rebuild: between ticks `_passed` and `_last` equal the composed part of `PassedTraits`,
  `_mods` and `_sumsTick` equal `PassedMods`, and `Current` and `_last` equal the first half of
  `TemplateView`; `_passing` and `_lastPassing` are in no column, but they come from `LiveTraits`,
  `TypeHolds`, `RemovedTraits` and the companions' `Stacks`, all saved, which nothing changes after the
  tick's `Pass`, so composing again gives them. `Sim.Tick` reads the world, so another thread and a
  disposed sim are refused it.
  LOUM2003 refuses, on an `ISystem` or a class it derives from in its own assembly, what can change
  between two ticks: a field that isn't `readonly`, an auto property with a setter, an array or a
  writable collection, a tuple holding one, a field-like event, and a primary constructor's parameter
  used in a member. `[NotSimState("why")]`, with a reason, lets one through, but for an event; Loum's
  own systems carry 45, each a table fixed at setup or scratch, `_whole` among the scratch. Off in tests
  and tools, whose profile runs no analyzer. Measured with `SharedBenchmarks`, in process, `--job short`, two runs each on a busy
  machine: a quiet tick at 1,000 units from 6.13 and 6.14 µs to 6.52 and 6.39 µs, about 0.3 µs a tick
  in 50,000 at 20 ticks a second; a tick with a flip from 7.73 and 7.78 µs to 8.08 and 7.91 µs; at 1M
  units within noise, 3,653 and 3,662 µs to 3,706 and 3,501 µs on one thread, 1,462 and 1,391 µs to
  1,567 and 1,433 µs on four; nothing allocated (at 1M, BenchmarkDotNet's few bytes either way).
  Built in s4b: a load writes `SimState` as a column, gives `World.Spawned` back as it says (`RestoreSpawned`), so
  the passes watching it don't take the spawned units as new, and gives the views and the types their kept state from
  the columns (`WhileService.RestoreKept`): `TemplateViews.Restore` takes `Current` and `_last` from each `View`'s
  first half and `Flipped` from its second, `TypeWhiles.Restore` composes again with nothing written for `_passing`,
  copies it to `_lastPassing`, then takes `_passed` and `_last` from `PassedTraits`, less its flips, and `_mods` and
  `_sumsTick` from `PassedMods`. Then the rebuild (decision 382). A save at tick 82 of the test game, at 1 and 4
  threads, and at 600 ticks of `Messy/Data`, loads with the file's checksum and keeps it, tick for tick, for 40 and
  100 ticks after; with `RestoreKept` taken out the test game's run parts at once. The tick after a load allocates
  nothing once its first is done (`Ticks_after_a_loads_first_allocate_nothing`): that first grows a few buffers its
  passes made empty, about 200 bytes, as any sim's first does. A save keeps no buffer's room, so the first burst of
  events past what the loaded sim holds grows its stream once: 1,000 zone changes at one thread, 61 KB.
  Built in s4c: the continuation is `SaveKit.Continuation(data, played, addSystems, ticks)`, for any game: `played(threads)`
  makes and plays a sim as the game does, at 1 and then 4 threads; it's saved, then loaded twice with the same split, as
  saved and reversed (decision 402's note), each load saved again (the round trip), then each ticks beside the original,
  compared right after the load and after every tick: `Sim.Checksum`, and every value either holds on what a save names
  (`EveryColumn`): each unit by its `SimId` and each entity of the build by its name, every column, tag and pair it holds,
  `[Fixed]` and `[Derived]` included, its sparse values, and what a unit reads from its prefab; a pair's target and an
  `Entity` field as what they name, a dead one by the order it's met, so ids that differ compare alike. An `Entity`
  field is found by the save's list, or, for a `[Fixed]`, `[Derived]` or `[SharedFixed]`, which has none, by its
  struct's fields (`World.TypeOfId`); a live entity with no `SimId` and no name, which nothing could tell in another sim,
  fails the comparison ("Can't compare"), rather than comparing ids. A sparse component's targets and holders are
  walked by their keys, so dead ones in values are numbered alike in both sims. A companion's sleeping stat's derived
  columns are left out, as decision 382's test leaves them. Each line is a load's first time apart, with what differed;
  at 4 threads, the original and each load that kept up must have split a pass, or a line says none did. The test game,
  played with rows out of order, a unit gone and dead references to it, a live one, a sparse value naming the dead, a
  tag, a column of no template's, a plain entity with a `SimId` and a shared value changed, keeps up for 40 ticks;
  `Messy/Data` saved at 1 and 600 ticks for 100; and the rebuild's test data saved with a type's own stat asleep, for 60.
  Pinned, each by a test that fails with that check taken out: the columns (a `[Fixed]` set in play by `World.Set` or
  given by `World.Spawn<T>`, the unit's table being its template's, which nothing else sees); what a unit reads from its
  prefab (a `[SharedState]` on a `CreatePrefab` prefab: no save names that prefab, so its unit loads as a plain entity);
  the sparse rows (a sparse value on a prefab, in no save and no checksum); the reversed load (a system laying by a row's
  place, and one treating each table's first row apart, on the played sim); the per-tick checksum (a system keeping a
  count in a field); the sleeping stats' skip; the split checks; the "can't compare" refusal. Not pinned alone: the
  numbering of dead handles in values, which the checksum already tells apart for every saved component, and would
  matter on its own only for an `Entity` field of a `[Fixed]` or `[Derived]`, which no game has; and the struct's fields
  of those, tested on a struct of the test's own (`EveryColumn.EntityOffsets`) for the same reason. A `[Fixed]` set on a
  unit whose template holds none moves it to a table of its own, which the checksum's groups see: that load is refused,
  `ValuesMismatch`, and the reversed one with it. No event reader is behind its stream's end at a save on any of the
  three: a pass boundary not saved (s4b's `Events.Restore`) would show here.
- **A save has its own field lists, and what it can't describe doesn't compile** (decided 2026-11-08,
  decision 387; s3 Q2; corrects decision 376's "which the generator already emits for the Explorer").
  The generator writes a second list for every saved component, independent of what Flecs' reflection
  takes, so a field named in the game's language, `int Santé`, is saved by name like any other even
  though the Explorer can't show it. A saved component the list can't describe, a pointer, an explicit
  layout, or for now a fixed buffer, is a compile error on the struct, and a fixed buffer can be added
  when a game wants one. So every saved component follows decision 376's rule, a field added or
  removed loading, and none is found missing after a player's load. Set aside: raw bytes with a hash of
  the layout as the fallback (two ways to load a column, the raw one rarely tested, and that rule not
  holding for them) and leaving such a component out of the save (lost after a load, silently).
  Built in s3b: `LoumComponents.Register` gives each `[State]`, `[SharedState]` and `[Sparse]` its list
  as it registers it, its name in a save the type's with `::`, its version from the mark
  (`[State(Version = 2)]`, default 1), each field by name, kind, offset and width, a nested struct's flat
  (`Stride.Worn`), a property by its own name. So nothing else lists them, and a world knows its saved
  components (`World.Saved`). The generator lays a struct out as the runtime does a plain sequential one,
  and `SavedLayout<T>` checks the size against `Unsafe.SizeOf<T>()` when it registers; `SaveKit.Layouts`
  (decision 394) checks every list against the running struct, for any game, by setting each field's bits in
  a zeroed one: each field listed once, as what it is, its bytes exactly where the list says. `Register<T>` without a list refuses a kind a save holds. LOUM1007 refuses
  a pointer, a pointer-sized integer, a fixed buffer or an `[InlineArray]`, a `[StructLayout]`, a primary
  constructor's parameter the compiler keeps as a hidden field, a struct of another assembly but Loum's,
  whose layout the compiler doesn't show (`DateTime`, `decimal`, a tuple, a `Nullable`), and structs nested
  past 8 levels; LOUM1008 a version below 1. The Explorer's list is unchanged: a position or a `Ref<T>`
  shows as the int it holds, its place from 1, 0 for none.
- **A loaded sim's systems are handed to its load, so a sim is never half-loaded** (decided 2026-11-08,
  decision 388; s4 Q1). `Sim.Load(path, data, mods, check, AddSystems)`, `AddSystems` being the method
  a new game calls too. The systems are added first, each taking its saved stream and reader's place
  by its type, and the saved values applied after, so they win over anything a constructor writes.
  So the caller gets a whole sim or a refusal, and the result says at once what didn't match: a saved
  system with no match is refused by a strict load, and dropped and reported by a tolerant one as a
  system a patch removed; a system new to the build gets a fresh stream from its name, reported too;
  a renamed one reads as one gone and one new, which the schema snapshot (decision 376) makes someone
  look at. Set aside: `Add` after `Load` (a half-loaded sim until the first `Step`, a missing system
  found only then, and a constructor overwriting what was loaded) and `Add` first and then
  `LoadFrom` (against decision 383: state could leak from the sim it loads into).
  Built in s4b: the sim is built with nothing spawned and the save's seed, `addSystems` is called on it (stepping it
  is refused), then each saved stream and reader is matched by its system's type name, two readers of one kind in a
  system by the order they're made, and given its place. A saved stream or reader with no match, or a system of the
  sim's whose stream or readers the save doesn't hold, is `UnmatchedSystem`, its name the refusal's `Subject`: on the
  same build that's a game adding other systems, which the checksum would refuse anyway, its streams and readers being
  in it. A stream's word past its block is `HeaderCorrupt`. Since #88, so is a reader of passes (the effects pass's)
  whose place isn't its stream's end, since a restored stream notes no pass (decision 405's note).
  Built in s4c: the continuation (decision 386's note) loads with the game's `addSystems` beside the sim that ran, and a
  system it doesn't add is refused, `UnmatchedSystem` with its name, as `SaveKit.RoundTrip` says it.
  Built in s5a1: a tolerant load across a build's or the data's edit drops a saved stream or reader whose system the
  build lacks and keeps a system new to the build on the stream the build made it from its name, each noted. A reader
  the save doesn't hold starts at its stream's end (decision 424). A saved reader its system no longer has, one more of a
  kind than the build makes (the effects pass reads each declared hook's events, so a build declaring one fewer has one
  fewer), is dropped and noted too; a strict load still refuses it, `UnmatchedSystem`. A save's readers have no slot
  but their order, so one listed twice reads as one more, and goes the same way.
- **A migration takes one old value and gives one new, the old struct kept** (decided 2026-11-08,
  decision 389; s5 Q1). `[SavedAs(1)] struct StatValueV1 { public int Value; }` and `static StatValue
  To2(in StatValueV1 old) => new() { Value = old.Value * 1000 };`: the generator writes the loop, and
  checks fields, types and the version chain at compile time. A bump with no migration is a compile
  error, versions chain (a version 1 save goes through `To2`, then `To3`), and golden saves test each.
  The old structs stay as long as old saves load, and are the record of what each version was. A value
  depending on another component, or a field moved between two, would need a hook over the whole save,
  left until a change needs it. Set aside: per column, with spans and your own loop (faster, for what
  runs once per old save) and by name with no old struct (a string per old field, so a typo fails at a
  player's load).
- **A rename and a default are migrations, and none of it applies until a first release** (decided
  2026-11-08, decision 390; s5 Q2; corrects decision 376's alias and declared default, and decision
  384's golden saves). `GaugeZone.Index` renamed `Zone` is a bump, `GaugeZoneV1` kept, and `To2(old) =>
  new(old.Index)`; a new `Peak` starting at the value is the same, so there's one mechanism, no strings,
  and a typo is a compile error. **While developing this costs nothing, because it isn't in force until
  players hold saves.** Before the first release step (decision 379), a change to a saved component
  needs no bump and no migration, versions and the file format version stay at 1, the schema snapshot
  is only read and accepted, golden saves are regenerated freely, and a dev save reads a renamed field
  as one gone and one new, reported. The release step turns it on, the first golden saves being taken
  there and never regenerated after, as with `released_keys`. Set aside: attributes on the field,
  `[WasNamed("Index")]` and `[LoadDefault(100)]` (two more concepts, a string, and a typo silently
  losing the field).
- **A bit is matched by what it is, and only history has to survive an edit** (decided 2026-11-08,
  decision 391; s3 Q3; replaces decision 378's names for hidden bits). Names stay inside the save, and
  nobody writes or sees them. A same-data load copies every bit; otherwise each goes by its kind. A
  named bit by its key. What can be worked out again by its whole definition: a threshold by stat,
  direction, value and margin (two with the same definition are already one bit, so names can't
  collide and order means nothing), a `while` by owner and condition (twins always hold together, so
  telling them apart changes nothing). A definition changed is a bit new: off, the first tick working
  it out from the unit's stats (decision 386's full visit), which can never be the wrong trait. History
  by owner, hook, stat and kind: inserting or moving a permanent line changes nothing, `+5` to `+6`
  keeps its stacks and reaches old units (by place, as decision 378 had it, inserting a line would hand
  3 stacks of `+5 grit` to the new line, silently). The renames log runs first, over saved names too.
  Two costs are accepted: a unit inside a changed threshold's margin loses that state once, and two
  permanent lines alike in owner, hook, stat and kind go by order. Set aside: a numbered twin for
  thresholds (order mattering again) and rebuilding every threshold on any data change (every unit in
  any margin reset by every patch).
  Built in s3b (`SimContentSave.cs`): each component of words is a field list too, its bits named. A named
  trait `traits.brave`, an entry `beasts.cub`, a section's block `beasts`; a threshold
  `threshold traits.calm.value at_least 5000 margin 200`, in sim units; a `while` `beasts.cub when { ... }`, its
  block's path and its condition as the data writes it, in sim units, a twin `#1`; a permanent line
  `beasts.cub.on_enter_traits.uneasy add traits.grit.value flat`, its stat with its part, a twin `#1`. A block's path:
  `beasts.cub`, its `shared` one `clans.wolves.shared`, a section's own `clans`, its `shared` one
  `clans[shared]` (as `Dump` writes it), since an entry may be keyed `shared`; that path keys a line's
  draws too (decision 340). `SaveKit.Duplicates` asks of any game's data that no two of a list read alike,
  and that twins are of one block: `SaveDescription.Written` keeps each name with its block, so a `#1` from
  another block is found, not hidden by its number. Each reads through decision 399's table.
- **A save's values are grouped by table, and what points elsewhere is saved by name** (decided
  2026-11-08, decision 392; s3 Q4 to Q6). The header lists one group per Flecs table, by what it is:
  kind (unit, companion, prefab, or `plain` for an entity from no template), template key, tags,
  relationships, row count and columns, never a Flecs id. A column's chunk holds its holders group by
  group, in `SimId` order inside each, groups ordered by first `SimId`, keys for what has none; so each
  table is a straight copy, and a save, a load and a save give the same bytes. A relationship's target
  is a `SimId` or a key. Events get generated field lists as components do, and an `Entity` in a value is
  saved as a number: above 0 a `SimId`, below 0 a name in the header, 0 none (a dead one: decision 400). A position in a value, as
  `GaugeZone.Index` or an event's `From`, is written as it is, with each gauge's stat and zone names in
  the header, for `save dump` and for s5 to remap. Set aside: strict global `SimId` order (a merge on
  write and a split on load, at worst one run per unit), and rebuilding `Entity` by hand per kind (a
  second list to keep, against decision 384).
  Built in s3b, of this: the field lists of events, `[HookEvent]`s and Loum's own (`[SavedEvent]`), noted
  in the world by the same `Register`; each gauge's stat and zones' names; and what a value or a pair's
  target can name with no `SimId`, each entity the build made: `sim`, `prefab beasts.cub`, `companion
  clans.wolves`, `key traits.grit.value`, `gauge traits.calm.value`, and a stack's source, a permanent line's as its
  effect is, a traits' add's by its owner, hook and the one trait, `source beasts.cub.on_enter_traits.uneasy add
  traits.scarred`, so a line naming one more trait keeps the stacks of the others. Together they're
  `SaveDescription`, which `Sim.DescribeSave` builds; the groups and the file are s3c's.
- **A save carries what play invented, written out in full** (decided 2026-11-08, decision 393; on
  decisions 199 and 254). The data doesn't know a trait or a rule made in play, so the save lists each,
  with keys rather than numbers, under a `play:` prefix no data key can take; a load rebuilds them before
  reading any unit, and numbers and set numbers are given afresh. A condition prints back as the YAML it
  came from (decision 204), so that text is its identity and decision 391 holds for them too. Values stay
  as made, so a patch doesn't change what a game has already invented. What a patch removed from under
  one is dropped and reported, as with a stat or bit (decision 381): a rule that can't be evaluated ends,
  and its grant with it, and a modifier on a stat gone is dropped from its trait; one old quest shouldn't
  lock a save with no author to fix it. A template gone stays refused. Nothing invents yet, so s3 writes
  this list empty, and the code filling it comes with the first generator, with its save and load test
  (decision 222). Set aside: refusing the save. Built in s3b: `SaveDescription.Invented`, empty.
- **The save is Loum's, for any game** (decided 2026-11-08, decision 394). Each game defines its data as it
  wants, so nothing is designed around Messy. A value pointing into a game's data is a `Ref<T>`, which
  the generator sees and saves by key; a plain `int` is always a number, a rule reviews check since nothing
  can detect it. An analyzer makes a mutable field on an `ISystem` a compile error, Loum's own included,
  with a mark for what isn't sim state, such as a buffer. Groups describe tags and relationships, and a
  `plain` kind waits for a public way to create entities, each then given a `SimId`. Loum's own save tests
  run on a test game with its own sections, components and events; Loum ships a test kit, one call giving
  any game the round trip, the continuation and the rebuild check on its own data and systems, with its
  own schema snapshot, and Messy calls it like any other game. A component's C# name changing is s5's.
  Built in s3b: `Ref<T>` (`Loum.Authoring`), `T` a section of entries or a keyed trait, one int, `default`
  none, from `id.AsRef` or `key.AsRef`, read back with `data.IdOf(ref)` or `data.KeyOf(ref)`; a `Ref` to
  anything else, a one-block section or a trait with no keys among it, is LOUM1007. `Loum.TestGame` is the test game, on Loum's public side alone and under
  LOUM2003, its `.verified` schema in Loum's tests. `SaveKit` (`Loum.TestSupport`) is the kit so far: `Schema`,
  the code's words, each saved component's and event's fields and version, a component of words' too, a field
  repeated for a stat once as `<stat>`, and each stream and reader by its system's type, with no name from the data, so an
  edit of the data fails it only when it brings the first of a kind (a hook, a linked stat, a stat a type
  owns); `Layouts`, every field list against the running struct; and `Duplicates`. Messy calls all three, on
  its real data. `Names`, every name whole with the table of keys (decision 399), is for a test's own data. The round trip and the continuation come with s4.
- **Saving and loading come first, then matching for hot reload, the rest once players hold saves**
  (decided 2026-11-08, decision 395). A same-data load, a straight copy, is what replays, bug reports and
  lockstep need: s3 and s4, now. A data reload is save, rebuild from the new data, load ("Corner
  cases"), so hot reload needs a load that matches fields and bits after a data edit:
  that part of s5 comes right after s4, and what a removed thing does during a reload is settled with
  its plan (decision 381 refuses, while a reload is to drop it with a warning). Migrations, the mods check,
  golden saves and the rest of s5, and s6 (the renames log, the release step), only matter once players
  hold saves, so they're built when a release is in sight; their design is settled here, and the file
  carries the names they need from the first save. s7's checks follow s4. Set aside: all of it now (code
  nothing would use for a long time), and all of s5 waiting for a release (no hot reload until then).
- **A dev load drops what's gone, with a warning; a player's load still refuses** (decided 2026-11-08,
  decision 396; s5a Q1; settles decision 395's open point). A third check beside `Strict` and `Tolerant`,
  `SaveCheck.Dev`, in dev builds only, so a release can't reach it. With it a unit whose template is gone
  is removed, the warning naming the template and how many, and the sim carries on: delete `units.peon`
  with 30 alive, and a hot reload loses those 30. A hot reload uses it, and so does `run --load a.sav
  --dev`, which keeps dev saves usable across edits. A rename reads as one gone and one new there, the log
  being empty before a release. A player's load keeps decision 381: refused with nothing lost. Set aside:
  tolerant loads dropping it too (a mod's forgotten line costing players those units for good) and a
  reload refusing as well (every deleted type failing every hot reload). Decision 422 says what a hot reload is.
  Built in s5a2 (#96): `SaveCheck.Dev`, declared under `LOUM_NAMES` so a release build has no such check (a test says
  so in each build), as `Tolerant` but for a template gone: its units aren't spawned, and the report says it once,
  `LoadNote(Dropped, LoadItem.Template, "units.peon", null, 30)`, the count its units; its own prefab and companion rows
  go with them, quietly. A value naming a dropped unit, an `Entity` field or a sparse value's, reads as a dead reference,
  as one naming an entity of the build gone does (decision 424); a pair on one, a column of such pairs and a sparse value
  on or held by one are dropped with it; the `SimId` counter stays past their ids. `run --load a.sav --dev` loads with
  it, and without `--dev` a load is `Tolerant`, the report printed a line a note under the `Loaded` line, a template gone
  as `warning: units.peon is gone from the data: its 30 unit(s) removed`; a release build takes neither flag.
- **What a save doesn't hold stays as spawning gave it** (decided 2026-11-08, decision 397; s5a Q2;
  corrects decision 376's "loads as 0"). One rule for stats and fields: a load recreates units from their
  template, then writes what it has. A `morale` added to goblins with `start: 50` starts at 50, its zone
  placed as for a unit just spawned, hearing that zone's hooks once (decision 339), since that unit just
  gained that stat. A new field in a game's component takes the value the template gives it, 0 if none.
  A value that must depend on the old state is a migration, once those are in force (decision 390). Set
  aside: always 0 (a new stat at 0 firing every unit's hooks for its lowest zone) and written by hand (a
  migration per new stat, in dev too).
  Built in s4b, on the same data: units are spawned from their template with their `SimId` in one call a group
  (`World.Spawn<SimId>`), and every row then holds exactly its group's saved columns, tags and named relationships'
  pairs: what the spawn gave that the group doesn't hold is removed (a column lost in play, an exclusive pair replaced),
  what it holds that the spawn didn't give is added, then written. A sparse value a spawn copied from its prefab is
  removed with every other before the file's are set, so a unit that lost one in play doesn't get it back. `[Fixed]`
  and `[Derived]` are no group's to say, and stay as spawning gave them.
  Built in #94: a unit group changed in play is spawned in the table it ends in, in one bulk call a group
  (`World.TrySpawnShaped`, over `loum_ecs_spawn_shaped`): its template's instance less what the group lost of what the
  template gives (a [State], a tag, a named relationship's pair) and plus what it gained, a gained column zeros until the
  file's values are written. No unit moves after its spawn, so none leaves its room taken in its template's table
  (decision 419's note). Its table and its columns' values are a plain spawn's then moved; not the rest of a spawn,
  as the instance is made holding its IsA pair, so Flecs' instantiate doesn't run: a sparse value the template's
  prefabs hold isn't copied to it (the load sets every sparse value from the file, having taken off every other), a
  prefab's children wouldn't be made (our names are flat, so no prefab has any, and `loum_ecs_spawn_shaped` refuses
  one that has), and no OnSet is forwarded (Loum sets no hook or observer). What a group lost and gained is read off
  the prefab's own table, which holds what Flecs copies to an instance, and `loum_ecs_spawn_shaped` refuses an id to
  remove that an instance doesn't hold and one to add that it does. An unchanged group is a plain spawn, as before. A
  group whose pairs or columns name a unit, which the load may not have made yet, is spawned from its template and
  moved once every unit is, as s4b did; so is one whose shaped spawn is refused, such as a pair on a build entity
  whose chain is too long until `Shape` takes off the links the file doesn't hold, so it loads, or is refused, as
  before; named rows are fitted as before. The test kit's reversed load (decision 402) still reverses every table:
  each group split into rows spawned last first lands in its table in descending `SimId`.
  Decision 423 tells what play took from what a template gained or dropped; decision 424 says when a new stat is placed.
  Built in s5a1: what the file can't say stays as the spawn gave it. A tolerant load takes off no column, tag or pair
  of a component the file doesn't list, nor one on an entity of the build it doesn't name (a stat new to the data: its
  columns start as a spawn's, its zone none until the next tick places it), and fits no entity new to the build to
  hold nothing. And, the user's answer to #94's question: the named rows, and the build's entities the file lists in no
  group, are fitted before any unit spawns, those naming a unit once the units are made and before the groups spawned
  then moved, so a unit's pair on one is checked against the chain play left it, on the shaped spawn and the old path
  alike.
- **Positions are remapped by name after a data edit, and what's gone is new or dropped** (decided
  2026-11-08, decision 398; s5a Q3). A unit's zone by its name: `uneasy` inserted leaves a goblin in
  `furious`, and nothing fires. A zone deleted is treated as new: no zone yet, placed by its value as for a
  unit just spawned, hearing the hooks of the zone it lands in once. A rename is a deletion before a
  release, and carried by the renames log after one. A save's events are kept and remapped too: a reader
  that hasn't read them yet may be counting on them, and a game's state must not drift by a load. So
  positions in events are typed, as `Ref<T>` is in components (decision 394): `Gauge`, `From`, `To` and
  `Effect` in Loum's own events, whatever a game's events point at in theirs, all written by the same
  generated field lists, an `Effect` by its line's identity (decision 391). An event whose zone or effect
  is gone is dropped and reported. Set aside: dropping a tick's events whenever the data differs (a few
  lines less, but a reader can miss one and drift) and refusing a save for a deleted zone.
  Built in s3b: `GaugeRef`, `ZoneRef` and `EffectRef` (`Loum.Authoring`, beside `Ref<T>`), each one int, its
  place from 1 as a `Ref<T>`'s is, so `default` is none and a field a load adds (decision 397) points at
  nothing. `IsNone`, `Index` from 0 and -1 for none, and no conversion to `int`, so `zones[change.Gauge]` doesn't
  compile: `zones[change.To.Index]`. A game makes one with `new GaugeRef(place)`, `data.GaugeRefOf(stat)` or
  `data.ZoneRefOf(stat, data.Id(NamedTraits.Starving))`. `ZoneChanged`, `TemplateZoneChanged` and `EffectApplied` hold them, and so
  do `GaugeZone.Zone` (its `Index` beside it) and `TemplateAverage.Zone`, for decision 394's rule
  that a plain `int` is a number. A `ZoneRef`'s gauge is its struct's `GaugeRef`, or else its pair's target;
  an event's has no pair, so an event without exactly one `GaugeRef`, or a struct with two, is LOUM1007.
  Measured with `ZonesBenchmarks`, `--job short`, in process, before and after: within noise at every size and
  thread count (one thread, a million units: 3.93 ms and 3.95 ms; with a modifier, 6.83 ms both).
  An effect's identity is its owner, hook and what it changes (`beasts.cub.on_hatch add traits.grit.value`, a
  traits' `add traits [traits.scarred]`), its amount, chance and scope left out, a twin `#1`. The remapping is s5a's.
  Decision 424 says what a gone key, a gone build entity and a new reader do.
  Built in s5a1: each gauge by its stat, each zone by its name in its gauge, each effect by its identity, each key a
  `Ref` points at by its name. A component's zone or gauge gone is none: the next tick's thresholds place the unit by its
  value, from none, so it hears that zone's hooks once. An event whose gauge, zone or effect is gone is dropped, noted
  with its kind and what's gone; each reader's place moves back over the events dropped before it, and the last tick's
  end with them, so a reader of passes still at its stream's end stays there. What a key gone and an entity of the
  build gone read as is decision 424's.
  So a zone always names its gauge, `Capture` refuses a component holding a `ZoneRef` and no `GaugeRef` held anywhere
  but as a pair on a gauge (`SaveCapture.ZoneGauge`, at runtime: its generator can't know how a component is held).
- **A saved name is text with holes for its keys, so a rename edits one line** (decided 2026-11-08,
  decision 399; settles how decision 391's "the renames log runs first" works). The header holds a table
  of keys, and each name is its literal text with references into that table: `#7 = traits.scarred`,
  `when { has: #7 }`. A rename changes one line of the table, however many names use it, and a load parses
  no saved text (rule D7). The log runs forward, in order, so a key renamed then reused needs no special care.
  Keys merged, `#7` and `#8` both becoming `brute`, read through the table, but what a merge does to what they name is s6's to settle: twin numbers are frozen at save, so twins must be numbered at read, and two sources reading alike must sum their stacks within the cap. A stat moved to another trait is s6's too. A list of keys is marked as a list and
  sorted again after renaming. `save dump` prints each name whole. Names go in a snapshot on Loum's test game, whose data reaches every printer, so rewording
  one fails a test until someone reads it; the words the code owns (a section's key, a scope word, a hook's word) go in each game's schema. After a release it's a version bump, since a silent change to a line's name would lose its stacks. Set aside: rendering today's data under its old
  names and comparing the text, which needs nothing in the file, but going backward from two merged keys
  gives two possible names, and a printer's wording change would make every name read as new, losing
  permanent stacks.
  Built in s3b: `SavedText` (`Loum.Ecs`) is a name's literal text and its holes, a list of keys marked as one,
  read sorted with each key once; `SaveDescription.KeyTable` is the lines, by number. One printer writes it for a
  save and for people, `ConditionOp.Parts` and `WhileRule.Parts` taking a `PrintedKeys` that says what a key
  comes out as: `traits.scarred`, or `scarred` for what's shown. A line is `(Text, Owner)`, whole by its
  owner's: a section has one, its entries' and a named trait's are parts of it, `#1 = #0.cub`, and a stat's is a
  part of its trait's, `#5 = #4.value`, so renaming any carries the rest (decision 379) with nothing parsed. A
  declared event's word has one too, as its hook writes it, `on_hatch`. So a section, a keyed trait and an
  event's hook can't share a key: LOUM1205 and `DataShapes.Combine` refuse it, an unkeyed trait's key being in no
  name. A stat's part, Loum's `on_enter_` and a scope word stay literal text, a scope word being only in a
  `while`'s name, whose bit is worked out again. `SaveKit.Schema` lists the code's words, `section clans scope
  clan`, `trait stats`, `hook hatch`, so rewording one fails a test though no data edit moves it. The names'
  snapshot is `SaveKit.Names` on the test game's data, which reaches every printer: on a game's real data every
  edit would fail it, against decision 394. A test renames the data for real and finds the same names through
  the table.
  Applying the log is s6's.
- **A reference to something dead stays dead across a load** (decided 2026-11-09, decision 400; s3c Q2;
  extends decision 392's cells). A wolf's `Mate` dies at tick 500 and the game saves at 600: `Mate.IsNone` is
  false, and it must still be false after a load, since `IsNone` and `==` are what a game can ask
  (`World.IsAlive` is internal) and a loaded sim is the sim it continues (decision 386). Each distinct dead
  reference gets a number from 1, in the order the save meets them, so the same state writes the same bytes;
  its cell is `-(names + number)`, below the names' range, and the header holds only how many. A load makes one
  dead handle per number, so two cells that named the same dead entity still compare equal, two that named
  different ones still don't, and the checksum tells dead from none. It costs a map at capture, for dead cells
  only, and a create and delete per number at load. A live entity with no `SimId` and no name is still refused
  by `Capture`, naming the field. A continuation test has a test-game system read `Mate.IsNone`. A public way for
  a game to ask whether a reference is alive is on s4's list. Set aside: saving it as 0, which is simple, and
  nothing in Loum or Messy asks `IsNone` of a saved `Entity` today, but a game's `if (beast.Mate.IsNone)
  LookForMate();` would change only after a load, with the checksum unable to see why; refusing the save, when a
  dead mate is normal play; one shared dead handle, which would make two different dead mates compare equal.
  Built in s3c (`SaveWalk.Cell`): the order a save meets them is each group's relationships, the groups in their
  file order, then the columns in their fixed order, each group by group, each group's rows in `SimId` order, each
  row's fields in order, then each kind's events. `save dump` prints one as `dead 1`, and refuses a cell past what
  the header counts. A handle reads as dead until its id's 16-bit generation comes round again, Flecs' limit on every
  handle, after 65,536 reuses of that id: a walk's own queries take no id, so saving doesn't bring that closer, and
  the next entity's id is the same with or without saves. An id with flag bits, one of Flecs' own, or an index Flecs never issued (`ecs_exists`, s3e) was never a
  reference: a capture refuses it, naming the field. The load's side, a dead handle per number and the continuation
  test, is s4's.
  Built in s4b: a load makes every dead handle first, then deletes them all, so each has an index of its own and no two
  compare equal however many there are (one made and deleted at a time would reuse an index, its generation coming round
  after 65,536). A count past the cells that can name the dead is `HeaderCorrupt` (decision 401's s4b note). `A_dead_reference_loads_dead_and_two_dead_ones_stay_apart`.
  Built in s4c: the test game's `Nesting` asks each nest's `Mate.IsNone` and `World.IsAlive(Mate)`: a live mate keeps it
  warm, a dead one cold and laying nothing, none lays as ever. The continuation's sim holds two nests naming one dead
  mate, one naming a live one, and a sparse `Grudge` naming a dead unit, and keeps up across both loads; loaded as none,
  the dead ones part at once (the checksum tells dead from none, refused `ValuesMismatch`), and
  `A_dead_mate_keeps_its_nest_cold_across_a_load_and_a_live_one_warm` reads both nests after 40 ticks.
- **A save's file is written front to back, once everything is compressed** (decided 2026-11-09, decision 401;
  s3c Q1 and Q3 to Q6; on decisions 377, 385 and 392).
  ```
  "LOUMSAVE" | u32 format = 1 | u32 0 | u64 header length
  header (binary, little-endian, fixed order)
  u64 XXH64 of the above
  compressed blocks
  u64 XXH64 of the whole file before it
  ```
  **The writing:** every block is compressed first, so the header knows every offset and nothing is patched
  afterwards. Each raw block is freed once compressed, keeping the peak near one copy plus one block, about
  150 MB at 1M units (decision 383, to measure); compressed blocks stay until the write succeeds, so a full disk
  can retry. Running out of memory happens before the temporary file exists. The values checksum is in the header,
  so `save info` compares with `sim.Checksum()` without decompressing. Set aside: reserving the header and patching
  it after the blocks, which saves that memory only before the freeing, and hashes the file out of its order.
  **A sparse column** (`Stacks`, in no table, and all its pairs) is three chunks since decision 403: targets and holders
  as entity cells, `[12, 12, 13]` and `[40, 77, 40]`, strictly ascending by the two, and values at their width,
  `[3, 1, 2]`; the reader refuses rows out of order and counts that differ.
  Set aside: one chunk of (cell, value) rows, which mixes widths and compresses worse; a presence bitmap per group,
  whose bits mean something only in the group they were written for.
  **A prefab's group** holds its `[SharedState]` columns only, and a prefab with none isn't listed: spawning gives
  the rest (decision 397), and its name is in the header's entities anyway. Nothing refuses Loum's own `World.Set`
  on a prefab in play, and such a value would silently return to the data's on a load, so a `SaveKit` call runs some
  ticks and compares each template's other columns, tags and relationships with a freshly built sim's. Set aside:
  listing every prefab, no saved value and one more line for a load to handle when a template is gone; saving every
  prefab value, which decision 42 ruled out, since a data fix would stop reaching old saves.
  **Streams, reader places and event counters** are in the header: one entry per system, reader or event kind, so
  tens, whatever the units, under the header's hash before anything is decompressed; the checksum adds them as values,
  and events' rows are chunks per kind. Set aside: a block of their own, one more form for the reader.
  **The header** is binary, in fixed order, its text length-prefixed UTF-8, with no parser. XXH64 is no proof against
  a forged file, so a test cuts a header at every length and flips every byte with the hash recomputed: each gives a
  typed refusal, no crash and no huge allocation. Golden saves cover old formats (decision 384). Set aside: JSON,
  readable with no tool and with a mature parser, but bigger, and `save dump` already gives the text.
  **Also settled:** the build stamp is `<assembly>@<informational version>` for Loum and the game, so Debug and Release
  count as one build; the content hash is XXH64 of `data.Dump()`; `SaveInfo.Read` reads the header only, so a flipped
  value byte is caught by `save dump` and a load.
  Built in s3c (`SaveFormat.cs`, `SaveCapture.cs`, `SaveDump.cs`; `Sim.Capture`, `Sim.Checksum`, `SaveData.WriteAsync`,
  `SaveInfo.Read`, `SaveDump.Write`, `save info`, `save dump`, `run --save-at`). **The header, in order:** the builds; the
  content hash; the data version; the mods; the compression's name; the seed; the tick; the values checksum; the
  file's length; the table of keys, each line its text and owner; each distinct list of bits once; the tags; the
  relationships; the entities' names; how many dead references; the effects; the gauges; each `Ref` target's keys; what
  play invented; the components' lists, then the event kinds' (name, mark, version, size, chunk width, and each field's
  name, kind, offset, width, target, list of bits and text with holes); the streams; the readers; the events (kind,
  first, this tick's start, rows, blocks); the groups (kind, template, tags, relationships, rows, row cells, columns);
  the columns (component, target's cell, 0 for a sparse one, sparse or not, rows, a sparse one's targets' blocks, blocks, a sparse one's values' blocks). A list says its
  count as an `i32`, a string its bytes, a block its offset after the header's hash, size and raw size; a name is its
  twin and its parts, each literal text, a key's line, or a marked list of lines. **Reading it** refuses a header past
  16 MiB by its length alone, Messy's being 16 KB, and a capture parses its own header before it writes anything, so it
  never writes one its reader would refuse; raising the limit refuses no save already written. Every count is checked
  against the bytes left, so nothing is allocated for what the file can't hold, and a forged header at the limit makes
  at most about 12 bytes for each of its own, some 200 MiB, the most being a key's hole, 5 bytes for a part and an array.
  Each owner is an earlier line, at most 8 deep; every name and part is charged, and all the names together read at most
  16 characters per byte of the header, since a hole costs a few bytes and reads as a whole key, which comes to less than
  a string holds (Messy's read under one a byte); each cell of the header, tag, relationship, column and event kind is
  in range; each list's fields run by offset, none over another (s3e); a sparse column says no target and is its
  component's only one (decision 403); a block starts where the last ended, holds whole rows, no more than a block may, takes at least its 32-byte
  header and no more room than its rows can, and with its column's others exactly what the groups' rows say. A flip with
  its hash recomputed is refused when any of that breaks, and a flip inside a value, a letter of a name or a digit of the
  tick, can't be told from a save saying that. **A block's rows** get their memory only once the native side found the
  block of a form the writer writes, saying that size (`loum_save_block_check`), so garbage asks for none; a column of
  zeros says any size in 32 bytes, legitimately, so a forged one can still ask for one block's worth, up to 2 GB, and a dump can
  hold four at once, the `SimId` column's and a sparse column's targets, holders and values, about 8 GB: bounding
  that is s4's. Asking more than the process has is `Unreadable`, typed like any refusal (s3e). `save dump` writes a row as it comes, and holds a column of cells a block at a time, up to 64 MiB of them
  so a column walked for each column naming its rows reads nothing twice; so a forged file can make it print a very large
  amount, which is accepted, since it writes as it goes and Ctrl+C stops it. What a value holds that no list has reads as
  `#n`, and a holder of none, a `SimId` not above 0, a cell past the names and dead references or a sparse column's rows out
  of order is `BlockCorrupt`. A path that isn't a regular file, a pipe or an empty one among them, is `Unreadable`, asked
  natively before opening it (`loum_save_is_regular_file`, s3e), since opening a pipe with no writer waits for one for good;
  on Windows, where no opening waits so, by `File.Exists`, since the native call finds nothing at a path past 260 characters. **The temporary file** has a random name, opened
  only if it's new, and only what this writer opened is ever deleted; a crash can leave one, which nothing reuses, for
  whoever owns the save folder. **The values checksum** covers the groups' table,
  what each column is (component, target's cell, sparse or not, rows), every block's raw bytes in file order, then the
  streams', readers' and events' places, chained through XXH64 in fixed 64 KiB pieces; the end hash chains the same way
  over the file. **Rows:** a column is one component, or one pair of it, its rows group by group, in `SimId` order, through a
  permutation when a table's rows aren't, runs of neighbours copied whole; columns by component name, then target's name; a
  sparse component's one column by target's cell, then holder's (decision 403).
  A prefab with a `[SharedState]` is a group of its own, its one row by name, since a query shows no prefab's table; a
  group with no `SimId` column lists its rows' names, in order. A row with neither is refused, whatever its table holds,
  every table holding anything registered being found, `[Fixed]` and `[Derived]` among them, as is a table mixing a
  companion with another name, a group being one kind, and a tag's pair, a group's tags having no target. **A capture and
  a checksum touch no id** (decision 383): a walk's queries have no entity and no cache (`loum_ecs_query_new_transient`), where
  a query's own entity takes the id at the head of Flecs' free list and bumps its generation. Tags and relationships
  come from each table's first row, `loum_ecs_entity_type`; a sparse component's holders from `loum_ecs_sparse_holders`, one
  id at a time, on Flecs' own query over a sparse term, the native side keeping the index of each target a sparse pair was given
  (`loum_ecs_sparse_targets`, filled by `loum_ecs_set` and `loum_ecs_spawn`, the routes every pair takes, and noted ahead
  of a tick for a line's sources, so a tick takes no memory of ours for them, Flecs still making its own record of a pair
  at its first holder, a page of it per 64 ids of its holders (decision 404) and its list of holders doubling as it fills; a tag's pair over a sparse component is refused, since no list would find it), because Flecs' wildcard walk over a component's pairs stops
  at the first with no holders left, which outlives its last one, and would silently lose the pairs behind it (to report
  upstream). Tag and relationship names are recorded as they're registered, each its own in every build, and the schema
  lists them. A chunk's width is the row's up to Blosc2's 255, then 8, or 1 if the row isn't a multiple of it.
  `SaveKit.TemplateChanges` compares every entity the build made: a prefab's every column, tag, relationship and sparse
  value (s3e), a `[SharedState]` by whether it's there, and anything else's `[Fixed]` columns. It finds no change in play on the test
  game or on `Messy/Data`.
  Measured at 1M units, two types with 8 stats each, every value random, what compresses worst, and no stacks (Release,
  one scenario a process): a capture takes 16.6 ms with rows in `SimId` order, 51.3 ms with 1 % of the units deleted, the
  first in a process about 90 and 200 ms; `Sim.Checksum` 7.8 and 37.2 ms; a capture and its write 82 and 127 ms on tmpfs,
  97 and 144 ms on an SSD; `SaveInfo.Read` 21 µs; the file is 18.3 MB. Over the 737 MB the built sim holds, the capture
  adds 136 MB (146 out of order) and the write's peak 149 MB (160), as decision 383 expected. Its stop of 20 to 30 ms holds
  with rows in order; out of order it's past that, and at 20 ticks a second past a 50 ms tick. Noting a sparse pair's
  target and checking a tag's pair add about 8 ns to a set of a sparse pair of about 102, and about 6 to one of any
  other pair of about 74, against a library with those lines taken out, measured by hand with no committed benchmark (s3e:
  a holder owning its pair notes nothing, a first pair is a bit test, and a sparse first asks no tag's check; before,
  about 19 of 159 and 10 of 127); a set of a plain component pays two bit tests.
  Built in s3e, what the last review of s3c found. Measured again as above: a capture takes 13.9 and 51.2 ms, the first in a
  process 89 and 188 ms; `Sim.Checksum` 8.5 and 40.4 ms; over the built sim the capture adds 136 and 146 MB and the
  write's peak 148 and 159 MB; the file is 18.3 MB: nothing moved past noise. A dump finds a row's gauge once a row, not
  once per zone, and a list of overlapping fields is refused: each was a small forged file taking a dump minutes, a bit
  field scanning the whole row for each of a thousand fields, a zone walking every field; 400 zones a row went from 1.87 to
  0.09 µs a value. A scope's relationship goes by its word, `Loum::Scope::clan`, not its struct's short name, which two
  sections could share. A failed write of `save info` or `save dump`, as `> /dev/full`, is said on the error stream and exits 1.
  Built in s4b (`SaveLoader`): a load reads the `SimId` column whole, block by block into one array, and refuses an id
  not above 0, out of order in its group, or held by two units (`BlockCorrupt`), and a row cell that names no name, a
  name in two groups, or one of another kind than its group (`HeaderCorrupt`). Every name the file says must be one of
  the loaded sim's, and every list the same, field by field. A table's column is written a block at a time, so a column
  past 2 GB needs no single span: each chunk's rows found once by their entity's index, as runs of neighbours, then the
  blocks read in order, each run taking its rows from the blocks covering it, so the work goes by rows plus blocks, a
  forged column of a block a row costing a read a row; an `Entity` field's cell made a handle again; a row holding a
  column its group doesn't list, or a column written to other than its rows (a prefab listing a table's column), is
  `HeaderCorrupt`. A named entity of the build the file lists in no group is made to hold nothing saved, as play left
  it. Two named rows of different kinds shaped into one table, which a build dropping names allows, is `HeaderCorrupt`:
  a capture would refuse that table. A dead count past the cells that can name the dead (columns' and relationships'
  targets, sparse rows' targets, and every `Entity` field of a column or an event, `SaveLoader.DeadCells`) is
  `HeaderCorrupt`. A prefab's `[SharedState]` is set on the prefab; a sparse column's rows by
  holder and target. The `SimId` counter at or below a unit's, or `SimState`'s seed or tick not the header's, is
  `BlockCorrupt`. Events are put back as saved, each pass sorted already, so no pass is noted; a reader past its
  stream's last event is `HeaderCorrupt`. The save benchmark's remainders are drawn within their period now: a whole
  rate's past it was a state no play reaches, which the load's rebuild gave its phase again and so refused.
- **A pass over rows publishes its events by `SimId`, never in row order** (decided 2026-11-09, decision 402; #76's
  review; on decisions 62, 162 and 392, whose rows a load puts back in `SimId` order). Rows drift from that order: units 1
  to 5, delete 2, and Flecs moves the last row into the hole, `[1, 5, 3, 4]`; a load gives `[1, 3, 4, 5]`. A later hook
  wins at one level (decision 347), so if 3 and 5 enter `starving` on one tick, 5's hook adding `riot` and 3's removing it,
  the sim that ran on ends with no riot and the loaded one with a riot, for good. Neither the file nor the checksum can
  see it, since both are in `SimId` order. So each of Loum's passes over rows sorts what it published by `SimId` once its
  workers are merged, skipping the sort when it's already in order, and allocating nothing. Passes still publish in the
  systems' order, and a template's events keep their fixed order, since those walk arrays set at build, not rows. Two
  states alike now have one future, however they were reached: delete 2 then 5, or 5 then 2. There's no format change.
  **What stays the game's:** a game's own system that publishes or draws per row still follows the rule (D5, "Systems
  are order-independent"), since Loum can't sort what it doesn't see. The continuation test runs with rows out of order
  (s4), so such a system fails a test instead of diverging for a player. Set aside: saving row and table order (about 8
  bytes a unit, tied to Flecs' internal table order, lost when a data edit re-groups tables, and hiding every breach of
  the rule); sorting only in `EffectsSystem` and in what the checksum hashes (cheapest, but a game's natural reader of
  the events still diverges silently, as our own test game's `Nesting` did). Decision 405 narrows when the sort runs.
  Built in s3d: the sort, `EventSort.By`, orders a span by a struct key, one scan first and nothing more if it's in order.
  It's a stable radix sort by the bytes of the key that differ, over a buffer grown once, since `Span.Sort` doesn't fit: a
  struct comparer is boxed and wrapped, 88 bytes a call, which `AllocationTests` caught, and a static lambda, which
  allocates nothing, takes 0.12 to 0.34 ms on 10 000 events and 1.9 to 4.4 ms on 100 000 depending on their order, against
  0.06 and 0.7 whatever it is. No tie can arise: a pass visits a row once, `World`'s entity calls are internal, so only the
  sim's spawn makes a holder and it has its `SimId`, and a companion holding a gauge's columns has no `StatsDirty`, so it
  isn't in the pass. Rows in order over a whole pass are rarer than they sound: a gauge's query is grouped by unit type in
  Flecs' group order, so two types spawned in the other order are out of order on every tick with events, no unit ever
  deleted. `TemplateZoneChanged` needed nothing. The test game's `Nesting` draws in `SimId` order with a reused buffer, as
  a game's system has to until a keyed draw exists. `EventOrderTests` holds all this: the same checksum at every tick for
  400 ticks, on Loum's systems and on the test game's, at 1 and 4 threads, whichever order units went or tables came in.
  When the sort runs is decision 405's.
  Built in s4c: the reversed load (`SaveReversal`, `Loum.TestSupport`) writes a save again with each group of units as
  groups of one row, last first, so a table's rows come in descending `SimId`, and the groups last first, so their tables
  are made in the other order. A load spawns every unit into its template's table, then moves those whose group holds
  something else, and Flecs fills each hole with the table's last row: so the groups whose units stay there (asked of a
  load of the file, each group's first unit's type against a unit just spawned) come first, and those that move after
  them, whose holes only they fill. On the played test game, the cubs' table is `[16, 15, 14, 13, 10, 9, 5, 4, 3, 2,
  1]`, every row elsewhere than in the load as saved but the middle one. The load's own spawn path is unchanged (#94's).
  A group's rows stay in `SimId` order, as a load asks; the checksum is the file's. A system laying eggs by its row's
  place, and one laying in each table's first nest, part with the reversed load.
- **A sparse component is one column, whatever its targets** (decided 2026-11-09, decision 403; #76's review; replaces
  decision 401's column per target, on decision 394). Each target had a column of its own: 77 bytes in the header and at
  least 64 in blocks. With a header's limit of 16 MiB, a game pairing on more than about 216,000 targets played on, then
  couldn't save.
  ```
  Grudge: targets [12, 12, 13]  holders [40, 77, 40]  values [3, 1, 2]
  ```
  Three chunks and one entry in the header, whatever the count, the pairs compressing together. Rows are strictly
  ascending by target cell, then holder cell; the reader refuses rows out of order and counts that differ. A value with
  no target has target cell 0, so there's one form. The format stays 1: no save exists yet to keep. A relationship that
  makes a table per target still costs a group in the header per table, about 141 bytes with 33 columns, so about 119,000
  tables (extrapolated from 2,000); that stays refused at write, and raising the limit refuses no save already written. A
  capture still asks for holders one target at a time (decision 401's note on Flecs' walk), so its pause at 225,000
  targets is to measure. Set aside: keeping a column per target; raising the limit to 256 MiB, about 3.4M targets, at
  least 141 bytes a target (141 MB at 1M against 18 MB for a normal save of 1M units), and a forged file able to ask for
  about 3.2 GB.
  Built in s3e (`SaveWalk.SparseColumns`, `SaveSparseRows`, `SparseTargets`): a sparse column's entry says target 0 and its
  three lists of blocks, and its rows are read in order with their cells in range, `BlockCorrupt` otherwise; the header
  is refused for counts that differ, a sparse column saying a target, a component's second, and a table column with a sparse
  one's chunks. `save dump` prints a row as `unit 1 of source ...: Count=1`, or as ever with no target, a zone reading
  through its own row's target. A prefab's sparse value isn't in the file (decision 401), and `SaveKit.TemplateChanges`
  sees one change. A capture reads each target's holders into one buffer, with no array per target, so one component's
  values past what an array holds, 2 GB, refuse a capture, the CLI saying so. The list of targets is one bitmap per
  component by entity index: noting is a lookup and a bit test, and listing finds the id alive at each bit, forgetting a
  dead one and a query's own entity; something that took a dead target's index is listed, with no holders.
  Measured at 225,000 targets, a thousand units holding them in turn, each target an entity with a `SimId`
  (`save-targets 225000`, Release, one process): a capture takes about 375 ms the first time in a process and 240 ms after,
  under the 500 #78 set as where to stop; `Sim.Checksum` about 250 ms; compressing and writing about 20 ms; the header
  is 12,252 bytes, what it is with 10; the file 0.1 MB, rows this regular compressing well; the capture adds 26 MB and the
  write's peak 28 MB. A set of a new target there takes about 1.6 µs, 111 before, and of a known one 0.37 µs, 0.56 before.
  2M spawn, pair and delete cycles keep nothing of ours; 1M kept about 8 MiB before.
- **A first stack may allocate in Flecs, once per page of its pair** (decided 2026-11-09, decision 404; #76's review; an
  exception to decision 49). Flecs keeps each sparse pair in its own pages of 64 ids, and makes a page the first time a
  unit in its range gets that pair, which a hook does within a tick. A page is kept once made.
  ```
  (Stacks, famine_scar)   ids 0–63 | 64–127 | 128–191 | 192–255 | ...

  tick 500  unit 70 gets its first stack    page 64–127 created: allocates
  tick 510  unit 90 gets its first stack    same page: nothing
  tick 520  unit 70 loses it, regains it    page kept: nothing
  tick 530  unit 200 gets its first stack   page 192–255 created: allocates
  ```
  Measured at 1M units in Release, the first stack from one new source, all in one tick: 1,000 units spread out, about
  1 ms more and 4,048 allocations; 10,000 spread out, about 9 ms and 38,067; all 1M, about 92 ms and 46,415. The same units
  again: nothing more and no allocation. They are native allocations, so there's no garbage collector pause, and
  neighbouring units share a page. A test with no warm-up pins it: a first stack in a new page allocates, and one in a page
  already made, the same stack again, or a remove and a set allocate nothing. Set aside: allocating at spawn, about 8 MB
  per source at 1M units (calculated: 512 bytes a page for a 4-byte value), even for stacks that never happen; replacing
  Flecs' sparse storage, since any storage gets its memory at first use or ahead of it, and one growing buffer would copy
  everything within a tick at each doubling, in code we'd then own.
  Built in s3e (`SparseAllocationTests`, with no warm-up). One thing more than the table says: Flecs' list of a pair's holders
  doubles as it fills (`ecs_vec_append`), so a first stack in a page already made allocates when the holders cross a power of
  two, about 20 times over 1M holders, and no more past a remove, which keeps the room. The tests give it room first, so
  each says one thing, and `First_stacks_in_a_page_made_allocate_only_as_flecs_list_of_holders_doubles` pins the rest.
- **Events are sorted only when something can depend on their order** (decided 2026-11-09, decision 405; #79's review;
  narrows decision 402, whose guarantee stands: two states alike have one future). What's needed is the same result
  whatever order units are visited in, and sorting is only one way there.
  ```
  ON THE UNIT ITSELF                ON SOMETHING SHARED (cap 100, value 95)

  unit 3 ──► unit 3                 unit 3: +10 ──┐
  unit 5 ──► unit 5                               ├──► faction stat
                                    unit 5: -10 ──┘

  Any order: same result            3 then 5:  95 → 100 (capped) → 90
                                    5 then 3:  95 → 85 → 95
  ```
  So a pass over rows only publishes, with no scan and no sort. `EffectsSystem` keeps the events a hook answers, most
  having none, and sorts those by `SimId` only when one of them aims at something shared, then fires them; a declared
  event (`on_die`) is treated the same, by its subject's `SimId`. A hook on the unit itself never sorts, since nothing it
  does reads another unit. A game's system gets what it reads sorted, on the first read of the tick, so natural code
  (the first event makes its unit the leader) stays safe, and a stream nobody reads never sorts. A watcher reads in any
  order (decision 406). A save writes and hashes each kind's events sorted, from a copy, so a capture still changes
  nothing. Worst case, a famine with a shared hook: about 0.7 ms at 100,000 events. In Messy no zone hook aims at
  something shared today, and orc's `on_die: add: { stat: combatant.attack, flat: 1, scope: faction }` waits for its event.
  A reversed-rows test (s4) guards every "this can't matter". #79's radix sort stays: `Span.Sort` allocates or takes
  about 6 times as long, and a search found no library clearly better for 32-byte structs by a 64-bit key, none of them
  measured here. Set aside: every pass sorting (#79 as first built: up to 7 scans
  a tick, and sorts nothing depended on); hooks that ignore order, amounts summed then clamped once and a `remove`
  beating an `add` (no hook ever sorts, and a designer could predict it, but it changes decisions 250 and 347, so it can
  come later as its own decision); and storage that would remove the need: rows kept sorted in each table (several
  tables still give `4, 5, 6, 1, 2, 3`), one array by `SimId` outside Flecs (rewrites the stats core, with holes for
  good, since a `SimId` is never reused), Flecs' `order_by` (it hides the sort, not measured), events in a bitmap by
  `SimId` (15,625 words to scan per gauge at 1M units, even for 2 events).
  Built in s3d: a stream made with `AddSorted` (`ZoneChanged` by its unit, `EffectApplied` by its unit, a type's 0 first)
  keeps where each pass is, `EndPass` after `Merge`, a pass that published nothing noting nothing. `EventReader.Read`
  sorts every pass not yet sorted, each on its own, in place, once for every reader; a save's `Rows` sorts a copy, so a
  capture or a checksum changes nothing and counts no sort. `EffectsSystem` reads the passes as published
  (`ReadPasses`), keeps the events a hook answers, and sorts each pass's run by `SimId` only when a kept event's hooks
  aim at something shared: `HookSet.AimsAtShared`, any of its effects with a scope other than the unit itself, known at
  build. A declared event is kept the same way, by its subject's `SimId`, a type's subject always counting as shared,
  since what it does reaches its units; a game's reader of it still sees its game's order. What it publishes is one pass
  of `EffectApplied`. The claim that a hook on the unit itself needs no order holds in the code: `AddTo` reads and clamps
  only that unit's stat, a traits' effect is noted and `Settle` writes only that unit's bits and stacks (`StackCounts`
  reads the unit's own pairs), and a draw is keyed by the unit's `SimId` and the tick (decision 340), so the only thing
  shared is what a scope names. Pass by pass is what #79 gave: `One_pass_fires_before_the_next_whatever_their_SimIds`
  pins it. Measured at 1M units, a whole tick's median, one scenario a process, `zone-order ... Holes`, two or three runs
  each: with nothing answering, no scan and no sort, and the tick the same as with `EndPass` taken out by hand (1 %:
  10.8 to 13.1 ms at 1 thread, 6.2 to 7.2 at 4, the two builds in turn within each other's noise; 10 %: 11.4 to 12.6 and
  7.1 to 8.4). A game reading every change: 10.4 ms and 12.1 to 12.5 at 1 thread, 6.3 to 6.7 and 7.7 to 8.0 at 4, one sort
  a tick. A hook on every change: on the unit itself, 22 to 24 ms at 1 %, 99 to 103 at 10 %, no sort; aiming at the faction,
  23 to 27 and 99 to 121, one sort a tick; with every row shuffled, 138 at 10 %. The hooks' own work is most of it, about
  1 µs a firing, which no sort changes. `run Messy/Data --ticks 2400`: 9 sorts, all `Census`'s reads, until it's a
  watcher (s4).
  Built in #88: `ReadPasses` checks that the passes it returns cover every event between its place (or the oldest kept,
  for a reader left behind) and the stream's end, with no gap, a few comparisons a pass; an event published with no
  `EndPass`, which the effects pass would skip with no hook firing, throws instead, faulting the sim as a bug in a tick
  does. A load notes no pass (s4b), so a reader of passes behind its stream's end would throw on the next tick. A real
  save never has one, and the continuation tests load at several ticks and tick on, but a forged header could, so the
  load refuses it as `HeaderCorrupt`, the sim freed. What reads passes is known from the build, never the file: its
  system makes it with `SimEvents.PassesReader` (`EffectsSystem`'s reader of `ZoneChanged`), and `ReadPasses` refuses
  a reader made otherwise, so a reader of passes can't miss the check.
  `A_stream_nobody_reads_sorts_nothing_with_rows_out_of_order` now counts the zone events published after the rows went
  out of order, through a watcher, which sorts nothing, so a run publishing none fails it.
- **A reporter watches, and is no part of a save** (decided 2026-11-09, decision 406; s4 Q2; on decision 388). `run`
  added its `Census` as a system, so a real save held `Messy.Cli.RunCommand+Census of Loum::Core::ZoneChanged: seen 42`:
  a test or a Godot build without it couldn't load that file, and the checksum differed with and without a reporter.
  `sim.Watch(setup => new Census(...))` runs after the tick's systems, read-only, with no random stream and no
  publishing. It's in no save and no checksum, and after a load its readers start from there. Set aside: every build
  adding the same reporters (a headless tool would carry Godot's) and ignoring saved readers with no match (a real
  system removed by mistake would look the same). Decision 417 makes read-only something the compiler keeps.
  Built in s4a (`Watchers.cs`): `sim.Watch(setup => new Census(...))` takes an `IWatcher`, whose `Watch(in Tick)` runs
  after Loum's systems, once the tick is whole, so a watcher that throws leaves the tick whole and the sim unfaulted.
  Its `WatchSetup` has a read-only view of the world (decision 417), the data's keys, gauges, companions' names and
  effects' texts, and `Events<T>()`, but no stream and no publisher. Its `WatchReader<T>` is in no list a save or checksum walks, and reads as published,
  so no sort is counted for it; `ReadSorted()` gives a system's order from a copy of its own, for a report people read,
  the stream left as it was. A watcher can be added at any tick, and it's no system, so LOUM2003 doesn't hold it. `run`'s
  `Census` watches: its row after each tick is written by the watcher of that tick, the start's row before the first,
  and the loop runs the ticks asked for, not one more. A save at 600 no longer lists its stream or its three readers,
  and `run`'s output is byte for byte what it was, with and without `--events`, `--unit`, `--template` and 4 threads.
  Built in #90: LOUM2006 runs in every project outside `Loum/`, `Messy/Cli` among them, where `run`'s `Census` is
  written, the one Loum analyzer on there (decision 417's note).
  Built in m1: `run --move`'s `Walkers` watcher prints each walker's position after each of the census's rows, each
  arrival and each rejected order; a run without `--move` prints what it did.
- **A load checks itself** (decided 2026-11-09, decision 407; s4 Q3; on decision 384). A load where build and data match
  recomputes `Sim.Checksum()` and compares it with the file's: 8 to 37 ms at 1M units. A mismatch is a refusal, with no
  sim. A bug that restored unit 12's `StatValue` as 300 instead of 500 passes the file's hash, the file being fine, and
  this catches it. After a data edit (s5a) values differ on purpose, so it's skipped. Set aside: tests only (what the
  test data doesn't reach hits players silently) and a flag (players never have it on).
  Built in s4a: `Sim.Checksum()` is public; the load that compares it is s4b's.
  Built in s4b: a load compares it after its rebuild, `ValuesMismatch` when it differs, the sim disposed. It refused the
  first measure of a load at 1M units, which held remainders no play reaches (decision 401's s4b note).
  Built in s5a1: a tolerant load skips it when the build or the data differs, and compares it when both are the same.
  Built in s5a2 (#96): a `Dev` load the same, a reload on the same data being a strict load (decision 422's note).
- **A save too big for the machine is refused before anything is built** (decided 2026-11-09, decision 408; s4 Q4;
  settles decision 401's "bounding that is s4's"). A 17 KB file can claim 2 billion units, all zeros, which is valid
  compressed data: about 1.5 TB at Messy's 737 bytes a unit. A load compares what the save's rows would need with the
  machine's memory, and refuses with `TooLarge` at once; `save dump` gets the same check. A real save too big for the
  machine gets the same clear refusal. A forged file asking for 20 GB on a 30 GB machine still passes and really uses
  it. Set aside: a fixed limit (arbitrary for any game, and no protection on a small machine) and leaving it (a crafted
  file crashing the game, since running out of memory inside Flecs isn't a refusal).
  Built in s4a: `SaveFile.CheckSize()`, from the header alone, sums every block's raw size, columns, sparse targets,
  holders and values, and events, and compares it with `GC.GetGCMemoryInfo().TotalAvailableMemoryBytes`, the machine's
  memory or a container's or a heap's limit: `SaveRefusal.TooLarge`. That sum is the least a load needs, the rows' own
  bytes; a load builds more around them (737 against 136 bytes a unit at 1M), which s4b may count. `save dump` asks it
  first, before the checksum is read: a file of a few tens of kilobytes saying 2 TB of events is refused with nothing printed.
  Running out of memory reading a save, its header's lists, a block, or a dump's own lines or an output kept in memory, is
  `TooLarge` too: the machine lacks it, so the file isn't blamed as `Unreadable`.
  Built in s4b: a load asks `CheckSize()` once the file's hash, build and data are checked, before any world is made
  (`A_save_of_terabytes_is_refused_as_too_large_with_nothing_built` counts the worlds made on its thread), and running
  out of memory on the way is `TooLarge` too. It compares the rows' own bytes, as `save dump` does: the loaded sim
  takes about 5 times that (+690 to +774 MB for 136 MB of rows at 1M units), which it doesn't count. Decision 419
  makes a load count it, from each template.
- **A per-row draw is keyed, and a plain draw in a query's loop doesn't compile** (decided 2026-11-09, decision 409; s4
  Q5; on decisions 62 and 402). `foreach (ref var nest in chunk.Nest) if (_random.Chance(10)) nest.Eggs++;` depends on
  row order: with rows `[1, 5, 3, 4]`, then `[1, 3, 4, 5]` after a load, nest 3 gets the roll nest 5 had. `if
  (_random.For(unit, tick).Chance(10)) nest.Eggs++;` needs no sort, and works in any row order and on any worker, as
  Loum's own hooks already draw (decision 340). A plain draw inside a query's loop is a compile error. Set aside: a keyed
  draw with no error (the continuation test catches a mistake only if its scenario reaches it) and neither (every game
  sorting by hand, the natural code a silent bug). Decision 418 adds the draw's purpose, and pairs.
  Built in s4a: `SimRandom.For(unit, tick, purpose)` gives a `KeyedRandom` (decision 418 has its key), a `ref struct`
  holding its words itself, so it allocates nothing, and moves the stream nowhere. `Next`, `NextUInt`, `Range` and
  `Chance` as a stream has, unbiased past 2^32 too (an effect's range past 2^32 sim units took a modulo before; no
  stat's range is that wide). LOUM2004 refuses a `SimRandom` draw in a `foreach` over a query's chunks, nested loops,
  lambdas and local functions among it, a nested chunk loop reporting its own. The test game's `Nesting` drew in `SimId`
  order: it copied every nest's `SimId` into a buffer, sorted it, drew one roll each in that order, then looked each
  row's up by binary search. It now draws `_random.For(ids[row], tick, Lay).Chance(10)` in its row, with no buffer: its
  stream moves only for hatches, so its saved position and its nests' eggs changed in the dump snapshots.
  `EventOrderTests` still holds one future for every row order at 1 and 4 threads.
- **A game asks whether a reference is alive** (decided 2026-11-09, decision 410; s4 Q6; settles decision 400's open
  point). Flecs removes a pair when its target dies, so `(Grudge, wolf 7)` goes by itself, but it can't clear a plain
  `Entity` field in a struct: wolf 7 dies, and wolf 3's `Mate` still holds its handle, `Mate.IsNone` false on purpose. So
  `world.IsAlive(beast.Mate)` is public, one native call, `Entity.None` reading as not alive. A handle reads as dead until
  its id's generation comes round, after 65,536 reuses of that id (decision 400). Nothing removes a unit today, and
  `on_die` waits for its event. Set aside: each game listening for deaths and clearing its own references (one missed
  is a silent bug, and no such event exists yet) and keeping it internal until a game asks (a game couldn't write `if
  (!alive) LookForMate();`).
  Built in s4a: `World.IsAlive` is public. `loum_ecs_is_gone` refuses an id with any bit past its index and generation,
  not only a flag, so a capture refuses such a `Mate` instead of saving it as dead; Flecs keeps an index's current
  generation only, so a generation it never reached reads as gone, which no handle Loum gives out can hold.
- **The movement slice builds the whole chain first, from the request to the display** (decided 2026-11-09, decision 411; m
  Q1; on decision 374). m1: the map, positions, `mobile`, the command queue, `MoveUnit`, a straight walk, and `run` printing
  positions. m2: the snapshot and the Godot presenter, click to move, units walking straight through walls for now. m3: JPS as
  a C++ kernel and string pulling to the exact point, replacing the route inside the same step, so nothing is rewritten. m4:
  the avoidance trial, then PIBT. m5: flow fields. Save follows: what a save holds of movement, decision 414's log and its
  pending commands among it, comes once the chain works, not before. A unit's state still lives in the world (LOUM2003), so
  that should be mostly automatic. Set aside: JPS before Godot (the chain first seen at m3), Godot before any walk (still
  units drawn for a step) and one thin pass through everything (m1's search and presenter rewritten later). Decision
  420 makes m3's search JPSW, over terrain costs.
  Built in m1: the map, positions, `mobile`, the command queue, `MoveUnit`, the straight walk and `run --move`
  (decisions 374, 412, 413 and 416's notes). Measured at 1M goblins on a 2048-tile map, Release, each case in its own
  process, the tick's median over 100 ticks, two rounds: at Loum's default threads (4 here), Messy's
  systems left out 8.6 and 10.0 ms; with them and nobody walking 11.2 and 11.2; 1,000 walking 11.0 and 11.3; 100,000
  walking 13.1 and 13.0; all 1M 26.2 and 26.6. At one thread: 21.6 and 22.6; 23.2 and 23.9; 22.8 and 23.2; 24.5 and
  25.8; 36.8 and 40.0. So 1,000 walkers add nothing measurable to a tick with nobody walking, but the walk's pass,
  which reads every mobile unit's row each tick, costs 0.6 to 2.6 ms with nobody walking (decision 416's note). A tick
  running 1,000 orders took 21 to 29 ms once the JIT had settled (64 to 82 ms the first times), its pass looking each
  of the 1M rows up among the tick's orders; 100,000 orders 160 to 176 ms, 1M 596 to 755 ms, the first time.
  Built in m2 (#104): Godot shows it and a click moves a unit. `Loum.Presentation`'s `SimSession` owns the sim, steps it
  and builds the snapshot once after a frame's steps ("Reading the snapshot"'s note); `Send` stamps a game command through
  `sim.Send` as its player, `MoveUnit` the first. The kit's `SimHost` (`addons/loum_godot/`) steps it from a fixed-step
  clock at the data's 20 ticks a second, its seed set in the inspector or by `-- --seed N`; Messy's `Main.tscn` draws the
  64×64 map as coloured tiles and each unit as a disc of its faction's look color, interpolated; left click selects,
  right click sends `MoveUnit`, the camera pans and zooms. `godot-mono --headless --path . -- --smoke` sends one unit
  across through the view's click path and checks it arrives (46 ticks at seed 1), a local check while Godot isn't on
  CI. Terrains have no look in the data (the user's answer on #104): the sim knows a terrain's type, and later its
  weights; terrain visuals will come from Godot's `TileSet`, keyed by terrain type, drawn by a `TileMapLayer`, and
  "visuals come from data" holds through that resource. Until then, `TerrainColors` in `MapView.cs` is a stand-in
  table of flat colors. Set aside for m2b: generated channels and commands, the binding analyzer, the inspector, presentation
  events, Godot in CI.
  Built in #111, a debug view of routes and costs, dev builds only (`LOUM_NAMES`, so a release presenter can't depend
  on it): `SimSession.Route(unit, waypoints)` asks the game's system that implements `IRouteSource<TPoint>` (Loum.Core,
  Messy's walk), between two steps like `Send`, for a unit's waypoints from its next to its goal, each the
  `next_waypoint` the walk will ask at the one before (decision 416): a pure search, so asking writes nothing and the
  checksum holds. The presenter reaches it through `Loum.Presentation`, a `SimId` from the snapshot passed untouched.
  Godot draws the selected unit's route (`RoutesView`), every walker's with F1, asked again once a tick, and with F2
  each tile's walking cost over the map, the tiles a walker can't cross hatched (`CostsView`).
  Built in m2b (#116): the Godot map is 2:1 isometric, the sim keeping its square grid. `Loum.Presentation.Isometric`
  is the one conversion between the sim and the map's pixels, for a tile W wide and H = W/2 tall: `X = (x − y) × W/2`,
  `Y = (x + y) × H/2` in tiles (from milli-tiles, `(x − y) × W / 2000`, rounded once), and back `x = (X + 2Y) / W`,
  `y = (2Y − X) / W`, floored once to milli-tiles by `Space.MilliTiles`, which now takes a double and counts a value
  within a millionth of a milli-tile below a whole one as it, so a sim point drawn and clicked back is the same
  milli-tile up to the sim's largest map. The map is a `TileMapLayer` in Godot's Diamond Down layout, cell `(x, y)` the
  sim's tile `(x, y)`, moved half a tile left so its cells' centres are the projection's (the smoke run checks it); its
  `TileSet`, `Messy/Presenter/Art/Tiles/Terrain.tres`, sets the tile size, 256×128, and `MapView.TerrainTiles` maps
  each terrain's key to an atlas source and tile: grass and dirt the first tile of the user's sheets (the dirt sheet,
  twice the size, imported at half), water and rock flat diamonds until their art comes. Units are interpolated in the
  sim's space, then projected, each a node Y-sorted by its foot; a click picks the unit whose drawn disc holds it, the
  one Godot draws in front where several do, and a unit faces the nearest of 8 screen directions to its last move
  (`Isometric.Facing`). The camera starts with the whole map in view and keeps its centre on the map's diamond. The
  routes and costs views draw every point projected.
  Built in m3b (#114), plan items 1 to 3 and 5: the searches on Loum's path workers, and what a save holds of them
  (decisions 415 and 416's notes). What a save holds of movement is each mobile unit's `Position` and `Walk`, [State]
  both, and nothing beside them: a search in flight is its unit's `Walk`, where the way on is asked from, its goal and
  the tick the answer is due, so there's no list of requests to save, and the path workers hold nothing a load needs.
  `SaveKit.Continuation` holds on a sim saved with both kinds in flight, a walker whose way on is asked and five units
  whose order's first waypoint is still to come, as saved and with its rows the other way round, at 1 and 4 threads,
  over 300 ticks; with the load made to forget what was in flight (each `Due` zeroed on its first tick), all four
  loads go apart one tick after the load. Decision 414's log and its pending commands are still not saved. String
  pulling, item 4, is built too (decision 420's note), the user having chosen how a straight segment across several
  tiles is walked and priced: a unit's pace is the tile under it, changing at the tile's edge (decision 425's note),
  so `Walk` is at version 5, its step a stretch within one tile.
- **m1's map comes from a throwaway random generator** (decided 2026-11-09, decision 412; m Q2). The camp map is to come
  from a Wave Function Collapse kernel, but "Map layout" in `GD.backlog.md` hasn't started, so movement doesn't wait for it:
  a small generator from the sim's seed, on its own `SimRandom` stream, gives each tile a terrain (`grass`, `dirt`, `water`,
  `rock`), `map: { size: 64 }` saying how big, and the kernel replaces it. A random map can't be named in a test, so a test
  sets an exact grid through an internal door, which is no word of the data. Set aside: written by hand in the data
  (exact and readable, and it would have stayed for tests) and the generator first (movement waiting for a map design).
  Built in m1 (`Messy/Game/MessyMap.cs`): `map: { size: 64 }`, 1 to 32768 tiles a side. The `Mapping` system makes it
  in its constructor from its own stream, the one named by its type, as every system's: each tile in turn 60 % grass,
  25 % dirt, 8 % water and 7 % rock. From the same stream it then places the start's mobile units, Messy's rule: the
  2 × N walkable tiles nearest the centre, by distance then row then column, shuffled, the units in `SimId` order
  taking the first N, each on its tile's centre; a map with fewer walkable tiles than units is refused. A load makes
  it again, the same map from the save's seed with no unit to place yet, then writes the save over it. It does
  nothing in a tick. `MessySystems.Add(sim, data)` adds it and the walk and returns the `MessyMap` a presenter reads
  (`Size`, `Tiles` row by row, `At(x, y)`); a test gives an exact grid through `MessySystems.Add(sim, map)`, internal.
  No save holds the terrain (#85); corrected by decision 449 (#142): a save holds the grid, and a load makes the map from
  it, a save of format 4 from the seed as above.
  Built in m3a (#109, decision 425): a tile holds its terrain's place in the data's `terrains:`, a byte, so at most
  256 terrains, and `MessyMap.Terrains` (`MessyTerrains`) gives each place its key and what crossing it costs each kind
  of movement; m1's `enum Terrain` is gone. The generator's shares are keyed by terrain key in its code
  (`MessyMap.Shares`), drawn in m1's order, so a seed's map is the one m1 made. A key the data lacks is an error of
  `check`, said once at the section's first terrain, a one-block section such as `map:` having no check of its own
  yet; the generator refuses it too, for data built without `check`. Units start on the tiles every kind of movement
  in use crosses, so any unit can take any of them.
  Built in #108: a `mobile` unit is `Position.Nowhere`, (−1, −1), until placed, where m1's stood at (0, 0), maybe on
  water. Messy's start places the units it begins with, and the walk's pass places one spawned in play on its first
  tick, as a starting unit is placed: on the centre of one of the two tiles any unit can stand on nearest the centre
  (`MessyMap.SpawnPlaces`, found in one pass), drawn by its id and the tick (`SimRandom.For`, decision 418), so the
  same at any number of threads and after a load; an order sent with it goes from there. On a map with no such tile
  it stays nowhere, its orders refused, and a load's repair leaves it to the pass. Nothing spawns in play yet:
  `SimUnits.Spawn` and `SimUnits.Delete` (`Loum.TestSupport`) are the tests' doors to a spawn and a death in play.
- **How an order combines with a unit's own goals is the game's, later** (decided 2026-11-09, decision 413; m Q3; leaves
  decision 374's point open). A goblin is `starving`, assigned to chop wood, and the player clicks across the map: whether
  the click wins is a gameplay decision for when goals exist, and it isn't Loum's. m1 has no goals, so a unit sent walks
  until it arrives. Nothing records who asked: a field added then loads like any other (decision 376).
  Built in m1: nothing weighs an order; a unit sent walks until it stands on its goal, or another order replaces it.
- **A save holds the whole command log since tick 0** (decided 2026-11-09, decision 414; m Q4; on decisions 374 and 386). A
  click at tick 600 is stamped for tick 601, and a save between them holds that pending command, as it holds events.
  Commands run first in the tick, in (tick, player, sequence) order, then the systems. Each one run joins the log, so one
  file reproduces the whole game: the seed, the start and the log replay on the same build and data, and the end must
  match the save's checksum. A bug report is one file. Loading an older save brings that save's own history. It grows
  with every command, about 32 bytes each before compression (estimated). The checksum skips it, since two sims in one
  state can hold different logs (decision 402). Commands since the last save are lost in a crash: accepted. Set aside:
  a watcher writing a file beside the saves (the save stays state only, but a bug report is two files that can part) and
  only in memory (a crash loses it all).
  Built in m1: not yet. A save holds no command sent and not yet run, nor the players' sequence numbers: a save taken
  between a `Send` and its tick loses the command, and a load counts each player's sequence from 1 again.
  Built in #108: each player's next sequence number is sim state. A save holds it (`SaveSequenceEntry`, by player, in
  the header, file format 3), the checksum covers it as it covers the readers' places (two sims alike but for it
  would reject a command differently), and a load stamps on from where the save left off, a player new to it from 1:
  so a `CommandRejected` after a load names the sequence the run that never saved would, and a presenter pairing by
  (player, sequence) pairs it with the right order. A save taken between a `Send` and its tick still loses the
  command, its sequence number taken all the same. The log and its replay are still to come.
- **A path is computed on dedicated workers, across ticks, and delivered exactly k ticks later** (decided 2026-11-09,
  decision 415; m Q6; settles the open point in "Space and the map"). A request made on tick t is delivered on tick t + k,
  whatever the machine: k = 2 is 100 ms after a click at 20 ticks a second. A search that hasn't finished by then makes
  that tick wait, so a result never depends on thread timing. Workers search a copy of the grid, one per map change, never
  Flecs. A mass order of 1,000 units spreads over the workers instead of landing in one tick. k is m3's to set, with a
  measure. What's in flight comes with movement's save (decision 411). Set aside: inside the tick on the worker pool
  (the same tick, nothing pending and the simplest, but each mass order is a heavier tick, and large maps would move
  later) and a budget per tick (a bound on the tick, but a waiting list, and units standing still on a mass order).
  Built in m3b (#114). `PathSearches` (Loum.Core), which `SystemSetup.PathSearches()` gives one system of the sim:
  `Ask(due, unit, grid, from, goal)` on one tick, `Deliver(tick)` first in the system's tick, then `Answer(unit, grid,
  from, goal)`. Its workers are threads of their own, `Loum path worker N`, beside the pool the passes split over, so
  they search while a tick's passes run and between ticks: how many is a setting of the sim's, `pathWorkers` on
  `Sim`'s and `Sim.Load`'s constructors beside `threads` (`--path-workers` on the command line), 1 unless said
  (`Sim.DefaultPathWorkers`), whatever the threads, a sim of one thread included; 0 runs each search on the sim's
  thread when its answers are due, 63 at most (with the sim's thread, a grid's 64 searches at once); started at the
  first request. They search the path grid, which is the copy the decision asks for: made from the
  map's costs when its system is, and never changed, the map being read-only, so no other copy is made yet. A worker
  reads its grid and nothing else of the sim. `loum_path_grid_new` takes how many searches of a grid run at once
  (`searches`, the path workers and the sim's thread; ABI 29), each on a state of its own, a call waiting when every
  one is taken (decision 420's note).
  What keeps a tick the same on every machine: an answer is `PathGrid.NextTurns`, the route's next turns, eight at
  most (`PathSearches.MostTurns`, 32 bytes a request: on open ground a route has two or three, so it comes whole;
  across mixed terrain a line that replaces more than a few seldom costs no more, and the next answer pulls on from
  the turn reached), a pure function of the grid and two tiles, and the tick it's taken on is state, its unit's
  `Walk.Due`, the tick asked and k more (decision 416's note). On that tick `Deliver` searches itself what no worker began, waits for what one did, and keeps the tick's
  answers by unit, then in the order asked; each unit then takes its own in the walk's pass and writes its own row
  only, so neither the order the searches end in nor the rows' own can show. The service holds no state of the sim's:
  `Answer` searches, on the sim's thread, a request it was never asked, the same tile, which is all a load relies
  on. What a search throws is told on the tick its request is due, whichever thread ran it and whenever. Tests: a
  worker holding its search until the tick waits for it (`HoldWorkers`, a test's door), a tick's answers in order
  though the first asked end last, sims alike tick by tick at 1 and 4 threads and with their workers held, the
  continuation with its rows reversed (decision 411's note), and a tick with requests and answers allocating nothing
  at 1 and 4 threads, and at 4 with the workers held, so the ticks measured do wait for them. The tests run with dynamic PGO off (`TieredPGO`, in the two test projects): on .NET 10 its
  instrumented tier costs every thread then on a native call 112 managed bytes, once, about a fifth and a third of
  a second into a process that searches without pause, which is no tick's allocation but failed the test whenever
  it landed among its ticks; with it off, 3,000 such ticks allocate on the first two only, as the lists grow
  (built in 2026-11-11, #120: tiered compilation off altogether in the test projects, and the bytes traced to
  .NET binding an import again for its optimised code, decision 49's note).
  And nothing on a tick's path takes a `System.Threading.Lock` or waits on an event: the requests are under a spin
  lock, and the tick spins, its turn given away, while a worker ends a search it waits for, one search a worker at
  most since the sim's thread takes the rest itself. A `Lock` there made its wait event the first time a thread had
  to block for it, 280 managed bytes in a tick of the coverage build, where the lock is held longer (measured alone:
  552 bytes the first time in a process, 64 for a semaphore's first wait, and none for a `Monitor`, a spin lock or a
  spin wait; on .NET 11 a `Monitor` makes its lock and wait event the first time a thread must sleep for it, decision
  476). The sim's thread can still give way in two places, neither allocating: the spin lock's own back-off
  when a worker is put aside while it holds it, and the wake a request sends a worker through (`Wakes`, a spin then
  an OS semaphore, decision 476). Only a worker with nothing to search sleeps, on that wake, as the pool's do.
  An order's route being k ticks away, whether one exists is known at once: `PathGrid.Reaches`, the areas straight
  steps join (a diagonal step needs the two tiles beside it, so it joins no more than they do), worked out when the
  grid is made, 4 bytes a tile; so an order no route answers is still refused the tick it runs (decision 374), the
  unit going on as it was. k is `Walking.SearchDelay`, 2 ticks, the user's choice on the measures (decision 416's
  note).
  A mass order, 1,000 units sent to one point on one tick, eight times, 60 ticks apart, measured as decision 416's
  note measures: on 64×64 the searches are 47 to 48 ms on one thread and 15 to 17 on four with ticks back to back,
  all in the tick they're due; at 20 ticks a second the workers have done them before it at k = 1, 2 and 3, and
  that tick takes 0.13 to 0.19 ms, the order's own 0.27 to 0.46 at the median and 3.4 to 4.8 at most. On 256×256
  they're 0.68 to 0.73 s on one thread and 0.21 to 0.23 s on four, more than k ticks hold: at 20 ticks a second the
  tick they're due waits 167 to 191 ms at k = 1, 132 to 139 at 2 and 84 to 92 at 3. So the order spreads over the
  workers, and on a large map still lands on one tick: accepted until m5, flow fields being what many units sharing
  a goal wait for (the user's answer on #114).
  Built in (2026-11-11, #119): `PathSearches.UnaskedAnswers` counts the answers searched on the sim's thread for a
  request never asked, which `Answer` gives silently: a load's first tick's, one for each unit whose answer is due on
  that very tick, and nothing else's, a system that forgot to ask being deterministic all the same. Messy's search and
  allocation tests assert 0 (`SimColumns.UnaskedAnswers`), its save tests exactly the units due on a load's first tick
  and none after; and a save taken at 3 path workers loads at 0 and at 5, each ticking the checksum of the sim played
  on, the setting being no part of a save.
- **A walking unit holds its goal and next waypoint, and searches again at each one** (decided 2026-11-09, decision 416; m
  Q7; on decision 415). One plain component, 16 bytes a walker, with no route to go stale, so a tree cut changes the route at
  the next waypoint; the unit also checks its next tile. With decision 415, a unit asks k ticks before it reaches a
  waypoint, from that waypoint, so it doesn't pause at each corner, and waits there if the answer is late. The search is one
  pure function, `next_waypoint(grid, from, goal)`, so JPS+, flow fields, hierarchical search and remembered answers can come
  behind it without touching a unit. A remembered answer must be exact, keyed on `(tile, goal)`: reusing the rest of a
  route could differ from a fresh search of equal length, and a cold cache after a load would diverge. Measured with plain
  A*, a stand-in until m3 (one thread, busy machine): a search takes 10.5 µs on 64×64 with 10 % rock, 24 µs with 25 %, 144
  and 343 µs on 256×256. So, by calculation, 1,000 units all walking search for at most about 0.4 and 1.5 ms a tick on 64×64,
  and 4.5 and 18 ms on 256×256. m3 measures it with JPS, and stops and reports past 2 ms a tick at 1,000 walkers on 64×64.
  Set aside: a fixed list of 16 waypoints (about 16 times fewer searches on a long route, but a stale route, and a fixed
  buffer to allow; it stays a contained change if the cost asks for it) and lists of any length per entity (a new storage
  primitive before anything but paths needs it). Decision 420 makes the search JPSW, over terrain costs.
  Built in m1: `Walk { Goal, Next, Left }` on every `mobile` unit, `Position` beside it, both `[State]`, and Next the
  goal until m3. `Left` is 4 bytes more than this decision counts, 20 a walker: the milli-tiles left to `Next`, its
  distance rounded when the unit set off, less the speed each tick. The walk counts it down and puts the unit that far
  from `Next` along the line from where it stands, rounded to the nearest milli-tile, landing on `Next` once it's no
  more than the speed: so a unit arrives at the tick its distance and speed say (7,725.8 milli-tiles at 125 a tick, on
  the 62nd), where measuring the distance again each tick let each tick's rounding add up (3 milli-tiles off its
  speed after 6 ticks). A unit standing still has `Position == Next`; every mobile unit is a row of the walk's query
  each tick, walking or not (0.6 to 2.6 ms a tick at 1M units with nobody walking, decision 411's note): a game can't
  yet add or remove a component in play, which would leave the walk's query only the walkers.
  Built in m3a (#109): `Walk { Goal, Next, StepEnd, Left, Pace }`, 32 bytes: the step the unit is on, from one
  tile's centre to the next, its end, the effort left to it and the effort a milli-tile of it costs (decision 425's
  note). `Walking.NextWaypoint(from, goal, moves)` is `next_waypoint`: the two points' tiles, asked of the path grid of
  the unit's kind of movement (`PathGrid.NextWaypoint`, decision 420's note), and the answer's centre, or the goal
  point itself when the answer is the goal's tile, so the last leg ends on the exact point. A waypoint is a tile the
  search stopped at or turned on, and the walk to it one straight run of steps along a row, a column or a diagonal.
  A unit landing on a waypoint that isn't its goal asks there, inside the tick, and goes on into the next leg with
  what's left of the tick, so no turn costs it time. No route is kept, and a load asks again of the map the seed and
  the data make again (a test loads with the data alone and gets the same tiles). An order is given in the walk's
  pass, where the unit's place and kind are known: its point moved to the nearest tile its kind crosses, then its
  first waypoint asked; no route, and the order is rejected (`MoveRefusal.Unreachable`) after the pass, in the order
  it ran, the unit going on as it was. An order whose first step ends where the step the unit is on does keeps that
  step's effort left, so an order each tick loses nothing to rounding. A unit whose route is gone when it asks
  again, which only a load onto another map can do while the map never changes, stands at its waypoint. The unit
  doesn't check its next tile yet, for the same reason. A load that matches another build or other data by name
  (s5a) moves each unit standing off a map made smaller, or on a tile its kind can no longer cross, to the nearest
  point of the nearest tile it can, by the rule an order's point is moved by, where it stands; the report says it as
  one `LoadNote` per kind of movement, `Repaired`, `Component`, `Messy::Game::Position`, of the kind's key, counting
  the units moved. A unit standing where it may that walks asks its way again from there, at the new costs, as an
  order does, so no step leads it onto a tile the edit closed; it stands when no route is left. A unit whose kind
  crosses no tile of the map stands where it is, uncounted, and its orders are refused `NoWalkableTile`, as before.
  Loum calls the game's systems for the repair through `ILoadRepair`, after the save is written over the sim and
  before its derived columns, on a matching load only, never on a load of the same, whose checksum must hold; what a
  repair throws comes out of the load as the game's bug, never as a forged file. `Walk` is at version 2, its `Left`
  effort where m1's was milli-tiles, so a save of an earlier build is refused (decision 421). Measured (decision
  420's note): at 1,000 walkers on the generator's 64×64 map, where a waypoint comes at nearly every tile, 95
  searches a tick and 1.9 ms a tick at the median, 2.5 at the 95th percentile: past 2 ms on 41 to 43 % of the ticks.
  Built in #112: `Walk { Goal, Next, StepStart, StepEnd, Left, Effort }`, 40 bytes, at version 3, so a save of m3a is
  refused (decision 421): the step's two ends, the step's effort and what's left of it, `Pace` gone (decision 425's
  note). A new order lets a unit part-way through a step walk it out, at its effort, and asks its first waypoint from
  the step's end, not from where it stands; then it follows the new route from there. A refused order leaves the step
  as it was. So the same order given each tick, as a player clicking again does, lands the unit on each tile's centre
  at the tick one order does: across a change from grass to dirt, 76 ticks either way where it took 80 clicked each
  tick, from dirt to grass 68 where it took 64, and at a turn 219 where it took 218. A unit at a step's very start,
  its tick spent landing on a centre and none of the next step walked, sets off from there. A step the search no
  longer takes, onto a tile the unit's kind can't cross or a diagonal past one, isn't walked out either: it sets off
  from where it stands. Only a load onto another map can leave such a step (a strict load of the same data writes the
  save as it is, and a unit on a closed tile stays there). The load's repair does the same as an order, keeping a step
  part-way walked that the search still takes, so a tolerant load keeps the tick a unit arrives on, past a tile's
  boundary on a step onto dirt too. The walk's effort is the search's scale (`PathGrid.Straight` and
  `PathGrid.Diagonal`), not numbers of its own. The repair asks one search for each walker on the load's thread: about
  17 µs each on 64×64, so some 17 ms at 1,000 walkers and about 17 s at a million, by calculation. Two kinds of
  movement repaired in one load are two report lines, each with its own count. `ILoadRepair` says its contract: a
  repair changes values of the units the load made, spawns or despawns none, and reads no [Derived] column, which is
  stale until every repair has run. Measured again as m3a was (decision 420's note), each case its own process under a
  5 GB cap, two rounds, m3a's walk and this one alternating: 1,000 walkers on 64×64, 95 searches a tick, a tick of
  1.90 to 1.96 ms at the median where m3a's took 1.90 to 1.95 the same hour, 2.5 to 2.7 at the 95th percentile for
  both, 38 to 46 % of the ticks past 2 ms for both; 0.09 with nobody walking. The same at one thread and at four.
  Built in m3b (#114): `Walk { Goal, Next, StepStart, StepEnd, Left, Effort, Due }`, 48 bytes, at version 5, so a
  save of #112 is refused (decision 421): `Due` is new, and a step is a stretch within one tile (decision 425's
  note). `Next` is the furthest turn of the route the unit walks straight to at no more effort (decision 420's
  note), or the goal. `Due` is the tick the waypoint after `Next`, on the way to `Goal`, is due, 0 when nothing is
  asked; while it's set, `Next` is also the point the way on was asked from, where the unit waits for it. A unit asks k ticks before it reaches its waypoint: at the end of the first tick on which the effort left
  to `Next`, the step it's on and those after it, is no more than k ticks' worth, so the answer is due on the tick it
  arrives, and it goes on into the next leg with what's left of that tick. A leg shorter than k ticks is asked as the
  unit sets off on it, and it waits on the waypoint for the rest of the k ticks; a leg walked within a tick is asked
  on the waypoint. By test at k = 1, 2, 3 and 5, a route of four turns through the zigzag's walls arrives k ticks,
  once, after the tick its lines' effort says.
  An order is looked at once its unit's tick is walked. The unit walks out the step it's on, as #112 has it, and asks
  from its end, or from where it stands; the answer comes k ticks after the order ran, and the unit waits there if it
  gets there first. So a unit standing sets off k ticks after its order. An order to where the unit is going already
  asks nothing again, so the same order given each tick still arrives when one does. An order to another point
  replaces what the unit had asked and is due on the same tick (the user's answer on #114): the new search replaces
  the old, so a unit ordered to a new point every tick still sets off k ticks after the first, for whichever point
  was last ordered, and keeps moving, each answer taken on the tick it's due before that tick's order is looked at;
  the old search still runs to its tick and is dropped unused. A unit at the very start of a step, its tick spent
  landing there, walks the step out and asks from its end, as one mid-step does (the user's answer on #114; #112 had
  it wait where it stood). The debug view's route (#111) of a unit waiting begins with the point it waits on.
  A load asks again, on its first tick, what its units have in flight, and each is answered on its tick (decision
  411's note). A `Due` no build writes, gone by or further off than k ticks, is asked again, where it would have left
  its unit standing for good. A load across a data edit (the repair) leaves what a unit asked as it is when it's
  still asked from the same point, and has it asked again in time when its waypoint changed.
  Measured, Release, each case its own process under a 5 GB cap, 1,000 ticks after a warm-up of 4 seconds and 300
  ticks at least, two rounds, and a third once the requests were under their spin lock (decision 415's note), its
  figures within the first two's or widening them a little: 1,000 walkers at 2.5 tiles a second (500 skeletons and 500 goblins) on the generator's
  map, each sent to another tile the tick after it arrives, 94 to 96 searches a tick, as m3a measured. On 64×64, with
  every search on the sim's thread as before m3b (one thread), a tick takes 1.80 ms at the median, 2.27 at the 95th
  percentile and 2.76 at most, 23 to 25 % of the ticks past 2 ms (#112 had 1.90 to 1.96 at the median). At four threads
  with ticks back to back, the workers given no time between two, 0.58 to 0.68 ms at the median, 0.76 to 0.87 at the
  95th percentile and 0.95 to 1.05 at most, whatever k: no tick past 2 ms, against 0.04 with nobody walking. At the
  game's 20 ticks a second, 0.24 to 0.30 ms at the median and 0.39 to 0.46 at the 95th percentile at k = 1, 2 and 3,
  every search a worker's and done before its tick, no tick waiting, against 0.06 with nobody walking (a core that
  slept 50 ms runs its tick slower than one kept busy; one tick in a thousand takes 5 to 6 ms in every such run,
  with nobody walking too). So this decision's 2 ms holds on 64×64. On 256×256, 16.5 ms on one thread; back to back
  at four threads 6.7 to 7.1, three workers and the sim's thread searching the whole time, whatever k; at 20 ticks a
  second 0.29 ms and no tick waiting, at any k.
  A frame that runs two ticks back to back, then waits their 100 ms out, as game speed ×2 does, or a
  tick caught up (one round): at k = 1 the second tick waits for what the first asked, 0.42 to 0.43 ms at the median on 64×64
  and 3.2 to 3.5 ms on 256×256, where half the ticks pass 2 ms; at k = 2 and 3 no tick waits, 0.09 to 0.11 ms at the median
  and 0.33 to 0.36 at the 95th percentile on either map. A frame of three: at k = 1, 0.53 and 4.9 ms, two ticks in
  three past 2 ms on 256×256; at k = 2 one tick in three waits, past 2 ms on 256×256 (8.8 ms at the 95th
  percentile); at k = 3 none does (0.07 to 0.08 ms, 0.39 to 0.40 at the 95th percentile). So no tick waits while k
  is at least the ticks a frame runs.
  k = 2, the user's choice: 1 is enough while a frame runs one tick, 2 also covers a frame of two and is the 100 ms
  decision 415 names, 3 covers game speed ×3 at 50 ms more on every order; each tick of k costs that much later a unit
  sets off, and a wait on a waypoint for a unit that walks a leg in fewer ticks than k.
  Measured again with string pulling (decision 420's note) and the path workers a setting (decision 415's note), the
  same way, one round, k = 2: the open stretches come whole, so the 1,000 walkers ask 32 searches a tick where they
  asked 95. On 64×64 back to back, 0.76 ms at the median with every search on the sim's thread (no worker), 0.43 with
  the default of one worker, 0.16 with 31, the cores less one; at 20 ticks a second 0.14 with one worker and 0.18
  with 31, every search a worker's, no tick waiting, on 256×256 too (0.13 and 0.21). Back to back on 256×256, 6.5 ms
  with no worker, 6.8 with one, which the tick waits for, 1.4 with 31, a third of the ticks still past 2 ms. A mass
  order of 1,000 at 20 ticks a second: 0.6 ms on the due tick on 64×64 at one worker as at 31; on 256×256 it waits 295
  ms at one worker and 0.7 ms at 31 (its order's tick 0.6).
  Built in #108, the user's choice: a click on a blocked tile goes to the walkable tile nearest the clicked point, not
  the clicked tile. `MessyMap.Reachable` measures from the point, in milli-tiles, to the nearest point of each tile
  the unit's kind crosses, ties to the lower row then the lower column, and gives that nearest point; so a click at
  x = 10.999 on blocked tile 10 goes to tile 11, a milli-tile away, where m1, measuring in tiles from the clicked tile,
  sent it to tile 9. Its rings stop once a ring's nearest possible point is past the best found. A load's repair moves
  a unit standing where it may no longer by the same rule.
  Built in (2026-11-11, #119), from #118's review: a step the sim never writes, which only a file no build wrote or a
  load onto another map can hold, is let go by the walk's tick (`Stepping`: off the map, more left than the whole, or
  through a tile its kind can't cross), the unit standing where it is as one on a closed tile does; and a stretch
  in a tile the kind can't cross, or ending on one's edge, which `TileOf` puts on that tile, is never set as a step,
  the unit standing where the last step it could take ended, orders still reaching it, where it walked through at
  the cheapest pace before. The load itself can't refuse such a `Walk`: Loum has no door for a game's
  system to refuse a load (`ILoadRepair` runs on a matching load alone, and what it throws is the game's bug), so
  that's a decision to come. The way on from a step's end, a point on its tile's edge, is asked from the tile
  `TileOf` floors it onto: heading −x or −y that's the tile the unit is leaving, at worst one needless turn, which
  the pull mostly takes out; asking from the tile entered would need the step's direction when the answer is
  taken, which a unit waiting on the point no longer holds, so it stays. The mid-step take (an answer due before the
  step ends, taken then, the unit going straight on from the stretch's end) has its own test, as does a route of more
  turns than an answer carries walked to its end.
- **A watcher sees the world through a read-only view** (decided 2026-11-09, decision 417; s4a's review; on decision 406).
  Decision 406 says read-only, but s4a handed a watcher the whole `World`: a watcher building `[Write<StatValue>] partial
  struct Q;` and running `q.Value[0].X++` changes stats, and the checksum then differs with and without that watcher, with
  nothing in a save or a replay to say why. A watcher gets a read-only view instead: a query with no write term builds from
  it, and so do `IsAlive` and its event readers. A write query, a call that changes the world, or `Dispose` doesn't compile,
  in a helper the watcher calls too. Set aside: an analyzer refusing writes inside a watcher (cheaper, but a helper it
  calls escapes) and the doc comment alone (nothing stops it, and a test catches it only by luck).
  Built in s4a (`WorldView.cs`): `WatchSetup.View` is a `WorldView`, whose only member is `IsAlive`; its world is
  internal. The query generator writes `Build(WorldView view, ...)` beside `Build(World world, ...)` only for a query
  with no write term, a tag term read, so `NeedsQuery.Build(view)` for a `[Write<...>]` query is CS1503, and `Dispose` or
  `view.World` is CS1061 (`WorldViewTests`, compiling against this assembly's generated queries). Generated read terms
  read through `Chunk.ReadField<T>`, a `ReadOnlySpan<T>`. The door generated code builds through,
  `QueryRegistration.Start(view)`, is public, hidden from completion, so hand-written code can reach it: there, a term
  that writes throws as it's added, and a chunk of a query built from a view throws on `Field<T>` and `Stat`, its
  writable spans, so nothing hands a watcher memory to write to. `WatchTests` checks a sim with a watcher building a
  query gives the same checksum every tick and the same save's readers and streams as one without.
  Built in #90: LOUM2006 refuses the door written by hand in every project outside `Loum/` too, a game's tools and
  tests among them, with `LOUM2001` to `LOUM2005` off there (`Directory.Build.targets`): a hand-written
  `QueryRegistration.Start(setup.View)` in `Messy/Cli` fails its build. A `World` a system's factory took and handed to
  a watcher on purpose is plain C# no compiler stops (CSharpRules D3); at run time, while `Sim.Watch` runs a factory and
  while the tick's watchers watch, the world refuses `QueryRegistration.Start(World)`, and a loop over or a `Dispose` of
  a query not built from a view, one flag read a loop, so such a watcher throws, at once or on its tick, the tick left whole. No query of
  the whole world runs then otherwise: a system's runs inside the tick, Loum's own behind the sim's claim.
- **A keyed draw names its purpose, and a pair is keyed by both** (decided 2026-11-09, decision 418; s4a's review; on
  decision 409). A system has one random stream, and s4a's `For(unit, tick)` took nothing more. A system laying eggs with
  `For(u, t).Chance(10)` and hatching them with `For(u, t).Chance(10)` read the same word twice, so a unit laid and hatched
  together or not at all. In an attacker × target loop, `For(target, t)` gave every attacker the same roll. A draw now
  names its purpose, a value the system declares once, and LOUM2004 requires one: `_random.For(unit, tick, Draws.Lay)`. A
  pair is keyed by both: `_random.For(attacker, tick, Draws.Hit).And(target)`, the same roll in any row order. A key also
  has room for as many words as its draws need. s4a's 64 words threw past the last, and since a draw refuses a word now
  and then, 64 `Chance` draws in one row would fault the sim about 1.4 times a tick at 1M units (by calculation). That
  moves where effects read their words, so Messy's random outcomes change once. Set aside: several named streams per
  system (`setup.Random("lay")`: two loops fixed, but a pair needing an overload of its own) and one key per unit and tick
  (two loops couldn't share it, and a pair couldn't be drawn without depending on row order).
  Built in s4a: `DrawPurpose.Of("lay")`, a name's FNV-1a key, declared in a `static readonly` or `readonly` field;
  `_random.For(unit, tick, Lay)` and `.And(other)`, which pairs once (a third unit throws) and refuses `default`. A key
  is no hash of its parts: the seed, the system's stream (an effect's line), the purpose and the other unit each fill a
  quarter of ChaCha8's key through SplitMix64's finalizer, a bijection, and the unit fills its nonce, so two keys that
  differ in any part differ in ChaCha's input and share no word. What can still meet: two purpose names of one system,
  or a system's stream and an effect line, hashing alike, once in 2^64 for a pair of names; and effects' purposes, 1 for
  a unit's firing and 2 for a type's, against a name hashing to either, as rare. The counter is the tick above 24 bits
  and the block below: 268 million words a key a tick, which no tick reaches (reading past them would read the next
  tick's), for 2^40 ticks, 1,700 years at 20 a second. A key never throws for words. `default` or `new KeyedRandom()`
  throws on its first draw, its key all zeros. Effects draw on the same layout, so their words moved; in Messy no
  effect that fires in `run`'s scenarios draws a chance or a range, and `run`'s output is unchanged, and in the test
  game `Nesting`'s eggs changed in one dump snapshot. A `KeyedRandom` is passed only by `ref`: LOUM2005 refuses a
  parameter by value, `in` or `out`, a variable or a condition's branch set from another, and a return by value, since a
  copy draws the same words again, `ref readonly` locals among them, whose draws each run on a copy. LOUM2004 requires
  the purpose to be a `readonly` field, takes a key made anywhere in the row's loop (the outermost loop around the
  draw inside the chunk's), several draws, a rejection loop and a local function of the row taking it by `ref` with no
  loop of its own around the draw among it, and refuses a key from outside passed on by `ref`, aliased or
  ref-reassigned, or one made once a chunk that a function of the file loops over; it also follows local functions,
  methods, getters, setters, indexers, constructors and operators of the same file, each worked out once a
  compilation for each file it's seen from, never a getter only assigned or a member named in `nameof`, and refuses a
  stream's draw in any lambda,
  or as a delegate, a same-file method drawing one among it. What it can't see is listed in CSharpRules D3.
- **A load counts what the units it builds will take, from each template** (decided 2026-11-10, decision 419; s4b's
  question; on decision 408). s4b's load compared the file's rows with the machine's memory, but a loaded sim takes about
  5 times its rows: 136 MB of rows at 1M Messy units is a sim of +690 to +774 MB. So a forged file claiming between about
  a fifth of the machine and all of it passed the check, then ran Flecs out of memory, which crashes the game. A load now
  checks twice. First the rows' own bytes, before any world is made, as decision 408 has it. Then, once the sim is built
  with nothing spawned and before any unit spawns, what it will hold: each spawned group's rows times its template's size
  a unit (every column of the prefab's table, saved or derived, plus Flecs' own cost an entity, a constant Loum
  measures), each dead reference at Flecs' cost an entity, and sparse values and events at their own bytes at least.
  Past the machine's memory, that's `TooLarge`. The empty sim is the build's own size, so nothing the file says is built
  before the check. On a 30 GB machine, at Messy's 737 bytes a unit: a file claiming 44M units or more is refused, where
  the rows alone let through 237M and those from 44M on crashed. The estimate is checked against a measured load at 1M
  units. `save dump`, which builds nothing, keeps the rows' check alone. Both compare with the machine's memory, not what
  is free, so decision 408's gap stays: a file needing 28 GB passes on a 30 GB machine whose other programs use 10.
  Set aside: the rows' bytes alone (the crash above) and the rows' bytes times a measured factor (5 for Messy today, but
  arbitrary for any game: too strict where a unit is mostly saved, crashing again where it's mostly derived).
  Built in #92: the loader's `Room()` runs once the file's names and lists are read and the dead count bounded, before
  the dead handles are made and before any unit spawns. It adds each unit group's rows times its template's bytes a
  unit (`SaveLoader.UnitBytes`: the prefab's own [State], [Fixed] and [Derived] columns, a base's copied to it as it
  derived, and its `SimId`; a test checks it against what a spawned unit holds) plus every column the group lists that
  the template doesn't hold (a [State] a unit gained in play, which the load adds: else a forged file could list many on
  the cheapest template), a plain entity's listed columns, Flecs' cost an entity for each and for each dead reference, and the sparse values' and events' raw bytes; a sum past a long is `TooLarge`
  too. Flecs' cost is `SaveLoader.FlecsEntityBytes`, 35 bytes, measured on Flecs 4.1.6 by `Loum.Benchmarks
  entity-cost 1000000` (the save benchmark's two templates spawned 500,000 units each into a sim built empty: +594 MB
  for 589 bytes of columns a unit, 34.3 to 34.7 bytes left a unit; made and deleted, 32.7 each). At 1M units of the
  save benchmark (Release, one thread, own process), `load-peak` estimates 595 MB against +701 to +710 MB of growth
  (0.84 to 0.85) in `SimId` order, and 589 MB against +772 to +773 MB (0.76) out of it: below the measure, within 25 %.
  Built in #94: Flecs keeps a table's room when a row leaves it, so a load that spawned a group of units changed in play
  into its template's table, then moved each row to its own, took the group's room twice, which the estimate counts
  once. Measured at 1M units of the save benchmark, `load-save 1000000 false a.sav <case>` then `load-peak a.sav <case>`
  (Release, one thread, each in its own process under a cap, three runs a case, the old loader and the new on the same
  machine the same day). Every unit gaining a tag: +1,375 to +1,379 MB (the estimate 0.43 of it) and 2.22 to 2.25 s
  before; +788 to +796 MB (0.75) and 0.86 to 0.88 s now. Half of them gaining it: +1,103 to +1,105 MB, peaking at
  +1,154 to +1,157 MB (0.54), 2.54 to 2.61 s before; +789 to +790 MB (0.75), 0.87 s now. The grunts, half the units,
  losing a tag their template gives (`load-peak`'s `lost` gives it at the load): +1,081 to +1,090 MB (0.55), 1.58 to
  1.62 s before; +788 MB (0.75 to 0.76), 0.84 to 0.92 s now. No unit changed: +788 to +795 MB (0.75 to 0.76) both,
  0.99 to 1.02 s before and 0.88 to 0.92 s now. A changed group now takes what an unchanged one does, and the estimate,
  unchanged, is 0.75 to 0.76 of every case, within 25 % still (this machine measured the unchanged load at +788 MB in
  `SimId` order where #92 had +701 to +710 MB, once +700 MB in four runs). A group whose pairs or columns name a unit
  still spawns then moves (decision 397's note), and takes its room twice: so the estimate now counts the template's
  columns twice for each of its units, and leaves out of a unit's what its group lost (a [State] the template gives,
  which neither spawn makes). Measured again after that change, three runs a case: every unit gaining a tag +789 MB
  (0.75), 0.86 to 0.94 s; half of them +789 to +790 MB (0.75), 0.91 to 1.04 s; the grunts losing a tag +789 MB
  (0.75), once +703 MB (0.85), 0.94 to 0.97 s; none changed +788 to +789 MB (0.75), 0.87 to 0.88 s. One unit in two
  gaining a pair on the first unit (`named`, half a million units spawned then moved): +1,193 to +1,195 MB, estimated
  880 MB (0.74), 2.54 to 2.66 s; counted once, as before this note, it would have been about 600 MB (0.50). A group
  whose shaped spawn is refused and spawned then moved (decision 397's note) is still counted once.
  Built in s5a1: a column a tolerant load drops isn't counted in its group's rows; its blocks' raw bytes still are. An
  event kind it converts is counted at this build's row when that's wider than the file's. A [State] the template gives
  that a unit group doesn't list is counted out of its rows only when the template gave it at the save and the file can
  say it (decision 423): what it gives anew, or a column the file can't say, is kept, so it's counted.
- **Terrains have a movement cost, and m3's search is JPSW** (decided 2026-11-10, decision 420; m3's benchmark; on
  decisions 411, 412 and 416). Each terrain's cost is the data's, beside `grass`, `dirt`, `water` and `rock` (decision
  412), and the search finds the cheapest route over them with JPSW (Carlson et al., AAAI 2023), jump point search for
  weighted grids. A step costs the average of the tiles it crosses: a straight one the two tiles', a diagonal √2 times
  the four's, with no corner cutting; in integers, as the sim forbids floats, at a scale m3 picks. Measured on one
  machine with Warthog's code, on Moving AI's real game maps, every route the cheapest: Warcraft III's 512×512 maps
  take 2.1 ms a search with weighted A* and 0.50 ms with JPSW. Across Warcraft III, cities and islands, JPSW is 4.3 to
  14.5 times as fast as weighted A*, and 3.0 to 4.9 times with its jump cache emptied before each search, as on a map
  that just changed. On the small random maps behind decision 416 it gained only 1.2 to 1.5 times: its jumps go far
  only across large areas of one terrain. JPSW is ported from Warthog (MIT, © 2012 Daniel Harabor; its notice joins
  #57's) into `loum_native`, its costs made integers and its per-tile search state initialized: one route of 14,079 on
  the cities came back costlier (275.8 against 265.0), most likely from state left uninitialized. Weighted A* stays as
  the reference: a test compares every JPSW route with it, cost for cost, on the benchmark maps. String pulling
  (decision 411) straightens a route only where the straight line costs no more than the part it replaces, so a unit
  routed around a pond doesn't cut across it. m3 still measures on Messy's own maps, against decision 416's 2 ms a tick
  at 1,000 walkers on 64×64. JPSW-FL at w=1.25 (1.2 to 3.1 times faster again on five of the seven map sets, slower on
  two, routes up to 20 % longer) and flow fields (m5) can come later behind decision 416's `next_waypoint`. Set aside:
  plain JPS (no costs), weighted A* alone (4 to 15 times slower on real maps), JPSW written from the paper (slower to
  get right), Warthog as it is (floating-point costs and the uninitialized state); and for string pulling, straightening
  freely (units cutting across the water they were routed around) or not at all (8-direction zigzags).
  Decision 425 says how a terrain's cost is written: per kind of movement, and it sets the pace.
  Built in m3a (#109): `loum_path.h`, the first kernel. `loum_path_grid_new` makes a grid from one cost a tile, a
  byte, 0 for a tile nothing crosses; `loum_path_route` gives the cheapest route's tiles and its cost,
  `loum_path_next_waypoint` the first of them to walk to; a freed or made-up handle is `LOUM_BAD_GRID`. Behind them,
  `Loum/Native/src/kernels/jpsw.cpp` is the port and `path.cpp` the handles; in C#, `PathGrid` (Loum.Core), which a
  system makes with `SystemSetup.PathGrid` and the sim frees. The scale: a straight step costs its two tiles' costs
  added, times 1,000, and a diagonal its four tiles' added, times 707, so √2 is 1.414, 0.015 % under; a tile costs 1
  to 255, a route's cost is 64 bits. Taken from Warthog as it is: the cost model, a tile's successors from the
  cheapest ways across its neighbourhood, jumps through tiles whose neighbourhood is all one cost, the prospective
  cost that prunes, and the order of expansion. Changed: whole-number costs; every tile's state marked with the search
  it's of; costs a tile instead of terrain labels and a table; the jump table and the successors filled once when the
  grid is made, the grid never changing, a jump's cost worked out from its length; the turn inside a jump kept, so a
  route is straight walks; the open list breaking every tie, by the tile's place last. The file's head says the same,
  with Warthog's notice, which `THIRD_PARTY_NOTICES.md` holds too (#57's list, begun with it). A grid has state of
  its own, where "The native library" wants kernels pure functions over arrays: what a search reads, worked out
  once, and what one search writes, sized once, so a search allocates nothing; one search of a grid runs at a time,
  each grid having a lock. About 90 bytes a tile: 370 KB at 64×64, 6 MB at 256×256, 360 MB at 2,048, so `check`
  refuses a `map.size` past 2,048 (`MessyMap.MaxDataSize`), a grid for each kind of movement in use. And the walk
  calls it once a search, in its own pass, where that section has a queue drained once a tick: m3b's workers bring
  the queue (decision 415).
  The reference is `PathReference` (Loum.TestSupport), a plain weighted A* in C#. `PathGridReferenceTests` runs
  both on the benchmark's twelve grids, drawn again from its two mt19937 seeds (its counts of open and dirt tiles are
  asserted), on generated cities and regions of terrain in the manner of its real maps, which aren't ours to copy,
  and on 300 small grids: a subset of the benchmark's pairs on each test run, all 150,000 with
  `LOUM_PATH_EVERY_PAIR=1`, run once here, every route costing what the reference's does. Read from the benchmark's
  folder and never copied, Moving AI's maps gave the same: 89,898 queries on Warcraft III, the cities at five
  building costs and the islands, the 14,079 city queries among them where Warthog's doubles gave one costlier route.
  On the benchmark's grids the port expands as many tiles as Warthog's JPSW, to the tile on eleven of the twelve
  means and one apart on the last, and takes as long: 8 µs a search on 64×64 with 10 % rock and one cost, 54 to 61
  with dirt tile by tile, 0.12 to 1.1 ms on 256×256. On Moving AI's maps, run as the benchmark ran them, it expands
  exactly as many on all seven sets (2,887 a search on Warcraft III, 689 on the cities) and takes 0.49 ms a search on
  Warcraft III where Warthog took 0.50, 95 µs on the cities for 113. The rules that only prune change no route's
  cost, so `loum_native_tests` holds two counts instead (`path_tests.cpp`): on the benchmark's 64×64 grid with dirt in
  patches, its 19,985 routes, 5,139,727 tiles expanded, Warthog's 257 a search, and 7,396,463 generated, the times a
  search reached a tile, kept or not. Four of the rules move the tiles expanded when taken out; the fifth, a straight
  way dropped no longer tried from the diagonal's tiles, moves only the tiles generated. Measured on Messy, Release, each case its own process, 1,000
  ticks, two rounds alike: 1,000 walkers on the generator's 64×64 map, each sent to another tile as it arrives, are
  96 searches a tick, 17 µs each, and a tick of 1.8 ms at the median, 2.3 at the 95th percentile and 2.8 at most,
  27 to 29 % of the ticks past 2 ms, against 0.1 with nobody walking; on 256×256, 97 searches and 15.8 ms at the
  median, 30.8 at the 95th percentile. The same at one thread and at four: the walk's pass isn't split. So decision
  416's 2 ms holds at the median on 64×64, not on every tick, and not at all on 256×256: m3b's. Measured again on
  64×64 once the walk spent its effort step by step at the search's pace (decision 425's note), the same way: 95
  searches a tick, a tick of 1.92 to 1.93 ms at the median where it was 1.80, 2.50 to 2.56 at the 95th percentile,
  3.1 to 3.6 at most, and 41 to 43 % of the ticks past 2 ms; 0.08 with nobody walking.
  Built in m3b (#114): several searches of one grid at once (decision 415's note). `Held`, in `path.cpp`, keeps as
  many `Search` states as the grid is made for, a call taking one that's free and giving it back; the `Grid` is only
  read, and a state is set again before it's read, so what a search finds hangs neither on the state it ran on nor
  on what else was searching: four threads, 400 routes each, twice over, find what one alone does, and a grid freed
  while eight threads search it on two states ends each call with its route or `LOUM_BAD_GRID`, under the sanitizers
  too. A grid takes about 30 bytes a tile and 60 more a search, where the one state m3a had made it about 90, and
  `PathGrid`'s areas 4 more: at 2,048 a side, about 380 MB a kind of movement at one thread and 1.1 GB at four, where
  `check`'s cap was set for 360 MB a kind; the cap is unchanged (the user's answer): at 2,048 a side, about 650 MB
  a kind at the default of one path worker (two searches at once), 1.1 GB at four, 8.2 GB at 31 (decision 415's
  note).
  Built in m3b (#114), string pulling, the user's answers on #114: a unit's pace is the tile under it, changing at the
  tile's edge (B), so a straight segment at any angle is walked stretch by stretch, each tile's part at that tile's
  cost (decision 425's note); the answer carries the route's next turns, eight at most (decision 415's note); and the
  walk straightens on the sim's thread as it takes each answer: `Walk.Next` becomes the furthest of the turns the
  straight line from where the unit asked reaches at no more effort, in the walk's own, than the route's legs to it,
  stopping at the first turn that fails; from a point off its tile's centre the first leg goes straight to the first
  turn, as #112's first step did, or, when that line isn't open, to the centre first, where the search began. A line
  is open when every tile it has a stretch in can be crossed, it passes through no exact corner of a tile that can't
  (the four tiles round a corner it passes, as the search cuts no corner) and runs along no edge of one; its two ends
  are exempt, a goal being the nearest point of its tile to a pond, say. `PathGrid.NextTurns(from, goal, turns)` is
  `loum_path_route`'s tiles after the first, as many as asked, and how many there are; `NextWaypoint` stays, the
  first of them. On open ground a route comes whole: 3 tiles across and 4 down are one line of 5,000 milli-tiles,
  20,000 effort, where the 3 diagonal steps and the straight one were 20,968; 24 across and 8 down, 101,193 where the
  route's steps were 109,248, 203 ticks against 219. Across mixed terrain a pull across a change of terrain seldom
  costs no more, so the walk turns nearly every tile, as before. Tests: the lines' pricing, centre to centre along
  rows, columns and diagonals and at an angle, stretch by stretch; a line through a rock's corner or along its edge
  refused, its ends exempt; each pull the walk makes checked against the route's legs it replaced, on open grass,
  round a lake and across the generated map, and the walk never on a tile it can't cross nor on a stretch through
  one; on one terrain the lines walked cost no more than the route unpulled; a walker cutting no corner past a rock
  and taking no line through dirt that costs more than the turns; every walk arriving on the tick its lines' effort
  says, there and back; the same route pulled on the sim's thread alone, on three path workers, on seven and with
  them held late; and the smoke run, which still clicks the unit across the water.
- **Until migrations exist, a component whose meaning changed is refused** (decided 2026-11-10, decision 421; s5a
  Q1; on decisions 376 and 390). A component's version goes up only when what a value means changes, and its
  migration comes with it (decision 376); migrations come with s5b. Until then, a save that holds `Hunger` at version
  1, loaded by a build where it's at version 2, or holds a field `rate` as a whole number that the build now holds as
  a `Rate`, is refused by every check, `Dev` included, naming the component and both versions, or the field and both
  kinds. The old values can't be read as the new ones, and a refusal loses nothing in the file. A field added or
  removed by name still loads (decisions 376 and 397). Set aside: dropping that component's values with a report in
  `Dev` (dev saves stay usable, but units silently take template values).
  Built in s5a1: `SaveRefusal.ComponentChanged`, for an event kind too, with `SimLoad.Subject` the component,
  `SimLoad.Field` the field (null for a version or a mark), and `Saved` and `Built` both versions, kinds or marks.
- **A hot reload is a save in memory, a build from the new data and a `Dev` load** (decided 2026-11-10, decision 422;
  s5a Q2; on decisions 395 and 396). `Sim.Reload(newData)` saves the running sim to memory, builds a sim from the
  edited data with the same systems, and loads the save into it with `SaveCheck.Dev`. It hands back the new sim and the
  load's report, or the refusal with the old sim untouched; the caller disposes the sim it no longer runs. In dev
  builds, `run <data> --watch` reloads whenever a file in the data folder changes, printing the report, and with
  `--explorer` the Explorer shows the new sim: a designer edits `GD.yaml` and sees the running goblins take it up. A
  data error or a refusal leaves the old sim running and prints why. Set aside: `Sim.Reload` alone with the trigger
  left to Godot (no reload before m2) and the load alone (every host writing the same three steps).
  Built in s5a2 (#96): `Sim.Reload(data, addSystems)`, under `LOUM_NAMES`, on the sim's thread between two ticks: the
  capture written to a `MemoryStream` (`SaveData.Write(Stream)`, the bytes a file would get), opened as a `SaveFile`
  over it, and loaded as `Sim.Load` loads a file, with `Dev`, the same threads, rows a worker and path workers as the
  sim it's of; on the same data it's a strict load, as `Tolerant` is. What `addSystems` throws comes out as it does from
  `Load`, the new sim disposed and the old one as it was. `run <data> --watch`: a `FileSystemWatcher` on the folder,
  every file in it; a change reloads once the writes have settled, 300 ms after the last one (`DataWatch.Settle`, the
  simplest choice, to be measured against a designer's editor), between two ticks, the run paced at the data's speed as
  with `--explorer` so there's time to edit; the census and the walkers' watcher are made again on the new sim, the
  table's header written again since its columns may have changed; with `--explorer`, the old sim's port is freed
  by its dispose and the new sim serves on it. A data error prints `check`'s lines and `The sim runs on as it was.`;
  a refusal prints it with its subject, the same way. Tested on the test game across each of s5a1's edits (a stat added
  and one removed, which are a field added and one removed in the companions' sums; a zone inserted and one deleted; a
  bit inserted and one removed; a system removed and one added, on an edited data since the same is strict; an event
  whose zone is gone; a template gone, its units counted and a value naming one dead), on Messy's data with a walker in
  flight, which arrives on the tick the sim never reloaded does, and through the command: a burst of five writes
  reloading once with every one of them, a data error keeping the old sim, `--dev` dropping the skeletons of a save
  whose template was renamed where a plain `--load` refuses it, and neither flag in a release build.
- **A save records what each template gave, so a load tells what play took from what the data changed** (decided
  2026-11-10, decision 423; s5a1's review; on decisions 376 and 397). A load across a data edit compares a saved unit
  with what its template gives now. Without more, the two cases look alike. Say `pride` is given to `pup` as well,
  `pride` existing elsewhere: a saved pup lacks it, as it would if it had lost it in play, so it was taken off every
  pup. And a stat taken off a template came back from the file. The header now lists, for each template the save's
  units come from, what a fresh spawn of it held at save time: its components, tags and relationship pairs that count
  as saved. The load compares that old template, the saved unit and the new template for each id:
  - the old template gave it and the unit lacks it: lost in play, so it's taken off;
  - the new template gives it and the old one didn't: new to the template, so it stays as the spawn gives it (decision
    397), reported `New`;
  - the old template gave it, the new one doesn't, and the unit holds it: the template dropped it, so it's taken off,
    reported.

  On the same build and data nothing changes. The file format version goes up, so earlier saves are refused like any
  other format, nothing being released. Set aside: a rule on what play can remove (stats never lost in play, say: no
  format change, but wrong as soon as a named trait added and removed in play carries a stat) and leaving it (units
  silently without what their template gives).
  Built in s5a1: `SaveHeader.Templates`, a `SaveTemplateEntry` for each template a unit group comes from, in the groups'
  order: its prefab, then its [State] components with their pairs' targets, its tags and its named relationships' pairs,
  as the prefab's own table holds them, plus the `SimId` a spawn adds; `save dump` prints them under `templates`. The
  format is 2, and a file of format 1 is `SaveRefusal.OlderFormat`, beside `NewerFormat`. A tolerant load reads each as this build's ids, a unit group
  of a template the file doesn't list being a forged header, and goes by it in its spawn, shaped or not, and in `Shape`:
  what the template gives anew is kept and noted `LoadItem.Given` `New`, `Loum::Ecs::StatValue of key
  traits.pride.value` of `beasts.cub`, its units counted; what it no longer gives isn't added, noted `Dropped`, and that
  column's rows are left unwritten. A unit holding a column its group doesn't list, because its template gives it anew,
  keeps the spawn's value. A strict load doesn't read it.
- **What a tolerant load does with what's new or gone** (decided 2026-11-10, decision 424; s5a1's questions; on
  decisions 388, 396 to 398 and 400). Five rules for what decisions 396 to 398 left open:
  - **A reader new to the build** starts at its stream's end, a new system's or one an existing system gains, as a
    system new to the build gets a fresh stream (decision 388): it sees what happens after the load, and old events
    don't fire its hooks a second time.
  - **A `Ref` key that's gone** makes a value holding it none, and an event holding it is dropped, both reported, as
    decision 398 does for a deleted zone.
  - **An `Entity` value naming a build entity that's gone** loads as a dead reference (decision 400), reported: game code
    already reads `IsAlive`.
  - **Placing:** a unit with a new stat, or whose zone was deleted, gets its zone on the next tick's regular threshold
    pass, after decay. That's decision 397's "as for a unit just spawned", since no test could tell a separate placing
    pass apart from it.
  - **The load report counts:** a `LoadNote` says how many rows, values or events it covers, so decision 396's `Dev`
    warning can say "units.peon: 30 removed".

  Set aside, in that order:
  - a new reader at the oldest kept event (old hooks firing again), or refusing it;
  - refusing a gone key, or dropping the whole value;
  - none for a gone entity, or refusing;
  - a separate placing pass at load;
  - counts left to s5a2.
  Built in s5a1: a reader the save holds none of is noted `LoadItem.Reader` `New` and put at its stream's end once the
  events are back. A key gone is 0 in a component, noted `LoadItem.Key` `Dropped`, and drops an event, noted
  `LoadItem.Event` with the key. An entity of the build gone gets a dead handle of its own, made and deleted with the
  dead references' and counted by the room check, which a value naming it reads as, noted `LoadItem.Name` `Dropped`.
  `LoadNote.Count` is how many distinct units, values or events a note covers, each once however many ways it's met: a
  stat gone counts each unit holding a column or a pair on it, its own row, a sparse value on or held by it, and each
  unit or event whose value names it, once; a component, tag or relationship dropped, each unit holding it, two pair
  columns of it on one unit being one; a bit dropped, each unit or companion that held it, whichever components; a zone,
  gauge, effect or key gone, each unit or event holding it; a field dropped, each row read through it, an event dropped
  for a position gone counted for none of its fields; a template's units, for what it gives anew or no longer gives.
  Anything that holds no row (a system, a reader, a build, what's new or moved) is 0.
- **A terrain's cost is per kind of movement, and it sets the pace as well as the route** (decided 2026-11-10,
  decision 425; m3a's questions; on decisions 412, 416 and 420). Terrains are entries of a `terrains:` section in
  `GD.yaml`, by key (`grass`, `dirt`, `water`, `rock`), replacing m1's C# `enum Terrain`. Each gives a cost for each
  kind of movement that can cross it, and a kind it doesn't list can't:
  `grass: { cost: { walk: 1 } }`, `dirt: { cost: { walk: 2 } }`, `water: { cost: {} }`. A swimmer would add
  `swim: 2` to water, with no change elsewhere. A unit says how it moves in `mobile:` (`mobile: { speed: 2.5, moves:
  walk }`), `walk` when it doesn't say. The search keeps one cost grid per kind of movement in use (only `walk` today).
  A cost also sets the pace: on a tile costing 2, a unit takes twice as long, its speed divided by the tile's cost, in
  integers. So the cheapest route is also the fastest, and a player sees why units go around the dirt. No look in the
  data: the final tiles are Godot's TileSet's, by key, and the presenter's colours stand in until then. The
  throwaway generator's shares (60 % grass, 25 % dirt, 8 % water, 7 % rock) stay in its code, WFC replacing it.
  Set aside:
  - `blocks: true` or `walkable: false`: one flag, reworked as soon as a boat, a swimmer or a flier comes;
  - a cost that shapes the route only: units avoiding dirt at the same pace, for no reason a player sees;
  - the generator's shares in the data: tuning for a generator WFC replaces.

  Built in m3a (#109): `terrains:` is Messy's `TerrainEntry`, its `cost` names with whole numbers from 1 to 255
  (the kernel's byte), required, `cost: {}` for a terrain nothing crosses. `mobile`'s `moves` is a name, a field
  kind new to Loum.Authoring: a `string` in the trait's struct, one unquoted word in snake_case. The kinds of
  movement are the names the terrains' costs list, numbered in ordinal order; `Mobile.Moves` holds the unit's kind's
  place, which the trait's `Bake` reads from the data through `TraitBake.Data`, new too. `check`: a unit whose
  `moves`, or `walk` when it says none, no terrain lists is an error at its `traits`; a kind no unit moves by is a
  warning at each `cost` listing it (`DataCheck.Warning`, new), so a Release build refuses it. The walk keeps a path
  grid for each kind some unit of the data moves by. The pace is the search's own cost, step by step, so the
  cheapest route is exactly the fastest. A unit walks its route one step at a time, each from a tile's centre to the
  next one's, and spends effort on it: the step's length in milli-tiles times its pace, the effort a milli-tile of it
  costs, twice what the search counts it, to keep whole numbers: a straight step twice its two tiles' costs added, a
  diagonal its four tiles' (the two it joins and the two beside it), so a straight step on grass is 4,000 and a
  route's effort is twice its cost. A unit of speed `s` milli-tiles a tick on terrain costing 1 has `4 s` a tick
  (500 for a goblin's 125). What a step leaves of a tick goes on into the next step at that step's pace, and at a
  waypoint into the next leg; the tick's last step stops exactly on the goal, the rest let go. A start or a goal off
  a tile's centre is the part of the step it belongs to: from an off-centre point to the next tile's centre, at the
  pace of the step from its tile to that one; from the last centre to the goal, at the pace of the step onto the
  goal's tile; a goal on the unit's own tile, four times that tile's cost. So five tiles of grass take 40 ticks and of
  dirt 80, two of grass then three of dirt 60, and back 60; a diagonal between two tiles of dirt, 4,242 for the
  search, takes 17 ticks where grass beside it would take 12. Mid-step the unit stands as far from the step's end as
  its effort left says, rounded up to a whole milli-tile, so it's on a centre only once the step is walked; the
  effort left counts down exactly, so nothing rounded adds up. Its `Walk` holds the step's end, its effort left and
  its pace, so a save taken mid-step on dirt comes back with them. `MapView`'s stand-in colours are keyed by terrain
  key. `check` caps `map.size` at 2,048 (decision 420's note).
  Built in #112: an off-centre step stays the part of the step it belongs to, its length in milli-tiles at that step's
  pace, so a unit walks at a steady speed for its terrain from and to any point (the user's choice, B, over pricing it
  as the whole step the search counts, which made the way back take as long as the way there but sped a unit up to
  1.58 times its pace on those steps). Centre to centre a walk's effort is exactly twice its route's cost, so the
  cheapest route is exactly the fastest there, and the way back takes as long as the way there. The search counts
  whole tiles, so from or to an off-centre point two routes that cost alike can take apart what their off-centre ends'
  lengths differ by at those steps' pace, a few ticks on grass, more on dear terrain, and the way back with them: the
  review's 21 ticks there and 18 back stay so. Tests check each such walk arrives on the tick worked out apart from
  the walk, the route's cost from tile to tile, twice, less its first and last steps whole, plus their lengths at
  their paces, on 60 random pairs on grass, dirt and rock, and that no tick moves a unit faster than its step's pace;
  and between the same tiles' centres, there and back alike. A partial step is the same fraction of its effort: the
  walk keeps the step's start and its effort, and a unit with that much effort left stands that part of the way back
  from the step's end toward its start, rounded away from the end, so a save mid-step comes back where it was.
  Built in m3b (#114), the user's choice for string pulling (decision 420's note), B: a unit's pace is the cost of the
  tile under it, for its kind of movement, changing at the tile's edge. A step is the stretch of the unit's line
  within one tile, from where the line enters the tile, or where the unit set off, to where it leaves it, on the
  tile's edge, the edge's other coordinate rounded to the milli-tile, or to the waypoint; its effort is its length in
  milli-tiles times four times the tile's cost. Integers only, each stretch starting where the last ended, and the
  effort left counted down as #112 had it, so nothing rounded adds up and a save mid-stretch comes back exactly.
  Centre to centre along a row or a column that's what the search counts, twice, as before: five tiles of grass 40
  ticks, dirt 80, two of grass then three of dirt 60 and back 60. Across a corner the walk prices the two tiles the
  diagonal joins, 707 milli-tiles in each, where the search counts the two beside it too: 1,414 effort a step apart
  for each 1 the two pairs' costs differ by, so where a diagonal passes tiles costing otherwise than the two it joins
  the cheapest route is the fastest within a few ticks a step, 2,828 effort on Messy's costs of 1 and 2 (the diagonal
  between two dear side tiles, 4,242 for the search, takes 12 ticks where #112's pricing took 17), and exactly the
  fastest along rows and columns and on one terrain. The `exactly` claims of the data's comment and the designer's
  guide say so now.
- **Movement m5 is a region hierarchy over a mixed-resolution leaf graph** (decided 2026-11-11, decision 426; #127,
  the prototype's numbers in its comment; the team doc "Hierarchical grid and cost regions"). Above the tile grid, a
  binary partition hierarchy (the quasi-flat zones on the cost difference of neighbouring leaves) over a graph whose
  leaves are the plain tiles and the 4×4 sub-tiles of the tiles a footprint touches (a trunk one sub-tile, a boulder
  four): α = 0 is the regions of equal cost, a trunk a hole in its region. Storage tiles of 64×64 are the unit of the
  hierarchy's distribution (Lefèvre, Cousty, Perret, Phelippeau, JMIV 2025: a local tree per tile, border trees, an
  outside summary of how a tile's boundary leaves connect through the rest of the map), never a level of it. Portals
  of 8 leaves on region borders, the regions cut by storage tiles into connected pieces; a route is searched on the
  portal graph and refined inside the pieces it crosses, JPSW staying that refiner; "can A reach B" is a region label
  compared, no search; an edit rebuilds one storage tile and propagates only to the neighbours whose border tree
  changed. Chosen over A, the flat grid with 4×4 masks in a side table (no reachability before a search, no local
  edit, one search per hauler), and B, fixed clusters, HPA* or HAA* (the same portals without the regions' meaning).
  The prototype (hierarchy-lab, Python with Higra, master 7c336e1, RESULTS.md): build 0.8 s and 1 GB on 2048² with
  4.35 M leaves; 28,000 piece portals at α = 0 against 50,000 allowed; routes +1.4 % mean and +6 % max on the portal
  graph alone, +0.26 % mean and +1.6 % max refined, against the optimal grid route; a wall of 20 tiles rebuilds one
  tile and at most one border tree, 46 ms naive in Python; reachability by label in 0.05 µs. Four points to settle
  before the kernel is designed (#128): the hierarchy is shallow with three costs, about a thousand nodes; the
  regions double the portals of a plain tile cut; the speed against JPSW is unmeasured; a wood is not found from
  trunk density by any merge rule tried, so the data declares it. The 4×4 masks go ahead as m4 whichever way those
  come out. The kernel's design, what a save holds of the hierarchy, and its determinism rules are the next decisions.
  Built in m5b (#132), `Loum/Native/src/mosaic/` (`layout.hpp`, `mosaic.hpp`): the leaves are the whole tiles and,
  on every tile a footprint masks, its `sub_tiles` squared sub-tiles (decision 445, five a side for Messy), those
  its mask blocks holes, no leaf of any piece. `Layout` holds what stands on the map, every kind alike: each tile's
  mask, the map objects' shapes and points, each tile's list of the objects near it; each kind's `Hierarchy` cuts
  pieces, portals and tables over those leaves as m5a did over tiles. Inside the kernel a sub-tile is numbered after
  every tile (`tiles + tile × 64 + sub`), so a map no footprint touches numbers its leaves as tiles and builds the
  same tables, hashes and routes as before m5b, which a driver checked against step 0's kernel on random maps and
  edits. A storage tile no footprint touches (`Storage::plain`) and a tile all of whose neighbours are whole and no
  shape near (`Layout::plain`) step by m5a's loop, read from the costs alone; a cut storage tile keeps where each
  tile's leaves start among its places (`firsts`) and each place's tile (`owners`, two bytes a leaf). Measured on the
  512 by 512 routes map (`routes mosaic` and `routes mosaic woods`, the same map with Messy's tree and boulder
  shapes, 12,316 objects, 16,960 tiles under a footprint): see decision 454's note. On a plain 512 by 512 map,
  against step 0's kernel in one native driver, the build 93 ms to 116, a long route's median 197 µs to 213, a short
  one's 8.6 to 8.9: the 32-bit places and the leaves' look-ups, left as they are.
  Built in #230 (decision 478): the Mosaic library answers it, the kernel above ported to it bit for bit;
  `Loum/Native/src/mosaic/` is removed, and the native tests of its leaves and bounds are the library's own
  (`leaves_tests.cpp`, `routes_tests.cpp`), run by its gate.
- **The m5 kernel realises a route piece by piece as the unit walks** (decided 2026-11-11, decision 427; #128's
  round 2, #129). Decision 415's contract stands: a walker asks the way on from where it is to its goal and takes
  the next turns, a pure function of the map and two positions, so `Walk` and what a save holds of it (goal, next,
  due) don't change. The kernel answers it from the piece the position lies in: a search over that piece's tiles and
  the portal graph in one heap, Messy's octile bound as its key, the goal piece's sides joined as they are reached;
  the first leg comes out of that join, the legs after it are each realised inside their piece when the unit asks
  on, so a map edit mid-route costs a search from the piece the unit stands in and nothing for the legs walked. The
  portal sequence a search found is the kernel's to keep as memoisation, by goal and piece, never the sim's: the
  answer is the same with or without it. A route names positions, never a portal, piece or region id: a load
  rebuilds the hierarchy and the positions mean the same. Set aside: A, the whole route realised before the first
  waypoint (2.3 to 6.3 ms on 2048² against 1.9 to 5.1 ms for the search alone, and an edit re-searches it all); C, a
  corridor-wide refinement after the search (the last 1.2 % of route cost for 2 to 7 ms more), kept as an option a
  later decision may add for long hauls. Round 2's rules for the kernel (hierarchy-lab 9a7ebf2, `RESULTS.md`): one
  level of pieces at α = 0, storage tiles of 64, portals of 8, each piece's all-pairs clique transitively reduced
  (identical routes, the search 29 to 38 % faster), the hierarchy built on the routable adjacency of each kind of
  movement (plain 8-adjacency mislabelled 6 leaves of 3.4 M across corner contacts a walker can't cut), per-search
  state sized to a piece and the portal graph, never the map; a second criterion such as territory is a step in the
  edge weight, never Soille's ω; woods are inferred at generation by a morphological closing of the trunk mask and
  written as the leaf's value; the hauling field lives on the portal graph, updated in place. The lab's C++ harness
  is the baseline: Messy's JPSW 3.7 to 13.4 ms a route at the median on 2048², the search 2.3 to 6.3 ms, 100× less
  allocated. When the kernel is done it is profiled with Tracy (decisions 369 to 373), a zone per part (the join,
  the portal search, a leg, a tile's rebuild, a hauling update), the numbers posted on its issue before it's called
  done. What a save holds of the hierarchy, the kernel's ABI, its determinism rules and the realiser inside a piece
  are the next decisions.
  Built in m5a (#130), `Loum/Native/src/kernels/mosaic.cpp`. A node of the portal graph is a leaf a portal stands
  on, a side, whatever number of portals stand on it, numbered by storage tile then by its leaf; a step between two
  pieces is held by the lower of its two leaves' storage tiles, so a border along a tile's edge is cut into
  stretches once, whichever tile each step starts in. A piece's reduced clique comes with its distances: the
  Dijkstra from each side settles a leaf after every leaf a cheapest way to it comes by, so it knows then whether
  one goes through another side, and it ends once no queued leaf is clear of the other sides, having gone no
  further than the sides round its own (4.9 ms a storage tile of terrain drawn tile by tile, 450 sides on its
  largest piece, where every side's spread over the whole piece took 96). The search is one A\* over the start
  piece's leaves and the nodes in one open list; a goal piece's node is joined to the goal as it's taken off, by
  a Dijkstra from the goal over its piece carried on only as far as each node asked needs, one spread a search at
  the most (a leg's A\* for each node made the 95th percentile of a route three times as long); from a leaf that
  is a side, its node alone starts it, its edges holding every way through its piece. It runs until
  nothing queued could cost as little as the best route, so every cheapest route is seen, and the one kept is the
  same whatever came before: the goal's piece reached by the lowest node, each node from the lowest node before it
  (decision 430). That makes a route's end, from any node it goes by, the route a search from that node's leaf
  finds, which is what a search remembers by: the node each node of a route goes on to, every route searched through
  the portals to the same goal added to what it holds, for one goal a search state, read back when the same goal is
  asked from a side of one of them (corrected 2026-11-14, #137's review: not the last route alone). Asked from a turn inside a piece, it
  searches again: the route from there may leave the piece by another side, and nothing remembered says so without
  each side's distance to the goal. An answer (`loum_mosaic_way_on`) is the leg inside the piece the unit stands in
  and its portal's far side, then each leg after it and its portal while the whole of it fits the room, 8 turns
  for a walker: every turn a straight walk from the one before, so decision 420's pull holds across them, and an
  answer ends on a portal's side, where the next ask is remembered. Measured by the native tests: a route costs
  exactly what the cheapest way through the portals alone does, on maps of one and several costs within and across
  storage tiles; on a 512 by 512 map as the lab drew its own, 200 pairs at least 16 tiles apart cost 1.8 % more than
  the cheapest on average and 6.3 % at worst. On Messy's throwaway map, terrain drawn tile by tile, pieces are a
  few tiles wide and it shows: seed 1's walk across the map takes 426 ticks where JPSW's takes 391; and between
  tiles a few apart there, a route goes by the one portal of a stretch of border, some tiles off: unpulled, a
  quarter more than the cheapest over 59 such pairs, 3.5 times for the worst, which the walk's pull takes most of
  back where the line is open. The Tracy
  zones and the side-by-side numbers are m5e's.
  Built in #137: those 200 pairs are now the native tests' own (`mosaic-routes`, a process of its own with the tests
  below: 2 s of its 3 optimised, 25 of its 37 unoptimised), where the test had run 40 and the figures above were 2.0
  and 7.9 %; its bounds are 2 % on average and 7 % at worst, a guard against a change that makes routes dearer.
  They are that map's: the worst varies by map and goes past 10 %, so decision 426's 10 % cap isn't met on every
  map, the 7 % being a guard for this one. Two other seeds of the same generator measure 1.5 and 1.6 % on average,
  9.2 and 7.2 % at worst, and the 300-pair benchmark on the same kind of map 11.07 % at worst (#137, item 1).
  Tested beside them: routes exactly the portals' cheapest on maps of per-tile noise, four and five costs a tile
  drawn alone; several walkers asking on in turn to one goal on one remembering state, each answer a fresh state's;
  and walks stopping at a random turn of each answer, arriving for no more than the first answer promised.
  Built in #230 (decision 478): the walk piece by piece is the library's `way_on` and `route`, behind `loum_mosaic.h`;
  the bounds and walks tested above are tested in its repository, no longer in `loum_native_tests`.
- **A save holds nothing of the hierarchy but a checksum of its tables** (decided 2026-11-12, decision 428; #129).
  The hierarchy is derived from the map the save holds, so a load rebuilds it, per kind of movement, parallel per
  storage tile on the path workers (the hierarchy is local per tile by design), and writes beside the map a 64-bit
  hash of the tables a route depends on: the leaf costs, the pieces, the portals and the reduced intra-piece costs.
  A load rebuilds, hashes and compares: a strict load refuses a different hash with its reason, a Dev load warns
  (decision 396). So decision 415 holds after a load, a walker asking again gets the same turns, and the
  determinism rule for the tables is checked by every save and load test rather than found late by CI's checksum
  runs. The hash is the same build's to compare: across builds the header's build already refuses a strict load
  (decision 383). What the hierarchy memoises (portal sequences by goal and piece) and the hauling field (a full
  tree in 9 to 28 ms on 2048²) are rebuilt, never saved or hashed. A save written after an edit holds the edited
  map, so the rebuild is of that map, which the edit's incremental rebuild must equal (the lab's check). Set aside:
  A, nothing at all, where a rebuild that differs goes unseen until a route diverges; B, the tables in the save, 24
  to 27 MB a kind on 2048² for a load a second faster, a second source of truth to keep in step with the map and a
  table format to version.
  Built in m5a (#130). A save's header holds `MapTables` (save format 4): the hash of each map's tables, a map's
  kinds after another's in the order the systems made the maps, 0 for a kind under a search that keeps none (JPSW,
  decision 433). A load compares them with what its systems just built, before it spawns a unit: on the same build
  and data another is refused, `MapTablesMismatch`, its subject the map, the kind and both hashes; a Dev load says
  so in its report, `LoadItem.MapTables`, and carries on; a load across a data edit, where the map may have
  changed, compares nothing. The sim's checksum covers the hashes when a map has some, so two builds whose tables
  differ part at the first checksum CI compares (decision 430), and a sim with no map, or under JPSW, gives the
  checksum it gave before. `save info` and `save dump` print them, `map tables 0123456789abcdef`, `none` with no
  map. The hierarchy is built on the sim's thread when the walk's system is made, one thread: the parallel build
  comes with decision 430's.
  Built in #142 (decision 449): the tables are built from the saved grid, read before the systems are set up, so the
  hash compares what the save's own map gives: an edit that changes no cost of a kind in use (water to rock), and any
  edit under JPSW, which hashes nothing, now load onto the edited map, the grid being the save's. A load across a data
  edit that gives other tables, a cost or a footprint changed, says so, `LoadChange.New`, never refusing.
  Built in #228 (decision 478): the Mosaic library's tables hash as today's kernel's, every kind's, so a save made
  under `--search mosaic` loads under `--search mosaic2` and back, refused by neither; CI holds a save after its edit
  under each to the same `save info` `map tables`.
  Built in #230 (decision 478): the hash saved is the library's, every route kind's what the old kernel gave, so a
  save made before the switch loads after it; CI no longer compares two searches' saves.
- **The m5 kernel is one map handle holding a hierarchy per kind of movement** (decided 2026-11-12, decision 429;
  #129). `loum_map`, made from the map's width and height, its kinds, a cost a tile per kind, the footprints, and
  how many searches run at once, which reserves every search's state and per-piece grid state so a search allocates
  nothing (decision 415); the footprints are kept once, the tables per kind. Positions cross as milli-tiles, two
  `int32`, the kernel flooring to its leaf, a tile or a 4×4 sub-tile, never a tile index. Its calls, each a
  `loum_status`: `loum_map_edit`, the tiles touched with their costs and footprints, every kind rebuilt inside,
  allowed only between ticks while no search runs, which the sim's thread enforces; `loum_map_way_on`, decision
  415's answer, the next turns of the leg realised inside the piece then the portal sides; `loum_map_reaches`, a
  label compare, no search; `loum_map_haul_sources` and `loum_map_haul_at`, a named field per set of sources, its
  owner and distance at a position, updated in place when the sources change; `loum_map_tables_hash`, decision
  428's checksum; `loum_map_free`. In C#, `PathGrid` becomes `Loum.Core.Map` with those methods on `Position`,
  `PathSearches` keyed by map and kind, `Movement.cs` without tile-index conversions. `loum_path` and `PathGrid`
  go when the kernel lands: JPSW wins only on grids of one cost (hierarchy-lab round 2), which Messy's maps aren't;
  a JPS inside a piece, if decision 431 picks it, is a function of the kernel, not a second ABI. Set aside: B, a
  handle per map and kind as today, the footprints copied per kind and C# keeping the handles in step on every
  edit; C, the kernel owning the map's terrain and footprints, sim state on the native side of the boundary.
  Built in m5a (#130), under the names of decision 434. `loum_mosaic.h`: `loum_mosaic_new(width, height, kinds,
  costs, length, footprints, searches, out)`, the costs a kind's tiles after another's, the footprints' place in
  the call kept and null the only value taken until the sub-tile leaves (m5b); `loum_mosaic_free`;
  `loum_mosaic_way_on` and `loum_mosaic_route`, turns as two `int32` each; `loum_mosaic_reaches`;
  `loum_mosaic_tables_hash`; `loum_mosaic_pieces` and `loum_mosaic_portals` for the debug view. A leaf is named
  across the boundary by `tile * 16 + sub`, `sub` 0 for a whole tile, so the sub-tiles have their numbers already.
  `loum_mosaic_edit` is m5c's and the hauling calls m5d's. Each search's state is reserved at `new`: a storage
  tile's leaves for the search, for a leg and for the goal's spread, about 94 bytes a leaf, 385 KB, and for the
  kind with the most nodes, 44 bytes a node (the way so far, the node before, its place in the open list, and
  what's remembered), whatever the map's size: 548 KB a state on the benchmark's 512 by 512 map, where JPSW's is
  15.4 MB. In C#, `Loum.Core.Map` is abstract, a point `MapPoint`, two ints of milli-tiles (the game's `Position` is
  its own component); `Mosaic` and `GridMap` (decision 433) are the two behind it; `SystemSetup.Map(width, height,
  kinds, costs, search)` makes one, a kind named by its place; `PathSearches.Ask` and `Answer` take a map, a kind
  and two points. `Movement.cs` converts no tile index.
  Built in m5b (#132; decisions 456, 457 and 459): `loum_mosaic_new(width, height, kinds, costs, length, sub_tiles,
  masks, masks_length, object_kinds, shapes, shapes_length, objects, objects_length, radii, searches, out)`, the
  footprints' place now what stands on the map, every tile's mask or none, the kinds' shapes as one stream, the
  placed objects three numbers each and a radius a kind of movement, all 0 for now; `loum_mosaic_edit` takes its
  rectangle's masks and the objects standing in it with its costs. A leaf is named across the boundary by
  `tile * 64 + sub` (`LOUM_MOSAIC_LEAVES_PER_TILE`, 16 before: room for 8 a side), as `loum_mosaic_portals` gives
  them. New calls: `loum_mosaic_clear` (decision 459), `loum_mosaic_leaf_pieces` for the debug view, and
  `loum_mosaic_masks` and `loum_mosaic_objects`, what a check makes a mosaic anew from with `loum_mosaic_costs`
  (decision 430); `LOUM_ABI_VERSION` 33. In C#, `MapGround` (sub-tiles a side, each map object kind's `Shapes`, a
  radius a kind of movement) and `MapObject` (a point and a kind) make a map with
  `SystemSetup.Map(width, height, kinds, costs, ground, masks, objects, search)`; `Map.Clear(kind, from, onto)`
  asks a line, and under JPSW, which has no leaf but tiles, a masked tile is crossed by nothing (decision 433), its
  line test a walk over tiles. `Mosaic.Standing()` reads masks and objects back, `Mosaic.LeafPieces` a tile's leaves.
  Built in #228 (decision 478): the Mosaic library takes each kind of movement's costs once and a route kind as a body,
  its kind of movement's place and its radius (decision 474), its tables still one set a route kind. So
  `SystemSetup.Map(width, height, movements, costs, kinds, ground, masks, objects, search)` makes a map from each kind
  of movement's costs, each route kind naming its own, and Messy's walk makes its map so
  (`MessyTerrains.RouteMovements`); today's Mosaic and JPSW are given each route kind's, its kind of movement's, as
  before. An edit still gives each route kind's rectangle, `PathSearches` unchanged: the library's map hands on each
  kind of movement's once, its first route kind's, refusing route kinds of one kind of movement given two costs.
  Built in #230 (decision 478): `loum_mosaic.h` is the library's: `loum_mosaic_new(width, height, movements, costs,
  length, kinds, kind_movements, radii, sub_tiles, masks, masks_length, object_kinds, shapes, shapes_length, objects,
  objects_length, searches, out)`, each kind of movement's costs once and each route kind's movement and radius,
  `loum_mosaic_edit` a kind of movement's rectangle after another's, `loum_mosaic_costs` by kind of movement, up to
  `LOUM_MOSAIC_MAX_MOVEMENTS`. `Mosaic` (C#) also takes each route kind's costs, each its own kind of movement, and an
  edit given each route kind's rectangle hands each kind of movement's on once.
- **The m5 kernel's tables are bit-identical for a map and a kind, enforced by tests, CI and a Dev check in
  play** (decided 2026-11-12, decision 430; #129). Decision 428's hash demands it: the same tables on every
  platform, with any thread count and after any sequence of edits. The rules: integer only, Messy's pricing (1000
  straight, 707 diagonal) and an integer octile bound, no float in a table or a search; fixed tie orders, Kruskal
  taking equal weights by position, the clique reduction walking sides by position, pieces and portals numbered by
  their lowest leaf position, never by discovery; parallel by storage tile, each tile's local hierarchy built on
  its own, the border trees and the piece union-find merged in tile order on one thread or a fixed reduction tree;
  an edit's tables equal to a fresh build's of the edited map, byte for byte (the lab's validation); the search
  breaking ties by node number, so a route is the same whichever thread ran it and whatever is memoised; the
  hauling field giving a tie to the lower-numbered source; the hash a fixed 64-bit function implemented in the
  kernel, never the platform's. Enforced three ways: the native tests build the lab's maps fresh and through every
  edit sequence and compare hashes; CI's checksum runs (decision 384) compare the tables hash across its builds
  too; and a Dev build, under `--dev` or `--watch`, runs a fresh build on a path worker after each edit tick and
  compares, a warning naming the tile on a mismatch, nothing in Release. Set aside: tests and CI alone, which miss
  the edit sequences a real game makes, where the lab found its bugs; the check in play alone, which only runs
  when someone runs Dev.
  Built in m5a (#130). Whole numbers throughout; a storage tile's pieces numbered by their first leaf row by row,
  its portals sorted by their two leaves, a stretch of border's portal the step nearest the stretch's middle and
  the first by its leaves among those as near, its nodes by their leaves, each node's edges by the node they lead
  to; the open list ordered by key then by number, nodes before leaves. The hash is FNV-1a over 64 bits, written
  in the kernel, each value fed by its bytes, the least first: the costs, then each storage tile's own hash, in
  tile order. The build runs on one thread; each of its steps is a loop over the storage tiles that writes one
  tile's part and reads the others' only as the step before left them, and what numbers pieces and nodes or mixes
  the hashes runs over the tiles in order, which is where the parallel build goes. Enforced so far by the native
  tests (two builds hash alike, whatever the searches a mosaic is made for; a state that remembers answers as one
  that never searched) and by CI's checksum runs, through the sim's checksum (decision 428's note). The edit
  sequences and the Dev check in play come with the edits (m5c).
  Built in m5c (#133). The hash changes its make, so that an edit hashes again only what it rebuilt: a storage
  tile's hash now covers its own tiles' costs, and names an edge's far node by the leaf it stands on, never by its
  number, the nodes being numbered by storage tile; the map's hash is its sides, then each storage tile's, in tile
  order. The edit sequences are in the native tests (`mosaic_tests.cpp`), on small maps, the debug build running
  them unoptimised inside `NativeTests`' minute: the lab's two edits on a map as the lab drew its own, a wall of
  twenty tiles at the most sealing a corridor and a trunk standing in the middle of a piece, each then undone;
  ten rectangles one after another on a map of several costs, one in two against or across a storage tile's
  edge; each of the four tiles round the corner where four storage tiles meet, shut, made dear and put back; the
  whole map shut, then as it began. After each, the tables are compared with a fresh build's of the map as it
  then is: the hash as kept and as worked out again from the tables, and what the hash leaves out, each leaf's
  piece and node, each node's edges by their numbers, each piece's region and reach, and the regions' tree.
  Dropping any one of the tiles an edit looks at again, or the edges' renumbering, fails them (checked by hand,
  one at a time), but for the two diagonal tiles below among those a changed portal can stand on, which no test
  can tell apart, by construction: a portal tile T holds standing on its south-west tile can only be the corner
  diagonal T(0,63) to SW(63,0), alone in its stretch and set by the four corner tiles' costs; the other diagonal
  across that corner, W(63,63) to S(0,0), needs the same four tiles open, costs the same and is held by W, which
  is read again whenever one of those costs changes, and W's south offset brings SW in; the south-east is the
  mirror case, through E (the review's, shown too by mutation). They're kept, harmless; they can only add a tile
  to price again that nothing changed in. At random too (`random_edits_leave_a_fresh_builds_tables`, after the
  review), so the sanitized run reaches more than the edits chosen by hand: three maps whose sides aren't whole
  numbers of storage tiles, forty seeded edits each, half of them by the corner four storage tiles meet at on the
  map that has one, every table compared after each, each storage tile's hash, each portal and each cost among
  them; 2.5 s of the debug build. The many are C#'s, through the ABI (`MosaicTests`): 64 edits on a map of three storage
  tiles by two, the tables' hash and each storage tile's own against a mosaic made anew; and on a map of two
  kinds under both searches, each route, way on and reach
  compared. The Dev check is `Sim.CheckMapEdits`, in dev builds only (`LOUM_NAMES`), which `run --dev` and `run
  --watch` turn on: on the first delivery after a tick that edited a Mosaic, the sim's thread reads the edited
  map's costs and each storage tile's hash, worked out again from the tile's tables (`loum_mosaic_costs`,
  `loum_mosaic_storage_hashes`), and a path worker builds a mosaic anew from those costs and compares tile by
  tile. It reads its own copy, so the sim waits for no check and edits on; a check that a later edit tick of the
  same map overtakes before a worker began it was dropped for the later one (no longer, see the follow-ups' note
  below), and a sim with no path worker checks on its own thread. A difference is a `MapEditMismatch`: the edit's
  tick, the kind, and the first tile of the
  first storage tile whose tables differ, which `run` prints as a warning when it finds it, waiting for the
  checks still running at its end. None of it is compiled into a release build; and off, which it is unless the
  sim asks, nothing runs behind an edit: the ticks after one allocate nothing, managed or native, and start no
  check (`AllocationTests`). Not done here: the presenter doesn't turn the check on, the Profile build's zone for
  it is m5e's, and the parallel build stays #137's.
  Built in the m5c follow-ups (#150): no edit tick goes unchecked. m5c dropped a check a later edit tick of the
  same map overtook before a worker began it, so on a loaded machine, the worker still building the last check,
  an edit tick's tables were never compared, a mismatch a later edit's rebuild covered going unseen; it showed as
  a test counting one check of two edit ticks, on Windows CI and on a busy Linux machine. Each edit tick's check
  now waits its turn in the queue, run in the order queued; a run that edits faster than a worker builds holds a
  copy of the costs for each waiting check, a dev build's cost alone. Tested by eight edit ticks back to back on
  one worker and on none, each checked and a wrong hash expected of the third named by its tick.
  Built in the review points of the m5c follow-ups (#154): each edit tick's check starts in the order queued, but
  several workers can end them out of it, a short check passing a long one, so the mismatches came out in another
  tick order run to run under `--path-workers 3`. A take now hands back what it found sorted by tick, then kind,
  then storage tile, row by row: at a run's end, which waits for every check, the warnings are the same whatever the
  workers; the takes between rows, which wait for none, each hand back what has ended, sorted, so a check still
  running comes in a later take. Tested by the eight edit ticks on three workers too, the second of a map of one
  storage tile, whose check ends first, both wrong hashes named in tick order (failing without the sort).
  Built in #228 (decision 478): the Dev check runs under `--search mosaic2` too, the edited map's own kind making the
  fresh build (`MosaicMap.Fresh`), from each kind of movement's costs under the library.
  Built in #230 (decision 478): the bit-identity of the tables is the library's to hold, its gate's determinism run
  comparing its builds with the frozen reference, and the native edit sequences moved with the kernel into its tests.
  Messy's CI compares its checksum runs across builds and threads as before, now on the library, and the Dev check
  makes its fresh build with `Mosaic.Fresh`.
- **A leg inside a piece is realised by the kernel's one A\* over the piece's leaves** (decided 2026-11-12,
  decision 431; #129). The join of decision 427 is an A\* over the start piece's leaves with Messy's pricing; a leg
  is that same function from the leaf the unit stands on, or the centre of the portal side's leaf the portal
  search chose, to the next side's leaf, where the next leg starts, so the way-on answer runs leg into leg and
  decision 420's pulling straight reaches across the boundary as it does today. A step between a plain tile and a
  4×4 sub-tile is priced as any step, the two leaves' costs by Messy's pricing, a sub-tile's length a quarter of a
  tile's, which is what the tables assume. The lab measured it: on synth_dense the search alone is 1.9 ms and the
  search with every leg realised 2.3 ms, about 15 µs a leg, each leg costing exactly what the piece's table says
  on every pair. Set aside: B, an unweighted JPS inside the piece, since a piece has one cost, a second search of
  ~300 lines that needs the piece rasterised at sub-tile resolution where footprints sit, 16× the cells exactly
  where there are trees; C, a line of sight check before the A\*, ~50 lines, the cheap one to try first if decision
  427's profile ever ranks the legs, which 0.4 ms a long route says it won't.
  Built in m5a (#130): `Search::leg`, the search's own A\* over one piece's leaves, used for every leg of an
  answer, the first among them. The first leg isn't read out of the search's own state as decision 427 has it:
  it's found again by the same function, a leg's cost more, so one function says what a leg is from any leaf.
  Built in m5b (#132): the leg's A\* steps between leaves of any size, as decision 458 prices them (`leaf_step`):
  from a leaf, each leaf along each of its sides, then each touching it at a corner alone with the two beside that
  corner crossed (no corner cut), the steps of round 4's `around` in the hierarchy lab. A diagonal step's price
  blends in the two leaves beside the corner it crosses as a whole tile's diagonal does, so between two leaves of
  one size it is m5a's price exactly. A leaf's centre is found only for a step the A\* keeps.
  Built in #230 (decision 478): the leg's A\* is the library's, unchanged.
- **An edit rebuilds one storage tile's pieces and the tree above the pieces whole** (decided 2026-11-12,
  decision 432; #129; it amends decision 426's border trees and outside summaries, which go). A storage tile holds
  its pieces, its portals and its intra-piece tables and nothing of the outside; the levels above α = 0 are one
  α-tree over the piece graph, the same tree since the regions are its leaves (~2 650 pieces, ~28 000 portal
  edges, ~1 000 nodes on 2048²), and region identity is the union-find of that same pass. An edit rebuilds the
  tiles touched (a flood fill of the pieces, the portals of their four borders re-bucketed, the intra-piece
  Dijkstras, 1 to 2 ms a tile estimated in C++) then the piece tree and the union-find whole, one counting-sort
  Kruskal over the portal edges, about 50 to 100 µs on 2048², once a tick for every tile edited in it; what it
  costs grows with the map's portals, about 2 ms on 8192², never with the edit's length. Nothing stored tells of
  the outside, so the stale-summary trap the lab found can't exist. Set aside: A, the JMIV machinery the lab
  validated (per tile a local tree, border trees and an outside summary, an edit re-inserting the neighbours whose
  border tree changed, 1 to 2 ms each), made for trees whose leaves are pixels and whose nodes number millions;
  here everything above the pieces is a thousand nodes, and A pays the same union-find anyway. A stays the
  fallback if decision 427's profile ever ranks the global pass. In flight: an edit is sequenced with the
  searches, every search asked before it finishing on the old map before it applies, every one asked after
  running on the new, the sim's thread draining the path workers at the edit, so an answer never depends on thread
  timing (decision 415); the memoised portal sequences are dropped, all of them at first, rebuilt lazily; a walker
  keeps its step and asks on from where it stands at its next ask (decision 427), a loaded step across a tile that
  became uncrossable let go as `Walking.Step` does since #119, so a unit on the wrong side of a new wall stops at
  its step's end and its next ask finds no route; the hauling fields update in place from the portal edges the
  edit changed, as for a source added or removed, a full tree (9 to 28 ms on 2048²) the fallback if the profile
  says the update costs more than it saves.
  Built in m5a (#130): the tables of a storage tile are its own (`Hierarchy::Storage`: each leaf's piece, the
  portals whose lower leaf is the tile's, its nodes and their edges), and above them, whole, `Hierarchy::join`:
  the portals sorted by the gap between their two pieces' costs, a counting sort, equal gaps in the portals'
  order; the pieces joined at no gap are the regions, each greater gap that joins some makes a node of the tree
  over them, and what's joined at the end is each piece's reach, a set named by its lowest piece. The edit itself
  is m5c's.
  Built in m5c (#133). `loum_mosaic_edit(mosaic, left, top, width, height, costs, length, footprints)`: a
  rectangle of tiles and their costs, a kind's rectangle after another's; the footprints null until m5b, as
  `loum_mosaic_new`'s, the sub-tile leaves not being built. For each kind, the build's own steps for the storage
  tiles the edit reaches alone: those a cost changes in are cut again; the tiles holding a step that reads them
  have their portals looked for again, which is the tile, those to its west and its east and the three above it,
  a diagonal's cost counting the two tiles beside it; where a tile's portals changed, the tiles they stand on,
  itself, the one to its east and the three below, are given their nodes again; those and the tiles whose costs
  changed have their tables worked out again; a tile left as it was keeps its tables but for the nodes' numbers,
  which are by storage tile, given again in one pass over the edges when some tile's nodes changed; then the
  join, whole. Costs the tiles have already rebuild nothing. An edit that runs out of memory leaves the mosaic
  spoiled, no leaf of it crossed and its hash 0, never tables half rebuilt. The kernel takes the edit's turn
  itself: once an edit waits no search starts, it waits for those running to end, and keeps their states' lock
  until the tables are rebuilt, each state then made to fit the nodes there now are, with nothing remembered. In C#, `Map.Edit` is Loum's alone, and a
  game edits through `PathSearches.Edit`, which first has every request asked and not yet searched searched on
  the map as it was, by the sim's thread, waiting for what a worker began: what was asked before an edit is the
  old map's answer, on whatever tick it's due, what's asked after the new one's (tested with no worker, with
  workers, and with workers holding what they took; Messy's sims alike tick by tick through four edits at 1 and
  4 threads, with 0, 3 and 7 path workers and with them held, under each search). Under JPSW `GridMap` keeps the
  map's costs and makes each kind an edit changes a new grid, the old one freed first (decision 433).
  The game: `SetTerrain(x, y, width, height, terrain)`, a rectangle of tiles and a `Ref<TerrainEntry>`, run by
  the walk first in its tick, before that tick's orders are given to their units: `MessyMap`'s tiles, then the
  routes, in bands of whole storage tiles' rows, about 1 MB of costs each, so a large rectangle rebuilds each
  storage tile once. A rectangle that isn't whole on the map, or a terrain that is none
  of the data's, is a `CommandRejected` (`TerrainRefusal`); the terrain the tiles have already changes nothing.
  No unit is looked at for an edit. A walker keeps its step, and its next way on is the edited map's; where the
  line to its waypoint is cut, it stands at the end of the last step it could take and asks its way on from there,
  the answer the delay later, or stands for good where `Map.Reaches` says no route leaves for its goal; a step
  through a tile the edit closed is let go where the unit stands (#119); and a way on asked before the edit whose
  first leg the edit closed leads nowhere when it's taken, so it's asked again there. A walker cut off by a load onto another
  map does the same, where #119 had it stand for good. An order no route answers is refused the tick it runs,
  `Unreachable`, as before (decision 425), by `Map.Reaches` on the map as edited: a label compare under the
  Mosaic, the areas of the grid made anew under JPSW. A unit on a tile its kind can no longer cross is moved off
  it (decision 442, its own note below). `run --edit x,y,width,height terrain [--at tick]` sends one, and prints
  it, each walker `rerouted` where its way is cut and it asks on, and each `stopped` for want of a route. Nothing of the sim says a way was cut, so `run`'s watcher tells it from the walks
  and the map: a unit standing off the waypoint it was walking to, the straight line there no longer open
  (`MessyMap.Open`), or standing on it and asking again, its way on due later than the one it waited for. A walker
  whose later legs alone change isn't said, no route being kept (decision 416): its next way on is simply
  another. The presenter draws the edited tiles again, and F1, F2 and F3 follow
  (`MessyMap.Edits`); its smoke run walls a gap while a unit walks to it, and checks it stops before the wall,
  that an order across is refused, and what F3 then draws.
  Measured (`-- edits mosaic 512`, `2048`, `-- edits jpsw 512`, `2048`, each its own process, the median of 21,
  twice, on a machine running other builds), on the routes benchmark's map and the same generator's at 2048 a
  side (2,534 pieces, 26,506 portals, built in 4.5 s; 257 ms at 512): a wall of 20 tiles sealing a corridor
  rebuilds 1 storage tile, 2.1 ms a call on 512² and 0.85 ms on 2048², of which the whole pass is 0.03 and 0.58
  ms; one tile shut in the middle of a piece rebuilds 1 storage tile, 3.9 to 4.1 ms and 4.5 to 4.7 ms, the whole
  pass 0.04 and 0.65 to 0.9 ms; each undoing costs what its edit did. A storage tile's own cost is its tables, a
  Dijkstra a node: 0.26 to 4 ms by how many nodes its pieces have. The whole pass is 0.6 ms on 2048² where this
  decision counted 50 to 100 µs: it grows with the portals as said, 22 ns each, most of it each portal's two
  pieces read through their storage tiles' tables, and is left as it is. Under JPSW an edit is the grid made
  anew: 6 ms on 512², 0.11 s on 2048².
  Done in #142 (decisions 449 and 450, their notes below): a save holds the map, so a save taken after an edit
  loads back as it was; what follows is how it went before. Not done then: no save held the map, so a save taken
  after an edit didn't load back as it was. Checked with saves of the generated map, an edit at tick 20, saved at tick 40, on the same build and
  data, each loaded by `run --load` and by `run --load --dev`, under the search it was saved under: under the
  Mosaic, an edit that changed what a tile costs a kind in use (grass to rock) is refused, `MapTablesMismatch`,
  the tables' hash not the unedited map's, and a `--dev` load says so and carries on, on the unedited map; but an
  edit that changed no such cost (water to rock, both crossed by nothing) leaves the tables' hash as it was, so
  both loads take the save with no word, onto the unedited terrain (the same edit sent after the load changes its
  tiles again). Under JPSW, which hashes nothing, every such save loads onto the unedited map with no word. `save
  info` says its checks pass in all four, the map being a load's to build. A save of another build or other data,
  loaded by name, compares no hash (decision 428's note), so it loads onto the unedited map under either search
  (read in `SaveLoad.cs`, not run). A hot reload loses the edits the same way.
  For that step to settle too: a way on asked before an edit and due after it is the old map's, which a load
  between the two, asking again of the map it has, wouldn't give, so the grid alone doesn't make such a save go on
  as the run it was taken from. Several edits in one tick each run the whole pass, where this decision has it
  once a tick. The hauling fields are m5d's.
  With m4 merged (decision 437): a tile under a footprint keeps its mask through an edit and stays 0 in the costs
  both searches are edited with, whatever terrain it's given; an order's point is moved off a closed tile first
  (decisions 425 and 440), and refused only when no route reaches where it was moved to.
  Built in #230 (decision 478): an edit is the library's, then a refit of every search state, the wrapper keeping the
  edit's turn (`src/kernels/mosaic.cpp`). One whose memory can't be had spoils the map: every call that reads its
  tables is then `LOUM_OUT_OF_MEMORY`, its costs, masks and objects still read back (mosaic#3's Q-B), where the old
  kernel answered no route.
- **JPSW stays beside the m5 kernel, frozen, behind the one `Map` interface, chosen by a switch** (decided
  2026-11-12, decision 433; it amends decision 429, whose `loum_path` and `PathGrid` stay). Both answer the same
  `Loum.Core.Map` calls, so no game code knows which did; `--search jpsw` on the CLI and in the presenter's dev
  builds picks JPSW, the kernel being the default, so the two are watched side by side on the same map, the same
  orders and F2's overlay. JPSW gets no new feature: it routes on the tile grid as today, a tile a footprint
  touches blocked whole where the kernel's leaves thread between the trunks (what the lab did to compare them);
  its grid is immutable, so under the switch a map edit makes a new one, seconds on 2048², slow and right;
  reachability under it is a search, as `Reaches` today; the hauling field is the kernel's, so under the switch
  the hauling system asks a search per hauler. Each search is a pure function of its map, so decision 415 holds
  under either; the checksum runs (decision 384) compare a build against itself under the default only. What the
  switch compares is routes, their time and their memory on the same orders, the lab's claim (round 2: the kernel
  1.6 to 3.1× faster at the median on Messy's maps, JPSW 1.5 to 3× faster on grids of one cost, the kernel 100×
  lighter allocated), never the features JPSW never had. Set aside: B, JPSW kept only as a `path compare` command
  running both on the same pairs, numbers without the game; C, JPSW retired, decision 429's first wording, since
  the work in it is good and the comparison is what makes the kernel's numbers the game's.
  Built in m5a (#130). `GridMap` is JPSW behind `Map`: a `PathGrid` a kind, unchanged, a point floored to its
  tile and a route's tiles given back as their centres; `Reaches` is the areas a grid works out when it's made, as
  before, not a search; `TablesHash` is 0, so a save holds no tables' hash under it and the checksums are what
  they were before the Mosaic. `run --search mosaic|jpsw`, and `-- --search` after Godot's own arguments in a dev
  build of the presenter. A save made under one search is refused under the other by a load of the same build and
  data, the tables' hashes being other (decision 428's note): `--dev` loads it with a warning, to watch both from
  one save. The walk's tests run under the Mosaic, as the game; those of the cheapest route, and of a load onto
  another map than the save's, which the Mosaic's hash refuses, under JPSW; the route of a seed is pinned under
  each.
  Since then CI also runs one checksum run under `--search jpsw`, compared apart, Linux's against Windows'.
  Built in #228 (decision 478): a third search, `--search mosaic2`, the Mosaic library, in `run` and in the presenter's
  dev builds, beside `mosaic`, which stays the default; its checksums, tables hashes and saves are the Mosaic's, so CI
  runs every Mosaic checksum run again under it and compares the two in the same folder, not apart.
  Built in #230 (decision 478): `--search mosaic2` is gone, `mosaic` being the library; CI's checksum runs are as
  before #228, the Mosaic's compared together and one under JPSW compared apart.
- **The m5 kernel is the Mosaic, and it ships with its debug view** (decided 2026-11-12, decision 434). The map
  as pieces of one colour each, a region's cost its colour: the native handle is `loum_mosaic` (decision 429's
  `loum_map` renamed, its calls `loum_mosaic_*`), the C# implementation behind `Loum.Core.Map` is `Mosaic`, the
  switch of decision 433 is `--search mosaic`, the default, against `--search jpsw`; "region" stays the word for a
  thing inside it. Set aside: Quilt, the lab's own words (pieces, seams, stitched legs), playful; Regions, plain
  but a word the sim already uses for many things. The debug view is part of the kernel's first step, dev builds
  only like F1 and F2 (#111): F3, the structure, every piece tinted by its region's cost and outlined, the storage
  tiles' borders faint, the portals short bars across region borders, the selected unit's portal sequence a chain
  through them with the leg it walks now marked, every piece it can't reach hatched, and under `--search jpsw`
  the tile grid alone; F4, the fields, pieces tinted by the stockpile owning them in the hauling field, shaded by
  distance, the sources marked. The headless smoke run checks both overlays draw, as it checks the map's cells.
  Built in m5a (#130): F3, `Messy/Presenter/MosaicView.cs`, dev builds only. Each tile tinted by what its
  piece's region costs, a line on every tile edge between two pieces, the storage tiles' edges faint, each portal
  a short bar across its step; for the selected unit, the leg it walks now and its route's chain through the
  portals it crosses, and every piece it can't reach hatched; under `--search jpsw`, the tile grid alone. It reads
  the structure once, through `SimSession.Structure` (`MapStructure`: each tile's piece and its region's cost, the
  portals), and the unit's chain when it moved, through `SimSession.Chain` (`MapChain`: `Map.Route`'s turns from
  its next waypoint, the portals among them, the pieces it reaches by `Map.Reaches`), both absent from a release
  build; the game's walk says its map and how a unit walks it (`IMapSource`). F1 is as it was under both
  searches: a unit's waypoints, each asked as the walk will ask it, now through `Map.WayOn`, so the route shown
  is still the one walked, pulled straight; `Map.Route`, every leg, is F3's chain and the tests'. The smoke run
  reads what each view drew, counted in its `_Draw`, which Godot does call headless, after pressing F3 and F1:
  pieces, outlines, bars and no grid under the Mosaic, with the chain once the unit walks; the grid and nothing
  else under `-- --smoke --search jpsw`. F4, the fields, is m5d's.
  Built in #230 (decision 478): `loum_mosaic` and `Mosaic` are the library's, the views (`Pieces`, `LeafPieces`,
  `Portals`, `Box`) read from it; #228's `MosaicMap` and `Mosaic2` are folded back into `Mosaic`.
- **The movement steps after m3: m4 the footprints, m5 the Mosaic, m6 the avoidance, flow fields set aside**
  (decided 2026-11-12, decision 435; it amends decisions 411 and 426, which both named an m4). m4: trunks and
  boulders as 4×4 masks in the data, the map, the save and the presenter, JPSW blocking a masked tile whole
  (decision 433). m5, the Mosaic, in steps: m5a the build, the way-on, the tables hash, the `--search` switch,
  F1 under both searches and F3, on maps whose leaves are all tiles; m5b the sub-tile leaves; m5c edits,
  reachability and the Dev check; m5d the hauling fields and F4, with a CLI demo, the game's haulers a later
  slice; m5e the Tracy profile, a zone a part, and the side-by-side numbers posted. m6: decision 411's avoidance
  trial, then PIBT, unchanged in content. Flow fields: set aside, the hauling field on the portal graph being the
  field the colony needs and crowds m6's. m4 runs beside m5a; m5b needs both.
  Built in m4 (#131): the map holds the map objects placed on it (`MessyMap.Placed`, a tile and a map object each)
  and, sparse, each masked tile's 4×4 mask (`MessyMap.Mask(x, y)`, the bit `4 sy + sx`, the masks of objects
  sharing a tile joined, a footprint's tiles off the map left out), with a bit a tile saying which have one. The
  throwaway generator (decision 412), after the terrain and from the same stream, puts on each tile any unit can
  stand on, row by row, a `tree` on 5 % and a `boulder` on 1 % (`MessyMap.Placing`, keys and shares in its code as
  the terrains' are); `check` says at the first map object, by key, that one is missing or has no footprint, and the
  generator refuses it too. A masked tile costs every kind of movement 0, whole, until m5b: in the costs JPSW and
  the Mosaic are built from, in the walk's pace and lines, and where units start, are placed and are sent; a map
  without masks walks exactly as before, a test folding every unit's walk on such a map checking it against the
  build before m4. An order whose point is on a masked tile, on a blocked sub-tile or beside it, goes to the
  nearest tile crossed, as on rock (decision 440). No save held the masks: they came again from the seed with the terrain, until decision
  438's step (#142, decision 449), since which a save holds where each object stands and the masks are made again. A save taken before m4 is another build's, so it loads by name, under either search, plain or
  `--dev`, onto the seed's map as m4 makes it, trees and boulders included, with the notes of the names it doesn't
  hold and no warning of the map: a unit then standing on a masked tile is moved by the load's repair to the
  nearest tile it crosses. The presenter draws each placed object from its scene by its key (`ObjectsView`, `Art/Objects/`), a
  placeholder of flat diamonds on its blocked sub-tiles through the projection, a child of the units' node and
  Y-sorted with them by the front corner of what it blocks; F2 darkens and strokes each blocked sub-tile over its
  hatched tile. The smoke run counts both, under either search.
- **A short route is searched tile by tile in a box round its two ends, beside the Mosaic's portals** (decided
  2026-11-12, decision 436; hierarchy-lab's round 3, #140, and the m5a review, #136). The Mosaic's routes are the
  cheapest through its portals, one a border stretch of 8 leaves: over 512 tiles that costs 1.5 to 3.1 % more than
  the cheapest there is, under 64 tiles 3.1 to 5.0 % on the public weighted maps and 25 % on a map whose pieces
  are a few tiles wide, two ends in neighbouring pieces sent through the one portal between them; and under 64
  tiles the Mosaic is the slowest search measured (43.9 µs against JPSW's 11.3 and DTA's 15.4 on the Warcraft 3
  maps), paying the join to the portals at both ends for a route a direct search finds sooner. So when the two
  ends are close, the Mosaic's own A* over the leaves (decision 431's, with its state and its tie-breaks) searches
  the box round both ends, grown by a margin, and its route is the answer where it costs no more than the
  portals' one, the portals' otherwise (a detour out of the box stays found). How close is close and how wide the
  margin are measured, starting from one storage tile, 64 tiles, and 8: the issue reports where time and cost
  cross and the kernel keeps one pair of numbers, not a knob in the data. Nothing of the tables, their hash, the
  save or decision 415's contract changes: the answer is still the way on, whole turns, the same on every machine
  (decision 430), and a walk still arrives for no more than its first answer promised. Chosen over A, the
  corridor refinement (decision 427's option C: the leaves of the pieces the portal chain crosses searched again),
  which the lab measured at 2 to 7 ms more a long route for 1.2 % of its cost and which doesn't help where pieces
  are a few tiles wide, the cheapest route lying outside so thin a corridor; over B, sliding each crossing along
  its portal's 8 leaves, unmeasured and no help to the short routes either; and over JPSW as the refiner, frozen
  (decision 433), blind to m5b's sub-tile leaves, its jumps leaving any box and its state 15 MB a search. A and B
  stay open for the long routes, judged on m5e's profile.
  Built in #141, as decision 447 refines it: the box is the square round the goal, its note below.
- **A footprint is drawn by the artist as a collision shape and reaches the sim as a mask in the data, made by
  one engine-agnostic function** (decided 2026-11-12, decision 437; it settles the data of decision 435's m4). The
  artist draws what a trunk or a boulder blocks once, as a collision shape on the element's art; a tool in the
  engine's editor (Godot's today, in the kit, `addons/loum_godot/`) reads the shape, turns it into polygons in the
  sim's own square grid, milli-tiles from the element's tile (through `Loum.Presentation.Isometric`, the one
  conversion there is), and hands them to one function of Loum that knows no engine: polygons in, each a closed
  ring of whole-number vertices, masks out, a 4×4 mask for each tile the shape touches, placed from the element's
  tile. A sub-tile is blocked when a polygon covers its centre (125, 375, 625 or 875 milli-tiles each way), by
  the even-odd rule in whole numbers, a centre on an edge counting as covered, so the same shape gives the same
  mask on every machine and in every engine; a circle or a capsule is the engine tool's to cut into vertices. A
  Unity game would write the same few lines round its own colliders and call the same function. The tool writes
  the masks into the data as the map object's `footprint` trait, committed like any value: the sim, `check`, CI
  and a save read the data and never an engine, which a headless run doesn't have. A shape and its committed
  mask that differ are a failure of the presenter's smoke run, naming the element (local, Godot not being on the
  CI runners); how the tool writes into the data without disturbing what is written by hand is the m4 plan's.
  Chosen over A, the mask typed by hand in the data (the art and the sim disagree silently, and nobody draws 16
  bits), and C, the presenter reading the shape and sending it to the sim at run time (no footprint headless, in
  CI or at load, and the sim depending on its presenter).
  Built in m4 (#131): the function is `Loum.Presentation.Footprints.Of`, shapes in, each a list of rings of
  `(int X, int Y)` vertices (decision 439), milli-tiles from the corner of the element's tile at its lowest x and y, a `Footprint` out (null when
  nothing is covered): `From`, the first tile of the block from the element's own (a `TileOffset`), and `Masks`, a
  `TileMasks` of up to 16 tiles a side, both in `Loum.Values` so the data, the sim and a presenter read them. It
  lives in `Loum.Presentation` because the engine's tools call it beside `Isometric` and the sim never does, and
  takes no `Loum.Core` type, which a presenter's profile bans; it is whole numbers only. The even-odd rule runs over
  a shape's rings, the shapes joined (decision 439); a ring of fewer than three vertices, or with all of them
  on one line, covers nothing, its edges included; a vertex past a million milli-tiles, or a covered block wider than
  16 tiles, or shapes whose box spans more than 64 (a bound on work and memory), is refused. The data's `footprint` is a trait of a map object (`map_objects:`, now declared, its entries'
  name, description and icon moved into a `look`), `{ from: [x, y], rows: [...] }`: two field kinds new to
  `Loum.Authoring`, a tile (`TileOffset`, each from -16 to 16) and rows of sub-tiles (`TileMasks`, `x` blocked and
  `.` free, four a tile each way, from the lowest y, read and written by `TileMasks.FromRows` and `ToRows`, baked as
  `TileMasks.Of` the rows), each a line of the dump. `check` refuses rows of the wrong count or length or with
  another character at the field, and a footprint blocking nothing at its map object. The trait has a `Bake` that
  sets nothing, the map reading every footprint from the data as it's made (`MessyObjects`). Until the editor tool
  (#143) writes them, the tree's (one sub-tile) and the boulder's (four) are placeholders typed in `GD.yaml` and
  marked so; the smoke run's comparison of shape and mask comes with the tool.
  Built in #143: the Godot side (`addons/loum_godot/Editor/`) reads the `CollisionShape2D` and `CollisionPolygon2D`
  nodes of each element scene's `StaticBody2D`, its origin the centre of the element's tile, its root unturned and
  unscaled (refused otherwise), and hands their rings, cut by `ShapeOutlines` (32 vertices from a table for a circle or
  a capsule) through `Affine` (each node's transform from its parts, a quarter turn exact) and `Isometric.ShapeVertex`
  (the nearest whole milli-tile), as JSON on standard input to the game's program, `Messy/Cli footprints <data folder>
  -` (`Loum.Presentation.FootprintCommand`, the door a Unity tool uses too), which runs `Footprints.Of` and writes what
  decision 441 says. The program is the one every build of the Godot project publishes, in the folder named by
  `artifacts/server/platform.txt`; it warns when built from older sources (decision 233's stamp). Project > Tools >
  Write footprints, its toolbar button, or headless, `res://addons/loum_godot/Editor/EditorTools.tscn -- footprints`;
  never on Play or on save; the game names its side in `project.godot` (`loum/editor/game`, an `EditorGame`), and all
  of it is under `#if TOOLS`. The tree's and the boulder's masks are the tool's output from `Tree.tscn` (a circle) and
  `Boulder.tscn` (a capsule turned a quarter), the same as m4's placeholders; the smoke run, in an editor's build,
  compares each scene's shapes through the same path with its data's mask and fails naming the element.
- **A save holds the map's grid** (decided 2026-11-12, decision 438; it answers question 5 of #85, met in m5c,
  #133, and it makes true what decision 428 presumed). Every tile's terrain is written in the save, and with m4
  what footprints sit where, so a load builds the map the save was taken on, never the generator's again: an
  edit in play (m5c's `SetTerrain`) survives a save, a hot reload and a change of generator, and the Mosaic's
  tables hash (decision 428) is checked against tables built from the saved grid. The checksum covers it and
  `save dump` prints it. Chosen over B, the save holding the edits only, replayed over the generated map (small,
  but every save then breaks when the generator changes, and the generator is to be rewritten), and C, nothing
  (a save after an edit refused under the Mosaic by its hash and loaded wrong, silently, under JPSW). Its own
  step after m5c, where the terrain lives as sim state being its plan's first question; m5c ships before it with
  that gap said in its PR: until this step lands, a save taken after an edit doesn't load right.
  Built in #142, as decisions 449 and 450 say (their notes).
- **A footprint's shapes are joined: a sub-tile is blocked when any one of them covers its centre** (decided
  2026-11-12, decision 439; it makes decision 437's rule exact, after the review of m4, #144). The function takes a
  list of shapes, each a list of rings: inside one shape the even-odd rule holds over its rings, so a ring inside
  another is a hole; between shapes the masks are joined, so a trunk's circle and a root's box that overlap block
  both, overlap included. Chosen over the even-odd rule over every ring at once, as m4 first built it, where two
  shapes that overlap cancel there and leave a hole nobody drew, each engine's tool then having to merge its
  shapes before the call.
  Built in m4 (#131, #144): `Footprints.Of(shapes)`, each shape's rings by the even-odd rule, the shapes' masks joined,
  the 16-tile and 64-tile limits on all of them together.
- **An order onto a tile a footprint stands on is moved to the nearest place the unit can reach, never refused**
  (decided 2026-11-12, decision 440; decision 425's rule kept, after the review of m4, #144). Whether the click
  lands on the trunk's own sub-tile or beside it on the same tile, the order goes where an order onto rock goes
  (decision 425): the nearest crossable place, the tile whole being uncrossable until m5b, the free sub-tiles
  crossable after it, a click on the trunk itself then going to the nearest free sub-tile. No refusal reason of
  its own: `MoveRefusal.Blocked`, which m4 first added, goes. Chosen over refusing both (a click that does
  nothing, where the same click on rock moves the unit) and over m4's first form, the trunk's sub-tile refused
  and the rest of its tile moved, one tile answering two ways.
  Built in m4 (#131, #144): `MoveRefusal.Blocked` gone; an order onto a masked tile goes through `MessyMap.Reachable`
  as onto rock, a test checking clicks on the trunk, its corner and beside it each land where one onto rock would.
  Built in the m5c follow-ups (#150): a walk under way follows the rule too. A walker whose goal is on a tile a
  terrain edit of the tick makes uncrossable for its kind has its goal moved, on that tick, where an order onto it
  goes (`MessyMap.Reachable`), given as an order of that tick is (`Walking.Order`, `Give`'s own path), after the
  unit's tick is walked and before the tick's orders, so a player's order of the same tick has the last word; it
  walks on there, its way on asked again toward the new goal with the tick it was due on. Where no route leads
  there, it's refused as that order would be and the unit goes on as it was, stopping where its way ends. The goal
  is read before the unit is moved off a tile the same edit closed (decision 442), which would let it go. Tested
  under both searches: the goal's tile turned to rock while the unit walks, and it arrives at the next tile's
  edge; and a player's order of that tick followed instead.
- **What a tool generates lives in a file of its own, which the tool rewrites whole; footprints are a section,
  `footprints:`, keyed by map object** (decided 2026-11-12, decision 441; it amends decision 437's `footprint`
  trait, after the review of the Godot tool, #147). The masks leave the hand-written entries: the Godot tool, or
  the `footprints` verb of Messy's program, writes `Generated/footprints.yaml` in the data folder it is given, one
  entry a map object, `{ from, rows }` (`from` written only when it isn't `[0, 0]`), sorted by key, the file
  rewritten whole, the same bytes on every machine, a header saying it is generated and not to be edited.
  `check` refuses a key that names no map object and a map object the map generator places that has no
  footprint. A section of its own needs no new merge rule (decision 70: an id is unique within its section across
  files), where the trait in a second file would have had one entry's traits come from two files. Nothing writes
  into a file a person writes, so comments, layout and an editor holding the file open are never at stake. Mods
  (decision 83): a mod adding a map object ships its own generated file beside its entries, made by the same tool
  or verb pointed at its folder; a footprint for one of ours in a mod is an id of ours in a mod, an error, until
  field-by-field overrides come. Chosen over the trait written in place in `GD.yaml` (#147's first form: a writer
  that must keep every other byte of a hand-written file, a file that grows with what nobody reads by hand) and
  over the trait's value split across two files (a new merge rule for one entry's traits, its places in the
  language server, `traits` and mods).
  Built in #147: `footprints:` is Messy's `FootprintEntry` (`from`, a tile, optional and `[0, 0]` when absent;
  `rows`), keyed by map object; `check` refuses a key naming no map object at its rows, a map object the generator
  places without a footprint at that map object, and a footprint blocking nothing. `FootprintCommand` reads the folder
  merged but unchecked (a missing footprint is the error a run is there to fix, so a first footprint is written in one
  run), keeps the entries it isn't given, and rewrites `Generated/footprints.yaml` whole: a header, `from` only when it
  isn't `[0, 0]`, the rows on one line for a tile's height and a line each beyond, LF, no byte order mark, written only
  when its text changes, beside its target (a symbolic link's) with its mode and then moved over it, a read-only file
  refused. The in-place trait writer of #147's first form is gone. A save from before loads by name, the new section's
  bits noted as new, as m4's did.
- **A unit standing on a tile an edit closes is moved to the nearest place it can cross** (decided 2026-11-12,
  decision 442; the review of m5c, #146). When a terrain edit makes a unit's tile uncrossable for its kind of
  movement, the unit steps, on the tick the edit applies, to the nearest crossable place, by the rule a load's
  repair already uses (`Walking.Repair`, `MessyMap.Reachable`) and an order's goal on an uncrossable tile follows
  (decisions 425 and 440); a walker keeps its goal and asks on from there; with nowhere crossable within reach it
  stands where it is, as now, and says so. Chosen over refusing an edit while a unit stands on a tile it would
  close (every feature that changes terrain then checks for units, and a player's wall fails for a unit passing
  by) and over leaving the unit standing for good (m5c's first form: its orders all refused, a unit lost until the
  wall comes down).
  Built in m5c (#133, #146): `SetTerrain` notes each rectangle it changed, and the walk's pass, before a unit's
  tick is walked, moves each unit standing on a tile of one that its kind no longer crosses to
  `MessyMap.Reachable`'s place, the nearest point of the tile whose nearest point is nearest, as the repair does: a
  walker keeps its goal and asks its way on from there, the answer the delay later, or stands, its goal let go,
  where no route is left; a unit standing on its goal stands on the new place. "Nowhere within reach" is
  `Reachable`'s own: no tile of the map its kind crosses, where the unit stands as before and its orders are
  refused `NoWalkableTile`. On the sim's thread, from the map alone, so alike at any threads and path workers
  (tested at 1 and 4 threads, 0 and 3 path workers, under each search), and allocating nothing beyond the edit's
  own rebuild (`MovementEditAllocationTests`). `run --edit` prints each unit moved, `moved from a to b`, and each
  left on a closed tile, `stays at a`, telling them from where the units on the rectangle stood when it was sent.
  Built in the m5c follow-ups (#150): a unit left on a closed tile because its kind crossed no tile anywhere is
  looked at again. When an edit makes a kind go from crossing no tile of the map to crossing some (`MessyMap.Crossable`,
  kept per kind by the walk), every unit of that kind on a tile it can't cross is moved on that tick by the same
  rule, wherever it stands, inside the rectangle or not. Tested under both searches: the whole map rock, then a
  patch of grass, each unit moved to the patch's nearest point and taking orders again; a second patch moves
  nobody.
- **An object scene's footprint follows its colliders by itself, on save, when its box is ticked** (decided
  2026-11-12, decision 443; it carries decisions 437 and 441 into the editor). The root of each map object's
  scene (`MapObjectMarker`) has a box, "Footprint from colliders", ticked by default on a new scene. While it is
  ticked, the editor reads the collision shapes on that node and its children, draws the sub-tiles they block over
  the art as the shapes are edited, and on saving the scene writes that element's mask into the generated file
  (`Generated/footprints.yaml`, decision 441) when it differs, through the same door as Write footprints, which
  stays for every element at once and for headless runs. A ticked scene whose colliders are all gone or disabled
  has its footprint removed on save: the shapes are the truth, and unticking keeps a mask with no shape. The
  designer is told whenever an object has no collider: a warning on the node in the scene tree, a line on save,
  and Write footprints' report; `check` then names an object the map generator places that has no footprint.
  Chosen over a warning with the write on a button (the art and the data apart until someone clicks) and over the
  menu tool alone (the designer must remember it; the smoke run the only catch), and, for a ticked scene left
  without colliders, over keeping its old footprint until the smoke run fails.
  Built in #149: the box is the kit's `FootprintNode` (`addons/loum_godot/`, `[Tool]`), `FootprintFromColliders`,
  true unless unticked, which `MapObjectMarker` derives; `Tree.tscn` and `Boulder.tscn` ticked, `Unknown.tscn` (no
  element's) unticked. In the editor only it adds an internal child, `FootprintPreview`, which reads the colliders
  five times a second through `FootprintShapes.Read` and `Footprints.Of` at the data's sub-tiles as the build baked
  them (`EditorGame.SubTiles`, Messy's `MessyObjects.SubTilesOf`), draws the sub-tiles they block over the art, the
  element at a tile's centre, and gives the node's warnings: no collider, a shape the tool refuses or blocking
  nothing (and that the build fails, when the map places it, `EditorGame.Placed`), a scene in no element's list, a
  footprint out of date: what the colliders give isn't what `Generated/footprints.yaml` holds, read from the file
  (`FootprintCommand.Current`, the entry as the command writes it), so a failed save, an assembly reload or a run of
  the menu tool each count. The plugin's `SceneSaved` runs `FootprintSave`, which tells an object's scene from any
  other by its root's script in the scene's state (no load from disk nor instance for the others); for a ticked
  scene, its element, found in `EditorGame.Footprinted` by its path, read from the file just saved and sent alone
  to the game's `footprints` command, which writes only what changed, in the background (decision 448, built in
  #158); with no collider it's sent with no shape,
  `"shapes": []`, which the command now takes as its footprint removed (said `removed`, the last one leaving
  `footprints: { types: {} }`, no file made for nothing; a removal of an element the map places says the build then
  fails). The Output panel says each line, a failure as a warning; the scene is saved anyway. Write footprints leaves an unticked element as it is and removes a
  ticked one's footprint when it has no collider, as a save does; the smoke run skips an unticked element and fails a
  ticked one without a collider that keeps a footprint, and saves the tree's scene through `FootprintSave` on a copy
  of the data: moved a tile, out of date then written; unticked, the file unchanged; its collider disabled, warned
  (the build failing) and removed; two saves in turn through `DataWrites`, neither written when they return,
  the second's shape kept; and tells the Unknown scene's root from the main scene's.
- **A map object stands anywhere, to the milli-tile; its mask is made from its shape where it stands** (decided
  2026-11-12, decision 444; it amends decisions 437 and 441, after m4, #144). The map generator draws each placed
  object's position in milli-tiles from the seed, and the presenter draws its art there. What it blocks is its
  shape's vertices moved to that position, through the one engine-agnostic function (decision 437), so the
  blocked sub-tiles follow the drawn trunk as closely as the sub-tile grid allows. The generated file
  (`Generated/footprints.yaml`) therefore holds each element's shapes, rings of whole-number vertices in
  milli-tiles from its own origin, beside the mask they give at rest, kept for a readable diff; the function moves
  to where the sim may call it. A save holds each placed object's position in milli-tiles (decision 438's step).
  Chosen over offsets in whole sub-tiles, the mask shifted (no shapes needed, but the blocking up to a quarter tile
  from the drawn trunk where art is placed freely), and over one spot a tile (every tree on the same sub-tile, a
  pattern on the map and units always passing on the same side). Rotated or mirrored variants of an element stay
  possible on its shapes, decided when wanted.
  Built in #152: the function is `Loum.Values.Footprints.Of(subTiles, shapes, at)`, moved out of
  `Loum.Presentation` into `Loum.Values` beside what it makes (`Footprint`, `TileMasks`) and the data's own `Shapes`
  (decision A1: `Loum.Values` is the namespace both the sim, `Messy.Game`, and every presenter and engine tool may
  use; the presenter's ban list is unchanged). `Shapes` holds the rings as given, in whole milli-tiles from the
  element's origin (each within a million), and the rings that enclose something, doubled, so a sub-tile's centre is a
  whole number at every size; `at` is a point in milli-tiles (within a billion either way), and the footprint's `From`
  is a tile of that frame. Decision 437's limit is held wherever the element stands: the box round its shapes spans
  less than 15 tiles a side (`Footprints.MaxSpan`), so it touches at most 16 at any point, and what `check` and the
  tool accept at a tile's centre the map takes everywhere (m4's covered-tiles limit and its 64-tile box, both measured
  where the element stood, go). The generated file holds each element's `shapes` (a ring a line), then `from` and `rows`,
  what they block standing at `Footprints.TileCentre`, (500, 500); `check` refuses rows or a `from` that aren't what
  the shapes give at the map's `sub_tiles`, saying what they give, and shapes blocking nothing there. The data's
  field kinds are `Shapes` and `TileRows` (rows of text, read against the map's sub-tiles by the game's check, the
  reader not knowing them), `TileMasks` no longer a field kind. `Isometric.ShapeVertex` gives milli-tiles from the
  scene's origin, so Tree.tscn's trunk is drawn round it and blocks the centre sub-tile at rest; Boulder.tscn's capsule
  blocks a cross of five. `FootprintCommand` takes where the data sets the sub-tiles (`("map", "sub_tiles")` for
  Messy), writes the rows of entries it isn't given again at them, and writes again an entry written before shapes
  were kept when its element is given (one not given is refused). The generator draws, for each tile any unit can
  stand on, its share, then for one placed a milli-tile along x and one along y, from the same stream; `MessyMap`
  holds each `PlacedObject` by its `Position`, masks what its shapes cover there (`MessyObjects.Footprint(place,
  at)`), joined with the others', cut at the map's edge. The presenter draws each object's scene at its point
  through `Isometric.MilliTilesToScreen`, Y-sorted by it, its placeholder on the sub-tiles it blocks there. No save
  holds the positions yet: they come back from the seed until decision 438's step (#142, which built it: decision
  449's note).
- **A tile's sub-tiles a side are the game's to set in its data; Messy's are five** (decided 2026-11-12, decision
  445; it amends decisions 426, 429 and 437, which fixed four). `map: { sub_tiles: 5 }`: where a footprint stands,
  a tile is cut into that many sub-tiles a side, the mask a tile holding as many bits squared, a sub-tile blocked
  when a shape covers its centre. The value is one of 2, 4, 5 and 8: a sub-tile a whole number of milli-tiles, a
  tile's mask within 64 bits; `check` refuses any other. Every value is tested every way it can be used (the mask
  function, the data's rows, the map, the Mosaic's sub-tile leaves and their numbers across the ABI, the save),
  not only Messy's. Five gives a tile a centre sub-tile, so a thin trunk at a tile's centre blocks one sub-tile,
  where four cut it at the corner of four; a sub-tile of 200 milli-tiles, and halved three times 25, a fortieth of
  a tile, whole numbers each, should the leaves later be cut finer along an object's outline (a lab round to come).
  Changing the value changes every mask: the tool writes the generated file again, and a save of the old value
  loads by name, as across any data change. Chosen over five fixed in Loum (another game on Loum given Messy's
  scale) and over four as built in m4 (no centre sub-tile; a quarter tile coarser, and halving it leaves the whole
  numbers at the second step).
  Built in #152: `map: { size, sub_tiles }`, `sub_tiles` required and read from 2 to 8, a value of 3, 6 or 7 refused at
  the first terrain by key (`map:` is a one-block section, which has no check yet), naming the four. `TileMasks`
  holds its `SubTiles` and a `ulong` a tile (bit `N × sy + sx`), its rows N a tile; `MessyMap.Mask` is a `ulong` and
  `MessyMap.SubTiles` the data's. Tested at 2, 4, 5 and 8: the function (centres, a shape moved by whole tiles and
  across a tile's border), the rows' round trip, `check` (rows written at another size refused), the command's rows,
  the map's masks, orders onto a mask moved and a walker round a wall of them (`FootprintTests`); the presenter's smoke
  run at each size by hand, the data's `sub_tiles` changed and Write footprints run (#152's PR). The Mosaic's
  sub-tile leaves and their numbering across the ABI (`LOUM_MOSAIC_LEAVES_PER_TILE`, 64 since m5b so that 8×8
  sub-tiles fit) are m5b's (#132).
  Built in #156: a one-block section now has a check of its own (decision 94's note), so a `sub_tiles` of 3, 6 or 7
  is refused at `map:`'s line, by `MapSettings.Check`, and the first terrain's check no longer says it. `check`'s
  error for shapes blocking nothing at a tile's centre says that's where they're measured, and at an even
  `sub_tiles` that the centre is the corner of four sub-tiles, their centres half a sub-tile off it along both axes,
  so a small shape round its origin can miss them all though placed off it it may block one; testing a second point was set aside (the rows are read at the
  centre, so a footprint blocking nothing there would have empty rows, and such a speck is likelier a mistake).
  Built in m5b (#132): the Mosaic's sub-tile leaves at the data's `sub_tiles`, named `tile * 64 + sub` across the ABI
  (`LOUM_MOSAIC_LEAVES_PER_TILE`, decision 429's note), a sub-tile's centre on the half milli-tile lattice (62.5
  milli-tiles at 8, floored to the milli-tile where a turn is given). Tested natively at 2, 4, 5 and 8: the leaves
  and their numbers, the portals' names, no step cutting a corner past a blocked sub-tile, and routes on wooded maps
  against an independent leaf graph built from a fine grid (`leaves_tests.cpp`); in C#, a cut tile's leaves and
  portals read back (`MapGroundTests`), and a map, its orders and its walkers at each size under both searches
  (`FootprintTests`).
- **A footprint's shapes span less than 15 tiles each way, so they touch at most 16 tiles wherever they stand**
  (decided 2026-11-12, decision 446; it replaces decision 437's limits). Decision 437 refused shapes covering more
  than 16 tiles standing at a tile's centre, or whose box spans more than 64; once decision 444 placed objects
  anywhere to the milli-tile, a shape that passed at the centre could reach a 17th tile standing elsewhere and fail
  when the map placed it. The limit is now on the shapes' box alone, whatever the position: less than 15,000
  milli-tiles each way, so `floor(a + 14 999) − floor(a) + 1` is at most 16 tiles at any `a`. `check` and the
  tool refuse wider shapes, naming the span. Shapes 15 to 16 tiles wide that the old rule took are refused; none of
  Messy's are near it. Chosen over checking every position a shape may stand at (the same bound, reached at a cost
  per placement) and over a larger bound (the mask table's 16 tiles a side stays).
- **A short route's box is a square round its goal, searched when the start is inside it** (decided 2026-11-14,
  decision 447; it refines decision 436, from #141's worker). Decision 436 searched the box round both ends grown
  by a margin; measured on 20,000 short trips over two maps, that breaks decision 415's contract: a box route can
  turn outside the reach, and asking again from that turn draws another box that may not hold the rest of the
  route, so 11 walks arrived 0.6 to 4.6 % dearer than their first answer promised and one never arrived, flipping
  between the box and the portals. Instead the box is a square of half-side H centred on the goal, and the box
  search answers when the start lies in it: every turn of its route lies in that same square, so asking again from
  any turn searches the same box and never comes out dearer, by construction. Reach and margin become the one
  number H, measured (16 to 128) and kept as a kernel constant, not a data knob; the rest of decision 436 holds
  (its route answers where it costs no more than the portals' one, a tie to the box). Measured: short routes 0.00 %
  over the cheapest on both maps, median 28 and 30 µs against master's 68 and 30, no walk dearer, none lost; its
  costs, a box with no route searched whole before the portals (95th percentile 409 µs against 250 on the lab
  map) and a larger search state (964 KB against 413), are weighed in the H sweep. Chosen over the box round both
  ends as decision 436 wrote it (its contract test would have to be weakened, and it was slower than master), and
  over that box falling back to the portals (still not guaranteed).
  Built in #141, `Loum/Native/src/kernels/mosaic.cpp`. H is `LOUM_MOSAIC_BOX`, 64, a constant of `loum_mosaic.h`
  with its reason in `mosaic.hpp`. `Search::choose` runs before the portals' search when the start is within H of
  the goal each way: decision 431's A\*, now one function over an area (`cheapest`), searches the box's leaves
  (`BoxArea`, every step a walker makes between two leaves of the box, a tie to the lower place as in a piece),
  and its route answers when it costs no more than the portals' one. The portals aren't searched when the box's
  route costs no more than the least any route leaving the box could (`outside`): a leaf past a side the map goes
  on beyond is at least so many columns or rows from each end, and least_left, which no step undercuts, prices
  them; a side on the map's edge has none past it. Such a route is then the cheapest there is, which the contract
  test checks of every one against a plain Dijkstra. A remembered portals' route keeps what it costs from each of
  its nodes, so it's compared as one searched. The answer is the box's turns from the first, as many as fit; the
  search state holds the box's leaves, 129 by 129 (0.8 MB a state against 0.4). Tested natively: each route costs
  what the cheapest way through the portals does, or the cheapest inside the box when that's less, on maps of one
  and several costs; and decision 415's contract on 10,000 short pairs of each of two 256² maps, the lab's and one
  drawn tile by tile, one in five starting outside the box, a unit asking on from the last turn of 8 and from each
  turn: none dearer than its first answer, none lost (`short-routes-labs` and `short-routes-tile-by-tile`, each its
  own process, 10,000 pairs where the build is optimised, 1,000 sanitized, 200 unoptimised). In C#,
  `Mosaic.Box` (`loum_mosaic_box`) says which box a route was found in, and F3 outlines it for the selected unit,
  ringing no portal (`MapChain.Box`); the smoke run sends a unit a few tiles off and checks F3 drew its box. Routes
  change under the Mosaic, so do its checksums; JPSW's keep theirs. Measured (`-- routes mosaic`, the median of
  three runs or more, the 512² maps, 300 pairs under 64 tiles apart): short routes 0.00 % over the cheapest on both
  maps, against 2.31 and 16.3 %; at the median 32 µs whole on the lab's map against 69, 32 on the one drawn tile by
  tile against 29, walked 31 and 42 against 74 and 60; at the 95th percentile 379 µs and 297 against 254 and 196, a
  box with no route inside searched whole before the portals. The standing 300 pairs: 358 µs whole at the median
  against 347, walked 493 against 444, 1.83 % over the cheapest against 1.91. H measured from 16 to 128 (#141's PR).
  For m5b (#132): `LOUM_MOSAIC_BOX` is in tiles, and the kernel counts the box in leaves, the same while every leaf is
  a tile. Once a footprint's tiles are cut into sub-tiles, the box stays 64 tiles, so its side in leaves grows with
  `sub_tiles`; the A\*'s places are 16 bits (a `static_assert` in `mosaic.hpp`), which hold a box of 255 leaves a
  side, so m5b chooses: wider places, the box's leaves counted by tile, or a smaller box.
  Built in m5b (#132), as decision 456 chose: the box stays 64 tiles each way, its places 32 bits. A box's places are
  its tiles row by row, then `sub_tiles` squared a cut tile, numbered as the search first reaches each one
  (`BoxPlaces`), so a search numbers only the cut tiles it reaches and a box of whole tiles reads no mask. The state
  holds the most cut tiles any square of the box's side holds anywhere on the map (`Layout::most_split`), counted
  from a sum of cut tiles above and left of each tile corner whenever the masks change, never while a search runs.
- **A footprint written on save goes in the background, and the build waits for it by a lock** (decided
  2026-11-14, decision 448; it carries out decision 443's write on save, from #149's worker, PR #158). Saving a
  scene queues its footprint's write and returns. Writes run one at a time and the latest save wins. If one takes
  more than 0.3 s, a "Writing footprints…" window with a moving bar blocks the editor until the queue is empty, and
  each write has 5 s before its program is stopped. Godot 4.7.2 runs Play's save and then its C# build in the same
  call, and the C# build comes before any addon plugin is asked, so the editor can't hold Play back. Instead, while
  writes are queued the editor holds an OS lock on a lock file, and the bake (`Bake.targets`, before it reads
  `Generated/footprints.yaml`) waits for that lock, up to 5 s. A crashed editor's lock is freed by the system. The
  file is still replaced whole (a temporary file renamed over it), so a reader never sees half of one. The menu tool
  Write footprints, which writes every object and may meet a slow first start, has 1 minute. A program stopped at its
  limit has its temporary file deleted, so none is left in `Generated/`. Chosen over catching Play before Godot
  saves (it leans on editor internals that change between versions) and over accepting the race (now and then a
  Play would run with the previous footprint), and, for the menu tool, over the same 5 s as a save.
  Built in #158: `FootprintSave.Prepare` reads the saved scene on the editor's thread (its shapes, its element, the
  program's whole paths, a `ProgramRun` with its limit) and `Pending.Finish` runs the program with no Godot API;
  Loum's `DataWrites` (`Loum.Presentation`) runs the queue on one thread-pool task at a time, the worker letting
  go of the lock and of itself in the same hold of its gate as it finds the queue empty, so a save landing as the
  last write ends starts a worker of its own (`DataWritesTests` adds one at that very point); the plugin's
  `_Process` saying each in the Output panel and showing the window, an exclusive `Window` with an indeterminate
  `ProgressBar`, once the writes have run 0.3 s. The lock is Loum's `WriteLock` (`Loum.Presentation`), the file
  `artifacts/data-writes.lock` from the project's folder (`WriteLock.LockFile`): under `artifacts/`, which git ignores
  and which no data watcher (the language server, `run --watch`) nor Godot's import reads, where the data folder
  would have every watcher see it come and go. The editor opens it alone (`FileShare.None`, so on Unix .NET's
  `flock`, on Windows a sharing mode, both the system's and dropped with a crashed process), deleted when closed;
  it's taken on the editor's thread as the first write is queued, before the save returns, and let go of on the
  writes' thread after the last, since Play's build blocks the editor's thread. `Bake.targets` runs the CLI's
  `wait-for-writes <lock file>` (`LoumBakeLock`, that path unless set) in `LoumBakePaths`, before the data's files
  and times are read against the bake's stamp, and only when the file is there: it waits while the file won't
  open beside another, at most 5 s (`WriteLock.MostWait`), says `Waited ... s` when it did, and after 5 s says the
  editor still holds it and bakes on, the build never failed by it. `FootprintTool.SaveTime` is 5 s and `ToolTime`
  a minute; a program stopped at its limit is killed with its children and waited for, then
  `FootprintCommand.DeleteLeftovers` deletes the `.footprints.yaml.*.writing` written in `Generated/` since it
  began, less a second for the file system's clock (a run in another process at once isn't guarded against). The
  shapes are fed to the program on a task of their own, so its limit runs from its start even when it never reads
  them; a stopped program is waited for 5 s at most, and a failure to stop it or delete its file is said after the
  line saying it was stopped. Messy/Cli's own build, and its publish to `artifacts/server/` (`LoumPublishServer`),
  run before the bake's wait: when the CLI's sources changed with a save and Play, the publish may overwrite, or
  fail on, the program a background write is running. Write footprints (the menu tool) doesn't take the lock: a
  build started outside Godot while it runs bakes the previous file. Write footprints
  and the plugin's leaving the tree (an assembly reload, the editor quitting) wait for the queue first, the
  editor's thread blocked meanwhile. Tested: `WriteLockTests` (the bake waits while the lock is held and goes on
  when it's let go of; after its wait it goes on saying so, and waits 5 s; a crashed editor's file holds nothing;
  leftovers deleted, a time the file system rounded down included, nothing else); `DataWritesTests` (off the adding
  thread, one at a time in order, the lock held from the first add to the last write, a write added as the last one
  ends run under the lock again, a write that throws said and the rest run); the smoke run's saves in turn (neither written when the saves return, the lock held from the first
  until the last write and its file gone then, the second's shape kept), a program that hangs stopped at its limit
  leaving no file beside the generated one, and the menu tool's minute and a save's 5 s.
- **The map's grid is a table Loum saves, read before the systems are set up** (decided 2026-11-14, decision 449;
  it carries out decision 438, from #142's worker). A game system declares a typed saved table: one terrain key per
  tile, and one `{position in milli-tiles, map object key}` per placed object (decision 444). Loum writes it in the
  save and reads it before the game's systems are set up, so the Mosaic is built once, from the saved grid, never
  from the generator first (about 4.5 s on 2048² if built twice). A table gets what saved components already have:
  matching by name, entries gone from the data, `save dump`, the checksum. The same door lets a game system refuse a
  load with its reason, which #142 had left for later, and it keeps decision 394's rule that the save is Loum's, for
  any game. A 2048² grid is about 4 MB before compression (an estimate). A save loaded after the footprints' shapes
  or `sub_tiles` changed is a data change: a strict load refuses it as other data, and a tolerant or `--dev` load
  rebuilds the masks from the new shapes and moves units off newly blocked sub-tiles (decision 442). When the map's
  route tables then differ from the saved hash, the load says so in an informational note, never a refusal. In a
  `--dev` load, a saved terrain gone from the data becomes the terrain at place 0 (entries are ordinal by key,
  decision 70, so the order they're written in isn't kept; corrected 2026-11-14, #165 Q1), and a placed
  object whose key is gone is dropped, with a warning naming the key and the count. A tolerant load refuses both,
  as it does a gone template. Chosen over a game system writing its own block through a door in the save (each game
  redoing matching, dump and checksum) and over entities, one per tile row or storage tile and one per object
  (entities come after setup, so the map would be built twice, and about 16,000 more on 2048²). A save of the
  format before the tables (4) loads onto the map its seed generates, a note for each table it lacks: a one-off
  that #142's plan asked for, made before decision 390's release step (decided 2026-11-14, #165 Q2), so the saves
  taken while developing keep loading; formats before 4 are refused as before.
  Built in #142. A row is a struct marked `[SavedTable]` (`Loum.Ecs`), its fields numbers and `Ref<T>`s one after
  another with no padding (LOUM1009 otherwise), listed by the generator as a component's and registered by
  `ComponentRegistration.RegisterTable`. A system declares a table with `setup.Table<T>(ISavedTable<T>)`, which a
  capture asks for its rows, its width (rows a line, a grid's side) and its count, and reads a load's back with
  `setup.Loaded<T>()`, null on a new sim and for a save holding none; `setup.RefuseLoad(reason)` refuses the save,
  `SaveRefusal.SystemRefused`, the system its `Subject` and the game's reason key its `Field`. Save format 5: after the
  columns, each table by its row's name, its field list, rows, width, an XXH64 of its rows and its blocks, written
  after the events' blocks; format 4, which holds none, is still read (`SaveFormat.Oldest`), its sim's systems making
  their tables as a new sim does. `Sim.Load` reads the tables (`SaveLoader.Tables`) on a sim built from the data with
  no system yet, matching fields by name and `Ref`s by key as for components, then adds the systems: a key gone is
  `SaveRefusal.KeyRemoved` (its `Subject` the key, its `Field` the table), and on a dev load none, noted
  `LoadItem.TableRows` with how many rows; a table no system saves is `LoadItem.Table` dropped, one the save lacks
  new, both refused by a load of the same build and data as a forged file. The checksum covers each table's rows and
  shape, adding nothing for a sim with none, so the test game's checked-in checksums are as they were and Messy's
  runs' change once, on every build alike. `save info` prints each table, `table Messy::Game::TerrainTile: 64 x 64,
  hash ...`, and with data checks it; `save dump` prints it a line of rows at a time, a grid's tiles by key. Messy:
  the map's system saves `TerrainTile` (each tile's terrain) and `PlacedTile` (each map object's position in
  milli-tiles and its key) for the data's map, never a test's exact grid (`MessyMapSave`); a load makes the map from
  them, the masks from the loaded data's shapes, a terrain gone the data's first, place 0 (`dirt`: entries are in
  ordinal order, decision 70), a map object gone dropped; a grid that isn't a square of its side or wider than
  `map.size` may be (2,048), and an object off the map, are `MapRefusal`s. A data edit of `map.size` no longer changes a
  loaded map: the save's is kept. Measured (`Loum.Benchmarks grid-save <side>`, Release, a sim of 1,000 units with a
  grid drawn as the generator draws terrains, an int a tile): the save grows by 1.6 KB at 64², 86 KB at 512² and
  1.38 MB at 2048² (33 KB without), saving in 1.6, 3.1 and 17.7 ms against 1.9 ms, loading in 7.4, 8.8 and 20.8 ms
  against 8.0 ms, the median of seven each; a tile is 4 bytes before compression, 16 MB at 2048², where the
  decision estimated a byte. Each table keeps a copy of its rows as large as they are for the sim's life, filled
  again at each capture and checksum (Messy's grid, about 16 MB on 2048², beside the map's own byte a tile), so
  neither allocates them anew. A banded edit (`PathSearches.Editing`) holds every search from before its first
  band to after its last, and asks each request again once. A table's rows are checked against their hash at
  load, and a `Ref` of none in one refuses a load of the same build and data.
- **An edit of the map drops every route asked before it and asks it again on the edited map** (decided
  2026-11-14, decision 450; it amends decision 432's in-flight rule, from #142's worker). Decision 432 let a search
  asked before an edit finish on the old map. A save taken in the 2 ticks before its answer was due then loaded to a
  different run, since the loaded run asks on the edited map. Now an edit drops every route asked before it and
  not yet answered, and asks each again on the edited map, due on the same tick as before, so a loaded run and one
  that never stopped go on the same. It also stops a walker taking a route searched on the old map into a new
  wall. The searches stay sequenced with the edit (decision 415), so no answer depends on thread timing. Chosen over
  saving those in-flight answers (a new saved component), re-asking them at load on the pre-edit map (the old grid
  saved too), and accepting that the two runs part within 2 ticks of an edit.
  Built in #142: `PathSearches.Edit`, or the bands of `PathSearches.Editing` as one, holds every request waiting
  from the workers, waits for those a worker began, edits, then has every request of the edited map not yet delivered asked again, due on its tick (`AskedAgain`
  counts them); the other maps' are let go as they were. A walker whose way on was asked before an edit that walls
  its first leg now goes round on the tick its answer was due, where it stood and asked again before. Tested: a save
  taken on the tick after an edit with ways on in flight continues as the run never saved, at 1 and 4 threads.
- **A load leaves a unit not yet ticked for its first tick to compute** (decided 2026-11-14, decision 451; #122 Q1;
  it amends decision 382's rebuild and keeps decision 407's check whole). A unit spawned between two ticks has
  computed nothing when a save is taken, and the saving sim's checksum is of it so. A load's rebuild computed it,
  then compared the checksum, and refused the save `ValuesMismatch`. Now the rebuild leaves every unit not yet
  ticked as the save holds it, still marked, and the load compares the checksum over the same values the saving
  sim summed. The next tick's first pass computes it, as it would have in the run that never saved. Chosen over
  comparing the checksum before the rebuild (the check would no longer cover the rebuilt columns, decision 407) and
  over leaving such units out of the checksum on both sides (every save's checksum and `save info` changed). If
  which units haven't ticked isn't in a save yet, that is a format change, which the worker brings back before
  making it.
  Built in #122, no format change: a save already holds which units haven't ticked, each unit's `StatsDirty` mark
  (a `[State]` column, set by its prefab at spawn and cleared by the stats passes, so on the same build and data only
  a spawn leaves one between two ticks) and `SimState.StatsSeen` against `SimState.Spawned` (decision 386), which
  sends the next tick's first pass to them. On the same build and data, the load whose checksum is compared,
  `Sim.Rebuild` turns every mark over (`StatsSystem.TurnMarks`): the units still marked are set aside and the ones
  already computed marked; the `while` service's sums and the stats pass (`StatsSystem.Rebuild`, which leaves
  `StatsSeen` alone) compute those, and the marks turned over again clear them and mark the set-aside units as the
  save held them. The case where every unit is still marked is the same, nothing then computed. A load across a
  build or a data edit (`Rebuild(leaveUnticked: false)`) computes every unit as before, those marked among them, even
  when every unit is (`StatsSystem.MarkEvery` now marks and counts them all): its marks aren't only a spawn's, a type
  gaining its first stat coming marked from its new prefab with nothing sending the next tick's first pass to it. Tested by a goblin spawned through `SimUnits.Spawn` and saved before its first tick, loaded
  strictly at 1 and 4 threads and placed on the tile of the run that never saved with its checksum, and loaded
  tolerantly across a data edit, its stats computed by the load and placed on that tile (`MovementSaveTests`); by a
  type gaining its first stat across a tolerant load, among other units and alone, decaying at its rate and modifier
  on the first tick (`SaveFileTests`); by
  the test game's continuation with a pup so spawned (`SaveFileTests`); by `RebuildTests`; and by `SimStateTests`,
  `StatsSeen` left at the last tick's until the next.
- **The path-finding kernel grows inside `loum_native`, kept ready to extract as its own library** (decided
  2026-11-18, decision 452; from the hierarchy lab, rounds 4 and 5, #164). The Mosaic and what the lab adds to it
  (the integer clearance, the portal rule, steps tested against the grown shapes, the clearance tree for several
  unit sizes) are built in `Loum/Native`, in a folder and namespace of their own, with no dependence on Loum's other
  C++, reached only through their C ABI, with their own tests and a benchmark that runs without Messy's data. That
  way Messy gets them through the existing CI, clang-tidy, sanitizers, coverage, determinism checks and notices.
  The interface takes its shape from a real user, and nothing is public before it is proven. It becomes a separate
  MIT library, its own repository with Messy consuming it, once two things hold: it has proven itself on Messy's
  own maps (the side-by-side of #135 m5e), and the credit and paper timing with the lab's research partners are
  settled. Extraction is then a copy of the folder and a CMake project. Chosen over a library repository first
  (an API guessed before a second user, the CI and toolchain built twice, the code public before that conversation)
  and over keeping it Messy-specific (costly to extract later). Numbers are integers: milli-tiles, squared where
  distances are compared (lab stage h1). Width templates (16-bit tables) wait for a real memory need: the lab
  measured that they buy memory, not speed (R5.1g, R5.1g.2b).
  Built in m5b (#132): the Mosaic is `Loum/Native/src/mosaic/` (step 0, no behaviour change), namespace
  `loum::mosaic`, its own object library (`loum_mosaic`) linked into `loum_native`, reached only through
  `loum_mosaic.h`, its tests beside it (`src/mosaic/tests/`); what stands on the map is `layout.hpp`, the tables
  `mosaic.hpp`, the C ABI `mosaics.cpp`. The routes benchmark runs on a map of its own with Messy's shapes copied in
  (`RouteMap.Wooded`), no data read.
  Amended by decision 478 (2026-11-22): the kernel moves into its own library, Mosaic, under mosaic #3's plan.
- **Portals along sub-tiled borders are spaced by length, one a bucket of 8 tiles** (decided 2026-11-18, decision
  453; hierarchy lab R5.2 and R5.3, #164). A piece border's steps are bucketed by their midpoint on a fixed grid of
  8,000 milli-tiles whatever the leaves' size, one portal a bucket, placed as today. On plain tiles that is today's
  rule (8 tiles) exactly, so today's maps, tables and saves' table hashes (decision 428) don't change; along the
  borders of m5b's 200-milli-tile cells it replaces one portal every 1.6 tiles. Measured on the lab's six maps
  against the rule of 8 leaves: build and tables' work 0.47–0.66× and 0.45–0.67×, tables' memory 0.68–0.88×,
  route time 0.77–0.96× at the median and 0.68–0.95× at p95, walked cost +0.21 to +0.83 % over all pairs (under
  +1 % everywhere), up to +2.1 % on routes inside woods. Chosen over the rule of 8 leaves (twice the build for
  under 1 % of cost) and over 6 tiles (more portals than today on plain tiles, and it misses the work line on 5
  of 18 cells). Built in m5b (#132).
  Built in m5b (#132): a border's steps are bucketed by their midpoint over `portal_milli`, 8,000 milli-tiles, half
  milli-tiles inside, one portal a bucket placed as before; on a map no footprint touches the tables and their hash
  are m5a's, checked against step 0's kernel. A portal's two leaves are named as decision 429's note says, and the
  view draws its bar between their centres.
- **A step whose segment cuts a grown shape is not a step, and the walker's lines are tested against the grown
  shapes** (decided 2026-11-18, decision 454; R5.3, #164). A coarse cell is free when its centre is, so a route
  through free cells clipped a trunk grown by the unit's radius in 18 to 71 % of the lab's routes. Now, when the
  tables are built, a step between two leaves whose centre-to-centre segment comes within the radius of a map
  object's shape is dropped, and the walker accepts a pulled line only if it passes through crossable leaves and
  stays outside every grown shape. Both tests are exact, in 64-bit integers on h1's half-milli-tile lattice, with
  touching counting as a cut (decision 437's rule). The kernel keeps each map object kind's shape once (as decision
  441's footprints already are), each placed object's position, a per-tile list of the objects whose grown box meets
  it, and a 1-bit mark per leaf saying a listed shape is near. Measured: 0 % of routes cutting on all 18 cells, every
  pair still answered, 0.03 to 0.19 % of steps dropped, build +0.8 to +1.6 %, route cost +0.000 to +0.048 %, the
  walker 1.06 to 1.20× its time, a whole route +0.0 to +0.5 %. Chosen over refining cells on demand where a step
  cuts (W3, also 0 %, at 1.2 to 1.9× the walker's time and a local search to splice) and over leaving the cuts.
  Reach on Messy's own maps is checked in #135 m5e: a gap only a cut step crossed would close. Built in m5b (#132).
  Built in m5b (#132), `layout.cpp`. Each tile lists the objects whose shapes, grown by the largest radius, meet it
  (`Layout::list`); a leaf is marked, a byte a place of its storage tile, when a listed shape's box grown by the
  kind's radius and 1 milli-tile meets its square. A step from or to a marked leaf is tested (`Layout::cuts`): every
  object listed on a tile its segment's box, grown by the radius, meets, once, each shape whose box meets that box in one pass over its
  edges (`shape_meets`): an end within the radius of an edge, a vertex within it of the segment, or an edge crossed,
  else the segment lies all inside or all outside, as its start's even-odd count says. Products are 64-bit, and
  128-bit where a square is compared (`Wide`), on the half milli-tile lattice. The line test
  (`loum_mosaic_clear`, decision 459) sweeps, in whole numbers, every leaf whose closed square the open segment
  meets, those it meets only at an end left out, and each end's own leaf: all must be crossed, then the same shape
  test runs on the objects listed on them. Messy's walk (decision 460): under the Mosaic, where a footprint stands,
  a walker's stretch is cut at each sub-tile's edge and priced at its tile's terrain, its pull asks the line test
  (`MessyMap.LineClear`), and a point is judged by its sub-tile (`MessyMap.Cost(moves, point)`,
  `MessyMap.Reachable`); under JPSW, as before. A route's last turn is the goal's point in place of its leaf's
  centre, the segment to it tested by no step: where the walker's line to it isn't clear, it walks to that centre
  first, the route's own steps away. An order onto a point no straight line comes to from its cell's centre, a shape
  covering it or lying between, goes to that centre, the nearest place the unit can reach as decision 440 has it
  (`MessyMap.Reachable`); a unit sent all round two trunks arrives every time, touching neither
  (`FootprintTests`). An edit of masks or objects lays the whole map's lists, its tiles' `plain` flags and its cut
  tiles' sums again, O(the map), its tables still rebuilt only where it reaches; an edit of costs alone, none of it.
  PR #169's review settled the two things first left as they were: a tile whose centre a shape covers and no
  sub-tile's (decisions 462 and 465's notes), and an edge through a piece past 32 bits, now kept whole (`Edge`,
  `wide_edge`: such an edge holds a mark, its cost kept beside it in its storage tile's list, in the hash too; a map
  with none has 8-byte edges and the same tables, hash and memory as before; a test map of two mazes of lanes, 8.3e9
  and 5.9e9 along them, took the dearer before and the cheaper now). Tested: the step test against doubles on random shapes and
  segments away from the edge; the line test by hand round a hole and a trunk grown by 200; routes on wooded maps
  at every `sub_tiles` and on a thicket grown by 150, each costing what an independent leaf graph's cheapest way
  through the portals costs, or in the box, no leg cutting a shape; edits with objects leaving a fresh build's
  tables; and the smoke run's unit threading between two trunks, its route sampled every milli-tile against every
  shape. Measured on the routes map with Messy's trees and boulders (12,316, 16,960 tiles cut; `routes mosaic
  woods`, against `routes mosaic` on the bare map, one run each, a few per cent of noise between days): the build
  1,660 ms against 295, a whole route's median 6.1 ms against 0.40 (p95 10.6 against 0.70), a walker's walk 12.0
  ms against 0.55, routes 0.01 % over JPSW's on average (2.97 % at most) where JPSW closes each cut tile whole,
  tables 12.4 MB against 3.1, a search state 3.0 MB against 0.9; short routes 508 µs at the median against 32,
  2.15 % cheaper than JPSW's. JPSW on the wooded map: 1.4 ms a whole route, 9.4 ms a walk, 11 µs a short route.
  Before the kernel's look-ups were made cheap (a storage tile's steps found once a build, a cut tile's leaf read
  in one place, the step test once an object and in one pass), the wooded build took 9.0 s and a whole route 9.1 ms.
  What a leaf costs is now its steps found and tested again at each search: keeping each leaf's steps would cost
  memory the tables don't hold (decisions 429 and 456), so it waits for #135 m5e's measures on Messy's own maps.
  Amended by decision 478 (2026-11-22): #135 is done on the port, so the reach check runs in the library, on Messy's
  exported maps (seeds 1 to 6 and the wooded 512²), reach with and without the cut steps, at port step 3.
- **A walker's turns stay where the pull leaves them** (decided 2026-11-18, decision 455; R5.3, #164). A turn round
  a trunk stands at a coarse cell's centre, a median of about 165 to 193 milli-tiles beyond the radius from the
  shape, and is not slid toward it. The lab's slide (W2) brings that to 0.78 to 0.87× for 1.15 to 1.59× the walker's
  time (whole route +0.1 to +1.8 %, routes inside woods about 1 % cheaper); hugging at 0.5× would need turns split
  round the shape or a taut string, neither measured. It is to be revisited by eye once m5b runs in the Godot view,
  the slide being the first thing to switch on if units pass trees too wide.
- **A search's places are 32 bits, the box stays 64 tiles, and the states are sized to the map's leaves** (decided
  2026-11-18, decision 456; #132's Q1, it settles decision 447's note). At `sub_tiles` 5 a storage tile full of trees
  holds 102,400 leaves and a box about 416,000, over the 16 bits a place had. A place in a storage tile or a box is now
  32 bits; the box stays 64 tiles each way, as decision 447 measured it. A search state's leaf arrays are sized at
  `loum_mosaic_new` to the most leaves any storage tile or any box of this map holds, counted over its sub-tiled tiles,
  and refitted after an edit as the node arrays already are, so a search still allocates nothing (decision 415). On a
  map with about 6 % of its tiles sub-tiled at 5, a state grows from about 0.8 to about 2 MB; a map thick with trees
  pays what it needs, up to about 17 MB a state. Chosen over a box counted in leaves (no longer a square in tiles,
  which decision 447's contract relies on) and over a smaller box (short routes 2 to 14 % over the cheapest at 16
  tiles, #141).
- **The kernel takes the map objects' shapes by kind and builds its own lists** (decided 2026-11-18, decision 457;
  #132's Q2, it carries out decision 454). `loum_mosaic_new` takes the map-object kinds, each kind's rings as vertex
  counts then vertices in half milli-tiles (as `Shapes.Covering` holds them), the placed objects (x and y in
  milli-tiles and a kind's index), and a radius per kind of movement, 0 until units have one (decision 429's hook).
  It builds the per-tile lists and the leaves' marks itself. `loum_mosaic_edit` takes its rectangle's masks and the
  objects whose position lies in it, which replace those there; the caller's rectangle covers every tile whose mask
  changes. Chosen over lists built in C# (two places to keep right through an edit).
- **A step between leaves of two sizes is priced by octile length, each leaf's share at its cost** (decided
  2026-11-18, decision 458; #132's Q3, it settles decision 431's note in integers). The centre-to-centre segment is
  split by the leaves' shared edge, each part priced at its leaf's cost, the length octile (1,000 a tile straight,
  707 × 2 a tile's diagonal), a sub-tile's price rounded up and the heuristic rounded down, so it stays consistent.
  Plain tiles keep today's prices, routes and tables' hash exactly; an oblique step costs at most 8 % over its
  straight line. Chosen over the Euclidean length the lab priced with (cheaper oblique steps make the octile heuristic
  and the box's proof no longer lower bounds, so every map's heuristic and its routes at ties would change). The lab's
  numbers for decisions 453 and 454 were measured under Euclidean prices; #135 m5e measures them under these.
- **The walker asks the kernel whether a line is clear** (decided 2026-11-18, decision 459; #132's Q4, it carries
  out decision 454's walker test). A new call, `loum_mosaic_clear(mosaic, kind, from, to, &clear)`, walks the leaves
  between two milli-tile points and runs the exact shape test on the kernel's own lists; `Movement.Straight` asks it
  under the Mosaic, and C# keeps summing the effort from the terrain's costs (an open sub-tile costs its tile's
  terrain). Under `--search jpsw` `Straight` is unchanged. Chosen over a C# copy of the leaf walk and the 64-bit test
  (a second exact test to keep equal).
- **Under the Mosaic a point is closed only where its sub-tile is blocked** (decided 2026-11-18, decision 460;
  #132's Q5, it amends decisions 440 and 442 for the Mosaic). Walking, stopping, orders (decision 440's move off a
  closed point), an edit's and a load's repair (decision 442) all judge a point by its sub-tile under the Mosaic: a
  unit may stand on a masked tile's open sub-tile. Under `--search jpsw` a masked tile stays closed whole, as
  decision 433 froze it. Chosen over units crossing open sub-tiles but never stopping there (one rule for walking and
  another for standing, and the point of m5b only half had).
  Built in m5b (#132), `MessyMap.cs`: under the Mosaic where objects stand (`BySubTile`), a point's cost is its
  sub-tile's (`Cost(moves, point)`, `CellOf`), a walker's stretches are cut at each sub-tile's edge, and an order, an
  edit's repair and a load's go to the nearest point of an open sub-tile or whole tile (`Reachable`). An order onto a
  point a shape covers, its sub-tile open, goes to that sub-tile's centre, as to any point no straight line comes to
  from its cell's centre: decision 440's nearest place the unit can reach, since no line touches a shape (decision
  454), confirmed by the user, 2026-11-18. Under `--search jpsw`, and on a map no object stands on, as before.
- **Steps and turns are tested at the points the walker stands on** (decided 2026-11-18, decision 461; PR #169's
  review, it amends decision 454's step test). A leaf's centre is not always a whole milli-tile (62.5 into a sub-tile
  at `sub_tiles` 8), and the walker stands on turns floored to milli-tiles, so a step tested between exact centres
  could be refused by `loum_mosaic_clear` on its floored ends, and a unit re-asked the same leg forever. A step's
  shape test now uses the same floored centres the kernel hands out as turns, so whatever the kernel lets a route
  take, the walker's line test passes. Chosen over dropping 8 from the values decision 445 allows.
  Built in m5b (#132), `mosaic.cpp`: a step's shape test runs between the two centres floored (`floored`, in
  `layout.hpp`), and a route's turns are written where the way between floored centres bends (`Turns::step`), not the
  exact ones': at 8 a side a sub-tile meeting a whole tile on a diagonal is one line between exact centres and a bend
  between floored ones, so each leg the walker walks is a run of steps one way, each tested on its very points. At 2,
  4 and 5 a floored centre is the centre: nothing changes there. Tested: every leg of every route on the wooded maps
  at each size, the first and the last among them, as `loum_mosaic_clear` says (`walked`, where only the steps'
  exact segments were tested before); a slab whose edge runs along the row of floored centres between two, which the
  step between them now goes round; and the turn written at that bend. The review's walk driver: 12 legs of 19,041
  refused at 8 before, 0 since, at every size.
- **A tile is masked whole when a shape covers its centre, and masks are grown by each kind's radius** (decided
  2026-11-18, decision 462; PR #169's review, it amends decisions 437 and 445 and carries out decision 429's radius).
  At an even `sub_tiles` no sub-tile's centre is the tile's centre, so a small shape could cover the tile's centre,
  leave the tile unmasked, and make its whole leaf an island (every step from it starting inside the shape): units
  spawned there stranded and every order onto it was refused. Now a tile whose own centre a shape covers is
  masked, cut into its sub-tiles as any masked tile. And a leaf, a whole tile or a sub-tile, is blocked for a kind
  when its centre is within that kind's radius of a shape (the shapes grown by the radius before they're masked,
  as decision 429 has it), so no open leaf's centre lies inside a grown shape at any radius. With every radius 0
  and `sub_tiles` 5, Messy's masks are unchanged.
  Built in m5b (#132), `mosaic.cpp`: a kind's leaves are closed where their floored centre is within its radius of a
  listed shape, touching counting, asked once a leaf when its storage tile's marks are laid (`lay_marks`, a second
  bit of the mark), at build and at every edit; a leaf its mask blocks already isn't asked again. A kind none of whose
  leaves is closed, every kind at radius 0 on masks made from the shapes, pays nothing more on a cost (`closes_`). The
  tile's own cut is decision 465's. `loum_mosaic_clear` of one point is no longer clear inside a shape. Measured on a
  512 by 512 map with Messy's trunks and boulders (14,668), in one native driver against the kernel before: at radius 0
  and 5 a side the same hash, the build 667 ms against 672; at radius 150, 776 ms against 822, its tables now closing
  what it can't stand on. Tested: a sub-tile 80 milli-tiles from a trunk closed to a kind of radius 200 and open at
  0, a whole tile closed alike at 900; and edits of costs, objects or masks alone or all three, at 2, 4, 5 and 8 a
  side and radii 0, 150 and 400, each leaving a fresh build's tables and answering its routes and ways on (the review's
  edit driver, made small).
- **A walker cut off from its next turn and its cell's centre steps to the nearest neighbouring centre it sees**
  (decided 2026-11-18, decision 463; PR #169's review, finding 3). Under the Mosaic a cell can hold part of a shape,
  so a unit standing off-centre (stopped mid-step beside a shape by an edit) may see neither its route's first turn
  nor its own cell's centre. It then walks to the nearest crossable neighbouring cell's centre whose line is clear,
  ties broken by row then column, and asks the way on from there. If it sees none, it stands where it is for good,
  its goal let go, so it never asks again in a loop. Chosen over standing at once (a unit stopped where one step would
  free it).
  Built in m5b (#132), `Movement.cs`: `Pull` asks the line to the cell's centre, which it took as open before, and when
  it isn't, `Aside` looks at the cells round the unit's own, by the points just past its edges and corners a least
  cell's side apart, and keeps the nearest crossed centre a clear line reaches, each centre's line asked once (a whole
  tile beside sub-tiles is come on at several points, a refused line kept); none, and `Take` stands the unit, its
  goal let go, as when no route is left (`NextWaypoint` says null). Tested (`FootprintTests`): a slab between a unit
  and its tile's centre, its way past the slab's far side, sends it to the tile west's centre; a pen round a unit stands
  it. Both walked it through before. And through the ticks (`MovementSaveTests`, dev builds): a unit waiting for its
  way on, loaded by a dev load, which repairs nothing, onto a map with a pen round it, stands for good on taking it,
  asking nothing more.
- **A load moves a unit standing inside a shape, or cut off from its cell's centre, to the nearest reachable place**
  (decided 2026-11-18, decision 464; PR #169's review, finding 4). After a tolerant or `--dev` load whose shapes
  changed, a unit standing where a shape now is, or a walk's goal now under a shape, is moved as decision 442 and 460's
  note move units and orders on closed points (`Reachable`), and counted among the moved. Chosen over fixing the goals
  alone (a unit left inside a trunk).
  Built in m5b (#132), `Movement.cs`: a tolerant load's repair moves a unit where `Reachable` doesn't leave it, standing
  there, but a walker on a step it goes on with, the step's rest still clear of every shape, its ends among it
  (`OnItsStep`): it walked to its point on that line, its cell's centre hidden or not. A walk's goal goes where an
  order onto it goes (`Reroute`), on a point a terrain or a shape closed or a shape cut off from its cell's centre,
  under either search (decision 467), what it had asked asked again with it on the first tick, and a step whose rest a
  shape now cuts is let go. A strict load runs no repair. Tested (`MovementSaveTests`): a unit standing beside a trunk's point and a
  walker's goal there, the trunks placed by the load's map, each moved to its sub-tile's centre, the walker arriving
  there; a walker mid-step west of a slab that hides its tile's centre, left on its step and arriving; and a walker
  mid-step a pen shuts in, moved to its tile's centre.
- **A tile is cut where its mask has a bit or a shape covers its centre, each side working it out from the shapes**
  (decided 2026-11-18, decision 465; PR #169's review, it carries out decision 462). At `sub_tiles` 2, 4 and 8 a
  shape can cover a tile's centre, a corner of four sub-tiles, and no sub-tile's centre: decision 462 cuts that tile
  with every sub-tile open, so its mask is 0, which otherwise means a whole tile, and at 8 no spare bit is left to say
  "cut". The kernel cuts a tile where its mask has a bit or a listed shape covers its centre, at build and at every
  edit; `Footprints.Of`'s footprint gains `Cuts(x, y)`, and `MessyMap` keeps such a tile as masked with mask 0: its
  sub-tiles under the Mosaic, no spawn place. JPSW is given mask 0 and keeps the tile whole and open (decision 433).
  The ABI's arrays don't change; its header text and version do. At `sub_tiles` 5 the tile's centre is its middle
  sub-tile's, so the case can't arise and Messy's rows and checksums are unchanged. Chosen over a list of cut tiles
  through the API and the ABI (a second record of what the shapes already say, to keep in step through edits) and over
  a spare mask bit (none at 8, which decision 445 allows).
  Built in m5b (#132). The kernel (`layout.cpp`, `cut_bare`): a tile whose mask is 0 is cut where a shape listed on it
  covers its centre, its mask place holding 0, at build and over each edit's changed tiles, the cut tiles' sums counted
  again only where a tile's cut changed; `split` asks the place, `mask` reads the mask as given, so `loum_mosaic_masks`
  gives back the caller's. `LOUM_ABI_VERSION` is the PR's 33.
  C#: `Footprints.Of` cuts such a tile too, its block holding it with a mask of 0 (`Footprint.Cuts`, a bare tile a
  third member, equality and hash with it), and `MessyMap` keeps it among its masked tiles: sub-tiles under the
  Mosaic, whole and open under JPSW (`TileCost`), no spawn place, counted with the tiles no sub-tile of which is
  blocked. A footprint that cuts a tile by its centre alone still blocks nothing, which the data's check, the tool and
  the editor's preview refuse as before (#156). Messy's rows are unchanged: at 5 the tile's centre is its middle
  sub-tile's. The tool compares a footprint by its first tile and rows, what its file holds. Tested: the review's repro,
  a square round the middle tile's centre of a three by three map, cut and left at 2, 4 and 8, through the ABI; `Cuts`
  at each size; on a map, the tile cut with mask 0, no unit starting on it, reached under the Mosaic, whole under JPSW;
  and the tool saying such a footprint unchanged, given again or kept.
- **A sub-tile is blocked when a shape covers its floored centre, in C# as in the kernel** (decided 2026-11-18,
  decision 466; PR #169's re-review, it amends decision 445's mask rule after decision 461). The kernel closes a leaf
  by its centre floored to the milli-tile (461), and the masks blocked a sub-tile by its exact centre; at `sub_tiles`
  8 (a centre 62.5 milli-tiles into a sub-tile) a shape's edge can pass between the two, so C# took a sub-tile as open
  that the kernel had closed: an order there was refused, and an edit's or a load's move could set a unit on it for
  good. `Footprints.Of` now tests each sub-tile's floored centre, as the kernel does. At 2, 4 and 5 the centres are
  whole milli-tiles, so the masks, Messy's rows and its checksums are unchanged. Closing cells by a kind's radius in
  C# comes with units that have one. Chosen over C#'s moves asking the kernel about each cell's centre.
  Built in m5b (#132), `Footprints.cs`: `Footprints.Of` tests each sub-tile's centre at ⌊(2k + 1) × 1000 / 2N⌋
  milli-tiles into its tile (`Centre`), the point `MessyMap.CellCentre` and the routes' turns already stand on; `check`,
  the tool and the editor's preview all mask through it. Tested: the review's rectangle at 8, its east edge 62 past a
  tile's corner, blocking the first column's two sub-tiles of the tile it stands on and of the one above, which it
  left out before, and a milli-tile west, neither (`FootprintsTests`); on a map at 8 with a post cutting that tile, as
  the review's repro does, an order onto the floored centre goes to the open sub-tile east's nearest point and the unit
  arrives, where it was refused `Unreachable`; an edit turning the tiles west to rock moves the unit standing there to
  the corner of the sub-tile two rows down, which the routes reach, where it was set on that centre for good
  (`FootprintTests`); and a tolerant load onto that map moves a unit inside the rectangle to the sub-tile east's
  nearest point, where it was moved onto that centre (`MovementSaveTests`). At 5: `check Messy/Data` clean, the
  headless Write footprints leaving `Generated/footprints.yaml` as it was, and the CLI's `--checksums`, at 1 and 4
  threads and with 3 path workers, each a `--move` and an `--edit`, under the Mosaic and under JPSW, alike to the
  commit before's.
- **A tolerant load moves a walk's goal as an order onto it would be moved, whatever closed it** (decided
  2026-11-18, decision 467; PR #169's re-review, it widens decision 464). Decision 464 moved goals and units when the
  shapes changed; as built, a tolerant or `--dev` load moves a walk's goal by decision 440's rule (`Reachable`), under
  the Mosaic and under JPSW alike, whether a shape or a terrain edit closed it: a goal on a point its kind no longer
  crosses, or one a shape cuts off from its cell's centre, goes to the nearest place reached. Before, such a walker found
  no route and stood. A goal on open ground that a wall seals off stays where it is and the walker stands, as an order
  there is refused `Unreachable`. A strict load runs no repair. Chosen over narrowing it to changed shapes (a walker
  left standing where an order sent the same way would be moved).
  Built in m5b (#132), `Movement.cs`: on any load across another build or other data, `Repair` asks each unit once
  where it goes (where it is on a step it goes on with, `OnItsStep`, else `MessyMap.Reachable`), and `Reroute` moves
  each walk's goal by `Reachable`, the goal's move counting no unit moved; their comments say so. "No route now
  reaches" is `Reachable`'s, decision 440's: a goal on a point its kind no longer crosses, or one a shape cuts off from
  its cell's centre, is moved; one on open ground a wall seals off stays where it is, and the walker stands for want of
  a route, as an order there is refused `Unreachable` (decision 425). Tested
  (`MovementSaveTests`): a tolerant load across a data edit that makes dirt a terrain nothing crosses, a walker's goal
  on the dirt, under the Mosaic and under JPSW, the goal moved to the east tile's west edge, as an order onto it goes,
  and the walker arriving round the dirt; and a strict load onto a map with rock on a walker's goal tile leaving every
  unit and walk as the save holds them. Both fail with the goal's move or with a repair on a strict load taken out.
- **Loum's walk turns smoothly by chamfering each turn into short straight cuts** (decided 2026-11-18, decision 468;
  #173). Each sharp turn of the pulled route is replaced by points pulled back along its two segments, and for
  sharper turns more points between them on the arc they approximate: one cut up to about 45°, at most 3 for the
  sharpest, each piece about one or two ticks of walking at the unit's speed, the cut-back a quarter of the shorter
  adjacent segment, capped at 400 milli-tiles (both Loum settings, set from the game's data). A cut is kept only if
  every new segment passes the exact line test (`Map.Clear`, decisions 454, 459 and 461) and the walk's effort doesn't
  rise (decision 420's rule for the pull); otherwise the turn stays sharp. It lives in `Loum.Core`, a walk helper
  generic over a struct line-cost provider the game supplies (Messy's `Movement.Straight`), so it allocates nothing,
  works under both searches and serves any game on Loum; it runs on the turns handed to the walk (decision 427),
  which become `Walk.Next` in turn, `Walk` gaining no field: no save format change, every route with turns and so the
  checksums changing once. Chosen over true arcs (non-integer tangent points, arc pricing and motion needing
  trigonometry, a new exact curve test, a save format change; and a tick-based sim samples a curve into straight
  pieces anyway), over curving only the drawn path (gameplay and the debug views not seeing it, each presenter
  redoing it), and over the kernel or Messy alone as its place.
  Built in #173, as decision 469 has the walk hold its cut: `Loum/Core/TurnCuts.cs`. `TurnCuts(share, most)`, the
  share in basis points of the shorter leg, half at most so two turns' cuts along one leg never cross, the most in
  milli-tiles, `TurnCuts.None` for none; `TurnCuts.Cut<TLine>(ref line, from, corner, after, pace, points)` over a
  game's `ILineCost` struct. The first and last points go `d` back along each leg, rounded to the milli-tile; between
  them a turn past 45° gets one point and one past 90° two, on the circle's arc tangent to both legs there, the rational
  quadratic with the corner as its control point and cos(θ/2) as its weight (16 bits, by an integer root), at t = 1/2,
  or 3/8 and 5/8, where thirds of t would bend the middle piece of a 179° turn 63° and these bend it 59.7°, θ/3: no
  bend past the turn over the pieces, the ends at most about 1.6° over half that. A point fewer while a piece is
  shorter than `pace`, a tick at the unit's speed on terrain costing 1; no cut straight on or back, nor where the
  chord's middle is within a milli-tile of the corner, nor where a piece rounds to no length, a turn nearly straight
  back. Points are a map's, refused past `Map.MaxSide` tiles. Whole numbers only, 64 bits and `Int128` for the angle's
  products. Kept when every line from `from` to `after` through the points is clear and its effort is no more than the
  two legs', the provider asked 6 times for a right angle. Messy: `Walk` gains `Cut1` to `Cut3` and `CutsLeft` (80
  bytes, still version 5: a field added, so a save from before loads with no cut, its walks cutting from their next
  turn); `Take` pulls (`Pull` now saying which of the answer's turns it reached), pulls on from that turn over the same
  answer (`PullOn`), and cuts it toward that (`Way`), the line `Straight`'s between points a walker stands on
  (`WalkedLine`), never the goal nor an answer's last turn; `SetOff` steps along the cut with no search, `Within` counts
  along it, and the way on is asked from its last point (`AskedFrom`), `AskAgain` and the mid-step take included; an
  order, an edit's `AskOn` and a tolerant load's `Reroute` let the cut go, the last with what it asked. `map:` gains
  `turn_cut` (%, 0 to 50, 25 unless written) and `turn_cut_most` (tiles, 0 to 16, 0.4), the latter of a new field unit,
  `[Tiles]` (Loum.Authoring, x 1000); the debug route (F1) traces the cuts (`Trace`), and `run`'s report says a walker
  rerouted when an edit closed the piece on from a cut's point. Tested: the geometry on planes (`TurnCutsTests`: the
  right angle's points exactly, pieces by angle and by pace, 2,000 random turns within the settings, bending no more
  than the turn over the pieces and no dearer, a wall or dear ground on the cut leaving it sharp); and the walk
  (`MovementCutTests`, under both searches: a right angle cut through its arc and walked in 71 ticks for the sharp
  turn's 72, the map's settings as written, a cut through rock left sharp, and on the zigzag, round the lake and across
  seed 1's map every cut taken within its settings and none of those six routes slower than sharp (each cut is no dearer than its sharp turn, but the way on asked from a cut's last point is pulled afresh, so on random goals a few routes arrive 1 to 7 ticks later than sharp and most sooner: PR #175's review); an order on a cut letting it go and
  asking from its step's end; an edit closing a cut's next piece stopping the unit on its point to ask its way on; a save
  on a cut loading and walking on alike, its way on asked from the cut's last point among it or not; a tolerant load
  letting it go). At 2, 4, 5 and 8 sub-tiles a side, posts on every other tile of a block,
  every line walked sampled every milli-tile touches none (`FootprintTests`); Messy's units have no radius yet, the
  kernel's tests holding its line test at every radius. Tests that pin a sharp turn's ticks (the delay's waits, a
  tolerant load keeping a walk, the pull checked against the route's legs) walk with `TurnCuts.None`; the seed's route
  arrives 27 ticks sooner under JPSW (392) and 9 under the Mosaic (367), and a map without footprints walks as before
  with no cut. The smoke run cuts a right angle round a wall under each search, no tick within 100 milli-tiles of the
  corner and the route bending 45° at most. Checksums alike at 1 and 4 threads and 3 path workers, Debug and Release,
  and changed once, as said. Measured, RoutesReport's 300 routes on its 512 by 512 map walked as a walk goes, sharp and
  cut, a route's median: bare, the Mosaic 807 µs and 819 (1.01×), JPSW 1,271 and 1,348 (1.06×), 3 and 8 turns a route,
  96 % and 62 % of them cut; wooded, the Mosaic 44.3 ms and 42.3 (0.96×), JPSW 18.5 and 17.2 (0.93×), 17 and 24 turns,
  97 % and 93 % cut, each asked on from a cut's last point reaching further; the effort a few hundredths to 0.4 % less.
- **A walk holds the rest of its cut, and the cut's settings are the map's** (decided 2026-11-18, decision 469; #173's
  questions, it amends decision 468's "`Walk` gaining no field"). A cut has 2 to 4 points and `Walk` held one
  waypoint: reached at the first, nothing told the unit the next, and asking the way on from each would make it wait
  2 ticks a point and cut again toward the corner. So `Walk` gains the points after `Next`, at most 3, as positions,
  and how many are left: the cut is worked out and tested once when an answer is taken and pulled (every new segment
  passing the line test and the effort not rising, or the turn stays sharp), `Next` steps through the points with no
  search, and the way on is asked from the cut's last point, `_delay` ticks before it, counted along the cut. A save from
  before loads, the added fields at their default meaning no cut (decisions 376 and 397); a tolerant load's `Reroute`
  drops a cut. `Walk` grows from 48 to 80 bytes, about 32 MB more a million walkers. The settings are `map:`'s, both
  optional: `turn_cut: 25`, a percentage of the shorter adjacent leg, and `turn_cut_most: 0.4`, in tiles. Chosen over
  16-bit offsets from `Next` (64 bytes, fiddlier) and over each cut point asked of the routes as a waypoint (units
  pausing at every point, extra searches, the cut not the one planned); and the settings over a section of their own
  or a unit type's `mobile:`.
- **A walk wraps each turn round the obstacle corner it bends at, on an arc of the kind's radius** (decided
  2026-11-18, decision 470; #186, it revisits decision 455). On plain ground a turn is a leaf's centre and the pull only
  drops turns, so round a blocked or dearer tile a route bent at the centres of the tiles beside it, half a tile off,
  and round a block it went out to the corner tiles and back. Now, for the next turn between the walker and the turn
  after it, the obstacle corners inside that triangle (the corners of tiles and sub-tiles the kind can't cross or crosses
  dearer than where it walks, and the vertices of map objects' shapes, a trunk wrapped on its polygon) give the taut chain
  round them; each corner is rounded on an arc of the kind's radius centred on it, met and left at tangents, 1 to 3 cut
  points by angle, rounded away from the corner, and at radius 0 the bend stands 1 milli-tile off it, sharp in the sim
  (the view's curve, #187, smooths it). The corners come from a struct the game supplies beside `ILineCost`, in
  `Loum.Core`, allocating nothing, Messy's reading its terrain costs, masks and placed shapes, so both searches and any
  game get it. A wrap is kept only when every new segment passes the exact line test and the effort is no more than the
  turn's today (decision 420's rule), else the turn is cut as decision 468 does; its first tangent point becomes `Next`
  and its arc points the cut (decision 469, no new field), a second corner reached as the walk's following turn through
  the way on asked ahead; the pull then runs again. Its cost on the routes benchmark is to stay within +5 % of the walk's
  time, else the plan comes back with the profile. Routes, arrival times and checksums change once. Chosen over a native
  call for the corners (the Mosaic only, more ABI), the lab's slide along the bisector (no corner to centre an arc on),
  only impassable corners (the user's map bent round dirt as much as water), and a minimum arc at radius 0.
  Built in #186, with decision 471: `Loum/Core/TurnWraps.cs` and `GridCorners.cs`. `IObstacleCorners`, beside
  `ILineCost`, gives the corners in or about a turn's triangle as a span read until its next call;
  `TurnWraps.Wrap<TLine, TCorners>(ref line, ref corners, from, turn, after, radius, pace, points)` keeps those in or on
  the triangle, 4,096 at most (more is no wrap), and gift-wraps the chain round them, each corner the one furthest round
  toward the turn as seen from the last, a nearer one first where two are in line, 16 at most (a longer chain is no
  wrap). At radius 0 a corner's bend is a milli-tile off it along the outward bisector of its lines in and out, each
  coordinate rounded away from it, so a tile's corner is bent round (−1, −1) off it; past 0 its arc is met and left at
  tangents (from a point, or across from the last corner's arc), its points between them the rational quadratic
  `TurnCuts` draws with, counted and paced as decision 468 counts them. Whole numbers only, 128 bits where a product
  needs them. Kept when every line of the whole chain, from the walker to the turn after, passes the game's line test
  and its effort is no more than the two sharp legs'; none when a point would be the walker's own or off a map. An
  overload takes the two legs' effort as the walk priced them pulling, as `TurnCuts.Cut` gains one, so neither tests
  them again. `GridCorners.Add<TCells>` finds the convex corners of a map's obstacle cells over an `IGridCells` struct,
  a tile or a cut tile's sub-tile, band by band in a fixed order: one obstacle of the four cells round a point, or two
  facing across it, off the map an obstacle, a point on the triangle's edge among them; each tile it meets read once
  into two rolling rows of its corners' cells (a caller's scratch), a row of points with no obstacle round it passed
  over; into a caller's span, −1 when it's full. Messy: `MessyMap.Corners` (decision 471's cells, and under the Mosaic
  the placed shapes' vertices in or on the triangle where their rings bend outward; under JPSW a tile under a footprint
  is an obstacle whole, as its line test has it), into a scratch of 4,096 corners, a turn with more not wrapped, so the
  walk allocates nothing; `Walking.Way` wraps the turn before it cuts it, both given the legs' effort the pull found,
  the switch and the radius a test's (`MessySystems.Add`), the game's radius 0 until #172. A tolerant load's `Reroute`
  pulls afresh, letting a wrap's bends go as it lets a cut go. The F1 route traces the bends. Under the Mosaic
  `Straight` refuses a line a stretch of which would end, rounded to the milli-tile, on a cell the kind can't cross, as
  `SetStep` refuses that step (PR #190's review): a line passing a closed tile's corner by under half a milli-tile,
  which the routes' exact test passes, stood a walker short of the corner asking it again every two ticks for ever, on
  master too, and wraps bending a milli-tile off corners met it often; JPSW's corner rule already refused it. Tested:
  the geometry on planes (`TurnWrapsTests`: the cases' bends exactly, a chain's corners held whole, an arc's lines all r
  off its corner, 2,000 random turns round a block each clear and no dearer, a wall or dear ground the corners don't say
  leaving no wrap; `GridCornersTests`, 600 random triangles at 2, 4, 5 and 8 sub-tiles a side against every point found
  one by one); the four agreed cases walked under both searches, bends exactly as the user's diagram puts them, (1999,
  1999) off the water's corner, (999, 999) then (999, 2001), (2001, 999) then (999, 999) from the grid's first corner,
  and at a radius of 250 arcs 259 and 262 off the corners, no line nearer than 250 (`MovementWrapTests`); a strict save
  mid-wrap, at radius 0 and 250, walking on as never saved, checksum alike; the review's two walkers a closed corner
  stopped (seed 1's unit 6 off a wrap's bend, seed 6's unit 2 on a line pulled straight) arriving; seeds 1 to 6 under
  both searches, every unit arriving and every line a tick shows a walker on (its stretch, the rest to its next point,
  and on through the points it holds) open by the walk's exact test and sampled at its exact points every milli-tile on
  no cell it can't cross nor in a shape, some turns wrapped; and posts at 2, 4, 5 and 8 sub-tiles a side, wrapped round
  touching none (`FootprintTests`). Tests that pin sharp or cut turns, the delay's waits or a load's repair walk
  unwrapped; the seed's route arrives 3 ticks sooner under JPSW (389) and 5 under the Mosaic (362). The smoke run walks
  a right angle round a wall, bent a milli-tile off its corner, and the second case on the map's grass, hugging the
  water's side a milli-tile off it, under each search. `TurnWraps` keeps an arc's lines r off the chain's own corners
  alone, another corner beside a line in or out unlooked at: moot at radius 0, a TODO for #172.
- **A wrap's chain is held in the walk, its obstacles judged against the dearest ground it stands on** (decided
  2026-11-18, decision 471; #186's questions and its benchmark gate, it amends decision 470). A cell is an obstacle for
  a wrap when its kind can't cross it or it costs more than the dearest of the cells under the walker, the turn and the
  turn after, so a walker never bends round its own cell and a patch the route walks onto bounds nothing. At a radius
  above 0 the arc's points lie on the circle of radius r / cos(α/2), α the angle a piece turns, so every chord keeps at
  least r off the corner. The wrap is on whatever `turn_cut` says (that governs open-field turns and the fallback); tests
  that pin sharp turns switch it off. Decision 470 took one corner a search, and round a stand of trees that asked a new
  route at every corner (22 searches a route became 95 on the wooded benchmark map, the walk 1.58× slower): the walk now
  holds up to 3 more bends of the chain in its cut's fields (decision 469, no new field) and asks its way on only after
  the last. Its cost is then judged on both the routes benchmark and Messy's own seeds (on which the wrap already arrives
  2.6 to 4.4 % sooner), after a profile of why the Mosaic's search from a bend costs about 9 % more than from a cell's
  centre; the +5 % budget is revisited with those numbers, not applied to the benchmark alone.
  Built in #186: `TurnWraps.Wrap` gives the walk as many of the chain's corners whole as its next point and its cut's
  three fields hold (`Held`: at radius 0 up to four bends, past it each corner's arc of 2 to 4 points), and the walk
  asks its way on from the last; the cells are judged so in `MessyMap.Corners` and the benchmark's `RouteCorners` alike.
  The arc's radius is the least whose chords keep r off the corner, found as the arcs are worked out (grown by what the
  nearest chord lacks, then halved down), since α turns with the radius: r / cos(α/2) to the milli-tile, 259 and 262
  round the second case's corners at r = 250. The wrap is on whatever `turn_cut` says; tests that pin sharp or cut turns
  pass `wraps: false`. The profile (the routes benchmark's walk, each search timed): a Mosaic search asked at a bend
  costs what the same search asked at its cell's centre does, the kernel searching from the leaf (162 and 163 µs on the
  bare map, 3,106 and 3,106 on the wooded); searches asked at bends cost more than those asked at cells' centres for two
  reasons. They're asked beside the obstacle the route still goes round, where a search costs more: from the turn the
  wrap stood in for, 161 µs on the bare map, against 98 for a search asked at a cell's centre on average. And a bend's
  leaf has no portal on it, so its search neither starts from a node of the portal graph nor recalls the route just
  found to the same goal (decision 427's memo, kept by node): 211 µs against the turn's 161. Through the portals at a
  like distance (about 200 tiles), 184 µs asked at a bend against 101 at a centre on the bare map, and 3,579 against
  1,536 on the wooded; in the box round the goal, 98 against 76 and 1,377 against 1,575. No defect of the wrap's: a memo
  a search from any leaf of a piece could recall from would be the kernel's, and is left as it is. Measured, the routes
  benchmark's 300 routes walked wrapped against cut, the walk before decision 470, a route's own time at the median (the
  95th percentile), searches a route and the effort: on the bare map the Mosaic 1.075× (1.201×), 8.0 searches become
  8.3, 0.42 % less effort, JPSW 1.035× (0.969×), 12.9 and 12.9, 0.72 % less; on the wooded map the Mosaic 1.122×
  (1.084×), 21.8 become 22.9, 1.02 % less, JPSW 0.977× (0.980×), 30.8 become 29.7, 1.09 % less; 33 to 77 % of turns
  wrapped. PR #190's review then cut what a take costs (each tile the scan meets read once into two rolling rows, the
  shapes' vertices of the triangle alone, the corners told in or out once, the sharp legs priced by the pull not tested
  again): the wrap's own time a route, its corner scan among it, fell from about 13 to 10 µs on the bare map under the
  Mosaic and 37 to 19 under JPSW, from 250 to 340 to 185 on the wooded under the Mosaic and 57 to 29 under JPSW, about 1
  % of a walk, so the same rows measured again are alike within their noise: 1.085×, 1.031×, 1.122× and 0.983×. On
  Messy's own maps, seeds 1 to 6, every walker sent near a corner of the map: under the Mosaic 19,987 ticks to arrive,
  summed, became 19,367 (−3.1 %) and its searches 547 became 484 (−11.5 %); under JPSW 20,651 became 19,724 (−4.5 %) and
  519 became 470 (−9.4 %).
  Fixed in #263: a wrap is kept only where every point the walk holds of it stands on a cell the wrap doesn't take as an
  obstacle (`MessyMap.OffObstacles`, the cell's cost against the dearest of the three), else the turn is cut. A corner
  on the walker's own leg whose dearer cell lies beyond that leg, outside the triangle, was bent round from the wrong
  side, a milli-tile into that cell, which the line test lets through where it's only dearer; the way on was then asked
  from the cell's piece, and under the Mosaic its portal, two tiles behind, led back to where the walk had wrapped from:
  on the lab's s2048_dense one walk of 300 went round for 3.5 million ticks. The kernel's answers were the same with and
  without its memo, so the library was not at fault. Now all 300 arrive, 151 of them walked otherwise, their ticks and
  effort summed 0.09 % less; on the lab's five other maps every walk still arrives, 39 to 133 of 300 walked otherwise,
  their ticks summed from 0.24 % less to 0.01 % more. Wraps bent a milli-tile into dirt on Messy's own maps too: seed
  1's route under the Mosaic arrives 14 ticks sooner (348), and the mixed map's wrapped walks change under both
  searches; CI's checksums are unchanged. The routes benchmark's walk keeps a wrap by the same rule. Tested on the
  smallest map that showed it, 80 tiles a side, a road costing 1 down the diagonal through ground costing 6, shifted a
  column at the storage tiles' edge (`MovementWrapTests`).
- **The repo's .NET is .NET 11** (decided 2026-11-18, decision 472; #189). Moved from .NET 10 before the code grows
  further: every project in `Messy.slnx`, the Godot project, `Samples/` and `Legacy/` (a Legacy project that needs more
  than its target framework changed stays on .NET 10, Legacy retiring), the SDK pinned in `global.json` to the current
  .NET 11 SDK from Microsoft's release metadata, the packages at their 11 versions where they have them, the Roslyn
  version the generators build against kept where Godot's generators need it, and the notices' runtime entry. Pinned
  at its first release (2026-11-10) rather than waiting for its first servicing patch, which comes as a one-line bump.
  .NET 11 is a Standard Term release, supported two years, about as long as .NET 10's LTS. Gains: the JIT's work (among it
  bounds checks removed for index-plus-constant patterns, as grid neighbours are read) and C# 15 (union types, closed
  hierarchies), whose adoption is its own work. Players' minimum hardware rises with it: on x86/x64, x86-64-v2 (CX16,
  POPCNT, SSE3 to SSE4.2), which Windows 11 already requires, with x86-64-v3 (AVX2) only for its ready-to-run code,
  older CPUs jitting that code at start; on Arm64, as Microsoft's compatibility page states it, the build that moves
  recording it here. The sim's checksums must be byte-identical to .NET 10's (integers only), a difference a bug.
  Built in #189 as: SDK 11.0.100 (runtime 11.0.0), the latest in Microsoft's `release-metadata/11.0/releases.json`,
  its linux-x64 archive's SHA-512 checked against that file's; `net11.0` in every project, `Legacy/` and `Samples/`
  among them. No `Microsoft.*` or `System.*` package was at 10.x; what changed: BenchmarkDotNet 0.15.8 to
  0.16.0-preview.2, a preview until 0.16.0 ships (#201), since 0.15.8 has no .NET 11 moniker and ran no benchmark out
  of process, its runs building in a `.bdn/` beside the project, now ignored by git; the analyzer tests' Roslyn
  override 5.9.0 to 5.12.0, the SDK's own compiler (C# 15); and Legacy's `Microsoft.Extensions.Logging.Abstractions`
  from 11.0.0-rc.1 to 11.0.0. Roslyn stays at 4.14.0 for our generators (Godot.NET.Sdk 4.7.2's generators reference
  Roslyn 3.11), and CSharpier 1.3.0 and ReportGenerator, with no `net11.0` build, roll forward to the 11 runtime by
  their own runtimeconfig (CSharpier 1.4.0 has one, but lays out 69 files differently). .NET 11's analyzers asked for `StringComparison.Ordinal` on the char overloads of
  `StartsWith`, `EndsWith`, `IndexOf` and `LastIndexOf` (CA1307, which now has those overloads) and a
  `ReadOnlySpan` for two spans only read (CA1517): fixed in code, no rule turned off. .NET 11's Monitor, moved into
  managed code, allocates on a contended wait, which `SemaphoreSlim` made in Loum's threads: decision 476 (#191) took
  them off it first. With EventSource off, as file-based apps (`dotnet run --file`), trimmed and AOT builds have it,
  .NET 11's first wait in a process that blocks in the OS allocates 184 bytes more, on whichever thread blocks first, a
  prepared one included; with it on, as every build here has it, nothing: a trimmed or AOT export must revisit
  `Wakes.Prepare`. The checksums of CI's runs came out byte-identical to .NET 10's. Microsoft's compatibility page
  ("Minimum hardware requirements updated", .NET 11), exactly: on x86/x64, Apple, Linux and Windows alike, the
  baseline rises from x86-64-v1 to x86-64-v2, adding `CX16`, `POPCNT`, `SSE3`, `SSSE3`, `SSE4.1` and `SSE4.2` to
  `CMOV`, `CX8`, `SSE` and `SSE2`, and the ready-to-run target becomes x86-64-v3 on Windows and Linux (`AVX`, `AVX2`,
  `BMI1`, `BMI2`, `F16C`, `FMA`, `LZCNT`, `MOVBE`), unchanged on Apple; on hardware below x86-64-v2 ".NET fails to
  run" and "might print a message similar to: The current CPU is missing one or more of the baseline instruction
  sets", so the game doesn't start. On Arm64 the minimum doesn't change (Apple M1; armv8.0-a on Linux and Windows);
  the ready-to-run target becomes armv8.0-a + LSE on Linux and armv8.2-a + RCPC on Windows, a device below it jitting
  those images at start. This machine (Ryzen 9 7950X) supports x86-64-v4; the Windows CI VM's logs name no CPU, but
  it is a Quickemu VM on this machine. A fresh thread's wait state, measured in Loum.Tests: 192 bytes on .NET 11 at
  its first `WaitOne(0)`, `Sleep(0)` or blocking wait, none on .NET 10. Benchmarks against .NET 10, out of process on
  a busy machine: level but for `Tick.Needs` at 1,000,000 units, ×1.30 in both rounds (1.10 ms against 1.44 and
  1.47), to measure on a quiet machine (#203).
- **CI skips documentation-only pushes and runs as parallel jobs, a fast gate first** (decided 2026-11-19, decision 473;
  #179 and #180). A push or PR that changes only `Docs/**` or Markdown runs no build, except where a build reads the
  file (`THIRD_PARTY_NOTICES.md`, the data, any Markdown the bake, a generator or a test reads), with a small job reporting
  success under the gate's name if master requires it; the weekly fresh run and a run by hand still run everything. The
  Linux job, 24 minutes in sequence (measured on PR #185: build and Debug tests about 2.5, Release and Profile 4.3,
  native debug 6.5, sanitizers 2.5, coverage 8.1), becomes jobs that share only the checkout: `fast` (setup, formatting,
  Debug build, tests and checksums: the gate a reviewer reads), `release`, `native-debug`, `sanitize` and `coverage`,
  two at a time on this machine (the two-heavy-builders rule), every job green before a merge as today, a new push
  cancelling all of an older run's jobs. Windows leaves PR runs until its VM is back (ignored since 2026-11-14), staying
  on master pushes and the weekly fresh run. Coverage stays on every PR, its floors gating.
  Built in (2026-11-19, #179): `ci.yml`'s `push` and `pull_request` triggers take a `paths:` list, everything (`**`)
  but `!Docs/**` and `!**/*.md`, then the Markdown a build reads taken back, the last pattern a file matches deciding
  (Forgejo's `paths-ignore` has no exceptions): `THIRD_PARTY_NOTICES.md` (every Release build checks it, #57),
  `**/AnalyzerReleases.*.md` (the analyzers' and generators' release tracking, AdditionalFiles of their builds),
  `Messy/Data/**` (the data, `GD.backlog.md` among it) and `Messy/Art/**` (the bake's assets); nothing else in the
  build or the tests reads a `.md`. Chosen over `paths-ignore` with a guard job, which could only fail a change to an
  excepted file, never build it. Master requires no status, so no stand-in job: a docs-only PR shows no run and is
  merged on its review. `schedule` and `workflow_dispatch` have no filter.
  Built in (2026-11-19, #180): `ci.yml`'s Linux job is `fast` (C++ and C# formatting, Debug tests, the four Debug
  checksum runs), `coverage`, `native-debug`, `release` (Release and Profile tests and checksums, the game's Release
  build) and `sanitize` (the sanitized tests, then RandN's Vector128 and plain paths), in that order so the longest
  starts beside `fast`; each runs the checkout, the cached SDK, the mirrors (`.forgejo/ci/mirrors.sh`, one copy) and
  `./setup.sh` itself, and each checks its own checksums alike and uploads them (`checksums-linux-fast`,
  `-native-debug`, `-release`). `checksums` puts the three together and checks all 9 alike, as the one job did;
  `compare` reads them and `checksums-windows`. `windows` is one job with what it ran before, `if:` not a
  `pull_request`, so `compare` is skipped with it on PRs. The runner already took 2 jobs at once (`capacity: 2`, which
  `linux.sh` writes; seen in the logs, two jobs overlapping and never three), so nothing on the machine changes.
  Measured on PR #212, with master's old single job holding the other slot the whole time, so one job at a time:
  `fast` 3.9 min, `coverage` 11.1, `native-debug` 8.8, `release` 7.0, `sanitize` 4.9 (setup about 1 min of each);
  a failing C# test failed `fast` in 3.2 min, a leak only LeakSanitizer sees failed `sanitize` alone, and a push
  cancelled every job of the older run.
- **A unit has a body, named from a list, and each movement and body pair used is a set of routes** (decided
  2026-11-19, decision 474; #172). A `bodies:` section in `units.yaml` lists named bodies, each with a radius in tiles
  (0 to 0.5), and a unit type's `mobile` names one (`mobile: { speed: 1.5, body: large }`); with none, a unit is a point
  of radius 0, as before. Messy derives the kernel's kinds (decision 457's radius a kind): each (`moves`, body) pair the
  data uses is one kind, its costs the terrains' under `moves`, its radius the body's, so terrains and their costs don't
  change; `check` reports the route sets and refuses an unknown body, a radius out of range, and more than
  `Map.MaxKinds` pairs. C# closes cells by a radius as the kernel does (decision 462, terrain tiles as shapes), for the
  walk, orders, edits and loads (decisions 440, 442, 464); the turn cuts and the wraps take the unit's radius. Past
  radius 0, a tile the kind can't cross and the map's edge are squares grown by the radius, touching allowed (a body of
  0.5 still fits a one-tile corridor), while shapes keep decision 437's rule (touching is a cut); the route tables' hash
  takes each radius past 0. A body keeps clear by its radius within the rounding of its walk: a walker re-aims at its
  waypoint from each step end rounded to the milli-tile, so on a slanted line it drifts from the line tested, by 8.6
  milli-tiles at most with 5 sub-tiles a side, 15.2 with 8 (1.9 on whole tiles), and so a line from a point already
  within the radius of an obstacle, not touching it, isn't cut by that obstacle when it moves no nearer to it (one sign
  test for each obstacle, never their union, in the kernel's line test and every C# line test): every point a walker
  reaches has a way out, and none stands for good (the user's choice, A, over checking every step against the radius,
  which holds step ends clear but can livelock in a gap of exactly twice the radius and still needs the way out
  mid-step, and over storing each line's origin in the walk, a save format change; measured, the deepest a body stood
  within its radius was under 1 milli-tile). From within the radius of one tile of a wall, a line along the wall is cut
  by the next tile; a line away is clear, and the walker sets off aside (decision 463). JPSW
  stays frozen (decision 433): a unit whose body has a radius is refused under `--search jpsw`. A unit doesn't keep
  clear of other units by its body; that is avoidance, its own design. Chosen over a radius per movement kind (a second
  body size meaning a kind whose costs every terrain repeats, or a `like`), over a free radius per unit type (any
  distinct value a set of routes, near-equal ones costing double), and over a list under `map:` (beside the map's own
  `size`, and not about the map).
  Built in #172. Data: `bodies:` is Messy's `BodyEntry`, keyed by body, its `radius` a `[Tiles(Min = 0)]` field whose
  check refuses past 0.5 tile (the attribute's bounds are whole tiles); `mobile` gains `body`, an `Id<BodyEntry>?`. A
  body no entry has is decision 306's warning, as any optional name the data doesn't declare: the field left out, the
  unit a point in a Debug run, the bake's MSBuild warning failing a Release build; that is the plan's "refuses". The
  route kinds are `MessyTerrains.Kinds`: each (`moves`, body) pair a `mobile` unit uses, by the kind of movement's place,
  the point first, then the bodies by key, ordinal; a kind of movement no unit uses is no longer a kind of zero costs, so
  the terrains' own list of kinds no longer counts against `Map.MaxKinds`, the pairs do, refused at the first unit's
  check. `check` says them in a note after the diagnostics ("3 kinds of movement for routes: walk (point), walk with
  large, walk with small."): a new `DataCheck.Note`, kept in `DataLoad.Notes`, printed by `check`, shown by neither the
  language server nor the bake. A unit's `Mobile.Kind` (was `Moves`) is its pair's place, baked again on every build and
  load; a load across a body's edit re-derives it, and the save's format is unchanged (only `Messy.Game.Mobile`'s field,
  never saved, and the schema's new section). Messy's data has no body yet: its values are the designer's. On today's
  data the route tables' hash, every route and `run`'s report, at 1 and 4 threads, with 3 path workers and under JPSW,
  through CI's `--move` and `--edit`, are master's; the checksum changes once, as for any new section, the save's table
  of names holding `bodies`.
  The kernel (`LOUM_ABI_VERSION` 34, behaviour only): decision 462's growth covers the tiles a kind can't cross and the
  map's edge, terrain tiles as shapes, for a kind with a radius alone (a kind of radius 0 keeps master's tables to the
  bit). A tile is `rough` when such a tile lies within one tile of it, two past half a tile's radius; on a rough tile a
  leaf whose floored centre is nearer than the radius to one is closed (`lay_marks`, `mark_of_leaf`), a step between
  leaves one of whose tiles is rough is dropped when its segment comes nearer than the radius to one (`mixed_steps`,
  `terrain_cuts`), a rough tile is never `plain`, and `loum_mosaic_clear` tests the three by three round each tile it
  sweeps and round its ends' (`terrain_near`), each by `nearer_than`, a segment against a closed square in whole numbers,
  128 bits where a cross product squared is compared. Touching such a tile is allowed (a body of 0.5 fits a corridor a
  tile wide, its centre on the middle line, as the plan's Q4 has it), where touching a shape stays a cut (decision
  437). An edit that turns a tile crossed or not lays the rough flags again round it and rebuilds the storage tiles
  they reach. Tested natively: `nearer_than` against doubles; a sub-tile 100 off water open at 100 and closed at 101, a
  whole tile half a tile off the edge open at 500 and closed at 501; a line 300 off water clear at 300 and not 301, the
  map's edge alike; a step past a water corner, 139 off it, none at 140 where its ends are open; routes on wooded maps
  at 150, 400 and 650 each the cheapest of a reference graph that holds the same rule, every leg clear, and every leaf
  closed where the reference's own test closes it and nowhere else; and edits of costs, objects and masks at radii up to
  a tile each leaving a fresh build's tables and routes.
  C# closes a cell by the radius as the kernel does (`MessyMap.Closed`, `MessyMapClosures.cs`): a whole tile or a cut
  tile's open sub-tile, its floored centre within the radius of a placed shape (`Footprints.Near`, the kernel's point
  test written again in whole numbers) or nearer than it to a tile the kind can't cross or past the edge; computed once
  over the tiles a shape or such a tile can reach, and again round an edit's rectangle. `TileCost`, `CellCost` and the
  nearest place (`Reachable`) read it; a wrap's corners don't (`GroundCost`), its arcs keeping the radius off the
  ground's own corners. Tested at 2, 4, 5 and 8 a side and radii 0 to 500 against the routes' line test of one point at
  every cell's centre. Under the Mosaic a kind with a radius asks the routes every line (`AsksLines`), objects or none,
  so `Straight`, the pull, cuts, wraps, `Aside` and an order's point (`ComeTo`) keep the radius. An edit's moves
  (decision 442) and a walk's goal (decision 440) take a body off a point the edit brought within its radius, on the
  rectangle or a tile round it (`Room`), and a body walking whose way on an edit brought within it stands where it is and
  asks again (`KeepClear`); a tolerant load moves it by `Reachable` as before (decisions 464 and 467), a body made larger
  among the moved. The wraps take the walk's per-kind radius; past 0 an arc is held off every corner the game gives, the
  chain's own and those beside its lines, measured where a line's box grown by the radius holds them (#186's review,
  the `TODO(#172)` gone), and `MessyMap.Corners` gives the shapes' vertices within the radius of the triangle too; grid
  corners outside it are left to the line test. JPSW refuses route kinds with a radius when the walk is made, naming
  them. The view: F2 shows the selected unit's kind, its closed cells hatched and every shape grown by its radius; F3
  the selected unit's kind's structure, named over the map's corner; a body's disc is the circle of its radius on the
  ground. Tested (`BodyDataTests`, `BodyTests`, with the real data given goblins of 0.2 and orcs and trolls of 0.4):
  the note, the refusals, the unknown body's warning and bake line; each unit's kind; on seeds 1 to 6 every line a body
  walks, sampled every milli-tile, its radius off every closed tile, the edge and every shape, and every unit arriving; a
  goblin threading a gap of 0.7 tile an orc goes round; orders onto points within a radius of water or a tree going
  where the body has room; an edit's rock moving an orc 150 off it to its tile's centre and a goblin rerouted, every tick
  the radius off; a goblin standing the tick an edit's rock comes within its radius of its way, asking again, then
  arriving; a tolerant load across a large body of 0.5 moving an orc 450 off water; a save mid-walk continuing as never
  saved; JPSW's refusal; a tick of bodies walking and one of orders allocating nothing (decision 49); and a dev check
  building an edited mosaic anew for radii to 700. The smoke run checks a
  goblin threading a gap an orc goes round once the data has two bodies, and skips it, saying so, until then; with the
  bodies the tests give it, it passed under the Mosaic, and `--search jpsw` refuses the game, as decided.
  Measured, the routes benchmark's map with one kind against two, the second a body (`bodies [woods] [radius]`, one run
  each on a quiet machine): bare, the build 289 ms against 567, a whole route's median 405 to 414 µs for the point and
  440 to 443 for a body of 0.2 or 0.4 (p95 710 to 737 against 758 to 760); wooded, 1,640 against 3,113 (0.4) and 3,377
  (0.2), 6,412 to 6,627 µs against 8,026 (0.4) and 8,728 (0.2), p95 about 11,200 against 14,069 and 15,262: a body costs
  its own tables, and its searches near what it can't cross the mixed steps' tests.
  PR #198's review, the way out (the amendment above): a walker's points drift off the line it was tested on, 1.9
  milli-tiles at most with whole tiles, 8.6 with sub-tiles of 200 and 15.2 of 125 (an exact simulation of `Leave` and
  the mid-step rounding, 3,000 lines up to 12 tiles), so a step's end could lie inside the radius, every line from it
  refused, and an order asked from it stood the body for good with its goal let go (2 of 16 seeds of the review's
  probe). Past a radius of 0, a line that starts nearer than the radius to a tile the kind can't cross, a tile past the
  map's edge or a shape's edge, off it, and moves no nearer to it is clear of that one, every other tested as before
  (`leaves_square`, `square_cuts`, `moves_off` in `layout.cpp`; the distance to each is convex along a segment, so one
  sign test at the start); a point's test, a leaf's closing and radius 0 are unchanged, and a kind's steps keep the same
  rule, though none starts so near. Obstacle by obstacle, never their union: from inside the radius of one tile of a
  wall, or of the map's edge, a line along it is cut by the next tile, which it didn't start near, and one along a
  boulder's long side by its corner, the next edge's end; one straight away is clear, and decision 463's aside finds the
  walker's cell's centre or a neighbouring one that way. The wrap's corner test (`TurnWraps.Leaves`) lets its first line
  leave a corner the walker stands too near alike. A kind's radius past 0 goes into its tables' hash (`sides_hashed`),
  as its lines keep it where its tables alone are a point's (a map of grass hashed alike at 0, 0.2 and 0.4 before); at 0
  the hash is as it was. And a wrap is given the grid's corners just outside its turn's triangle within the radius
  (`GridCorners.AddBeside`, each side row by row along its reach, none `Add` gives), as the shapes' vertices were, so
  its arcs hold off them. Tested: the way out against doubles for squares and shapes, and in the line test, away, along,
  toward, from the edge itself, and past another obstacle; the review's probe on 16 seeds, every body arriving, which
  fails on seeds 1 and 2 with the way out taken off; an order on every tick of a walk hugging trees and an edit beside
  it, both radii; a slanted gap just over twice the radius, gone round; a wall, the map's edge and a boulder's side,
  obstacle by obstacle; the hash, which an all-grass map's three kinds share without the radius; the corners beside,
  each once, those exactly at the radius on a cut tile's edges among them. Measured, the deepest a body stood inside its
  radius in the probe: 0.76 milli-tiles (pinned at 16, past the simulated 15.2 at 8 a side). At radius 0 the checksums
  of CI's runs are the branch's before, and the route tables' hash and every report master's. With decision 475's
  amendment (#192): a tolerant load keeps a held way only where every kind's tables hash as the save's, which a radius
  past 0 is in, so a reload that changes a body's radius alone pulls its walkers afresh (tested, and not so with the
  radius taken out of the hash); where it keeps one, each held piece passes the walk's own line test (`Straight`), the
  radius and the way out in it.
  Built in #213: Messy's own units have bodies, placeholders marked `TODO` in `units.yaml`'s `bodies:` (`small`, 0.2
  tile: skeletons and goblins; `large`, 0.4: orcs and trolls), so its walkers use 2 route kinds, `walk with large` and
  `walk with small`, and no point kind (`check`'s note). JPSW stays frozen and refuses them, so its runs on Messy's data
  take a copy whose units are points (the user's option 1): Messy's CLI command `points <data> <copy>` (`PointsCommand`)
  writes every `*.yaml` with the top-level `bodies:` section and every `body` key of a block or flow map dropped, a line
  scanner that tracks flow depth across lines and keeps comments, quoted text and every other line, then loads both
  folders and refuses the copy unless its `GameData.Dump` is the data's without the bodies' lines; it writes over an
  empty folder or a former copy only (its `.points` marker), deleting the copy's own `*.yaml`, never in a linked folder.
  CI's JPSW checksums run on `artifacts/data-points`; the JPSW smoke run is `Messy/Tools/SmokeJpsw/SmokeJpsw.cs`, which
  bakes the game from the copy (`-p:LoumBakeData`), runs `-- --smoke --search jpsw` and bakes Messy/Data back, failing,
  on Ctrl+C, and on Unix on SIGTERM or SIGHUP too, a hangup's bake back logged to a file (a hard kill leaves the copy's
  bake until the next `dotnet build`); CI builds it.
  The tests take `GameDataFileTests.Points`. The tests of a point's walk (MovementTests and the suites on it, the
  footprints', edits', saves', wraps', cuts', the structure's) take the points copy under both searches, keeping
  master's expectations; BodyTests keeps its own bodies on the copy (skeletons points beside goblins small and orcs and
  trolls large), the real data having no point left. `RealDataBodyTests` walks the real data itself under the Mosaic,
  seeds 1 to 6, goblins and trolls on odd seeds, skeletons and orcs on even ones: every unit sent to a tile's centre its
  body has room at and a route leads to; a 3 by 3 block of rock put across the way of a walker asking nothing, which
  must turn it, stand it asking again, or stop it; a strict save and load, every tick after as the sim never saved; a tolerant reload across a
  trivial data edit, every walker keeping the whole way it held (decision 475's amendment on bodies); and every unit
  sent again. At 1 and 4 threads alike every tick, the 4 threads' passes split; no order refused; none within its
  radius past the walk's drift (the deepest 0.21 milli-tile); every unit ending on its last order's goal. JPSW's
  checksums on the copy are master's on its data; the Mosaic's change once and are alike across CI's runs. A JPSW that
  keeps a body's radius would retire the copy: the command, its test, the tool, CI's steps and `Points` in the tests.
  Measured (`-- bodies [woods] 200 400`, the report now taking each kind's radius, on a busy machine): on the 512 map,
  wooded, one point kind built in 1.6 s and 15.8 MB, the two bodies' kinds 3.3 s and 25.6 MB, a whole route's median
  6.5 ms for the point and 9.3 and 8.5 ms for the bodies; bare, 0.29 s and 3.9 MB against 0.59 s and 7.7 MB, 0.41 ms
  against 0.44.
- **A tolerant load keeps a walker's cut while it still holds** (decided 2026-11-19, decision 475; #176's Q2, it amends
  decision 469's "a tolerant load's `Reroute` drops a cut"). Dropping it, with the way on it had asked, made a walker wait
  at its next waypoint after most hot reloads (`--watch`): with cuts, 11 to 24 of 48 arrivals came later than the run
  that never reloaded, sharp turns 2 to 9. Now a tolerant load keeps a walker's whole held way, the point it walks to
  and the cut points and wrap bends held with it (decisions 470 and 471), when every map's route tables hash as the
  save's (decision 428; none hashing 0, so under JPSW it always lets them go), its goal didn't move (decision 467), and
  every remaining piece still passes the line test on the loaded map, which covers what the hash doesn't (a shape moved
  without flipping a sub-tile, a body's radius); otherwise it is pulled afresh as before, so an edit of the map's routes
  repairs as decisions 464 and 467 have it. The cut settings aren't compared, a save not holding them: a changed
  `turn_cut` takes effect from the next turn, the points held, at most 3, having been clear when taken and still clear.
  Keeping the point walked to as well, not the cut points alone, is what removes the waits: across 8 reload moments
  with 6 walkers, seeds 1, 2 and 3, later arrivals went from 4, 7 and 9 of 48 (cuts dropped) and 4, 7 and 6 (cut
  points kept) to 0, 0 and 0 (the user's choice, B2, over keeping the held way on any edit, which sent walkers on
  toward a waypoint an edit had made the wrong way). The way on asked is still asked again, as decision 450 has it. A strict load needs no repair and keeps everything. #176's Q1 (a few walks arriving a tick or
  more later than the sharp walk) is decided once #186's held chain is measured on it.
  Built in #192: Loum's `LoadRepairs.RoutesKept`, set as the load compares the tables' hashes (`MapTablesDiffering`),
  true when every kind of every map hashes as the save's and none hashes 0; Messy's `Walking.Reroute` keeps the walk
  when that holds, the goal didn't move and `HeldWayHolds` finds each piece, from the end of the step it goes on with
  (else where it stands) to `Next` and through `Cut1` to `Cut3`, passing `Straight`. Tests in `MovementSaveTests` and
  `MovementCutTests`: the hot reload's 8 moments of 6 walkers on seeds 1 to 3, 0 later arrivals pinned; an intact cut
  kept at delays 2 and 4; a cost edit under the Mosaic, any edit under JPSW, and a tile closed on the cut each letting
  it go; a changed `turn_cut` keeping a cut that holds; a shape grown across a held line, and a goal cut off its cell's
  centre, with the masks and tables unchanged, each pulled afresh; `RoutesKept` itself; one checksum at 1 and 4 threads.
- **Loum's threads wait on a spin, then an OS semaphore, never on a `Monitor`** (decided 2026-11-19, decision 476;
  #191, for decision 472's .NET 11 and decision 49's allocation-free tick). .NET 11 moved CoreCLR's `Monitor` into
  managed code: an object's `Lock` (40 bytes) and the lock's wait event (an `AutoResetEvent`, its `WaitableObject` and
  handle, 120 bytes) are made the first time a thread must sleep to enter it, a moment no warm-up bounds (seen up to
  1.4 s into a run and after 900,000 warm-up rounds), and `SemaphoreSlim` waits through it; traced with EventPipe and
  each byte tied to its call, nothing from the JIT, the thread pool or timers. On Unix .NET 11 also runs waits and
  `Thread.Sleep` through its managed wait subsystem, a thread's first sleep or wait making its wait state, 192 bytes
  once in the test project (more in a file-based app, whose EventSource is off; none on .NET 10). `Workers` and `PathSearches` now wake their threads through `Wakes`: a spin as long as `SemaphoreSlim`'s, then
  an OS `System.Threading.Semaphore`, which allocates nothing on either runtime; each Loum thread calls
  `Wakes.Prepare()` (a `WaitOne(0)` on a semaphore never released) as it starts, so its wait state is made then. Measured on .NET 10, three rounds
  interleaved on a busy machine (load 3 to 17): it, `SemaphoreSlim` and a native counting semaphore (a futex behind the
  C ABI) within each other's spread on the path workers' tick, the 4-thread `sim.Step` and the split pass (for example
  25,375, 25,857 and 24,984 µs for 300 asks with 3 path workers). It allocates 0 on .NET 10 and, on a net11.0 build,
  0 in 8 runs of 8 of the allocation tests that `SemaphoreSlim` failed with 88 or 280 bytes. Chosen as the smallest
  change, no ABI change, over the native semaphore, which gained nothing measurable. The runtime's behaviour is to be
  reported to dotnet/runtime by the user.
  Built in (2026-11-19, #191): `Wakes` (`Loum/Core/Wakes.cs`, internal) counts the wakes given less the threads asleep,
  and releases the OS semaphore only for what the sleepers are owed, so a wake given before its sleeper reaches the OS's
  wait is kept for it; its spin is `SemaphoreSlim`'s, 140 turns, 4 on a single processor. `Wake(n)` and `Wait()` take
  the places of `Release` and `Wait` in `Workers` (`_start`, `_done`) and `PathSearches` (`_work`,
  `PathSearchesCheck.cs` too), the same handoffs in the same order, the CLI's checksums byte for byte those of the build
  before. `Wakes.Prepare()` makes the calling thread's wait state, which its first OS wait or sleep makes otherwise at a
  moment nothing bounds (192 bytes on .NET 11, none on .NET 10, measured in the test project with EventSource on, as
  #189 did; a file-based app, EventSource off, measures more): a wait without
  sleeping on a semaphore no one releases, which takes no thread's wake. A `Wakes`' constructor calls it on the making
  thread, the sim's, and each worker's and path worker's loop before its first wait; without it, on .NET 11, a path
  worker whose wakes never ran out first slept in a spin lock's back-off inside a counted search (192 bytes, 2 runs of
  9). Tests: `WakesTests` (a wake kept for the next to wait, a sleeper woken, 30,000 wakes given 1 to 3 at a time each
  taken once, a prepared thread's first sleep in the OS allocating nothing), `WakesAllocationTests` (a pass whose
  workers sleep before their wake and whose caller sleeps at the barrier allocates nothing), 6,000 pool passes of 1 to 4
  workers each waking every worker once and waiting for it, and 3,000 ticks on three path workers answered as the grid's
  own, each run on a thread of its own so that a hang fails it; a lost or doubled wake fails at least one of them
  (checked by breaking the count each way). `RoutesOnWorkersBenchmarks` times a tick's asks and answers on 0 or 3 path
  workers.
- **The path-finding kernel moves into its own library, Mosaic** (decided 2026-11-22, decision 478; mosaic #3's
  questions, it amends decision 452). Mosaic is its own MIT repository, `ncadmin/mosaic` on the homelab's Forgejo,
  which Messy consumes: C++23 inside, public headers C++20 reads, integers only, deterministic; Loum adds its C ABI.
  Its version 1 is the clearance layer (mosaic #1). Version 2 moves today's kernel there (mosaic #3, Q1 to Q9): moved
  and reshaped behind the library's C++ API, a frozen copy of `Loum/Native/src/mosaic/` at the commit the port starts
  from kept in the library's `tests/reference/` as the oracle every step is checked against bit for bit; one set of
  route tables per radius, tables identical across radii shared later only if that pays, routes unchanged; fitting
  paths to the body stays in Messy's C# (decisions 420 and 468 to 471); the box, the portal bucket and the storage
  side stay constants (decisions 447 and 453). The library's gate, `ci/run-all.sh`, runs the format check, the
  integers-only scan, clang-tidy, the tests under four presets, ASan and UBSan, determinism, and llvm-cov with
  decision 126's 95 % floor: it takes over from Messy's CI for the kernel. It enters Messy as `--search mosaic2` and
  `loum_mosaic2_*` beside `mosaic`, Messy's default staying today's kernel, CI comparing the two searches'
  checksums; once they're identical the library takes the names `mosaic` and `loum_mosaic_*`, and
  `Loum/Native/src/mosaic/` is removed in that PR or the next. The old kernel's open work is frozen: #166, #170 and
  #193 move to the library's issues, after the port; the hauling fields (#134) are planned on the library; #135's
  profile and side-by-side are done on the port. From decision 452, the extraction no longer waits for #135: the
  library is proven against the frozen reference and Messy's checksums instead. Publishing it outside the homelab
  still waits for the credit and paper timing with the lab's research partners. Chosen over growing it inside
  `loum_native` until #135: the lab's version 1 already needed its own repository, and Messy waits on version 2.
  Built in #217 (mosaic #3's step 1): `Messy/Cli mosaic-maps` writes Messy's maps in the library's test format
  (`Loum.Core.MosaicMapFile`, what `loum_mosaic_new` is made from, read back from the kernel, with each route kind's
  tables hash), the generator's seeds 1 to 6 and the routes benchmark's bare and wooded maps (`RouteDraws`, compiled
  into the command too), and the library's frozen reference gives each the hash today's kernel prints.
  Built in #228 (mosaic #3's step 6): the library, tagged `v2.0`, is a submodule at `Loum/Native/extern/mosaic` from
  the homelab's Forgejo, fetched by `setup.sh` and `setup.ps1` (no mirror: it's on this machine's network), built by
  its own CMake into a static library linked into `loum_native`, C++23 with the pinned clang its CMake asks for, under
  the sanitizers with Loum's, never under our clang-tidy or coverage, and a `THIRD_PARTY_NOTICES.md` entry, `Checked:`
  at its commit. `loum_mosaic2.h` (`src/kernels/mosaic2.cpp`) has `loum_mosaic.h`'s calls and answers, a map made
  from each kind of movement's costs and each route kind's movement and radius; the handles (a number never given
  twice), the pool of search states and an edit's turn are Loum's, as the old wrapper's, each state keeping room for a
  route's points, which the library writes as its own `Point`s; an edit whose memory can't be had spoils the map, every
  call that reads its tables then `LOUM_OUT_OF_MEMORY`, its costs, masks and objects still read back (Q-B); each
  library status maps to one of Loum's, a refusal `LOUM_BAD_ARGUMENT`. `LOUM_ABI_VERSION` 35. In the Profile build
  Loum defines the library's `MOSAIC_ZONE(name)` as Tracy's named zone, its sources given Tracy's header; v2.0 marks
  no zone yet, so none shows inside it until a version that does. C#: `Mosaic2` and `Mosaic` share `MosaicMap` (the
  box, the pieces, the portals, the storage hashes, what a check makes anew from), `Search.Mosaic2`. Every checksum,
  tables hash and save's `map tables` under `mosaic2` is the Mosaic's, Debug, Release, Profile and native Debug, at 1
  and 4 threads and with 3 path workers; every C# test a search's row runs under the library too, with the Mosaic's
  pins, `MosaicTests`' own under both, `Mosaic2Tests` beside them for its ABI and its kinds of movement, and the
  allocation tests hold it to no allocation in a tick.
  Built in #230 (mosaic #3's step 6, Q8), the switch: `loum_mosaic2.h` became `loum_mosaic.h`
  (`src/kernels/mosaic.cpp`), `loum_mosaic2_*` `loum_mosaic_*`, with `LOUM_MOSAIC_MAX_MOVEMENTS` beside the old
  constants, and `LOUM_ABI_VERSION` 36; in C#, `Mosaic2` became `Mosaic`, `MosaicMap` folded into it, and
  `Search.Mosaic2` and `--search mosaic2` are gone, `mosaic` the default. `Loum/Native/src/mosaic/` (decision 452's
  folder), its object library and its native tests are removed: the library is now the kernel, its own suite and gate
  testing it, its `tests/reference/` keeping the old kernel frozen for paper 2. The tests' `Mosaic2` rows fold back
  into the Mosaic's, `Mosaic2Tests` became `MosaicMovementsTests` and its ABI tests `MosaicRawTests`; CI's doubled
  runs and its `map tables` diff go. Every checksum file of CI's runs is the one #229's merge wrote, tick for tick,
  and a save's `map tables` the same.
- **The Mosaic library's zones keep Loum's profiling rule** (decided 2026-11-24, decision 481; #233). In the Profile
  build `MOSAIC_ZONE(name)` (`src/kernels/mosaic_zone.hpp`) declares Loum's own zone, a small RAII type of
  `profile.hpp`, not a bare `ZoneScopedN`: it opens a Tracy zone only while Loum's profiler runs, through the same guard
  as Loum's own zones (`profile.cpp`'s `Inside`), and `loum_profile_stop` waits for it as for them (a second at most,
  then Tracy left unfreed, #30). Tracy is built with `TRACY_MANUAL_LIFETIME`, so the profiler exists only between Loum's
  start and stop (decision 369, #30): a bare zone in a Mosaic call before the start dereferences no profiler, and one
  open at the stop reads freed data. Option A, Tracy's own "active" flag on a bare zone, fixed the first and not the
  second; starting Tracy as the library loads goes against decision 369. The library keeps its rule that whatever the
  includer defines only times: the fix is Loum's.
  Built in #233: the pin is `v2.0.1` (mosaic #6), which states its version alike and marks its calls and their steps
  with `MOSAIC_ZONE`, so the Profile build shows its `mosaic::` zones inside the C#'s; nothing in the routes moves,
  every checksum the same. `loum::profile::Zone` begins its Tracy zone under one `Inside` and ends it under another, as
  each of Loum's own zone calls goes in: the stop waits for a begin or an end under way, and a zone still open then, or
  begun before the start, ends nothing. Its source location is a static the macro declares, the library's name with its
  function, file and line, as Tracy's own zones have. `profile.hpp` names Flecs' `ecs_os_api_t` rather than including
  `flecs.h`, the library's sources reading it under their own warnings. The native tests call the Mosaic before Tracy
  starts, while it runs and after it stops (`profile_tests.cpp`), the first a crash with the bare zone. A zone open at
  the stop has no test: with no viewer connected Tracy's zone comes back inactive and its end never reads the profiler,
  so only a viewer shows that case.
- **A thread that ticks is prepared before its first tick, a moved sim's too** (decided 2026-11-24, decision 482; #235's
  follow-up). A thread's first access to `Allocations`' per-thread count of its workers' bytes (decision 188) can make
  that count's storage, a 32-byte array on .NET 11 when its thread statics aren't inlined, as its first wait makes its
  wait state (#191): `Wakes.Prepare` now touches the count too, and `Sim.MoveToCurrentThread` calls it, so a sim handed
  to its runner's thread (decision 59) makes neither in its first tick there, where until now it made both. A test holds
  it: a sim moved to a fresh thread ticks there under the allocation guard, nothing allowed, so a new way to tick on a
  thread that skips the preparing fails it. Set aside: the count kept by the sim, not per thread, which removes the
  cause but changes how decision 188 hands workers' bytes to the guard, which reads with no sim; and `Wakes.Prepare`
  alone, which missed the moved sim. Built in #243: `Allocations.PrepareThread`, a volatile read of the count, called
  by `Wakes.Prepare`, which `MoveToCurrentThread` calls before it claims the sim. The test
  (`A_sims_first_tick_on_a_thread_it_moved_to_allocates_nothing`) has the guard's warm-up run be the move, so its first
  run counted is the first tick there, each tick splitting its passes and waiting in its delivery for a held path
  worker long enough to sleep: without the call it fails every run on the wait state's 192 bytes. The count's storage
  it can't show, the guard's own first reading making it out of the count (#235).
- **The Profile build prepares a ticking thread's Tracy state too** (decided 2026-11-25, decision 484; #243). Decision
  482 holds in every build: in the Profile build a thread's first tick also makes Tracy's per-thread state, the thread
  named "Loum sim" (a UTF-8 name and a native call), its table of zone owners (about 1 KB) and the native side's state
  for its first zone, which a moved sim made in its first tick on its new thread (about 1,400 managed bytes and one
  native allocation, caught by #243's test in CI's Profile step). A `Tracy.PrepareThread()`,
  `[Conditional("LOUM_PROFILE")]`, names the thread, makes its owners' table and opens and closes one empty zone, so the
  native state is made too; `MoveToCurrentThread` calls it beside `Wakes.Prepare`, as the sim's first thread does
  through its warm-up. If an empty zone doesn't make the native state, a native entry point does, with the ABI's next
  version. Set aside: compiling the test out of the Profile build, which would leave the build meant for finding
  allocations breaking decision 49 once a thread.
  Built in #243: in the Profile build that first tick made the thread's Tracy state too, 1 392 managed bytes and one
  loum_native allocation (its name, its owners' table, loum_native's state for its zones), decision 484:
  `Tracy.PrepareThread`, conditional on `LOUM_PROFILE`, names the thread, makes its owners' table and opens and closes
  one empty zone, "Thread prepared", made with Loum's other locations; `MoveToCurrentThread` calls it beside
  `Wakes.Prepare`. Through the existing calls, no ABI change: Tracy starts at loum_native's first profile call, with no
  viewer needed, so the empty zone makes the thread's state as a tick's first zone would; once Tracy has stopped (the
  process ending) neither makes any. The test passes in the Profile build, as CI runs it, with no viewer connected.
- **An allocation test reads its first count after a blocking collection** (decided 2026-11-25, decision 485; #202,
  #200, #196). .NET's background GC, at the end of its mark phase, empties every thread's allocation context without
  taking its unused part off the thread's allocated bytes (`repair_allocation_contexts(FALSE)` through
  `void_allocation`, where a blocking GC's `fix_allocation_context` credits it), so a thread that took a context during
  the concurrent mark and allocates nothing can read up to about 8 KB more (#202's 7,856 B, likely #200's 7,240 B; .NET
  10 and 11 alike; a runtime report drafted on #202). A blocking `GC.Collect()` right before a test's first reading
  credits every context and leaves the measured thread none for a background GC to empty: `Allocated.By` and `ByStep`
  collect after their warm-up, and a test that reads `GC.GetAllocatedBytesForCurrentThread()` itself does the same;
  decision 49's zero stays strict. Set aside: concurrent GC turned off in the test projects, which would test under a GC
  the game doesn't ship with.
  Built in #202, #200 and #196: `Allocated.By` and `ByStep` run a blocking `GC.Collect()` and wait for finalizers after
  their warm-up, as well as before it (an undisposed world's finalizer freeing through Flecs). `WakesTests` collects
  after `Wakes.Prepare`; the drawn motion's frames (#200), the worker pool's counted allocation, two steps of a sim and
  a checksum's bytes collect before their first reading. A test whose first reading itself makes the thread's storage
  for the workers' count (#235) has nothing to collect before. #200 was the same miscount, not a warm-up: alone, with
  its 10 frames of warm-up, the test measures every kind of segment at 0 B (20 fresh runs, tiering on and off). #196 was
  BenchmarkDotNet counting the whole process over ops of about 100 ms: outside it, the sim's thread allocates 0 B a
  tick, and a test holds it (`A_tick_searching_300_long_routes_on_the_sims_thread_allocates_nothing`: no path worker,
  300 asks a tick on the routes benchmark's 512 by 512 map, about 1 s). Shown by a throwaway program: a background GC
  begun during the guard's warm-up, the warm-up taking a fresh context, then 300 runs allocating nothing: 8,176 B
  counted with the old order, 4 of 4, 0 with `Allocated.By`, 4 of 4.
- **A `--map` run's terrains come from the file's costs** (decided 2026-11-25, decision 487; #135). A dev-only `run
  --map <file>` (and Godot's `-- --map <file>`) plays a map read from a file in the Mosaic library's test format (its
  `tests/maps/SOURCE.md`, what `mosaic-maps` writes) instead of the seed's generator, so the lab's maps can be measured
  in the game (#135, m5e). The file holds costs, not terrains: each distinct set of costs in it (one per kind of
  movement) becomes a terrain for that run, the data terrain's key where one has exactly those costs, else a made-up key
  (`cost_3`) no command can name; both searches and the walk's pace use the file's costs, and Godot draws a data key as
  today and a made-up one as its fallback tile. Set aside: snapping each cost to the nearest data terrain, which changes
  the lab's maps and defeats the comparison; a lab copy of the data, as `points` makes, or the lab's terrains in Messy's
  own data, a design choice not made for a benchmark (the data takes up to 256 terrains, a cost 1 to 255 each).
  Built in m5e (#135, part A): `MosaicMapFile.Read` (`Loum/Core`) reads the format as the library's `tests/map_file.cpp`
  does, every bound the file alone sets checked as it's read and the first that fails refused as a `MapFileException`
  with its line, and each part's line kept (`MosaicMapText.Lines`) for what a game refuses later; `MessyMapFile`
  (`Messy/Game`) makes the map, its terrains `MessyTerrains.OfCosts`'s, each set of costs in the order the tiles first
  show it, a data terrain's key the first in the data's order with exactly those costs. `run --map <file>`, dev builds
  only, says `Map read from <file>: 64 by 64 tiles, terrains grass, dirt, rock; 233 map object(s); read-only` and walks
  on it; a file it refuses is said `<file>: refused at line 12: ...`. A map `mosaic-maps` writes, read back and written
  again, is the same file but for its title. Godot's `-- --map <file>`, dev builds only, reads it through
  `MessyGame.New(data, seed, search, map, factions)`, before the sim is made; a file refused stops the game saying its
  line (`The sim couldn't start: ... line 1: ...`), as any failed start does; checked headless on the lab's s512_dense.
- **A `--map` run's movements and bodies are the data's** (decided 2026-11-25, decision 488; #135). The file's movement
  m is the data's kind of movement at place m; a file with fewer movements than the data is refused at its `movements`
  line. The file's `bodies` and tables hash are read and not used: the data's units keep their own bodies, so the route
  kinds are the game's, and JPSW runs on `points`' copy as today. Set aside: route kinds from the file's bodies matched
  to units by radius, which walks units at a radius not theirs.
  Built in m5e (#135, part A): the map's kinds of movement and route kinds are the data's own table's, so a unit's
  route kind, baked from the data, means the same on it; a data kind of movement the file crosses nowhere leaves its
  units no tile to start on, said as for any map too small for the start. `MosaicMapFile.Write` writes a movement for
  each set of costs among the route kinds, which are the data's kinds of movement in their order while each is some
  unit's and no two cost the same on the map: so with today's `walk` alone; data with a kind of movement no unit uses,
  or two costing alike, would need the writer to write one per kind of movement for its files to read back.
- **A `--map` run's objects take the file's shapes, and its masks must be Messy's** (decided 2026-11-25, decision 489;
  #135). File object kind k is the data's map object at place k (`mosaic-maps`' order); the run uses the file's shapes
  for them, Messy builds the masks from those shapes by its own rule (`Footprints.Of`) and refuses the file at the first
  `masks` line that differs, so the masks, the line test and the turn wraps come from one rule (decision 461's promise).
  The lab's converter ports `Footprints.Of` (the library's `tests/grounds.cpp` `mask` is a C++ port to follow). Set
  aside: the file's masks taken as given with a warning, which lets masks and line test disagree.
  Built in m5e (#135, part A): a file's vertices, in half milli-tiles, must be even, a game's shapes being whole
  milli-tiles, and within a footprint's reach and span (decision 446), refused at their kind's line otherwise; a file with
  more object kinds than the data has map objects is refused at its `object_kinds` line; the masks are compared tile by
  tile, row by row, a tile the file lists none for refused at its `masks` line.
- **A `--map` run is read-only** (decided 2026-11-25, decision 490; #135). `--map` refuses `--edit`, `--save-at`,
  `--load` and `--watch`, each with its reason; every `SetTerrain` is rejected in play; a map not square or past
  `MaxDataSize` (2048) is refused; `--checksums` stays. A save would name terrains and shapes a load can't find, and an
  edit would have no fresh-build reference (decision 430). Edits on the lab's maps are timed by the library's `edits`
  bench instead. Set aside: edits allowed with saves refused.
  Built in m5e (#135, part A): `MessyMap.ReadOnly`, and `TerrainRefusal.ReadOnlyMap` (3), the reason a `SetTerrain` on
  such a map is rejected; `MessySystems.Add(sim, data, search, map)` adds the walk on it with no save table of the map
  (decision 449's), the data's turn cuts its own.
- **Many orders in one run: `--orders`** (decided 2026-11-25, decision 491; #135). A dev-only `run --orders <count>`: a
  stream from the run's seed draws every pair up front, goals on unmasked tiles every kind crosses and the unit reaches,
  at least 16 tiles away (the bench's rule); the start's mobile units take them in turn, each its next on arrival, so
  both searches get the same pairs. A line an order (unit, from, goal, ticks, effort walked, `Map.Route`'s whole cost,
  whether the box answered); `--orders-out <csv>` the same for the optimum tool; a pair JPSW refuses is reported and
  left out of the comparison. Set aside: a `Loum.Benchmarks` report over `Map`, which leaves out the path workers, the
  tick and the walk's fitting.
  Built in m5e (#135, part A), `Messy/Cli/Orders.cs`, a watcher. "The unit reaches" is said without a search, so the
  pairs hang on no search: a goal's tile is in the same four-connected stretch of tiles every kind of movement crosses
  whole and no footprint masks as the order's start, at least 16 tiles away either way, drawn by a SplitMix64 stream of
  the seed, each order's start the goal of its unit's order before; a unit whose stretch has no goal far enough takes no
  more. An order rejected, or a walk that lets its goal go, ends its unit's orders, so every pair walked is the one
  drawn under either search, and a run on `points`' copy draws the same 300 pairs under both (s512_dense: 300 of 300).
  "Effort walked" is the walk's line effort (`Walking.Straight`) between the unit's points tick by tick, through each
  point of last tick's walk it passed (its waypoint, then its cut's or wrap's points), halved to the search's units once
  summed; a stretch the line test refuses is left out and the effort marked `~`, and where a new answer is taken and its
  first points passed within one tick the stretch goes straight past them, the effort a little short unmarked. `Map.Route`'s cost and the box (`Map.Box`, now on `Map`, null under JPSW) are asked as the order is sent, between
  two ticks. Once every order is done the run ends as if that tick were the last asked for; `--orders` refuses `--move`,
  `--watch` and `--edit`, which would change the pairs' map, and a unit off the map takes none.
- **The grid's optimum comes from the library** (decided 2026-11-25, decision 492; #135). A route's cost is compared
  with the cheapest over the same leaves by a tool in the Mosaic library (a mosaic issue: `mosaic_bench cheapest <map>
  <pairs>`, its tests' Dijkstra over leaves with the kernel's one pricing rule), fed by `--orders-out`; it arrives by a
  tag and a new pin, and part A's optimum column waits for it. Set aside: a C# Dijkstra over leaves (a second copy of
  the pricing, which can drift) and JPSW as the optimum (exact only without masks).
- **Headless Tracy capture through the Tracy tool** (decided 2026-11-25, decision 493; #135).
  `Loum/Tools/Tracy/Tracy.cs` gains `--capture`: it builds Tracy's own `capture` and `csvexport` from the pinned
  submodule as it builds the viewer, and records a run to a file without the viewer, then exports its zones to CSV; on
  Linux and Windows. Set aside: building them by hand for one run.
  Built in m5e (#135, part A): `dotnet run --file Loum/Tools/Tracy/Tracy.cs -- --capture artifacts/tracy/run.tracy`
  builds both into `artifacts/tracy/capture/` and `csvexport/` (configured again when their options change, as the
  viewer is; no GUI library), waits on 127.0.0.1 for a Profile run, records it until it ends, and writes each zone's
  count, total, mean, least and most, by name and source line, to `run.csv`. Checked on Linux: a `run --map --orders`
  of the lab's s512_dense, Messy's zones (`Tick`, `Walking`, the systems) and the library's (`mosaic::Routes::way_on`,
  `mosaic::Search::portals`, `box`, `leg`, the build's `Hierarchy::*`) in one file. Windows: built with the viewer's
  Windows flags but its GUI libraries', not yet run there. `--port 8197` listens on a port of its own, the run given
  `TRACY_PORT=8197`: a capture on Tracy's 8086 recorded a Profile test run of the machine's CI runner instead of the
  run asked for, with nothing to tell it but its zones.
- **A turn cut is "no dearer" per cut, not per walk** (decided 2026-11-26, decision 494; #176's Q1, amends decisions 468
  and 469). A cut is priced against the sharp turn of the answer it was cut from, and at its last point the walker asks
  afresh and pulls again, a pull that can take another turn than the sharp walk would: so a walk with cuts can arrive
  later than without, while no single cut costs more. Measured on #135's `--orders` (cuts on against `turn_cut: 0`, the
  same pairs, under the Mosaic): on Messy's seeds 1 to 6, 8 to 13 of 60 walks arrive later, the cuts winning slightly
  overall; on the lab's six maps, 7 to 33 % later, about even overall; never later by more than 3.3 % of a walk.
  Accepted, and said so where the cuts are documented. Set aside: after a cut, the old answer's next turn kept as the
  waypoint (a cut never later, but asking afresh from the cut's end is where part of its gain comes from); a cut priced
  against the sharp walk's next two turns (a second pull a cut).
- **Each order row carries its body: `movement,radius`** (decided 2026-11-26, decision 495; #135, mosaic#10; amends
  decision 491). `--orders-out` gains two columns, the order's kind of movement by its place in the data and the radius
  in mt the run's unit walked with, so the library's `mosaic_bench cheapest` (decision 492) builds one set of tables per
  (movement, radius) the rows name, reads its columns by the header's names and ignores the map file's own bodies, as
  `--map` does (decision 488). The tool prints `order,kind,movement,radius,from_x,from_y,goal_x,goal_y,cheapest`, a row
  each, `cheapest` 0 where no route leads there (as `Routes::route` gives in one leaf), for every row, an order never
  sent priced from its drawn start; the leaves' Dijkstra moves from the library's tests into a helper the tests and the
  bench share. Part A's CSVs are written again with the new columns. Set aside: the row's `kind` read as the file's
  body (right on `mosaic-maps`' seeds, but a converted lab map's one point body would price a Messy/Data unit as a point
  without a word), a `--bodies` flag for the tool (to keep in step with the data by hand), and a `--map-out` of the map
  each run played (more work, a copy of each map). Built in #135's `orders-body`: the header is
  `order,unit,kind,movement,radius,from_x,...`; `movement` is the route kind's place in `MessyTerrains.Moves` (the data's
  kinds of movement in order, as `--map` reads a file's), `radius` its unit's in mt, 0 for a point; a test reads a run's
  rows back and checks both against the data.
- **A building's footprint is drawn like a map object's** (decided 2026-12-07, decision 496; #274, the Building
  placement milestone). A building's footprint is the collision shapes of its scene, a `FootprintNode` root as a map
  object's (decisions 437 and 443), written into the generated data by Write footprints and the on-save write, and
  masked by `Footprints.Of` at the data's sub-tiles. `check` refuses a `constructible` building with none. Set aside: a
  size in tiles written in the data (a second way to block a tile, the art and the block drifting apart), and both, a
  size to place and shapes to block (two shapes to keep in step). Amended by decision 500: a building's footprint is a
  grid of tiles in its data.
- **Buildable terrain, and where a building may be placed** (decided 2026-12-07, decision 497; #275). A terrain says
  `buildable: true` (grass and dirt; water and rock not). A building stands at a tile's centre, so its footprint masks
  what its baked rows say wherever it's placed (decision 444). A placement is refused `OffMap` when its footprint isn't
  whole on the map, `NotBuildable` when a tile it masks isn't buildable, and `Blocked` when a sub-tile it masks is
  already blocked, by a map object or another building. Units standing there are moved off as for a `SetTerrain`
  (decision 442), never a refusal. Set aside for now: a per-building list of terrains (`constructible: { on: [...] }`,
  to come when a building needs other ground, a dock on water), and buildable derived from `walk`'s costs (a road is
  walked on and not built on).
- **A building site blocks movement from its placement** (decided 2026-12-07, decision 498; #276). Its footprint is
  edited into the map's routes the tick `PlaceBuilding` runs (`loum_mosaic_edit` with the new object, decision 432),
  walkers rerouted or stopped as for a `SetTerrain`; builders work from a tile next to it, as a blocking map object is
  harvested from a neighbouring tile. Set aside: blocking once built (routes closing at a tick nobody chose, builders
  inside moved out) and blocking from its first progress (a plan state not needed yet).
- **A building's resources are taken from camp storage when building starts** (decided 2026-12-07, decision 499;
  #277). `constructible.requires.resources` are taken from camp storage before the site's first progress, as a
  `producer` takes its own, with no carrying; the site waits, placed, until there's enough, and they're refunded if it's
  cancelled after they were taken. The Building placement milestone builds without costs, `requires.resources` read
  but not paid; paying them is a step of the resources milestone. Set aside: paid on placement (refused without the
  stock), delivered by carriers (logistics, a design choice of its own) and paid as it's built.
- **A building's footprint is a grid of tiles in its data** (decided 2026-12-07, decision 500; #283, amends decision
  496 for buildings, map objects keeping their shapes). Starting #278 showed shapes and their sub-tile rows unreadable
  for a designer, and buildings snap to a tile (decision 497). A building's entry has a `footprint:` field beside its
  `look`, not inside `constructible` (a building has it built or not): rows of whole tiles, `#` the building, `.` no
  part of it (not blocked, not checked for `buildable` or overlap, free for a unit or a map object). Its origin is the
  centre tile, the tile it's placed on, snapped to the map's grid; for an even size, column `(width − 1) / 2` and row
  `(height − 1) / 2` rounded down, rows read from the lowest y as the generated rows are. `check` refuses rows of
  unequal length, another character, a grid with no `#`, one past `Footprints.MaxSpan`, and a `constructible` building
  with none. The sim closes each `#` tile whole, the same `Footprint` the map already takes, so the Mosaic's edit and
  the save are unchanged. Godot draws the grid over the building's art in the editor, from the data; buildings have no
  colliders and no Write footprints. `#` rather than the generated rows' `x`, since the two grids differ (tiles here,
  sub-tiles there) and only this one is typed. Set aside: shapes for buildings (decision 496 as first answered:
  unreadable, Godot for every change), and shapes with a generated tile grid (readable, but not writable). Amended by
  decision 503: the grid is a trait of its own, not a field of the entry.
- **A building's footprint is a trait of its own** (decided 2026-12-07, decision 503; amends decision 500, answered
  in #278). A building is defined by its traits, as every entity is: its footprint is
  `traits: { footprint: { tiles: [ "##", "#." ] } }`, a `[TraitData("footprint")]` on buildings holding decision 500's
  grid (`TileGrid` in Loum.Values), not a field of the entry beside its `look`.
  - **What the trait gives**: it merges down the `is` chain and through `include:`, a section's `traits:` block can
    give every building one, and its `Bake` is where the sim takes it, as a unit's body comes with `mobile`.
  - **Built or not**: a building placed already built, by the level or the map's generator, holds it without
    `constructible`. `check` refuses a `constructible` building that holds no `footprint`.
  - **The grid** is decision 500's: `#` covered, `.` free, its origin the centre tile, at most `TileGrid.MaxSide`
    (14) tiles a side, under `Footprints.MaxSpan`.
  - **The word**: `footprint` is the trait's key. The `footprints:` section, map objects' generated shapes, is
    another word.
  - **Set aside**:
    - the entry field decision 500 chose: a word of an entity outside its traits, with no merge, no include and no
      `Bake`;
    - the grid inside `constructible`: a building placed already built would cover no tile.
- **The look resources: a `Resource` class per section and a `.tres` per entry, written by a command, given by a
  service** (decided 2026-12-07, decision 504; #295, found starting #279). Decisions 97 and 107 promised the kit's
  side of the looks; it's built now, so a building's prefab comes from its look and units, map objects and terrains
  follow on the same resources.
  - **One writer, the game's program**: `Messy/Cli looks <data folder>` (Loum's, as `FootprintCommand`). For each
    section with a `look_schema` it writes:
    - a `[GlobalClass]` `<Section>Look : Resource` (`.g.cs`), a typed property per slot (`text` a `string`, `color`
      a `Color`, `number` a `float`, `texture` a `Texture2D`, `animation` a `SpriteFrames`, `sound` the audio key,
      `prefab` a `PackedScene`), and a subclass for an entry's own additions;
    - a `.tres` per entry, under `Messy/Presenter/Looks/<section>/<id>.tres`: a value written in the data set and
      marked as the data's (decision 100), an asset slot the data leaves out kept as the artist set it in the
      inspector across rewrites, an entry gone from the data its `.tres` removed;
    - the `MessyLooks` service.
  - **The word `prefab`**: Loum's look type `scene` is renamed `prefab`, the user's word: a `.tscn` instanced in the
    world, never one of the game's scenes (`ISceneService`, decision 480). It isn't the sim's prefab of a template (a
    Flecs prefab), which looks never name.
  - **Running it**: **Project > Tools > Loum > Write looks**, the Loum dock and a headless `EditorTools.tscn --
    looks`, as Write sounds and Write footprints run theirs; the editor reruns it after a bake when the looks
    changed. Its files are committed and never edited by hand but for the artist's slots.
  - **At run time, a service** (decision 477): nodes take the kit's `ILooks` by `[Inject]`, bound in
    `Composition.cs`; `looks.Of(Buildings.Warehouse)` gives a `BuildingLook`. It loads an entry's `.tres` on first
    use and keeps it, preloads a set for a loading screen (decision 480), and is the one place a mod's looks built in
    memory (decision 107) or a test's change.
  - **The artist's to-do**: an asset slot set neither in the data nor in the `.tres` is said by the tool and by
    `check`, blue (decision 101).
  - **Buildings first**: `buildings:`' `look_schema` gains `prefab: prefab`, and #279 takes a building's prefab from
    its look, not from a table. Units, map objects (`ObjectScenes.cs`) and terrains (`TerrainTiles`) follow, each
    its own step.
  - **The data's values, read-only in the inspector** (decision 100): the kit's inspector plugin shows each slot the
    data owns read-only, its source under it ("set in buildings.yaml:24"), and an Edit in YAML button opening that
    file at that line; a slot the data leaves out stays the artist's.
  - **Set aside**:
    - the looks built in memory only: an artist could set nothing in Godot, against decision 100;
    - the classes from a source generator: Godot registers a `[GlobalClass]` resource from its script file;
    - a static `Looks.Of(...)` table: every node bound to the files, no place for a mod's looks or a test's;
    - resources written by hand and checked: two sources kept in step by hand;
    - one `.tres` per section: one file for every artist, an untyped dictionary;
    - every asset in the YAML: against decisions 100 and 107;
    - the prefab alone as the asset, found by its name: an icon or a name loads a whole prefab.
  Built in #296. Loum's `LookCommand` (`Loum/Presentation/Looks/`) reads the looks through the loader, the data
  refused whole when it has an error, from what `Looks` now keeps apart (a section's schema, an entry's additions, the
  values with their places), and writes through `GodotLookFiles`, Godot's side as text, so a Unity writer would sit
  beside it; the game's program gives it a `LookTarget` (Messy's in `Messy/Cli/LooksTarget.cs`). What the decision
  left open, as built:
  - **A class's file is `<Class>.cs`, not `.g.cs`**: Godot's generators give a script path only to a class whose file
    has its name, so a `.g.cs` class would be no script and register no `[GlobalClass]`. The files carry
    `// <auto-generated/>`, sit in `Generated/` and are left alone by CSharpier; the service, no script, is
    `MessyLooks.g.cs`. A class is named from the section's singular (`BuildingLook`) and an entry's from its key
    (`GoblinShamanLook`), or with its section's name when another class has it (`GoblinUnitLook`), said, as Write
    sounds settles a name.
  - **The typed `Of`s are extension methods on the kit's `ILooks`** (`MessyLooksExtensions`), so a node injecting
    `ILooks` writes `looks.Of(Buildings.Warehouse)`; `ILooks.Of<T>(LookId)` is untyped below them. `MessyLooks`
    derives the kit's `LookService` (loading through `ResourceLoader`, the scripts warmed up before a preload, #240),
    whose logic is Loum's `LookStore`, engine-agnostic and tested with a fake loader; it lists each section's looks
    (`MessyLooks.Buildings`) for a preload, by id, so no handle of the data is named in generated code and a removed
    entry never stops the presenter's build. A look missing or of another class is said once and given empty.
  - **A `.tres` is Godot 4.7's own text** (no `load_steps`, ids `<n>_<name>` naturally ordered, a value equal to its
    class's default left out, a float as its shortest text), checked against Godot's save: an artist's save and a
    rewrite give the same bytes. The data's slots and sources are the metadata `_loum_data` (an underscore: hidden from
    Godot's inspector). An asset slot the data leaves out keeps the file's value, with the external and sub-resources
    it names and their ids and uids; one the data takes over is the data's; one the data stops writing goes, the
    artist's to set again. A property no slot has any more is dropped, said; the resource's own (`resource_name`)
    and other metadata are kept. Two slots naming one file share its external resource, as Godot has it. Only a
    `.tres` holding the data's sources is the tool's to remove: an artist's own resource beside the looks is kept.
  - **A `sound` slot** is an exported key's name (`CryKey`) and, beside it, the typed key the game's sounds give
    (`LookTarget.Sounds`, Messy's `Sounds.All`). A sound written in the data is refused for now: it's a file under the
    assets root (decision 100) and no key of FMOD's stands for one; no section has a sound slot yet.
  - **Refused, nothing written**: a slot not snake_case (the loader lets a look field's name be any key, the dump's
    quoting tested so), named as a member every Godot resource has (`free`, `script`), as its class, or as a sound's
    key's name; a data asset of another kind than its slot (a prefab is a `.tscn` or `.scn`); a `.tres` it can't read.
  - **Write looks** holds the bake's lock while it runs, the menu's run too (Write footprints' doesn't), and runs the
    program through the kit's `ToolProgram`, Write footprints' runner made shared. Its rerun "after a bake" is at the
    editor's start and each assembly reload (a build) and in Play's `_Build`, after the C# build: when the stamp of the
    data's YAML and the program (`LookCommand.Stamp`) isn't the one its last run that wrote recorded in the project's
    editor metadata. A class written or removed is said to need a build.
  - **Edit in YAML** opens Godot's external editor (Text Editor > External) at the line, its arguments made as Godot
    makes them for a script. Godot 4.7 gives a plugin no way to open a text file in its own editor (no `TextFile`
    class, no `open_file` bound), so without one the file is selected in the FileSystem dock and its line said. Godot's
    inspector asks its plugins again to make a property's editor (`InstantiatePropertyEditor`), so the plugin leaves
    that ask to Godot (it recursed until the editor crashed, found in the editor), and sets each editor's read-only
    state after its plugins, so the plugin sets its own deferred; `-- --inspect-looks` checks both in the real editor.
  - **Messy's buildings** leave their prefab to the artist: each look holds a placeholder,
    `Messy/Presenter/Art/Buildings/Placeholder.tscn`, set as the artist sets one, for #279 to replace.
  - **Not built**: `check` saying the artist's to-do, which needs Loum to read the engine's `.tres` (decision 97 set
    the loader reading an engine's format aside): a question for its own decision. The tool lists it meanwhile.
  - Tested: `LookCommandTests` (snapshots of the generated files), `GodotLookFilesTests`, `LookStoreTests`,
    `LooksTests`; `LookWriteTests` checks Messy's committed looks are what its data writes; the smoke run loads every
    building's look and its prefab, checks the inspector's sources and the external editor's arguments, and runs the
    published program as the tool does on a copy of the looks; the editor headless, `./godot --headless -e --path .
    -- --inspect-looks`, checks the inspector shows a look's slots as the data owns them.
- **Blocks nested in a trait's data, merged field by field: `[BlockData]`** (decided 2026-12-07, decision 501; #284,
  found starting #278). The data generator took no struct of the game's own as a field (LOUM1206), so
  `constructible: { requires: { families, resources } }` couldn't be declared, nor `producer`'s `output` or `aura`.
  `[BlockData]` goes on a public partial struct at a namespace's top (decision 114), usable as a field type, nullable
  when optional, in a trait, an effect, a section's entry or another block, at any depth; its fields take the types a
  trait's do, with their own limit of 64 (decision 292's mask), and one block may serve several traits (`Requires` in
  `constructible` and in `producer`'s `output`). Decision 292's merge holds at every depth: a section's block writing
  `requires.resources` and an entry writing `requires.families` give both; a field holding a map (`NameMap`, `IdMap`)
  is one field, replaced whole by a level writing it, as before. `check`, completion and hover work inside a block as
  for a trait's fields: an undeclared key is listed as not implemented by its path (`constructible.requires.familes`)
  with its "did you mean", a bad id is an error at its line, and a required field of an optional block is required
  only when the block is written. The sim reads it as a plain struct field in the trait's `Bake`. Set aside: a block
  replaced whole by a level writing it (a designer tuning one field losing the others silently, against decision 292),
  and the block's fields flattened onto the trait (the `requires` shape `conventions.yaml` and `producer` share broken,
  every entry moving back once blocks exist).
  Built in #285. Two points of the answer were misread from the code, and are as the code already had them: a map
  inside a block merges key by key as everywhere else (decision 293), never replaced whole, since a block's merge calls
  each of its fields' own; and a key in an id map naming no entry is a warning, the key left out (decision 281), not an
  error. The generator writes, in each block's partial struct, `internal ulong __LoumWritten` (the fields a value writes,
  a bit each) and the shape's accessors of it, compiled in the block's own assembly where that field is visible, with
  `[StructLayout(LayoutKind.Auto)]` on that half: C# orders the fields of a partial struct only when laid out in
  sequence (CS0282). A block holding itself is C#'s own error (CS0523), so the generator adds none. Read: the reader's
  loop again on the block's fields, its required ones checked as read where the struct holding it has its own so (an
  entry, a line, an effect), in a trait once merged (`CheckWhole` recursing). A block whose keys all have no code yet
  writes nothing (decision 306); a required block is always set, so one writing no field takes them all from further
  up. Bake: `BlockShape.With(new T { ... }, mask)`, so the builder merges as the load does; a value the builder is
  given whole (`Trait(value)`, `Effect`, `Entry`) or as lines (`Lines`) has every field set inside a block given with
  no bits written, one built by hand (the bake's come with theirs, kept), and a line's block is checked whole;
  `Trait(value, written)` and `Keyed` take a block's bits as the bake gives them. A stat naming none inside a block
  leaves that field unset and unwritten, its chain's value applying; an optional block that leaves writing nothing is
  unset (its generated setter takes a null), a required one stays written and empty; in a line or an effect, a
  required field left unset inside any block leaves it out whole, as the warning says. Two
  includes collide on a field inside a block, never on the block (decision 298): a trait's writes name each field
  inside a block by its path (`works.needs.tier.level`), numbered after the trait's own fields. A line or an effect
  holding a block reads `requires: { families: { mage: 2 } }` (decision 325). LOUM1201, 1206 and 1232 name
  `[BlockData]` beside the other marks. Messy's first block waits for `constructible`, which #278 adds.
- **A building site needs a crew to start and never caps its builders: `IdQuota<T>`** (decided 2026-12-07, decision
  502; #287, found declaring `constructible` in #278). A site takes any number of builders, before it starts and after.
  `constructible.builders`, the cap `conventions.yaml` gave, is dropped, and `kitchen`'s `builders: 1` with it. Only
  `requires.families` remains: the builders construction can't start without, going on if they leave once it has
  started. It's an `IdQuota<FamilyEntry>`, a field type of Loum's: a count per entry of one section, plus `any`, a
  count of builders of any family on top of them. `{ mage: 2, any: 3 }` is five builders, two of them mages.
  - **Opt-in**: a plain `IdMap` never takes `any`, which would mean something else in most of them (a unit at random
    in `recruits`) or nothing (`requires.resources`).
  - **`any` is reserved**: `check` refuses an entry keyed `any` in a section an `IdQuota` names, as decision 205
    refuses `self`, `type` and `camp` as a scope's word.
  - **The short form**: a bare number is `{ any: n }`, so `workplace: { workers: 2 }` reads as one when `workplace`
    takes it.
  - **Read and merged as a map**: key by key down a chain (decision 293), `any` one more key. Its bounds are its
    counts', `any`'s included (`[Count(Min = 1)]`). A key naming no entry is a warning, left out (decision 281).
    Completion and hover offer `any`, and the bake writes its count.
  - **Matched by Loum, once**: given the units, each may fill any one key its `is` chain reaches in `T`: its own entry,
    or one it inherits from within `T`. A `veteran` that `is: grunt` fills a `grunt` place as well as a `veteran` one
    (answered on PR #289, 2026-12-07). The quota is filled when the units can be shared out, each counted once, so
    that every key has its count and `any` has as many units again beyond those counts. Its keys come from one
    section, whose entries each have one `is`, so the keys a unit reaches are nested and filling the most specific
    keys first is exact. Set aside: each unit counting toward its nearest key alone, under which two veterans and a
    grunt wouldn't fill `{ grunt: 2, veteran: 1 }`.
  - **Set aside**:
    - a count of any family as a field of `requires` beside `families` (`any: 3`): a one-off `workplace` would need
      again;
    - a total crew the named families count in (`builders: 5`): two fields that can contradict each other;
    - named families only: "3 of anyone" can't be written;
    - `any` on every id map;
    - keys from several sections (`{ mage: 1, goblin: 1 }`): a goblin mage would match two keys, an assignment
      problem, left out until a field needs it.
  - **Built in #288.** `IdQuota<T>` in `DataValues.cs`, its `Field.IdQuota` and the generator's case beside
    `IdMap`'s, LOUM1206 and LOUM1208 naming it. Two points are as an `IdMap` already had them, not as the plan wrote
    them: its entries are kept in the order of their ids, not the data's, so its order never hangs on how a level
    writes it; and two includes writing it collide on the field whatever keys each writes, as two writing an id map
    do, not key by key. The match is `FilledBy(ReadOnlySpan<Ref<T>> units)`: each unit's first entry of `T` as a
    component holds it (decision 394), `default` for a unit whose chain reaches none, which counts toward `any` alone.
    The quota walks each unit on up `T`'s own links, as amended: every section table keeps `Parents`, each entry's
    parent within its section, the first entry of the section up its chain (through another section's entries should
    a chain leave and come back), -1 for none, set from the links when the `GameData` is made, loaded or built by the
    bake alike; each quota holds its section's table from where it's made (the reader, a merge, the builder), and one
    asked before its data is whole, a builder's before `Build`, throws rather than answer without the links. For each
    named entry, the units reaching it must number the counts of the named entries reaching it, its own included; then
    `n` less every count must number `Any`. That's exact by Hall's theorem: one `is` each puts the named entries a unit
    reaches on one line, so the units each can take are nested or apart, and a set of entries can take what its
    topmost entries' units are. It walks no `GameData` and allocates nothing (an allocation guard's test, on a chain),
    `K` named entries costing `K` times `K` plus the units, each walk up the section and ending on a chain that loops
    (the builder takes one); in a section whose entries have no `is` of their own section (families), a unit reaches
    its own entry alone, as before. A count below 0, which a field with no unit attribute could hold, asks for none.
    `Any` is 0 when no level writes it; the value keeps whether one did, so a level writing only its entries takes
    `any` from further up, and the dump and the bake write it only where written (`builder.IdQuota<T>([...], 3L)`,
    `null` for none). A list, or a word that isn't a number (`families: mage`, one
    mage meant), is refused with the quota's own message, which names both forms; a number is the short form, read as
    any number is. `check` finds the sections a quota names through every section's, trait's and effect's fields, a
    block's at any depth, and refuses an entry keyed `any` there at its key; the bake's builder doesn't, since what it's
    given passed `check`. Completion offers the section's ids, then `any`, inside a quota, and no id for its value
    alone (`families: |`), a number; hovering `any` says what it counts, with its bounds. Messy's
    `constructible.requires.families` stays an `IdMap` until #282 swaps it.
- **A template's state in play lives on a companion entity** (decided 2026-11-04, decision 228;
  built in c1d). Each template (a faction, a family, a unit type) gets a plain entity, the live
  faction, holding what play changes about it: traits gained (a decree, a market's grant), the
  zones of its averages (decision 197), its `while`s holding, later its treasury or stance. Its
  prefab stays the bake's static content and gives the units below it a shared link to the
  companion, so a chunk finds its template's live bits once, as decision 224 reads the template's
  bits once a chunk. Template passes are ordinary queries over a few dozen entities; a save keeps
  companions like units, the prefabs rebuilt from the data. "Prefab = data, entity = play", the
  line the bake and the save already rely on, and a template something the game acts on like a
  unit. Set aside: the state on the prefab itself (static content and live state mixed, prefabs
  skipped by default by queries, a component added in play copied into later spawns, a save
  having to tell the two apart) and a table on the C# side (against decision 72: all sim state in
  Flecs, saved alike, reachable by the C++ kernels).
- **The language server speaks LSP through a small layer of our own** (decided 2026-11-04,
  decision 229; builds decision 81). JSON-RPC framing and the few messages it uses (open,
  change, close, completion, hover, diagnostics) are about 100 lines on `System.Text.Json`
  (`LspConnection`), tested, so Loum takes no new package and the engine assembly stays free of
  dependencies Godot builds and modders would carry. If the server later needs many LSP features,
  it moves to its own project (`Loum.LanguageServer`) with a library, without touching the engine.
  Set aside: OmniSharp's LSP library (typed requests, but its own dependency injection and reactive
  stacks pulled into Loum) and `StreamJsonRpc` with our own LSP types (a dependency for the part
  that was already the smallest).
- **The language server reloads the whole data folder, debounced** (decided 2026-11-04, decision
  230). On an edit it waits 150 ms without a new message, then loads the whole folder with each
  open buffer in place of its file on disk (unsaved buffers under the folder included), off the
  thread reading the editor's messages, and publishes every file's diagnostics: exactly `check`'s
  result, cross-file ids and checks included, as decision 81 asks. If the data grows enough for a
  reload to show, an incremental load can come behind the same command, a test checking it
  against a full one. Set aside: reloading only the edited file (cross-file checks stale until
  their file is edited, a second loading path `check` doesn't share) and reloading on every
  keystroke (loads piling up, diagnostics lagging behind the text).
- **Completion takes the data's names from each file's last successful parse** (decided
  2026-11-04, decision 231). The server keeps an index of the names each file declared when it
  last parsed (`DataIndex`); a file broken mid-edit keeps offering its names from before the break,
  so completion works while the data has errors, when it's most used. The words, fields and keys
  come from the declarations' shapes, as decision 81 says. A suggestion the loader would refuse
  (a duplicate id) is flagged by the same diagnostics as everything else. Set aside: the last fully
  loaded data only (any error anywhere freezing completion on stale names or none) and both,
  merged (two sources, and suggestions switching while typing).
- **Editors start the language server as a published executable** (decided 2026-11-04, decision
  232). A build target publishes the game's program, `Messy/Cli`, as a self-contained executable
  in `artifacts/server/<platform>/` (`Messy.Cli`, its name kept: renaming the assembly for the
  publish would touch what references it), and the editors point to it: the VS Code extension (`Loum/Tools/Editors/vscode`) and Rider's
  LSP4IJ run it with `serve Messy/Data`. It starts at once and needs no .NET SDK, so designers
  outside the dev team and modders later run it as they are, and a build's output never reaches
  the protocol's stdout. The risk is a stale executable showing old rules: how it's kept in step
  with the code is decided with it (decision 233). Set aside: building and then `dotnet run
  --no-build` from the repo (always today's code, but a wait for a build on every start and the
  SDK needed by everyone) and a .NET global tool (packaging and versioning a tool for a team on
  one repo).
- **Every build publishes the language server, and a stale one says so** (decided 2026-11-04,
  decision 233). After each build of `Messy/Cli`, the program just built hashes the server's
  sources (`stamp`: Loum less its tests, tools and native code, but the generators and the native
  headers; the game's projects; the build's own files; `*.cs`, project, build and header files,
  by path), writing the hash only when it changed, so a file deleted or renamed counts as an edit
  does. A hash newer than the published stamp publishes the server, self-contained, in a process of
  its own, to `artifacts/server/<platform>/`, and the stamp is that hash, copied once the publish
  succeeded: taken before the publish, a file saved during it shows as stale, the safe side. A
  publish that fails (a running server locked on Windows) is a warning, the stamp left old: the
  server says it's stale until a build succeeds. The server finds the repository from its own
  folder, three up; among sources that hash otherwise it still runs and shows one diagnostic at the
  top of each data file (this server is from an older build: run `dotnet build`, then restart it);
  outside any repository (an executable CI attached to a commit) it can't tell and says nothing.
  Set aside: publishing on demand (stale silently unless someone remembers) and the extension
  republishing itself (logic in each editor's glue, none possible in Rider's, and the SDK needed
  again).
- **The language server's small choices, as built** (decided 2026-11-04, decision 234). Four
  choices, kept as the server was written:
  - It reads the cursor's place (`YamlCursor`) from the text as it is: by indentation for block
    maps and lists, then a scan of the cursor's line for flow maps (`{ has: fur`). A file
    mid-edit is often unparseable, so a YAML parse would give no place right when completion is
    wanted. A flow map spanning lines isn't followed, since the data writes them on one line.
  - Severities map one to one: an error is LSP's Error, a warning is Warning, and what has no
    code yet is Information (decision 81's blue; Rider shows it as a weak warning).
  - Hover shows the declarations' doc comments, read from the XML file the build writes beside
    each assembly (decision 133); the publish keeps them. Without the file, a hover shows only the
    kind of value. The doc comments stay the one place a word is described.
  - The server reads the editor's messages on a thread of its own, which only waits on the input,
    so the loop can tell a pause from a burst of keystrokes (decision 230's debounce). It is the
    second exception to rule D4: a tool beside the sim, never inside it.

  Set aside: a YAML parse for the cursor (nothing to complete in a broken file), a fixed
  description table for hover (a second text to keep in step with the code) and an asynchronous
  reader (`async` through the whole server for one blocking read).
- **States become gauges, split into zones, keyed by their stat's path** (decided 2026-11-02,
  decision 174). "State" and "level" read as a unit's whole condition and a rank; what s1 built
  is a stat's gauge with its marked zones, which `GD.yaml`'s needs already are. `gauges: { needs:
  { hunger: { margin: 2, zones: { starving: 0, hungry: 20, fed: 50 }, while: [...] } } }`: the
  gauge `needs.hunger` is its stat, so no `stat:` (writing one is an error), and exactly one gauge
  per stat; a second view of one stat, if a design ever wants one, can come as a named sub-gauge.
  Zone names stay unique across gauges, so `enter_starving` and a condition's `zone: starving`
  name one zone alone. A gauge on a word with no code yet is new (decision 169). Loum reads the
  section's two levels itself, as it reads `traits:` flat (decision 167): each gauge an entry
  keyed `needs.hunger`, its `Stat` filled from that path, and its handle nested,
  `Gauges.Needs.Hunger`, each part checked as a handle's name is (decision 131); its prefab is
  named `gauges::needs::hunger`, one flat name (decision 44). The dump shows the filled `stat`,
  so the bake's comparison of loaded and baked data covers it; a key refused as not snake_case is
  read as its fix (`moods.Calm` as `moods.calm`), so its stat isn't a second error. In code `StateEntry` becomes
  `GaugeEntry`, `(StateLevel, hunger_level)` becomes `(GaugeZone, gauge)`, `LevelChanged` becomes
  `ZoneChanged` and the levels pass the zones pass; conditions write `zone:` for `level:`; `run`
  heads each gauge's column with its path. The Legacy checker reads the new form (decision 98):
  its document shows `gauges:` as the `states:` it knows and its conditions take `zone`, so it
  checks everything it checked before. Set aside: keeping `states:` with `stat:` (the names
  misleading, and a stat's gauge written apart from it), a `[Section]` option for two-level
  sections in the generator (a generator change, a rule and snapshots for one section, kept for
  a second user), rewriting the data into the old shape before reading it (messages and the dump
  showing what no designer wrote), and for Legacy skipping the new keys (events and conditions
  naming zones then checked by neither checker) or a frozen copy (against decision 98).
- **Promotion rules.** A word starts in `Messy.Game` and moves to `Loum.Core` only once a
  second game (the RTS) needs it; `storage`, `carrier`, harvesting, construction and `producer`
  are the likely candidates. A loop or algorithm that turns out hot moves into a C++ kernel, and
  a stable engine service can move to C++ the same way (see "Moving parts to native").
- One repo for now (see "Repo layout"). When the RTS starts, Loum moves to its own repo.
- **All C# targets `net11`** (decided 2026-10-26 for `net10`; `net11` since decision 472): modern C# everywhere. Unity compatibility is
  deferred until Unity runs modern .NET; a port would then mostly be retargeting, since the
  architecture already keeps Godot and Unity out of the sim and callbacks out of the binding.

## Data: `GD.yaml` loaded by `Loum.Authoring`

- `Loum.Authoring` stays the loader: it parses, checks with line numbers, converts design units
  (`Duration` → ticks, `Percent` → basis points, `Tiles` → milli-tiles) and resolves ids, `is`
  chains and request templates. `check` prints every error and warning with its line,
  then the planned words.
- **One declaration per word** (decided 2026-10-27, on `needs`): a data struct says what the
  word may contain in `GD.yaml`, and a `Bake` function turns it into components. The generator
  writes the reader (allowed and required fields, unit conversion, errors with their line), the
  `Vocabulary` entry and the registration:
  ```csharp
  [Word("needs", KeyedBy = "need")]         // needs: { <need>: {...} }: one entry per key
  public partial struct NeedData
  {
      [Percent] public long Start;
      [Rate(UnitKind.Percent)] public Rate? Decay;   // optional: nullable (decision 90)

      static void Bake(PrefabBuilder prefab, Entity need, in NeedData d)   // now (in NeedData, WordBake): decision 104
      {
          prefab.Set(need, new NeedValue { Value = d.Start });   // copied to each unit at spawn
          prefab.Set(need, new NeedLimits { Min = 0, Max = 10_000, Decay = d.Decay ?? Rate.Never });
      }
  }

  [State]  public struct NeedValue  { public long Value; }
  [SharedFixed] public struct NeedLimits { public long Min, Max; public Rate Decay; }
  ```
  A word without `Bake` is read and checked, and reported as new (decision 108). Words with an unusual structure (effects,
  conditions, `while`, requests) keep a parse function. A key under a keyed word (`hunger`)
  becomes an entity the first time it appears.
- **Sections are declared the same way** (decided 2026-10-28): the game declares its sections as
  attributed structs, and the generator writes their readers. The engine only knows that a
  section has entries, that entries chain by `is` and that each one becomes a prefab:
  ```csharp
  [Section("units", Spawns = true)]                    // its prefabs are spawned into instances
  public partial struct UnitEntry
  {
      public Id<FactionEntry> Is;                        // the chain: required, to factions
      public Traits Traits;                              // the words: required, `{}` when empty
      public Condition? UnlockWhen;                      // optional (decision 90)
  }

  [Section("factions")]                                // a prefab in the chain, never spawned
  [Section("requests", Entity = false)]                // data only, no prefab
  ```
  `is` and `traits` are ordinary fields (decision 96). `Spawns` replaces the old `HostLevel`: on
  Flecs a `[State]` component on a prefab is copied into each instance, so the old reason to
  forbid stateful words on factions (one shared container) is gone. Whether a stateful word may
  still sit on a faction (copied to all its units) is each word's own choice, through the sections it names (decision 95).
- **Stats from data are pairs** (since decision 150, a stat's pairs are Loum's columns behind one
  `Bounded` term; what follows is the first version): each need is `(NeedValue, hunger)` on a unit and
  `(NeedLimits, hunger)` on its prefab, so the list of needs is `GD.yaml`'s and a unit without a
  need simply lacks the pair. A start value set on the prefab is copied by Flecs at spawn, so
  spawning needs no code. Other stats (`destructible.health`, `builder.rate`) follow the same
  pattern.
- **Rates are continuous:** a `Rate { amount, every }` is spread evenly, one integer step per
  tick at the finest grain: the decrement at tick `t` is
  `⌊amount·(t + phase)/every⌋ − ⌊amount·(t + phase − 1)/every⌋`, with `phase = SimId % every`.
  Exact over any `every` ticks, no state, and units spawned together don't cross a threshold on
  the same tick. An `add` in between only changes the value; the next tick's decrement is the
  same. Values clamp to their limits each tick.
- The loaded data becomes Flecs prefabs (`family_*`, `faction_*`, `unit_*`... with their `IsA`
  chain). Spawning a unit is `world.Entity().IsA(prefab)`: it gets its own copy of per-unit state
  and shares everything else.
- **The readers read Loum's own nodes** (decided 2026-10-31, decision 85). `Loum.Authoring`
  parses with YamlDotNet and turns the result into its own small node type (a map, a list or a
  value, each with its file and exact range); the generated readers use only those, so no
  YamlDotNet type reaches game code (as RandN behind `SimRandom`, decision 63), the ranges are
  what the language server marks, and mods, `check`, the bake and the server read the same
  nodes. Swapping the parser touches one file. Anchors (`&`), aliases (`*`, `<<:`) and explicit
  tags (`!!str`) are refused with an error pointing to `is:` (decision 87): `is` is the one way
  to share data, and a shared block would hide where a value comes from, from the designer and
  the language server. Supporting them (a second way to share, errors reported at every use)
  and allowing plain aliases without merges were set aside. Nesting is limited to 64 levels, so
  a malformed or hostile file (a mod) is an error, never a stack overflow. YamlDotNet's node types in generated code (the
  parser in every game's surface) and its object deserializer (none of our errors, one error
  at a time) were set aside.
- **The generator writes a description of the fields; one reader in Loum reads them**
  (decided 2026-10-31, decision 88). For each `[Word]` or `[Section]` struct the generator
  writes its shape: the key, how it's keyed, and per field its name, unit kind, whether it's
  required, and a static setter:
  ```csharp
  // NeedData.g.cs, generated
  partial struct NeedData : IWordData<NeedData>
  {
      static WordShape<NeedData> IWordData<NeedData>.Shape { get; } = new("needs", keyedBy: "need",
      [
          Field.Percent<NeedData>("start", required: true, static (ref NeedData d, long v) => d.Start = v),
          Field.Rate<NeedData>("decay", UnitKind.Percent, static (ref NeedData d, Rate v) => d.Decay = v),
      ]);
  }
  ```
  One reader in `Loum.Authoring` walks the nodes with it: required fields, unit conversion,
  unknown fields reported as new with their hint, errors with exact ranges, written and tested
  once for every word of every game. The nodes stay internal to Loum, and the same shape feeds
  the language server (completion, hover), the bake (which field each literal fills) and
  `check`. It runs at load time only, so the setter delegates cost no tick anything. Words
  with an unusual structure keep a hand-written parse function. A full reader generated per
  struct (the checks copied into every file, the nodes public, a field list still needed for
  the server and the bake) and reading the structs by reflection at run time (declaration
  errors found late, broken by trimming) were set aside.
- **The loader gets the game's declarations from a generated list** (decided 2026-10-31,
  decision 89). As with `LoumComponents.Register`, each assembly referencing the generator gets
  `<AssemblyName>.LoumData.Shapes`, every `[Section]` and `[Word]` it declares, in order of full
  name, and the caller passes it: `GameData.LoadFolder("Messy/Data", Messy.Game.LoumData.Shapes,
  diagnostics)`, the same for the game, `check`, the language server and the bake. Loum adds its
  own `sim:` itself. Several assemblies' lists combine, and the same key declared twice is an
  error naming both types. Scanning loaded assemblies by reflection (the set depends on what
  happens to be loaded, broken by trimming, the server and the game could disagree) and a list
  written by hand (a word left out reads as new while its code exists) were set aside.
- **A field is optional when its type is nullable** (decided 2026-11-01, decision 90). `long
  Start` is required (missing: an error naming the field); `Rate? Decay` is optional (missing:
  null). What absence means is written in `Bake`, in plain C# (`d.Decay ?? Rate.Never`). The data
  structs stay structs (each entry its own copy, never null as a whole, as components are), and
  so are `Text`, `AssetRef` and `Rate`, so an optional field is always a real `Nullable<T>`:
  inline, no allocation, and, warnings being errors, every unchecked read (`d.Decay.Value`, a
  cast) is refused at compile time (CS8629), as Rust refuses an unchecked `Option`. The one way
  through is `!`, C#'s `unwrap()`; rule X2 asks a comment beside it, and a `Loum.Analyzers` rule
  enforcing that comment is planned. An `[Optional]` attribute beside the `?` (the same thing
  said twice, able to disagree), `[Optional(Default = ...)]` (attribute arguments are constants,
  so defaults would sit in two places) and a strict `Option<T>` of our own (no stronger check,
  `??` and `is { }` lost, a type to learn) were set aside. A field written with nothing
  (`decay:`, `decay: ~`) is a field not written, for every kind: an optional one is absent, a
  required one an error, so `recruits: ~` never passes as an empty map.
- **A key is written once, on its own declaration, and the type is named after it** (decided
  2026-11-01, decision 91). `[Section("units")]` and `[Word("needs")]` hold the designer's word,
  the only string; everything that points at another declaration uses its type:
  `Id<FactionEntry> Is` (decision 96), `[Keys(typeof(NeedData))]` (decision 78's example updated), so a
  typo doesn't compile and Rider renames and finds the links. The generator checks that the type
  is named after its key, the key in PascalCase and singular plus `Entry` for a section, `Data`
  for a word and `Settings` for a one-block section (`families` → `FamilyEntry`, `map_objects` →
  `MapObjectEntry`, `needs` → `NeedData`, `sim` → `SimSettings`; a last word ending in `ss`,
  `us` or `is` is already singular, `status` → `StatusEntry`); a type renamed by itself is a
  build error giving the expected name, and changing the designer's word is changing the string
  and the type together. So code and data share one vocabulary, and the data (which mods use)
  never moves because a type was renamed. `KeyedBy = "need"` stays a label (what the designer
  and the language server see), not a reference. Strings for references too (checked only by
  the generator, invisible to rename and Find Usages), the key derived from the type name (a
  rename turns the data's word, ours and the mods', into something new, and the game runs
  empty) and that derivation locked by a file of shipped keys (the string moved to a second file
  to keep in step) were set aside.
- **A field naming another entry holds a typed id** (decided 2026-11-01, decision 92).
  `recruits: { goblin: 5 }` is `IdMap<UnitEntry, long> Recruits`; a single one is
  `Id<UnitEntry>` (a class, one per entry: decision 103). The reader checks each id against its section across all files, at load
  ("`gobln` isn't in `units`: did you mean `goblin`?"), and the field's type tells the language
  server which ids to offer. An `Id<UnitEntry>` holds the entry's index (ids are sorted,
  decision 70), can't be mixed up with another section's, becomes its prefab's `Entity` through
  `data.Prefab(id)` once the prefabs exist, and is a literal in the bake. Checks particular to a
  game (each recruited unit's `is` chain reaching its faction) are written by hand on top of
  it. Plain strings looked up in `Bake` (a typo found only when that code runs, no hint, no
  completion) and the prefab `Entity` in the struct (the structs are read before any prefab
  exists, and an `Entity` can't be a literal) were set aside.
- **Loum's commands are a library; each game's program passes its declarations** (decided
  2026-11-01, decision 93). `check`, `bake` and later the language server live in
  `Loum.Authoring` (`DataCommands.Run(args, shapes)`), tested there with test declarations, and
  each game has a program of one line, `Messy/Cli`:
  `return Loum.Authoring.DataCommands.Run(args, Messy.Game.LoumData.Shapes);`, run as
  `dotnet run --project Messy/Cli -- check Messy/Data`. The compiler checks the link to the
  game's declarations; the bake's MSBuild step and CI run the same program, and the RTS gets its
  own line. `Loum/Tools/Loum.Cli` (an empty stub) is removed. A generic `loum` loading the game's
  assembly by path (reflection, dependencies loaded by hand, a stale DLL checked silently) and
  `Loum.Cli` referencing `Messy.Game` (`Loum.*` never references `Messy.*`) were set aside.
- **A game's own checks are a static `Check` on the declaration** (decided 2026-11-01, decision
  94), beside `Bake`: `static void Check(in FactionEntry faction, Id<FactionEntry> self,
  DataCheck check)`, wired by the generator, run for each entry once every file is read and
  every id resolved, by `check`, the language server and the bake alike. The reader keeps where
  each field and key was read, so `check.Error(nameof(Recruits), unit, ...)` lands on that id
  (`goblin`), not on the entry; `check.Data` sees everything loaded, so a rule spanning sections
  fits there too. The checks run only once the data has no other error: on data with errors a
  required field may be missing, and a check would add noise or fail; so a designer sees a check's
  errors once the rest is fixed. The first one: each unit in a faction's `recruits` has an `is`
  chain reaching that faction (decision 74). Check classes listed beside the shapes (the rule away from its
  field, a list to forget) and checking in `MessyStart.Of` only (unseen by `check` and the
  language server, found when a game starts) were set aside.
  Built in #156: a one-block section checks itself too, `static void Check(in MapSettings block, DataCheck check)`,
  with no id (nothing points at one), wired as `blockCheck` and run once, when a file writes it and the data has no
  other error. Its fields' places aren't kept, so `check.Error` lands on the section's key, `map:`, whatever field
  it names. LOUM1211 still refuses any other signature, an entry's on a one-block section and a block's on a section
  of entries among them, and a `Check` on a trait (none is run yet).
- **A word names the sections it may appear in** (decided 2026-11-01, decision 95):
  `[Word("needs", KeyedBy = "need", On = [typeof(UnitEntry)])]`. Anywhere else it's reported as
  new, as an unknown word is (decisions 76 and 79): "`needs` on `factions` isn't implemented yet
  (it's on `units`)", and the sim ignores it; the language server offers it only where it's
  allowed. Putting a word on another section is a deliberate change that also decides what it
  means there (for `needs` on a faction: a unit's own need replacing the faction's, nearly free
  on Flecs since each need is its own pair, and how a unit drops an inherited one). Every word
  allowed in every section, inherited down the `is` chain (a meaning nobody designed, given
  silently), and an error outside the named sections (the designer can't ask without breaking
  `check`) were set aside.
- **`is` and `traits` are ordinary fields** (decided 2026-11-01, decision 96), so decision 90
  says whether each is required: `Id<FactionEntry> Is` on units (required, and the type says
  what it chains to), `Id<TemplateEntry>? Is` on request templates (optional), `Traits Traits`
  where words go (`traits: {}` when empty, as the header asks), `Traits? Traits` on categories
  and resources, as the old checker has it. The generator takes a field named `Is` of type
  `Id<T>` as the chain and a `Traits` field as the place for words, and refuses either shape
  under another name. This replaces the 2026-10-28 entry's "implied by the attribute" and its
  `Is = typeof(...)`. Keeping them implied with `IsOptional` and `TraitsOptional` flags (a second
  way to say optional) and implied and always optional (a unit with no faction, the header's
  "always written" dropped) were set aside.
- **The designer declares what each section shows** (decided 2026-11-01, decision 97; its
  keys and who sets a value amended by decision 100, written here as amended). Each section
  holds a schema under the reserved key `look_schema` (never an id), and each entry its values
  under `look`, checked against it:
  ```yaml
  units:
    look_schema:                  # the fields every unit shows, and their types
      name: text                  # text, color, number: set in the data
      description: text
      icon: texture               # texture, animation, sound, scene: in the data or in the engine
      body: animation
    goblin:
      look: { name: Goblin, description: "", icon: unit/goblin.png }   # body: the artist's
      is: goblin
    goblin_shaman:
      look_schema: { aura: animation, title: text }   # this entry only, added to the section's
      look: { name: Goblin shaman, description: "", title: Elder of the swamp }
      is: goblin
  ```
  An entry's `look_schema` adds fields, never changes one (`icon: sound` against the section's
  `texture` is an error naming both places, as mods only add, decision 83). No presentation
  field is declared in C#: the sim's structs hold only what the sim uses (`UnitEntry` is `Is`,
  `Traits`, `UnlockWhen`), so the sim can't read a name, with no analyzer to write. The values
  are checked against the merged schema and kept in the presentation table, out of the world
  (decision 72). Loum knows only that a section may have a `look_schema` and the agnostic
  types; each engine kit maps them (`texture` is a `Texture2D` in Godot, a `Sprite` in Unity),
  generates a typed class per section (`UnitLook : Resource`, and `GoblinShamanLook : UnitLook`
  for an entry's additions) and one asset per entry named by its id (`units/goblin.tres`) with
  exactly the slots asked for, and reports unset slots as the artist's to-do (blue), as unknown
  words are the developer's. Presenters use the generated class, so a renamed field stops the
  code that reads it from compiling. Sharing art between entries is a new word when asked for
  (`look_as: goblin`). d2 takes the YAML side (the schemas, their merge, the values, the
  presentation table); the generated classes and assets, the Godot dock and the manifest of set
  slots come with the presentation work. Presentation fields declared in each C# struct and
  fenced off from sim code by an analyzer, a separate Loum `Look` struct, a `looks:` section the
  entries point to (Loum knowing a concept of look), assets only as paths in the YAML (every
  visual detail through YAML and a developer), the look authored in Godot resources read back
  by the loader (Loum reading an engine's format), and the schema in a block apart from its
  section (away from the entries it describes) were set aside.
- **A value written in the data owns its slot** (decided 2026-11-01, decision 100). One key per
  concept: `look_schema` is the schema (a section's, extended per entry), `look` an entry's
  values; in a `look_schema` a value is always a type, in a `look` always a value. `text`,
  `color` and `number` are always set in the data. An asset field written in an entry's `look`
  (`icon: unit/goblin.png`) belongs to the data for that entry: locked in the engine's asset,
  shown there with its source ("set in units.yaml:12", an Edit in YAML button); one not written
  is the artist's to set in the engine. So every value has exactly one source, a modder gives a
  unit its art in YAML without a `.pck` (for plain files: `texture` a `.png`, `sound` an `.ogg`;
  an `animation` or a `scene` path still names an engine file, there being no agnostic format),
  and a designer prototypes with placeholder art. A path is checked as a file under the assets
  root and completed by the language server. Writing makes it read-only: no `readonly` or
  `set_in` word in the schema. An error for any asset value in the data (tedious for modders,
  a `.pck` for every icon), a starting value copied into the asset (two sources, the YAML one
  silently dead once the artist assigns), reporting it as new (a to-do nobody can do), and
  values and additions under one `look` key told apart by `{ type: ... }` (one word for two
  concepts) were set aside.
- **Every look field is required, for now** (decided 2026-11-01, decision 101). A `text`,
  `color` or `number` field missing from an entry's `look` is an error (`description: ""` is
  written, so set); an asset field set neither in the data nor in the engine stays the artist's
  to-do (blue) until set. A field allowed to stay unset is added when a design needs one; `sound?`
  after the type, as in C# (decision 90), is the likely form. A `?` now and a map with
  `optional: true` (the extra word decision 100 turned down) were set aside for now.
- **An asset path is relative to its content's own root** (decided 2026-11-01, decision 102).
  Ours is given by Messy's program beside its declarations
  (`DataCommands.Run(args, Messy.Game.LoumData.Shapes, assets: "Messy/Art")`, decision 93); a
  mod's is its own folder. An unprefixed path means the writer's root, so moving an entry between
  files changes nothing (decision 70) and a mod stays self-contained; `messy:unit/goblin.png`
  names our art from a mod, reused without being changed (decision 83), as `loc:` already marks a
  localization key; another mod's art under its id comes when mods can depend on each other.
  `..` and absolute paths are refused. Loum only checks that the file exists; each engine kit
  maps a root to its own place (`res://Messy/Art/`). Paths relative to the YAML file (moving an
  entry breaks them), Godot paths in the data (an engine's format, our layout known by mods) and
  a mod's folder looked up first with ours as fallback (a mod shadowing our files, silently)
  were set aside.
- **`Id` and `IdMap` are classes, one id object per entry** (decided 2026-11-01, decision 103).
  The runtime can't lay out two structs that point at each other through a generic struct
  (`UnitEntry.Is: Id<FactionEntry>` and `FactionEntry.Recruits: IdMap<UnitEntry, long>` throw a
  `TypeLoadException` at start-up; explicit layout doesn't help; a reference type anywhere in the
  cycle does). So `Id<T>` and `IdMap<TKey, TValue>` are sealed classes, and the entries stay
  structs, written as before. The loaded data makes one `Id` per entry, once, and every field
  naming that entry holds that same object: no allocation per use, `==` and dictionary keys work,
  and decision 92's typing is unchanged. An optional id (`Id<T>? Parent`) is a nullable reference
  rather than a `Nullable<T>`, as strictly checked (CS8602 is an error here), so decision 90 holds
  for every field. An `Id` never goes in a component (components are plain data): in the sim a
  unit reaches its prefab through `IsA`, and ids serve loading, checks and the start. The cost is
  one small object per entry at load, nothing per tick. Entries as classes (value semantics lost
  for the whole entry), ids typed through a wrapper or a marker class (`Id<Ref<FactionEntry>>`, a
  second name per section, a crash for whoever forgets it), untyped ids (decision 92 given up),
  and a struct `Id` with a class `IdMap`, a generator error guarding any future cycle of single
  ids (a trap whose fix is this decision anyway) were set aside.
- **A word bakes itself through a `WordBake`** (decided 2026-11-01, decision 104). A word's data
  reaches the world through a static `Bake` on its own struct, beside its fields and its `Check`,
  wired by the generator, which checks its signature:
  ```csharp
  private static void Bake(in NeedData need, WordBake bake)
  {
      bake.Set(new NeedValue { Value = need.Start });                                       // [State]: each unit its own copy
      bake.Set(new NeedLimits { Min = 0, Max = 10_000, Decay = need.Decay ?? Rate.Never });  // [SharedFixed]: on the prefab
  }
  ```
  (Since decision 150, a need is a stat: `bake.SetStat(need.Start, new Limits(0, 10_000, need.Decay
  ?? Rate.Never))`, and `NeedValue` and `NeedLimits` are gone; `Set` stays for other components.)
  `WordBake` is a small Loum type that writes only to the prefab being baked, so `Messy.Game`
  never holds the world (whose methods stay internal). For a keyed word, `Set` writes the pair
  with the key's entity (`(NeedValue, hunger)`) by itself; the component's mark decides whether
  each unit gets its own copy (`[State]`) or shares the prefab's (`[SharedFixed]`), so one `Set`
  covers both. This replaces the `Bake(PrefabBuilder prefab, Entity need, in NeedData d)` shape
  sketched above. Attributes mapping fields to components (`[BakeTo(typeof(NeedValue), ...)]`:
  no defaults like `Decay ?? Rate.Never`, no value made of two fields, member names in strings)
  and a baker class per word listed in the game's setup (the rule away from its fields, a list to
  forget, as set aside for checks in decision 94) were set aside.
- **The start names what it spawns by typed ids** (decided 2026-11-01, decision 105). Decision
  77's strings give way to the ids of decisions 92 and 103:
  ```csharp
  public SimStart Spawn<T>(Id<T> entry, long count) where T : struct, ISectionData<T>;   // Loum: any entry is a prefab
  public static SimStart Of(GameData data, IReadOnlySet<Id<FactionEntry>> picks);   // Messy.Game (decision 120)

  var goblin = data.Find<FactionEntry>("goblin");   // a key only where a person typed it (a test, a benchmark)
  var sim = new Sim(seed, data, MessyStart.Of(data, picks));   // decisions 111 and 120: picks, a set of faction ids
  ```
  The player's picks come from `data.Ids<FactionEntry>()`; `MessyStart.Of` checks the count of
  decision 120 and adds each faction's `recruits`. `new Sim` refuses an id from another load
  (as `GameData.Own` does). A save writes each spawn as text (`units.goblin × 5`) and reads it
  back through the data: the text lives in the file, never in code, and its form is settled
  with save and load. After the bake, the generated handles (`Factions.Goblin`) replace
  even a test's `Find` (as typed keys: decision 117). Decision 77's strings (a typo found only at start, strings in code) and
  a second public type for the save's text form now (`SimStartRecord`, before save and load
  exist) were set aside.
- **`WordKey` is a class too, one per key per load** (decided 2026-11-01, decision 106). A keyed
  word's key (`hunger` under `needs`) was a struct holding only its index, so a key from another
  load was caught only when its index fell out of range, and a load with other needs could hand
  `hunger`'s index to `thirst`. `WordKey<T>` becomes a sealed class, as `Id` did (decision 103):
  the loaded data makes one per key, every place naming that key holds the same object, and
  whatever takes a key (`GameData`, the `Sim` mapping keys to their entities) refuses one that
  isn't its own load's, by reference. One small object per key at load, nothing per tick. A load
  number beside the index (a second safety scheme beside `Id`'s) and leaving it as is (a wrong
  need, silently) were set aside.
- **The looks stay internal until the engine kit reads them** (decided 2026-11-01, decision
  107). Game code never reads the looks: the game developer works with the engine's resources
  (Godot) or ScriptableObjects (Unity). Their only outside reader is the engine kit
  (`loum_godot`): its generator writes a resource type per `look_schema` and a `.tres` per entry,
  and at run time it builds a mod's resources in memory from the same values. The bake, `check`
  and the language server are Loum's own and read them inside. So d3 ships no presentation
  table: the public shape is set with the kit, from its real needs; tests reach the internals as
  the loader's tests do. A typed public table now (`data.Look(id)`, `data.LookSchema<T>()`: the
  kit's needs guessed before it exists) and properties generated from the data (`look.Name`: a
  rebuild after every data edit, as set aside in decision 78) were set aside.
- **A declared word without `Bake` is reported as new** (decided 2026-11-01, decision 108). Its
  data is read and checked (fields, bounds, "did you mean"), and `check` lists it with the
  developer's to-do, with every place it's used: "`glows` (no Bake: read and checked, not in the
  sim)". So a declaration lands before its behaviour, and declaring a word is never mistaken for
  running it: the same signal as an unknown word (decision 76). A generator error demanding a
  `Bake` (no declaration before the behaviour, an empty `Bake` to silence it passing as done) and
  the struct itself copied as the component (data structs hold `Id`s and `Rate?`, not plain
  components; whether a word runs left implicit) were set aside.
- **A section says it spawns, and the compiler enforces it** (decided 2026-11-01, decision 109).
  Every entry is a prefab and `is` chains are `IsA`, so a word on a family or a faction reaches
  every unit below it; but only some sections are things in the world:
  ```csharp
  [Section("units", Spawns = true)] public partial struct UnitEntry { … }   // gets ISpawnData<UnitEntry>
  public SimStart Spawn<T>(Id<T> entry, long count) where T : struct, ISpawnData<T>;
  start.Spawn(goblinFaction, 5);   // CS0315: FactionEntry isn't spawnable
  ```
  The generator adds the interface, refuses `Spawns` on a one-block section (LOUM1214) and
  `ISpawnData` written by hand (LOUM1216): whether a section spawns is said in one place. Families and
  factions are templates; units are things. Anything spawning, kept to units by convention (a
  faction instance possible, silently), and a run-time check that the prefab has no children (a
  property of the data, not a rule: a unit another unit `is:` stops spawning, found at start)
  were set aside.
- **One `Sim` constructor; tests load a tiny data set** (decided 2026-11-01, decision 110).
  `new Sim(seed, registerComponents, data, start)` (now `new Sim(seed, data, start)`: decision
  111) is the only way to make a `Sim`: the
  data-less `Sim(seed, register)` goes. Loum's tests make theirs through one helper on the real
  path, with the smallest data (`sim: { ticks_per_second: 20 }`) and `SimStart.Empty` (no
  spawns); the sim's benchmarks will spawn their units through a start, as the game does (the
  binding's benchmarks keep measuring a bare `World`, which is what they measure). So every test
  covers the construction the game uses, and `ticks_per_second` always comes from the data.
  Keeping `Sim(seed, register)` internal for Loum's tests (two paths, the game's untested by the
  engine's tests) and keeping both public (a `Sim` whose data can be missing, against decision
  69) were set aside.
- **One generated `LoumGame` per game assembly, carried by its data** (decided 2026-11-01,
  decision 111). A game's data shapes (decision 89) and its components (decision 42) come from
  the same assembly but were handed over apart, so Messy data with another game's components
  compiled, failing only when a `Bake` set an unregistered component. The generator now also
  writes `LoumGame.Definition` (a `GameDefinition`: the shapes and the components' registration)
  in each assembly; loading takes it and the loaded data keeps it:
  ```csharp
  var load = GameData.LoadFolder("Messy/Data", Messy.Game.LoumGame.Definition, assets: "Messy/Art");
  var sim  = new Sim(seed, data, start);   // the components come from data.Game
  ```
  So the constructor of decision 110 takes only inputs: `new Sim(seed, data, start)`. The baked
  path (`Messy.Content`, decision 82) builds its `GameData` with the same `Definition`; Loum's
  tests use their own; a game over several assemblies combines definitions as `DataShapes.Combine`
  does. `LoumData` and `LoumComponents` stay, as what a `Definition` is made of. Keeping both
  arguments with a check at construction (an error only at start, only for a `Bake` that ran)
  and leaving it as it was (the mismatch possible, an argument that isn't an input) were set
  aside.
  The constructor was weighed again (2026-11-01) against a staged builder
  (`Sim.Create(seed).WithData(data).Spawn(goblin, 5).Build()`, each stage its own type, so the
  order is still the compiler's) and a mutable sim (`new Sim(seed)`, then `RegisterComponents`,
  `Load` and `Spawn` calls, the order checked at run time and spawns outside a tick escaping
  saves), and kept: the start is one value that `MessyStart` already builds, and a builder would
  only spell it again.
- **Namespaces: the sim uses the data, both use the sim's values** (decided 2026-11-01, decision
  113). Decision 69 makes the `Sim` (`Loum.Core`) take `GameData` (`Loum.Authoring`), while the
  loader used `Loum.Core`'s `Rate`: the two used each other, against rule A1. The direction is now
  `Loum.Presentation` → `Loum.Core` → `Loum.Authoring` → `Loum.Values`, `Loum.Ecs`: the sim is
  built from the data, and the loader never sees the `Sim`. The value types both sides share,
  `Rate` first (durations and milli-tiles to come), live in `Loum.Values` (`Loum/Values/`), which
  uses nothing else of Loum, so a component like `NeedLimits` names a sim unit without the loader's
  namespace. `Messy.Game` uses `Loum.Core`, `Loum.Authoring` (its declarations, since d2),
  `Loum.Ecs` and `Loum.Values`. `Rate` moved into `Loum.Authoring` (the loader's namespace in every
  component) and `GameData` with the ids moved down into `Loum.Core` (the whole data model and the
  generated code's namespace moved) were set aside.
- **A bad start is an exception at the call that's wrong** (decided 2026-11-01, decision 112).
  With typed ids (decision 105) a start can't name what the data lacks; what's left comes from
  code (the menu, a test, a save read back), never from the YAML, which `check` covers:
  `MessyStart.Of(data, picks)` with too few or too many throws "Pick 2 factions (`start.factions`): 1 is
  picked." (decision 120: a set, so none twice); `Spawn(unit, 0)` throws "A start spawns 1 to 2147483647 of a `units` entry." (an id
  carries no key without its data); `new Sim` refuses a start from another load, before any world
  exists. A count the YAML writes stays within what `check` allows (`recruits` is
  `[Count(Min = 1, Max = int.MaxValue)]`), so no start the data makes can fail. Each says what to do, as the binding and `Sim.Add` do; the menu
  offers as many picks as `start.factions` says, so a player never meets the first. After tick 0,
  a unit appears only inside a tick, spawned by a system (a `Recruit` command, a granted
  request), queued during a loop and applied in order, so `SimId`s match everywhere: a save
  holds the units as state, and a replay (seed, data, start, commands) spawns them again. The
  spawn API for systems is settled with the first system that spawns (recruitment). A result
  the caller must read (`StartResult`: every caller remembering to check, its one real source,
  an older save, settled with save and load) and a diagnostic in the data's style (no file or
  line to point at) were set aside.
- **The Legacy checker skips what the new loader owns** (decided 2026-11-01, decision 98). d2
  edits `GD.yaml` (a `look_schema` in `families`, `factions` and `units`, `name`,
  `description`, `icon` and `color` moved under each entry's `look`, `recruits` on factions) while the Legacy checker still checks the file (decision 71).
  A few lines in `Legacy/Authoring` make it skip those keys, so both checkers stay green on the
  same file and the old one keeps covering what the new one doesn't reach yet. It skips keys,
  nothing more (merging files stays set aside). A frozen copy for the Legacy checker (edits to
  the real file unchecked meanwhile) and no data edits until it retires (`check` unable to show
  d2 on real data) were set aside.
- **A field's bounds sit on its attribute** (decided 2026-11-01, decision 99):
  `[Percent(Min = 0, Max = 100)] public long Start`, `[Rate(UnitKind.Percent, Min = 0,
  Exclusive = true)]`, `[Count(Min = 1)] public long TicksPerSecond`, in design units, as the
  designer reads them. They join the field list (decision 88): the reader checks them with the
  exact range ("`start` is 150: it's between 0 and 100"), the language server shows them on
  hover, the bake can trust them. A unit kind implies no bounds (`Percent` is "×100", and
  percent modifiers go below 0). A rule a single field can't say goes in `Check` (decision 94).
  Every bound in `Check` (the same lines in each word, in sim units, unseen by the server) and
  bounds implied by the kind (wrong for modifiers and counts) were set aside.
- **The first loading slice ends in a running sim** (decided 2026-10-31, decision 68): the
  `[Section]` and `[Word]` attributes and their generator, only as far as `families`,
  `factions` and `units` need; their `is` chains as prefabs, units spawned from them; one word,
  `needs`. Every other section and word is reported as planned, as `check` does. It ends with
  `GD.yaml`'s units spawned in a `Sim` with their needs, what the needs system runs on. Every
  section first (nothing runs until words come) and a hand-written loader for `units` and
  `needs` (written twice, against "one declaration per word") were set aside. It's built in
  three steps (decision 86), each committed after review and a green CI: d1, the loader's base
  (nodes, a folder of files, diagnostics with "new" and "did you mean"); d2, the `[Section]`
  and `[Word]` generator, `sim:`, and Messy's `families`, `factions`, `units` and `needs`, with
  `check` on the real data; d3, prefabs, need entities, `new Sim(seed, register, data, start)`,
  `MessyStart`, ending with `GD.yaml`'s units spawned (the looks' public shape moved to the
  Godot kit: decision 107).
- **Presentation fields stay out of the world** (decided 2026-10-31, decision 72). `name`,
  `description`, `icon` and `color` are the presenter's: the loader checks them (`name`
  required, `color` a `#RRGGBB`, the others strings) and the loaded data keeps them in a table
  per entry, for presenters and `Messy.Content`'s handles. `Text` and `AssetRef` start as
  checked strings; localizing and loading assets stay engine-side. Skipping them (less checked
  than the Legacy checker) and interning them into components (data no tick reads) were set
  aside. Which fields an entry shows, and who fills them, is now each section's `look_schema`
  (decisions 97 and 100): no presentation field is declared in C#.
- **The data is part of the sim's construction** (decided 2026-10-31, decision 69):
  `new Sim(seed, LoumComponents.Register, data)`, where `data` is the checked game data (all its
  files, see below). The constructor registers the components, builds the prefabs and the
  entities of keyed words (each need), then seals both, before any system is added: a system
  finds what it needs at setup (`setup.Data.Need("hunger")` or the like), and the definitions
  can't change during a run. Data with errors never makes a `Sim`: loading reports them first.
  A separate `sim.Load(data)` (an order checked at run time, a `Sim` without data) and a loader
  writing into the world from outside (the world's write access back in any holder's hands)
  were set aside.
- **The game data is several files, merged** (decided 2026-10-31, decision 70). `GD.yaml` will
  be split by gameplay aspect to be easier to read and share. The loader reads every `*.yaml`
  under `Messy/Data/`; any file may hold any sections, and a section may spread over several
  files (`units.yaml`, a food file with resources, buildings and requests). An id is unique
  within its section across all files and `is` works across files; the same id twice, or two
  `sim:` blocks, is an error naming both places; every diagnostic gives its file and line. Ids
  and order never depend on which file holds an entry, so moving an entry between files changes
  neither the game nor the saves. Mods add files the same way. The header of conventions moves
  to a file of its own. One file per section (an aspect spanning sections gets scattered) and
  a main file listing its includes (a list to keep in sync) were set aside. The loader reads a
  folder from the start, its tests using several files, but `GD.yaml` stays one file until the
  new loader covers what `Legacy/Runner check` checks (it reads one file); then that checker is
  retired and the file split (decision 71). Teaching the Legacy checker to merge files (work on
  code that goes away) and dropping its check early (most of the data unchecked) were set aside.
  Built in #148, after decision 290 retired the legacy checker: `GD.yaml` split by aspect into
  `conventions.yaml` (the header, comments alone), `game.yaml` (`sim`, `start`), `map.yaml`
  (`map`, `terrains`, `map_objects`), `traits.yaml` (the named traits), `units.yaml` (`families`,
  `factions`, `units`), `buildings.yaml`, `resources.yaml` (`categories`, `resources`) and
  `requests.yaml` (`director`, `templates`, `requests`), beside decision 441's
  `Generated/footprints.yaml`; each section moved whole, as written, so the data, the content hash
  and the checksums are unchanged, only the places that diagnostics and the baked handles' comments
  name. The loader needed nothing; a test that edits the data names the file it edits.
- **The start is part of the sim's construction too** (decided 2026-10-31, decision 73). In
  Messy the player picks two factions (as many as `start.factions` says: decision 120), and the sim starts with N units of each, N set by each
  faction in the data. The choice is a starting condition beside the seed and the data:
  `new Sim(seed, LoumComponents.Register, data, start)` (now `new Sim(seed, data, start)`:
  decision 111). The constructor builds the prefabs,
  then spawns what the start asks for, before any system is added; the same seed, data and
  start give the same game, and a save or replay records the start. A bad start never makes a
  `Sim`. Loum spawns what a start asks; "exactly two factions" (decision 120: as many as the data says) is Messy's rule, checked in
  `Messy.Game`. Tests and benchmarks start the same way. A start command at tick 0 (the start
  isn't mid-game intent, and commands come later) and spawning from outside after construction
  (decision 69) were set aside. Loum's start is plain data (decision 77), a list of "this many
  of that prefab" (`SimStart.Spawn(goblin, 5)`, typed ids: decision 105); `Messy.Game`'s
  `MessyStart.Of(data, picks)` checks the choice and turns each faction's `recruits`
  into it. A save records that list, so a replay holds even if the data's `recruits` change.
  Loum reading `recruits` itself (a Messy idea in the engine) and a hook expanding chosen
  faction ids (a callback, harder to save and test) were set aside.
- **A faction says what recruiting it brings** (decided 2026-10-31, decisions 74 and 75):
  `recruits: { goblin: 5 }` on the faction, an entry field like `name` and `is`, not a trait.
  The two starting factions are the first recruited, at tick 0; a faction recruited during play
  brings its `recruits` too. It names each unit, so a faction with several unit types lists them
  (`{ goblin: 4, goblin_shaman: 1 }`); each must exist with an `is` chain reaching the faction,
  each count a whole number of at least 1. The name matches the `recruited:` condition and
  "unlocking a faction recruits it". A bare count (`start_units: 5`, ambiguous with two unit
  types), a count on each unit (N spread over units), and the names `start` (it's every
  recruitment, not only the start), `band` and `arrives` were set aside.
- **A word without code is the developer's to-do** (decided 2026-10-31, decision 76). The data
  is how the designer tells the developer what to build: any key with no `[Word]` or
  `[Section]` declaration is reported as new (its own severity, shown in blue by the language
  server, decision 81), "`destructible` (units.yaml:12) isn't implemented yet",
  and `check` groups them by word with every place each is used. A key close to a declared word
  adds "did you mean `needs`?", so a typo shows without a list to maintain. The sim ignores what
  it can't run yet. The same rule holds at every level (decision 79): an unknown field inside an
  implemented word (`needs.hunger.decy`, a new `max`) is reported as new the same way, with its hint. Errors
  are only what the code can't work around: a missing required field, a wrong type, a value
  that doesn't convert. An error for unknown fields (the designer can't ask for one without
  breaking `check`) and ignoring them (a typo silently means "no decay") were set aside. A plain warning without the hint (a typo reads as a feature request) and a
  list of planned words in code (every new design word needing a code edit first) were set
  aside.
- **Code names a data key through a typed declaration** (decided 2026-10-31, decision 78). No
  system holds a string for a need. A system that works on every need goes over all the data
  declares; where the choice is the designer's (`restores: { needs: { hunger: 5 } }`) the
  loader resolves the YAML name to its entity. Code that is about one need declares it once:
  ```csharp
  [Keys(typeof(NeedData))]
  public sealed partial class Needs
  {
      public partial Entity Hunger { get; }   // the key is the name in snake_case: "hunger"
  }
  ```
  The generator fills it while the `Sim` is built, and the sim composition hands it to systems
  (`EatingSystem(SystemSetup setup, Needs needs)`, then `needs.Hunger`): compiler-checked,
  renamed with Rider, found with Find Usages. A declaration the data doesn't provide is an
  error that `check` reports, naming both sides ("`Needs.Hunger` (Needs.cs:5) expects
  `needs.hunger`, which no unit declares"), and a `Sim` is never built with it. The rule that
  makes every missing piece warn: **behaviour the designer expects is always a word in the
  data**, never left in a comment, so a request with no code is an unknown word (decision 76),
  however its code ends up written. Adding a need is then the designer's work alone unless it
  asks for new behaviour. `setup.Data.Key("needs", "hunger")` (strings in code, checked only at
  run time), constants generated from the data (a rebuild after every data edit, no hot
  reload) and never naming a need in code (a data field even when one need will ever use it)
  were set aside.
- **`sim:` is Loum's** (decided 2026-10-31, decision 80): Loum declares
  `[Section("sim", Single = true)] SimSettings { TicksPerSecond }` with the same attributes
  as a game's sections, reads it before anything else (every duration and rate converts
  through it), and checks it: once across all files, a whole number of at least 1, every
  duration a whole number of ticks. The clock and presenters read it from the loaded data. A
  constant in code (changing the rate means editing C#) and each game declaring it (the RTS
  again) were set aside.
- **Designers get a language server** (decided 2026-10-31, decision 81), after the first
  loading slice, for Rider (through the LSP4IJ plugin) and VS Code (a small extension). It runs
  the real loader as the designer types: what has no code yet shows in blue (an information
  diagnostic, the "new" of decisions 76 and 79), warnings in yellow, errors in red, the same
  messages as `check`. Completion comes from the `[Word]` and `[Section]` declarations (words,
  fields) and from the data (`is: gob` offers `goblin`; need names; units in `recruits`), and
  hovering a word shows its C# doc comment. So the loader reports exact ranges and gives "new"
  its own severity from the start. A JSON Schema (no blue, no ids from the data, a second set
  of checks) and a schema now plus a server later (two completions to keep in step) were set
  aside.
- **Our content ships baked into generated C#; mods are YAML** (decided 2026-10-31, decision
  82). Players make mods but don't edit our content. A build step before compilation (as
  decision 60, not a Roslyn generator: a generator runs in the compiler on `netstandard2.0`,
  so it couldn't run the `net11` loader, YamlDotNet or the game's own `Bake` functions) runs the
  real loader on our YAML and writes `.g.cs` files that fill the same data structs with
  literals and call the same `Bake` functions:
  ```csharp
  // Content.Units.g.cs, from units.yaml:23
  var goblin = data.Prefab("units", "goblin", @is: factionGoblin);
  NeedData.Bake(goblin, hunger, new NeedData { Start = 10_000, Decay = new Rate(50, 100) });
  ```
  So the only difference between the two paths is who fills the structs, and CI checks that
  building from the generated code and from the YAML gives identical prefabs and tables. The
  step needs `Messy.Game`'s declarations compiled, so the generated content goes into
  `Messy.Content`, built after it (its reference to `Messy.Game` turns around). In dev the game
  loads the YAML (hot reload); a release runs the generated code: no parsing at start, the
  baked values readable and steppable in the debugger. Mods load through the YAML loader at
  run time, so YamlDotNet ships for them only; saves record the hash of our content (written
  into the generated code) and of each mod. Nothing shipped is impossible to patch: the bake
  keeps our content out of players' hands and makes changes to it detectable. The Godot editor
  plugin (`addons/loum_godot/`) gets a "Bake content" action running the same step, with its
  diagnostics in Godot's output and the generated files to open, to see the bake before
  shipping. The bake is the slice right after the first loading slice, before the needs
  system (decision 84), so the check that both paths build the same world starts with one word
  and grows a word at a time; building it in the same slice (two moving parts at once) and
  just before the first release (words tested on one path only until then) were set aside.
  A binary pack (a format to version, opaque while debugging) and YAML embedded in
  the DLL (parsed at every start, readable as text) were set aside.
  Decision 114 settles what the generated code builds: see below.
- **The bake's generated code builds a `GameData`** (decided 2026-11-01, decision 114). Since d3
  the `Sim` runs each word's `Bake` while it builds from a `GameData`, so `Messy.Content` hands it
  one: the generated code fills the same entry structs and words with literals, through a
  `GameDataBuilder` only generated code uses (public, since `Messy.Content` is another assembly,
  and hidden from completion), and the game calls the same line as in dev:
  ```csharp
  // Messy.Content, generated from GD.yaml
  var builder = new GameDataBuilder(global::Messy.Game.LoumGame.Definition);
  var ids_units = builder.Section<UnitEntry>(["goblin", "orc", "skeleton", "troll"]);
  var keys_needs = builder.Keys<NeedData>(["happiness", "heat", "hunger", "hygiene", "joy", "sleep"]);
  builder.Settings(new SimSettings { TicksPerSecond = 20L });
  builder.Entry(ids_units[0], new UnitEntry { Is = ids_factions[0],
      Traits = builder.Traits([builder.Keyed<NeedData>([(keys_needs[2], new NeedData { Start = 10000L, Decay = new Rate(50L, 100L) })])]) });
  return builder.Build();

  var sim = new Sim(seed, BakedContent.Data, MessyStart.Of(BakedContent.Data, picks));
  ```
  Every id and key is declared before anything names it, a one-block section's fields included.
  Data structs are public (LOUM1202), so the baked code in another assembly can name them. So one
  path goes from data to prefabs, and CI's check that both paths build the same world is
  "the baked `GameData` equals the loaded one, entry by entry": exact, and readable when it fails.
  The sketch above (the generated code building prefabs and calling `Bake` itself: `Bake` made
  callable from outside, prefabs built by two paths CI must keep proving identical) and the loaded
  data embedded in a binary form (the pack decision 82 set aside) were set aside.
- **The baked files live in `obj/`, written by the build** (decided 2026-11-01, decision 115). An
  MSBuild target in `Messy.Content` runs `Messy/Cli bake` before compilation, as decision 60 does
  for the header constants, and writes `Content.g.cs` under its intermediate folder: it reruns only
  when a YAML file or `Messy.Game` changes, never goes stale, and runs in Rider's design-time
  builds. `Messy.Content` references `Messy.Game` (the reference turns around, decision 82). The
  baked code stays readable and steppable under `artifacts/obj/Messy.Content/`, where the Godot
  plugin's "Bake content" action opens it; pull requests show the YAML, what a person edited.
  Files committed under `Messy/Content/Baked/` with a CI freshness check (a forgotten bake fails
  CI, every content change twice the size) and committed files the build rewrites (builds
  dirtying the tree, two people's builds fighting over them) were set aside.
- **The bake reports each severity as its MSBuild kind** (decided 2026-11-01, decision 116; a data
  warning fails only a Release build since decision 281). The
  bake runs the real loader in `dotnet build`, so the build hears what `check` says, each item at
  its YAML line in MSBuild's format, so Rider jumps to it: an error is a build error
  (`Messy/Data/GD.yaml(460,9): error LOUMDATA: ...`); a warning is a build warning, which
  `TreatWarningsAsErrors` makes fail the build as a C# warning does, so the data stays as clean as
  the code; "new" (decision 76) is a plain message in the build log that never fails it, and
  `check` and the language server keep showing the to-do in full. "New" as warnings with their
  code exempted (every build's noise hiding the real warnings, a hole in the rule) and errors only
  (a data warning shipping unnoticed while a C# one can't) were set aside.
- **A generated handle is a typed key, resolved against the data in use** (decided 2026-11-01,
  decision 117). An `Id` belongs to one load (decision 103), and in dev the game loads the YAML,
  so the bake's handles name keys, not ids:
  ```csharp
  public static class Factions { public static EntryKey<FactionEntry> Goblin { get; } = new("goblin"); }   // generated

  var goblin = data.Id(Factions.Goblin);   // the baked data or a YAML load alike
  ```
  One handle works in dev and in release, hot reload included; the compiler checks its name, Rider
  renames it and finds its usages. A hot reload that removes the entry makes `data.Id(...)` throw an
  error naming both sides, as `[Keys]` does (decision 78): "`Factions.Goblin` expects
  `factions.goblin`, which the data no longer has". The baked `Id` as the handle (only the baked
  data accepts it: no hot reload for code that uses handles, the "another load" error in every dev
  session) and no handles (decision 105's promise dropped, strings back in code) were set aside.
- **A section's handles are a static class named after its key** (decided 2026-11-02, decision
  129). The bake writes, beside `BakedContent` in its namespace, one static class per keyed
  section, its name the section's key in PascalCase, each entry a property of the same form:
  ```csharp
  namespace Messy.Content;
  public static class Factions
  {
      /// <summary><c>factions.goblin</c>, written at Messy/Data/GD.yaml:386.</summary>
      public static EntryKey<FactionEntry> Goblin { get; } = new("goblin");
  }

  var goblin = data.Id(Factions.Goblin);   // `units.goblin` is `Units.Goblin`: one class per section
  ```
  It reads as the data does (`factions.goblin`, `Factions.Goblin`), one `using` reaches them all,
  and `Data.cs` names nothing more. Each handle's summary is its place in the YAML, so hovering it
  in Rider shows where the entry is written. A single section (`start`, `sim`) has no keys and
  no class. A section keyed `baked_content` would take the bake's own class name: the generator
  refuses it (LOUM1217). One `Keys` class holding them (`Keys.Factions.Goblin`: longer, for a clash the bake
  can report) and classes named after the entry type (`FactionKeys`: no longer the data's name)
  were set aside.
- **Every entry of every keyed section gets a handle; word keys wait** (decided 2026-11-02,
  decision 130). The bake writes a handle for each entry of each keyed section the loader reads
  (`Factions.Goblin`, `Units.Troll`), and a section ported later gets its class with no step of
  its own. A keyed word's keys (`needs: { hunger: ... }`, `WordKey<NeedData>`) get none yet:
  nothing in code names one, and the system that first does (the needs system naming `sleep`)
  settles their form, a word not being one section's (a `Needs` class could meet a section of the
  same name). Loum's own tests keep `Find`, on data sets of their own. Word keys now too (a second
  handle type and naming rule with no user) and handles only for sections that ask for them
  (`Handles = true`: a section left out brings strings back) were set aside.
- **Every key is snake_case, and the loader refuses a handle that can't be named** (decided
  2026-11-02, decision 131). The loader refuses a section, entry or word key that isn't
  snake_case (lowercase letters, digits and single `_`, starting with a letter), an error at its
  line with the fix: "`Berry-Bush` isn't snake_case: write `berry_bush` ...". `check`, the build
  and the language server say it alike, and the guide's "Ids are `snake_case`" becomes a rule.
  snake_case maps one to one onto PascalCase, so no two keys of a section make the same handle:
  each part capitalized, and a part starting with a digit keeps its `_` (`wave_2` → `Wave_2`), so
  `a_2b` and `a2b` stay apart. `GameDataBuilder` refuses such a key too, and `EntryKey`'s
  constructor.
  What's left is a short fixed list the loader refuses at the entry's key, so `check` says it
  too: a handle named as its own class (`units.units`, CS0542) or as a member every class has and
  a static one would hide (`Equals`, `GetHashCode`, `GetType`, `MemberwiseClone`,
  `ReferenceEquals`, `ToString`). A section or word declared with another key is refused by the
  generator (LOUM1204) and by `SectionShape`'s and `WordShape`'s constructors. A handle's summary
  holds its entry's line, so an edit that only moves entries (a comment added above) rebakes and
  recompiles `Messy.Content` too: small, and only what references it. Mangled names (`_2ndWave`, `WheatSeed2`: renamed
  without the designer knowing, and by sort order, so a new entry can rename another's handle)
  and a skipped key with a warning (decision 124 fails the build on it anyway, with a vaguer
  message and no rule `check` holds) were set aside.
- **`EntryKey<T>` is a sealed class holding the key, looked up on each `data.Id`** (decided
  2026-11-02, decision 132). In `Loum.Authoring`, with a public constructor (the handles are
  generated in another assembly) that refuses a key the loader would (decision 131):
  ```csharp
  public sealed class EntryKey<T> where T : struct, ISectionData<T>
  {
      public EntryKey(string key) { ... }   // throws on a key that isn't snake_case
      public string Key { get; }
      public override string ToString() => $"{T.Shape.Key}.{Key}";   // factions.goblin
  }
  public Id<T> Id<T>(EntryKey<T> key) ...   // GameData: one dictionary read, or the decision 117 error
  ```
  A class, as `Id` and `WordKey` are (decisions 103 and 106): a struct always has a zeroed value
  its constructor never checked (`default`, an array's slots, an unset field), with a null key
  nullable analysis doesn't see and a message that can't name its handle. The key is a string,
  on the heap either way: the class adds one small object per handle, made with its section's
  others when the class is first touched. It holds nothing of a load, so a hot reload or a second
  sim shares it safely, and nothing hot reads it: a handle becomes an `Id` once, at a start, a
  system's setup or a test. A `readonly record struct` (the zeroed value), a cache of the last
  data's `Id` in the handle (shared mutable state, an old load kept alive, for lookups nothing
  repeats) and an enum per section (its `default` is entry 0, a real faction) were set aside.
- **The start's picks are a set, as many as the data says** (decided 2026-11-01, decision 120).
  `MessyStart.Of(data, IReadOnlySet<Id<FactionEntry>> picks)`: a set, so no faction is picked
  twice by construction, and the count is the designer's, Messy's one-block section
  `start: { factions: 2 }` (`StartSettings`, `[Count(Min = 1)]`), which the menu reads to know how
  many picks to offer; a set of another size throws "Pick 2 factions (`start.factions`): 1 is picked.",
  a pick from another load is refused. Only the set's members count, each by reference: neither its
  order nor a comparer of its own changes anything. The recruits are added in the order of the factions' ids
  (`data.Ids<FactionEntry>()`), never the set's: a hash set's order is no rule (D2), and the spawn
  order is the units' order in the world. `Id` and `WordKey` hash to their index, the same on
  every run, and stay equal only to themselves. The Legacy checker skips `start.factions`, now a
  count (decision 98). Any number from 1 in code (nothing in the data says how many the game
  expects) and exactly two with the set (no more than two) were set aside.
- **The bake goes in three reviewed steps** (decided 2026-11-01, decision 118), each committed
  after review and a green CI, as the loading slice did (decision 86): b1, the
  `GameDataBuilder` and `Messy/Cli bake <data> <file> <namespace>`, with a test that bakes `GD.yaml`, compiles
  the output and checks it equals the YAML load entry by entry, looks included (decision 114
  proven before any build plumbing); b2, the build step in `Messy.Content` (decision 115) with the
  reference turned around and the diagnostics in MSBuild's format (decision 116), CI checking the
  equality on every build; b3, the handles (decision 117), `MessyStartTests` moved onto them. b1
  and b2 together (two kinds of failure in one review) and one step (some 1,500 lines in one
  review) were set aside.
- **Two `GameData`s are compared through a canonical dump** (decided 2026-11-01, decision 119).
  `GameData.Dump()` (public, so the game's tests compare the baked content with the YAML; also a
  plain-text view of everything loaded) walks the shapes and writes one line per value, ids as their keys,
  so any two loads of the same content give the same text:
  ```
  units.goblin.is: factions.goblin
  units.goblin.traits.needs.hunger.decay: 50 every 100
  units.goblin.look.name: text "Goblin"
  ```
  A key that isn't plain (`[a-z0-9_]`) is quoted and escaped, so no key passes for the dump's own
  punctuation; a word written with no key (`needs: {}`) still shows. The one difference it doesn't
  show is an optional `traits` written empty versus left out, which the sim treats alike. The bake's
  equality check compares the dumps, so a difference fails at its exact line; a new
  field kind is covered once the reader knows it; and the content hash saves will record (decision
  82) is a hash of the dump. Field-by-field equality through the shapes (a failure saying only
  where, the values still to print) and equality generated per struct (a second generated artifact
  per declaration, kept in step with the reader by hand) were set aside.
- **The build runs the bake as the built `Messy.Cli`, in a process of its own** (decided
  2026-11-01, decision 123). `Messy.Content` references `Messy.Cli` to build it first
  (`ReferenceOutputAssembly="false"`), and its target `Exec`s `dotnet Messy.Cli.dll bake`: the
  code path `check` and the tests' `bake` use, a fresh process each time, so no DLL stays locked
  and `Messy.Game`'s code is never stale. `Exec` reads lines in MSBuild's format as errors and
  warnings, so decision 116 is the Cli printing them so. A stamp skips it unless a YAML file or the
  code changed, as decision 60 does. `Messy.Cli` can then never reference `Messy.Content`: the CLI
  is a dev tool, which loads the YAML. An MSBuild task assembly referencing `Loum` and
  `Messy.Game` (no process start, but MSBuild's and Rider's reused nodes keep the DLLs loaded:
  locked files on Windows, a bake running old code after a change) and a separate bake tool
  project (a second front end over `DataCommands`, for a need there is none of) were set aside.
- **A data warning fails the build through one MSBuild code** (decided 2026-11-01, decision
  124). `TreatWarningsAsErrors` covers the C# compiler only, so a warning `Exec` reads from the
  bake would show and pass. The bake prints every item with the code `LOUMDATA`
  (`/…/Messy/Data/GD.yaml(460,9,460,13): warning LOUMDATA: ...`, decision 125), and `Messy.Content` sets
  `MSBuildWarningsAsErrors` to `LOUMDATA`: Rider shows a warning as a warning at its line, and the
  build fails on it, as decision 116 asks. One code for all, since the message says what's wrong;
  "new" stays a plain message. A code per severity (`LOUMDATA1`, `LOUMDATA2`: the word `error` or
  `warning` said twice) and the bake printing warnings as errors itself (Rider showing a warning
  as an error, the policy in a CLI flag rather than the build) were set aside.
- **`bake` prints for MSBuild, `check` for a person** (decided 2026-11-01, decision 125). The two
  print the same messages; only the place and the severity are written for their reader. `bake`,
  read by the build, writes MSBuild's format with an absolute path and the range, so Rider jumps
  to it whatever folder the build runs in:
  `/…/Messy/Data/GD.yaml(460,9,460,13): warning LOUMDATA: ...`. `check`, read by a person, keeps
  `Messy/Data/GD.yaml:460:9: warning: ...`, the form terminals link. Both print every error and
  warning; `bake` prints only the count of "new" items, `check` lists them (decision 116). Both
  in MSBuild's format (a code and absolute paths in the designer's command, a form terminals
  don't always link) and a `--msbuild` flag on `bake` (a flag kept working for a command people
  hardly run by hand) were set aside.
- **A mod adds, and changes ours only through existing mechanisms** (decided 2026-10-31,
  decision 83). A mod adds units, factions, buildings, needs and requests, and its entries may
  `is:` ours (a `goblin_shaman` that `is: goblin`). It changes our behaviour only with what the
  data already has (`modifiers` on its own entries, requests, states): it can't rewrite our
  `goblin`'s values, and an id of ours in a mod is an error. Our content stays what we shipped,
  so a bug report with mods still runs it unchanged. Isolating mods from our entries entirely
  (no new kind of goblin) was set aside. **Planned for later:** field-by-field overrides of our
  entries (`goblin: { traits: { needs: { hunger: { start: 80 } } } }` merged over ours), a
  feature of its own decided with "how mod files combine": a merge order between mods, their
  conflicts, a way to reset a field, and saves recording which mods changed what. Nothing in
  this decision blocks it.
- **Hot reload** in dev is the loader reloading the file, then save, rebuild the world, load
  (see "Corner cases"); the diagnostics go to the editor.

## Overview

```
            Commands (player intent, stamped with a tick)
  Engine  ─────────────────────────────────────────────────▶  the sim
 adapter                                                     (authoritative,
 (view +  ◀─────────────────────────────────────────────────   deterministic)
  input)    Per-tick snapshot (channels, grids) + presentation events
```

| The sim (never engine-specific)         | Engine adapter (rewritten per engine)                |
|-----------------------------------------|------------------------------------------------------|
| `Command`                               | mouse/UI → logical tile → `Command`                  |
| Presentation events                     | create/free nodes, play animations, sounds and VFX   |
| `ISimView` snapshot                     | read positions and bars, interpolate, draw           |
| Map grid                                | build the tilemap                                    |
| Shared rules (`Placement.Check`, ...)   | call them for previews, never rewrite them           |

The sim and the presenter share a process, so the contract is an in-process C# API, not an ABI.
The rules below still hold: they keep the presenter replaceable and the sim deterministic.

## Rules

1. **Commands are the only way in.** The adapter never changes sim state. A command is an
   envelope (tick, player, kind) with an integer payload that can be variable-length, stamped
   with the tick it applies on (`tick + input delay` in lockstep). The sim checks it again when
   it runs and emits `CommandRejected` if it no longer holds. Pause and game speed are commands
   too in multiplayer.
2. **The contract is plain data.** Events, commands and the view expose `int` ids, integer
   coordinates, handles and small structs. Never Flecs entities, components or sim types.
3. **No game logic in the adapter.** It shows and translates; it never decides.
4. **No strings at runtime.** Ids, channels and stats are integer handles. Names exist only in
   `GD.yaml`, the loader and save files.

## Output: events and the snapshot

- **Presentation events** are for discrete moments: spawn, removal, an action starting or ending
  (walk, harvest, eat, sleep), a request offered, a command rejected. The sim fills a list during
  the tick; the adapter drains it after `Step()`. They're separate from the gameplay event queue,
  whose events run effects inside the sim. `GameplayEvent` forwards every data-defined event, so
  a new `GD.yaml` event reaches the presenter without engine changes.
- **The snapshot** (`ISimView`) is for everything that lasts: positions (previous and current
  tick, for interpolation), need bars, each state's current level, construction progress, open
  offers and accepted requests, and the grids the UI needs (walkable, buildable). It's built
  after every `Step()`. The adapter only ever reads the snapshot, never the live sim.

A missing event costs at most an animation or a sound; positions and bars stay right, because
they come from the snapshot.

### Reading the snapshot

Decided on 2026-10-27.

- **It's built at most once per tick, never per frame:** once after each frame's `Step()`s
  (none on most frames at 60 fps and 20 ticks/s), as flat arrays, one column per channel,
  indexed by entity slot. For the slice (800 units, a dozen 8-byte channels) that's about 80 KB copied per
  tick, a few tens of microseconds.
- **It carries what changed**: per channel, the entities whose value differs from the previous
  snapshot. The list is computed during the copy, which already reads the old and new values,
  so it's generic and no system has to flag anything. At x2 or x3, several `Step()`s run before
  one snapshot, and the list covers them all.
- **What the presenter reads, and when:**
  - per frame, only the positions of entities that moved, for interpolation;
  - per snapshot, the change lists: bars, level icons, the request screen;
  - on demand, the few values of an open panel (the selected unit).
  - It pushes to Godot only values that changed and are visible. The cost is the C# → Godot call
    per node property, not reading the arrays.
- **At RTS scale (10,000+ units)**, units are drawn with a `MultiMesh` or straight through
  `RenderingServer`, one buffer upload per frame instead of a call per node, and building the
  snapshot moves to native code (see "Moving parts to native").

Built in m2 (#104), `Loum/Presentation/`: `SimSession.Step(n)` runs n ticks and builds the
`Snapshot` once; with n above 1 each channel reads the tick before the last just before that
last step, so `Previous` is always one tick from `Current`, and `Changed` covers all n. A
`Channel<T>` is two columns by slot, `Has`, and its change list, a slot whose entity lost the
value among it, its `Has` then false. A slot is given the first time a copy sees an entity, and
kept for the session; a command names the entity by `Snapshot.IdOf(slot)`. Channels so far: each
unit's template (for its look, through `ContentLooks`), and `Component<T>()`, a game component
each entity owns, Messy's `Position`. A build allocates nothing (`SnapshotTests`, Messy's
`SessionTests`, with walkers and a `MoveUnit` a frame). `SimTime` stands for a tick count,
`TickClock` is the presenter's fixed step with `Alpha`, `Space` converts milli-tiles. Generated
`Channels.*` and the binding analyzer are m2b's.

Built in m2b (#116): a frame that runs no tick still calls `SimSession.Step(0)`, which empties every
change list and keeps the values, so a presenter reads the change lists every frame and never sees
a frame before's again (the kit's `SimHost` does it, paused or between ticks). A value lost before
the tick before the last and regained in the last has no value at that tick, so its `Previous` is
its `Current`, as for one first seen, never the stale one of two snapshots ago. Generated
`Channels.*` and the binding analyzer are m2c's.

### Channels and bindings

- A **view channel** is a value the adapter may read, as a `ChannelId` handle. Most come from
  `GD.yaml` stats (`needs.hunger`, `destructible.health`); a few are fixed in code (`position`,
  `current_action`). The snapshot copies every channel generically, with its change list.
- Event kinds and channels are both **closed lists**. The adapter binds or explicitly ignores each
  one. A **coverage check** compares the lists and reports gaps, **at compile time**: an
  analyzer reads the lists generated in `Messy.Content` (see "Enforcing the rules"). Words
  enabled only at load, such as mods, fall back to a startup warning in dev builds.
- The adapter also has a generic **debug inspector** that lists every channel of a clicked entity.

### Generated handles: `Messy.Content`

- The adapter names channels and content ids through generated constants (`Channels.NeedsHunger`,
  `Units.SkeletonWorker`, `MapObjects.Poop`). A typo or a removed `GD.yaml` entry is then a
  compile error. Sim code uses the same constants.
- **It also holds Messy's typed commands** (`Commands.PlaceBuilding(...)`, `AssignWorker(...)`,
  `PickRequest(...)`) and its command and event kinds, generated by the same generator from a
  single source, on top of `Loum.Presentation`'s generic envelope.
- **`Messy.Content` is generated only.** Handwritten Messy presentation logic that is
  independent of the engine (view models for the request screen, how a need is displayed,
  tooltips from the data) lives in Messy's Godot project for now, and moves to a
  `Messy.Presentation` project once a second presenter (Unity) or UI tests without Godot need
  to share it.
- **`Loum.Generators`**, our Roslyn source generators (`netstandard2.0`), produce them in
  `Messy.Content` from `GD.yaml`, given as an
  `AdditionalFile`. It reads ids in file order, the loader's ordering rule; a test compares every
  constant with the loader's id for the same key. It also embeds a hash of the file, which the
  sim compares at startup with the file it loaded.

## Messy's commands and events (vertical slice)

Decided on 2026-10-27. **One path per fact:** what lasts is in the snapshot, what happens is an
event. A missed event then costs at most an effect or a sound, never a wrong screen.

### Commands

Each goes in the generic envelope (tick, player, sequence). Positions are in milli-tiles,
entities are `SimId`s, defs are `Messy.Content` handles. The sim checks each one again when it
runs and answers `CommandRejected` if it no longer holds.

| Command | Payload | Rule |
|---|---|---|
| `PlaceBuilding` | building, anchor tile | needs `constructible` and its `unlock_when`; buildings don't rotate |
| `CancelBuilding` | building | removes a site not yet finished (nothing to refund: construction costs only builder time); also cancels a demolition, keeping what was already worked down |
| `Demolish` | building | the building becomes a workplace for builders, worked down like construction in reverse (`demolish_points`, by default half of `constructible.points`), and keeps working until it's gone. Then its workers are unassigned, and its storage contents and slot items are dropped around it for haulers. A building destroyed by an effect (`kill`) drops them the same way |
| `AssignWorker` | unit, building | `workplace`; a construction or demolition site is a workplace for builders |
| `UnassignWorker` | unit | the unit goes idle |
| `SetOutput` | building, output index | a producer with several outputs |
| `QueuePlanting` | building, tiles[] | a map-object output; variable length |
| `UnqueuePlanting` | building, tiles[] | |
| `PutInSlot` | host, item | the item (a resource) leaves camp storage and is in the slot at once, no carrying; the slot is the item's category; rejected if no slot of it is free. `held` grants start the same tick |
| `TakeFromSlot` | host, slot | the item goes back to camp storage at once |
| `PickRequest` | offer, request | the other options are declined |
| `AbandonRequest` | accepted request | counts as `fail` |
| `SetSpeed` | 0 (pause) to 3 | a command, so it works in multiplayer |
| `MoveUnit` | unit, point (milli-tiles) | `mobile`; a point not reachable is moved to the nearest reachable one or rejected; the movement slice's first command (decision 374) |

### Presentation events

| Event | Payload | Note |
|---|---|---|
| `Spawned` | entity, def, position | the moment; which entities exist is in the snapshot |
| `Removed` | entity, reason | engine reason: died, left, consumed, destroyed. The animation comes from the data event of the same tick (`die`) |
| `ActionStarted` | unit, kind, target, duration in ticks | the kind is the handle of the trait word that drives the action (`mobile`, `builder`, `harvester`, `carrier`, `edible`, `restores`, `producer`, `use`), so no separate list exists; build and demolish share `builder` |
| `ActionEnded` | unit, kind, done or interrupted | |
| `ConstructionFinished` | building | |
| `GameplayEvent` | kind, subject | forwards every data event (`die`, `shit`, `eaten`, `enter_<level>`...), except request outcomes |
| `RequestOffered` | offer | the moment (pop-up, sound); the offer itself is in the snapshot |
| `RequestResolved` | request, outcome | accepted, declined, ignored, succeeded, failed or closed (`ends_if`) |
| `FactionRecruited`, `FactionLeft` | faction | |
| `Unlocked` | def | |
| `GameOver` | | |
| `CommandRejected` | player, sequence, reason | |

### In the snapshot, not in events

- Each state's **current level** is a channel (`hunger_level`, `mood`), for units and factions.
  `enter_<level>` and `exit_<level>` still reach the presenter as `GameplayEvent`s, for effects.
- **Requests:** the open offers (offer, request ids, issuer, decision deadline, forced) and the
  accepted requests (request, issuer, deadline, goal progress).
- **The camp:** camp storage, recruited factions, unlocked defs, and each building's phase
  (site, working, demolishing) with its progress.

## Conditions and effects: interpreted in dev, generated in release

- **Dev builds interpret them.** At load, each condition and effect list becomes a compact tree
  whose nodes keep their `GD.yaml` line, so hot reload covers them. Debugging:
  `Debug.BreakAt("Core/GD.yaml", line)` calls `Debugger.Break()` when that node is evaluated, with
  the node, the subject and the compared values in hand. A "why" trace in the debug inspector
  shows how each condition was evaluated
  (`GD.yaml:645 level(faction goblin, mood) = content ≠ happy → false`).
- **Release builds use generated code.** A source generator writes one C# method per condition
  (and per effect list), each with a `#line` directive pointing at its `GD.yaml` line, and using
  the generated constants, so a wrong reference doesn't compile. The sim binds each method by key
  and checks a hash of the conditions' source against the loaded file. A build option allows
  generated code in a dev build, to debug inside it.
- **Both must behave identically.** A differential test evaluates the interpreter and the
  generated code on many random states and requires the same results; the checksum tests run in
  both modes. The interpreter is the reference.
- **Release builds keep the interpreter as a fallback, for mods.** When the hash doesn't match,
  the sim interprets the changed conditions and logs a warning. In multiplayer, peers compare a
  hash of the loaded data when a session starts.

## Presenter layers: making the traps hard to hit

1. **`Loum.Presentation`** (`net11`, shared by every C# presenter, for any game on Loum) hands
   out values in presenter units (`SimTime` and `TimeSpan` from ticks, interpolated fractional
   tiles from `Position(id, alpha)`, `0.5f` from basis points), reads the snapshot, channels and
   presentation events through their handles, builds the generic command envelope (tick,
   player, kind, payload) with helpers that quantize positions, and runs the data hash check at
   session start. **A game's typed commands are not in it:** they're generated into the game's
   `Content` project (below), on top of the generic envelope:
   ```csharp
   Commands.PlaceBuilding(Buildings.Kitchen, at);   // Messy.Content, generated from GD.yaml
   ```
   Named "Presentation" rather than "Client": in a lockstep multiplayer game, a client is a
   player's machine.
2. **`loum_godot`**, a Godot addon with ready-made nodes: `SimRunner` (accumulator,
   interpolation, pause and speed), `EntityViews` (nodes from events, placement, interpolation,
   projection, y-sort, the click convention), `MapView` (builds the `TileMapLayer` from the sim's
   map, so the TileSet can only be visual), `BuildingView` `[Tool]` (checks points, footprint and
   asset paths in the editor, exports the points), `ActionAnimator` (stretches clips to the
   duration carried by `ActionStarted`) and `SimInspector`. A game's presenter supplies scenes,
   art, UI and audio. A Unity kit would follow the same model.
3. **Automatic checks**: values the UI shows come from the sim (channels or sim functions), never
   from presenter recomputation; the sim's checks stay the authority; the presenter profile of
   `Loum.Analyzers` catches the rest at compile time (see "Enforcing the rules").

The rule left for a presenter is: use the kit's nodes, and never compute gameplay.

Built in m2 (#104): the kit's first node is `SimHost` (the `SimRunner` above, its accumulator a
`TickClock` of `Loum.Presentation`, with pause; speed is m2b's), abstract, a game making its
session in `Start`. It tells `LoumNative` where `loum_native` is (`AppContext.BaseDirectory`),
since Godot loads the assemblies from memory and .NET's probing misses it, and stops the game,
saying why, when its sim fails to start or faults. Messy's map and units views are in
`Messy/Presenter/`, drawn with `_Draw` for now, not yet the kit's `MapView` and `EntityViews`.
The presenter profile is `BannedSymbols.Presenter.txt`, given to the root project by
`Directory.Build.props` ("Presenters"'s note).

## Traps between the sim and the presenter

- **Animations never drive gameplay.** No "the harvest ends on frame 12", no root motion. Every
  duration and movement comes from the sim. The presenter stretches its clips to the sim's
  duration and plays effects on `ActionEnded`.
- **Footprints are data.** A building's blocked tiles are a `footprint` in `GD.yaml`;
  `BuildingView` checks that its scene matches.
- **The TileSet is only visual.** Walkability, cost and every terrain property live in the sim's
  terrain table.
- **Command payloads can be variable-length** (the RTS's "these 30 units, move here").
- **The data hash is checked at startup** (see `Messy.Content`).

## Corner cases

Found in a review of the architecture on 2026-10-27, then redesigned so that most of them can't
happen instead of being guarded: each risky operation gets a single way to happen, safe by
construction. Seven are removed, three are reduced, and three are inherent and handled.

### Removed by design

1. **The machine's culture.** On a `fr-FR` machine, `decimal.Parse("2.5")` expects `"2,5"` and
   string sorts follow the culture. **Design:** the sim never parses, formats or sorts text at
   run time: it uses integer handles and sorts by `SimId` or def index. Only `Loum.Authoring`
   reads text. The process keeps its normal culture, so the presenter formats numbers for the
   player's locale. **Enforced by** BannedApiAnalyzers in `Loum.Core`, `Loum.Ecs` and
   `Messy.Game` (`*.Parse`, `string.Compare`, `string.Format`, `CultureInfo.CurrentCulture`),
   and CA1304, CA1305, CA1307, CA1309, CA1310 and CA1311 as errors in `Loum.Authoring`.
2. **Refs and spans invalidated by a structural change.** Adding or removing a component moves
   the entity to another Flecs table, and a `ref T` would point to freed memory. **Design:**
   gameplay has no immediate structural API. Spawn, destroy, add and remove are always queued
   and applied by `Loum.Core` between two systems; a spawn gets its `SimId` at once and is
   visible from the next system. A `ref` local can't outlive its method (C# ref safety), and a
   system is one method, so no ref ever sees a structural change. **Enforced by** the type
   system: the immediate API is `internal` to `Loum`.
3. **`GD.yaml` hot reload with living units.** A removed def still has instances, a point has
   moved, a stat is gone. **Design:** a data reload is save, rebuild the world from the new
   data, load. It's the save path, already tested at every build; instances of a removed def
   are dropped with a warning. Multiplayer has no reload. **Enforced by** construction: there is
   no other reload code.
4. **Mod ids that `Messy.Content` doesn't know.** **Design:** presenters pick visuals from data
   (sprite and icon paths in `GD.yaml`, a default visual when one is missing), never by
   branching on a unit, building or resource id. Generated constants remain for channels,
   commands and kinds, which mods can't add (mods add data, not code). Mod ids get indexes
   after the base game's ones, so base constants stay valid and the startup hash covers the base
   file. **Enforced by** an analyzer in the presenter profile: no `switch` or comparison on a
   def id; a startup warning for a mod def without a visual.
5. **Interpolation after a spawn or a teleport.** The two positions are far apart, and the unit
   slides across the map for one frame. **Design:** gameplay can't write `Position`. Only
   `Loum.Core` moves entities: movement is interpolated, and every other write (spawn,
   teleport) bumps a position epoch carried by the snapshot. `EntityViews` snaps whenever the
   epoch changes. **Enforced by** the type system (`Position` has read-only properties and an
   `internal` constructor) and an analyzer (no whole-value write to an engine-owned component
   outside `Loum`).
6. **Godot locking the native library.** Once loaded, `loum_native` is locked on Windows, so it
   can't be rebuilt with the editor open. **Design:** our `SetDllImportResolver` loads a copy
   named by the library's content hash, never the build output. Builds are never blocked, and
   the editor picks up a rebuilt library at its next assembly reload. **Enforced by** the
   resolver, the only way the library is loaded.
7. **WFC never converging.** **Design:** WFC can't fail. The tile set must contain a tile
   compatible with every tile in every direction (grass is the natural one), so every cell
   always keeps an option: no backtracking, no reroll. Global guarantees (camp reachable, trees
   and food nearby) are repaired instead of rerolled: carve a path, place what's missing,
   deterministically. **Enforced by** an Authoring check on the tile set, and a test over many
   seeds that every map meets the guarantees.

### Reduced

8. **C# hot reload changing a component's layout.** Flecs keeps the size it registered.
   **Design:** gameplay hot reload is for method bodies. A change to a component's fields
   needs a restart, and the dev build reloads the last autosave. **Enforced by** a dev-only
   layout hash at registration, as a backstop if hot reload ever applies a layout change.
9. **Silent native cleanup.** Flecs removes the relations of a destroyed entity without telling
   anyone. **Design:** no Flecs cleanup policy on gameplay relations (only `ChildOf`), and every
   destroy happens in one *reaper* step at the end of the tick: it lists the dependents, queues
   their events in `SimId` order, then deletes. **Enforced by** the type system (the raw
   `Destruct` is `internal` to `Loum`) and an analyzer (`OnDeleteTarget` and other cleanup
   policies are only allowed in `Loum.Ecs`).
10. **`SimId` overflow.** **Design:** `SimId` wraps an `int64`. **Enforced by** the type system:
    `SimId` is a struct, never a bare integer.

### Inherent, handled

11. **Saves across game versions.** Data outlives code. **Design:** a save stores each
    component's schema (field names and kinds); the loader maps fields by name, gives new
    fields their default, and a renamed field carries `[FormerName("...")]`. Def references are
    saved by key (see "Save and load"), never as `Id<T>` indexes, which shift when `GD.yaml`
    changes. **Enforced by** an analyzer (a struct used as a component must carry one of the
    five marks, so nothing escapes the save by accident: decision 42 says which are saved) and tests loading the saves of previous
    releases, kept as golden files.
12. **Two players' commands conflicting on one tick.** **Design:** a tick's commands are applied
    in (player, sequence number) order; the second gets `CommandRejected`. **Enforced by** the
    engine (commands only enter through one queue) and a lockstep test with conflicting
    commands.
13. **A native crash** kills the process with no C# stack trace. **Design:** the native surface
    stays small (kernels are pure functions over arrays, Flecs is reached only through
    `Loum.Ecs`); dev builds use Flecs' debug build, whose asserts catch misuse, and a crash
    handler writes minidumps. **Enforced by** the build presets and the native tests run under
    ASan in CI.

## Shared rules

A rule the UI needs (can this building go here?) is a pure sim function over a read-only
interface, for example `Placement.Check(IPlacementState, def, x, y)`. The sim calls it on its live
state when the command runs; the adapter calls it on the snapshot, which implements the same
interface, for the preview. The preview is only advisory: the state can change before the command
runs. Expensive questions (a path preview across the map) go as requests answered on a later tick.

## Clock and threads

- **Single-threaded first.** The adapter's runner adds each frame's `delta` to an accumulator,
  calls `Step()` once per elapsed tick (capped per frame), builds the snapshot, then draws with
  `alpha = accumulator / tick duration`. Pause and speed (x1, x2, x3) are more or fewer `Step()`
  calls; the sim never knows.
- **A sim thread is a switch in the runner**, not a redesign: the sim ticks on its own thread and
  hands over double-buffered snapshots and event lists, and commands come in through a queue. On
  by default in the engine runner (decision 182); Loum's passes over many units also split over
  worker threads within a tick.
- **The tick budget comes from the frame rate:** a frame that runs a tick pays for it, so a tick
  under ~2 ms keeps the single-threaded runner smooth at 144 fps (a 6.9 ms frame); above that,
  the sim thread. Interpolation keeps motion smooth at any frame rate; what's shown is 0 to 1
  tick behind, a delay set by the tick rate, not the frame rate.
- **`ticks_per_second` is the game's, never the machine's** (in `GD.yaml`, 20 for Messy). Every
  machine runs the same ticks, or lockstep, replays and the checksum break. It's chosen from the
  fastest thing the sim resolves (movement per tick, the shortest duration), responsiveness (a
  click waits up to one tick) and CPU cost (cost per tick × rate). Changing it makes the checker
  report the values that no longer convert to whole sim units.
- **Low-end hardware sets the budget:** the minimum spec is a tick budget on the weakest supported
  CPU. Below it, a solo game runs slower than real time but stays exact; in multiplayer the
  slowest peer sets everyone's pace. What adapts per machine is only presentation (frame rate,
  quality), the sim thread, and how fast ticks run in real time.
- The adapter never runs code during `Step()`: only events and the snapshot after it.
- **One thread at a time per world, checked at `Loum.Core`'s doors** (decided 2026-10-31,
  decision 59). Flecs corrupts its memory silently if two threads use one world at once. Game
  code reaches a `World` only through `Loum.Core`: systems get it at setup to build their
  queries, but every operation on it is internal, its `Dispose` is refused once a `Sim` owns it,
  and no component is registered after the sim's setup. So the check lives at `Sim`'s entry
  points (`Add`, `Step`, and later commands, snapshot, save and load), not on every `World` and
  `Query` call: the sim remembers its thread, each entry point compares, and moving the sim to
  another thread is one explicit handover by the runner (`MoveToCurrentThread`), between ticks.
  Each entry point also claims the sim from idle with one atomic exchange, so no two run at
  once from any thread; a system that throws mid-step faults the sim (half a tick matches no
  replay), and only `Dispose` is left.

## Save and load

- A save is taken **between two ticks**, when the state is clean (`while` grants refreshed). It
  holds the data versions (decision 379), the tick, every component's state in `SimId` order, every
  `SimRandom` stream, and the sim's events (decision 162): each kind's last tick of events, which
  readers running before their publisher still have to read, and each reader's place, keyed by
  its system's type as streams are. The snapshot is not a save.
- **All sim state is plain data in the Flecs world** (components) or owned by the sim object.
  Never state hidden in a lambda, a closure or a C# `event`. Systems are code, registered again
  at load.
- Def references are saved by **key** and turned back into ids at load, so saves survive
  `GD.yaml` edits.
- A save survives a code change by its fields' names, with a file format version, component
  versions, a checked-in schema snapshot and a build stamp; a load is strict or tolerant of the
  stamp (decision 376).
- After a load, the adapter rebuilds every view from the first snapshot.
- **Test**: run N ticks, save half way, load (also in reverse creation order), run to N: the
  checksum matches an uninterrupted run. Verified by all three trials.

The same machinery, by a strict load, serves lockstep rejoin and desync debugging (dump the state
at the tick where the checksums diverge). A seed plus command log is kept for replays and debugging.

## Determinism

Two domains: the C# sim on .NET, and the native library (Flecs storage, which does no arithmetic
of ours, and the C++ kernels).

- Integer math only: no `float`/`double` in sim logic. Integer SIMD (`Vector<long>`) is allowed:
  it's exact whatever the vector width. Floats would only become an option for a library that
  proves cross-platform determinism (Box2D v3.1 claims it), contained behind a kernel.
- Randomness only from `SimRandom` named streams, one per system.
- Never iterate a hash container (`Dictionary`, `HashSet`, `std::unordered_map`) in sim logic.
  Iterate in a fixed order and break every tie explicitly.
- **Our own stable id** (`SimId`: creation order, never reused) for every tie-break, random draw
  order, checksum and save. Never Flecs ids: they're recycled and change after a load. Systems
  are order-independent: two-phase updates, or explicit sorting by `SimId`. The trials showed
  that draws in Flecs' iteration order diverge after a load.
- **These rules are enforced at compile time** wherever possible: see "Enforcing the rules".
- **C++ kernels**: fixed-width integers (`int64_t`), no signed overflow, stable sorts or full
  tie-breaks, no fast-math or float contraction flags. **No `<random>` distributions**: their
  algorithms differ between standard libraries (MSVC, libstdc++, libc++). A kernel receives its
  random stream's state from the sim and draws with our own generator, the same as `SimRandom`.
- The checksum tests run on every runtime and native compiler we ship: .NET (CoreCLR in Godot;
  Mono and IL2CPP if Unity), and the native library built with MSVC, Clang and GCC (x64 and ARM).
- No `DateTime`, no threads in game code inside the sim (Loum's scheduler splits its passes by
  chunk, deterministically, decision 182), no engine queries (walkability, navigation).

## Enforcing the rules

Decided on 2026-10-26: as many rules as possible are checked by tools rather than remembered.
Three levels, from the most reliable to the least:

1. **The type system**: the compiler forbids it, no analyzer needed. Preferred whenever possible.
2. **Roslyn analyzers**: `Microsoft.CodeAnalysis.BannedApiAnalyzers` (a `BannedSymbols.txt` list)
   for simple bans, and our own **`Loum.Analyzers`** package for the rest.
3. **Tests and runtime checks**, for what can't be decided at compile time.

### The sim (`Loum.Core`, `Messy.Game`)

| Rule | How | Coverage |
|---|---|---|
| no `float` or `double` | analyzer: any use of these types (fields, locals, literals, `Math.Sqrt`...) in `Loum.Core`, `Loum.Authoring`, `Loum.Ecs` and `Messy.Game`; allowed in `Loum.Presentation`, which converts to presenter units | full |
| `decimal` only to read `GD.yaml` | analyzer: `decimal` allowed in `Loum.Authoring` only, where design values are parsed exactly at load and converted to integers | full |
| the sim never uses presentation code | `N:Loum.Presentation` banned in `Loum.Core`, `Loum.Authoring`, `Loum.Ecs` and `Messy.Game`; namespace direction `Loum.Presentation` → `Loum.Core` → `Loum.Authoring` → `Loum.Values`, `Loum.Ecs`, never back (decision 113); `Messy.Game` uses `Loum.Core` (the sim, systems), `Loum.Authoring` (its data declarations), `Loum.Ecs` (queries, spans) and `Loum.Values` (sim units), never native code directly | full |
| no `System.Random`, `DateTime.Now`, `Stopwatch`, `Environment.TickCount`, `Guid.NewGuid` | BannedApiAnalyzers | full |
| no `Parallel`, `Task.Run`, `Thread` | BannedApiAnalyzers | full |
| no Godot or Unity references | analyzer on referenced assemblies and namespaces, plus the project structure | full |
| never iterate a `Dictionary` or `HashSet` | analyzer: `foreach`, `.Keys`, `.Values` or LINQ on these types; lookups stay allowed | near-full |
| no sort without a full tie-break | LINQ `OrderBy` banned in the sim; a `SortBySimId()` helper instead | full |
| never order or save by Flecs id | type system: `Entity` isn't comparable; analyzer: its raw id is only accessible inside the `Loum.Ecs` namespace | full |
| `unsafe` code and native imports only in the binding | test (decision 56): `unsafe`, pointers, `fixed`, `&x` and memory-reinterpreting APIs only in `Loum/Interop/ChunkMemory.cs` (`UnsafeSurfaceTests`); every import checked against its header (`NativeSignatureTests`); analyzer, planned: `[LibraryImport]` only inside `Loum.Interop` | full |
| all state in Flecs components | analyzer LOUM2003 (decision 394): on an `ISystem`, no field that isn't `readonly` and no array or collection anyone can write to, unless marked `[NotSimState]`; planned: no mutable `static` elsewhere, no C# `event` or delegate-typed fields | near-full |
| components without floats or references | `where T : unmanaged`, plus an analyzer on `[Fixed]` / `[State]` / `[Derived]` struct fields (integers, `Entity`, fixed sizes) | full |
| no strings at runtime | analyzer: string literals passed to def lookups, "use `Messy.Content`" | full for literals |
| no integer overflow | `<CheckForOverflowUnderflow>` in debug builds | runtime, in tests |
| block-based engine services | analyzer heuristic: `entity.Get<T>()` inside a loop over a `chunk`, "use `chunk.Field`" | partial |
| extension points are queues | API design: registration only accepts queue handlers | full |
| gameplay never calls a kernel | type system: the kernel wrappers in `Loum.Ecs` are `internal` to the `Loum` assembly; `Messy.Game` asks `Loum.Core` services instead | full |
| services behind small APIs | `internal` visibility, plus a check that `Loum.*` never references `Messy.*` | full |
| no text parsing, formatting or sorting in the sim | BannedApiAnalyzers in `Loum.Core`, `Loum.Ecs`, `Messy.Game` (`*.Parse`, `string.Compare`, `string.Format`, `CultureInfo.CurrentCulture`); CA1304, CA1305, CA1307, CA1309, CA1310, CA1311 as errors in `Loum.Authoring` | full |
| structural changes only queued | type system: the immediate structural API is `internal` to `Loum` | full |
| destroys only in the reaper step | type system: the raw `Destruct` is `internal` to `Loum`; analyzer: cleanup policies only in `Loum.Ecs` | full |
| engine-owned components (`Position`) written only by `Loum.Core` | type system: read-only properties, `internal` constructor; analyzer: no whole-value write outside `Loum` | full |
| every component is marked (decisions 42 and 382 say which are saved) | analyzer: a struct used as a component must carry `[Fixed]`, `[State]`, `[Derived]`, `[SharedFixed]`, `[SharedState]` or `[Tag]` | full |
| `SimId` is never a bare integer | type system: `SimId` is a struct wrapping an `int64` | full |

### The binding (the `Loum.Ecs` namespace, checked with the sim's profile)

| Rule | How | Coverage |
|---|---|---|
| no callbacks into C# | analyzer on `[DllImport]` / `[LibraryImport]` signatures: no delegate or function-pointer parameters | full |
| no `.` in entity names | analyzer on string literals passed to `world.Entity(...)`, plus an assert in the binding | full |
| spans can't escape their block | the compiler (`ref struct`: fields, closures, and refs to shared values through `[UnscopedRef]`); analyzers LOUM2001 and LOUM2002 (decisions 54 and 57): nothing that points into memory is stored outside a chunk's loop or returned, and queries are iterated by `foreach` only | near-full: a span handed to a method that keeps it is left to review |

### Presenters

| Rule | How | Coverage |
|---|---|---|
| no gameplay computed by the presenter | presenter profile: `BannedSymbols.txt` bans the `Loum.Core`, `Loum.Authoring` and `Loum.Ecs` namespaces, so a presenter only uses `Loum.Presentation` and `Messy.Content` | full for direct access; logic itself needs review |
| no hand-made tick conversions | type system: `Loum.Presentation` exposes `SimTime`, not an `int` of ticks, with no implicit conversion | full |
| no `Random` or real time in commands | analyzer heuristic: a `Commands.*` argument computed from `Random` or `Time` | partial |
| every event kind and channel bound or ignored | analyzer: the lists are known at compile time (generated in `Messy.Content`), so unbound ones are reported like a non-exhaustive `switch` | full; replaces the runtime coverage check |
| visuals come from data, never from a branch on a def id (mod content) | analyzer: no `switch` or comparison on a unit, building or resource id | full |

Built in m2 (#104): the first row's list is `Loum/Tools/Loum.Analyzers/BannedSymbols.Presenter.txt`,
which `Directory.Build.props` gives the projects of the presenter profile (the root project: the
kit and the presenter). BannedApiAnalyzers refuses any use of a member or a type's creation in
those namespaces, but not a value of their types passed on untouched: the presenter hands
`BakedContent.Data` and a `Sim` to its session, and `Snapshot.IdOf`'s `SimId` to `MoveUnit`.
`Messy.Game`'s command and data types (`MoveUnit`, `Position`, `MessyMap`) are allowed.
`PresenterBanTests` runs the analyzer on the list itself. The second row holds; the others are
m2b's. Terrain visuals will come from Godot's `TileSet`, keyed by terrain type, never from a branch
in code nor from `GD.yaml`: the visuals row holds through that resource. Until the `TileMapLayer`
comes, `TerrainColors` in `MapView.cs` is a stand-in table, the one branch on a terrain.

Built in m2b (#116): the `TileMapLayer` came, its `TileSet` a resource
(`Messy/Presenter/Art/Tiles/Terrain.tres`); `TerrainTiles` in `MapView.cs` is the one table from a
terrain's key to its tile, each terrain named by its handle.

- **A node gets the presenter's client services by `[Inject]`, through Pure.DI and a constructor Loum generates**
  (decided 2026-11-19, decision 477; #188). Audio, settings, resources and the like are bound in the presenter's
  Pure.DI composition (compile-time, plain `new`s, a missing binding a build error); a node marks what it receives
  `[Inject]` (`Loum.Presentation`: a property, a field, or a method's parameters, an optional tag and ordinal). Godot
  creates nodes itself, so Loum.Godot.Generators writes each such node's parameterless constructor, which hands it to
  the composition (`BuildUp`), never in the editor; a node that writes its own declares it `partial` or calls
  `InjectDependencies()`. The composition is named once, `[assembly: LoumComposition(typeof(Composition))]`, and has
  one instance, `Shared`, for the process. The kit's global setup registers `[Inject]` and asks Pure.DI for a
  `BuildUp` per node class with an `[Inject]` member, `Builders<Node, InjectAttribute>`: a Pure.DI overload of our
  own, proposed upstream, which Messy takes from a fork (`Packages/Pure.DI.2.5.8-messy.1.nupkg`, mapped by
  `nuget.config`) until it's released; `Builders<Node>` alone takes every Godot node type the setup's file sees and
  fails on the obsolete ones. Errors, each with what to do: a node not `partial`, `[Inject]` with `[Export]` (Godot
  sets exports after the constructor), on a `[Tool]` (the editor constructs it), an own constructor not injecting, a primary
  constructor or a file-local class (no constructor to write), no composition named. Per-game services (the session of the game being played) get a scope of their own when the
  first comes. Not in the sim: `Messy.Game` wires its systems by hand, the order of systems a rule of the game and a
  shared service built from a `SystemSetup` drawing from the first system's stream. Set aside: Pure.DI's
  `[Dependency]` (generated by Pure.DI, so Loum's generator can't see it), a marker interface on each node (the
  fork's overload instead), an autoload injecting on `SceneTree.NodeAdded` (misses nodes added before it, runs for
  every node), `_Notification` or `_EnterTree` (a node overrides each once, `_EnterTree` often).

Built in #204: `Loum/Tools/Loum.Godot.Generators` (its engine-agnostic core apart from Godot's rules, for a Unity
one), `addons/loum_godot/Injection.cs` (the global setup), `Messy/Presenter/Composition.cs` (no service yet, so
Pure.DI's DIW001, "no composition roots", is silenced there until a node injects). Its tests run it with Pure.DI's
own generator on stand-in Godot types and construct a node.

Built in #215: an `[Inject]` member Pure.DI wouldn't fill, which stayed `null` at run time, is a build error, LOUM1409,
saying what to do. Pure.DI fills only `internal` and `public` instance members, a property through a setter as visible,
and fills a node after Godot's constructor, so a get-only, `init` or `readonly` member can't be filled at all. A service
kept private is assigned from an `[Inject] internal` method. Having the generator write that method was tried and
set aside: Pure.DI doesn't see what another generator writes, so it never called it.

- **The presenter's sounds go through `ISoundPlayer`, on FMOD, their keys generated from the banks** (decided
  2026-11-23, decision 479). `Loum.Presentation.Audio` holds the engine-agnostic contract: a `SoundKey` (a channel and
  a name, the name an event's path below `event:/`: `music/MX-main-menu`), `ISoundPlayer` (`Play`, a handle the owner
  stops or disposes; `PlayOneShot`; a channel's volume, mute and pause; `Missing`; `Preload`, the sounds ready, its
  progress reported), `IMusicPlayer` (one music at a time, the previous fading out). Messy plays them on FMOD
  (`FmodPlayerService`): the FmodGodot addon (MIT) and FMOD Engine 2.03.13 (its own licence: free under a budget,
  registration, a "Made with FMOD" credit), its native libraries and the banks in Git LFS; the banks, built by FMOD
  Studio 2.03.x from the project at `github.com/Algost/FMODMessyArmy`, loaded by the player itself when the composition
  makes it (`FmodAudioServer.LoadBank` with a `res://` path, so from the `.pck` in an export; never `HasBankLoaded`,
  which crashes Godot); a channel's volume and mute on a VCA (`vca:/Music`, `vca:/SFX`, `vca:/UI`, added in FMOD
  Studio for the game's settings), its pause on its bus (`bus:/music`, `bus:/sfx/gameplay_sfx`, `bus:/sfx/ui_sfx`). A
  sound, a bank, a VCA or FMOD itself missing is said once and silent: audio never stops the game, nor the composition.
  `GodotPlayerService` plays the same keys on Godot's own audio (`Art/Audio/{name}`, a bus a channel), the switch one
  line of the composition. The keys are generated by **Write sounds**, the kit's second editor tool
  (`SoundKeysWriter` in `Loum.Presentation`, `SoundsTool` in the kit, `MessyEditorGame.Sounds` reading the strings bank
  through FMOD), rerun when a bank is reimported. Each machine's FMOD paths in `override.cfg`, never committed. Set
  aside: VCAs left out (the banks had none: the volume settings never worked in MessyArmy), the buses' volumes instead
  (they're the mix's); an autoload `FmodBankLoader` (FMOD left in `project.godot` after a switch); loading the banks
  fully async (the synchronous part a millisecond for these banks); a source generator reading the bank (undocumented
  format). Built in #223: an export holds no bank's source, only the copy the FmodGodot importer made and the `.import`
  file naming it, so a `res://banks/...` path loaded nothing there (every sound silent, the editor fine). The player
  loads the source where it exists (the project, fresh before a reimport) and otherwise the copy, by the `.import`
  file's remap as Godot reads it (`path`, or `path.<feature>` for a feature the platform has); checked on a Linux
  export. Loading the bank as a resource was tried: it loads nothing into FMOD, its `FmodBank` holds no data. The
  Linux export preset is committed, its output, `Build/`, ignored.
- **The presenter changes and adds its scenes through `ISceneService`, and starts at a `Bootstrap`** (decided
  2026-11-23, decision 480). `Loum.Presentation.Scenes` holds the engine-agnostic contract: a `SceneKey`,
  `Preload` (in the background, not shown), `Replace` (in place of the main scene, the added ones going with it; true
  when shown) and `Add` (over it, in the `World`, with its camera, or an `Overlay`, fixed on screen; a handle to dispose),
  progress through `IProgress<float>`, `Replace` and `Add` taking effect in the order they're called, each at a frame's
  start. The kit's `SceneService` loads on Godot's loader threads (sub-threads), a key's name a `res://` or `uid://`
  path, the scenes under nodes of its own, bound in the kit's global setup. The game starts at `Bootstrap.tscn`, the
  project's main scene: it preloads the main menu and the sounds behind a loading bar (`SharedProgress`, the average of
  its parts), then replaces itself with `MainMenu.tscn`, which preloads the game for its Play button. The smoke run
  starts the game's scene, `Main.tscn`, itself. Set aside: a loader returning `PackedScene` as the contract (ties every
  caller to Godot); a mode flag for additive scenes (two operations with different results); `[Export] PackedScene` for
  a scene to show later (loads it with the scene holding it, synchronously). `World` isn't depth-sorted with the main
  scene: what must mix with its objects goes into its own sorted node. Built in #227 (the user's answer, 2026-11-24):
  the game makes one `Replace`, the Bootstrap's, to a bare `Root.tscn` that stays for the whole game, and composes the
  rest by adding and unloading scenes: the in-game console and the main menu added as overlays, Play adding the game
  (`Main.tscn`) to the `World` then unloading the menu, so the console and its log live through every scene.
  `Unload(SceneKey)` removes the added scenes of a key, in turn with `Replace` and `Add`, for a scene ended by another
  than the one that added it; an added scene's handle says whether it was `Added` (false when it couldn't load).
  Built in #240: GodotSharp 4.7 keeps each script's native base class in a plain static `Dictionary`
  (`GodotObject._nativeNames`), written the first time a script of that base loads, from whichever thread loads it,
  with no lock; two of Godot's loader threads loading scripts of new bases at once corrupted it, rarely (once in 35
  runs of the Bootstrap's flow), every script loading after it failing. The kit's `SceneService` now loads every C#
  script of the game once, on the main thread, before any background load (`ScriptWarmup`), so the loader threads only
  read the cache; the smoke run checks, through that private field, that every script's base is in it (a Godot that
  renames it fails the check, which says to look at #240 again).
- **The scenes are a set, each loaded and unloaded by its key** (decided 2026-11-24, amended 2026-11-25, decision 483;
  #244, superseding decision 480's main scene and its replacing). `ISceneService` holds the scenes loaded: `Preload`
  (in the background, not shown; a later `Load` or `Switch` takes it over, finished or not), `Load(scene, layer,
  progress)` (`World`, with the camera, or `Overlay`, fixed on screen; false when it can't load, said, or when that key
  is loaded or loading already, so a second Play can't make a second game), `Unload(scene)` (false when it wasn't),
  `Switch(load, unload, progress)`, plain parameters (the scenes to load with their layers, the keys to unload), all or
  none: the new scenes shown and the old ones unloaded at the same frame's start, or, when one can't load, nothing
  changed, said; `TryGet<T>(scene, out root)`, the scene's root when it's shown and is a `T` (the contract staying free
  of the engine's types); and `Loaded`, the scenes shown in the order they were asked for, a live view. Every call
  starts at once, beside the others: a caller wanting one after another awaits. What a call means is fixed when it's
  made: each scene takes its place in its layer by its call (the kit adds a node of its own for it at once, its
  holder, the scene its child when it arrives), so the overlays stack in the order asked whenever each loads; an
  `Unload` of a scene still loading drops it. A key that names none, or a switch naming a scene twice (in a list, or in
  both), is an `ArgumentException` at the call, before anything changes. Progress is pushed only, to a caller's
  `IProgress<float>`, a caller composing several loads with `SharedProgress`. A loading screen is the caller's: Messy's
  `Loading.tscn` (`LoadingScreen`, itself an `IProgress<float>`, `Open` and `Close`) is loaded once by the Bootstrap
  and kept for the whole game, shown around a wait and passed as its progress. The Bootstrap opens it, preloads the
  menu, the console and the sounds together, loads the console and the menu, closes it and frees itself; Play opens
  it, `Switch([(Game, World)], [MainMenu], screen)`, and closes it. `Replace`, `Add`, `IAddedScene`, the main scene and
  `Root.tscn` go. Set aside: Unity's mode and persistence (`Load(..., Single)` and `DontDestroyOnLoad`: one line for a
  switch, but a scene not marked persistent leaves silently on the next one); keeping decision 480's model (an empty
  main scene to fill its slot, two ways for a scene to leave); the first answer's transition scene passed to `Switch`,
  loaded over everything for each switch with its `AnimationPlayer`'s `cover` and `uncover` played by the kit, and the
  `float? Progress` it read through `[Inject]` (amended 2026-11-25: the caller shows its own screen and passes it as
  the progress, so the service only loads); the calls taking effect one after another (each call starts at once, an
  await orders them); a dictionary of the scenes by key (a few scenes: the list is enough); a record for a switch's
  two lists (named arguments name them as well). Built in #246: the kit's `SceneService` keeps the scenes asked for in
  a list (`Find` a scan, a game showing a few), a holder a plain `Node` named after the key's last part (a `uid://`
  key's is its uid), the scene its child: drawing and input unchanged, a canvas item under a plain `Node` being drawn
  at its layer's root as before. `Load` is a one-scene `Switch`, its progress passed straight to the load rather than
  through `SharedProgress`, whose parts post their reports. `TryGet` refuses a root that freed itself. `Unload` and a
  switch's unloads free the holder at a frame's start, the scene with it; one unloaded while it loads is freed when it
  arrives, and the call that loaded it says false. The scenes' smoke run (`ScenesSmoke.tscn`, local) drives the real
  Bootstrap, the menu and Play through the service.
- **A scene's services are provided and injected through the tree** (decided 2026-11-25, decision 486; #252). A
  service some scenes have and others don't (a time manager for the game's scene, none for the menu's) isn't the
  composition's: `[Inject]` fills a node in its constructor, before it's in a tree, and a missing binding is a build
  error. A node class marked `[ProvideToScene(typeof(T))]` (`Loum.Presentation`, several allowed) implements each `T`,
  checked at build; Loum.Godot.Generators writes, in its constructor (with its `[Inject]`, if any), hooks on its own
  `TreeEntered` and `TreeExiting` that offer it as each `T` to its scene's root (its `Owner`, else its parent) and
  withdraw it, so the node keeps `_EnterTree` free; a subclass inherits them, its own attribute adding to them. A node
  marks a `partial` get-only property `[InjectFromScene]`, and the generator writes its getter: the nearest `T`
  provided above the node, looked up once it's in the tree (from `_Ready` on: every `TreeEntered` comes before any
  `_Ready`), kept once found; a nullable one gives null in a scene without one, a non-nullable one throws at the read,
  saying which. The kit's `SceneServices` holds them as hidden metadata on the scene's root (`Offer`, `Withdraw`, a
  second provider of a `T` in one scene replacing the first with a warning) and finds them by walking up
  (`TryGetInScene<T>(this Node, out T)`), so a node spawned in play under a scene finds that scene's. The names pair
  as in Vue, Dagger and Guice: a provider above, a user below; `InjectFromScene` stays apart from `[Inject]`, whose
  guarantees it doesn't give. Set aside: scene scopes in Pure.DI (`Lifetime.Scoped`, current while `SceneService`
  instantiates a scene: a scene can't opt in, and a node spawned in play silently gets the root's instance); a registry
  singleton registered by hand (no check on the provider); `[Inject(typeof(Scene))]` (its first argument is Pure.DI's
  tag: a build error); `[Inject<Scene>]` (the same name with other rules, and generic attributes are past Unity's C#);
  a marker interface `ISceneProvides<T>` (an attribute, as `[Inject]` and `[ConsoleCommand]`); a base class (one base
  only: a `Node2D` or `Control` provider couldn't). Built in #253: the injection generator takes `[ProvideToScene]`
  classes beside its `[Inject]` ones, the hooks in the same `InjectDependencies()` (an own constructor calling it gets
  them), through the node (`var node = (Node)this`), so a member of the class named `Owner` can't capture them; a
  class providing alone needs no composition, and a subclass of an injected base gets a constructor for its providing
  only. A provider that isn't a node, or isn't what it provides, is LOUM1410. The getter drops a provider that left
  the tree or was freed and looks again; a miss isn't kept, so a scene that may have none reads it once in `_Ready`.
  An `[InjectFromScene]` property of a Godot class is LOUM1411 with what it can't write: Godot would show it as the
  script's variable and read it itself. The metadata's name is one to one with the type's full name (an underscore
  doubled, any other character not a letter or digit its code). The scenes' smoke run makes a provider and a user by
  code in real Godot.

### What analyzers can't enforce

- **Until `Loum.Analyzers` has its rules**, every *(analyzer, planned)* row above is checked by the
  `csharp-reviewer` agent instead (decided 2026-10-30): `Docs/CSharpRules.md` lists the C# rules
  with ids and what enforces each today, and the agent reviews C# changes against it, like
  `cpp-reviewer` for the native code.
- **The C++ side**: clang-tidy in the build and the `cpp-reviewer` agent (see "Strict C++,
  checked twice"; no `float` and no iterating `unordered_map` are rules D1 and D2 there),
  `-Wconversion`, and UBSan in CI to catch signed overflow.
- **Whether a system is really order-independent**: the checksum tests (save/load, reversed
  order), as in the trials.
- **"No game logic in the presenter"** in the broad sense: code review.
- **The corner cases that only show at run time** (see "Corner cases"): a component layout
  changed by a hot reload is caught by a dev-only hash; a mod def without a visual gives a
  startup warning; old saves, same-tick command conflicts and the map guarantees are covered by
  tests (golden saves, a lockstep test, many seeds); native code runs under ASan in CI.

### C# style and lint, by tools as for C++

- **An `.editorconfig`, `dotnet format` in CI and .NET's analyzers on every build** (decided
  2026-11-01, decision 121). C# gets what clang-format and clang-tidy give the native code: the
  `.editorconfig` holds the naming and code-style rules (`_camelCase` private fields, file-scoped
  namespaces, `var` only where the type shows, braces), which Rider reads too;
  `EnforceCodeStyleInBuild` and `AnalysisLevel=latest-recommended` make a breach a build error
  (warnings are already errors); CI runs `dotnet format --verify-no-changes`, as it runs
  clang-format's `--check`. CSharpRules X1 then becomes *(compiler)* where a rule can say it, and
  the `csharp-reviewer` agent keeps what needs judgment (D, A, S, comments, messages). It lands as
  its own step after b1: the analyzers' findings on today's code are fixed before they turn into
  errors. `dotnet format` and its whitespace rules only (no analyzers: culture, `IDisposable` and
  the like left to review) and the agent alone (style drifting as soon as more people write C#)
  were set aside. Layout, which `dotnet format` doesn't do, is decision 122.
- **Layout is CSharpier's** (decided 2026-11-01, decision 122): C#'s clang-format, an opinionated
  formatter with a column limit (120, as the native code's `.clang-format`) and wrapping, pinned as a local `dotnet tool`
  (`dotnet-tools.json`, 1.3.0), with a Rider plugin, and `dotnet csharpier check .` in CI. It lays
  out C# only (`.csharpierignore`: MSBuild and XML files keep their hand-placed comments, Verify's
  snapshots are compared byte for byte). Seen on our code before it went in (2026-11-02): an
  embedded statement always on its own line, a long call or signature one argument per line,
  trailing comments one space from the code, nothing to configure but the width; taken as is. It
  only lays code out, so it sits beside decision 121: CSharpier for layout, the `.editorconfig`
  and the analyzers for naming and style, with `.editorconfig`'s whitespace rules kept from
  fighting it. The existing code is reformatted once, in a commit holding nothing else, listed in
  `.git-blame-ignore-revs` so `git blame` skips it. `dotnet format`'s whitespace rules only
  (layout left to each writer: two shapes of the same call both pass) and Rider's formatter in CI
  through `jb cleanupcode` (heavy, slow, tied to JetBrains' tools) were set aside.
- **`latest-recommended` as errors, the few rules that help added, those our conventions contradict
  off by path** (decided 2026-11-02, decision 133). Measured on the code of b3:
  `latest-recommended` finds some 240 items, nearly all from two rules our own conventions
  contradict, and `latest-all` some 730, its extra rules design advice (override `Equals` on every
  struct, nest no type, make types internal) whose bug-hunting ones (CA2213, CA1065, CA2000,
  CA1062) found nothing real: a world freed through `Release`, `Dispose` refusing during a loop on
  purpose (decision 55). So `.editorconfig` raises CA1307 (a string comparison names its
  `StringComparison`: the culture-sensitive default is a determinism hole, D7) and turns off CA1051
  (data and components are public fields by design, decisions 42 and 88, LOUM1212) and, in the
  test projects, CA1707 (test names are sentences), CA1307 (an assertion's text never ships) and
  CA1711 (xUnit's collection definitions end in `Collection`), each with its reason beside it. The
  other findings are fixed in this step: culture named in formatting, `World.Dispose` suppressing
  its own finalization, `InsufficientMemoryException` for native memory running out (an
  `OutOfMemoryException`, which the runtime reserves). What stays is suppressed at its line with
  why: `Single` and `Integer` keep their names, the data's words; `World.Release`, the Sim's
  `Dispose`, suppresses finalization too. Doc comments are required on the public API of `Loum` and `Messy.Game` only. A bug rule of
  `latest-all` is added one line at a time once it would catch something. `latest-all` with its
  noise turned off (a long list, and a new SDK's rules breaking the build) and warnings with errors
  from CI only (local and CI builds disagreeing, unlike every other check) were set aside.
- **`var` everywhere, braces around a statement that spans lines** (decided 2026-11-02, decision
  134). The `.editorconfig` enforces what the code already does (file-scoped namespaces,
  `_camelCase` instance fields, PascalCase `const` and `static readonly`, no unused `using`,
  `readonly` where a field never changes, access modifiers written, internal classes sealed,
  CA1852) and one rule more: a body on more than one line has braces
  (`csharp_prefer_braces = when_multiline`), so a line added under an unbraced `if` can't seem
  inside it:
  ```csharp
  if (key is null)
      return; // one line: no braces (CSharpier puts it under its `if`)
  if (DataKeys.Pascal(section) == Baked)
  {
      throw new InvalidOperationException( // spans lines: braces
          ...
      );
  }
  ```
  `var` is allowed wherever C# takes it; a name says what it holds, which review checks (X1).
  Measured on the code of b3: 89 bodies get braces, nothing else moves. Explicit types where the
  analyzer can't see the type (1,281 rewrites, generic types spelled out) and `var` with no rule on
  braces were set aside.
- **The build checks style, CSharpier checks layout; no `dotnet format` in CI** (decided
  2026-11-02, decision 135). Once the build enforces every `.editorconfig` rule and analyzer as an
  error (decisions 133 and 134), on both runners, what `dotnet format --verify-no-changes` (decision
  121) has left to check is whitespace, which is CSharpier's (decision 122) and which the two lay
  out differently. So CI runs `dotnet csharpier check .` for layout and nothing else: one checker
  per rule. `dotnet format style` stays a tool to apply fixes in bulk by hand. `dotnet format`'s
  style and analyzers passes in CI (the build's checks run twice) and its whitespace pass with
  settings tuned to CSharpier's (never quite the same, and broken by CSharpier's releases) were
  set aside.

- **Coverage is a CI floor, per language** (decided 2026-11-01, decision 126). The Linux job runs
  `Loum/Tools/Coverage/Coverage.cs -- --min-csharp 95 --min-native 95`: coverlet's C# and the
  pinned clang's source-based native coverage, measured apart, each failing the run below 95 % of
  its lines, so good C# numbers can't hide untested C++. The HTML report is kept with master's runs
  (since 2026-11-08, #51: its upload took a minute of every run); a PR's floors fail the same, its
  log giving each class's and each native file's coverage, and `Coverage.cs` writes the report
  locally. A floor is raised by hand, in the commit that earns it: first 90 %, raised to 95 % on 2026-11-02
  once both stood above it (C# 95.76 %, native 98.61 %). A report only (nobody opens an artifact on
  a green run: a slow drop unseen) and a ratchet on a committed baseline (every commit touching
  coverage also edits the baseline, and a refactor removing covered lines fails it) were set aside.
  The C# floor names the assemblies it covers (`Loum`, `Loum.Analyzers`, `Loum.Generators`,
  `Messy.Game`): one coverlet fails to instrument is only a warning in its log, and a floor
  passing on what's left would measure nothing (coverlet 6 skipped `Loum` so). Native lines are
  counted once each, as the HTML report does (`llvm-cov report` counts a lambda's lines twice).
- **The native code's first gap is closed by tests, not by the floor** (decided 2026-11-01,
  decision 127). The first native measure was under 90 %, all of it in `allocations.cpp`: the
  forms of `operator new` and `delete` our code never calls (array, `nothrow`, aligned), there so
  no allocation goes uncounted (decisions 51 and 52), and out of C#'s reach. They get tests of
  their own (decision 128). Leaving the file out of the measure (a bug in a form never seen),
  counting with `llvm-cov`'s higher number (the forms still untested) and an 85 % floor were set
  aside.
- **Native tests are a plain executable that `Loum.Tests` runs** (decided 2026-11-01, decision
  128). `loum_native_tests` (`Loum/Native/tests`) is built by every preset from our compiled
  sources and Flecs, each compiled once for both (the library keeps its `operator new` to itself,
  so a test can't reach it through it), with our sources' strictness and clang-tidy, and on every
  build, on purpose: a test that no longer compiles fails it at once. Its one tool is `check()`;
  a failed check prints its place to stderr without allocating (the allocator may be what's
  under test). In the sanitized run it has LeakSanitizer on, which the .NET host can't. `NativeTests.cs` runs it beside the library under test
  (`LOUM_NATIVE_DIR`'s, else the copy beside the tests), so every build `dotnet test` already
  runs (Release, Flecs debug, sanitized, coverage, Linux and Windows) runs it too, with no CI
  step of its own. What C# can reach is still tested from C# (CppRules T1); this is for the
  rest (T3). CTest in steps of its own (each variant to wire up, one easily forgotten) and
  doctest (a dependency and C++ idiom for a handful of tests; worth it once kernels have tests)
  were set aside.

### Setup

- `Loum.Analyzers` targets `netstandard2.0` (Roslyn requires it) and is tested in
  `Loum.Tests/Analyzers`, which compiles small sources against Loum and the test assembly's own
  generated queries and runs the analyzer on them (`CompilationWithAnalyzers`), with no extra
  package.
- Two rule profiles, applied by `Directory.Build.props` per project category: **sim** (the `Loum`
  assembly and `Messy.Game`) and **presenter**. Inside `Loum`, rules are scoped by namespace:
  the float ban covers every namespace but `Loum.Presentation`, `decimal` is only allowed in
  `Loum.Authoring`, native imports are only allowed in `Loum.Interop`, and `unsafe` in
  `Loum.Interop` and `Loum.Ecs`. Violations are errors in the sim, not
  warnings.
- A suppression needs a justification (`[SuppressMessage(..., Justification = "...")]`), so
  every exception stays visible in review.

## Performance

Measured in `Samples/BindingTrial` (see its README):

- **Cross the native boundary once per block, never once per entity.** Iterating 15 blocks with
  ~57 native calls costs under 1 µs per tick. Flecs.NET's per-entity lambdas were 4× slower.
- **C# on Flecs memory is as fast as C++** once the JIT has optimized the code. Hot loops get
  `[MethodImpl(MethodImplOptions.AggressiveOptimization)]` to skip the warm-up.
- **Layout matters more than language.** Per-entity components hold only what changes per
  entity; what's shared by a type (stat limits, rates) lives once on the prefab and is read once
  per block through `IsA`. At 100,000 units that cut memory per tick from 16 MB to 4 MB.
- **Hot loops use explicit SIMD.** The .NET JIT doesn't auto-vectorize; `Vector<long>` made the C#
  loop the fastest variant (80 µs per tick for 500,000 values, against 94 for a C++ kernel). Mono
  and IL2CPP don't accelerate `Vector<T>`, so for Unity a C++ kernel is the portable SIMD.
- **C++ kernels are for algorithms** (A*, flow fields, ORCA, spatial queries) and for portable
  SIMD, not for simple loops.

**Measuring** (decided 2026-10-30, decision 49; a first stack's exception, decision 404): allocation and speed are checked from the start,
while the code is small, by two tools; a frame profiler (Tracy) comes with the tick loop.

- **Allocation guards in the tests.** `AllocationGuard.AssertNone` (`Loum/Tests/Support`) runs a
  piece of per-tick work once to warm up, then a thousand times between two readings of its
  counters: the bytes the GC handed the thread, Flecs' own malloc, calloc and realloc count
  (`loum_ecs_allocations`, counted by the allocator we give Flecs, decision 52) and, since
  decision 51, our
  own C++'s. Any of them moving fails the test.
  `AllocationTests` covers a generated query's loop with its writes, `Get`/`Set`/`Has` of
  existing values and nested loops; every new hot path gets a case there. The guards found two
  allocations on day one: each checked native call formatted its error message even when it
  succeeded (now built in the throw path only).
  Built in (2026-11-11, #120): what the JIT allocates in a tick. .NET binds an import at its
  first call and again when it installs optimised code calling it inlined (tier 1 after its
  delay; a worker's loop replaced on the stack after some 2,000 passes, into which PGO's
  synthesized profile inlines Tracy's zones), each binding through `LoumNative`'s resolver on the
  thread that runs the code: the resolver now answers from memory after its first search, so a
  binding costs .NET's own 48 bytes (the name it passes) in place of 112, and the test projects
  run with tiered compilation off (`<TieredCompilation>false</TieredCompilation>`, in place of
  #118's PGO off, which left tier 1's bindings), so every import is bound in a test's warm-up;
  the suite runs faster so (37 s against 51 s). The pool's first split pass allocates by design
  (the threads it starts, decision 183, each preparing its wait state as it starts, decision 476) and no
  later one.
- **Benchmarks** (`Loum/Tools/Loum.Benchmarks`, BenchmarkDotNet with `[MemoryDiagnoser]`), at
  1,000 to 1,000,000 units. Built with the solution so they never rot, run by hand. First run
  (2026-10-30, Linux, Release), per tick at 1M units, none allocating:

  | Work | Time |
  |---|---|
  | Two needs per unit grown and capped by the prefab's limits (2M values, `NeedsQuery`) | 1.1 ms |
  | Every unit moved by its speed (`MoveQuery`) | 0.43 ms |
  | One need per unit, one `Get` and one `Set` per unit | 293 ms (267× the query) |
  | Spawning the million units in one call | 15 ms |

  So systems iterate queries; per-entity access is for commands and rare events.
- **Cache misses and memory traffic** are measured outside .NET, on a benchmark run:
  `perf stat -e cache-misses,cache-references,instructions,cycles` on Linux.

**Our own C++ is counted too** (decided 2026-10-30, decision 51): Flecs' count misses what
loum_native's C++ allocates (`std::vector`, `std::map`, `std::string`, `make_unique`), so
`src/allocations.cpp` replaces every form of `operator new` and `delete` inside the library,
counting each allocation, and `loum_native_allocations` reads the count. The guards check it
with the other two, and a failure says which of the three moved.

- **It stays inside the library.** The C++ runtime is linked statically on both OSes, so its own
  allocations come through our `operator new` as well. On Linux a version script
  (`src/exports.map`) exports only `loum_*` and binds every other symbol inside the library, so
  the .NET runtime and other libraries keep their own `operator new` (and the static libstdc++
  is no longer exported either); a DLL exports only `LOUM_API` by itself.
- **Flecs allocates through our counting functions** (decided 2026-10-31, decision 52). Flecs'
  own counters are plain increments, wrong as soon as two threads allocate, and its
  `FLECS_ACCURATE_COUNTERS` option is broken in the version we pin: it applies 64-bit atomic
  increments to 32-bit fields (`ecs_query_t::eval_count`, `ecs_map_t::change_count`), undefined
  behaviour that only struct padding made harmless. So `count_flecs_allocations`
  (`src/allocations.cpp`) sets Flecs' malloc, calloc, realloc and free (its OS API) once, before
  the first world, to functions that count atomically, in the same file as our own count.
- **Sanitizers in CI** (decided 2026-10-31, decision 53). Reviews read code; some bugs only show
  when it runs (decision 52's was found in a compiler warning, not by a reviewer). The
  `clang-sanitize` preset builds loum_native, Flecs included, with AddressSanitizer (out of
  bounds, use after free, double free) and UBSan (overflow, misaligned or mis-sized access, bad
  cast), optimised with debug info, and `Loum/Tools/Sanitize` runs every test against it: ASan's
  shared runtime is preloaded into the test processes only, with its leak report off (the .NET
  runtime keeps memory until exit) and .NET's SIGSEGV handling left alone. A finding aborts the
  run with its stack. Linux only, a fourth test pass of the Linux CI job. Proven on purpose with a
  heap overflow (caught by UBSan's object-size check) and a use after free (caught by ASan).
  ThreadSanitizer can't run inside .NET, whose runtime and JIT it can't instrument: races wait
  for C++ tests of their own (with the first kernels).
- **A chunk's spans don't outlive its iteration** (decided 2026-10-31, decisions 54 and 57).
  They point into Flecs' memory, which the next chunk reuses. `ref struct` keeps a chunk out of
  fields and closures, but not out of a local declared before the loop:
  `Span<Hunger> saved; foreach (var chunk in needs) saved = chunk.Hunger;` compiles. So
  `Query.Chunk` and every generated `Chunk` carry `[LoopScoped]`, and Loum.Analyzers checks two
  rules, by place rather than by following data (decision 57: a first version tracked where data
  flowed, and each review found another C# construct it missed):
  - **LOUM2001**: inside a `foreach` over a chunk, a value that can point into memory (a span or
    other ref struct, a `ref`, a pointer) is never written outside the loop body, whatever its
    source, nor returned. Outside means anything not shown to be a local of the loop: a local
    declared before it, a parameter, `this`, a static field, a class's field, an array element,
    `*p`. And a memory-holding variable from outside the loop is read-only inside it: no compound
    operator, increment, mutating method or getter on it (C# 14's instance operators and
    extension blocks included), no `ref` or `&` taken to it, and no use in an operation the
    analyzer doesn't recognise (a construct newer than it). So `buffer = pool.AsSpan(...)` into
    an outer span is refused too, though safe: declare it in the loop. Lambdas and local functions
    in the loop are left out, since they can't capture the chunk. Its tests compile with the
    pinned SDK's own Roslyn (C# 14), while the analyzer builds against an older one any newer
    compiler runs.
  - **LOUM2002**: a query is iterated with `foreach` only, never with `GetEnumerator()` or
    `Current` by hand (generated code excepted), so every chunk has a `foreach` body as its
    scope and every loop ends in `foreach`'s `Dispose`.

  Refs to shared values need no rule: the generated properties are `[UnscopedRef]`, so the
  compiler already refuses those escapes (a test pins it). A span handed to a method that keeps
  it is left to review (CSharpRules B2). The analyzer runs on every project with a profile (sim,
  presenter); tests, tools and benchmarks have none.
- **One file reads native memory by address** (decided 2026-10-31, decision 56). The imports
  have no pointer: out-parameters are `out`, C buffers are spans, `[LibraryImport]` generates the
  pinning, and an import taking a buffer and its length is private behind a wrapper that passes
  the span's own length. Values cross as their bytes (`MemoryMarshal.AsBytes`), sized by their
  type. What remains is `Loum/Interop/ChunkMemory.cs`: a chunk's columns and shared values, read
  by address after the chunk's checks, about 20 lines. Two tests hold it: `UnsafeSurfaceTests`
  parses every source of Loum and Messy and refuses `unsafe`, pointers, `fixed`, `&x` and the
  memory-reinterpreting APIs anywhere else (`Unsafe.SizeOf` and `MemoryMarshal.AsBytes` allowed);
  `NativeSignatureTests` asks the pinned clang for every `loum_*` declaration and checks each
  import against it both ways, and the two shared structs field by field (`_Static_assert`s
  clang compiles). Generating the imports from the headers was set aside: a generator writes C's
  pointers back. The native-hardening tests, which pass NULL and wrong lengths on purpose, use a
  raw mirror of the ABI in the test project, checked against the headers the same way.
- **No dispose during a loop** (decided 2026-10-31, decision 55). Freeing a query or its world
  ends the native loop and frees the memory the current chunk points into, so a span taken
  before the `Dispose` would be used after free. `World.Dispose` and `Query.Dispose` throw while
  a loop of theirs runs ("dispose after the loop"); `foreach` ends its loop on `break` and on
  exceptions, so a correct program never meets the refusal, and the finalizer path never throws.
  The C ABI keeps ending the loop itself when either is freed. Each loop has a number that its
  enumerator keeps, so a stale copy of an enumerator (a ref struct copies) can neither advance
  nor end a later loop of the same query. A chunk carries its loop's number too, and refuses to
  be read once that loop has ended, and `Current` before the first `MoveNext` throws: in projects
  without the analyzer, a chunk kept past its loop fails loudly instead of reading reused memory.
  A loop written by hand must call the enumerator's `Dispose` in a `finally`: until it does, its
  query and world can't be disposed.
- **C# never types a C constant** (decided 2026-10-31, decisions 58 and 60). `LoumStatus`,
  `AbiVersion` and the `LOUM_*` constants (`MaxTerms`, `DefaultLoops`, `LOUM_INOUT_*`...) were
  copies that could drift: a renumbered status gives the wrong message, a changed limit lets C#
  accept what the native side refuses. A build step now writes them all from the headers,
  before compilation: `Loum/Tools/HeaderConstants` (an MSBuild task, `HeaderConstants.targets`,
  imported by Loum.csproj) reads `loum_*.h` and writes `obj/.../LoumNative.Constants.g.cs`, the
  whole `LoumStatus` enum and `Native`'s constants, each with its C comment as doc. It reruns only
  when a header changes, and runs in Rider's design-time builds too. Decision 58 first did it
  with a Roslyn generator, but generators don't see each other's output, so `[LibraryImport]`
  couldn't see a generated `LoumStatus` and its names had to stay hand-written; a step before
  compilation gives ordinary source every generator sees (decision 60). The headers keep a plain
  form it reads (CppRules H1), and any other form is a build error at the header line. Still
  hand-written, over the generated values: `Status.Describe`'s messages (prose), and the public
  `Access` and `Source` enums and `QueryBuilder`'s private `Oper`, whose values are
  `Native.InoutIn` and the like. NativeSignatureTests reads the headers through clang (AST and
  preprocessor) and compares with what was written, so the step and clang must agree. Generating
  the import signatures too was set aside (decision 56: a generator writes C's pointers back).
- **The sim's random numbers are RandN's** (decided 2026-10-31, decision 63). A first,
  hand-written generator shipped with a biased `Next` (a `uint` negation widened to `long`), so
  the sim uses a maintained library: RandN's ChaCha8 with its uniform integer distributions,
  which RandN marks portable (the same results on every platform). It stays behind `SimRandom`
  (`Next`, `Range`, `Chance`): no RandN type reaches game code, and its float distributions are
  out of reach. ChaCha is seekable, so a save keeps each stream's position and resumes exactly.
  RandN is 0.x and promises no stable numbers across versions: it's pinned, and pinned-value
  tests (computed by a script calling RandN directly) say when an upgrade changes them, which
  would break old replays, not saves. ChaCha picks SIMD paths by CPU, so CI also runs those
  tests with hardware intrinsics off.
- **Investigating, by hand: heaptrack** (Linux) records every heap allocation of the process,
  Flecs, our C++ and the .NET runtime's native code, with call stacks. It isn't a test: it's
  where to look when a guard fails or memory grows.

## Moving parts to native

Decided on 2026-10-26: everything starts in C#, and a part of Loum moves to C++ (into
`loum_native`) one service at a time, once it has proven itself. If many services move, Loum's
core gradually becomes C++, which is option B reached in tested steps, without stopping the team.

**A part moves when it ticks every box:**
- its **API has stopped changing**: moving something still unstable means porting it twice;
- it's **generic**, needed by the RTS too, so it belongs to Loum, not to a game;
- it's **hot**, or works **on blocks of data**, where C++ and SIMD pay off;
- it **doesn't call back into gameplay per entity**, or the boundary costs more than it saves.

**How a part moves:** the C# version stays as **the oracle**, the C++ version is written
alongside, and a **differential test** plus the **checksum** on MSVC, Clang and GCC must match
before the C# version is retired. That's the method the trials used.

**Likely candidates, in rough order:** pathfinding, flow fields, avoidance and spatial queries
(native from the start); building the snapshot, the checksum and save serialization (bulk work,
stable early); stat stacking and modifier aggregation per block; state levels per block. **Rather
not:** the rule interpreter, the main extension point for gameplay. **Never:** AI, the director
and every game's own rules (`Messy.Game` is C# by design).

**Five rules from day one keep a move possible:**
1. **All sim state lives in Flecs components**, never in C# object graphs, so C++ can later work
   on the same memory.
2. **Engine services work on blocks of data**, not on individual objects; a block-based API can
   move to C++ as is.
3. **Extension points are queues, not direct calls.** An effect triggered in the engine goes
   into a queue that C# handlers drain at each phase, so a C++ engine wouldn't need to call into
   C# per entity.
4. **The same determinism rules on both sides** (integers, `SimId` order), so a port gives the
   same checksum and can be checked.
5. **Every service sits behind a small API**, as the kernels do, so its implementation can be C#
   or native without its callers knowing.

## Space and the map

- The sim works on a logical grid (`int x, y` tiles, positions in milli-tiles). Isometric is only
  the adapter's projection: `screen = ((x - y) * w/2, (x + y) * h/2)`.
- **Every position in a command is in milli-tiles** (integers), including a click on the exact
  point the player picked. The presenter converts once, on the clicking machine: camera →
  isometric inverse → `floor(fractional tile × 1000)`. Commands that need a tile derive it in the
  sim (`floor(x / 1000)`). A clicked entity is sent by `SimId`, never as a position.
- **Convention:** sim tile `(x, y)` is Godot `TileMapLayer` cell `(x, y)`, so `LocalToMap` gives
  the clicked tile and `MapToLocal` places static things. Moving units are drawn from the
  snapshot's milli-tile positions, interpolated, then projected by the adapter.
- **Exact destinations:** pathfinding goes tile by tile to the target's tile, then the unit walks
  straight to the exact milli-tile point. A target on a blocked tile is moved to the nearest
  reachable point (fixed tie-break) or rejected with `CommandRejected`.
- **Gameplay points on buildings** (where a produced unit spawns, where output is dropped, where
  workers stand) are game data, positioned visually in Godot:
  1. `GD.yaml` declares them by name and count: `points: { spawn: 1, drop: 1 }`. With several of
     a name, the sim picks deterministically (nearest free, ties by index).
  2. The building's Godot scene has a `BuildingView` `[Tool]` component with child `Marker2D`s
     (`Spawn`, `Drop`). Its `_GetConfigurationWarnings()` compares them with what `GD.yaml`
     requires (from `Messy.Content`) and flags the node in the editor.
  3. Saving the scene runs an editor plugin that writes each marker as an offset from the
     building's origin, in milli-tiles, to `buildings.points.yaml`.
  4. The loader reads that file with `GD.yaml` and checks again: count, walkable, outside the
     footprint. That's the authority, and it covers headless runs and Unity. Buildings don't
     rotate (decided 2026-10-27), so the offsets are used as authored.
  Purely visual points (smoke, signs, lights) stay in the Godot scene; the sim never sees them.
- **Movement is C++ kernels**, never the engine's navigation. Decided on 2026-10-26, after a
  survey of the state of the art:
  - **Global path: JPS** (Jump Point Search) on the grid, plus **flow fields** for destinations
    shared by many units ("nearest X", group moves), plus **string pulling** to straighten paths
    toward the exact clicked point. JPS needs no precomputation, so it handles buildings placed
    and trees cut at runtime.
  - **JPS+ later**, for the RTS's large maps. Its per-cell table is recomputed incrementally
    when the map changes, which happens rarely. **Goal bounding** only if maps are static: its
    precomputation is a flood per cell (~n²) and doesn't update incrementally.
  - **JPS and JPS+ need a uniform movement cost.** Giving terrains a cost (roads, mud) would mean
    falling back to A* or a weighted-grid variant; worth weighing before adding move costs. Weighed in decision 420:
    terrains have costs, and the search is JPSW, the jump point search for weighted grids.
  - **Local avoidance: not locked in.** The kernel is interchangeable: a pure function taking
    positions and preferred velocities and returning new velocities, reading only the previous
    tick's state so it stays order-independent. Three candidates get compared in a trial:
    **ORCA** (Van den Berg et al. 2011, simple and proven), the **time-to-collision power law**
    (Karamouzas, Skinner, Guy, *Phys. Rev. Lett.* 2014, natural-looking for a colony), and
    **position-based crowds** (Weiss et al. 2017, *Computers & Graphics* 2019; XPBD, Macklin et al.
    2016) solved with **Jacobi** iterations so the result doesn't depend on order (dense crowds,
    RTS). Scenarios: a crossing, a door, a corridor; with the determinism checksum on MSVC, Clang
    and GCC, all in fixed-point.
  - **Deadlocks: a PIBT fallback** on the grid (the priority rule behind LaCAM, Okumura 2023),
    with priorities by `SimId`, triggered when a group stops making progress. This is the ORCA +
    local MAPF idea from robotics (Dergachev & Yakovlev 2021).
  - **Ruled out:** learned crowd models (neural inference in floats, too costly and hard to keep
    deterministic for lockstep) and Implicit Crowds (Karamouzas et al. 2017: an iterative float
    solve every tick), despite being more recent.
  - **When a path is computed:** on dedicated path workers across ticks, each path delivered
    exactly k ticks after its request, searched on a copy of the grid, never on Flecs (decision 415).
    Set aside: inside the tick on Loum's worker pool (decisions 182 and 183). A kernel starts no
    thread of its own.
- **Box2D v3.1 is a candidate for collisions and spatial queries** (radius queries for auras,
  workplaces and "nearest X"; raycasts), inside the native library. It's float-based but claims
  cross-platform determinism. To be decided in the same trial as the avoidance candidates, when
  the pathfinding work starts: the checksum harness of `Samples/BindingTrial` on MSVC, Clang and
  GCC builds, save/load included, with Box2D built with our flags.
- **Map generation is a C++ kernel using Wave Function Collapse** (decided 2026-10-26). WFC
  comes from Paul Merrell's *Model Synthesis* (2007), popularized by Maxim Gumin in 2016. It
  fills a grid cell by cell from a set of tiles and their adjacency rules, collapsing the cell
  with the fewest options left and propagating the constraints to its neighbours.
  - **A pure function:** the `GD.yaml` rules (tiles, adjacency, weights), the map size, the camp
    start and the state of the `map` random stream go in; the terrain grid and the placed map
    objects come out. The sim applies the result to Flecs. It runs once per map, so it's
    identical on every peer and headless.
  - **Determinism:** integer weights; "fewest options" counts the remaining options (or sums
    their integer weights) instead of a float entropy with `log`; ties are broken by cell index;
    every draw comes from our generator. Existing implementations typically use float entropy
    and `<random>`, so a library such as fast-wfc (C++, MIT) would be a starting point to adapt,
    not a dependency used as is.
  - **No contradictions:** WFC can reach a cell with no option left. Here it can't: the tile set
    must contain a tile compatible with every tile in every direction (grass), checked by
    Authoring, so every cell always keeps an option. No backtracking, no reroll; the price is
    that no tile can strictly forbid that one as a neighbour.
  - **Large maps (the RTS):** solved in blocks, each constrained by its neighbours' borders, as
    in Model Synthesis and in modular WFC; a 2023 paper names whole-map complexity and
    backtracking as WFC's limits at large scale. At 64 × 64, a single solve is enough.
  - **Global guarantees** (the camp reachable, enough trees and food nearby) are beyond what
    local adjacency rules can express. The camp area is pinned before collapsing, then a
    deterministic repair pass follows: a flood fill finds what isn't reachable and carves a
    path, and missing trees or food are placed.
  - Not settled, in the "Map layout" topic of `Core/GD.backlog.md`: the tile set and its rules,
    whether noise sets the large shapes (lakes, rock) with WFC filling the local detail, and how
    map objects are placed.

## Status

Implemented: the binding (`Loum.Ecs`, `Loum.Interop`, `loum_native`), the component and query
generators, `Loum.Core`'s tick core (decisions 61 to 63), and the first loading slice (decision
86): d1, the data nodes, a folder of files, the diagnostics; d2, the `[Section]` and `[Word]`
generator and its one reader, `sim:`, looks, Messy's `families`, `factions`, `units` and `needs`,
`Messy/Cli check` on the real data (decisions 88 to 103); d3, `new Sim(seed, data, start)`
building one prefab per entry with each word's `Bake`, an entity per need, `LoumGame.Definition`,
`SimStart` and `MessyStart`, ending with `GD.yaml`'s units spawned (decisions 104 to 113). The
bake (decision 118): b1, the `GameDataBuilder`, `Messy/Cli bake` and the canonical dump, the
start's picks as a set (decisions 114, 119 and 120); b2, the build step: `Messy.Content` bakes
`Messy/Data` before compilation through `Loum/Tools/Bake/Bake.targets`, each data error and
warning failing the build at its line (decisions 115, 116 and 123 to 125); b3, the handles: every
key in snake_case, and a static class of `EntryKey`s per keyed section beside `BakedContent`,
resolved by `data.Id(Factions.Goblin)` (decisions 117 and 129 to 132). C# style by tools: the
analyzers and `.editorconfig` as build errors, CSharpier's layout checked in CI, ZLinq written
out with `System.Linq` banned (decisions 121, 122, 133 to 135, 137, 138). The needs slice
(decision 136): n1, `SimId`, given at spawn in the same native call (decisions 139 and 140); n2,
stats: `Bounded` over split columns, `WordBake.SetStat`, the stats system and the decay system
run by the sim after the game's (decisions 142 to 151); n3, `Messy/Cli run`, the start run
headless with each need's average every few ticks (decision 157). The states slice (decision
158): s1, states and levels: the `states:` section with `Stat` paths and level maps, each unit's
level kept by Loum's levels pass after the decay, `LevelChanged` events, `run`'s levels and
`--events` (decisions 159 to 163); a unit's first level from its starting value (decision 164);
s2, named traits: Loum's `traits:` section written flat, `include` in any block of words, the
expansion with its checks, `data.TraitTree` and the `traits` command (decisions 165 to 168);
s3, static modifiers: `modifiers:` in any block of words, each prefab's sums walked up the chain by
the stats system, the effective decay and limits, and the value as read (decisions 152, 153, 169
and 170); states renamed gauges and their levels zones, the section keyed by each stat's path
(decision 174); s4a, each zone written with its trait, `has` and `any` in the conditions' form,
a live unit's trait list and `run --unit` (decisions 176, 178 and 180); s4b, a zone's grants
taking effect the tick it's entered: each unit's own sums from its zones, set by the grants
service from the zones passes' marks, and the stats system's second pass (decisions 172, 173,
175 and 181); p1, Loum's worker pool splitting the stats, zones, decay and grants passes by rows,
`run --threads` (decisions 182 to 189); c1a, each zone lowered into a numbered `while` holding its
trait's grants, the zones pass become the threshold pass and the grants service the `while`
service (decisions 198, 199 and 201). The rest of this file
is the plan. The C# `Core/Core/Sim` and
`Loum.Authoring` are the starting point.

How the decision was reached (2026-10-26): four options were compared in
<https://claude.ai/artifact/8hHW3NAj2Zi4TUAYaUz2AA>: A, everything in C++; B, a C++ core with C#
gameplay; C, a C# sim on Flecs with C++ kernels; D, a C++ engine with scripted gameplay. C was
chosen because the team writes C#: it reuses the existing code and keeps C++ in a small,
well-bounded native library. Evidence, all with checksum `FE177CCBAF40B02D` after 1000 ticks:

- `Samples/FlecsTrial`: Flecs from C# (Flecs.NET), in Godot too.
- `Samples/CppTrial`: Flecs and EnTT in C++ on MSVC, Clang and GCC; Flecs chosen.
- `Samples/BindingTrial`: our own binding, a C++ kernel, MSVC/Clang/GCC native builds, Godot, and
  the performance measurements.

Next, in order (decisions 156 to 158): the states slice's s4, `while` grants and modifiers added
in play (decision 154), Pure.DI and ZLogger with Messy's first system (decisions 64 and 67); then
the language server (decision 81). To decide when
the code needs it: how condition and effect trees are stored; with the map layout, how a start gives each spawn
its own starting values (an owner, a position: the camp start, and the RTS's "player 2's town
hall at (40, 12)"), or a system places them at tick 1. Later, when the code needs them: the
avoidance and collision trial, and how mod files combine (with mods overriding our entries, decision 83). With shipping: how the shipped C# is protected, its assemblies being IL a
decompiler reads back with every name (NativeAOT, an obfuscator, or the engine's own export), and
crash reporting for what a replay can't reach (decision 366).
