# Units

> [!NOTE]
> **Proposal, not built yet.** Tell us what you think on [#449](https://forgejo.nchomelab.ovh/Charivari/Messy/issues/449).

`Scenes/Units/Unit.tscn` is a `Node2D` with this script, `Scripts/Units/Unit.cs`, the Prefab of every unit type's
[look](looks.md):

```csharp
public partial class Unit : SimNode2D<UnitLook>        // Id and Look, typed, come with the base
{
    [Inject] internal ISim Sim { get; set; } = null!;

    public override void _Ready()
    {
        Spine.GetAnimationState().SetAnimation(Look.Spine.Idle, true, 0);   // Spine: built from Look.Spine
        MovingChanged += OnMovingChanged;
    }

    private void OnMovingChanged(bool walking)
    {
        if (walking)
            Spine.GetAnimationState().SetAnimation(Look.Spine.Walk, true, 0);
        else
            Spine.GetAnimationState().SetAnimation(Look.Spine.Idle, true, 0);
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e.IsActionPressed("move_order") && Sim.IsSelected(Id))
            Sim.MoveTo(Id, GetGlobalMousePosition());
    }
}
```

`SimNode2D<UnitLook>` gives the node its `Id` and its `Look`, typed: `goblin.tres` for a goblin, fixed for the node's
life. `Spine` is the `SpineSprite` made from `Look.Spine`: the skeleton set, ready to play.

## Who moves it

The script never sets `Position`: `MoveSystem` does, in one loop over the units that moved, and raises `MovingChanged`
for those that started or stopped. It's the kit's, short enough to read or replace (the signal left out here):

```csharp
public partial class MoveSystem : Node                  // the kit's, readable and replaceable
{
    [Inject] internal ISim Sim { get; set; } = null!;
    [Export] public SimSpawner2D Spawner { get; set; } = null!;

    public override void _Process(double delta)
    {
        foreach (var id in Sim.Moved)                    // only the units that moved this frame
        {
            var node = Spawner.NodeOf(id);
            if (node.FollowsSim)
            {
                node.Position = Sim.PositionOf(id);
            }
        }
    }
}
```

`PositionOf` is where the sim has the unit this frame, smoothed between ticks; setting `Position` yourself doesn't move
the unit in the sim. To move a unit's node yourself, untick its **Follows Sim** in the inspector: `MoveSystem` then
leaves its `Position` to your script.

**Next:** [Building sites](buildings.md).
