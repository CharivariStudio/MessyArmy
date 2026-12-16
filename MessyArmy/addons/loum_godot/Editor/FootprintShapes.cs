#if TOOLS
using Godot;
using Loum.Presentation;

namespace Loum.GodotKit.Editor;

/// <summary>
/// An element's footprint as its artist drew it (#143, decision 437): the collision shapes of its scene's
/// <c>StaticBody2D</c> nodes, read as the sim's grid takes them. Godot's whole part of the footprint: each shape's size
/// and its nodes' transforms read here, the rings cut by <see cref="ShapeOutlines"/> and turned into milli-tiles by
/// <see cref="Isometric.ShapeVertex"/>, both Loum's, so a Unity tool reading its own colliders gives the same vertices.
/// The scene is drawn round its origin, the point the element stands on (decision 444). A shape each of the list
/// <see cref="Loum.Values.Shapes"/> holds (decision 439): a <c>CollisionPolygon2D</c>'s polygon as one ring, concave or
/// not; a <c>RectangleShape2D</c>'s four corners; a <c>CircleShape2D</c> or a <c>CapsuleShape2D</c> cut into
/// <see cref="ShapeOutlines.CurveVertices"/> vertices; a <c>ConvexPolygonShape2D</c>'s points. A disabled shape is
/// left out. The editor tool and the smoke run's staleness check both read them here.
/// </summary>
internal static class FootprintShapes
{
    /// <summary>
    /// The shapes of <paramref name="scene"/>'s static bodies, in the order of its nodes, each one ring of whole
    /// milli-tiles from the element's origin: empty when it has none.
    /// </summary>
    /// <exception cref="InvalidOperationException">A body holds a shape no ring describes (a segment, a line), a shape lies under a node Godot places apart, or the root is turned, scaled or skewed: it says which.</exception>
    public static (int X, int Y)[][][] Read(PackedScene scene, Isometric projection)
    {
        ArgumentNullException.ThrowIfNull(scene);
        var root = scene.Instantiate(); // not in the tree: no script of it runs
        try
        {
            return Read(root, projection);
        }
        finally
        {
            root.Free();
        }
    }

    /// <summary>
    /// The shapes of the static bodies under <paramref name="root"/>, a scene's root as it is now (the one the editor
    /// edits, #149), as <see cref="Read(PackedScene, Isometric)"/> reads a scene's.
    /// </summary>
    /// <exception cref="InvalidOperationException">As <see cref="Read(PackedScene, Isometric)"/>.</exception>
    public static (int X, int Y)[][][] Read(Node root, Isometric projection)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(projection);
        // Its root stands where the game places it, its own position never read; turned, scaled or skewed, it would
        // turn its shapes in the game but not here: refused rather than read two ways.
        if (root is Node2D own && (own.Rotation != 0 || own.Skew != 0 || own.Scale != Vector2.One))
        {
            throw new InvalidOperationException(
                $"`{Named(root)}`'s root `{root.Name}` is turned, scaled or skewed: leave the root as it is, and turn or scale the shapes, or a node under it, instead."
            );
        }
        var shapes = new List<(int X, int Y)[][]>();
        foreach (var body in root.FindChildren("*", nameof(StaticBody2D), recursive: true, owned: false))
        {
            foreach (var child in body.GetChildren())
            {
                if (Ring(root, child) is { } ring)
                    shapes.Add([ShapeOutlines.Vertices(projection, ring)]);
            }
        }
        return [.. shapes];
    }

    // The scene a root is the root of, as a message names it: its file, or its name when it has none.
    private static string Named(Node root) => root.SceneFilePath is { Length: > 0 } file ? file : root.Name;

    // A shape node's ring in pixels round the scene's origin; null for a node that's no shape, or a disabled one.
    private static ScreenPoint[]? Ring(Node root, Node node)
    {
        switch (node)
        {
            case CollisionPolygon2D { Disabled: false, BuildMode: CollisionPolygon2D.BuildModeEnum.Segments } segments:
                throw new InvalidOperationException(
                    $"`{root.GetPathTo(segments)}` is built as segments, which enclose nothing: set its Build Mode to Solids."
                );
            case CollisionPolygon2D { Disabled: false } polygon:
                return ShapeOutlines.Polygon(Points(polygon.Polygon), ToRoot(root, polygon));
            case CollisionShape2D { Disabled: false, Shape: { } shape } holder:
                var to = ToRoot(root, holder);
                return shape switch
                {
                    RectangleShape2D rectangle => ShapeOutlines.Rectangle(rectangle.Size.X, rectangle.Size.Y, to),
                    CircleShape2D circle => ShapeOutlines.Circle(circle.Radius, to),
                    CapsuleShape2D capsule => ShapeOutlines.Capsule(capsule.Radius, capsule.Height, to),
                    ConvexPolygonShape2D convex => ShapeOutlines.Polygon(Points(convex.Points), to),
                    _ => throw new InvalidOperationException(
                        $"`{root.GetPathTo(holder)}` is a {shape.GetClass()}, which encloses nothing: draw the footprint as a polygon, a rectangle, a circle or a capsule."
                    ),
                };
            default:
                return null;
        }
    }

    // Godot's points, each float as the double it is.
    private static ScreenPoint[] Points(Vector2[] points)
    {
        var converted = new ScreenPoint[points.Length];
        for (var i = 0; i < points.Length; i++)
            converted[i] = new ScreenPoint(points[i].X, points[i].Y);
        return converted;
    }

    // The node's transform into the scene's origin: its own, then each parent's up to the root, the root's own place
    // left out (it's where the element stands). Built from each node's parts, never Godot's float matrices, so a
    // quarter turn is exact (Affine.Of). A node Godot places apart from its parent (top level, or under a node that
    // isn't 2D) is refused: its place in the scene isn't its place on the element.
    private static Affine ToRoot(Node root, Node node)
    {
        var to = Affine.Identity;
        for (var at = node; at != root; at = at.GetParent())
        {
            if (at is not Node2D { TopLevel: false } placed)
            {
                throw new InvalidOperationException(
                    $"`{root.GetPathTo(node)}` lies under `{root.GetPathTo(at)}`, which Godot places apart from the scene: keep the shapes under 2D nodes that follow their parents."
                );
            }
            to = to.Then(
                Affine.Of(
                    placed.Position.X,
                    placed.Position.Y,
                    placed.Rotation,
                    placed.Scale.X,
                    placed.Scale.Y,
                    placed.Skew
                )
            );
        }
        return to;
    }
}
#endif
