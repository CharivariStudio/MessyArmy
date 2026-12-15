# AssignBuilder

[AssignBuilder](xref:Messy.Game.Commands.AssignBuilder) sets a unit to build a site, a building placed and not built
yet: the player's build order, a builder selected, then a site chosen.

## What it does

The order runs at the start of the next tick.

- **The unit.** The order replaces what it was doing, as any order does. It walks to its spot, the tile just past the
  site's footprint in its middle column, and works there. A unit busy with something more pressing, as seeing to a
  need, finishes that first.
- **The site.** It starts once its builders at their spots are as many of each family as its building requires, at
  once when it requires none, then goes on with whoever is there, each builder there adding its `builder.rate`, in
  points a second. It's built once it has its building's `constructible.points`.
- **The presenter.** The unit's job is a build job: [Snapshot.JobsStarted](xref:Loum.Presentation.Snapshot.JobsStarted)
  has it start, its target the site's slot. The site's [Construction](xref:Messy.Game.Construction) says how far it
  has got; once it's built, the site holds none, and each of its builders' jobs ends `Completed`.

```mermaid
sequenceDiagram
    participant Presenter
    participant Session as SimSession
    participant Sim as The sim

    Presenter->>Session: Send(AssignBuilder)
    Session->>Sim: the next tick, commands first
    alt the unit or the site refused
        Sim-->>Session: rejected, and why
    else taken
        Sim-->>Session: a build job started
        alt no way to the site
            Sim-->>Session: rejected Unreachable, the job cancelled
        else on its way
            Note over Sim: walks to its spot, then works
            loop each tick at work
                Sim-->>Session: the site's Construction
            end
            Sim-->>Session: built: no Construction, the job completed
        end
    end
```

## Making it

`new AssignBuilder(unit, site)`, both by their ids: the snapshot's
[IdOf(slot)](xref:Loum.Presentation.Snapshot.IdOf*).

- **The unit** must hold the trait `builder`: the snapshot's [Traits](xref:Loum.Presentation.Snapshot.Traits) say
  which do, `Traits.Has(slot, Traits.Of(Traits.Builder))`.
- **The site** is a building that holds a [Construction](xref:Messy.Game.Construction): ask the snapshot for its
  channel once, [Component&lt;Construction&gt;()](xref:Loum.Presentation.Snapshot.Component*), and a slot that has one
  is a site still to build. The one under the pointer is found by asking the sim what stands on that tile,
  [At](../queries/at.md): its answer names the building by its id, and says whether it's a site still to build,
  [Site](xref:Messy.Game.Commands.OnTile.Site).

[!code-csharp[](../../Snippets/Commands/AssignBuilder.cs#Make)]

## Sending it and reading its answer

[SimSession.Send](xref:Loum.Presentation.SimSession.Send*) returns the order's number. Messy answers it on the tick it
runs, `Unreachable` included, but for a unit seeing to a need, whose order waits until it's done: no one is told then
if no way is left. In the frame whose step ran the order's tick,
[Snapshot.Ran](xref:Loum.Presentation.Snapshot.Ran) lists that number, whichever way the sim runs and whatever the
input delay, and [Snapshot.Rejected](xref:Loum.Presentation.Snapshot.Rejected*) says whether it was refused, and why.
An order that ran and wasn't refused has given the unit its build job.

[!code-csharp[](../../Snippets/Commands/AssignBuilder.cs#Answer)]

### Following the work

The site's progress is its `Construction`'s, in points, as the data counts them; each builder's job is in the
snapshot's [jobs](xref:Loum.Presentation.Snapshot.Jobs*), its moments in
[JobsStarted](xref:Loum.Presentation.Snapshot.JobsStarted) and [JobsEnded](xref:Loum.Presentation.Snapshot.JobsEnded),
each of kind [JobKind(Jobs.Build)](xref:Loum.Presentation.ContentLooks.JobKind*).

[!code-csharp[](../../Snippets/Commands/AssignBuilder.cs#Progress)]

### In a Godot node

With a builder selected in Messy's units view, B sets it to build the site under the pointer, and a refusal is said on
screen:

[!code-csharp[](../../Snippets/Kit/Commands/AssignBuilder.cs#Node)]

## Its refusals

A refused order comes back with a [BuilderRefusal](xref:Messy.Game.Commands.BuilderRefusal), whose page says when each
happens. One refused for the unit or the site changes nothing; one refused `Unreachable` has still ended what the unit
was doing, as the last order given. What a game might tell the player for each:

[!code-csharp[](../../Snippets/Kit/Commands/AssignBuilder.cs#Refusals)]

## In the console

For trying it by hand, the unit, then the site, each by its id, the number the sim gave it:

```text
assign_builder 3 42
```

The console answers `ran` once its tick has run, or `rejected:` and the reason's name, `rejected: NotABuilder`.

## Design notes

- Who builds, and how a site is built: [#282](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/282); a site's
  start and its builders' rates, decision 502; its construction, decision 510.
- The build job, replacing the unit's task and waiting under a need: decisions 512 and 513.
- The page: [#374](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/374); the site under the pointer asked with
  `At`, [#382](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/382).
