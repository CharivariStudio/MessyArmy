using Godot;
using Loum.Presentation;

namespace Messy.Presenter;

/// <summary>
/// One unit on the map (#116), placed by <see cref="UnitsView"/> at its foot, the point it stands on, by which Godot's
/// Y-sort orders it: a disc of its faction's colour centred there, the shape a click picks it by, a small marker
/// pointing the way it faces, and a ring while it's selected. A sprite takes its place later, its <see cref="Facing"/>
/// choosing its frame and its <see cref="Stride"/> stepping its walk cycle. Redrawn only when what it shows changes,
/// never as it moves.
/// </summary>
public sealed partial class UnitMarker : Node2D
{
    private bool _selected;
    private ScreenDirection _facing = ScreenDirection.South;

    /// <summary>Its faction's colour.</summary>
    public Color Color { get; init; }

    /// <summary>Its disc's radius across the screen, in the map's pixels.</summary>
    public float Radius { get; init; }

    /// <summary>
    /// Its disc's height over its width: 1, a circle on screen, for a unit with no body; 0.5 for one with a body, its
    /// disc the circle of its radius on the ground as the map's 2:1 projection draws it (decision 474).
    /// </summary>
    public float Squash { get; init; } = 1;

    /// <summary>Whether it's the selected unit, ringed.</summary>
    public bool Selected
    {
        get => _selected;
        set
        {
            if (_selected == value)
                return;
            _selected = value;
            QueueRedraw();
        }
    }

    /// <summary>
    /// The way it faces on screen, the nearest of eight to its drawn heading (#171), which turns toward the way it walks:
    /// south (toward the viewer) before its first move.
    /// </summary>
    public ScreenDirection Facing
    {
        get => _facing;
        set
        {
            if (_facing == value)
                return;
            _facing = value;
            QueueRedraw();
        }
    }

    /// <summary>
    /// How far it was drawn this frame, in the map's pixels (#171): for a walk cycle when its art comes, read by nothing
    /// yet.
    /// </summary>
    public float Stride { get; internal set; }

    /// <summary>Whether <paramref name="point"/>, in its parent's space, is on its disc.</summary>
    public bool Holds(Vector2 point)
    {
        var offset = point - Position;
        return (offset.X * offset.X) + (offset.Y * offset.Y / (Squash * Squash)) <= Radius * Radius;
    }

    /// <inheritdoc/>
    public override void _Draw()
    {
        DrawSetTransform(Vector2.Zero, 0, new Vector2(1, Squash)); // the disc flat on the ground for a body
        DrawCircle(Vector2.Zero, Radius, Color);
        DrawSetTransform(Vector2.Zero, 0, Vector2.One);
        // A small triangle past the disc's rim, toward the facing: one of eight, 45° apart clockwise from east.
        var toward = Vector2.Right.Rotated((int)_facing * Mathf.Pi / 4);
        var across = toward.Orthogonal() * Radius * 0.35f;
        DrawColoredPolygon(
            [toward * Radius * 1.45f, (toward * Radius * 0.95f) + across, (toward * Radius * 0.95f) - across],
            Colors.White
        );
        if (_selected)
            DrawArc(Vector2.Zero, Radius * 1.6f, 0, Mathf.Tau, 32, Colors.White, -1); // a hairline at any zoom
    }
}
