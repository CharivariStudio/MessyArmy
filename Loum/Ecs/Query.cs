using System.ComponentModel;
using System.Text;
using Loum.Interop;

namespace Loum.Ecs;

/// <summary>How a system uses a term's component.</summary>
public enum Access
{
    /// <summary>Written when owned, read when shared (Flecs' default).</summary>
    Default = Native.InoutDefault,

    /// <summary>Read only.</summary>
    Read = Native.InoutIn,

    /// <summary>Written only, never read.</summary>
    Write = Native.InoutOut,

    /// <summary>Read and written, as a span is.</summary>
    ReadWrite = Native.InoutInout,
}

/// <summary>Where a term's component may come from.</summary>
public enum Source
{
    /// <summary>The entity, or up its <c>is</c> chain for shared components.</summary>
    Default = Native.SourceDefault,

    /// <summary>The entity itself only.</summary>
    Self = Native.SourceSelf,
}

/// <summary>
/// A query variable, such as <c>$need</c>: every term that uses the same one matches the same
/// value. Made by <see cref="QueryBuilder.Var"/>, and only meaningful in that builder's query.
/// </summary>
public readonly struct QueryVar
{
    internal readonly int Index;

    internal QueryVar(int index) => Index = index;
}

/// <summary>
/// Builds a query from ids and variables, never names, so it works in every build:
/// <code>
/// var builder = world.Query();
/// var need = builder.Var();
/// using var query = builder.With&lt;NeedValue&gt;(need).With&lt;NeedLimits&gt;(need).Build();
/// </code>
/// The generators emit these same calls from a system's declaration; games reach it only through
/// that generated code (<see cref="QueryRegistration"/>, decision 48).
/// </summary>
public sealed class QueryBuilder
{
    private readonly World _world;
    private readonly List<LoumTerm> _terms = [];
    private readonly List<int> _words = []; // each term's size in words, 0 for a typed one
    private int _vars;

    internal QueryBuilder(World world) => _world = world;

    /// <summary>A new variable for this query.</summary>
    public QueryVar Var()
    {
        if (_vars == Native.MaxVars)
            throw new InvalidOperationException($"A query has at most {Native.MaxVars} variables.");
        return new QueryVar(_vars++);
    }

    /// <summary>The component <typeparamref name="T"/>.</summary>
    public QueryBuilder With<T>(Access access = Access.Default, Source source = Source.Default)
        where T : unmanaged => Add(_world.Id<T>(), 0, Native.NoVar, access, Oper.And, source);

    /// <summary>The pair (<typeparamref name="T"/>, <paramref name="target"/>).</summary>
    public QueryBuilder With<T>(Entity target, Access access = Access.Default, Source source = Source.Default)
        where T : unmanaged => Add(_world.Id<T>(), TargetOf(target), Native.NoVar, access, Oper.And, source);

    /// <summary>The pair (<typeparamref name="T"/>, <paramref name="var"/>): one match per value.</summary>
    public QueryBuilder With<T>(QueryVar var, Access access = Access.Default, Source source = Source.Default)
        where T : unmanaged => Add(_world.Id<T>(), 0, var.Index, access, Oper.And, source);

    /// <summary>Matches with or without <typeparamref name="T"/>.</summary>
    public QueryBuilder Optional<T>(Access access = Access.Default, Source source = Source.Default)
        where T : unmanaged => Add(_world.Id<T>(), 0, Native.NoVar, access, Oper.Optional, source);

    /// <summary>Matches with or without the pair (<typeparamref name="T"/>, <paramref name="target"/>).</summary>
    public QueryBuilder Optional<T>(Entity target, Access access = Access.Default, Source source = Source.Default)
        where T : unmanaged => Add(_world.Id<T>(), TargetOf(target), Native.NoVar, access, Oper.Optional, source);

    /// <summary>Matches with or without the pair (<typeparamref name="T"/>, <paramref name="var"/>).</summary>
    public QueryBuilder Optional<T>(QueryVar var, Access access = Access.Default, Source source = Source.Default)
        where T : unmanaged => Add(_world.Id<T>(), 0, var.Index, access, Oper.Optional, source);

    /// <summary>The component of words <paramref name="component"/> (decision 203).</summary>
    internal QueryBuilder With(WordsComponent component, Access access = Access.Default, Source source = Source.Default)
    {
        _world.CheckWords(component);
        return Add(component.Id, 0, Native.NoVar, access, Oper.And, source, component.Words);
    }

    /// <summary>Matches with or without the component of words <paramref name="component"/>.</summary>
    internal QueryBuilder Optional(
        WordsComponent component,
        Access access = Access.Default,
        Source source = Source.Default
    )
    {
        _world.CheckWords(component);
        return Add(component.Id, 0, Native.NoVar, access, Oper.Optional, source, component.Words);
    }

    /// <summary>Matches only entities without <typeparamref name="T"/>.</summary>
    public QueryBuilder Without<T>(Source source = Source.Default)
        where T : unmanaged => Add(_world.Id<T>(), 0, Native.NoVar, Access.Default, Oper.Not, source);

    /// <summary>Matches only entities without the pair (<typeparamref name="T"/>, <paramref name="target"/>).</summary>
    public QueryBuilder Without<T>(Entity target, Source source = Source.Default)
        where T : unmanaged => Add(_world.Id<T>(), TargetOf(target), Native.NoVar, Access.Default, Oper.Not, source);

    /// <summary>Matches only entities without the pair (<typeparamref name="T"/>, <paramref name="var"/>).</summary>
    public QueryBuilder Without<T>(QueryVar var, Source source = Source.Default)
        where T : unmanaged => Add(_world.Id<T>(), 0, var.Index, Access.Default, Oper.Not, source);

    /// <summary>
    /// The stat (decision 150) paired with <paramref name="var"/>, as five terms: its value, read
    /// or written by <paramref name="access"/>, and its effective limits and value modifiers, read. For the code
    /// Loum.Generators writes for a <c>Bounded</c> term; the chunk reads it with
    /// <see cref="Query.Chunk.Stat"/> or <see cref="Query.Chunk.ReadStat"/>.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public QueryBuilder Stat(QueryVar var, Access access)
    {
        CheckStatAccess(access);
        return With<StatValue>(var, access)
            .With<StatMin>(var, Access.Read)
            .With<StatMax>(var, Access.Read)
            .With<StatFlat>(var, Access.Read)
            .With<StatPercent>(var, Access.Read);
    }

    /// <summary>The stat paired with <paramref name="target"/>, as <see cref="Stat(QueryVar, Access)"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public QueryBuilder Stat(Entity target, Access access)
    {
        CheckStatAccess(access);
        return With<StatValue>(target, access)
            .With<StatMin>(target, Access.Read)
            .With<StatMax>(target, Access.Read)
            .With<StatFlat>(target, Access.Read)
            .With<StatPercent>(target, Access.Read);
    }

    // A pair's target crosses as its id, and 0 means "not a pair" (loum_ecs.h): Entity.None would
    // quietly make the term the component alone. The world's pair calls refuse it too.
    private static ulong TargetOf(Entity target) =>
        target.IsNone
            ? throw new ArgumentException(
                "A pair's target is an entity, not Entity.None: for the component alone, leave the target out.",
                nameof(target)
            )
            : target.Id;

    private static void CheckStatAccess(Access access)
    {
        if (access is not (Access.Read or Access.ReadWrite))
            throw new ArgumentOutOfRangeException(nameof(access), "A stat is read, or read and written.");
    }

    /// <summary>Creates the query in the world.</summary>
    public Query Build()
    {
        var terms = _terms.ToArray();
        Status.Check(Native.QueryNew(_world.Handle, terms, out var query), "Creating a query");
        return new Query(_world, query, Array.ConvertAll(terms, term => term.First), [.. _words]);
    }

    private QueryBuilder Add(ulong first, ulong second, int var, Access access, Oper oper, Source source, int words = 0)
    {
        if (_terms.Count == Native.MaxTerms)
            throw new InvalidOperationException($"A query has at most {Native.MaxTerms} terms.");
        _terms.Add(
            new LoumTerm
            {
                First = first,
                Second = second,
                SecondVar = var,
                InOut = (int)access,
                Oper = (int)oper,
                Source = (int)source,
            }
        );
        _words.Add(words);
        return this;
    }

    private enum Oper
    {
        And = Native.OperAnd,
        Optional = Native.OperOptional,
        Not = Native.OperNot,
    }
}

/// <summary>
/// A query of a world: an entity of it, freed with it. Systems build theirs once at startup and
/// keep them; disposing one before its world is optional. Iterating it gives one
/// <see cref="Chunk"/> per table (and per value of its variables):
/// <code>
/// foreach (var chunk in query)
/// {
///     Span&lt;NeedValue&gt; values = chunk.Field&lt;NeedValue&gt;(0);
///     ref readonly NeedLimits limits = ref chunk.Shared&lt;NeedLimits&gt;(1);
/// }
/// </code>
/// One loop per query at a time. While a loop of the world runs, values already on entities are
/// written at once, while adds, removes and deletes apply when the last loop ends; spawning and
/// creating components, prefabs or queries throw.
/// </summary>
public sealed class Query : IDisposable
{
    /// <summary>The most terms a query has (LOUM_MAX_TERMS): what a system reading many columns side by side plans for.</summary>
    internal const int MaxTerms = Native.MaxTerms;

    private readonly World _world;
    private readonly ulong[] _components; // each term's component (a pair's first)
    private readonly int[] _words; // each term's size in words (decision 203), 0 for a typed one
    private LoumChunk _chunk; // the running loop's current chunk, filled by the native side
    private bool _looping; // its loop started and hasn't ended: Dispose waits for it
    private int _loop; // the running (or last) loop's number: only its enumerator acts on it

    internal ulong Id { get; private set; }

    /// <summary>The world the query is of.</summary>
    internal World World => _world;

    /// <summary>The running loop's number, 0 when none runs: for tests that rebuild its chunk.</summary>
    internal int RunningLoop => _looping ? _loop : 0;

    internal Query(World world, ulong id, ulong[] components, int[] words)
    {
        _words = words;
        _world = world;
        Id = id;
        _components = components;
    }

    /// <summary>The loop: one chunk per table (and per value of the variables).</summary>
    public Enumerator GetEnumerator() => new(this);

    /// <summary>The running loop's current chunk, as the native side filled it: for <see cref="ChunkSet"/> to keep.</summary>
    internal ref readonly LoumChunk Current => ref _chunk;

    /// <summary>How many entities match now; an entity counts once per value of its variables.</summary>
    public int Count()
    {
        Status.Check(Native.loum_ecs_query_count(_world.Handle, Id, out var count), "Counting a query");
        return count;
    }

    /// <summary>The query in Flecs' query language, for debugging.</summary>
    public override string ToString()
    {
        if (_world.IsDisposed || Id == 0)
            return "(freed query)";
        Status.Check(Native.QueryStr(_world.Handle, Id, [], out var length), "Printing a query");
        var text = new byte[length];
        Status.Check(Native.QueryStr(_world.Handle, Id, text, out _), "Printing a query");
        return Encoding.UTF8.GetString(text);
    }

    /// <summary>Frees the query now; its world frees it anyway. Not during its own loop.</summary>
    public void Dispose()
    {
        if (_looping)
        {
            throw new InvalidOperationException(
                "A Query can't be disposed during its own loop: the current chunk points into it. "
                    + "Dispose it after the loop (decision 55)."
            );
        }

        if (Id == 0)
            return;
        if (!_world.IsDisposed)
            Status.Check(Native.loum_ecs_query_free(_world.Handle, Id), "Freeing a query"); // ends its loop
        Id = 0;
    }

    // Starts a loop and returns its number. An enumerator is a ref struct and can be copied: the
    // number lets a stale copy's MoveNext or Dispose find that its loop has ended, instead of
    // acting on a later loop of the same query.
    internal int Begin()
    {
        Status.Check(Native.loum_ecs_iter_begin(_world.Handle, Id), "Iterating a query");
        _looping = true;
        _world.LoopStarted();
        _loop = _loop == int.MaxValue ? 1 : _loop + 1; // never 0, which means "not started"
        return _loop;
    }

    internal bool Next(int loop)
    {
        if (!_looping || loop != _loop)
        {
            throw new InvalidOperationException(
                "This enumerator's loop has ended (a copy of an enumerator, used after its loop): iterate the query with "
                    + "foreach, and don't keep or copy its enumerator (decision 57)."
            );
        }

        Status.Check(Native.loum_ecs_iter_next(_world.Handle, Id, ref _chunk, out var more), "Iterating a query");
        return more;
    }

    // Neither the query nor its world can be freed while the loop runs (decision 55), so both are
    // alive here.
    internal void End(int loop)
    {
        if (!_looping || loop != _loop)
            return; // ended already, by this enumerator or a copy of it
        _looping = false;
        _world.LoopEnded();
        Status.Check(Native.loum_ecs_iter_end(_world.Handle, Id), "Ending a query's loop");
    }

    /// <summary>
    /// Runs the native loop: it starts on the first <see cref="MoveNext"/> and ends in
    /// <see cref="Dispose"/>, which <c>foreach</c> calls even on <c>break</c> or an exception.
    /// </summary>
    public ref struct Enumerator
    {
        private readonly Query? _query; // null only in a default value, never from GetEnumerator
        private int _loop; // the loop it runs, once started; 0 before

        internal Enumerator(Query query) => _query = query;

        private readonly Query Owner =>
            _query
            ?? throw new InvalidOperationException("A query's enumerator comes from its foreach, never from default.");

        /// <summary>The current chunk: only after <see cref="MoveNext"/>, until the loop moves on.</summary>
        public readonly Chunk Current =>
            _loop != 0
                ? new(Owner, _loop)
                : throw new InvalidOperationException("A query's Current exists only after MoveNext, inside its loop.");

        /// <summary>Moves to the next chunk, starting the native loop on the first call.</summary>
        public bool MoveNext()
        {
            if (_loop == 0)
                _loop = Owner.Begin();
            return Owner.Next(_loop);
        }

        /// <summary>
        /// Ends the native loop, if it started. A loop written by hand calls it in a <c>finally</c>:
        /// until it does, the query and its world can't be disposed (decision 55).
        /// </summary>
        public void Dispose()
        {
            if (_loop == 0)
                return;
            var loop = _loop;
            _loop = 0;
            Owner.End(loop);
        }
    }

    /// <summary>
    /// The current chunk of a query's loop: rows of one table. Its spans point into Flecs' memory
    /// and are valid until the loop moves on, so neither is kept past the iteration (LOUM2001).
    /// </summary>
    /// <remarks>
    /// A worker's part of a chunk (decisions 183 and 185) is a chunk too: rows
    /// <c>start</c> to <c>start + rows</c> of a chunk a <see cref="ChunkSet"/> keeps, every per-row
    /// span cut to them, its shared values as they are; it's valid until the set's
    /// <see cref="ChunkSet.Clear"/> ends its loop, which a part checks on every read.
    /// </remarks>
    [LoopScoped]
    public readonly ref struct Chunk
    {
        private readonly Query? _query; // null only in a default value, never from a loop
        private readonly int _loop; // the loop it belongs to: its data is only read while that loop runs
        private readonly ChunkSet? _set; // a part's: the chunks it's cut from; null for the loop's own chunk
        private readonly int _index; // a part's chunk in _set
        private readonly int _start; // a part's first row
        private readonly int _rows; // a part's rows

        internal Chunk(Query query, int loop)
        {
            _query = query;
            _loop = loop;
        }

        internal Chunk(Query query, int loop, ChunkSet set, int index, int start, int rows)
        {
            _query = query;
            _loop = loop;
            _set = set;
            _index = index;
            _start = start;
            _rows = rows;
        }

        private Query Owner =>
            _query ?? throw new InvalidOperationException("A chunk comes from a query's loop, never from default.");

        // The native chunk, while this chunk's loop runs: after it, the addresses point into memory
        // Flecs may have reused (decision 55).
        private ref readonly LoumChunk Data
        {
            get
            {
                var owner = Owner;
                if (!owner._looping || owner._loop != _loop)
                {
                    throw new InvalidOperationException(
                        "A chunk is only read inside its loop: this one's loop has ended."
                    );
                }

                return ref _set is null ? ref owner._chunk : ref _set.At(_index);
            }
        }

        /// <summary>The rows.</summary>
        public int Count
        {
            get
            {
                var count = Data.Count; // checks the loop runs, for a part too
                return _set is null ? count : _rows;
            }
        }

        /// <summary>Each row's entity.</summary>
        public ReadOnlySpan<Entity> Entities => Rows<Entity>(Data.Entities); // an Entity is exactly its id

        /// <summary>Whether term <paramref name="term"/> matched (an optional term may not).</summary>
        public bool IsSet(int term)
        {
            CheckTerm(term);
            return (Data.SetMask & Bit(term)) != 0;
        }

        /// <summary>
        /// Term <paramref name="term"/>'s values, one per row; empty when an optional term didn't
        /// match. Throws for a shared term (read it with <see cref="Shared{T}"/>).
        /// </summary>
        public Span<T> Field<T>(int term)
            where T : unmanaged
        {
            Check<T>(term);
            if (!IsSet(term))
                return default;
            if ((Data.SelfMask & Bit(term)) == 0)
            {
                throw new InvalidOperationException(
                    $"Term {term} ({typeof(T).Name}) is shared in this chunk: read it with Shared."
                );
            }

            return Rows<T>(Data.Fields[term]);
        }

        /// <summary>
        /// Term <paramref name="term"/>'s column of a stat (decisions 150 and 151) as ints, one per row:
        /// each column is exactly one, so the decay reads it with SIMD. Per-unit only, and set.
        /// </summary>
        internal Span<int> Ints<T>(int term)
            where T : unmanaged, IStatColumn
        {
            Check<T>(term);
            if (!IsSet(term) || (Data.SelfMask & Bit(term)) == 0)
                throw new InvalidOperationException($"Term {term} ({typeof(T).Name}) isn't owned by these rows.");
            return Rows<int>(Data.Fields[term]); // T is one int (StatsTests.Each_stat_column_is_one_int)
        }

        // A per-row column at `address`: the chunk's every row, or a part's.
        private Span<T> Rows<T>(nint address)
            where T : unmanaged
        {
            var column = ChunkMemory.Column<T>(address, Data.Count);
            return _set is null ? column : column.Slice(_start, _rows);
        }

        /// <summary>
        /// The stat whose five terms start at <paramref name="first"/>
        /// (<see cref="QueryBuilder.Stat(QueryVar, Access)"/>), written in place. For generated code.
        /// </summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public BoundedSpan Stat(int first) =>
            new(
                Ints<StatValue>(first),
                Ints<StatMin>(first + 1),
                Ints<StatMax>(first + 2),
                Ints<StatFlat>(first + 3),
                Ints<StatPercent>(first + 4)
            );

        /// <summary>The stat whose five terms start at <paramref name="first"/>, read only. For generated code.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public ReadOnlyBoundedSpan ReadStat(int first) =>
            new(
                Ints<StatValue>(first),
                Ints<StatMin>(first + 1),
                Ints<StatMax>(first + 2),
                Ints<StatFlat>(first + 3),
                Ints<StatPercent>(first + 4)
            );

        /// <summary>
        /// Term <paramref name="term"/>'s words (decision 203), <see cref="WordsComponent.Words"/> a
        /// row, the rows one after another; empty when an optional term didn't match. Throws for a
        /// shared term (read it with <see cref="SharedWords"/>).
        /// </summary>
        internal Span<ulong> Words(int term, WordsComponent component)
        {
            CheckWords(term, component);
            if (!IsSet(term))
                return default;
            ref readonly var data = ref Data;
            if ((data.SelfMask & Bit(term)) == 0)
                throw new InvalidOperationException($"Term {term} is shared in this chunk: read it with SharedWords.");
            var all = ChunkMemory.Column<ulong>(data.Fields[term], data.Count * component.Words);
            return _set is null ? all : all.Slice(_start * component.Words, _rows * component.Words);
        }

        /// <summary>
        /// Term <paramref name="term"/>'s one value of words for every row, read from a prefab.
        /// Throws when the term is per-unit in this chunk (read it with <see cref="Words"/>) or didn't match.
        /// </summary>
        internal ReadOnlySpan<ulong> SharedWords(int term, WordsComponent component)
        {
            CheckWords(term, component);
            if (!IsSet(term))
                throw new InvalidOperationException($"Term {term} didn't match this chunk.");
            ref readonly var data = ref Data;
            if ((data.SelfMask & Bit(term)) != 0)
            {
                throw new InvalidOperationException(
                    $"Term {term} is owned by these rows, not shared: read it with Words."
                );
            }
            return ChunkMemory.Column<ulong>(data.Fields[term], component.Words);
        }

        private void CheckWords(int term, WordsComponent component)
        {
            CheckTerm(term);
            if (Owner._components[term] != component.Id || Owner._words[term] != component.Words)
                throw new InvalidOperationException($"Term {term} isn't that component of words.");
        }

        /// <summary>
        /// Term <paramref name="term"/>'s one value for every row, read from a prefab. Throws when
        /// the term is per-unit in this chunk (read it with Field) or didn't match.
        /// </summary>
        public ref readonly T Shared<T>(int term)
            where T : unmanaged
        {
            Check<T>(term);
            if (!IsSet(term))
                throw new InvalidOperationException($"Term {term} ({typeof(T).Name}) didn't match this chunk.");
            if ((Data.SelfMask & Bit(term)) != 0)
            {
                throw new InvalidOperationException(
                    $"Term {term} ({typeof(T).Name}) is owned by these rows, not shared: read it with Field."
                );
            }

            return ref ChunkMemory.Value<T>(Data.Fields[term]);
        }

        /// <summary>The value of <paramref name="var"/> in this chunk, such as the need it's about.</summary>
        public Entity Var(QueryVar var)
        {
            if ((uint)var.Index >= Native.MaxVars)
                throw new ArgumentOutOfRangeException(nameof(var));
            return new Entity(Data.Vars[var.Index]);
        }

        private void Check<T>(int term)
            where T : unmanaged
        {
            CheckTerm(term);
            if (Owner._components[term] != Owner._world.Id<T>())
                throw new InvalidOperationException($"Term {term} isn't {typeof(T).Name}.");
        }

        private void CheckTerm(int term)
        {
            if ((uint)term >= (uint)Owner._components.Length)
                throw new ArgumentOutOfRangeException(nameof(term), $"The query has {Owner._components.Length} terms.");
        }

        private static uint Bit(int term) => 1u << term;
    }
}

/// <summary>
/// The door generated code uses to build a query (decision 48): each generated query's
/// <c>Build</c> starts here and makes its terms with <see cref="QueryBuilder"/>. Not for
/// handwritten code: a query is declared with its attributes, and the generator checks them.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class QueryRegistration
{
    /// <summary>A builder for a query of <paramref name="world"/>.</summary>
    public static QueryBuilder Start(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        return world.Query();
    }
}
