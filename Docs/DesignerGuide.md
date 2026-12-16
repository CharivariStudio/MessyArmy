# Writing Messy's game data: a guide for designers

Everything that makes Messy *Messy* (families, factions, units, buildings, resources, needs,
requests) is written as YAML data. You write it; the game reads it; a checker tells you what's
wrong before anyone launches the game.

This guide covers the basics. The full reference is the header of conventions,
`Messy/Data/conventions.yaml`: it lists every shape and trait with its meaning. Use this guide to
get going, and the header when you need the details.

---

## 1. Where the data lives

All game data is under **`Messy/Data/`**, one file per gameplay aspect (decision 70):

| File | Sections |
|---|---|
| `conventions.yaml` | none: the header of conventions, comments alone |
| `game.yaml` | `sim`, `start` |
| `map.yaml` | `map`, `terrains`, `map_objects` |
| `traits.yaml` | `traits`: the named traits, the needs and the traits they and the types grant |
| `units.yaml` | `families`, `factions`, `units` |
| `buildings.yaml` | `buildings` |
| `resources.yaml` | `categories`, `resources` |
| `requests.yaml` | `director`, `templates`, `requests` |
| `Generated/footprints.yaml` | `footprints`, written by a tool, never by hand (below) |

Design gaps that aren't settled yet are listed in `Messy/Data/GD.backlog.md`.

The game reads **every `.yaml` file in that folder** and merges them. So:

- you split files however helps you think: by gameplay aspect, not by section. A `food.yaml` can
  hold resources, buildings and requests about food, side by side;
- a section (`units:`, `buildings:`...) can appear in several files, its entries under `types:`
  in each; its own `traits:`, `shared:` and `look_schema:` blocks are written once, in one file,
  as `sim:` and `map:` are;
- **moving an entry from one file to another changes nothing**: not the game, not the saves;
- `is:` (see below) works across files.

The one rule: **an id is unique within its section, across all files**. Two `goblin` units in
two files is an error, and the message names both places. A unit and a faction can both be
called `goblin`, though: they're in different sections.

**The map** has a section of its own, written once, beside `sim:` and `start:`:

```yaml
map:
  size: 64              # tiles a side, 1 to 2048
  sub_tiles: 5          # where a map object blocks a tile, it's cut into 5 by 5 sub-tiles: 2, 4, 5 or 8
  turn_cut: 25          # a walker cuts a turn's corner from 25 % of the shorter leg back: 0 to 50
  turn_cut_most: 0.4    # but from 0.4 tiles back at most: 0 to 16
```

For now a throwaway generator gives each tile its terrain from the game's seed: out of 100 tiles,
60 `grass`, 25 `dirt`, 8 `water` and 7 `rock`. Then, out of 100 tiles any unit can stand on, it puts
a `tree` on 5 and a `boulder` on 1 (map objects, below), each standing anywhere on its tile, to the
thousandth of a tile, drawn from the seed too (decision 444). The same seed always makes the same map.
A save holds the map as it is, every tile's terrain and every map object where it stands (decision
449): a save or a hot reload keeps what was changed in play, and `size` and the generator only shape
a new game's map, never a saved one's. Removing a terrain a saved map still uses refuses that save
for a player; a dev load (`--dev`, a hot reload) gives those tiles the first terrain by key instead
and says how many.

`sub_tiles` is how finely a tile is cut where a map object stands on it (decision 445): 2, 4, 5 or
8 a side, so a sub-tile is a whole number of thousandths of a tile; anything else is an error.
Messy's is 5, which gives a tile a centre sub-tile, so a thin trunk standing at a tile's centre
blocks that one. Changing it changes every footprint's rows: run Write footprints again (below),
or `check` says the rows aren't what the shapes give.

`turn_cut` and `turn_cut_most` say how a walker turns (decisions 468 and 469). A unit's route is
straight lines between turns; at each turn, instead of pivoting on the corner, it cuts across it in a
few short straight pieces, each about a tick or two of walking: one for a turn up to 45°, two up to
90°, three past that. The cut starts `turn_cut` % of the shorter of the turn's two legs back from the
corner, along each of them, and never more than `turn_cut_most` tiles back. A cut is kept only where
every piece is clear of what the unit can't cross and walking it costs no more than the sharp turn,
so a unit never cuts across a pond or a dearer tile it was routed round: there the turn stays sharp.
Each cut is no dearer than its sharp turn, but a whole walk can still come out a little later: after
a cut the unit looks for its way afresh and may take another turn than the sharp walk would. Measured,
it is never more than about 3 % of a walk, and over a whole map cuts win or break even (decision 494).
Both are optional, 25 and 0.4 unless written; `turn_cut` is 0 to 50, so two turns' cuts along one leg
never cross, and either at 0 turns every corner sharp. They change how every walk goes: a save made
under other settings loads as one across a data edit, its walkers letting their cuts go and taking
new ones from their next turn. Each cut costs no more than its sharp turn, but the route asked on
from a cut's end can differ, so a few walks arrive a tick or a few later than with sharp turns;
most arrive sooner.
Those four terrain keys must be in `terrains:` (below), and `tree` and `boulder` in `map_objects:`
with a footprint in `footprints:`, or `check` says which is missing. The camp's own map
generator, with rules you write, replaces it later ("Map layout" in `GD.backlog.md`).

**Terrains** are what a tile can be. Each is an entry of `terrains:`, with what crossing it costs:

```yaml
terrains:
  look_schema: { name: text }
  types:
    grass: { look: { name: Grass }, cost: { walk: 1 } }
    dirt:  { look: { name: Dirt },  cost: { walk: 2 } }
    water: { look: { name: Water }, cost: {} }
    rock:  { look: { name: Rock },  cost: {} }
```

- `cost` gives a number for each **kind of movement** that can cross the terrain: a whole number
  from 1 to 255. `walk` is the kind of every unit that doesn't say another (`mobile`'s `moves`,
  below). You name the kinds: there's no list of them elsewhere.
- **A kind the terrain doesn't list can't cross it.** `cost: {}` is a terrain nothing crosses.
  For a swimmer, add `swim: 2` to `water` and to what else it crosses, and write `moves: swim`
  on the unit: nothing else changes.
- **The cost sets the route and the pace.** A unit takes the cheapest route, and walks at its
  speed divided by the cost of the tile under it: on `dirt`, costing 2, it goes half as fast, and
  changes pace at the tile's edge. Along rows and columns, and on one terrain, the cheapest route
  is exactly the fastest, and you see why units go round the dirt.
- A diagonal step counts the two tiles beside it too, for the route, and a unit never cuts a
  corner: it doesn't pass diagonally between a rock and anything. The walk prices only the two
  tiles the diagonal joins, so where the two beside it cost otherwise, the cheapest route is the
  fastest within a few ticks a step, not exactly.
- `check` warns about a kind no unit moves by (a typing mistake, usually), and refuses a unit
  whose kind no terrain lists: it could go nowhere.
- A terrain has no colour or image here: its look in the game comes from the engine, by its key.
  Up to 256 terrains.
- **`buildable: true`** lets a building stand on the terrain (decision 497): `grass` and `dirt` are,
  `water` and `rock` aren't. Left out, a terrain isn't buildable. A building is placed only where
  every tile its footprint covers is buildable (buildings, below). With no buildable terrain while a
  building is `constructible`, `check` warns once, at the first terrain by key: nothing could be built.

**Map objects** are what stands on the map: trees, boulders, bushes. A map object that blocks
units has a **footprint**: its **shapes**, drawn by the artist round the point it stands on, and
wherever it stands the parts of the tiles they cover that nobody walks through. Each tile is cut
into `sub_tiles` by `sub_tiles` **sub-tiles** (5 by 5 for Messy), and a sub-tile is blocked when a
shape covers its centre (at 8 a side, 62.5 milli-tiles into it, the milli-tile it lies in, where units
stand: decision 466). The footprint isn't written in the map object's entry: it's its entry in
`footprints:`, keyed by the map object's id, in a file of its own that the tool generates,
`Generated/footprints.yaml` (decisions 441 and 444):

```yaml
# Generated by Write footprints (decisions 437 and 441), from each map object's collision shapes: don't edit it.
footprints:
  types:
    boulder:
      shapes:                                    # each shape a list of rings, a ring a line of [x, y]
        - - [[-78, -234], [-60, -247], ...]      # thousandths of a tile from the point it stands on
      rows: [ ".....", "..x..", ".xxx.", "..x..", "....." ]   # what they block at a tile's centre
    wide_rock:
      shapes:
        - - [[-1100, -200], [950, -200], [950, 950], [-1100, 950]]
      from: [-1, 0]                              # the tile its rows start on; [0, 0] when not written
      rows:
        - ".........."
        - "..."
```

The shapes are what the game uses: the generator stands each object at its point, and what its
shapes cover there is blocked, so a tree near a tile's edge blocks sub-tiles of the next tile too.
The rows are only there for you to read in a diff: what the shapes block when the object stands at
a tile's centre.

- **You don't write a footprint: the artist draws it.** The source is the collision shape on the
  object's art in the engine, and the engine's tool turns it into these shapes and rows and writes the whole
  file, entries sorted by key, the same bytes on every machine (decision 437). Nothing writes into
  any file you write: edit the generated file by hand and the next run puts it back.
- **How an artist adds or changes one, in Godot** (#143): open the object's scene
  (`MessyArmy/Art/Objects/`, its key's scene in `ObjectScenes.cs`), drawn round its origin,
  the point the object stands on (where the game places it, to the thousandth of a tile), the root
  itself left unturned and unscaled. Under a `StaticBody2D` child
  (the placeholders call it `Footprint`), draw what it blocks as `CollisionShape2D` nodes (a
  rectangle, a circle, a capsule) or `CollisionPolygon2D` nodes, moved, turned and scaled as you
  like; several shapes are joined (decision 439), a disabled one is left out. While you draw, the
  sub-tiles they block are shown over the art, the object standing at a tile's centre.
  **Save the scene: its footprint is written** (#149, decision 443). The scene's root has a box,
  **Footprint From Colliders**, ticked unless you untick it; ticked, every save writes that object's
  entry in `Generated/footprints.yaml` when its shapes changed, and says so in the Output panel
  (`Footprint on save: ... written`, or `unchanged`); the write takes a moment after the save, and
  when it takes more than a few tenths of a second a "Writing footprints…" window holds the editor
  until it's done (5 s at most). Pressing Play straight after a save is fine: the build waits for the
  write. With every collider gone or disabled, the save
  removes its footprint (the shapes are the truth); if the generator places the object, the save
  says so, `check` then names it and the build fails until a collider is back. Unticked, nothing
  ever writes it, and the footprint written stays as it is. The root's node shows a warning (the
  yellow sign in the scene tree) when the object has no collider, when a collider can't be read or
  blocks nothing, when the scene is in no list of `ObjectScenes.cs` (nothing is written then), and
  when its **footprint is out of date**: what its colliders block isn't what
  `Generated/footprints.yaml` holds, read from the file, so it stays until a save or Write
  footprints writes it, whatever left it so (a save that couldn't write, a checkout). A save that
  couldn't write (the data couldn't be read, the game's program isn't built, the file is
  read-only) says why in the Output panel: the scene is saved all the same, only the footprint is
  left as it was. **Project > Tools > Loum > Write footprints**
  (or its button in the Loum dock) does every object at once, as a save
  would, leaving the unticked ones as they are: it rewrites `Generated/footprints.yaml` and says, in
  the Loum dock and in the Output panel, which objects it wrote, which were unchanged, which have no
  collider (their footprint removed) and which are unticked. It writes nothing if one shape can't be
  read, and never on Play. Commit the scene and the generated file together: the presenter's smoke
  run fails, naming the object, when a ticked scene's shapes and its footprint differ. From a
  terminal: `godot-mono --headless --path MessyArmy res://addons/loum_godot/Editor/EditorTools.tscn --
  footprints`.
- **A new map object the generator places, in this order**, so the button stays in reach: the
  editor's list of scenes is compiled code (`ObjectScenes.cs`), and while a map object the
  generator places has no footprint the data has an error and the Godot project doesn't build.
  1. Add its entry to `map_objects:`, its scene, and its line in `ObjectScenes.cs`.
  2. Build the project, and save its scene again (or run Write footprints): its footprint is
     written.
  3. Only then make the generator place it.
  If it's placed before it has a footprint, the headless command still works in any state, the
  project built or not: `godot-mono --headless --path MessyArmy res://addons/loum_godot/Editor/EditorTools.tscn
  -- footprints` once the editor's code was built once, or the game's program itself,
  `footprints <data folder> <shapes>`, which reads the data without its checks.
- **A mod** adding a map object ships its own `Generated/footprints.yaml` in its own folder, made
  by the same tool or the `footprints` command of the game's program pointed at that folder. A
  footprint for one of our map objects in a mod is an id of ours written again: an error, until
  overrides come.
- A footprint over several tiles writes `sub_tiles` characters a tile along a row and as many rows a
  tile, `from` saying which tile its first row and column are on, standing at a tile's centre:
  `[-1, 0]` is the tile before that one along x.
- An order onto a blocked sub-tile is moved to the nearest place the unit can reach, as an order
  onto rock is, never refused (decision 440). For now a tile with any blocked sub-tile is crossed
  by nobody, whole; units walking between a trunk and the tile's edge comes later (m5b).
- `check` refuses rows that aren't rows (a row of another length, a character other than `x` and
  `.`), rows or a `from` that aren't what the shapes block at a tile's centre at the map's
  `sub_tiles` (it says what they block), shapes blocking nothing there, a footprint whose key names
  no map object, and a map object the map's generator places without one, each at its file and
  line; and a `sub_tiles` other than 2, 4, 5 or 8, said at `map:`. At an even `sub_tiles` a tile's
  centre is the corner of four sub-tiles, their centres half a sub-tile off it along both axes, so
  a small shape round its origin can miss them all and is refused, though placed off the centre it
  would block one: draw it to cover a sub-tile's centre.

**Buildings** take whole tiles, which you write yourself in the data: their `footprint` trait, a grid
of tiles, beside the building's other traits (decisions 500 and 503). It isn't a map object's
footprint: no shapes, no sub-tiles, nothing generated.

```yaml
buildings:
  types:
    tavern:
      look: { name: "Tavern", description: "" }
      traits:
        footprint: { tiles: [ "###", "##." ] }
        constructible: { points: 600 }
```

- Each row is a line of tiles, `#` a tile the building covers and `.` one it leaves free: a free
  tile is no part of it, neither blocked nor checked for `buildable`, and a unit or a map object
  may stand there. Every row is as long as the first; the first row is the lowest y, as in a map
  object's rows.
- **Quote every row** (`"##."`): YAML reads a `#` after a space as a comment, so `[ ##, #. ]` doesn't
  read at all and `- ##` reads as an empty row (`check` says to quote it).
- The building stands on its **centre tile**, the one it's placed on, snapped to the map's grid.
  For an even size it's the lower of the two middles: in a grid 4 wide, the second column.
- At least one tile is covered, and a grid is at most 14 tiles each way, its free tiles counted.
- **A `constructible` building needs a `footprint`**: `check` refuses one without, at its `traits:`.
  A building placed already built (by the level) may have a footprint and no `constructible`.
- As a trait, it merges down the chain and through `include`: a section's `traits:` block can give
  every building the same grid, and a building writing its own replaces it.

---

## 2. The shape of an entry

Every entry lives in a section, under its `types:`, and has an id (its key). Here's a real
faction:

```yaml
factions:
  types:                                 # the section's entries
    orc:                                 # the id
      look:                              # what the player sees
        name: Orc
        description: ""
        color: "#8C3C3C"
      is: brute                          # orcs are brutes (a family)
      recruits: { orc: 3 }               # recruiting this faction brings 3 orc units
      traits:                            # what it does in the game
        on_die:
          - add: { stat: combatant.attack, flat: 1, scope: faction }
```

Beside `types:`, a section may write its `look_schema:` (section 4) and its own `traits:`, the
traits every one of its entries holds (below). Families and factions also have a `shared:`, a
type's own side (under "`shared`: a type's own side, and averages").

The four parts you'll see everywhere:

| Part     | What it means                                                       |
|----------|---------------------------------------------------------------------|
| `look`   | what the entry shows: name, description, icon, color...            |
| `is`     | what it inherits from: a unit `is` a faction, a faction `is` a family |
| `traits` | its behaviour: traits the game knows (`mobile`, `on_die`) and named traits (`include`) |
| other    | a few section-specific fields, like `recruits` on factions          |

Write the fields in this order (the header lists it for each section):

- family: `look`, `traits`
- faction: `look`, `is`, `recruits`, `traits`
- unit: `look`, `is`, `unlock_when` (only if it has one), `traits`

### `is`: the chain

`is` says "this is a kind of that". The orc unit `is` the orc faction, which `is` the brute
family. That's the **chain**: the entry itself plus everything it `is`, all the way up.

A unit sees its faction's traits, and the faction sees its family's. So the brute family's
`+10% attack` reaches every orc and every troll without being written twice:

```yaml
families:
  types:
    brute:
      look: { name: Brute, description: "", color: "#A05A3C" }
      traits:
        modifiers:
          - { stat: combatant.attack, percent: 10 }
```

A chain that loops back on itself (`a is b`, `b is a`) is an error.

### A section's own `traits`: traits for every entry

A `traits:` written beside a section's `types:` gives its traits to **every entry of the
section**, as if it sat just above each one in its chain:

```yaml
units:
  traits:                              # every unit
    builder: { rate: 20 }
    include: [ hygiene ]               # a need, a named trait (below)
  types:
    goblin:
      is: goblin
      traits:
        include: [ hunger ]            # the goblin has hunger and, from above, hygiene
        hygiene: { stats: { value: { decay: { amount: 2, every: 10s } } } }   # its own hygiene decay
        builder: { rate: 30 }          # its own rate: replaces the section's 20
```

- What an entry writes itself wins, field by field: tuning only a need's `decay` keeps the
  `start` the need gives (the rules are under "Named traits and `include`" below).
- The section's traits win over what the entry's `is` chain gives: a unit's section block comes
  before its faction's traits.
- Modifiers add up, as everywhere; a `while` written there holds on every entry of the section,
  and what it `include`s reaches every one of them.
- Its traits are checked where the section's entries are: a trait not allowed on factions isn't
  allowed in `factions: { traits: ... }` either.
- Named traits (`traits: { types: ... }`) have no such block: write the traits in each one, or
  in a trait they include.

The `traits` command shows these lines with their source, `all units`.

**`is` is the only way to share data.** YAML's own sharing tricks (anchors `&name`, aliases
`*name`, merges `<<:`) and tags (`!!str`) are refused, with an error pointing you to `is:`. That
way you can always see where a value comes from.

### `traits`: what an entry has

`traits` is a map of **traits**. Each is a piece of behaviour, with its own settings: one the
game knows from its code (`mobile`, `builder`), or a named trait written in the data (below):

```yaml
    traits:
      mobile: { speed: 2.5 }           # tiles per second
      builder: { rate: 20 }            # construction points per second
      include: [ hunger ]              # a named trait, here a need (below)
```

`placed` says the entity stands on the map: it has a place there, wherever the game puts it. It has
no fields, `placed: {}`, and it's written once in the `traits:` block of `units:` and of
`buildings:`, so every unit and every building has it; you don't write it on an entry. A trait
the game knows can need it: a unit that walks stands somewhere first.

`mobile` is the first trait the game runs (movement): a unit with it walks where the player sends
it, by the cheapest route, round what it can't cross, from where it stands (`placed`). It goes on
units only.

- `speed` is in tiles per second on a terrain costing 1; on a terrain costing more, it's divided
  by the cost.
- `moves` is how it moves, a kind of movement the terrains list in their `cost` (above):
  `mobile: { speed: 2.5, moves: walk }`. Leave it out for `walk`.
- `body` is how much room it takes, one of the bodies in `bodies:` (below):
  `mobile: { speed: 1.5, body: large }`. Leave it out and the unit is a point, as before: it passes
  anywhere its kind of movement crosses, a hair's breadth from a tree.
- A point it can't stand on (water, for a walker) sends it to the nearest tile it can; a point no
  route leads to is refused, and the unit goes on with what it was doing.
- A route is pulled straight where the line costs no more than its turns: across open ground a
  unit walks the straight line to the point; round a pond or across a change of terrain it keeps
  the route's turns, and it never cuts past a rock's corner.

Where the units start is the game's: on tiles every kind of movement in use can cross, near the
map's centre, one a tile, with room there for every body in use.

**Bodies** (`bodies:` in `units.yaml`) are the sizes units come in, each a disc on the ground
with a `radius` in tiles, from 0 to 0.5:

```yaml
bodies:
  types:
    small: { radius: 0.2 }   # goblins, skeletons
    large: { radius: 0.4 }   # orcs, trolls
```

These are Messy's own, placeholders until they're tuned: skeletons and goblins `small`, orcs and
trolls `large`, so Messy's walkers use two sets of routes, `walk with large` and `walk with small`.

- **A body keeps the unit clear.** Its centre stays at least the radius from every tile it can't
  cross (water, rock) and from the map's edge, and more than the radius from every tree's and
  boulder's shape. A small unit threads between two trees a large one goes round. A body of 0.5
  still fits a corridor one tile wide, its centre on the corridor's middle line: that's why 0.5 is
  the most. Units move in whole milli-tiles, so a walking unit can end up a hair inside its radius,
  a few thousandths of a tile at most and nothing you'll see. It always walks out again.
- **An order onto a point the body has no room at** (a click right beside water, or next to a
  tree) sends the unit to the nearest place with room, as a click on water sends a walker to the
  nearest tile it can cross. When the map changes under it (a wall built beside it), or a body is
  made bigger in the data and a save is loaded, a unit left without room is moved there too.
- **Each body is one more set of routes.** The game keeps the map's routes for each pair of a
  kind of movement and a body the units use: walkers as points, walkers with `large`, swimmers
  with `small`, and so on, 16 pairs at most. `check` lists them ("3 kinds of movement for
  routes: walk (point), walk with large, walk with small.") and refuses more than 16. A few
  bodies for many unit types, then: retuning `large` for every big unit is one number.
- A body unknown to `bodies:` (a typing mistake) is a warning, which a release build refuses;
  while you test, the unit walks as a point. A radius above 0.5 or below 0 is an error.
- The terrains don't change: a body walks at its kind of movement's costs.
- The routes of a body are the default search's alone: `--search jpsw`, kept to compare routes,
  refuses units with a body. To compare on Messy's data anyway, run it on a copy whose units are
  points, which `dotnet run --project Messy/Cli -- points Messy/Data artifacts/data-points` writes.

A host has at most one of each trait. Keys starting with `on_` (`on_enter_starving`, `on_die`)
are hooks: a list of effects that run when the event happens (see "Hooks and effects" below).
Never write a bare `on:` key: YAML reads it as `true`.

**A block inside a trait** groups some of its fields under a key of their own, as `requires` does
in `constructible: { points: 1000, requires: { families: { mage: 2 }, resources: { wood: 10 } } }`.
A block is written like a trait's value, and can hold another block. What it takes, completion
offers inside it, and hovering a key there says what it is.

- **It merges field by field**, as a trait's own fields do. If a section's `traits:` block writes
  `requires: { resources: { wood: 5 } }` and a building writes `requires: { families: { mage: 2 } }`,
  that building needs both the mages and the wood. A field written again lower wins for that field
  alone, and a map inside a block (`resources`) merges name by name: `{ wood: 5 }` above and
  `{ stone: 2 }` lower give `{ wood: 5, stone: 2 }`.
- **A field a block must have** is needed only where the block is written, and may come from any
  level of the chain; `check` names the field and the block (`works.needs needs points`) when no
  level writes it. In a list of lines (`modifiers`), each line's block is whole as written.
- **A key the game has no code for yet** is listed under "Not implemented yet" by its path,
  `constructible.requires.familes`, with "did you mean" when it's close to one.

**A quota** counts units by entry of one section, with `any` for units of any entry on top of them:
`{ mage: 2, any: 3 }` is five units, two of them mages. Hovering a field says when it's a quota
("ids in `families`, each with a count of units, and `any`..."); a building site's crew will be one.

- **A number alone is `any`**: `workers: 2` is `{ any: 2 }`, two units of any kind.
- **Each unit counts toward the entry its `is` chain reaches**, a goblin mage toward `mage`. The
  named entries take their units first; `any` takes the rest: a third mage when two are asked for,
  and a unit whose chain reaches no entry of that section.
- **A unit fills one place, its own entry's or one it inherits from in that section**: where a
  `veteran` is a `grunt`, a veteran fills a grunt's place, so two veterans and a grunt fill
  `{ grunt: 2, veteran: 1 }`. If any sharing of the units fills every place, the game finds it.
- **It merges key by key** down the chain, as an id map does, `any` one more key. A family writing
  `{ mage: 2, any: 3 }` and a unit writing `{ brute: 1 }` give that unit
  `{ mage: 2, brute: 1, any: 3 }`; a unit writing `{ any: 5 }` gets `{ mage: 2, any: 5 }`. Two
  included traits both writing a quota are an error, as for an id map: write it in the level itself.
- Each count is checked against the field's bounds, `any`'s too. A key naming no entry is a
  warning, that key left out.
- **`any` is the quota's own word**: no entry of a section a quota counts may be keyed `any`, and
  `check` says so at its key. Completion offers `any` beside the section's ids.

### Named traits and `include`

A bundle of traits you use in several places is a **named trait**, written once in the `traits:`
section, its traits directly under its name, with a `look` like any entry:

```yaml
traits:
  look_schema: { name: text }
  types:
    hunger:
      look: { name: Hunger }
      stats:
        value: { start: 100, max: 100 }  # its stat, `hunger.value` (below)
    big_appetite:
      look: { name: Big appetite }
      include: [ hunger ]
      hunger: { stats: { value: { start: 80, decay: { amount: 1, every: 2s } } } }   # tunes it
    glutton:
      look: { name: Glutton }
      include: [ big_appetite ]          # a trait can be made of other traits
```

Any `traits:` block, or a trait, lists the named traits it takes with `include`, and **tunes** one
it has by writing its name as a key:

```yaml
units:
  types:
    grunt:
      is: orc
      traits:
        include: [ glutton ]
        hunger: { stats: { value: { start: 50 } } }   # its own start wins; big_appetite's decay still counts
```

The rules, all checked by `check` at their line:
- **`include` adds, a key tunes.** A key with a named trait's name writes over the trait, field
  by field, and only where the level has the trait: through its own `include` or a level above's
  (its `is` chain, its section's block). A tune of a trait the level doesn't have is a warning,
  and it's left out, so a tune never adds a trait by surprise: include it, or tune it where it's
  included. A tune writes a stat's fields under the trait's `stats:`; a stat's `zones` and
  `margin` stay where the trait declares it.
- **Field by field.** What the entry writes itself wins over what it includes, one field at a time:
  writing hunger's `start` keeps the `decay` big_appetite gives. The same goes down the `is`
  chain and from the section's block: a unit tuning only a need's `decay` keeps the `start` its
  faction or the need gives.
- **A rate is one value.** `decay: { amount, every }` is written whole: a rate written lower
  replaces the rate above, never just its `amount`.
- **A map keyed by ids or names adds up.** `slots: { relic: 1 }` above and `slots: { equipment: 3 }`
  below hold both; a key written lower replaces that key's number (write `0` to take one away).
- **Every value ends up whole.** A required field (a stat's `start`) can come from any level, but
  if no level of an entry's chain writes it, that's an error at the nearest place writing the
  value, said once. It's checked on each entry holding the value: a named trait nothing includes
  isn't checked until something does.
- Two included traits writing the same field (`hunger.stats.value.start`) is an error: write that field
  in the entry itself. One writing `start` and the other `decay` is fine: they add up. A trait that
  tunes what the other brings wins, though: `include: [ hunger, glutton ]`, glutton including
  hunger and tuning it, takes glutton's values, as its more specific version, even with hunger
  carried in a bundle (`include: [ needs, glutton ]`).
- An include can't come back to its own trait, and a trait a named trait brings must be allowed
  where it lands (`mobile` can't reach a faction through a trait).
- No trait is named `include`, `look`, `modifiers` or `while`, and no named trait is named like a
  trait the game knows or one of these: a level tunes a trait by its name.

To see what an entry ends up with, and where each trait comes from:
`dotnet run --project Messy/Cli -- traits Messy/Data units.grunt`. Each field is a line of its
own, with its source (its own, a named trait, its section's block, or an entry up its `is`
chain), and a field something nearer the unit writes again is marked `replaced`. Values read as
you write them: `hunger.stats.value.start: 50`, a threshold `at_least: 90`, a modifier
`modifiers: { stat: happiness.value, flat: 5 }`, one line each as written (a stat is a plain
number, decision 284), a speed with its unit, `mobile.speed: 2.5 tiles/s`. A rate
shows what you wrote, then the same per second so two rates compare at a glance:
`hunger.stats.value.decay: 0.5 every 5 s (0.1/s)`. Its time reads in minutes when it's a whole number
of them, so `every: 60s` shows as `every 1 m`.

### `modifiers`: changing a stat

Any block of traits, an entry's `traits:` or a named trait, can list `modifiers`. Each changes one
stat, by a `flat` amount or a `percent`:

```yaml
    traits:
      modifiers:
        - { stat: happiness.value, flat: -20 }      # happiness reads 20 lower
        - { stat: hunger.value.decay, percent: 50 } # hunger falls 50 % faster
        - { stat: hunger.value.max, flat: -10 }     # the hunger bar tops out 10 lower
```

- `stat` names a stat by its trait and its name, `hunger.value`. On its own it changes the **value as read**: the
  stored value isn't touched, so when the modifier goes, the value is exactly where it was. Add
  `.decay` to change how fast it falls, `.min` or `.max` to move a limit (within the stat's own
  bounds, unless it says `fixed: false`, below).
- `flat` is in the stat's own numbers: `flat: -10` is 10 points, whatever the stat's range (on a
  bar stretched to 150 it's still 10 points, not 10 % of it). Use `percent` for a share:
  `percent: -10` is 10 % of the current value.
- Modifiers add up, from the unit itself, its faction, its family and every trait included,
  each trait counted once: `value = (base + all flats) × (100 + all percents) / 100`, the
  percents never below -100.
- A stat its trait doesn't declare (`hunger.vlaue`, or `hunger` alone) doesn't bind: a warning
  with the stats the trait declares, the modifier left out (section 6). A trait the data doesn't
  have yet (`awareness.value`) is listed by `check` as not implemented yet, and does nothing. A
  trait the game knows from its code declares no stat: `mobile.speed` is an error.
- `modifiers` is a trait like any other, written as a list of lines that add up (decisions 317
  and 318): writing both `flat` and `percent`, or neither, is an error, and a key a modifier
  doesn't have yet (`scale: 2`) is listed as not implemented yet, as in any trait.

### A trait's stats, and their zones

A named trait declares its **stats** under `stats:`, each with a name: a number each unit holding
the trait has, starting somewhere and moving in play. A need has one, `value` (`hunger.value`);
`combatant` has `attack` (`combatant.attack`). A stat's **zones** split it into named ranges, so
the game knows a unit is starving rather than at 14 hunger. Each zone is a **trait**, written in
the zone: what the player sees (`look`) and what the zone does (its traits), beside where it starts
(`from`):

```yaml
traits:
  types:
    hunger:
      look: { name: Hunger, description: "" }
      stats:
        value:
          start: 100                   # where it starts
          max: 100                     # its bounds; its decay here or in a tune
          margin: 2                    # back down only 2 below a zone's bound, so no flicker
          zones:
            starving:
              from: 0                  # where the zone starts
              look: { name: Starving, description: "" }
              modifiers: [ { stat: happiness.value, flat: -20 } ]   # while starving
            hungry:
              from: 20
              look: { name: Hungry, description: "" }
              modifiers: [ { stat: happiness.value, flat: -5 } ]
            fed: { from: 50, look: { name: Fed, description: "" } }
```

- **A stat** holds `start` (required, from any level), `min` (0 unless written), `max` (no top
  unless written), `decay` (a rate it loses; none unless written) and `fixed`. A stat is a plain
  number with at most two decimals. Its bounds are **fixed**: modifiers on `.min` and `.max` move
  its limits only within them, so a need never goes past 0 or 100; `fixed: false` lets them move
  freely (a mana pool an item raises). A `start` outside the bounds, or a `min` above the `max`,
  is an error on what each unit ends up with.
- A stat is named by its trait and its own name, `hunger.value`; a stat's name is snake_case,
  never its trait's (the developers name it in code as `Stats.Hunger.Value`).
- A unit has a trait's stats when it has the trait; a level tunes one as any trait,
  `hunger: { stats: { value: { decay: { amount: 1, every: 5s } } } }`. `stats:` is written in a
  named trait, or in a tune, nowhere else for now.
- **A trait a `while` grants brings its stats** (`berserk`'s `rage`): each time the trait comes,
  its stats start over from their `start`; when it goes, they go with it, and the unit leaves
  their zones (their zones' traits and modifiers going too). A unit holding the trait from its
  data holds them as any stat.
- A unit is always in exactly one zone of a stat it holds: each runs from its `from` to the
  next one's. The first starts at the stat's `min`, and each starts above the one before. Only a
  named trait's stats have zones, written where the trait declares them: a tune writes the
  stat's other fields.
- A unit goes up a zone as soon as it reaches the bound, and back down only `margin` below it, so
  a value sitting at a bound doesn't flicker. The margin must be narrower than every zone.
- A unit in a zone **has its trait**: the trait shows in its list, and its traits apply from the
  tick it enters the zone until it leaves it. A zone's trait holds `modifiers` for now (and `include` of named traits that
  do); other traits can't come and go in play yet. It follows `traits`' `look_schema`.
- A zone is a trait like any other, so a condition reads it with `has:` (`{ has: starving }`),
  and its name can't also be a named trait's. A zone's trait can't be included anywhere else:
  a unit has it only while in the zone.
- `dotnet run --project Messy/Cli -- run Messy/Data --unit 1` shows unit 1's traits at the end of
  the run, the zone traits it holds among them.
- `run Messy/Data --explorer` lets you watch the world while it runs: open
  https://www.flecs.dev/explorer, connect it to `localhost:27750`, and click through the units,
  their stats (`stats::hunger::value`), their traits by name and each faction's state
  (`factions::goblin::companion`). Its statistics show how many ticks a second the run keeps up
  and how long each tick takes; add `--stats-clock sim` for its graphs to count game time
  instead of real time. It only looks: nothing you do there changes the run. Ctrl+C ends
  it.

### `while`: traits held while a condition is true

A `while` gives traits for as long as a condition holds, then takes them back. Write it in an
entry's `traits` or in a named trait:

```yaml
families:
  types:
    brute:
      traits:
        while:
          - when: { has: furious }              # the condition
            grants: { include: [berserk] }      # what's held while it's true
factions:
  types:
    skeleton:
      traits:
        while:
          - when: { has: furious, scope: faction }   # read on the unit's faction (its average)
            grants: { include: [fear] }              # held by the unit itself (scope: self, the default)
    goblin_market_like:
      traits:
        while:
          - when: { has: happy, scope: faction }
            grants:                                  # several blocks, each with its receiver
              - { scope: faction, modifiers: [ { stat: builder.rate, percent: 10 } ] }
              - { include: [busy] }
```

- **The condition** (`when`) is one of:
  - `{ has: starving }`: the subject has that trait (a zone, a named trait, a granted one);
    `{ has: [a, b] }` is true if it has any of them.
  - `{ is: factions.goblin }`: that entry is in the subject's chain. Always name an entry with
    its section: `units.troll`, `factions.orc`, `families.brute` (a bare `goblin` could be the
    faction or the unit).
  - `{ min: hungry, max: fed }`: the subject is in that range of one stat's zones (either bound
    can go).
  - `{ stat: hunger.value, below: 20 }` or `{ stat: joy.value, at_least: 80 }`: the stat's value
    against a bound, in its own numbers. `below` leaves the bound out, `at_least` keeps it.
    Add `margin: 2` so it doesn't flicker: `below 20, margin 2` turns on under 20 and off at 22.
  - `{ not: Condition }`, `{ any: [Condition, ...] }`, and a list `[Condition, ...]`, true when
    all are. They nest.
- **`scope`** says whose traits a condition reads, and, in a grants block, who holds that block:
  `self` (the default), `type` (its unit type), `faction`, `family`, or one template named with
  its section, `factions.goblin`. A scope on a condition reaches every condition inside it; the
  nearest one wins. On a faction or a family, a zone reads the average its level declares
  (`shared`, below).
- **`grants`** is one block, or a list of blocks to give several receivers the same condition.
  A `while` written in a family's or a faction's `traits:` is held by each unit below it; one in
  its `shared:` is held once by the type, its grants passing down (`shared`, below).
- **A grants block** holds what can come and go in play: `modifiers`, and named traits with `include`
  (themselves holding only that, and stats they declare, given to the subject). Other traits
  the game knows, zones' traits, a trait tuning another's stat and a `while` directly in `grants` are refused;
  put a `while` in a named trait and include that trait.
- **No loops.** A trait can't come back to itself through `while`s, counting what conditions
  read: `{ not: { has: focus } }` granting `focus` would switch every tick, and A granting B
  while B grants A would never let go once started. The check refuses it and says where. To keep
  a state going, write its cause: `while furious`, the zone's margin keeping it from flickering.
- **Chains settle at once, 8 steps at most.** A grant another `while` reads takes effect the same
  tick (serene grants `a`, `a` grants `focus`: both on the tick the unit is serene). A chain of
  more than 8 `while`s is refused: shorten it.
- **A trait counts once.** Held through its unit type, a zone and two `while`s, `focus` gives its
  bonus once and shows once, with its sources. A grants block's own `modifiers` (with no named
  trait) count once for each `while` that holds.
- **A `while` can't flicker through its own stat.** If its grants push the stat it reads back
  out of its condition by more than the margin (`{ stat: joy.value, at_least: 90, margin: 2 }`
  granting joy −5), it would switch every tick: the check refuses it with the numbers. Widen the
  margin or change the grant. Decay modifiers are fine (a slow loop is a design).
- **A threshold on a unit without its stat is false** (its `not` true). A family's
  `{ stat: joy.value, ... }` covers any unit type below it; but if no unit below has the stat,
  the sim refuses it when it starts: it could never be true.
- **A stat a `while` grants is read where its trait is sure.** A threshold on `berserk.rage`
  reads it under `has: berserk` in the same condition (`[ { has: berserk }, { stat:
  berserk.rage, below: 20 } ]`), in berserk's own block, or where the level includes berserk.
  Anywhere else that `while` is left out, with a warning at the threshold.
- **A scope reads that template, the same tick.** `{ has: furious, scope: faction }` reads the
  unit's faction: what it has (its traits, its family's, what it holds through `shared`) and the
  zone of its average (`shared`, below).
  When the faction's average changes zone, its units' `while`s follow on that tick. A faction's
  average zone is the faction's own: a unit's `{ has: furious }` is still its own mood.
- **A scope a unit doesn't have is false** (its `not` true): a family's `while` reading
  `scope: faction` on a unit type with no faction. If no unit below has that level, the sim
  refuses it when it starts: it could never be true.
- **A threshold at a scope reads that template's value.** `{ stat: happiness.value, below: 20,
  scope: faction }` reads the unit's faction: its own `happiness` if it has one (`shared`,
  below), else its average, for a stat with zones. If no level gives that faction a value of the
  stat, the `while` is left out, with a warning.
- Not in the sim yet, read and checked: grants to another receiver (`grants: { scope: faction }`,
  with buildings): those `while`s never hold. A unit's trait list (`run --unit`) shows each
  `while` that holds, what it gives and where it's written; `run --template factions.skeleton`
  shows a faction's, with its averages' zones.

### `shared`: a type's own side, and averages

A family or a faction is more than its units: it has a side of its own, one for the whole type,
written in `shared:`. It holds **averages** (the faction's mood as a whole, which a `while` reads
with `scope: faction`), **traits the type holds once for all its units**: `include`, `while`
and `modifiers`, as `traits:` has them, and **its own stats** (below). Here's `units.yaml`'s average:

```yaml
families:
  shared:                         # each family's own side, one for the family
    average: [ happiness.value ]  # every family, faction and unit type averages its happiness
  types:
    brute:
      ...
```

- **Where it goes.** Beside `types:`, it's every type's of the section, as a section's own
  `traits:` is. In one entry, it comes after its `traits:` and is that type's alone:

  ```yaml
  factions:
    types:
      orc:
        is: brute
        traits: {}
        shared:
          average: [ { stat: happiness.value, by: units } ]   # orc counts every orc once
  ```

  Families and factions have a shared side; units don't (a unit has nothing below it). A
  `shared:` in a section without one is an error.
- **`average`** is a list of stats, each named by its trait and its name: `happiness.value`.
  The type's average is made of its units' values as read (modifiers included) and split by the
  stat's zones, so the type is in a zone too: the orcs are `furious` on average.
- **One line reaches every type below it.** Written on the families, it gives every family,
  every faction and every unit type its average; nothing above it gets one. A type below may
  write its own line to count differently.
- **`by` says how the units count.**
  - `by: templates`, the default (`happiness.value` alone means it): each type just below counts
    once. A unit type averages its units, a faction its unit types, a family its factions. Each
    faction has one voice in its family, whatever its size.
  - `by: units`: every unit below counts once.

  Say the brutes are two factions, each with one unit type: 1 orc at 20 happiness, and 3 trolls
  at 80.

  | `by`        | the brutes' average                |
  |-------------|------------------------------------|
  | `templates` | (20 + 80) / 2 = **50**             |
  | `units`     | (20 + 80 + 80 + 80) / 4 = **65**   |

  `by` counts only on the level whose line writes it: the types below that the line reaches
  count by templates, unless they write their own. Both are there to try: `units.yaml`'s happiness
  line counts by templates, the line commented out under it by units; swap them and `run` again.
  To see a difference, the factions must differ in size and in happiness.
- **A type with no living unit has no average** and no zone: the level above skips it, and `run`
  shows `no units`.
- **Read it with a scope.** `{ has: furious, scope: faction }` reads the zone of the unit's
  faction's average. If no level gives that faction an average of `furious`'s stat, the condition
  could never be true: the `while` is left out, with a warning (section 6).
- **Only a stat with zones, for now.** An average of a stat with no zones (`combatant.attack`)
  is listed as not implemented yet: nothing could read it yet.
- **An average goes in `shared`, never in `traits`.** A `traits:` block is held by units, which
  have nothing below them to average: an `average` there is a warning, left out. Write it in a
  type's `shared`.
- **What `shared` holds passes down** (see "One copy for the whole type" below).
- `run` shows a column per average of the factions it plays and their families, and of the
  template you name with `--template`, with its value and zone; `--events` prints their zone
  changes.

**One copy for the whole type.** A trait in `traits:` is each unit's own copy. In `shared:` it's
one copy the type holds, and every unit below points to it: the game works it out once for the
whole faction. `units.yaml`'s skeletons:

```yaml
factions:
  types:
    skeleton:
      shared:                        # the faction's own side, one for all its skeletons
        while:
          - when: { has: furious }   # the whole faction furious on average
            grants: { include: [fear] }   # held once by the faction, every skeleton pointing to it
```

While the skeletons are furious on average, the faction holds `fear`, and every skeleton has it
(`has: fear` is true on each, and at `scope: faction`): each one's joy drains faster.

- **`include`, `while`, `modifiers`** work in `shared` as in `traits:`. A `while` in `shared`
  reads the type's own side: `has: furious` without a scope is the faction's average's zone,
  `scope: family` its family's. Its grants go to the type, so they pass down too.
- **When it's the same as `traits:`, and when it isn't.** Say `riot` gives each unit -10
  happiness, and has a `while` on `has: starving`:

  | `riot`'s part | in `traits:` (each unit's copy) | in `shared:` (the type's one copy) |
  |---|---|---|
  | its modifiers on a unit's stat | every unit -10 | every unit -10: the same, worked out once |
  | a condition with a scope (`scope: faction`) | each unit reads the faction | the type reads it once: the same |
  | a `while` reading a zone (`has: starving`) | each unit's own hunger | the faction's hunger average: a group's starving, and with no `average` of hunger it's left out, with a warning |
  | its own stats (`morale`) | one per unit | one for the type, its own (below) |
  | a hook (`on_enter_...`) | fires per unit, on its own zone | fires once for the type, on the type's zone |

  So `shared` is the faster way when a part doesn't depend on each unit (the first two rows), and
  the group's version when it does: write a trait in `traits:` for each unit to react on its own.
- **A trait counts once.** A unit holding `fear` both as its own and through its faction gets its
  bonus once.
- **A modifier in `shared`** moves every unit's stat below: `shared: { modifiers: [ { stat:
  happiness.value, flat: 5 } ] }` gives every goblin +5, their average rising with them. On a stat
  the type has as its own, it moves the type's instead (below). One on a stat neither the type nor
  a unit below holds is left out, with a warning.
- **Not in the game yet, in `shared`:** a `while` granting to another `scope`:
  read and checked, never holding; a trait the game says acts on each unit only, inside a trait
  you include in `shared` (`needs`): a warning, the include left out (include it in `traits:`);
  another trait the game hasn't said yet: listed as not implemented.
- `traits factions.skeleton` shows a faction's `shared` blocks (`shared`), and a unit type's
  shows those of the levels above it (`skeleton (factions) shared`). `run --unit 1` and
  `--template` show what a type's `while`s grant, `held by skeleton (factions)`.

**A type's own stats.** A trait that declares a stat, included in `shared`, gives the type that
stat, one for the whole faction: the faction's morale, not an average of its units'. It works as a
unit's stat does: its start, decay, limits and zones, modifiers moving it. Side by side:

```yaml
factions:
  types:
    orc:
      is: brute
      traits: {}
      shared:
        include: [ morale ]                              # orc has a morale of its own
        morale: { stats: { value: { start: 60 } } }      # tuned here: orc's starts at 60
        modifiers: [ { stat: morale.value, flat: 5 } ]   # moves orc's morale, no grunt's
        while:
          - when: { has: low }                           # orc's own morale is low
            grants: { include: [ rally ] }               # held by orc: rally lifts orc's morale
units:
  types:
    grunt:
      is: orc
      traits:
        include: [ morale ]                              # and each grunt its own
        while:
          - when: { stat: morale.value, below: 40, scope: faction }   # orc's value
            grants: { include: [ panic ] }
          - when: { has: low, scope: faction }           # orc's zone
            grants: { include: [ gloom ] }
```

| `morale` | in a grunt's `traits:` | in orc's `shared:` |
|---|---|---|
| who has it | each grunt, its own value | orc, one value |
| a tune (`morale: { stats: ... }`) | each grunt's start | orc's start |
| a modifier on `morale.value` beside it | each grunt's | orc's only |
| `has: low` | the grunt's own zone | in a `shared` `while`: orc's zone; from a grunt, with `scope: faction` |
| the level above's average | counts the grunts | counts orc's own value |

- **It replaces the type's average of that stat.** orc has its own morale, so it has no average
  of morale; the family above, counting by templates, counts orc's own value as its part, as it
  counts another faction's average (by units, it counts the units).
- **`shared` lines on a stat the type owns stay with the type.** orc's +5 never reaches a
  grunt's morale, nor a family's `shared` line on morale: it moves orc's, the first level that
  owns it. A faction that doesn't own morale passes the family's line down to its units, as before.
- **A trait gained by a `shared` `while`** that declares a stat gives the type that stat while
  it's held, from its start each time.
- **Its tune goes with its include.** A tune in `shared` of a trait the block doesn't include is
  left out, with a warning: include the trait there.
- `traits factions.orc` lists `own stat: morale.value`, and marks `replaced` what doesn't act
  where it's shown: the average orc's own replaces; in a grunt's list, orc's tune and orc's
  modifiers on morale. `run --template factions.orc` shows its value and zone (`own
  morale.value, 66`).

### `jobs:` what a unit is set to do

A **job** is what a unit is set to do: build that site, later work at that lumberyard, see to its
hunger (decisions 512 and 513). Jobs sit on **layers**, which `jobs:` lists top first: Messy's are
`need` above `task`. A unit holds at most one job on each layer, and does the highest one it holds;
the ones under it wait, paused, still holding what they grant, and carry on once the one above
ends. A new order replaces the job on its own layer only: a new `build` replaces the old task while
the unit's meal stays above it. A move is a job too, `move` on the task layer: it waits under a
need and completes when the unit gets there. The job's own system ends a job once it's done, and
*Unassign* ends the job on the bottom layer, the player's order. Each job is an entry of `jobs:`, a
section of the engine's own like `traits:`, its key the job's kind:

```yaml
jobs:
  look_schema: { name: text, description: text, icon: texture }
  layers: [ need, task ]      # top first: a need seen to goes above the task
  types:
    build:
      layer: task             # the layer it's held on, one of `layers`
      look: { name: "Build", description: "Raise a building from its site.", icon: jobs/build.png }
      requires: [ builder ]   # who may take it: the UI's list, and the game refusing anyone else
      grants: building        # held while on the job: its modifiers, `when: { has: building }`
```

- **`layers`** lists the layers, top first, each a snake_case word written once, 64 at most.
  **`layer`** says which one a job is held on: a job that names none, or one `layers` doesn't list,
  is an error at its line. The game's code names a job's layer by the job alone, so moving a job to another
  layer is a data edit.

- **`look`** is what the game shows of the job: its name on a clicked site's actions, in a unit's
  panel, in the log. Translated like every look (section 4).
- **`requires`** lists the named traits a unit must hold to take it, from its template, its type
  or play. Left out, any unit may. The UI offers the job only to units holding them, and the game
  refuses the order for one that doesn't.
- **`grants`** is a named trait the unit holds while on the job, and loses when it ends: its
  modifiers apply and `when: { has: building }` reads it, as any trait. Two jobs may grant the same
  one. A trait with stats, or one that includes such a trait, can't be granted for now: `check`
  says so at the line.
- **Each job needs its code.** The game's programmers tie a component to each entry; an entry
  with no code, or code whose entry is gone, stops the game from starting, naming which. So a
  new job is asked for first (section 5), like a new trait word.
- Messy's jobs: `improve_need` (seeing to a need, on `need`) and `move` (a move order, on `task`);
  `build` comes with assigning builders.

#### A need's thresholds: what it interrupts

A need's zones say when a unit leaves what it's doing to see to it (decision 513). A zone writes
**`interrupts: work`** or **`interrupts: order`**, and it counts from that zone down: once a unit's
need is in it or a worse zone, the unit leaves its work (or its idling) for `work`, and even the
player's order for `order`, and goes to see to the need, the order waiting under it. Once the need
is back in a zone that wouldn't interrupt what's waiting, the unit goes back to it:

```yaml
traits:
  types:
    sleep:
      stats:
        value:
          zones:
            exhausted: { from: 0, interrupts: order }   # even the player's order
            tired: { from: 20, interrupts: work }       # its work, not an order
            rested: { from: 50 }
    lazy: { interrupts_at: { sleep: { order: tired } } }        # leaves an order once tired
    diligent: { interrupts_at: { sleep: { work: exhausted } } } # works on until exhausted
```

- **`interrupts_at`**, written on a named trait, moves where a level starts for the units holding
  that trait, need by need: `order:` and `work:` each name one of that need's zones. A unit holds it
  as any trait: included by its template, its type, or granted in play. A need or a zone it names
  that isn't one stops the game from starting, naming which.
- What a need is seen to *at* (which building, and using it) comes next: until then no unit leaves
  its work for a need in the game.

### Hooks and effects: what happens when

A hook is a key starting with `on_`, holding a list of effects run once, in order, when its event
happens to whoever holds it:

```yaml
units:
  types:
    goblin:
      traits:
        on_enter_starving:                               # the famine scar
          - add: { stat: happiness.value, amount: -10 }   # happiness drops by 10, once
```

- **Zone events.** Every zone gives two: `on_enter_<zone>` when the subject is now in the zone and
  wasn't, `on_exit_<zone>` when it no longer is. Its first zone counts: a goblin spawned starving
  gets its scar on its first tick. A zone lost counts too (a stat gone with its trait, a
  faction's last goblin gone), so an `on_exit` can always undo what its `on_enter` did.
- **In `traits` or in `shared`.** A hook in `traits` fires on each unit, on that unit's own zone; one
  in `shared` fires once on the type, on the type's zone (its average's, or its own stat's).
  Side by side, three goblins at 5, 8 and 60 happiness, furious from 0 to 10:

  | | `traits: { on_enter_furious: [...] }` | `shared: { on_enter_furious: [...] }` |
  |---|---|---|
  | fires when | that goblin's own happiness turns furious | the faction's average turns furious |
  | here | the goblins at 5 and 8, each at its own moment | nothing: the average is 24 |
  | meaning | a goblin reacting to its own state | the group reacting to the group's |

- **In a zone's own definition.** A hook written in the zone itself, `zones: { furious: { from: 0,
  on_enter_furious: [...] } }`, is every unit's that holds the stat: it fires on each unit entering
  the zone, never on a faction whose average enters it. A faction's reaction goes in its `shared`
  block, so one line never hits a goblin twice (once for its own entry, once from its faction's).
  The editor's hover on such a hook says so. A zone hook on a stat only factions hold, no unit
  having it, can never fire: it's left out with a warning naming the faction to write it in.
- **What a `while` gives comes after.** Hooks run before the `while`s react, so a trait a `while`
  gives with the event doesn't hear it, and one it takes away with the event still does. With
  `while: [ { when: { has: furious }, grants: { include: [ riot ] } } ]`, `riot`'s
  `on_exit_furious` fires each time the goblin calms down, but its `on_enter_furious` never does:
  it's left out with a warning. Write that reaction beside the `while` (the goblin's `traits`) or
  in the zone `furious`. A zone's own `include` is different: it comes with the zone, in time for
  its `on_enter`.
- **Hooks add up.** Every trait the subject holds fires its own: its family's, its faction's, its
  own entry's and the named traits it includes, all of them. A nearer one never replaces another,
  as fields do.
- **`add: { stat, amount }`** changes the stat's current value once, within its limits; it then
  moves on its own (decay, modifiers). `amount` is a number, or a range drawn each time:
  `amount: { min: -12, max: -8 }`.
- **`scope`** says where it applies: `self` (the default), `type`, `faction`, `family`, or one
  template, `factions.elf`. At a type (a `shared` hook, or `scope: faction`), it changes the stat
  where it lives: the type's own stat if it has one, else every unit below once. That's how a
  request's outcome reaches a whole faction: `faction_wish`'s `on_success: [ add: { stat:
  happiness.value, amount: 15 } ]` gives every goblin of it +15. An average is never written: its
  units move and it follows. A stat nothing it applies to holds is left out, with a warning.
- **`chance`**, a whole percent: the effect only happens that often, `add: { stat: joy.value,
  amount: -5, chance: 50 }`. Each subject draws its own, every time, so a goblin's luck doesn't
  depend on the others, and a line you add elsewhere doesn't change it.
- **`add: { traits: [riot] }` and `remove: { traits: [riot] }`** give and take named traits, always
  a list, `[riot]` for one. What an effect gives stays until an effect removes it, whatever else
  gives the trait too: a goblin given `famished` by a poke keeps it after the `while` that also
  gave it stops. A `remove` takes back only what effects gave, never what a unit's data or a
  `while` gives. At a type (a `shared` hook, or `scope: faction`), the trait is the type's own and
  every unit below has it, as the goblin faction's riot drains every goblin's joy; there a `remove`
  also takes what its `shared` block includes, never what its `traits:` give its units. Both
  count once the tick's hooks have run: a trait added on a tick doesn't hear that tick's other
  events, only the next tick's. A trait a unit can't gain in play (a zone's, one holding
  `mobile`) can't be added; a `remove` of a trait nothing can give is left out with a warning.
- **Each `add` is a stack.** Adding a trait again counts once more: its modifiers apply once
  for whatever else gives it (its data, a zone, a `while`, its faction), then once per add.
  `famine_scar: { stacks: 5, modifiers: [ { stat: happiness.value.max, flat: -1 } ] }`, added at
  each famine, lowers a goblin's happiness ceiling by one each time, up to five; `stacks: N`
  caps the whole, its faction's and family's stacks and whatever else gives it included, in
  whichever order they came: `stacks: 5` is never more than five. Each keeps its own stacks, up to
  five: a goblin whose faction holds three scars keeps all four of its famines, and counts four
  once the faction's are gone. A `remove` takes every stack. `run --unit` shows `famine_scar ×3
  on_enter_starving ×3`: how many, and from which hooks; `famine_scar ×4 (at most 5)` when the
  stacks kept are more than count.
- **A permanent modifier counts once per add, forever.** `add: { stat: combatant.attack, flat: 1,
  scope: faction }` in orc's `on_die` makes every orc one stronger per death, with no cap: to
  cap it, give a named trait with `stacks: N` instead (`add: { traits: [vengeance] }`), which
  also gives the list a name. `run --unit` shows it as the modifier held, with its count and
  sources: `modifiers: { stat: combatant.attack, flat: 1 } ×3  on_die ×3, held by orc (factions)`.
  Nothing takes it back.
- **Not in the game yet:** the game's own events (`on_die`, `on_shit`, `on_harvested`, ...) and its
  verbs (`drop`, `kill`, `leave`, `unlock`, `offer`): read and listed as not implemented.
- `traits units.goblin` lists each hook with its effects below it; a level above's `shared` hook
  is marked `replaced`, since it fires on that type, not on the goblin. `run --events` lists each
  effect that applied, after the tick's zone changes: `tick 1  unit 1  add: { stat:
  happiness.value, amount: -10 }  -10`, and `tick 40  factions.goblin  add: { traits: [riot] }`;
  `run --unit` and `--template` list a trait effects gave with `effect` as its source.

### Walkthrough: add a new unit

Say you want a goblin shaman, a new kind of goblin.

1. Put it under `units:`, in its `types:`. Give it a fresh id: `goblin_shaman`.
2. Its `look`: a value for each `text`, `color` and `number` field of the section's
   `look_schema` (here `name` and `description`). Asset fields like `icon` can stay out: the
   artist sets them in the engine (section 4).
3. Its `is`: the faction it belongs to, `goblin`.
4. Its `traits`: start from the goblin unit's and change what differs. What every unit has
   (the `traits:` beside `types:`) comes on its own.
5. If recruiting the goblins should bring shamans too, list it in the faction's `recruits`.
6. Build the project in Godot (or run Write looks): its look, `MessyArmy/Looks/units/goblin_shaman.tres`, is
   written for the artist (section 4). Commit it with the data.

```yaml
units:
  types:
    goblin_shaman:
      look:
        name: Goblin shaman
        description: ""
      is: goblin
      traits:
        destructible: { health: 80, defense: 5 }
        mobile: { speed: 2.5 }
        include: [ hunger ]               # happiness, hygiene and joy come with every unit
        hunger: { stats: { value: { decay: { amount: 0.5, every: 5s } } } }

factions:
  types:
    goblin:
      # ...
      recruits: { goblin: 4, goblin_shaman: 1 }
```

Each unit in `recruits` must exist, its chain must reach that faction, and each count is a whole
number of at least 1. A typo (`gobln`) gets you "`gobln` isn't in `units`: did you mean
`goblin`?".

How many factions the player picks at the start is yours too, in `start:`
(`start: { factions: 2 }`). Each picked faction brings its `recruits`.

6. Run the checker (section 6).

---

## 3. Numbers you write

You write numbers the way you think about them. The game converts them once, when it loads.

**Stats**, plain numbers with at most two decimals: a need runs from 0 to 100, so `start: 100` is
a full need.

**Durations**: a number and a unit.

```yaml
digests: { after: 1m, waste: poop }    # 500ms, 30s, 5m, 1m...
```

**Rates**: an amount, every so often. It's spread evenly over the period, so a need goes down
smoothly, not in jumps:

```yaml
hunger: { stats: { value: { decay: { amount: 0.5, every: 5s } } } }   # loses 0.5 every 5 seconds
```

Speeds and work rates applied all the time are a plain number per second instead
(`mobile: { speed: 2.5 }`, `builder: { rate: 20 }`).

**Speeds** (`mobile.speed`) are tiles per second, more than 0 and under 1000, and like a duration
they must land on a whole number of milli-tiles a tick: at 20 ticks a second, `2.5` is 125
milli-tiles a tick, fine; `0.01` is half a milli-tile, an error.

**Amounts**: a number, or a random range (both ends included):

```yaml
- drop: { resource: bone, amount: { min: 3, max: 6 } }
```

**Why `0.33s` can be rejected.** The game runs in ticks: 20 per second today (set in `sim:`,
`ticks_per_second`). Every duration has to land on a whole number of ticks. `0.05s` is one tick,
fine; `0.33s` is 6.6 ticks, so it's an error. The game never rounds behind your back. Pick
`0.3s` or `0.35s`.

**Bounds.** Some values have limits, and the checker tells you: a stat starts within its bounds,
so a need tuned to `start: 150` gets "`hunger.value` starts at 150, outside its bounds, 0 to
100".

**Modifiers** change a stat, by a flat amount or by a percent:

```yaml
modifiers:
  - { stat: builder.rate, flat: 1 }          # +1
  - { stat: combatant.attack, percent: 10 }  # +10%
```

All modifiers on a stat add up, flats and percents separately, so their order never matters.

---

## 4. Presentation: `look_schema` and `look`

Each section says what its entries show, in a `look_schema` at the top of the section. Each
entry then fills in its values under `look`.

```yaml
units:
  look_schema:                 # every unit shows these
    name: text
    description: text
    icon: texture
    prefab: prefab             # the scene placed in the world: the artist's, set in Godot

  types:
    goblin:
      look:
        name: Goblin
        description: ""
      is: goblin
```

In a `look_schema` you always write a **type**; in a `look` you always write a **value**.

| Type        | You write in `look`                                    | Who sets it          |
|-------------|--------------------------------------------------------|----------------------|
| `text`      | `Goblin`, or a localization key `loc:units/goblin`    | you, always          |
| `color`     | `"#5A8C3C"` (quote it, `#` starts a comment)          | you, always          |
| `number`    | `3`                                                    | you, always          |
| `texture`, `animation`, `prefab` | a file path, or nothing          | you **or** the artist |
| `sound`     | nothing, for now                                       | the artist           |

A **`prefab`** is a scene placed in the world: a building's model, say (`prefab: buildings/farm.tscn`). It's never one
of the game's screens (the menu, the loading screen), and never a template's "prefab" in the sim: the word is only a
look type. Until #296 it was called `scene`: a file still writing `scene` gets "isn't implemented yet as a look type:
did you mean `prefab`".

**The lock rule for assets.** For an asset field (texture, animation, sound, prefab) there's
exactly one owner:

- **you write a path** in `look`: the data owns it. In the engine that slot is locked and shows
  where it was set. Handy for placeholder art while prototyping.
- **you don't write it**: the artist sets it in the engine (Godot). Until they do, it shows as
  their to-do.

Never both, so there's never a question of which one wins. A sound written in the data is refused for now: the game's
sounds are FMOD events, and no file stands for one yet, so leave sounds to the artist.

**Asset paths** are relative to the content's art root (ours is `Messy/Art/`), not to the YAML file, so moving an
entry between files doesn't break them: `icon: unit/goblin.png`. A mod reusing our art writes
`messy:unit/goblin.png`. `..` and absolute paths are refused.

**One entry can show more.** An entry may add fields with its own `look_schema`:

```yaml
    goblin_shaman:
      look_schema: { aura: animation, title: text }   # added for this entry only
      look: { name: Goblin shaman, description: "", title: Elder of the swamp }
      is: goblin
```

It can only **add** fields, never change one: `icon: sound` when the section says
`icon: texture` is an error naming both places.

**Blocks: fields grouped under one key** (decision 518). In a `look_schema`, a field written as a map of fields instead
of a type is a **block**. Its fields take any type, a block among them, and every rule above holds inside it. In `look`
you write its values as a map under the same key:

```yaml
units:
  look_schema:
    name: text
    badge: { icon: texture, label: text }    # a block: two fields under `badge`

  types:
    goblin:
      look:
        name: Goblin
        badge: { label: Chief }              # icon left to the artist
```

- A `text`, `color` or `number` field in a block is required as anywhere: forget `label` and `check` says
  "`units.goblin` needs `badge.label` in its `look`".
- A key the block doesn't have is new with a "did you mean", at its line (`units.goblin.look.badge.lable`). A value
  where the block wants a map (`badge: Chief`), or a map where a field wants a value, is an error at its line.
- An entry's own `look_schema` can add fields to a section's block: `look_schema: { badge: { motto: text } }` gives that
  entry `icon`, `label` and `motto` in its `badge`. It still never changes one: `badge: texture`, or `badge: { icon:
  sound }`, is an error naming both places.
- The artist's to-do names a block's slot by its path: `units.goblin: badge.icon`. So a field's name never holds a
  `.`: `tint.x: color` is an error, write the block, `tint: { x: color }`.
- In Godot, a block is a resource of its own inside the look (`Badge`, a `BadgeLook`): the inspector shows it folded
  under its slot. Unfold it to see its slots, the data's read-only with their source, the empty ones the artist's to
  set, as for the look's own.

**In Godot: a look resource per entry** (decision 504). **Project > Tools > Loum > Write looks** (or its button in the
Loum dock) writes what each entry shows into the Godot project, `MessyArmy/Looks/<section>/<key>.tres`, one file
per entry (`buildings/farm.tres`), and the code the presenter reads them with. The editor runs it again by itself after
a build when the data changed (untick its box in the dock to stop that), so after an edit of the data, a build is
enough; commit the files it writes with the data. It lists the **artist's to-do**: every asset slot set neither in the
data nor in Godot. `check` lists it too (decision 505), once the looks are written, as its own group after the
developer's to-do, "The artist's to-do (66)", a line per look naming its unset slots (`buildings.farm: icon`). It is
never an error or a warning: it fails no check and no build, and the counts at the end leave it out. A look file Godot
can't read is a `note:` line under it. When the data has an error, `check` leaves the group out: fix the error first.
Your editor's live checks don't show it, since you can't act on it from the YAML. A field name is a property's name in Godot, so it's snake_case, and a name every Godot resource
has already (`free`, `script`) is refused, saying which.

**Where an artist sets a slot the data leaves out.** Open the entry's look, `MessyArmy/Looks/buildings/farm.tres`,
in Godot's FileSystem dock: the inspector shows every slot. Set the empty ones there (drag a scene onto **Prefab**, a
texture onto **Icon**) and save. Write looks keeps them every time it runs; the artist's to-do shrinks. Our buildings
start with a placeholder prefab each (`MessyArmy/Art/Buildings/Placeholder.tscn`), set so in their looks, for the
artist to replace. Our units have a `prefab` too (decision 518), the scene the game places for each unit of that type:
no type has one yet, so each is in the artist's to-do (`units.goblin: icon, prefab`) until the artist sets it. A field
named `prefab` of type `prefab` is the one the game places: a scene field of another name (`scaffold: prefab`) is
another scene, which the code reads by its own name.

**The data's values are read-only in Godot.** A slot the data writes shows greyed in the inspector, with where it's
set under it, "set in buildings.yaml:24", and an **Edit in YAML** button: it opens that line in the external editor
Godot is set to use for text (Editor Settings > Text Editor > External). Without one, it says the file's full path
and the line in the Output panel: the data is outside Godot's project, so the FileSystem dock doesn't show it.
Change the value in the YAML: Write looks then sets it in Godot.
Never edit a look's `.tres` by hand: only its empty asset slots are yours, through the inspector.

**What the game in Godot shows today** (#104): a unit is drawn as a disc in its faction's
`color` (the faction its unit type `is`); the unit type's own look has no color. Change a
faction's `color` and its units change color, with no code touched.

**Text, color and number fields are required, for now.** A `text`, `color` or `number` field missing from
`look` is an error. If there's nothing to say yet, write it empty: `description: ""`.

---

## 5. Asking for something new

The data is how you tell the developers what to build. If you need a behaviour that doesn't
exist yet, **just write the trait** where it belongs:

```yaml
    traits:
      lucky_expedition: { percent: 25 }
```

If no code exists for it yet, the checker doesn't call it an error: it shows it as **new**
(blue), "`lucky_expedition` isn't implemented yet". That's the developer's to-do list, grouped
by trait with every place it's used. The game simply ignores it until the code lands.

The same goes for a new setting inside an existing trait, and for a known trait used in a section
it wasn't made for ("`mobile` on `factions` isn't implemented yet (it's on `units`)"). A trait the developer has started on can also show as new: "`glows` has no
Bake yet: it's read and checked, and not in the sim". Your values are already checked
(typos, bounds), but the game doesn't use them yet.

**Typos get a hint.** A key close to a trait the game knows, or to a named trait you'd tune, gets "did you mean...?":

```yaml
      hungr: { stats: { value: { start: 50 } } }   # new: `hungr`... did you mean `hunger`?
```

So a typo never passes silently as "no decay", and it never reads as a feature request either.

**Behaviour you expect always goes in the data as a trait**, never only in a comment. A comment
is invisible to the checker; a trait lands on someone's to-do list.

---

## 6. Checking your work

The checker reads all the data and lists everything it finds, each with its file and line:

| Color  | Kind    | Meaning                                                            |
|--------|---------|--------------------------------------------------------------------|
| red    | error   | the game can't work around it: fix it                              |
| yellow | warning | something that doesn't bind, left out: the game runs without it    |
| blue   | new     | a trait with no code yet: the developer's to-do (section 5)        |

Errors are things like a missing required field, a wrong type, a value that doesn't convert
(`0.33s`), the same id twice, or a chain that loops. Data with errors never starts a game.

**What doesn't bind is left out, with a warning.** A name that leads nowhere, where the game can
do without it, is set aside: the item it's in is left out, and the warning says which. The game
still starts, without it:

- an `include` naming no trait: that entry of the list;
- a modifier on a stat its trait doesn't declare (`hunger.vlaue`): that modifier;
- a `while` whose condition or grant names nothing (`has: stravng`, `include: [ furry ]`): the
  whole `while`, never part of its condition;
- a key of an id map or a quota naming no entry (`recruits: { gruntt: 3 }`): that key;
- an optional field naming nothing (`watched: calm.vaule`): left unset;
- a tune of a trait the level doesn't have (section 2);
- a threshold or a modifier on a stat no unit the block reaches can ever hold, or a `scope` none
  of them has (a skeleton's modifier on `hunger.value`): judged over every unit the block
  reaches, a named trait's includers, or any unit when a `while` can give that trait; a block no
  unit holds isn't judged;
- a threshold on a stat a `while` grants, read where its trait isn't sure (section 2);
- an `average` written in `traits:` (it goes in `shared`), or of a stat no unit below its level
  can hold: that line;
- a `while` reading a type's zone (`has: furious, scope: faction`) that no level averages, or in
  `shared` a zone its type doesn't average or a `scope` it doesn't have (a family's `scope:
  faction`): the whole `while` (section 2);
- a modifier in `shared` on a stat neither the type nor a unit below holds: that modifier;
- a tune in `shared` of a trait the block doesn't include: that tune;
- a threshold at a scope (`{ stat: morale.value, below: 40, scope: faction }`) where no level
  gives that template a value of the stat, its own or an average of a stat with zones: the whole
  `while`;
- an include in `shared` of a trait holding one the game says acts on each unit (`needs`): that
  include.

An `is` naming nothing stays an error (the entry would lose its whole chain), as does a required
field. A name the data doesn't have *at all*, an unknown trait or one not written yet
(`builder.rate`), is **new**, not a warning: something planned.

**The commands.** Run these from the repository folder after every edit:

```
dotnet run --project Messy/Cli -- check Messy/Data
```

It reads the whole `Messy/Data/` folder and prints every error and warning with its file, line
and column. Then it lists what isn't implemented yet, grouped by trait, with every place each one
is used. Today it reads `sim`, `start`, `families`, `factions`, `units` and `traits`, named
traits' stats and zones among them; every other section and trait is on that list, and isn't checked until its code
comes (the old checker, which read them, retired when sections moved under `types:`).

**The build checks it too.** Building the game (`dotnet build`, or Build in Rider) runs the same
checks before it compiles, each with a link to its line. An error fails every build. A warning
fails a **Release** build only: a Debug build lists it and passes, and a dev game runs without
what it left out (`run` says how many at start), while CI, which builds Release, goes red, so
data with a warning never ships. A new trait fails nothing: it only shows in the build log.

> **Coming soon**
>
> - **Checking as you type, in Rider and VS Code.** Errors in red, warnings in yellow, new traits
>   in blue, right in the editor, with the same messages as `check`. Completion too: `is: gob`
>   offers `goblin`, need names, units in `recruits`. Hovering a trait explains it. Planned, not
>   built yet.

---

### Trying things in the game: the console

In the game, the key under Esc (` on a QWERTY keyboard, ² on an AZERTY one) opens the console; the same key or Esc
closes it. Type a command and Enter: `help` lists the commands, `help set_terrain` says how one is typed, Tab completes
a command's name or an argument that has choices (a terrain's key from the data, `true` or `false`), Up and Down bring
back what you typed. A unit is its number, the one the game gave it.

- `set_terrain 10 12 3 1 rock`: three tiles from tile (10, 12) become rock. `move_unit 4 40,30.5`: unit 4 walks to
  that point, in tiles. Each answers once its tick has run: `ran`, or `rejected:` and why (`OffMap`, `Unreachable`…);
  a move found unreachable later says so on a line of its own.
- `pause`, `pause off`, and `step 5` to run five ticks while paused.
- Every command the game's systems handle is there, by its name in snake_case, without anyone writing it: a new one
  in the code is a new one here; a cheat is in dev builds only, and a command the code hides isn't there. In a dev
  build, Godot's warnings and errors show in it too.

## 7. Rules of thumb

- **Few traits.** Reuse a trait that exists before inventing one. A new trait is code someone has
  to write.
- **Share with `is:`**, never by copying blocks around (and never with YAML anchors: they're
  refused).
- **Write empty values, don't skip them**: `description: ""`, `traits: {}`, `on_die: []`.
  A key with nothing after it (`traits:`) counts as not written, so a required one is an error.
- **Placeholders say so**: mark a guessed value with `# TODO` (`# TODO: value`).
- **Pick the shape by meaning**: a map keyed by id when each key appears once
  (`recruits: { orc: 3 }`); a list when order matters or an item can repeat (effects,
  modifiers); `[a, b]` for a set of ids (`gathers: [tree, stump]`).
- **One line when it fits**: `{ amount: 1, every: 10s }`.
- **Ids are `snake_case`**: `goblin_shaman`, `berry_bush`: lowercase letters, digits and single
  `_`, starting with a letter. Any other key is an error, with the one to write instead: the
  developers name entries by these keys in code (`Units.GoblinShaman`).
- **Quote colors**: `"#A05A3C"`.
- **Durations land on whole ticks**: at 20 ticks per second, steps of `0.05s`.
- **A need missing from a unit doesn't exist for it**: skeletons have no `hunger`, so they never
  eat, starve or ask to be fed. Leaving a need out is a design choice.
- **Run the checker after every edit.**

---

## 8. Glossary

- **Section**: a top-level group: `families`, `factions`, `units`, `buildings`, `resources`...
- **Entry**: one thing in a section, under its id (`goblin` in `units`).
- **Chain**: an entry plus everything it `is`, up to the top (goblin unit → goblin faction →
  scout family).
- **Trait**: a key under `traits`, giving an entry behaviour. The game knows one from its code
  (`mobile`, `builder`); a **named trait** is a bundle of traits written once in the data and
  taken with `include`. A trait with no code yet is "new". Older notes call a trait the game
  knows a **word** (decision 321).
- **Stat**: a number each unit holding a named trait has, declared by the trait under `stats:`
  and named with it (`hunger.value`, `combatant.attack`), tuned by the trait's name.
- **Zone**: one named range of a stat (`hunger.value`: starving, hungry, fed), and the trait a unit
  has while in it; a unit is always in exactly one zone of each stat with zones it holds.
- **Condition**: a test on a subject's traits or a stat's value (`{ has: starving }`).
- **`while`**: traits held while a condition is true, given to the subject or another level of
  its chain (`scope`).
- **Shared**: a type's own side, one for the whole family or faction (`shared:`), beside the
  `traits:` its units hold: what it holds is one copy, every unit below pointing to it.
- **Average**: a type's view of one stat over the units below it, with its zone
  (`average: [ happiness.value ]`, in `shared`), read with a scope (`scope: faction`).
- **Look**: what an entry shows the player. `look_schema` says which fields; `look` holds the
  values. In Godot, each entry's look is a resource Write looks writes, its empty asset slots the artist's (section 4).

---

Developers: the technical side of the data is in `Docs/Architecture.md`.
