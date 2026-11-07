using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// What effects gave an entity of one named trait from one effect line (decisions 253, 264, 265
/// and 350): a <c>(Stacks, source)</c> pair, its source the line and the trait, holding how many
/// times that line added it, until a <c>remove</c> takes the trait. In Flecs' sparse storage
/// (decision 259): few entities hold any, and a stack added or taken moves no row. Read on the
/// sim's thread only (decision 182).
/// </summary>
[Sparse]
internal struct Stacks
{
    /// <summary>How many times the line added the trait, at least 1.</summary>
    public int Count;
}
