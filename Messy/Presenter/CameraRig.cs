using Godot;

namespace Messy.Presenter;

/// <summary>
/// The map's camera (#104): middle-drag or the arrow keys pan, the wheel zooms around the pointer. Only the view moves:
/// nothing here reaches the sim.
/// </summary>
public sealed partial class CameraRig : Camera2D
{
    private const float Step = 1.15f;
    private const float PanSpeed = 600;
    private bool _dragging;

    /// <summary>The closest zoom.</summary>
    [Export]
    public float MostZoom { get; set; } = 8;

    /// <summary>The farthest zoom.</summary>
    [Export]
    public float LeastZoom { get; set; } = 0.25f;

    /// <inheritdoc/>
    public override void _Process(double delta)
    {
        var direction = Input.GetVector("ui_left", "ui_right", "ui_up", "ui_down");
        Position += direction * PanSpeed * (float)delta / Zoom.X;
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
                Position -= motion.Relative / Zoom.X;
                break;
        }
    }

    // Zooms by `factor`, the point under the pointer staying under it.
    private void ZoomAt(float factor)
    {
        var fromCenter = GetViewport().GetMousePosition() - (GetViewportRect().Size / 2);
        var zoom = Mathf.Clamp(Zoom.X * factor, LeastZoom, MostZoom);
        Position += (fromCenter / Zoom.X) - (fromCenter / zoom);
        Zoom = new Vector2(zoom, zoom);
    }
}
