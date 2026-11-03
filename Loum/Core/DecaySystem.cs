using System.Numerics;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// Every stat's decay, every tick (decisions 143, 145 and 150): each unit loses its effective
/// rate's whole points, plus one when its remainder passes the period, and stays within its
/// effective limits. Run by the sim last (decision 149), after the stats system computed every
/// unit. One pass over the stats' columns, several units per SIMD instruction where the CPU has
/// them, with no <c>unsafe</c>; split over the workers (decision 182), each unit's rows its own.
/// </summary>
internal sealed class DecaySystem : ISystem, IPartJob
{
    private readonly Query[] _stats; // one per stat key: a fixed target keeps the query cached, and its loop allocation-free
    private readonly Workers _workers;
    private readonly ChunkSet _set = new();

    public DecaySystem(World world, IReadOnlyList<Entity> keys, Workers workers)
    {
        _workers = workers;
        _stats = new Query[keys.Count];
        for (var k = 0; k < keys.Count; k++)
        {
            var stat = keys[k];
            _stats[k] = world
                .Query()
                .With<StatValue>(stat, Access.ReadWrite) // 0
                .With<StatAcc>(stat, Access.ReadWrite) // 1
                .With<StatQ>(stat, Access.Read) // 2
                .With<StatR>(stat, Access.Read) // 3
                .With<StatEvery>(stat, Access.Read) // 4
                .With<StatMin>(stat, Access.Read) // 5
                .With<StatMax>(stat, Access.Read) // 6
                .Build();
        }
    }

    public void Run(in Tick tick) => _workers.Run(_stats, _set, this); // every stat in one dispatch (decision 189)

    void IPartJob.Run(Query.Chunk part, int tag, int worker) =>
        Decay(
            part.Ints<StatValue>(0),
            part.Ints<StatAcc>(1),
            part.Ints<StatQ>(2),
            part.Ints<StatR>(3),
            part.Ints<StatEvery>(4),
            part.Ints<StatMin>(5),
            part.Ints<StatMax>(6)
        );

    /// <summary>
    /// One tick of decay on columns of equal length: <c>Acc += R</c>; at <c>Every</c> or past it,
    /// <c>Acc -= Every</c> and one point more is lost; the value then lost <c>Q</c> (and that
    /// point), kept within <c>Min</c> and <c>Max</c>. Vectors first, then the rest one by one,
    /// with the same math.
    /// </summary>
    internal static void Decay(
        Span<int> value,
        Span<int> acc,
        ReadOnlySpan<int> q,
        ReadOnlySpan<int> r,
        ReadOnlySpan<int> every,
        ReadOnlySpan<int> min,
        ReadOnlySpan<int> max
    )
    {
        var n = value.Length;
        acc = acc[..n]; // throws if a column is short; after these, the JIT drops the checks per row
        q = q[..n];
        r = r[..n];
        every = every[..n];
        min = min[..n];
        max = max[..n];

        var i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            var width = Vector<int>.Count;
            for (; i <= n - width; i += width)
            {
                var period = new Vector<int>(every[i..]);
                var sum = new Vector<int>(acc[i..]) + new Vector<int>(r[i..]);
                var over = Vector.GreaterThanOrEqual(sum, period); // -1 in each lane at or past the period
                (sum - (over & period)).CopyTo(acc[i..]);
                var lost = new Vector<int>(q[i..]) - over;
                var next = new Vector<int>(value[i..]) - lost;
                Vector.Max(new Vector<int>(min[i..]), Vector.Min(new Vector<int>(max[i..]), next)).CopyTo(value[i..]);
            }
        }
        for (; i < n; i++)
        {
            var sum = acc[i] + r[i];
            // Every is never 0 here: the stats system computed every unit first (decisions 146 and 149).
            var over = sum >= every[i] ? 1 : 0;
            acc[i] = sum - (over * every[i]);
            value[i] = Math.Max(min[i], Math.Min(max[i], value[i] - (q[i] + over)));
        }
    }
}
