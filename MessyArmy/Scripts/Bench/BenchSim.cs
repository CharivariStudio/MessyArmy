using Godot;

namespace MessyArmy;

/// <summary>An entity's id as the sim gives it, the shape of <c>SimId</c>: a record struct over a <c>long</c>.</summary>
internal readonly record struct BenchId(long Value);

/// <summary>
/// The stand-in for <c>ISim</c>'s per-frame read (decision 518's <c>PositionOf(id)</c>), behind an interface as the
/// injected service is, so a node's <c>_Process</c> pays the interface call it would.
/// </summary>
internal interface IBenchSim
{
    /// <summary>Where <paramref name="id"/> is drawn this frame.</summary>
    Vector2 PositionOf(BenchId id);
}

/// <summary>The read by slot alone: an id is its slot plus one, an array read.</summary>
internal sealed class SlotSim(Vector2[] positions) : IBenchSim
{
    /// <inheritdoc/>
    public Vector2 PositionOf(BenchId id) => positions[(int)id.Value - 1];
}

/// <summary>The read as <c>Snapshot.SlotOf</c> finds a slot today: a <c>Dictionary</c> lookup, then the array.</summary>
internal sealed class LookupSim : IBenchSim
{
    private readonly Dictionary<BenchId, int> _slots; // looked up only
    private readonly Vector2[] _positions;

    /// <summary>A read over <paramref name="positions"/>, each slot's id its slot plus one.</summary>
    public LookupSim(Vector2[] positions)
    {
        _positions = positions;
        _slots = new Dictionary<BenchId, int>(positions.Length);
        for (var slot = 0; slot < positions.Length; slot++)
            _slots.Add(new BenchId(slot + 1), slot);
    }

    /// <inheritdoc/>
    public Vector2 PositionOf(BenchId id) => _positions[_slots[id]];
}

/// <summary>
/// The host's frame, stood in for: each frame it moves the walking entities and lists their slots, as the placement's
/// change list (decision 518's <c>Sim.Moved</c>) would, before any node's <c>_Process</c>.
/// </summary>
internal sealed class WalkingFrame(Vector2[] positions, int walkingOneIn)
{
    private const float Width = 1280;

    /// <summary>The slots moved this frame, the first <see cref="MovedCount"/> of them.</summary>
    public int[] Moved { get; } = new int[positions.Length];

    /// <summary>How many slots moved this frame.</summary>
    public int MovedCount { get; private set; }

    /// <summary>Where an entity starts: a grid over a 1280 by 720 screen.</summary>
    public static Vector2 Start(int slot, int count)
    {
        var columns = (int)Math.Ceiling(Math.Sqrt(count * 16.0 / 9));
        var step = Width / columns;
        return new Vector2((slot % columns) * step, (slot / columns) * step);
    }

    /// <summary>Moves every walking entity a quarter pixel right, wrapping at the screen's edge.</summary>
    public void Step()
    {
        var moved = 0;
        for (var slot = 0; slot < positions.Length; slot += walkingOneIn)
        {
            var x = positions[slot].X + 0.25f;
            positions[slot] = new Vector2(x >= Width ? 0 : x, positions[slot].Y);
            Moved[moved++] = slot;
        }
        MovedCount = moved;
    }
}
