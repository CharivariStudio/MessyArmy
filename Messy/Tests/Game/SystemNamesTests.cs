using Loum.Core;
using Messy.Game;

namespace Messy.Tests.Game;

/// <summary>
/// Messy's systems by their full type names, which seed their random streams and name them in a save (decision 62):
/// renaming one, or moving it to another namespace, changes every seed's game.
/// </summary>
public sealed class SystemNamesTests
{
    // Changing this list reseeds the game: maps, starts and every pinned checksum and route move with it. Do it on
    // purpose, as when the systems moved to Messy.Game.Systems (#280) and were renamed to <Responsibility>System
    // (decision 516, #354), and update those tests knowingly. The Godot smoke run's seed moves too, `Smoke.Seed` in
    // MessyArmy/Scripts/Smoke/Smoke.cs: re-pick one whose map has a tile for its walk between two trunks (#396).
    [Fact]
    public void Messys_systems_keep_their_full_names_which_seed_their_streams()
    {
        var systems = typeof(MessyMap)
            .Assembly.GetTypes()
            .AsValueEnumerable()
            .Where(static t => t is { IsClass: true, IsAbstract: false } && typeof(ISystem).IsAssignableFrom(t))
            .Select(static t => t.FullName!) // !: a concrete class has one
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            [
                "Messy.Game.Systems.ConstructionSystem",
                "Messy.Game.Systems.MapSystem",
                "Messy.Game.Systems.MovementSystem",
                "Messy.Game.Systems.NeedsSystem",
            ],
            systems
        );
    }
}
