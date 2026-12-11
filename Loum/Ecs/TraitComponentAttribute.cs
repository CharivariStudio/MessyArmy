namespace Loum.Ecs;

/// <summary>
/// A named trait of the data as a component (decision 511): on a struct the bake writes into the game's own code, its
/// committed file of trait components, never by hand. Its presence is the trait held, its bit the one truth (a Flecs tag
/// mirroring it where the trait is stored as a table), and a query reads it as one term, <c>Read&lt;Builder&gt;</c>, its
/// stats as properties, <c>b.Builder.Rate</c>, their columns taken once a chunk.
/// </summary>
/// <param name="key">The trait's key in the data, <c>builder</c>.</param>
/// <param name="stats">The stats the trait declares, by their names within it, <c>rate</c> for <c>builder.rate</c>.</param>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class TraitComponentAttribute(string key, params string[] stats) : Attribute
{
    /// <summary>The trait's key in the data.</summary>
    public string Key { get; } = key;

    /// <summary>The stats the trait declares, by their names within it.</summary>
    public IReadOnlyList<string> Stats { get; } = stats;
}
