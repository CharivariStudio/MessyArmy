namespace Loum.Authoring;

/// <summary>
/// What a type holds through <c>shared</c> (decisions 272, 331 and 333): the named traits its blocks
/// include, held from load (<see cref="Static"/>); those the <c>while</c>s running on it can grant
/// it in play (<see cref="Gainable"/>); each with what it includes; and those <c>while</c>s, its
/// blocks' and the ones of every trait it holds, each with the block writing it (a section's own at
/// index -1, a named trait's in <see cref="TraitEntry"/>). Units below it point to what it holds.
/// </summary>
internal sealed record TypeShared(
    SortedSet<int> Static,
    SortedSet<int> Gainable,
    List<(Type Section, int Index, WhileRule Rule)> Rules
)
{
    /// <summary>The named traits its <c>shared</c> blocks include by name, without what they include: what a <c>remove</c> at the type takes (decision 346).</summary>
    public SortedSet<int> Named { get; } = [];

    /// <summary>True when the type holds <paramref name="trait"/> from load or can gain it in play.</summary>
    public bool Holds(int trait) => Static.Contains(trait) || Gainable.Contains(trait);
}
