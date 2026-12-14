# CrewOf

[CrewOf](xref:Loum.Presentation.CrewOf) asks who works on something: every unit holding a job on it, a site's
builders say, whether it's doing that job now or has paused it for another. It's Loum's own question, of its jobs, so
it works for every game.

## What it answers

A [CrewMember](xref:Loum.Presentation.CrewMember) per job on the target, by unit then layer; none when nobody works on
it.

- **[Unit](xref:Loum.Presentation.CrewMember.Unit)**, the unit's id: the snapshot's
  [SlotOf](xref:Loum.Presentation.Snapshot.SlotOf*) gives its slot, to find it in the channels.
- **[Layer](xref:Loum.Presentation.CrewMember.Layer)**, the layer its job is on, from 0, the top one: the same place
  [Snapshot.Jobs](xref:Loum.Presentation.Snapshot.Jobs*) takes.
- **[Active](xref:Loum.Presentation.CrewMember.Active)**, true when it's the job the unit is doing now; false when it
  has paused it for a job on a layer above, a need it sees to, and will come back to it.

A unit holding two jobs on the same target, on two layers, is in the crew twice.

## Asking it

`session.CrewOf(target)`, after `using Loum;`, the target by its id, the snapshot's
[IdOf(slot)](xref:Loum.Presentation.Snapshot.IdOf*). A view asks in the frame it shows the crew, and keeps the handle
while its answer waits:

[!code-csharp[](../../Snippets/Queries/CrewOf.cs#Ask)]

The crew is the one the last tick left: a unit given a job by a command that hasn't run yet isn't in it.

## In the console

The target by its id:

```text
crew_of 42
```

The console answers with each member on a line, `unit 7, layer 1, active`, or `none, at tick 120`.

## Design notes

- A query of Loum's, of its jobs: decision 517, built in [#380](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/380).
- Jobs, their layers and which one is active: decisions 512 and 513.
