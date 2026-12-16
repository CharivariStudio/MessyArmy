# Send orders

> [!NOTE]
> **Proposal, not built yet.** Tell us what you think on [#449](https://forgejo.nchomelab.ovh/Charivari/Messy/issues/449).

Each order is a method on `Sim` and returns the order, with its `Refused` event.

| Method | What it does |
|---|---|
| `MoveTo(id, point)` | Walks a unit to a point. |
| `Build(id, site)` | Sends a unit to build a site. |
| `Place(building, point)` | Places a building site. |
| `Remove(id)` | Takes a building off the map. |
| `SetTerrain(terrain, rect)` | Turns a rectangle of tiles to a terrain. |

A unit sends its own, from [its script](units.md):

```csharp
public override void _UnhandledInput(InputEvent e)
{
    if (e.IsActionPressed("move_order") && Sim.IsSelected(Id))
        Sim.MoveTo(Id, GetGlobalMousePosition());
}
```

## Know what became of an order

The order comes back, so the script reacts to it right there.

```csharp
var order = Sim.MoveTo(Id, GetGlobalMousePosition());
order.Refused += OnRefused;

private void OnRefused(string reason)
{
    Bubble.Text = Tr(reason);   // "move_unit.unreachable": "No way there."
}
```

Placing a building, from the Commander:

```csharp
var site = Sim.Place(Buildings.Warehouse, GetGlobalMousePosition());
site.Refused += OnPlaceRefused;

private void OnPlaceRefused(string reason)
{
    Message.Text = Tr(reason);   // "place_building.blocked": "Something's in the way."
}
```

**See also**, what works today: [Commands and rejections](../../manual/commands-and-rejections.md) and
[Instant feedback without rollback](../../manual/instant-feedback.md) in the Manual.

**Next:** [Show what's selected](selection-panel.md).
