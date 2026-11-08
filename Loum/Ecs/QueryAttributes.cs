namespace Loum.Ecs;

// A query is declared as a `readonly partial struct` carrying these attributes, one per term;
// Loum.Generators writes the rest: Build, the loop and a typed chunk (decisions 46 to 48).
//
//   [Write<NeedValue>("$need"), Read<NeedLimits>("$need")]
//   readonly partial struct NeedsQuery;
//
// A term's target is a variable ("$need": one chunk per value, read back as chunk.Need) or a fixed
// target ("food": given to Build as an Entity), or none. What a term gives the chunk follows the
// component's mark (decision 42): a span for per-unit kinds, one value for shared ones.

/// <summary>
/// A term whose component the system reads: a <c>ReadOnlySpan</c> of a per-unit kind, or one
/// <c>ref readonly</c> value of a shared kind. Never a [Tag] (use <see cref="WithAttribute{T}"/>).
/// </summary>
[AttributeUsage(AttributeTargets.Struct, AllowMultiple = true, Inherited = false)]
public sealed class ReadAttribute<T> : Attribute
    where T : unmanaged
{
    /// <summary>The component alone.</summary>
    public ReadAttribute() { }

    /// <summary>The pair with <paramref name="target"/>: "$name" for a variable, "name" for a fixed target.</summary>
    public ReadAttribute(string target) => Target = target;

    /// <summary>The pair's target as declared, or null for the component alone.</summary>
    public string? Target { get; }

    /// <summary>Matches with or without it: the chunk's Has property says which.</summary>
    public bool Optional { get; init; }

    /// <summary>The chunk property's name, when the component's own would clash.</summary>
    public string? Name { get; init; }
}

/// <summary>A term whose component the system writes: a <c>Span</c> of a [State] or a [Derived] only (decisions 42 and 382).</summary>
[AttributeUsage(AttributeTargets.Struct, AllowMultiple = true, Inherited = false)]
public sealed class WriteAttribute<T> : Attribute
    where T : unmanaged
{
    /// <summary>The component alone.</summary>
    public WriteAttribute() { }

    /// <summary>The pair with <paramref name="target"/>: "$name" for a variable, "name" for a fixed target.</summary>
    public WriteAttribute(string target) => Target = target;

    /// <summary>The pair's target as declared, or null for the component alone.</summary>
    public string? Target { get; }

    /// <summary>Matches with or without it: the chunk's Has property says which.</summary>
    public bool Optional { get; init; }

    /// <summary>The chunk property's name, when the component's own would clash.</summary>
    public string? Name { get; init; }
}

/// <summary>A term that must match, with no data read: a tag, or any component.</summary>
[AttributeUsage(AttributeTargets.Struct, AllowMultiple = true, Inherited = false)]
public sealed class WithAttribute<T> : Attribute
    where T : unmanaged
{
    /// <summary>The component alone.</summary>
    public WithAttribute() { }

    /// <summary>The pair with <paramref name="target"/>: "$name" for a variable, "name" for a fixed target.</summary>
    public WithAttribute(string target) => Target = target;

    /// <summary>The pair's target as declared, or null for the component alone.</summary>
    public string? Target { get; }
}

/// <summary>A term that must not match.</summary>
[AttributeUsage(AttributeTargets.Struct, AllowMultiple = true, Inherited = false)]
public sealed class WithoutAttribute<T> : Attribute
    where T : unmanaged
{
    /// <summary>The component alone.</summary>
    public WithoutAttribute() { }

    /// <summary>The pair with <paramref name="target"/>: "$name" for a variable, "name" for a fixed target.</summary>
    public WithoutAttribute(string target) => Target = target;

    /// <summary>The pair's target as declared, or null for the component alone.</summary>
    public string? Target { get; }
}
