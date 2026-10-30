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
        return new Query(_world, query);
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
/// keep them; disposing one before its world is optional.
/// </summary>
internal sealed unsafe class Query : IDisposable
{
    private readonly World _world;
    internal ulong Id { get; private set; }

    internal Query(World world, ulong id)
    {
        _world = world;
        Id = id;
    }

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
        if (!_world.IsDisposed) Status.Check(Native.loum_ecs_query_free(_world.Handle, Id), "Freeing a query");
        Id = 0;
    }
}
