using Godot;
using Loum.Presentation;

namespace Loum.GodotKit;

/// <summary>Godot's side of <see cref="ScreenPoint"/> (#116): the projection works in doubles, Godot draws in floats.</summary>
internal static class ScreenPoints
{
    /// <summary>The point as Godot draws it, each coordinate rounded once to a float.</summary>
    public static Vector2 ToVector2(this ScreenPoint point) => new((float)point.X, (float)point.Y);
}
