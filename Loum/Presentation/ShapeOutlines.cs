namespace Loum.Presentation;

/// <summary>
/// An engine's collision shapes as rings of points (decision 437): what an editor tool hands <see cref="Loum.Values.Footprints"/>
/// after <see cref="Isometric.ShapeVertex"/>. It knows no engine: a tool reads each shape's size and its node's
/// transform from its own engine and asks for the ring here, so every engine's tool cuts a circle the same way. Points
/// are in a presenter's pixels round the element's origin, the point it stands on (decision 444), x right and y down. Only
/// <c>+</c>, <c>−</c>, <c>×</c> and <c>÷</c> of doubles, from literal constants, so the same shape gives the same
/// points on every machine: a circle's vertices come from a table, never from <see cref="Math.Cos"/>.
/// </summary>
public static class ShapeOutlines
{
    /// <summary>The vertices a circle or a capsule is cut into: a regular polygon inside it, a quarter turn holding 8.</summary>
    public const int CurveVertices = 32;

    // cos((2k + 1) × π / 32) for k = 0 to 7: the first quarter's vertices, none on an axis, so a capsule's two halves
    // split between vertices. The sine of the k-th is the cosine of the (7 − k)-th, the same literal, so the table is
    // exactly symmetric.
    private static readonly double[] Quarter =
    [
        0.9951847266721969,
        0.9569403357322088,
        0.881921264348355,
        0.773010453362737,
        0.6343932841636455,
        0.4713967368259978,
        0.29028467725446233,
        0.0980171403295606,
    ];

    /// <summary>A rectangle <paramref name="width"/> by <paramref name="height"/> centred on its node: its four corners, through <paramref name="to"/>.</summary>
    public static ScreenPoint[] Rectangle(double width, double height, Affine to)
    {
        var (x, y) = (width / 2, height / 2);
        return [to.Apply(-x, -y), to.Apply(x, -y), to.Apply(x, y), to.Apply(-x, y)];
    }

    /// <summary>A circle of <paramref name="radius"/> centred on its node: <see cref="CurveVertices"/> vertices on it, through <paramref name="to"/>.</summary>
    public static ScreenPoint[] Circle(double radius, Affine to) => Capsule(radius, 2 * radius, to);

    /// <summary>
    /// A capsule along its node's y, <paramref name="height"/> from end to end, its ends half-circles of
    /// <paramref name="radius"/> (Godot's <c>CapsuleShape2D</c>, Unity's vertical <c>CapsuleCollider2D</c> with its
    /// size's y): a circle's <see cref="CurveVertices"/> vertices, the upper half moved up and the lower down by
    /// half the straight part, through <paramref name="to"/>. A height below the diameter is the circle.
    /// </summary>
    public static ScreenPoint[] Capsule(double radius, double height, Affine to)
    {
        var straight = Math.Max(0, (height / 2) - radius);
        var ring = new ScreenPoint[CurveVertices];
        for (var j = 0; j < CurveVertices; j++)
        {
            var (c, s) = Unit(j);
            var (x, y) = (radius * c, radius * s);
            ring[j] = to.Apply(x, y < 0 ? y - straight : y + straight);
        }
        return ring;
    }

    /// <summary>A polygon's own points, as its node holds them, through <paramref name="to"/>: one ring, concave or not.</summary>
    public static ScreenPoint[] Polygon(ReadOnlySpan<ScreenPoint> points, Affine to)
    {
        var ring = new ScreenPoint[points.Length];
        for (var i = 0; i < points.Length; i++)
            ring[i] = to.Apply(points[i].X, points[i].Y);
        return ring;
    }

    /// <summary>A ring of points as a footprint's ring (<see cref="Loum.Values.Footprints"/>): each its <see cref="Isometric.ShapeVertex"/>.</summary>
    public static (int X, int Y)[] Vertices(Isometric projection, ReadOnlySpan<ScreenPoint> ring)
    {
        ArgumentNullException.ThrowIfNull(projection);
        var vertices = new (int X, int Y)[ring.Length];
        for (var i = 0; i < ring.Length; i++)
            vertices[i] = projection.ShapeVertex(ring[i].X, ring[i].Y);
        return vertices;
    }

    // The j-th vertex of the unit circle, at (2j + 1) × π / 32, clockwise on screen from just below east: by quarter
    // turns of the first quarter's, exactly.
    private static (double Cos, double Sin) Unit(int j)
    {
        var i = j % 8;
        var (c, s) = (Quarter[i], Quarter[7 - i]);
        return (j / 8) switch
        {
            0 => (c, s),
            1 => (-s, c),
            2 => (-c, -s),
            _ => (s, -c),
        };
    }
}

/// <summary>
/// A node's 2D transform, in doubles (decision 437): a point <c>(x, y)</c> goes to <c>(Xx·x + Yx·y + Ox, Xy·x + Yy·y +
/// Oy)</c>, the columns its x axis, its y axis and its origin, as an engine's 2D transforms hold it.
/// </summary>
/// <param name="Xx">The x axis' x.</param>
/// <param name="Xy">The x axis' y.</param>
/// <param name="Yx">The y axis' x.</param>
/// <param name="Yy">The y axis' y.</param>
/// <param name="Ox">The origin's x.</param>
/// <param name="Oy">The origin's y.</param>
public readonly record struct Affine(double Xx, double Xy, double Yx, double Yy, double Ox, double Oy)
{
    // How near a quarter turn an angle counts as it, in radians: an engine's quarter turn is π/2 in floats, a few 1e-8
    // from it, and no artist turns a shape by a millionth of a radian.
    private const double QuarterSlack = 1e-6;

    /// <summary>Nothing moved.</summary>
    public static Affine Identity { get; } = new(1, 0, 0, 1, 0, 0);

    /// <summary>
    /// A node's transform from its parts, as Godot's <c>Node2D</c> builds it: scaled, skewed, turned by
    /// <paramref name="rotation"/> radians clockwise on screen, then moved to (<paramref name="x"/>, <paramref name="y"/>).
    /// A rotation or a rotation plus skew within a millionth of a radian of a quarter turn is that turn exactly, its
    /// sine and cosine 0 or ±1: only another angle goes through <see cref="Math.Sin"/> and <see cref="Math.Cos"/>,
    /// whose last bit a platform may round otherwise.
    /// </summary>
    public static Affine Of(double x, double y, double rotation, double scaleX, double scaleY, double skew = 0)
    {
        var (cos, sin) = Turn(rotation);
        var (skewCos, skewSin) = Turn(rotation + skew);
        return new Affine(cos * scaleX, sin * scaleX, -skewSin * scaleY, skewCos * scaleY, x, y);
    }

    /// <summary>A point through it.</summary>
    public ScreenPoint Apply(double x, double y) => new((Xx * x) + (Yx * y) + Ox, (Xy * x) + (Yy * y) + Oy);

    /// <summary>This transform, then <paramref name="outer"/>: a child's, then its parent's.</summary>
    public Affine Then(Affine outer) =>
        new(
            (outer.Xx * Xx) + (outer.Yx * Xy),
            (outer.Xy * Xx) + (outer.Yy * Xy),
            (outer.Xx * Yx) + (outer.Yx * Yy),
            (outer.Xy * Yx) + (outer.Yy * Yy),
            (outer.Xx * Ox) + (outer.Yx * Oy) + outer.Ox,
            (outer.Xy * Ox) + (outer.Yy * Oy) + outer.Oy
        );

    // An angle's cosine and sine, a quarter turn's exactly.
    private static (double Cos, double Sin) Turn(double angle)
    {
        var quarters = Math.Round(angle / (Math.PI / 2));
        if (Math.Abs(angle - (quarters * (Math.PI / 2))) <= QuarterSlack)
        {
            return (((long)quarters % 4 + 4) % 4) switch
            {
                0 => (1, 0),
                1 => (0, 1),
                2 => (-1, 0),
                _ => (0, -1),
            };
        }
        return (Math.Cos(angle), Math.Sin(angle));
    }
}
