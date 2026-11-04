namespace Loum.Ecs;

/// <summary>
/// A component whose size the data decides, a whole number of 64-bit words (decision 203): one
/// bit per trait or per <c>while</c> of the data, registered by size when the sim is made, so it
/// has no C# type. Made by <see cref="World.RegisterWords"/> only, which keeps its size: a query
/// term on it, read with <see cref="Query.Chunk.Words"/> or <see cref="Query.Chunk.SharedWords"/>,
/// is checked against what was registered, never what a caller says.
/// </summary>
internal readonly struct WordsComponent
{
    internal WordsComponent(ulong id, int words, ComponentKind kind)
    {
        Id = id;
        Words = words;
        Kind = kind;
    }

    /// <summary>Its Flecs id.</summary>
    public ulong Id { get; }

    /// <summary>Its size in 64-bit words.</summary>
    public int Words { get; }

    /// <summary>How it's copied to instances, as a typed component's kind (decision 42).</summary>
    public ComponentKind Kind { get; }

    /// <summary>Its size in bytes.</summary>
    public int Bytes => Words * sizeof(ulong);
}
