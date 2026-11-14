# Demo: the game data language server

Five minutes in `Messy/Data/units.yaml`, with the server running (`README.md`). Undo each change
before the next (Ctrl+Z): the file is clean to start with, and only blue to-dos show.

## 1. What's there already: blue

Open `units.yaml`. Every trait, section or field with no code yet is underlined in blue
(information), with the message `check` prints: `destructible`, `carrier`, `digests`... These
are the developers' to-do (decisions 76 and 79), visible where the designer writes them.
The Problems panel (VS Code) or the Problems tool window (Rider) lists them all.

## 2. A red error: an id that isn't there

Under `units:` → `goblin:`, change `is: goblin` to `is: gobln`. A red underline appears on
`gobln` as you type:

> `gobln` isn't in `factions`: did you mean `goblin`?

Put `goblin` back: the error goes away.

## 3. A blue "new" marker: a trait with no code

Under `units:` → `goblin:` → `traits:`, add a line `      flying: { height: 3 }`. `flying` is
underlined in blue: "`flying` isn't implemented yet". A typo is blue too, with a hint: rename
`needs:` to `neds:` and it says "`neds` isn't implemented yet: did you mean `needs`?" (and the
real needs vanish: nothing reads them any more).

## 4. A yellow warning

Nothing in the loader reports a warning today: every rule is an error or a to-do. The server
shows warnings in yellow as soon as a rule reports one (`check`'s "0 warning(s)"); its unit test
`A_warning_is_published_yellow` covers the mapping. Say so in the demo rather than faking one.

## 5. Completion

Press Ctrl+Space where the cursor is `|`:

- **A trait**: under `units:` → `goblin:` → `traits:`, a new line `      |`. It offers `needs`
  (the only trait declared in C# on `units`, decision 95), `include`, `modifiers` and `while`. Under
  `families:` → `brute:` → `traits:` it doesn't offer `needs`.
- **A field**: in `hunger: { start: 100, decay: {...} }`, after `{ ` type `|`: `start`, `decay`.
  Inside `decay: { | }`: `amount`, `every`.
- **A keyed trait's keys**: a new line under `needs:`, `        |`: `happiness`, `heat`,
  `hunger`, `hygiene`, `joy`, `sleep`, the needs the data has.
- **An id**: under `factions:` → `troll:`, change `is: brute` to `is: |`: `brute`, `mage`,
  `scout`, `worker` (the families). In `recruits: { troll: 3 }`, `{ | }` offers the units.
- **Ids in conditions**: in the brute's `while`, `when: { has: | }` offers the named traits
  then the zones (`furious`, `starving`...); `when: { is: factions.| }` the qualified ids;
  `when: { min: | }` the zones; `scope: |` `self`, `type`, `faction`, `family` and the
  templates; `when: { stat: needs.| }` the stats.
- **A section**: on an empty line at the root, `|`: `factions`, `families`, `gauges`, `sim`,
  `start`, `traits`, `units`.

## 6. Hover

Hover `needs:` under a unit's `traits:`: "a trait, one entry per need", its doc comment from
`Messy/Game/Data.cs` and "On `units`". Hover `start` in `happiness: { start: 100 }`: "a % with
at most two decimals, between 0 and 100" and its doc comment. Hover `units:` at the root: the
section's doc comment.

## What to say about it

It's the real loader (`check`'s): one source of rules for the bake, `check` and the editor.
Completion comes from the `[SectionData]` and `[TraitData]` declarations and the data, so a trait a
developer declares shows up in the designer's completion at the next build.
