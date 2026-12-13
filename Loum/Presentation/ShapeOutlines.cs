namespace Loum.Presentation;

/// <summary>
/// Turns an engine's collision shapes into rings of points, for an editor tool that writes map objects' footprints:
/// read each shape's size and its node's transform (<see cref="Affine"/>) from the engine, get the shape's ring here,
/// then the ring's footprint vertices with <see cref="Vertices"/>, which <see cref="Loum.Values.Footprints"/> takes. It
/// knows no engine, so every engine's tool cuts a circle the same way, and the same shape gives the same points on
/// every machine. Points are in a presenter's pixels round the object's origin, the point it stands on, x right and y
/// down.
/// </summary>
/// <remarks>
/// Decisions 437 and 444. Only <c>+</c>, <c>−</c>, <c>×</c> and <c>÷</c> of doubles, from literal constants, so that
/// every machine gives the same points: a circle's vertices come from a table, never from <see cref="Math.Cos"/>.
/// </remarks>
public static class ShapeOutlines
{
    /// <summary>
    /// The vertices a circle or a capsule is cut into: a regular polygon inside it, a quarter turn holding 8.
    /// </summary>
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

    /// <summary>A rectangle centred on its node: its four corners, through its node's transform.</summary>
    /// <param name="width">Its width, in pixels before the transform.</param>
    /// <param name="height">Its height, in pixels before the transform.</param>
    /// <param name="to">
    /// Its node's transform into the object's origin: its own, then each parent's up to the object's root, the root's
    /// own place left out.
    /// </param>
    public static ScreenPoint[] Rectangle(double width, double height, Affine to)
    {
        var (x, y) = (width / 2, height / 2);
        return [to.Apply(-x, -y), to.Apply(x, -y), to.Apply(x, y), to.Apply(-x, y)];
    }

    /// <summary>
    /// A circle centred on its node: <see cref="CurveVertices"/> vertices on it, through its node's transform.
    /// </summary>
    /// <param name="radius">Its radius, in pixels before the transform.</param>
    /// <param name="to">
    /// Its node's transform into the object's origin: its own, then each parent's up to the object's root, the root's
    /// own place left out.
    /// </param>
    public static ScreenPoint[] Circle(double radius, Affine to) => Capsule(radius, 2 * radius, to);

    /// <summary>
    /// A capsule along its node's y, its ends half-circles (Godot's <c>CapsuleShape2D</c>, Unity's vertical
    /// <c>CapsuleCollider2D</c> with its size's y): a circle's <see cref="CurveVertices"/> vertices, the upper half
    /// moved up and the lower down by half the straight part, through its node's transform. A height below the
    /// diameter gives the circle.
    /// </summary>
    /// <param name="radius">Its ends' radius, in pixels before the transform.</param>
    /// <param name="height">Its length from end to end, in pixels before the transform.</param>
    /// <param name="to">
    /// Its node's transform into the object's origin: its own, then each parent's up to the object's root, the root's
    /// own place left out.
    /// </param>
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

    /// <summary>A polygon's points through its node's transform: one ring, concave or not.</summary>
    /// <param name="points">Its points, as its node holds them.</param>
    /// <param name="to">
    /// Its node's transform into the object's origin: its own, then each parent's up to the object's root, the root's
    /// own place left out.
    /// </param>
    public static ScreenPoint[] Polygon(ReadOnlySpan<ScreenPoint> points, Affine to)
    {
        var ring = new ScreenPoint[points.Length];
        for (var i = 0; i < points.Length; i++)
            ring[i] = to.Apply(points[i].X, points[i].Y);
        return ring;
    }

    /// <summary>
    /// A ring of points as a footprint's ring, in milli-tiles round the object's origin, as
    /// <see cref="Loum.Values.Footprints"/> takes it: each point's <see cref="Isometric.ShapeVertex"/>.
    /// </summary>
    /// <param name="projection">The map's projection, which the ring's pixels are in.</param>
    /// <param name="ring">
    /// The ring, from <see cref="Rectangle"/>, <see cref="Circle"/>, <see cref="Capsule"/> or <see cref="Polygon"/>.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="projection"/> is null.</exception>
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
/// A node's 2D transform, in doubles, for <see cref="ShapeOutlines"/>: a point <c>(x, y)</c> goes to
/// <c>(Xx·x + Yx·y + Ox, Xy·x + Yy·y + Oy)</c>, the columns its x axis, its y axis and its origin, as an engine's 2D
/// transforms hold it. Build one from each node's parts with <see cref="Of"/>, never from the engine's float matrix (a
/// quarter turn is exact only that way), and chain a child's to its parent's with <see cref="Then"/>.
/// </summary>
/// <remarks>Decision 437.</remarks>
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

    /// <summary>The transform that moves nothing.</summary>
    public static Affine Identity { get; } = new(1, 0, 0, 1, 0, 0);

    /// <summary>
    /// A node's transform from its parts, as Godot's <c>Node2D</c> builds it: scaled, skewed, turned, then moved. A
    /// rotation, or a rotation plus skew, within a millionth of a radian of a quarter turn is that turn exactly, so a
    /// shape turned a quarter gives the same points on every machine.
    /// </summary>
    /// <remarks>
    /// A quarter turn's sine and cosine are 0 or ±1: only another angle goes through <see cref="Math.Sin"/> and
    /// <see cref="Math.Cos"/>, whose last bit a platform may round otherwise.
    /// </remarks>
    /// <param name="x">Where it moves the node's origin along x, in pixels.</param>
    /// <param name="y">Where it moves the node's origin along y, in pixels.</param>
    /// <param name="rotation">Its turn, in radians, clockwise on screen.</param>
    /// <param name="scaleX">Its scale along its x axis.</param>
    /// <param name="scaleY">Its scale along its y axis.</param>
    /// <param name="skew">Its skew, in radians, as Godot's <c>Node2D.Skew</c>.</param>
    public static Affine Of(double x, double y, double rotation, double scaleX, double scaleY, double skew = 0)
    {
        var (cos, sin) = Turn(rotation);
        var (skewCos, skewSin) = Turn(rotation + skew);
        return new Affine(cos * scaleX, sin * scaleX, -skewSin * scaleY, skewCos * scaleY, x, y);
    }

    /// <summary>A point through this transform.</summary>
    /// <param name="x">The point along x, in the node's own pixels.</param>
    /// <param name="y">The point along y, in the node's own pixels.</param>
    public ScreenPoint Apply(double x, double y) => new((Xx * x) + (Yx * y) + Ox, (Xy * x) + (Yy * y) + Oy);

    /// <summary>This transform, then <paramref name="outer"/>: a child's, then its parent's.</summary>
    /// <param name="outer">The transform applied after this one: the parent's.</param>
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
