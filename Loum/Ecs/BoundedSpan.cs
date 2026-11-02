using Loum.Values;

namespace Loum.Ecs;

// A stat's views over a chunk's columns (decision 150): what a Bounded term gives the chunk, like a
// Span for a plain term.

/// <summary>
/// The stat of a chunk's rows, written in place: <c>chunk.Bounded[i].Change(-100)</c>, or
/// <c>foreach (var hunger in chunk.Bounded)</c>. Valid until the loop moves on, as a span is.
/// </summary>
public readonly ref struct BoundedSpan
{
    private readonly Span<int> _values;
    private readonly ReadOnlySpan<int> _min;
    private readonly ReadOnlySpan<int> _max;
    private readonly ReadOnlySpan<int> _flat;
    private readonly ReadOnlySpan<int> _percent;

    internal BoundedSpan(
        Span<int> values,
        ReadOnlySpan<int> min,
        ReadOnlySpan<int> max,
        ReadOnlySpan<int> flat,
        ReadOnlySpan<int> percent
    )
    {
        _values = values;
        _min = min[..values.Length]; // throws if a column is short: one check, then none per row
        _max = max[..values.Length];
        _flat = flat[..values.Length];
        _percent = percent[..values.Length];
    }

    /// <summary>The rows.</summary>
    public int Length => _values.Length;

    /// <summary>Row <paramref name="index"/>'s stat.</summary>
    public BoundedRef this[int index] =>
        new(ref _values[index], _min[index], _max[index], _flat[index], _percent[index]);

    /// <summary>The rows' stats, in order.</summary>
    public Enumerator GetEnumerator() => new(this);

    /// <summary>Walks the rows.</summary>
    public ref struct Enumerator
    {
        private readonly BoundedSpan _span;
        private int _index;

        internal Enumerator(BoundedSpan span)
        {
            _span = span;
            _index = -1;
        }

        /// <summary>The current row's stat.</summary>
        public readonly BoundedRef Current => _span[_index];

        /// <summary>Moves to the next row.</summary>
        public bool MoveNext() => ++_index < _span.Length;
    }
}

/// <summary>One unit's stat, in place: its stored value changes only through <see cref="Change"/>.</summary>
public readonly ref struct BoundedRef
{
    private readonly ref int _value;
    private readonly int _flat;
    private readonly int _percent;

    internal BoundedRef(ref int value, int min, int max, int flat, int percent)
    {
        _value = ref value;
        Min = min;
        Max = max;
        _flat = flat;
        _percent = percent;
    }

    /// <summary>
    /// The value as read (decision 152): the stored one with the unit's value modifiers, from
    /// <see cref="Min"/> to <see cref="Max"/>; what gauges, the UI and averages read.
    /// </summary>
    public int Value => Bounded.Read(_value, _flat, _percent, Min, Max);

    /// <summary>The stored value, before the value modifiers: what the decay and <see cref="Change"/> move.</summary>
    public int Base => _value;

    /// <summary>The unit's effective lowest value.</summary>
    public int Min { get; }

    /// <summary>The unit's effective highest value.</summary>
    public int Max { get; }

    /// <summary>
    /// Adds <paramref name="delta"/> (negative to take away) to the stored value, for good (an
    /// effect's <c>add:</c>, eating), kept within the unit's limits: no
    /// caller can leave a value out of range (decision 142), nor pass the wrong limits (150).
    /// </summary>
    public void Change(long delta) => _value = (int)Bounded.Changed(_value, delta, Min, Max); // within Min and Max: an int
}

/// <summary>The stat of a chunk's rows, read only. Valid until the loop moves on.</summary>
public readonly ref struct ReadOnlyBoundedSpan
{
    private readonly ReadOnlySpan<int> _values;
    private readonly ReadOnlySpan<int> _min;
    private readonly ReadOnlySpan<int> _max;
    private readonly ReadOnlySpan<int> _flat;
    private readonly ReadOnlySpan<int> _percent;

    internal ReadOnlyBoundedSpan(
        ReadOnlySpan<int> values,
        ReadOnlySpan<int> min,
        ReadOnlySpan<int> max,
        ReadOnlySpan<int> flat,
        ReadOnlySpan<int> percent
    )
    {
        _values = values;
        _min = min[..values.Length];
        _max = max[..values.Length];
        _flat = flat[..values.Length];
        _percent = percent[..values.Length];
    }

    /// <summary>The rows.</summary>
    public int Length => _values.Length;

    /// <summary>Row <paramref name="index"/>'s stat, copied.</summary>
    public Bounded this[int index] =>
        new(
            Bounded.Read(_values[index], _flat[index], _percent[index], _min[index], _max[index]),
            _min[index],
            _max[index],
            _values[index]
        );

    /// <summary>The rows' stats, in order.</summary>
    public Enumerator GetEnumerator() => new(this);

    /// <summary>Walks the rows.</summary>
    public ref struct Enumerator
    {
        private readonly ReadOnlyBoundedSpan _span;
        private int _index;

        internal Enumerator(ReadOnlyBoundedSpan span)
        {
            _span = span;
            _index = -1;
        }

        /// <summary>The current row's stat.</summary>
        public readonly Bounded Current => _span[_index];

        /// <summary>Moves to the next row.</summary>
        public bool MoveNext() => ++_index < _span.Length;
    }
}
