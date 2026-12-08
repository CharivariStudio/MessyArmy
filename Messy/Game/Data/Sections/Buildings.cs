using Loum.Authoring;
using Messy.Game.Traits;

namespace Messy.Game;

/// <summary>
/// Represent any building entry of the game
/// </summary>
[SectionData("buildings", Spawns = true)]
public partial struct BuildingEntry
{
    /// <summary>
    /// Allow building to have traits
    /// </summary>
    public TraitBlock Traits;

    /// <summary>
    /// Building could be linked to a faction
    /// </summary>
    public Id<FactionEntry>? Faction;

    // Decision 503: a building that can be built needs the tiles it stands on, its `footprint` trait. One placed
    // already built may have one without `constructible`, so only `constructible` without `footprint` is refused.
    private static void Check(in BuildingEntry building, Id<BuildingEntry> self, DataCheck check)
    {
        if (building.Traits.Has<ConstructibleData>() && !building.Traits.Has<FootprintData>())
        {
            check.Error(
                nameof(Traits),
                $"`{check.Data.Key(self)}` is constructible but holds no `footprint`: write the tiles it covers under its `traits:`, `footprint: {{ tiles: [ \"##\", \"#.\" ] }}`, each `#` a tile it covers and `.` one it leaves free (decision 503)."
            );
        }
    }
}
