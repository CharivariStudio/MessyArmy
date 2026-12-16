# Show what's selected

> [!NOTE]
> **Proposal, not built yet.** Tell us what you think on [#449](https://forgejo.nchomelab.ovh/Charivari/Messy/issues/449).

One panel in the HUD shows the selected building or unit:

```text
Main
├── ...
└── Hud (CanvasLayer)
    └── SelectionPanel (PanelContainer, SelectionPanel.cs)
        └── VBoxContainer
            ├── NameLabel (Label)
            └── Progress (ProgressBar)
```

It follows a site's [`Prop`s](buildings.md): their start value, then `Changed +=`, and `-=` when the selection changes.

```csharp
public partial class SelectionPanel : PanelContainer
{
    [Inject] internal ISim Sim { get; set; } = null!;
    [Export] public Label NameLabel { get; set; } = null!;
    [Export] public ProgressBar Progress { get; set; } = null!;

    private IConstructionSite? _site;

    public override void _Ready()
    {
        Sim.SelectionChanged += OnSelectionChanged;
        Hide();
    }

    private void OnSelectionChanged()
    {
        Unbind();
        var selected = Sim.SelectedNode;   // the selected SimNode2D, or null (nothing, or several)
        if (selected is null)
        {
            Hide();
            return;
        }
        Bind(selected);
    }

    private void Bind(SimNode2D node)
    {
        NameLabel.Text = "";
        if (node is ISelectable selectable)
        {
            NameLabel.Text = selectable.DisplayName;
        }
        Progress.Hide();
        if (node is IConstructionSite site)
        {
            _site = site;
            Progress.Value = site.Progress.Value;
            Progress.Visible = site.UnderConstruction.Value;
            site.Progress.Changed += OnProgressChanged;
            site.UnderConstruction.Changed += OnUnderConstructionChanged;
        }
        Show();
    }

    private void Unbind()
    {
        if (_site is null)
        {
            return;
        }
        _site.Progress.Changed -= OnProgressChanged;
        _site.UnderConstruction.Changed -= OnUnderConstructionChanged;
        _site = null;
    }

    private void OnProgressChanged(object sender, int progress, int oldProgress)
    {
        Progress.Value = progress;
    }

    private void OnUnderConstructionChanged(object sender, bool underConstruction, bool wasUnderConstruction)
    {
        Progress.Visible = underConstruction;
    }
}
```

Bind sets the bar from the site's current values first, so a finished building hides its bar the moment it's selected.

One panel serves the whole game: it binds to the selected building or unit, and unbinds when the selection changes.
When the selected entity goes (destroyed, or a new game), the selection is cleared first, so the panel unbinds before
the node is freed.

What the panel shows comes from the node, as the site's progress does: the game's `Unit` and `Building` say it, from
their typed look.

```csharp
public interface ISelectable                         // the game's own, beside IConstructionSite
{
    string DisplayName { get; }                      // not Name: Godot's Node has one already
    Texture2D? Icon { get; }
}

public partial class Unit : SimNode2D<UnitLook>, ISelectable
{
    public string DisplayName => Look.Name;
    public Texture2D? Icon => Look.Icon;
    // ...
}
```
