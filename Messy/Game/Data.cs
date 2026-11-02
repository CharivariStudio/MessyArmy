using Loum.Authoring;
using Loum.Values;

namespace Messy.Game;

/// <summary>A family (<c>families:</c>): the root of a faction's chain, shared by everything below it.</summary>
[Section("families")]
public partial struct FamilyEntry
{
    /// <summary>The words that apply to every faction of the family and their units.</summary>
    public Traits Traits;
}

/// <summary>A faction (<c>factions:</c>): a family's member, the player recruits whole factions.</summary>
[Section("factions")]
public partial struct FactionEntry
{
    /// <summary>The family it belongs to.</summary>
    public Id<FamilyEntry> Is;

    /// <summary>The words every unit of the faction gets.</summary>
    public Traits Traits;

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
[Section("start", Single = true)]
public partial struct StartSettings
{
    /// <summary>How many factions the player picks, at least 1: each brings its recruits.</summary>
    [Count(Min = 1, Max = int.MaxValue)]
    public long Factions;
}

/// <summary>A unit (<c>units:</c>): what's spawned, one of a faction.</summary>
[Section("units", Spawns = true)]
public partial struct UnitEntry
{
    /// <summary>The faction it belongs to.</summary>
    public Id<FactionEntry> Is;

    /// <summary>The unit's own words: its needs.</summary>
    public Traits Traits;
}

/// <summary>
/// One need (<c>needs: { hunger: {...} }</c>), in %: where it starts on a new unit, and how fast it
/// goes down. A need a unit doesn't list doesn't exist for it.
/// </summary>
[Word("needs", KeyedBy = "need", On = [typeof(UnitEntry)])]
public partial struct NeedData
{
    /// <summary>The value a unit starts with, 0 to 100 %.</summary>
    [Percent(Min = 0, Max = 100)]
    public long Start;

    /// <summary>How much it goes down, spread evenly; never down without one.</summary>
    [Rate(UnitKind.Percent, Min = 0, Exclusive = true)]
    public Rate? Decay;

    // Decision 104: each unit its own value, the limits shared on the prefab.
    private static void Bake(in NeedData need, WordBake bake)
    {
        bake.Set(new NeedValue { Value = need.Start });
        bake.Set(
            new NeedLimits
            {
                Min = 0,
                Max = 10_000,
                Decay = need.Decay ?? Rate.Never,
            }
        );
    }
}
