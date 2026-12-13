# Looks

What an entry of the game's data shows on screen, a building's name, icon and scene say, is its **look**: a Godot
resource per entry, with a slot per thing it shows. The designer writes some slots in the data; the artist sets the
assets the data leaves out, in Godot's inspector. A node reads an entry's look by the entry's handle.

## Where a look comes from

```mermaid
flowchart TD
    data["The game's data<br/>each section's look_schema,<br/>each entry's look: values"]
    tool["Write looks<br/>the editor's tool,<br/>or the game's program"]
    classes["A class per section<br/>BuildingLook, UnitLook...<br/>and MessyLooks, the service"]
    tres["A .tres per entry<br/>Looks/buildings/warehouse.tres"]
    artist["The artist<br/>the asset slots, in the inspector"]
    looks["ILooks<br/>bound to MessyLooks"]
    node["A node<br/>Looks.Of(Buildings.Warehouse)"]

    data --> tool
    tool --> classes
    tool --> tres
    artist --> tres
    classes --> looks
    tres -->|"loaded when first asked for"| looks
    looks --> node
```

**Write looks** writes them, into `Messy/Presenter/Looks/`: in `Generated/`, a `[GlobalClass]` class per section and
per entry adding slots, and the service; under each section's folder, a `.tres` per entry, `<section>/<key>.tres`.
The editor runs it again after a build when the data changed, unless unticked in the Loum dock; commit what it writes
with the data, which a test checks. Never edit them by hand, but for the artist's slots: in the inspector, the data's
values show read-only, each with its source and an **Edit in YAML** button, and the asset slots the data leaves out
are the artist's, which a rewrite keeps. [Editor tools](editor-tools.md) says how the tool works.

## Read a look

A node takes the kit's [ILooks](xref:Loum.GodotKit.ILooks) by [`[Inject]`](services.md) and reads an entry's look by
its handle, through the typed `Of` of the game's generated looks: `Looks.Of(Buildings.Warehouse)` is a
[BuildingLook](xref:Messy.Presenter.Looks.BuildingLook).

[!code-csharp[](../Snippets/Kit/Looks.cs#Of)]

Each section's look is a class, a property a slot, typed by the slot's kind in the data:

| The data's kind | The property's type |
|---|---|
| `text` | `string` |
| `color` | `Color` |
| `number` | `float` |
| `texture` | `Texture2D` |
| `animation` | `SpriteFrames` |
| `prefab` | `PackedScene`, a scene instanced in the world |
| `sound` | the game's `SoundKey`, from the key's name the artist sets |

An entry adding slots of its own has a class deriving its section's (`GoblinShamanLook : UnitLook`), and `Of` gives
it typed as the section's. A slot renamed in the data stops the code that reads it from compiling. An asset slot the
artist hasn't set yet is null.

A look is loaded the first time it's asked for, and kept. A look missing, or of another class, is said once in
Godot's output and given empty: the game never stops on a look.

## Preload the looks behind a loading screen

[Preload](xref:Loum.GodotKit.ILooks.Preload*) loads a set of looks on Godot's loader threads, its progress reported,
so that a later `Of` gives each at once, finished or not. The generated service lists each section's looks.

[!code-csharp[](../Snippets/Kit/Looks.cs#Preload)]

## Messy's looks service: `MessyLooks`

`MessyLooks` (`Messy/Presenter/Looks/Generated/MessyLooks.g.cs`) is Messy's, written by Write looks, internal to the
game's assembly. It derives the kit's [LookService](xref:Loum.GodotKit.LookService), which loads a look's `.tres` from
its folder, `res://Messy/Presenter/Looks`, and is bound once in the composition:
`Bind<ILooks>().As(Lifetime.Singleton).To<MessyLooks>()`.

- **Each section's looks**, a list of their ids in the data's order, for `Preload`: `MessyLooks.Buildings`,
  `Factions`, `Families`, `Jobs`, `MapObjects`, `Terrains`, `Traits`, `Units`.
- **Each section's typed `Of`**, an extension of `ILooks` beside it (`MessyLooksExtensions`): `Of(EntryKey<BuildingEntry>)`
  gives a `BuildingLook`, `Of(EntryKey<UnitEntry>)` a `UnitLook`, and so on for every section with a look.

A test's or a mod's looks, built in memory, replace the binding, never the nodes.

Units' colors still come from the session's [Looks](xref:Loum.Presentation.SimSession.Looks), each template's look
colors read with [TryColor](xref:Loum.Presentation.ContentLooks.TryColor*); a job's look is its `JobLook(kind)` there.

## Design notes

- The look resources, a class per section and a `.tres` per entry, written by a command: decision 504,
  [#295](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/295), built in
  [#296](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/296); a look's slots in the data, decision 97.
- The data's values read-only in the inspector: decision 100.
- The artist's to-do, each asset slot set neither in the data nor in Godot, listed by `check`: decision 505,
  [#299](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/299).
- The engine-agnostic logic, tested with a fake loader: Loum's `LookStore`. A mod's or a test's looks: decision 107.
- Preloading for a loading screen: decision 480. The game's scripts loaded on the main thread first:
  [#240](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/240).
