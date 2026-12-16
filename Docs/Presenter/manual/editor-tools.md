# Editor tools

The kit's editor tools run in Godot's editor and write what the art says into the game's data: a map object's
footprint from its colliders, the looks' resources from the data, the sounds' keys from the banks. An artist or a
designer runs them from **Project > Tools > Loum**, or from the **Loum dock**, a row a tool: its button, what it does,
and what it said when it last ran, colored by how it went.

| Tool | What it writes | When it runs by itself |
|---|---|---|
| **Write footprints** | `Messy/Data/Generated/footprints.yaml`, each map object's shapes and the sub-tiles they block | a scene's footprint, when the scene is saved |
| **Write looks** | the looks' classes and `.tres` files, `MessyArmy/Looks/` ([Looks](looks.md)) | after a build, when the data changed |
| **Write sounds** | the sounds' keys, `MessyArmy/Audio/Generated/Sounds.g.cs` ([Audio](audio.md)) | when a bank is reimported |

The boxes at the dock's foot, each user's own editor settings, ticked unless unticked, turn the runs by themselves
off. Each tool says what it did in the Output panel and in the dock, which it brings to the front. Headless, a tool
runs by its name: `./godot --headless --path MessyArmy res://addons/loum_godot/Editor/EditorTools.tscn -- footprints`
(`looks`, `sounds`), exit code 0 when done.

## A map object's footprint

A tree or a boulder blocks the sub-tiles its trunk or its rock covers, and no more. Its footprint is drawn in its
scene, as the collision shapes of its `StaticBody2D`, and Write footprints writes it into the data, where the sim
reads it.

```mermaid
flowchart TD
    scene["The object's scene<br/>its StaticBody2D's<br/>CollisionShape2D and CollisionPolygon2D"]
    read["FootprintShapes<br/>each shape a ring of points,<br/>moved up to the scene's root"]
    convert["Isometric.ShapeVertex<br/>the map's pixels to<br/>whole milli-tiles from its origin"]
    program["The game's program<br/>footprints &lt;data folder&gt; -<br/>the shapes as JSON on its input"]
    data["Generated/footprints.yaml<br/>each object's shapes, and the rows<br/>of sub-tiles they block"]
    sim["The sim<br/>masks what the shapes cover<br/>wherever it places the object"]

    scene --> read --> convert --> program --> data
    data -->|"check and the bake read it"| sim
```

- **Draw it**: the scene's root is a [FootprintNode](xref:Loum.GodotKit.FootprintNode) (Messy's `MapObjectMarker`), and the scene is listed in
  `EditorGame.Footprinted`. Its box **Footprint From Colliders**, ticked unless unticked, says its footprint follows
  its colliders. The scene is instantiated without running its scripts, and its `StaticBody2D` nodes' collision
  children read: a rectangle gives its four corners, a polygon its ring, a convex polygon its points, a circle or a
  capsule 32 points; disabled shapes are left out. Each node's position, rotation, scale and skew are applied up to
  the scene's root (Loum's `Affine`, a quarter turn exact), the rings cut into outlines (`ShapeOutlines`), and each
  point turned into whole milli-tiles from the scene's origin, the point the object stands on.
- **See it**: in the editor, the node draws the sub-tiles its colliders block over the art, the object standing at a
  tile's centre, and warns when there's no collider ("this object blocks nothing"), a shape the tool refuses or that
  blocks nothing, a scene in no list, or a footprint out of date against the generated file; and, for an object the
  game's map places, that removing its footprint fails the build.
- **Save it**: saving the scene writes that one object's footprint, in the background, one save after another, a
  progress window blocking the editor while it takes more than 0.3 s (5 s at most). A scene with no collider writes
  `"shapes": []`, which removes its footprint. A failure is a warning in the Output panel, and the scene is saved
  anyway. **Write footprints** writes every listed object at once, all or nothing, and leaves unticked ones as they
  are.
- **Draw it within the rules**: the scene's root is where the game places the object, so its own position is never
  read, and a root turned, scaled or skewed is refused, since it would turn the art but not the footprint: turn or
  scale the shapes, or a node under the root, instead. A shape under a top-level node or a node that isn't 2D is
  refused, as is a `CollisionPolygon2D` built as segments. A circle or a capsule is a 32-sided polygon inside it: one
  that only just reaches a sub-tile's centre can miss it, by up to 0.5 % of its radius, so draw it a little larger.
- **The data's sub-tiles**: the rows are written for the data's `map: { sub_tiles }`, five for Messy. After a change
  of `sub_tiles`, run Write footprints again: it writes every object's rows again, and `check` refuses rows that aren't
  what the shapes give.

What reaches the data is whole numbers, the same on every machine: a circle's points come from a table of literals,
every other step is plain arithmetic on doubles, rounded once to the milli-tile. Only a node turned by an angle that
isn't a quarter turn goes through `Math.Sin` and `Math.Cos`, whose last bit a platform may round otherwise; that moves
a point only when it lies within about 1e-12 of half a milli-tile.

## Write looks

Write looks runs the game's program as `looks <data folder>` from the project's folder, within a minute, the bake's
lock held meanwhile, so a build started then compiles the classes it writes whole. A class it writes or removes is
compiled code: it says to build again. After it wrote, the editor reloads a look it has open. It runs again after a
build, the editor's start, each assembly reload and Play's build, when the data's YAML or the program changed since
it last wrote, unless unticked in the dock.

What it writes, never edited by hand but for the artist's slots:

- in `Generated/`, a `[GlobalClass]` class per section and per entry adding slots, each in a file named as its class
  (`BuildingLook.cs`, never a `.g.cs`: Godot finds a script's class by its file's name), and the service,
  `MessyLooks.g.cs`; a class per [block](looks.md#a-block-of-slots), named after its key (`BadgeLook`), and one per
  entry adding slots to a block (`GoblinShamanBadgeLook`);
- a `.tres` per entry, `<section>/<key>.tres`, in Godot's own text, so an artist's save and a rewrite give the same
  bytes: each value the data writes, with its source; each asset slot the data leaves out as the artist set it. A slot
  the data takes over is the data's; one it stops writing is the artist's again. Each block is a sub-resource of it,
  its id `<key>_<block>` in every rewrite (`goblin_badge`), with its own values and sources, the artist's slots in it
  kept the same way. An entry gone has its `.tres` removed, a class gone its file, and it says so. Only what it wrote
  is removed: an artist's own resource saved beside the looks is never touched.

It lists the artist's to-do, each asset slot set neither in the data nor in Godot. It's all or nothing: data with an
error, a slot C# or Godot would refuse (one named as a member every resource has, `free`, `script`), a `.tres` it
can't read, an asset of another kind than its slot, or a sound written in the data writes nothing, and says why.

**In the inspector**, a look's slots the data owns are Godot's own editors, read-only, each with its source under it,
"set in buildings.yaml:24", and an **Edit in YAML** button that opens that file at that line in Godot's external
editor (Editor Settings > Text Editor > External). Without one, the file is selected in the FileSystem dock and its
line said in the Output panel: Godot opens a text file in its own editor from there, but gives a plugin no way to open
one at a line. A data folder outside the project, as MessyArmy's `res://../Messy/Data`, has no place in the dock: the
Output panel says the file's full path and line instead. A slot the data leaves out keeps Godot's editor: the artist's.
A block shows folded under its slot, editable; unfolded, its own slots show the same way.

Inside it, for whoever changes it:

- `Editor/LooksTool.cs` runs the program; stopped at its limit, what it was writing beside the looks is deleted from
  `EditorGame.LooksFolder`. After it wrote, the plugin scans Godot's file system and stamps what it wrote from
  (`LookCommand.Stamp`: the data's YAML and the program) in the project's editor metadata, which a build's run
  compares.
- `Editor/LooksInspector.cs`, an `EditorInspectorPlugin` the plugin adds, handles a resource holding the data's
  sources. The editor a plugin makes for a property (`EditorInspector.InstantiatePropertyEditor`) is made by asking
  the plugins again, so it leaves that to Godot, or it would recurse until the editor crashes; and the inspector sets
  each editor's read-only state after its plugins, so it sets its own deferred. The external editor is given its
  arguments as Godot gives them for a script.
- `Editor/LookInspection.cs` holds what the smoke run checks of it as a game, a slot's source and the external
  editor's arguments; `Editor/InspectorCheck.cs` checks the inspector itself, in the real editor, headless.

## Write sounds

Write sounds reads the game's sounds, Messy's FMOD strings bank, and writes their keys, a key each, nested by
folder, with `All`. It writes only when the text changes, and says what it settled. The editor runs it when a bank is
reimported ([Audio](audio.md)).

## Write a tool of your own

A new tool follows Write footprints' pattern: what is the kit's is shared, what is the tool's is its own.

- **How it's loaded.** `plugin.cfg` enables `Editor/LoumEditorPlugin.cs`, an `EditorPlugin` (`[Tool]`, the whole
  file under `#if TOOLS`, so no export carries it). A tool is a `KitTool`, its name, a sentence saying what it does
  and how it runs, in the plugin's list, which makes it an item of Project > Tools > Loum and a row of the Loum dock
  (`Editor/ToolsDock.cs`), both added in `_EnterTree` and removed in `_ExitTree`; nothing in the editor's toolbar. An
  assembly reload calls neither: the menu and the dock stay as they were made, their handlers the plugin's methods by
  name, never a closure, which a reload can't restore, finding the tool by its name. So a tool added or renamed shows
  once the plugin is disabled and enabled again (Project Settings > Plugins). A tool's editor settings are boxes at the
  dock's foot. What follows the art by itself hooks the plugin's `SceneSaved` instead, as a footprint's save does,
  saying what it did in the Output panel only, never a dialog in the way of a save; what it runs outside the editor
  runs in the background, behind a modal progress window when it takes long enough to see.
- **How it finds the game.** [EditorGame](xref:Loum.GodotKit.Editor.EditorGame), an abstract `RefCounted` the game
  derives once, as a `[Tool]` script named in `MessyArmy/project.godot` under `loum/editor/game` (Messy's `MessyEditorGame.cs`).
  It gives the data folder, the game's program, the map's projection and the lists of elements a tool works on. No
  tool names a game: a tool needing more of the game adds an abstract member there.
- **How it writes into the data: a generated file of its own, never a hand-written one.** Through the game's program,
  never by itself: the tool hands it plain values on standard input, as JSON, and a Loum command
  ([FootprintCommand](xref:Loum.Presentation.FootprintCommand) for footprints) makes what the tool stands for and
  rewrites the tool's own file in the data folder it's given (`Generated/footprints.yaml`), whole: a header saying
  it's generated and not to be edited, the game's section for it (`footprints:`), its entries sorted by key, LF, no
  byte order mark, no time, so the same input writes the same bytes on every machine. It's written only when its text
  changes; entries the run wasn't given are kept; element names are keys, never paths. The data is read and merged but
  not checked, so the error the run is there to fix, a map object placed without a footprint, never stops it. A
  read-only file is refused; the new text is written beside the target (a symbolic link's target, so the link stays),
  with its mode, then moved over it, so a failure leaves the old file whole. A mod runs the same tool or command on its
  own folder, and a Unity tool or a script writes the same JSON and runs the same command.
- **Never the only way out.** A game's list of elements is compiled code, so a tool must never be the only way out of
  data that stops the build: the data is read without its checks, the headless runner and the game's program work
  whatever the data's state, and a new element is added in the order the designers' guide gives: entry, scene, list,
  build, write, then the generator places it.
- **Which program.** The one every build of the Godot project publishes for the language server, in the folder the
  build names in `artifacts/server/platform.txt`, run from the project's folder. Built from older sources, it says so
  first, and the plugin shows it as a warning.
- **How it runs headless.** `Editor/EditorTools.tscn` (`EditorToolRunner`, its code under `#if TOOLS`, so an export
  holds the scene but no code) runs a tool by its name after `--` and quits with its exit code. A new tool adds its
  name there.
- **How it runs the game's program.** `Editor/ToolProgram.cs`: a `ProgramRun`, the program, its folder, its
  arguments, what it's given on standard input, its limit, and how to delete what a run stopped at its limit was
  writing; made on the editor's thread, run on any.
- **How it's tested.** Everything engine-agnostic is in Loum and tested by `dotnet test`, the command with plain
  values as a Unity tool would call it. The Godot side, kept to reading nodes, is exercised by the headless run, run
  twice, the data's bytes the same the second time, and by the presenter's smoke run.

## How a footprint's save works

For a tool that follows the art by itself, as a footprint's save does:

- **The hook.** On `SceneSaved`, every scene the editor saves, the root's script is read from the scene's state first,
  so other scenes cost nothing. A scene whose root is a ticked `FootprintNode` is read from the file just saved, its
  element found in `EditorGame.Footprinted` by its path (none: a warning, nothing written), and that one element sent
  to the same command, which writes only what differs. An unticked scene is never written, by a save or by Write
  footprints; a scene whose root isn't the kit's node counts as ticked.
- **The preview.** `Editor/FootprintPreview.cs`, an internal child the node adds in the editor only, reads its shapes
  five times a second, draws the sub-tiles they block, and gives the node's warnings, the footprint out of date read
  from the generated file, so whatever wrote it, or failed to, counts. Polling rather than signals, so a collider
  moved, resized, added, removed or toggled shows whatever changed it.
- **One at a time.** What the save gives is read on the editor's thread at the save, and the program run on another
  (Loum's [DataWrites](xref:Loum.Presentation.DataWrites)): one at a time, in the order the saves came, so the last
  save's state wins, polled by the plugin's `_Process`, which says each in the Output panel and shows a modal progress
  window once one has run 0.3 s, until none is left. The program is stopped after 5 s (Write footprints', after a
  minute), and what it was writing beside the generated file deleted.
- **The bake waits.** While any write is queued, the editor holds Loum's [WriteLock](xref:Loum.Presentation.WriteLock)
  on `artifacts/data-writes.lock`, which the bake waits for, at most 5 s, before it reads the data: Godot runs Play's
  save and then its build in one call, so the build waits for the writes the save queued. Write footprints, the plugin
  leaving the tree and an assembly reload wait for them first, the editor's thread blocked meanwhile, 5 s at most each.

## Where the tools are tested

- **Footprints**: the command with plain points, as a Unity tool would call it
  (`Loum/Tests/Presentation/FootprintCommandTests.cs`); the writer, the shapes' rings and the conversion
  (`ShapeOutlinesTests.cs`). The smoke run checks the shapes the tool would write against those committed, and saves a
  scene through the save hook's code on a copy of the data.
- **Looks**: the command on a small data folder (`LookCommandTests.cs`, and with blocks `LookBlockTests.cs`, their
  generated files as snapshots), Godot's text
  format (`GodotLookFilesTests.cs`), the service's logic (`LookStoreTests.cs`); Messy's committed looks are what its
  data writes (`Messy/Tests/Data/LookWriteTests.cs`). The smoke run loads every building's look and instantiates its
  prefab, checks the inspector's sources and the external editor's arguments, and runs the program as the tool does on
  a copy of the looks, which must write nothing; the editor's `-- --inspect-looks` checks the inspector itself, on the
  first look holding a block when one does, then each of its blocks in turn.

## Design notes

- Write footprints, the shapes from the colliders: decision 437,
  [#143](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/143); a tool's generated file of its own, decision 441;
  the shapes and their rows at a tile's centre, decision 444; sub-tiles, decision 445.
- A footprint on save, the node's preview and warnings: decision 443,
  [#149](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/149); the writes one at a time and the bake's lock,
  decision 448.
- Write looks: decision 504, [#296](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/296); the inspector's
  read-only slots, decision 100; the program's stamp, decision 233; blocks, sub-resources of their own class, decision
  518, [#436](https://forgejo.nchomelab.ovh/Charivari/Messy/issues/436).
- Write sounds: decision 479.
