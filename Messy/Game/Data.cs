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

/// <summary>
/// The map (<c>map:</c>, decision 412): how big it is, in tiles a side. A throwaway generator gives each tile its terrain
/// from the sim's seed until the camp's own generator replaces it (<see cref="MessyMap"/>).
/// </summary>
[SectionData("map", Single = true)]
public partial struct MapSettings
{
    /// <summary>Tiles a side, the map being square: at most 32768, so a point in milli-tiles fits an int.</summary>
    [Count(Min = 1, Max = MessyMap.MaxSize)]
    public long Size;
}

/// <summary>
/// A unit that walks (<c>mobile: { speed: 2.5 }</c>, decisions 374 and 411): it gets a <see cref="Position"/>, a
/// <see cref="Walk"/>, and its speed as a <see cref="Mobile"/>.
/// </summary>
[TraitData("mobile", On = [typeof(UnitEntry)], Sharing = Sharing.Never)]
public partial struct MobileData
{
    /// <summary>Tiles per second, more than 0 and less than 1000: whole milli-tiles per tick (2.5 at 20 ticks a second is 125).</summary>
    [Speed(Min = 0, Max = 1000, Exclusive = true)]
    public long Speed;

    // Its position and its walk are placed by Messy's start (Mapping), its goal where it stands.
    private static void Bake(in MobileData mobile, TraitBake bake)
    {
        bake.Set(new Mobile { Speed = (int)mobile.Speed });
        bake.Set(new Position());
        bake.Set(new Walk());
    }
}
