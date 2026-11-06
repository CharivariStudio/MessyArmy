using Loum.Authoring;

namespace Messy.Game;

/// <summary>A family (<c>families:</c>): the root of a faction's chain, shared by everything below it.</summary>
[SectionData("families", Scope = "family")]
public partial struct FamilyEntry
{
    /// <summary>The traits that apply to every faction of the family and their units.</summary>
    public TraitBlock Traits;

    /// <summary>The family's own side, one for the whole family (decisions 271 and 327): its averages.</summary>
    public TraitBlock? Shared;
}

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

/// <summary>How a game starts (<c>start:</c>, decision 120): Messy's own, read by <see cref="MessyStart"/>.</summary>
[SectionData("start", Single = true)]
public partial struct StartSettings
{
    /// <summary>How many factions the player picks, at least 1: each brings its recruits.</summary>
    [Count(Min = 1, Max = int.MaxValue)]
    public long Factions;
}

/// <summary>A unit (<c>units:</c>): what's spawned, one of a faction.</summary>
[SectionData("units", Spawns = true)]
public partial struct UnitEntry
{
    /// <summary>The faction it belongs to.</summary>
    public Id<FactionEntry> Is;

    /// <summary>The unit's own traits, the named traits it includes, its needs among them (decision 277).</summary>
    public TraitBlock Traits;
}
