using Godot;
using Loum.GodotKit;
using Loum.GodotKit.Console;

namespace Messy.Presenter;

/// <summary>
/// The map's camera (#104, #116): middle-drag or the arrow keys pan, the wheel zooms around the pointer (unless that
/// would take the view's centre off the map). It starts on the map's centre with the whole map in view, and the view's
/// centre never leaves the map's diamond, fitted again to a restart's new map of another size (#403). Only the view
/// moves: nothing here reaches the sim.
/// </summary>
public sealed partial class CameraRig : Camera2D
{
    private const float Step = 1.15f;
    private const float PanSpeed = 600; // screen pixels a second
    private const float Margin = 0.95f; // of the view the whole map takes at the start
    private bool _dragging;
    private MapView? _map;
    private int _fitted; // the map's size the view was fitted to: 0 for none

    /// <summary>The map view it looks at: its projection and size.</summary>
    [Export]
    public NodePath Map { get; set; } = new("../Map");

    /// <summary>The closest zoom: a tile twice its art's size.</summary>
    [Export]
    public float MostZoom { get; set; } = 2;

    /// <summary>The farthest zoom.</summary>
    [Export]
    public float LeastZoom { get; set; } = 1f / 64;

    /// <inheritdoc/>
    public override void _Ready()
    {
        _map = GetNode<MapView>(Map);
        if (_map.Size == 0)
            return; // no map: its sim failed to start, and says so
        Fit();
    }

    // The map's centre in view, the whole map in it.
    private void Fit()
    {
        var (size, projection) = (_map!.Size, _map.Projection); // !: fitted once ready
        _fitted = size;
        Position = projection.TilesToScreen(size / 2.0, size / 2.0).ToVector2();
        // The map's diamond is size × W wide and size × H tall.
        var view = GetViewportRect().Size;
        var fit = Mathf.Min(view.X / (size * projection.TileWidth), view.Y / (size * projection.TileHeight)) * Margin;
        var zoom = Mathf.Clamp(fit, LeastZoom, MostZoom);
        Zoom = new Vector2(zoom, zoom);
    }

    /// <inheritdoc/>
    public override void _Process(double delta)
    {
        if (_map is { Size: > 0 } map && map.Size != _fitted)
            Fit(); // a restart's new map, of another size
        if (ConsoleView.Typing(this))
            return; // the arrow keys move the caret in the console's line, not the map
        var direction = Input.GetVector("ui_left", "ui_right", "ui_up", "ui_down");
        if (direction != Vector2.Zero)
            PanTo(Position + (direction * PanSpeed * (float)delta / Zoom.X));
    }

    /// <inheritdoc/>
    public override void _UnhandledInput(InputEvent @event)
    {
        switch (@event)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Middle } middle:
                _dragging = middle.Pressed;
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelUp, Pressed: true }:
                ZoomAt(Step);
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelDown, Pressed: true }:
                ZoomAt(1 / Step);
                break;
            case InputEventMouseMotion motion when _dragging:
                PanTo(Position - (motion.Relative / Zoom.X));
                break;
        }
    }

    // Zooms by `factor`, the point under the pointer staying under it: the view's centre is the camera's position, so
    // a point `fromCenter` screen pixels from it is `fromCenter / zoom` map pixels away, before and after. Near the
    // map's edge, keeping the view's centre on it may slide that point.
    private void ZoomAt(float factor)
    {
        var fromCenter = GetViewport().GetMousePosition() - (GetViewportRect().Size / 2);
        var zoom = Mathf.Clamp(Zoom.X * factor, LeastZoom, MostZoom);
        var position = Position + (fromCenter / Zoom.X) - (fromCenter / zoom);
        Zoom = new Vector2(zoom, zoom);
        PanTo(position);
    }

    // Moves the view's centre to `point`, kept on the map's diamond: clamped in the sim's space to the square of its
    // tiles, which the projection makes the diamond, then projected back.
    private void PanTo(Vector2 point)
    {
        if (_map is not { Size: > 0 })
            return;
        var projection = _map.Projection;
        var (x, y) = projection.ScreenToTiles(point.X, point.Y);
        var kept = projection.TilesToScreen(Math.Clamp(x, 0, _map.Size), Math.Clamp(y, 0, _map.Size)).ToVector2();
        if (kept != Position)
            Position = kept;
    }
}
