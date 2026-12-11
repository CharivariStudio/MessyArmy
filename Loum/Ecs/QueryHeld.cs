using System.ComponentModel;
using Loum.Interop;

namespace Loum.Ecs;

/// <summary>How a generated query's term names a presence of decision 511: held, perhaps held, or not held.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public enum HeldUse
{
    /// <summary>The rows hold it: a <c>Read</c>, a <c>Write</c> or a <c>With</c>.</summary>
    With,

    /// <summary>A row may hold it: an optional <c>Read</c>, its row's <c>Has</c> saying.</summary>
    Optional,

    /// <summary>The rows don't hold it: a <c>Without</c>.</summary>
    Without,
}

/// <summary>A query's term naming a presence of decision 511: its native term, how it names it, how it's held, whether it reads its stats and how.</summary>
internal sealed record HeldTerm(int Term, HeldUse Use, Held Held, bool Stats, Access Access);

public sealed partial class QueryBuilder
{
    private readonly List<HeldTerm> _held = [];

    /// <summary>
    /// A term naming <typeparamref name="T"/>, a named trait's component or a code tag held as bits (decision 511), as one
    /// native term whatever its storage: its tag for a table, the words on the entity holding its bit for bits, the walk
    /// then reading the bit row by row. With <paramref name="stats"/>, a trait's stats are read by
    /// <paramref name="access"/>, their columns taken once a chunk, never terms. For the code Loum.Generators writes.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// <typeparamref name="T"/> is neither; its trait isn't in the sim's data, or one of its stats; or the query is a
    /// view's and writes.
    /// </exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public QueryBuilder Held<T>(Access access, HeldUse use, bool stats)
        where T : unmanaged
    {
        var held =
            _world.HeldOf<T>()
            ?? throw new InvalidOperationException(
                $"{typeof(T).Name} is neither a named trait's component nor a [Tag] held as bits (decision 511)."
            );
        if (stats && held.Missing is { } missing)
            throw new InvalidOperationException(missing + ".");
        if (access is not (Access.Read or Access.ReadWrite))
            throw new ArgumentOutOfRangeException(nameof(access), "A held term is read, its stats read or written.");
        if (_readOnly && access != Access.Read)
        {
            throw new InvalidOperationException(
                "A query built from a WorldView reads only (decision 417): build one that writes from the World."
            );
        }
        var term = _terms.Count;
        if (held.Storage == Storage.Table)
        {
            var oper = use switch
            {
                HeldUse.Without => Oper.Not,
                HeldUse.Optional => Oper.Optional,
                _ => Oper.And,
            };
            Add(held.Tag, 0, Native.NoVar, Access.Read, oper, TermSource.Self);
        }
        else
        {
            // The words its bit is in on the entity itself: every holder has them, and the walk reads the bit row by row.
            var own = held.Sources[0].Component;
            var oper = use == HeldUse.With ? Oper.And : Oper.Optional;
            Add(own.Id, 0, Native.NoVar, Access.Read, oper, TermSource.Self, own.Words);
        }
        _held.Add(new HeldTerm(term, use, held, stats, access));
        return this;
    }
}

public sealed partial class Query
{
    // Decision 511: the terms naming a presence, in order, then every column they read that isn't a term (each trait's
    // stats, five ids each, then the word sets its bit is in), the place of each term's first among them, and the
    // relationship a type's companion is reached by. A chunk's columns are taken once, for a generated row loop.
    private HeldTerm[] _heldTerms = [];
    private ulong[] _heldIds = [];
    private int[] _heldFirst = [];
    private int[] _filters = []; // the terms stored as bits a row must or mustn't hold: those the walk reads
    private ulong _heldUp;

    // S1: the running loop's chunk's, taken by TakeHeld, read until the next chunk.
    private nint[] _heldColumns = [];
    private byte[] _heldSelf = [];
    private sbyte[] _heldAll = []; // by term: 1 every row holds it, 0 none, -1 a row's own bits say
    private int[] _heldSteps = []; // by term: a stat's step a row, 1 in the table, 0 on the companion
    private int[][] _heldValues = []; // by term: its stats copied from the type's companion holding them, when it does
    private sbyte _heldUniform = 1; // the chunk's rows: 1 all held as asked, 0 none, -1 a row's own bits say

    /// <summary>The terms naming a presence of decision 511, set when the query is built.</summary>
    internal void SetHeld(IReadOnlyList<HeldTerm> terms)
    {
        if (terms.Count == 0)
            return;
        _heldTerms = [.. terms];
        _heldFirst = new int[terms.Count];
        _heldValues = new int[terms.Count][];
        var ids = new List<ulong>();
        var filters = new List<int>();
        for (var k = 0; k < terms.Count; k++)
        {
            var term = terms[k];
            _heldFirst[k] = ids.Count;
            if (term.Stats)
                ids.AddRange(term.Held.Stats);
            foreach (var source in term.Held.Sources)
                ids.Add(source.Component.Id);
            if (term.Stats && term.Held.Owners.Count > 0)
                ids.Add(term.Held.Prefab); // which prefab's type holds the stats, read once a chunk
            _heldValues[k] = term.Stats ? new int[term.Held.Stats.Count] : [];
            if (term.Held.Up is { } up)
                _heldUp = up.Entity.Id;
            if (term.Held.Storage == Storage.Bits && term.Use != HeldUse.Optional)
                filters.Add(k);
        }
        if (ids.Count > Native.MaxColumns)
        {
            throw new InvalidOperationException(
                $"A query's named traits read {ids.Count} columns besides its terms, past the {Native.MaxColumns} a chunk gives (decision 511): split it."
            );
        }
        _heldIds = [.. ids];
        _filters = [.. filters];
        _heldColumns = new nint[_heldIds.Length];
        _heldSelf = new byte[_heldIds.Length];
        _heldAll = new sbyte[terms.Count];
        _heldSteps = new int[terms.Count];
    }

    /// <summary>
    /// Takes the columns loop <paramref name="loop"/>'s chunk holds for its held terms (decision 511), once a chunk,
    /// before its rows: each trait's stats from the chunk's table or else from its type's companion, and each bit's words.
    /// For generated code.
    /// </summary>
    /// <exception cref="InvalidOperationException">The loop has ended, or a row holding a trait holds none of its stats.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public void TakeHeld(int loop)
    {
        CheckLoop(loop);
        if (_heldIds.Length > 0)
        {
            Status.Check(
                Native.IterColumns(_world.Handle, Id, _heldIds, _heldUp, _heldColumns, _heldSelf),
                "Reading a chunk's held columns"
            );
        }
        for (var k = 0; k < _heldTerms.Length; k++)
        {
            var term = _heldTerms[k];
            var stats = term.Stats ? term.Held.Stats.Count : 0;
            var sources = _heldFirst[k] + stats;
            _heldAll[k] =
                term.Held.Storage == Storage.Table
                    ? (sbyte)((_chunk.SetMask & (1u << term.Term)) != 0 ? 1 : 0)
                    : SharedHolds(term, sources);
            if (stats > 0)
                TakeStats(k, term, sources + term.Held.Sources.Count);
        }
        // The chunk's rows all alike when no filtering term reads a row's own bits: one run of them all, or none.
        _heldUniform = 1;
        foreach (var k in _filters)
        {
            if (_heldAll[k] < 0)
            {
                _heldUniform = -1;
                break;
            }
            if ((_heldAll[k] == 1) != (_heldTerms[k].Use == HeldUse.With))
                _heldUniform = 0;
        }
    }

    // A held term's stats in the running chunk: its table's columns, a step a row; else the one value its type's companion
    // holds, its prefab's nearest type holding the trait through `shared` (decision 334), copied, a step of none. None when
    // no row of the chunk holds the trait, as Optional and bits allow.
    private void TakeStats(int k, HeldTerm term, int prefabAt)
    {
        var at = _heldFirst[k];
        _heldSteps[k] = _heldSelf[at] != 0 ? 1 : 0;
        if (_heldColumns[at] != 0 && _heldSelf[at] != 0)
            return; // the chunk's own columns: most chunks
        if (
            prefabAt < _heldColumns.Length
            && term.Held.Owners.Count > 0
            && _heldColumns[prefabAt] != 0
            && term.Held.Owners.TryGetValue(ChunkMemory.Value<ulong>(_heldColumns[prefabAt]), out var owner)
        )
        {
            var values = _heldValues[k];
            for (var i = 0; i < values.Length; i++)
                values[i] = _world.ReadInt(new Entity(owner), term.Held.Stats[i]);
            for (var i = 0; i < values.Length; i++)
                _heldColumns[at + i] = 0; // read from the copy: HeldColumn says so
            _heldSteps[k] = 0;
            _heldSelf[at] = 2; // the type's, copied
            return;
        }
        if (_heldColumns[at] == 0 && term.Use != HeldUse.Without && AnyHolds(k))
        {
            throw new InvalidOperationException(
                $"A chunk holding {term.Held.Name} holds none of its stats, its own or its type's (decision 511)."
            );
        }
    }

    // Whether some row of the running chunk holds held term `k`'s presence.
    private bool AnyHolds(int k)
    {
        if (_heldAll[k] >= 0)
            return _heldAll[k] == 1;
        for (var row = 0; row < _chunk.Count; row++)
        {
            if (Has(k, row))
                return true;
        }
        return false;
    }

    // A bit's shared words, its prefab's and its type's, held for every row: 1; else -1, each row's own words saying, or
    // 0 when the chunk has none.
    private sbyte SharedHolds(HeldTerm term, int at)
    {
        var word = term.Held.Bit >> 6;
        var mask = 1UL << (term.Held.Bit & 63);
        var own = false;
        for (var s = 0; s < term.Held.Sources.Count; s++)
        {
            var address = _heldColumns[at + s];
            if (address == 0)
                continue;
            if (_heldSelf[at + s] != 0)
            {
                // The rows' own words, Has reading them row by row; a prefab's or a type's words in the chunk's own
                // table are a chunk of prefabs or companions another term matched, which hold no trait as a unit does.
                own |= s == 0;
                continue;
            }
            var source = term.Held.Sources[s];
            if ((ChunkMemory.Column<ulong>(address, source.Component.Words)[source.Offset + word] & mask) != 0)
                return 1;
        }
        return own ? (sbyte)-1 : (sbyte)0;
    }

    /// <summary>
    /// The first row from <paramref name="from"/> of loop <paramref name="loop"/>'s chunk holding what its held terms
    /// ask (decision 511), and in <paramref name="end"/> the end of its run of such rows; -1 for none. Every row from
    /// <paramref name="from"/> when no term held as bits filters them: the chunk's one run. For generated code.
    /// </summary>
    /// <exception cref="InvalidOperationException">The loop has ended.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public int NextRun(int loop, int from, out int end)
    {
        CheckLoop(loop);
        var rows = _chunk.Count;
        end = rows;
        if (from >= rows || _heldUniform == 0)
            return -1;
        if (_heldUniform > 0)
            return from; // every row alike: the rest of the chunk one run
        for (var row = from; row < rows; row++)
        {
            if (!Holds(row))
                continue;
            var last = row + 1;
            while (last < rows && Holds(last))
                last++;
            end = last;
            return row;
        }
        return -1;
    }

    // Whether `row` of the running chunk holds what each term stored as bits asks: its bit, or not for a Without.
    private bool Holds(int row)
    {
        foreach (var k in _filters)
        {
            if (Has(k, row) != (_heldTerms[k].Use == HeldUse.With))
                return false;
        }
        return true;
    }

    // Whether `row` of the running chunk holds held term `k`'s presence.
    private bool Has(int k, int row)
    {
        var all = _heldAll[k];
        if (all >= 0)
            return all == 1;
        var term = _heldTerms[k];
        var at = _heldFirst[k] + (term.Stats ? term.Held.Stats.Count : 0);
        var own = term.Held.Sources[0];
        var words = own.Component.Words;
        var column = ChunkMemory.Column<ulong>(_heldColumns[at], _chunk.Count * words);
        return (column[(row * words) + own.Offset + (term.Held.Bit >> 6)] & (1UL << (term.Held.Bit & 63))) != 0;
    }

    /// <summary>Whether row <paramref name="row"/> of loop <paramref name="loop"/>'s chunk holds held term <paramref name="held"/>'s presence: an optional one's. For generated code.</summary>
    /// <exception cref="InvalidOperationException">The loop has ended.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool HeldHas(int loop, int held, int row)
    {
        CheckLoop(loop);
        return Has(held, row);
    }

    /// <summary>
    /// Part <paramref name="part"/> of stat <paramref name="stat"/> of held term <paramref name="held"/> at loop
    /// <paramref name="loop"/>'s chunk's first row, written in place (0 its value, 1 its Min, 2 its Max, 3 and 4 its
    /// modifiers' sums); a step of <see cref="HeldStep"/> a row; none when the chunk lacks it. For generated code.
    /// </summary>
    /// <exception cref="InvalidOperationException">The loop has ended, or the query reads only.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ref int HeldStat(int loop, int held, int stat, int part)
    {
        if (ReadOnly || _heldTerms[held].Access != Access.ReadWrite)
            throw new InvalidOperationException("This query reads the trait's stats only: write them with Write<T>.");
        CheckLoop(loop);
        ArgumentOutOfRangeException.ThrowIfNegative(part);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(part, 4);
        var at = _heldFirst[held];
        var place = at + (stat * 5) + part;
        if ((_heldColumns[place] != 0 && _heldSelf[place] != 1) || _heldSelf[at] == 2)
        {
            throw new InvalidOperationException(
                $"{_heldTerms[held].Held.Name}'s stats here are its type's, held through `shared`: the type's own stats change in the types' pass, never through a unit's row (decision 334)."
            );
        }
        return ref HeldColumn(loop, held, stat, part);
    }

    /// <summary>As <see cref="HeldStat"/>, read only. For generated code.</summary>
    /// <exception cref="InvalidOperationException">The loop has ended.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ref readonly int ReadHeldStat(int loop, int held, int stat, int part) =>
        ref HeldColumn(loop, held, stat, part);

    private ref int HeldColumn(int loop, int held, int stat, int part)
    {
        CheckLoop(loop);
        ArgumentOutOfRangeException.ThrowIfNegative(part);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(part, 4);
        var at = _heldFirst[held];
        var place = (stat * 5) + part;
        if (_heldSelf[at] == 2)
            return ref _heldValues[held][place]; // its type's, copied once a chunk
        var address = _heldColumns[at + place];
        return ref address == 0 ? ref ChunkMemory.Nothing<int>() : ref ChunkMemory.Value<int>(address);
    }

    /// <summary>Held term <paramref name="held"/>'s stats' step a row in loop <paramref name="loop"/>'s chunk: 1 in its table, 0 on its type's companion. For generated code.</summary>
    /// <exception cref="InvalidOperationException">The loop has ended.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public int HeldStep(int loop, int held)
    {
        CheckLoop(loop);
        return _heldSteps[held];
    }

    // The rows holding what the terms stored as bits ask, counted by a walk of the chunks: what Count says of a query
    // whose native terms match more rows than it gives.
    private int CountHeld()
    {
        if (_looping)
        {
            throw new InvalidOperationException(
                "This query names a trait held as bits, so Count walks its rows, which its own running loop forbids: count after the loop (decision 511)."
            );
        }
        var loop = Begin();
        try
        {
            var count = 0;
            while (Next(loop))
            {
                if (_chunk.Count == 0)
                    continue;
                TakeHeld(loop);
                for (var start = NextRun(loop, 0, out var end); start >= 0; start = NextRun(loop, end, out end))
                    count += end - start;
            }
            return count;
        }
        finally
        {
            End(loop);
        }
    }

    private void CheckLoop(int loop)
    {
        if (!_looping || loop != _loop)
        {
            throw new InvalidOperationException(
                "This enumerator's loop has ended (a copy of an enumerator, used after its loop): iterate the query with "
                    + "foreach, and don't keep or copy its enumerator (decision 57)."
            );
        }
    }
}
