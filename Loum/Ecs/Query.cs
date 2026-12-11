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
public sealed partial class QueryBuilder
{
    private readonly World _world;
    private readonly List<LoumTerm> _terms = [];
    private readonly List<int> _words = []; // each term's size in words, 0 for a typed one
    private int _vars;
    private Relationship? _groupBy; // decision 256: the relationship the tables are grouped by
    private readonly bool _readOnly; // decision 417: a view's, every term read or excluded

    // Where a term's value comes from: a caller names Default or Self (Source); a term read up a
    // relationship gets Up from its own overload, which carries the relationship.
    private enum TermSource
    {
        Default = Native.SourceDefault,
        Self = Native.SourceSelf,
        Up = Native.SourceUp,
    }

    internal QueryBuilder(World world, bool readOnly = false)
    {
        _world = world;
        _readOnly = readOnly;
    }

    /// <summary>A new variable for this query.</summary>
    public QueryVar Var()
    {
        if (_vars == Native.MaxVars)
            throw new InvalidOperationException($"A query has at most {Native.MaxVars} variables.");
        return new QueryVar(_vars++);
    }

    /// <summary>The component <typeparamref name="T"/>.</summary>
    public QueryBuilder With<T>(Access access = Access.Default, Source source = Source.Default)
        where T : unmanaged => Add(Term<T>(), 0, Native.NoVar, access, Oper.And, (TermSource)source);

    /// <summary>The pair (<typeparamref name="T"/>, <paramref name="target"/>).</summary>
    public QueryBuilder With<T>(Entity target, Access access = Access.Default, Source source = Source.Default)
        where T : unmanaged => Add(Term<T>(), TargetOf(target), Native.NoVar, access, Oper.And, (TermSource)source);

    /// <summary>The pair (<typeparamref name="T"/>, <paramref name="var"/>): one match per value.</summary>
    public QueryBuilder With<T>(QueryVar var, Access access = Access.Default, Source source = Source.Default)
        where T : unmanaged => Add(Term<T>(), 0, var.Index, access, Oper.And, (TermSource)source);

    /// <summary>The component <paramref name="id"/>, on the rows themselves, read: for what walks every saved component by its list.</summary>
    internal QueryBuilder WithId(ulong id) => Add(id, 0, Native.NoVar, Access.Read, Oper.And, TermSource.Self);

    /// <summary>The pair (<paramref name="id"/>, <paramref name="var"/>), on the rows themselves, read: one match per value.</summary>
    internal QueryBuilder WithId(ulong id, QueryVar var) =>
        Add(id, 0, var.Index, Access.Read, Oper.And, TermSource.Self);

    /// <summary>
    /// The component <paramref name="id"/>, or its pair with <paramref name="target"/> when that isn't none, on the rows
    /// themselves, written: for what a load writes by a save's list.
    /// </summary>
    internal QueryBuilder Writing(ulong id, Entity target) =>
        Add(id, target.Id, Native.NoVar, Access.Write, Oper.And, TermSource.Self);

    /// <summary>Matches with or without <typeparamref name="T"/>.</summary>
    public QueryBuilder Optional<T>(Access access = Access.Default, Source source = Source.Default)
        where T : unmanaged => Add(Term<T>(), 0, Native.NoVar, access, Oper.Optional, (TermSource)source);

    /// <summary>Matches with or without the pair (<typeparamref name="T"/>, <paramref name="target"/>).</summary>
    public QueryBuilder Optional<T>(Entity target, Access access = Access.Default, Source source = Source.Default)
        where T : unmanaged =>
        Add(Term<T>(), TargetOf(target), Native.NoVar, access, Oper.Optional, (TermSource)source);

    /// <summary>Matches with or without the pair (<typeparamref name="T"/>, <paramref name="var"/>).</summary>
    public QueryBuilder Optional<T>(QueryVar var, Access access = Access.Default, Source source = Source.Default)
        where T : unmanaged => Add(Term<T>(), 0, var.Index, access, Oper.Optional, (TermSource)source);

    /// <summary>The component of words <paramref name="component"/> (decision 203).</summary>
    internal QueryBuilder With(WordsComponent component, Access access = Access.Default, Source source = Source.Default)
    {
        _world.CheckWords(component);
        return Add(component.Id, 0, Native.NoVar, access, Oper.And, (TermSource)source, component.Words);
    }

    /// <summary>
    /// The component <typeparamref name="T"/> on the target of each entity's
    /// (<paramref name="up"/>, target) pair (decision 255), read: one value for the chunk, read with
    /// <see cref="Query.Chunk.Shared{T}"/>, following the target's changes.
    /// </summary>
    internal QueryBuilder With<T>(Relationship up)
        where T : unmanaged =>
        Add(Term<T>(), 0, Native.NoVar, Access.Read, Oper.And, TermSource.Up, words: 0, Checked(up));

    /// <summary>
    /// The component of words <paramref name="component"/> on the target of each entity's
    /// (<paramref name="up"/>, target) pair (decision 255), read with <see cref="Query.Chunk.SharedWords"/>.
    /// </summary>
    internal QueryBuilder With(WordsComponent component, Relationship up)
    {
        _world.CheckWords(component);
        return Add(component.Id, 0, Native.NoVar, Access.Read, Oper.And, TermSource.Up, component.Words, Checked(up));
    }

    /// <summary>
    /// As <see cref="With(WordsComponent, Relationship)"/>, matching an entity without the pair, or
    /// whose chain holds no <paramref name="component"/>, too: <see cref="Query.Chunk.IsSet"/> says
    /// which (decision 255: a unit whose chain lacks a scope's level, decision 241).
    /// </summary>
    internal QueryBuilder Optional(WordsComponent component, Relationship up)
    {
        _world.CheckWords(component);
        return Add(
            component.Id,
            0,
            Native.NoVar,
            Access.Read,
            Oper.Optional,
            TermSource.Up,
            component.Words,
            Checked(up)
        );
    }

    /// <summary>
    /// Groups the matched tables by the target of the entities' (<paramref name="relationship"/>,
    /// target) pair (decision 256): each chunk says its group (<see cref="Query.Chunk.Group"/>), and
    /// <see cref="Query.InGroup"/> visits one group alone.
    /// </summary>
    internal QueryBuilder GroupBy(Relationship relationship)
    {
        if (_groupBy is not null)
            throw new InvalidOperationException("A query is grouped by one relationship.");
        _ = Checked(relationship);
        _groupBy = relationship;
        return this;
    }

    // A relationship's id, refusing a default one: it would read up nothing, or leave the query ungrouped.
    private static ulong Checked(Relationship relationship) =>
        relationship.Entity.IsNone
            ? throw new ArgumentException(
                "A relationship comes from World.CreateRelationship, never from default.",
                nameof(relationship)
            )
            : relationship.Entity.Id;

    /// <summary>Matches with or without the component of words <paramref name="component"/>.</summary>
    internal QueryBuilder Optional(
        WordsComponent component,
        Access access = Access.Default,
        Source source = Source.Default
    )
    {
        _world.CheckWords(component);
        return Add(component.Id, 0, Native.NoVar, access, Oper.Optional, (TermSource)source, component.Words);
    }

    /// <summary>Matches only entities without <typeparamref name="T"/>.</summary>
    public QueryBuilder Without<T>(Source source = Source.Default)
        where T : unmanaged => Add(Term<T>(), 0, Native.NoVar, Access.Default, Oper.Not, (TermSource)source);

    /// <summary>Matches only entities without the pair (<typeparamref name="T"/>, <paramref name="target"/>).</summary>
    public QueryBuilder Without<T>(Entity target, Source source = Source.Default)
        where T : unmanaged =>
        Add(Term<T>(), TargetOf(target), Native.NoVar, Access.Default, Oper.Not, (TermSource)source);

    /// <summary>Matches only entities without the pair (<typeparamref name="T"/>, <paramref name="var"/>).</summary>
    public QueryBuilder Without<T>(QueryVar var, Source source = Source.Default)
        where T : unmanaged => Add(Term<T>(), 0, var.Index, Access.Default, Oper.Not, (TermSource)source);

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
    /// <exception cref="InvalidOperationException">The query is grouped and has a variable, or it's a query of the whole world and a watcher of its Sim is made or watches (decision 417).</exception>
    public Query Build()
    {
        if (!_readOnly)
            _world.RefuseWhileWatching(); // decision 417: a builder kept from a system's setup builds nothing in a watcher's time
        if (_groupBy is not null && _terms.AsValueEnumerable().Any(static term => term.SecondVar != Native.NoVar))
        {
            throw new InvalidOperationException(
                "A grouped query has no variable: Flecs can't group the tables of one (decision 256). "
                    + "Pair the term with an entity, or don't group the query."
            );
        }
        var terms = _terms.ToArray();
        var groupBy = _groupBy?.Entity.Id ?? 0;
        Status.Check(Native.QueryNew(_world.Handle, terms, groupBy, out var query), "Creating a query");
        var built = new Query(_world, query, Array.ConvertAll(terms, term => term.First), [.. _words], groupBy != 0)
        {
            ReadOnly = _readOnly,
        };
        built.SetHeld(_held); // decision 511: its terms naming a presence, their columns taken once a chunk
        return built;
    }

    /// <summary>
    /// Creates the query for one walk between two ticks: with no entity, so neither making it nor freeing it
    /// touches an id (decision 383), and no cache, so the world keeps nothing up for it. Never grouped.
    /// </summary>
    /// <exception cref="InvalidOperationException">The query is grouped, or it's a query of the whole world and a watcher of its Sim is made or watches (decision 417).</exception>
    internal Query BuildTransient()
    {
        if (!_readOnly)
            _world.RefuseWhileWatching(); // decision 417: as Build
        if (_groupBy is not null)
            throw new InvalidOperationException("A query for one walk isn't grouped: Flecs keeps groups in a cache.");
        var terms = _terms.ToArray();
        Status.Check(Native.QueryNewTransient(_world.Handle, terms, out var query), "Creating a query");
        var built = new Query(_world, query, Array.ConvertAll(terms, term => term.First), [.. _words], false)
        {
            ReadOnly = _readOnly,
        };
        built.SetHeld(_held);
        return built;
    }

    // A component a query may name: never a sparse one (decision 259), looked up on its entity.
    private ulong Term<T>()
        where T : unmanaged
    {
        var id = _world.Id<T>();
        if (_world.KindOf<T>() == ComponentKind.Sparse)
        {
            throw new InvalidOperationException(
                $"{typeof(T).Name} is sparse (decision 259): look it up on its entity, never in a query."
            );
        }
        return id;
    }

    private QueryBuilder Add(
        ulong first,
        ulong second,
        int var,
        Access access,
        Oper oper,
        TermSource source,
        int words = 0,
        ulong trav = 0
    )
    {
        if (_terms.Count == Native.MaxTerms)
            throw new InvalidOperationException($"A query has at most {Native.MaxTerms} terms.");
        if (_readOnly && oper != Oper.Not && access != Access.Read)
        {
            throw new InvalidOperationException(
                "A query built from a WorldView reads only (decision 417): build one that writes from the World."
            );
        }
        _terms.Add(
            new LoumTerm
            {
                First = first,
                Second = second,
                SecondVar = var,
                InOut = (int)access,
                Oper = (int)oper,
                Source = (int)source,
                Trav = trav,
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
/// A grouped query (<see cref="QueryBuilder.GroupBy"/>) also visits one group alone with
/// <see cref="InGroup"/>, its chunks saying their group.
/// One loop per query at a time. While a loop of the world runs, values already on entities are
/// written at once, while adds, removes and deletes apply when the last loop ends; spawning and
/// creating components, prefabs or queries throw.
/// </summary>
public sealed partial class Query : IDisposable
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

    internal Query(World world, ulong id, ulong[] components, int[] words, bool grouped)
    {
        _words = words;
        _world = world;
        Id = id;
        _components = components;
        Grouped = grouped;
    }

    /// <summary>Whether the query was built with <see cref="QueryBuilder.GroupBy"/>.</summary>
    internal bool Grouped { get; }

    /// <summary>Built from a <see cref="WorldView"/> (decision 417): its chunks give read-only spans only.</summary>
    internal bool ReadOnly { get; init; }

    /// <summary>The loop: one chunk per table (and per value of the variables).</summary>
    public Enumerator GetEnumerator() => new(this);

    /// <summary>
    /// A loop over one group's tables only (decision 256): those whose entities' pair of the
    /// query's group relationship targets <paramref name="group"/>; <see cref="Entity.None"/> for
    /// entities without one. A group no table is in gives no chunk.
    /// </summary>
    /// <exception cref="InvalidOperationException">The query wasn't built with <see cref="QueryBuilder.GroupBy"/>.</exception>
    internal GroupLoop InGroup(Entity group) =>
        Grouped
            ? new GroupLoop(this, group)
            : throw new InvalidOperationException("Only a query built with GroupBy has groups to visit.");

    /// <summary>One group's loop, for <c>foreach</c>: <see cref="InGroup"/>'s result.</summary>
    internal readonly ref struct GroupLoop
    {
        private readonly Query? _query; // null only in a default value, never from InGroup
        private readonly Entity _group;

        internal GroupLoop(Query query, Entity group)
        {
            _query = query;
            _group = group;
        }

        /// <summary>The loop over the group's tables.</summary>
        public Enumerator GetEnumerator() =>
            new(
                _query ?? throw new InvalidOperationException("A group's loop comes from InGroup, never from default."),
                _group
            );
    }

    /// <summary>The running loop's current chunk, as the native side filled it: for <see cref="ChunkSet"/> to keep.</summary>
    internal ref readonly LoumChunk Current => ref _chunk;

    /// <summary>
    /// How many entities match now; an entity counts once per value of its variables. A query naming a trait or a tag
    /// held as bits (decision 511) counts by walking its chunks' rows, never inside its own loop.
    /// </summary>
    /// <exception cref="InvalidOperationException">The query names a bit, and its own loop runs.</exception>
    public int Count()
    {
        if (_filters.Length > 0)
            return CountHeld(); // decision 511: a row holding a bit the native query can't see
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
    /// <exception cref="InvalidOperationException">It's looping, or it's a query of the whole world and a watcher of its Sim is made or watches (decision 417).</exception>
    public void Dispose()
    {
        if (!ReadOnly)
            _world.RefuseWhileWatching(); // decision 417: a system's query handed to a watcher stays the system's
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
    internal int Begin() => Begin(null);

    // Decision 510: a generated row loop holds this query and its loop's number, never a struct of the binding, so no
    // call it makes once a chunk takes its own address and the JIT keeps its references in registers. These are its
    // doors: the loop's start, its next chunk (the loop's liveness checked, once a chunk), the chunk itself and its end.

    /// <summary>Starts a loop for a generated row loop (decision 510): its number. For generated code.</summary>
    /// <exception cref="InvalidOperationException">It's a query of the whole world and a watcher of its Sim is made or watches (decision 417).</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public int BeginRows() => Begin(null);

    /// <summary>Moves loop <paramref name="loop"/> to its next chunk; false past the last. For generated code.</summary>
    /// <exception cref="InvalidOperationException">The loop has ended: a copy of a row loop's enumerator, used after its loop (decision 57).</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool NextRows(int loop) => Next(loop);

    /// <summary>Loop <paramref name="loop"/>'s current chunk, read while the loop runs. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public Chunk RowsChunk(int loop) => new(this, loop);

    /// <summary>Ends loop <paramref name="loop"/>, if it's still the running one. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public void EndRows(int loop) => End(loop);

    // Starts a loop, over one group's tables when `group` is given.
    private int Begin(Entity? group)
    {
        if (!ReadOnly)
            _world.RefuseWhileWatching(); // decision 417: a watcher's queries are its view's
        Status.Check(
            group is { } only
                ? Native.loum_ecs_iter_begin_group(_world.Handle, Id, only.Id)
                : Native.loum_ecs_iter_begin(_world.Handle, Id),
            "Iterating a query"
        );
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
        private readonly Entity? _group; // the one group it visits, or null for every table
        private int _loop; // the loop it runs, once started; 0 before

        internal Enumerator(Query query) => _query = query;

        internal Enumerator(Query query, Entity group)
        {
            _query = query;
            _group = group;
        }

        private readonly Query Owner =>
            _query
            ?? throw new InvalidOperationException("A query's enumerator comes from its foreach, never from default.");

        /// <summary>The current chunk: only after <see cref="MoveNext"/>, until the loop moves on.</summary>
        public readonly Chunk Current =>
            _loop != 0
                ? new(Owner, _loop)
                : throw new InvalidOperationException("A query's Current exists only after MoveNext, inside its loop.");

        /// <summary>Moves to the next chunk, starting the native loop on the first call.</summary>
        /// <exception cref="InvalidOperationException">It's a query of the whole world and a watcher of its Sim is made or watches (decision 417).</exception>
        public bool MoveNext()
        {
            if (_loop == 0)
                _loop = Owner.Begin(_group);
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

        /// <summary>
        /// A grouped query's chunk: the target of its rows' pair of the group relationship
        /// (decision 256), <see cref="Entity.None"/> for rows without one or an ungrouped query.
        /// </summary>
        internal Entity Group => new(Data.Group);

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
            RefuseIfReadOnly();
            return Column<T>(term);
        }

        /// <summary>Term <paramref name="term"/>'s values, read only, as <see cref="Field{T}"/>: what a read term gives.</summary>
        public ReadOnlySpan<T> ReadField<T>(int term)
            where T : unmanaged => Column<T>(term);

        // A query built from a view (decision 417) hands out nothing writable.
        private void RefuseIfReadOnly()
        {
            if (Owner.ReadOnly)
            {
                throw new InvalidOperationException(
                    "A query built from a WorldView reads only (decision 417): read its terms with ReadField and ReadStat."
                );
            }
        }

        private Span<T> Column<T>(int term)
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
        public BoundedSpan Stat(int first)
        {
            RefuseIfReadOnly();
            return new(
                Ints<StatValue>(first),
                Ints<StatMin>(first + 1),
                Ints<StatMax>(first + 2),
                Ints<StatFlat>(first + 3),
                Ints<StatPercent>(first + 4)
            );
        }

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

        // Decision 510: a generated row loop's first references into this chunk, taken once a chunk after the checks a
        // span's are, then stepped a row at a time (RowWalk, ChunkMemory.Next) for the chunk's Count rows.

        /// <summary>Term <paramref name="term"/>'s first row, written in place: a row loop's start in its column. For generated code.</summary>
        /// <exception cref="InvalidOperationException">As <see cref="Field{T}"/>'s, or the term has no row in this chunk.</exception>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public ref T First<T>(int term)
            where T : unmanaged
        {
            RefuseIfReadOnly();
            return ref FirstOf(Column<T>(term));
        }

        /// <summary>Term <paramref name="term"/>'s first row, read only. For generated code.</summary>
        /// <exception cref="InvalidOperationException">As <see cref="ReadField{T}"/>'s, or the term has no row in this chunk.</exception>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public ref readonly T ReadFirst<T>(int term)
            where T : unmanaged => ref FirstOf(Column<T>(term));

        /// <summary>The first row's entity. For generated code.</summary>
        /// <exception cref="InvalidOperationException">The chunk has no row.</exception>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public ref readonly Entity FirstEntity() => ref FirstOf(Rows<Entity>(Data.Entities));

        /// <summary>
        /// The first row's stored value of the stat whose five terms start at <paramref name="first"/>, written in place.
        /// For generated code.
        /// </summary>
        /// <exception cref="InvalidOperationException">As <see cref="Stat"/>'s, or the chunk has no row.</exception>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public ref int StatFirst(int first)
        {
            RefuseIfReadOnly();
            return ref FirstOf(Ints<StatValue>(first));
        }

        /// <summary>
        /// The first row of part <paramref name="part"/> of the stat whose five terms start at <paramref name="first"/>,
        /// read only: 0 its stored value, 1 its effective Min, 2 its Max, 3 and 4 its value modifiers' sums. For
        /// generated code.
        /// </summary>
        /// <exception cref="InvalidOperationException">As <see cref="ReadStat"/>'s, or the chunk has no row.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="part"/> isn't 0 to 4.</exception>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public ref readonly int ReadStatFirst(int first, int part)
        {
            var column = part switch
            {
                0 => Ints<StatValue>(first),
                1 => Ints<StatMin>(first + 1),
                2 => Ints<StatMax>(first + 2),
                3 => Ints<StatFlat>(first + 3),
                4 => Ints<StatPercent>(first + 4),
                _ => throw new ArgumentOutOfRangeException(nameof(part), "A stat has five parts, 0 to 4."),
            };
            return ref FirstOf(column);
        }

        private static ref T FirstOf<T>(Span<T> column)
            where T : unmanaged
        {
            if (column.IsEmpty)
            {
                throw new InvalidOperationException(
                    "A chunk with no row has no first row: a row loop starts only in a chunk with rows (decision 510)."
                );
            }
            return ref column[0];
        }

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
        /// Term <paramref name="term"/>'s one value of words for every row, read from a prefab or
        /// from the target of a relationship it reads up.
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
        /// Term <paramref name="term"/>'s one value for every row, read from a prefab or from the
        /// target of a relationship it reads up. Throws when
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
    /// <exception cref="InvalidOperationException">A watcher of the world's Sim is made or watches (decision 417): its queries are its view's.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static QueryBuilder Start(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        return world.Query(); // refused while a watcher is made or watches
    }

    /// <summary>A builder for a read-only query of <paramref name="view"/>'s world (decision 417): a term that writes throws.</summary>
    /// <exception cref="InvalidOperationException">The view's watcher is made: its queries are built in its factory.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static QueryBuilder Start(WorldView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        view.CheckBuilding();
        return new QueryBuilder(view.World, readOnly: true);
    }
}
