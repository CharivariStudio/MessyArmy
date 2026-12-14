# RouteOf

**Dev builds only.** [RouteOf](xref:Loum.Presentation.RouteOf) asks the waypoints a unit will walk through from where it
stands to its goal, for a debug view of its route. It's Loum's own question, of the map's walkers, and a release build
hasn't it, so that a release presenter can't depend on it.

## What it answers

A [RoutePoint](xref:Loum.Presentation.RoutePoint) per waypoint, in milli-tiles, the next first and the goal last; none
for a unit standing still or one the game doesn't walk.

Each waypoint is the one the walk will ask on reaching the one before, so the route is the one the unit walks while no
order replaces it. Each is a search: ask again for a unit that moved, not for every unit every frame.

## Asking it

`session.RouteOf(unit)`, after `using Loum;`, the unit by its id, the snapshot's
[IdOf(slot)](xref:Loum.Presentation.Snapshot.IdOf*). A view asks when the unit moved, and draws the route last answered
while a new one waits:

[!code-csharp[](../../Snippets/Queries/RouteOf.cs#Ask)]

## In the console

```text
route_of 42
```

The console answers with a waypoint a line, `RoutePoint { X = 40500, Y = 30500 }`, or `none, at tick 120`.

## Design notes

- The routes' debug view: [#111](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/111); each waypoint asked as the
  walk asks it, decision 416.
- A session's special call made a dev-only query: decision 517, built in
  [#381](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/381).
