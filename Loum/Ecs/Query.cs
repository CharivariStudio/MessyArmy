using System.Text;
using Loum.Interop;

namespace Loum.Ecs;

/// <summary>How a system uses a term's component.</summary>
internal enum Access
{
    Default = 0,     // written when owned, read when shared (Flecs' default)
    Read = 1,
    Write = 2,
    ReadWrite = 3,
}

/// <summary>Where a term's component may come from.</summary>
internal enum Source
{
    Default = 0,     // the entity, or up its `is` chain for shared components
    Self = 1,        // the entity itself only
}

/// <summary>
/// A query variable, such as <c>$need</c>: every term that uses the same one matches the same
/// value. Made by <see cref="QueryBuilder.Var"/>, and only meaningful in that builder's query.
/// </summary>
internal readonly struct QueryVar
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
/// The generators emit these same calls from a system's declaration.
/// </summary>
internal sealed class QueryBuilder
{
    private readonly World _world;
    private readonly List<LoumTerm> _terms = [];
    private int _vars;

    internal QueryBuilder(World world) => _world = world;

    /// <summary>A new variable for this query.</summary>
    internal QueryVar Var()
    {
        if (_vars == Native.MaxVars) throw new InvalidOperationException($"A query has at most {Native.MaxVars} variables.");
        return new QueryVar(_vars++);
    }

    internal QueryBuilder With<T>(Access access = Access.Default, Source source = Source.Default) where T : unmanaged =>
        Add(_world.Id<T>(), 0, Native.NoVar, access, Oper.And, source);

    /// <summary>The pair (<typeparamref name="T"/>, <paramref name="target"/>).</summary>
    internal QueryBuilder With<T>(Entity target, Access access = Access.Default, Source source = Source.Default)
        where T : unmanaged => Add(_world.Id<T>(), target.Id, Native.NoVar, access, Oper.And, source);

    /// <summary>The pair (<typeparamref name="T"/>, <paramref name="var"/>): one match per value.</summary>
    internal QueryBuilder With<T>(QueryVar var, Access access = Access.Default, Source source = Source.Default)
        where T : unmanaged => Add(_world.Id<T>(), 0, var.Index, access, Oper.And, source);

    /// <summary>Matches with or without <typeparamref name="T"/>.</summary>
    internal QueryBuilder Optional<T>(Access access = Access.Default, Source source = Source.Default) where T : unmanaged =>
        Add(_world.Id<T>(), 0, Native.NoVar, access, Oper.Optional, source);

    /// <summary>Matches only entities without <typeparamref name="T"/>.</summary>
    internal QueryBuilder Without<T>(Source source = Source.Default) where T : unmanaged =>
        Add(_world.Id<T>(), 0, Native.NoVar, Access.Default, Oper.Not, source);

    internal unsafe Query Build()
    {
        var terms = _terms.ToArray();
        ulong query;
        fixed (LoumTerm* pointer = terms)
            Status.Check(Native.loum_ecs_query_new(_world.Handle, pointer, terms.Length, &query), "Creating a query");
        return new Query(_world, query, Array.ConvertAll(terms, term => term.First));
    }

    private QueryBuilder Add(ulong first, ulong second, int var, Access access, Oper oper, Source source)
    {
        if (_terms.Count == Native.MaxTerms) throw new InvalidOperationException($"A query has at most {Native.MaxTerms} terms.");
        _terms.Add(new LoumTerm { First = first, Second = second, SecondVar = var, InOut = (int)access, Oper = (int)oper, Source = (int)source });
        return this;
    }

    private enum Oper { And = 0, Optional = 1, Not = 2 }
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
internal sealed unsafe class Query : IDisposable
{
    private readonly World _world;
    private readonly ulong[] _components;   // each term's component (a pair's first)
    private LoumChunk _chunk;               // the running loop's current chunk, filled by the native side

    internal ulong Id { get; private set; }

    internal Query(World world, ulong id, ulong[] components)
    {
        _world = world;
        Id = id;
        _components = components;
    }

    public Enumerator GetEnumerator() => new(this);

    /// <summary>How many entities match now; an entity counts once per value of its variables.</summary>
    internal int Count()
    {
        int count;
        Status.Check(Native.loum_ecs_query_count(_world.Handle, Id, &count), "Counting a query");
        return count;
    }

    /// <summary>The query in Flecs' query language, for debugging.</summary>
    public override string ToString()
    {
        if (_world.IsDisposed || Id == 0) return "(freed query)";
        int length;
        Status.Check(Native.loum_ecs_query_str(_world.Handle, Id, null, 0, &length), "Printing a query");
        var text = new byte[length];
        fixed (byte* pointer = text)
            Status.Check(Native.loum_ecs_query_str(_world.Handle, Id, pointer, length, &length), "Printing a query");
        return Encoding.UTF8.GetString(text);
    }

    public void Dispose()
    {
        if (Id == 0) return;
        if (!_world.IsDisposed) Status.Check(Native.loum_ecs_query_free(_world.Handle, Id), "Freeing a query");   // ends its loop
        Id = 0;
    }

    private void Begin() => Status.Check(Native.loum_ecs_iter_begin(_world.Handle, Id), "Iterating a query");

    private bool Next()
    {
        byte more;
        fixed (LoumChunk* chunk = &_chunk)
            Status.Check(Native.loum_ecs_iter_next(_world.Handle, Id, chunk, &more), "Iterating a query");
        return more != 0;
    }

    // Freeing the query or its world ended the loop already.
    private void End()
    {
        if (Id != 0 && !_world.IsDisposed) Status.Check(Native.loum_ecs_iter_end(_world.Handle, Id), "Ending a query's loop");
    }

    /// <summary>
    /// Runs the native loop: it starts on the first <see cref="MoveNext"/> and ends in
    /// <see cref="Dispose"/>, which <c>foreach</c> calls even on <c>break</c> or an exception.
    /// </summary>
    public ref struct Enumerator
    {
        private readonly Query _query;
        private bool _started;

        internal Enumerator(Query query) => _query = query;

        public readonly Chunk Current => new(_query);

        public bool MoveNext()
        {
            if (!_started)
            {
                _query.Begin();
                _started = true;
            }
            return _query.Next();
        }

        public void Dispose()
        {
            if (!_started) return;
            _started = false;
            _query.End();
        }
    }

    /// <summary>
    /// The current chunk of a query's loop: rows of one table. Its spans point into Flecs' memory
    /// and are valid until the loop moves on, so neither is kept past the iteration.
    /// </summary>
    public readonly ref struct Chunk
    {
        private readonly Query _query;

        internal Chunk(Query query) => _query = query;

        private ref readonly LoumChunk Data => ref _query._chunk;

        public int Count => Data.Count;

        public ReadOnlySpan<Entity> Entities => new(Data.Entities, Data.Count);   // an Entity is exactly its id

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
        public Span<T> Field<T>(int term) where T : unmanaged
        {
            Check<T>(term);
            if (!IsSet(term)) return default;
            if ((Data.SelfMask & Bit(term)) == 0)
                throw new InvalidOperationException($"Term {term} ({typeof(T).Name}) is shared in this chunk: read it with Shared.");
            return new Span<T>((void*)Data.Fields[term], Data.Count);
        }

        /// <summary>
        /// Term <paramref name="term"/>'s one value for every row, read from a prefab. Throws when
        /// the rows own it (a shared component set on an instance) or the term didn't match.
        /// </summary>
        public ref readonly T Shared<T>(int term) where T : unmanaged
        {
            Check<T>(term);
            if (!IsSet(term)) throw new InvalidOperationException($"Term {term} ({typeof(T).Name}) didn't match this chunk.");
            if ((Data.SelfMask & Bit(term)) != 0)
                throw new InvalidOperationException($"Term {term} ({typeof(T).Name}) is owned by these rows, not shared: read it with Field.");
            return ref *(T*)Data.Fields[term];
        }

        /// <summary>The value of <paramref name="var"/> in this chunk, such as the need it's about.</summary>
        public Entity Var(QueryVar var)
        {
            if ((uint)var.Index >= Native.MaxVars) throw new ArgumentOutOfRangeException(nameof(var));
            return new Entity(Data.Vars[var.Index]);
        }

        private void Check<T>(int term) where T : unmanaged
        {
            CheckTerm(term);
            if (_query._components[term] != _query._world.Id<T>())
                throw new InvalidOperationException($"Term {term} isn't {typeof(T).Name}.");
        }

        private void CheckTerm(int term)
        {
            if ((uint)term >= (uint)_query._components.Length)
                throw new ArgumentOutOfRangeException(nameof(term), $"The query has {_query._components.Length} terms.");
        }

        private static uint Bit(int term) => 1u << term;
    }
}
