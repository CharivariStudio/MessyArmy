using Loum.Core;
using Loum.Ecs;

namespace Messy.Game;

/// <summary>
/// A walk a system's pass asked of the walk (decision 513) as a save holds it, waiting for the tick after the one it was
/// asked on: so one asked on the last tick before a save is given on the first tick after its load, as on the run that
/// never saved.
/// </summary>
/// <param name="Unit">The unit sent.</param>
/// <param name="To">Where to, in milli-tiles.</param>
[SavedTable]
internal record struct SentWalk(SimId Unit, Position To);

/// <summary>
/// The walks systems' passes asked of <see cref="Systems.MovementSystem"/> (decision 513), in the order they were
/// asked, each waiting for the tick after the one it was asked on: sim state the walk keeps beside its components,
/// which a save holds as a table of <see cref="SentWalk"/> rows (decision 449). Between two ticks it holds the last
/// tick's alone, each given on the next; a load's are given on its first. A save holds each unit's last walk alone, by
/// unit, the only one given: so what it holds doesn't hang on the order the passes sent different units in, which
/// follows their rows' (decision 402). A pass sending one unit from several rows, the last asked given, orders those
/// asks itself.
/// </summary>
internal sealed class SentWalks : ISavedTable<SentWalk>
{
    // Each walk asked and not yet given, in the order asked: its unit, its point, and the tick it was asked on, 0 for a
    // load's.
    private (SimId Unit, Position To, long Tick)[] _walks = new (SimId, Position, long)[16];
    private int _count;

    // Scratch, through a tick: the due walks' places, sorted by unit, then by the order they were asked (D5).
    private (long Unit, int Place)[] _due = new (long, int)[16];
    private int _dueCount;

    // Scratch, between two ticks: each unit's last walk's place, by unit, for a save. Apart from `_due`, so reading
    // `Count` in a debugger mid-tick changes nothing the tick reads.
    private (long Unit, int Place)[] _last = new (long, int)[16];

    /// <inheritdoc/>
    public int Width => 1;

    /// <inheritdoc/>
    public int Count => Last();

    /// <inheritdoc/>
    public void Write(Span<SentWalk> rows)
    {
        var count = Last();
        for (var i = 0; i < count; i++)
        {
            var (unit, to, _) = _walks[_last[i].Place];
            rows[i] = new SentWalk(unit, to);
        }
    }

    /// <summary>The walks a save held, a unit's last each: asked before the load's first tick, given on it.</summary>
    public void Load(ReadOnlySpan<SentWalk> rows)
    {
        foreach (var row in rows)
            Add(0, row.Unit, row.To);
    }

    /// <summary>A walk of <paramref name="unit"/> to <paramref name="to"/>, asked on tick <paramref name="tick"/>.</summary>
    /// <exception cref="InvalidOperationException"><paramref name="tick"/> is before the last walk's: not the asking pass's own.</exception>
    [ChangesSim]
    public void Add(long tick, SimId unit, Position to)
    {
        // The walks are kept in the order asked, so in tick order, which `Due` takes the due ones by.
        if (_count > 0 && tick < _walks[_count - 1].Tick)
        {
            throw new InvalidOperationException(
                $"A walk is sent with the tick of the pass asking it, not tick {tick} after one of tick {_walks[_count - 1].Tick} (decision 513)."
            );
        }
        if (_count == _walks.Length)
            Array.Resize(ref _walks, _walks.Length * 2);
        _walks[_count++] = (unit, to, tick);
    }

    /// <summary>
    /// Takes the walks asked before tick <paramref name="now"/>, the first ones asked, for <see cref="LastFor"/>: how many
    /// there are. Those asked on <paramref name="now"/> itself, by a pass before the walk's, wait for the next tick.
    /// </summary>
    public int Due(long now)
    {
        var due = 0;
        while (due < _count && _walks[due].Tick < now)
            due++;
        Sort(due, ref _due);
        _dueCount = due;
        return due;
    }

    /// <summary>The point of the last walk asked for <paramref name="unit"/> among those <see cref="Due"/> took, or none.</summary>
    public Position? LastFor(SimId unit)
    {
        int low = 0,
            high = _dueCount - 1,
            last = -1;
        while (low <= high) // the last place holding the unit
        {
            var middle = low + ((high - low) / 2);
            if (_due[middle].Unit <= unit.Value)
            {
                if (_due[middle].Unit == unit.Value)
                    last = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }
        return last < 0 ? null : _walks[_due[last].Place].To;
    }

    /// <summary>Lets go of the walks <see cref="Due"/> took, given or not: those asked since wait for the next tick.</summary>
    public void DropDue()
    {
        Array.Copy(_walks, _dueCount, _walks, 0, _count - _dueCount);
        _count -= _dueCount;
        _dueCount = 0;
    }

    // Between two ticks: the place of each unit's last walk, by unit, in `_last`; how many units there are.
    private int Last()
    {
        Sort(_count, ref _last);
        var units = 0;
        for (var i = 0; i < _count; i++)
        {
            if (units > 0 && _last[units - 1].Unit == _last[i].Unit)
                units--; // a later walk of the same unit: it's the one given
            _last[units++] = _last[i];
        }
        return units;
    }

    // The first `count` walks' places in `into`, grown to hold them, sorted by unit, then by the order they were asked.
    private void Sort(int count, ref (long Unit, int Place)[] into)
    {
        if (count > into.Length)
            Array.Resize(ref into, Math.Max(count, into.Length * 2));
        for (var i = 0; i < count; i++)
            into[i] = (_walks[i].Unit.Value, i);
        into.AsSpan(0, count)
            .Sort(static (a, b) => a.Unit != b.Unit ? a.Unit.CompareTo(b.Unit) : a.Place.CompareTo(b.Place));
    }
}
