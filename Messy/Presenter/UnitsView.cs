using System.Diagnostics.CodeAnalysis;
using Godot;
using Loum.GodotKit;
using Loum.Presentation;
using Messy.Game;

namespace Messy.Presenter;

/// <summary>
/// Messy's units (#104, #116): each a <see cref="UnitMarker"/> of its faction's look colour, at its position
/// interpolated in the sim's space between the last two ticks, then projected; ordered by screen depth by Godot's
/// Y-sort, so a unit lower on screen is drawn over one above it. Left click selects the unit whose drawn disc is under
/// the pointer, the one in front where two overlap; right click sends the selected one to the point under the pointer
/// (<see cref="MoveUnit"/>, through the session's envelope), the projection's inverse giving its milli-tiles at any
/// zoom and pan. Reads the snapshot only.
/// </summary>
public sealed partial class UnitsView : Node2D
{
    private const float Radius = 0.35f; // a unit's disc, in tile heights
    private MessySimHost? _host;
    private Isometric? _projection;
    private Color?[] _colors = []; // by template: its faction's look color, none for a template with no colored faction
    private UnitMarker?[] _markers = []; // by slot, in slot order in the tree: none for a slot not checked yet
    private int _checked; // the slots below it have a marker

    /// <summary>The host whose snapshot it draws.</summary>
    [Export]
    public NodePath Host { get; set; } = new("../Sim");

    /// <summary>The map view, whose projection places the units.</summary>
    [Export]
    public NodePath Map { get; set; } = new("../Map");

    /// <summary>The selected unit's slot, or -1.</summary>
    public int Selected { get; private set; } = -1;

    /// <summary>Whether it draws units: its sim runs and its map has a projection (its tile set didn't fail).</summary>
    [MemberNotNullWhen(true, nameof(_projection), nameof(_host))]
    public bool Shown => _projection is not null && _host is { Running: true };

    /// <summary>The map's projection: from <c>_Ready</c> on.</summary>
    public Isometric Projection =>
        _projection
        ?? throw new InvalidOperationException("The projection comes with the map: read it from _Ready on.");

    /// <inheritdoc/>
    public override void _Ready()
    {
        YSortEnabled = true; // each marker by its foot's depth, its children (a sprite, later) with it
        _host = GetNode<MessySimHost>(Host);
        var map = GetNode<MapView>(Map);
        if (map.Size == 0)
            return; // its sim or its tile set failed, and says so
        _projection = map.Projection;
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

    // Each unit, once, as it gets its slot (slots are given in order, a unit's template never changes): a marker made
    // and placed. One whose faction has no color stops the game, loudly. Which color it should take instead is the
    // designer's question, not this view's.
    private void Check()
    {
        var snapshot = _host!.Session.Snapshot; // !: called once ready
        if (_markers.Length < snapshot.Count)
            Array.Resize(ref _markers, Math.Max(snapshot.Count, _markers.Length * 2));
        for (; _checked < snapshot.Count; _checked++)
        {
            if (!snapshot.Templates.Has(_checked))
                continue; // gone already: nothing to draw
            var template = snapshot.Templates.Current(_checked);
            if (template == ContentLooks.None || _colors[template] is not { } color)
            {
                GD.PushError(
                    "A unit's faction has no `color` in its look: give every faction one in the data (Messy/Data/units.yaml)."
                );
                GetTree().Quit(1);
                return;
            }
            var marker = new UnitMarker { Color = color, Radius = Radius * Projection.TileHeight };
            AddChild(marker);
            _markers[_checked] = marker;
            Place(_checked, _host.Alpha);
        }
    }

    /// <inheritdoc/>
    public override void _Process(double delta)
    {
        if (!Shown)
            return;
        Check();
        var alpha = _host.Alpha;
        for (var slot = 0; slot < _checked; slot++)
            Place(slot, alpha);
    }

    // The unit's marker where the unit is drawn this frame, facing its last move, ringed if selected; hidden once the
    // unit is gone.
    private void Place(int slot, float alpha)
    {
        if (_markers[slot] is not { } marker)
            return;
        var positions = _host!.Positions; // !: called once ready
        marker.Visible = positions.Has(slot) && _host.Session.Snapshot.Templates.Has(slot);
        if (!marker.Visible)
            return;
        marker.Position = At(slot, alpha);
        var (previous, current) = (positions.Previous(slot), positions.Current(slot));
        if (previous != current) // standing, it keeps its facing
            marker.Facing = Isometric.Facing((long)current.X - previous.X, (long)current.Y - previous.Y);
        marker.Selected = slot == Selected;
    }

    /// <summary>
    /// The unit's position in the map's pixels, <paramref name="alpha"/> of the way from the tick before to the last:
    /// interpolated in the sim's space, then projected.
    /// </summary>
    public Vector2 At(int slot, float alpha)
    {
        var positions = _host!.Positions; // !: called once ready
        var (previous, current) = (positions.Previous(slot), positions.Current(slot));
        return Projection
            .TilesToScreen(Space.Tiles(previous.X, current.X, alpha), Space.Tiles(previous.Y, current.Y, alpha))
            .ToVector2();
    }

    /// <summary>The way the unit in <paramref name="slot"/> faces on screen, for its sprite.</summary>
    /// <exception cref="ArgumentOutOfRangeException">No unit is drawn in that slot.</exception>
    public ScreenDirection Facing(int slot) =>
        (uint)slot < (uint)_checked && _markers[slot] is { } marker
            ? marker.Facing
            : throw new ArgumentOutOfRangeException(nameof(slot), slot, "No unit is drawn in that slot.");

    /// <inheritdoc/>
    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventMouseButton { Pressed: true } || !Shown)
            return;
        var click = (InputEventMouseButton)MakeInputLocal(@event); // in the map's pixels, through the camera
        switch (click.ButtonIndex)
        {
            case MouseButton.Left:
                Selected = UnitAt(click.Position);
                GetViewport().SetInputAsHandled();
                break;
            case MouseButton.Right when Selected >= 0:
                Send(Selected, click.Position);
                GetViewport().SetInputAsHandled();
                break;
        }
    }

    // Sends the unit in `slot` to `point`, in the map's pixels, converted once to milli-tiles.
    private void Send(int slot, Vector2 point)
    {
        var session = _host!.Session; // !: input reaches it once ready
        var (x, y) = Projection.ScreenToMilliTiles(point.X, point.Y);
        session.Send(new MoveUnit(session.Snapshot.IdOf(slot), new Position(x, y)));
    }

    // The unit whose drawn disc holds the point, the one in front where several do, or -1. In front is what Godot's
    // Y-sort draws last: the lowest foot on screen, and of two at the same depth the later in the tree, the later slot.
    private int UnitAt(Vector2 point)
    {
        var picked = -1;
        var depth = float.NegativeInfinity;
        for (var slot = 0; slot < _checked; slot++)
        {
            if (_markers[slot] is { Visible: true } marker && marker.Holds(point) && marker.Position.Y >= depth)
                (picked, depth) = (slot, marker.Position.Y);
        }
        return picked;
    }
}
