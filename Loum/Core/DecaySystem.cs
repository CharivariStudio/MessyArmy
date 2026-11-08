using System.Numerics;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// Every stat's decay, every tick (decisions 143, 145 and 150): each unit loses its effective
/// rate's whole points, plus one when its remainder passes the period, and stays within its
/// effective limits. Run by the sim last (decision 149), after the stats system computed every
/// unit. One pass over the stats' columns, several units per SIMD instruction where the CPU has
/// them, with no <c>unsafe</c>; split over the workers (decision 182), each unit's rows its own. A
/// linked stat (decision 305) decays only on the units holding it, its trait's bit on, where their
/// template doesn't hold the trait from its data: the others' columns sleep.
/// </summary>
internal sealed class DecaySystem : ISystem, IPartJob
{
    [NotSimState("fixed at setup")]
    private readonly Query[] _stats; // one per stat key: a fixed target keeps the query cached, and its loop allocation-free

    [NotSimState("fixed at setup")]
    private readonly int[] _held; // by stat key: its trait's bit for a linked stat, else -1
    private readonly TraitBits? _bits; // null in a bare world: no linked stat
    private readonly Workers _workers;
    private readonly ChunkSet _set = new();

    /// <summary>One query per stat, a linked one's reading its trait's bit (decision 305).</summary>
    /// <param name="world">The world the stats are in.</param>
    /// <param name="keys">Every stat's key entity: one query each.</param>
    /// <param name="workers">The pool the pass splits over.</param>
    /// <param name="bits">The trait bits a linked stat is held by; null in a bare world.</param>
    /// <param name="linked">The linked stats (decision 305), with <paramref name="bits"/>; none in a bare world.</param>
    public DecaySystem(
        World world,
        IReadOnlyList<Entity> keys,
        Workers workers,
        TraitBits? bits = null,
        IReadOnlyList<SimContent.LinkedStat>? linked = null
    )
    {
        if (bits is null && linked is { Count: > 0 })
        {
            throw new ArgumentException(
                "A linked stat is held by a trait's bit: give the trait bits too.",
                nameof(linked)
            );
        }
        if (bits is not null && bits.LinkedCount != (linked?.Count ?? 0))
        {
            throw new ArgumentException(
                $"The bits hold {bits.LinkedCount} linked stat(s), {linked?.Count ?? 0} given: give the linked stats the bits were registered for.",
                nameof(linked)
            );
        }
        _workers = workers;
        _bits = bits;
        _stats = new Query[keys.Count];
        _held = new int[keys.Count];
        for (var k = 0; k < keys.Count; k++)
        {
            var stat = keys[k];
            _held[k] = -1;
            foreach (var l in linked ?? [])
            {
                if (l.Stat == stat)
                    _held[k] = l.Trait;
            }
            var query = world
                .Query()
                .With<StatValue>(stat, Access.ReadWrite) // 0
                .With<StatAcc>(stat, Access.ReadWrite) // 1
                .With<StatQ>(stat, Access.Read) // 2
                .With<StatR>(stat, Access.Read) // 3
                .With<StatEvery>(stat, Access.Read) // 4
                .With<StatMin>(stat, Access.Read) // 5
                .With<StatMax>(stat, Access.Read); // 6
            if (_held[k] >= 0)
            {
                query
                    .Optional(bits!.Own, Access.Read) // 7: !: linked stats come with bits
                    .Optional(bits.Template, Access.Read); // 8: on the prefab
            }
            query.Without<TypeOwnStats>(); // last, unread: a type's own, the type-stats pass's (decision 334)
            _stats[k] = query.Build();
        }
    }

    public void Run(in Tick tick) => _workers.Run(_stats, _set, this); // every stat in one dispatch (decision 189)

    void IPartJob.Run(Query.Chunk part, int tag, int worker)
    {
        var held = _held[tag];
        // Decision 305: masked where the template doesn't hold the linked stat's trait from its data.
        // !: linked stats come with bits.
        if (held >= 0 && part.IsSet(7) && part.IsSet(8) && !TraitBits.Test(part.SharedWords(8, _bits!.Template), held))
        {
            DecayHeld(
                part.Ints<StatValue>(0),
                part.Ints<StatAcc>(1),
                part.Ints<StatQ>(2),
                part.Ints<StatR>(3),
                part.Ints<StatEvery>(4),
                part.Ints<StatMin>(5),
                part.Ints<StatMax>(6),
                part.Words(7, _bits.Own),
                _bits.Own.Words,
                held >> 6,
                held & 63
            );
            return;
        }
        Decay(
            part.Ints<StatValue>(0),
            part.Ints<StatAcc>(1),
            part.Ints<StatQ>(2),
            part.Ints<StatR>(3),
            part.Ints<StatEvery>(4),
            part.Ints<StatMin>(5),
            part.Ints<StatMax>(6)
        );
    }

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

    /// <summary>
    /// <see cref="Decay"/> on a linked stat (decision 305): only the units holding it, those whose
    /// trait bit is on, `bit` of word `word` among each unit's `stride` trait words; the others'
    /// value and remainder kept, asleep. The same math, a vector's width of units at a time, then
    /// blended back by the units' bits; a run with no holder is skipped.
    /// </summary>
    internal static void DecayHeld(
        Span<int> value,
        Span<int> acc,
        ReadOnlySpan<int> q,
        ReadOnlySpan<int> r,
        ReadOnlySpan<int> every,
        ReadOnlySpan<int> min,
        ReadOnlySpan<int> max,
        ReadOnlySpan<ulong> traits,
        int stride,
        int word,
        int bit
    )
    {
        var n = value.Length;
        acc = acc[..n];
        q = q[..n];
        r = r[..n];
        every = every[..n];
        min = min[..n];
        max = max[..n];
        traits = traits[..(n * stride)];

        var i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            var width = Vector<int>.Count;
            // One trait word a unit (up to 64 traits, so `word` is 0): the run's words read as two
            // vectors of ulongs, their bit narrowed to the int lanes; otherwise lane by lane.
            var packed = stride == 1 && Vector<ulong>.Count * 2 == width;
            Span<int> lanes = stackalloc int[width];
            for (; i <= n - width; i += width)
            {
                Vector<int> held;
                if (packed)
                {
                    var low = Vector.ShiftRightLogical(new Vector<ulong>(traits[i..]), bit) & Vector<ulong>.One;
                    var high =
                        Vector.ShiftRightLogical(new Vector<ulong>(traits[(i + (width / 2))..]), bit)
                        & Vector<ulong>.One;
                    held = Vector.Narrow(-Vector.AsVectorInt64(low), -Vector.AsVectorInt64(high));
                }
                else
                {
                    for (var lane = 0; lane < width; lane++)
                        lanes[lane] = -(int)((traits[((i + lane) * stride) + word] >> bit) & 1);
                    held = new Vector<int>(lanes);
                }
                if (held == Vector<int>.Zero)
                    continue; // no holder in the run: nothing to wake
                var oldAcc = new Vector<int>(acc[i..]);
                var oldValue = new Vector<int>(value[i..]);
                var period = new Vector<int>(every[i..]);
                var sum = oldAcc + new Vector<int>(r[i..]);
                var over = Vector.GreaterThanOrEqual(sum, period);
                Vector.ConditionalSelect(held, sum - (over & period), oldAcc).CopyTo(acc[i..]);
                var next = oldValue - (new Vector<int>(q[i..]) - over);
                var kept = Vector.Max(new Vector<int>(min[i..]), Vector.Min(new Vector<int>(max[i..]), next));
                Vector.ConditionalSelect(held, kept, oldValue).CopyTo(value[i..]);
            }
        }
        for (; i < n; i++)
        {
            if (((traits[(i * stride) + word] >> bit) & 1) == 0)
                continue;
            var sum = acc[i] + r[i];
            var over = sum >= every[i] ? 1 : 0;
            acc[i] = sum - (over * every[i]);
            value[i] = Math.Max(min[i], Math.Min(max[i], value[i] - (q[i] + over)));
        }
    }
}
