using Godot;

namespace MessyArmy;

/// <summary>How a crowd is drawn, in one measure.</summary>
internal enum CrowdWay
{
    /// <summary>A <c>Sprite2D</c> an entity, each position set by one loop.</summary>
    Sprites,

    /// <summary>One <c>MultiMeshInstance2D</c>, an instance's transform set a call each.</summary>
    InstanceTransforms,

    /// <summary>One <c>MultiMeshInstance2D</c>, every transform written to a buffer and set in one call.</summary>
    OneBuffer,
}

/// <summary>
/// The crowd's system: each frame, one loop moves every entity and hands the positions to Godot, the way it was made
/// for (#429's step 7, decision 518's S8 crowd door).
/// </summary>
internal sealed partial class CrowdSystem : Node
{
    private const int Floats = 8; // a 2D instance's transform in a MultiMesh buffer: two rows of four floats

    private readonly CrowdWay _way;
    private readonly Vector2[] _positions = [];
    private readonly Sprite2D[] _sprites = [];
    private readonly MultiMesh? _multiMesh;
    private readonly float[] _buffer = [];

    /// <summary>Godot's constructor, for a scene: a system that draws nothing.</summary>
    public CrowdSystem() { }

    /// <summary>A system moving <paramref name="positions"/>, shown the way given.</summary>
    public CrowdSystem(CrowdWay way, Vector2[] positions, Sprite2D[] sprites, MultiMesh? multiMesh)
    {
        _way = way;
        _positions = positions;
        _sprites = sprites;
        _multiMesh = multiMesh;
        if (way == CrowdWay.OneBuffer)
        {
            _buffer = new float[positions.Length * Floats];
            for (var i = 0; i < positions.Length; i++)
            {
                _buffer[(i * Floats) + 0] = 1; // the x axis' x
                _buffer[(i * Floats) + 5] = 1; // the y axis' y
            }
        }
    }

    /// <summary>Moves every entity a quarter pixel and shows it.</summary>
    public override void _Process(double delta)
    {
        for (var i = 0; i < _positions.Length; i++)
        {
            var x = _positions[i].X + 0.25f;
            _positions[i] = new Vector2(x >= 1280 ? 0 : x, _positions[i].Y);
        }
        switch (_way)
        {
            case CrowdWay.Sprites:
                for (var i = 0; i < _sprites.Length; i++)
                    _sprites[i].Position = _positions[i];
                break;
            case CrowdWay.InstanceTransforms when _multiMesh is not null:
                for (var i = 0; i < _positions.Length; i++)
                    _multiMesh.SetInstanceTransform2D(i, new Transform2D(0, _positions[i]));
                break;
            case CrowdWay.OneBuffer when _multiMesh is not null:
                for (var i = 0; i < _positions.Length; i++)
                {
                    _buffer[(i * Floats) + 3] = _positions[i].X;
                    _buffer[(i * Floats) + 7] = _positions[i].Y;
                }
                RenderingServer.MultimeshSetBuffer(_multiMesh.GetRid(), _buffer.AsSpan());
                break;
        }
    }
}
