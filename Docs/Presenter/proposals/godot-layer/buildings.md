# Building sites

> [!NOTE]
> **Proposal, not built yet.** Tell us what you think on [#449](https://forgejo.nchomelab.ovh/Charivari/Messy/issues/449).

`Scenes/Buildings/Building.tscn` is the Prefab of every building type's [look](looks.md). The scaffold is art too: the
look holds it, **Scaffold** a scene, and the base instances it as `Scaffold`.

What a UI shows is a `Prop`, filled by a system; signals stay for one-off events. `Prop<T>` is SoftwareBrewer's
observable value: set its start value, then `Changed +=` a named method, and `-=` when you let go.

```csharp
using SoftwareBrewer.Properties;

public interface IConstructionSite                    // what any UI can bind to on a building site
{
    Prop<bool> UnderConstruction { get; }
    Prop<int> Progress { get; }                       // 0 to 100
}

public partial class Building : SimNode2D<BuildingLook>, IConstructionSite
{
    public Prop<bool> UnderConstruction { get; } = new();   // kept up to date by SiteSystem
    public Prop<int> Progress { get; } = new();             // kept up to date by SiteSystem

    public override void _Ready()
    {
        Scaffold.Visible = UnderConstruction.Value;   // Scaffold, built from Look.Scaffold
        UnderConstruction.Changed += OnUnderConstructionChanged;
    }

    private void OnUnderConstructionChanged(object sender, bool underConstruction, bool wasUnderConstruction)
    {
        Scaffold.Visible = underConstruction;
    }
}
```

## Who keeps the values up to date

`SiteSystem`, the game's, in [`MoveSystem`](units.md#who-moves-it)'s mould: one loop over the sites that changed this
frame.

```csharp
public partial class SiteSystem : Node
{
    [Inject] internal ISim Sim { get; set; } = null!;
    [Export] public SimSpawner2D Spawner { get; set; } = null!;

    public override void _Process(double delta)
    {
        foreach (var id in Sim.SitesChanged)   // only the sites that changed this frame, newly spawned ones included
        {
            if (Spawner.NodeOf(id) is IConstructionSite site)
            {
                site.UnderConstruction.Value = Sim.IsUnderConstruction(id);
                site.Progress.Value = Sim.ConstructionProgressOf(id);
            }
        }
    }
}
```

**Next:** [Send orders](send-orders.md).
