using Loum.Presentation;

namespace MessyArmy;

/// <summary>
/// A <see cref="BenchNode2D"/> nested in <c>BenchGoblin.tscn</c>: it must take no id (the root, constructed first, took
/// the scope's), and it finds its scene's leader, the goblin, through [InjectFromScene].
/// </summary>
internal sealed partial class BenchPet : BenchNode2D
{
    /// <summary>Its scene's leader, once it's in the tree.</summary>
    [InjectFromScene]
    internal partial IBenchLeader? Leader { get; }

    /// <summary>The leader's shout as the pet read it when ready; empty for none.</summary>
    public string Heard { get; private set; } = "";

    /// <summary>Reads its leader.</summary>
    public override void _Ready() => Heard = Leader?.Shout ?? "";
}
