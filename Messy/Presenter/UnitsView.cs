using Godot;
using Loum.Presentation;
using Messy.Game;

namespace Messy.Presenter;

/// <summary>
/// Messy's units (#104): each drawn as a disc of its faction's look color, at its position interpolated between the
/// last two ticks. Left click selects the unit under the pointer, right click sends the selected one there
/// (<see cref="MoveUnit"/>, through the session's envelope). Reads the snapshot only.
/// </summary>
public sealed partial class UnitsView : Node2D
{
    private const float Radius = 0.35f; // in tiles
    private MessySimHost? _host;
    private Color?[] _colors = []; // by template: its faction's look color, none for a template with no colored faction
    private int _checked; // the slots below it have a color

    /// <summary>The host whose snapshot it draws.</summary>
    [Export]
    public NodePath Host { get; set; } = new("../Sim");

    /// <summary>A tile's side, in pixels: the map's.</summary>
    [Export]
    public float TileSize { get; set; } = 16;

    /// <summary>The selected unit's slot, or -1.</summary>
    public int Selected { get; private set; } = -1;

    /// <inheritdoc/>
    public override void _Ready()
    {
        _host = GetNode<MessySimHost>(Host);
        if (!_host.Running)
            return; // it failed to start, and says so
        _colors = FactionColors(_host.Session.Looks);
        Check();
    }

    // Each template's color: its faction's look color (the template's `is`), one color a faction (#104).
    private static Color?[] FactionColors(ContentLooks looks)
    {
        var colors = new Color?[looks.Count];
        for (var template = 0; template < looks.Count; template++)
        {
            var faction = looks.ParentOf(template);
            if (faction != ContentLooks.None && looks.TryColor(faction, "color", out var color))
                colors[template] = new Color(color.Red / 255f, color.Green / 255f, color.Blue / 255f);
        }
        return colors;
    }

    // Each unit, once, as it gets its slot (slots are given in order, a unit's template never changes): one whose
    // faction has no color stops the game, loudly. Which color it should take instead is the designer's question, not
    // this view's.
    private void Check()
    {
        var snapshot = _host!.Session.Snapshot; // !: called once ready
        for (; _checked < snapshot.Count; _checked++)
        {
            if (!snapshot.Templates.Has(_checked))
                continue; // gone already: nothing to draw
            var template = snapshot.Templates.Current(_checked);
            if (template == ContentLooks.None || _colors[template] is null)
            {
                GD.PushError("A unit's faction has no `color` in its look: give every faction one in GD.yaml.");
                GetTree().Quit(1);
                return;
            }
        }
    }

    /// <inheritdoc/>
    public override void _Process(double delta)
    {
        if (_host is not { Running: true })
            return;
        Check();
        QueueRedraw();
    }

    /// <inheritdoc/>
    public override void _Draw()
    {
        if (_host is not { Running: true })
            return;
        var snapshot = _host.Session.Snapshot;
        var positions = _host.Positions;
        var alpha = _host.Alpha;
        for (var slot = 0; slot < snapshot.Count; slot++)
        {
            if (slot >= _checked || !positions.Has(slot) || !snapshot.Templates.Has(slot))
                continue; // not checked yet, drawn once it is; or gone
            var at = At(slot, alpha);
            var color = _colors[snapshot.Templates.Current(slot)].GetValueOrDefault(); // checked: it has one
            DrawCircle(at, Radius * TileSize, color);
            if (slot == Selected)
                DrawArc(at, Radius * TileSize * 1.6f, 0, Mathf.Tau, 24, Colors.White, 2);
        }
    }

    /// <summary>The unit's position in pixels, <paramref name="alpha"/> of the way from the tick before to the last.</summary>
    public Vector2 At(int slot, float alpha)
    {
        var positions = _host!.Positions; // !: called once ready
        var previous = positions.Previous(slot);
        var current = positions.Current(slot);
        return new Vector2(Space.Tiles(previous.X, current.X, alpha), Space.Tiles(previous.Y, current.Y, alpha))
            * TileSize;
    }

    /// <inheritdoc/>
    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventMouseButton { Pressed: true } click || _host is not { Running: true })
            return;
        var at = GetLocalMousePosition();
        switch (click.ButtonIndex)
        {
            case MouseButton.Left:
                Selected = UnitAt(at);
                GetViewport().SetInputAsHandled();
                break;
            case MouseButton.Right when Selected >= 0:
                Send(Selected, at);
                GetViewport().SetInputAsHandled();
                break;
        }
    }

    /// <summary>Sends the unit in <paramref name="slot"/> to <paramref name="pixels"/>, converted once to milli-tiles.</summary>
    public void Send(int slot, Vector2 pixels)
    {
        var session = _host!.Session; // !: called once ready
        var to = new Position(Space.MilliTiles(pixels.X / TileSize), Space.MilliTiles(pixels.Y / TileSize));
        session.Send(new MoveUnit(session.Snapshot.IdOf(slot), to));
    }

    // The unit nearest the point within its disc, or -1.
    private int UnitAt(Vector2 pixels)
    {
        var snapshot = _host!.Session.Snapshot; // !: input reaches it once ready
        var best = -1;
        var nearest = Radius * TileSize * 1.5f;
        for (var slot = 0; slot < snapshot.Count; slot++)
        {
            if (!_host.Positions.Has(slot))
                continue;
            var distance = At(slot, _host.Alpha).DistanceTo(pixels);
            if (distance <= nearest)
            {
                nearest = distance;
                best = slot;
            }
        }
        return best;
    }
}
