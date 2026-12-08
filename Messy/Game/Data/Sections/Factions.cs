using Loum.Authoring;

namespace Messy.Game;

/// <summary>A faction (<c>factions:</c>): a family's member, the player recruits whole factions.</summary>
[SectionData("factions", Scope = "faction")]
public partial struct FactionEntry
{
    /// <summary>The family it belongs to.</summary>
    public Id<FamilyEntry> Is;

    /// <summary>The traits every unit of the faction gets.</summary>
    public TraitBlock Traits;

    /// <summary>The faction's own side, one for the whole faction (decisions 271 and 327): its averages.</summary>
    public TraitBlock? Shared;

    /// <summary>The units recruiting it brings, each a whole number of at least 1 (decision 74), at most what one spawn holds.</summary>
    [Count(Min = 1, Max = int.MaxValue)]
    public IdMap<UnitEntry, long> Recruits;

    // Decision 74: a faction brings its own units, so each one's chain reaches it.
    private static void Check(in FactionEntry faction, Id<FactionEntry> self, DataCheck check)
    {
        foreach (var (unit, _) in faction.Recruits)
        {
            if (!check.Data.Chain(unit).Contains(self))
            {
                check.Error(
                    nameof(Recruits),
                    unit,
                    $"`{check.Data.Key(unit)}` isn't a `{check.Data.Key(self)}`: its `is` chain doesn't reach this faction."
                );
            }
        }
    }
}
