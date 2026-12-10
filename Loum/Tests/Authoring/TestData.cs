using Loum.Authoring;
using Loum.Ecs;
using Loum.Tests.Ecs;
using Loum.Values;

namespace Loum.Tests.Authoring;

// The declarations the loader's and the sim's tests read data with, through this assembly's
// generated LoumGame.Definition: one of each kind the reader knows.

[SectionData("families", Scope = "family")]
public partial struct FamilyEntry
{
    public TraitBlock Traits;

    // A type's own side, one for the type (decision 327).
    public TraitBlock? Shared;
}

[SectionData("factions", Scope = "faction")]
public partial struct FactionEntry
{
    public Id<FamilyEntry> Is;
    public TraitBlock Traits;
    public TraitBlock? Shared;

    [Count(Min = 1)]
    public IdMap<UnitEntry, long>? Recruits;

    private static void Check(in FactionEntry faction, Id<FactionEntry> self, DataCheck check)
    {
        if (faction.Recruits is null)
            return;
        foreach (var (unit, _) in faction.Recruits)
        {
            if (!check.Data.Chain(unit).Contains(self))
                check.Error(nameof(Recruits), unit, $"`{check.Data.Key(unit)}` isn't a `{check.Data.Key(self)}`.");
        }
    }
}

[SectionData("units", Spawns = true)]
public partial struct UnitEntry
{
    public Id<FactionEntry> Is;
    public TraitBlock Traits;
    public TraitBlock? Shared;
    public Id<FactionEntry>? Rival;

    [Count(Min = 0)]
    public long? Cost;
}

// Things in the world whose entries inherit from each other, as a game's unit types may: `is`
// within the section, so the data can write a cycle the loader must report (and not walk forever).
[SectionData("critters", Spawns = true)]
public partial struct CritterEntry
{
    public Id<CritterEntry>? Is;
    public TraitBlock? Traits;
}

[SectionData("templates")]
public partial struct TemplateEntry
{
    public Id<TemplateEntry>? Is;
    public TraitBlock? Traits;

    // Names with numbers, empty or not (decision 160's NameMap beyond gauges).
    [Count]
    public NameMap? Tiers;

    // A stat named in a section's field, as a modifier names one (decision 297).
    public Stat? Watched;
}

// Each unit's own: never a type's as one (decision 289).
[TraitData("needs", KeyedBy = "need", On = [typeof(UnitEntry)], Sharing = Sharing.Never)]
public partial struct NeedData
{
    [Percent(Min = 0, Max = 100)]
    public long Start;

    [Rate(UnitKind.Percent, Min = 0, Exclusive = true)]
    public Rate? Decay;

    private static void Bake(in NeedData need, TraitBake bake)
    {
        bake.Set(new Hunger { Value = need.Start });
        bake.Set(new HungerLimits { Min = 0, Max = 10_000 });
    }
}

[TraitData("mobile", On = [typeof(UnitEntry), typeof(FamilyEntry), typeof(TemplateEntry)])]
public partial struct MobileData
{
    [Count(Min = 1)]
    public long Speed;

    private static void Bake(in MobileData mobile, TraitBake bake) =>
        bake.Set(new Speed { MilliTilesPerTick = mobile.Speed });
}

// Decision 508's test: a second trait baking `mobile`'s component, which no data may give an entry with `mobile`
// on the same prefab or along its `is` chain.
[TraitData("pace", On = [typeof(UnitEntry)])]
public partial struct PaceData
{
    [Count(Min = 1)]
    public long Speed;

    private static void Bake(in PaceData pace, TraitBake bake) =>
        bake.Set(new Speed { MilliTilesPerTick = pace.Speed });
}

// Read and checked, with no Bake yet: not in the sim, and reported as new (decision 108).
[TraitData("drafts", On = [typeof(UnitEntry)])]
public partial struct DraftData
{
    [Count(Min = 0)]
    public long Lines;
}

// A Bake that goes wrong, for the sim's failure paths: code 0 sets a tag, 2 a stat on a trait with
// no key, 3 a stat's limits alone, any other throws.
[TraitData("faults", On = [typeof(UnitEntry)])]
public partial struct FaultData
{
    [Count]
    public long Code;

    private static void Bake(in FaultData fault, TraitBake bake)
    {
        switch (fault.Code)
        {
            case 0:
                bake.Set(new Asleep());
                break;
            case 2:
                bake.SetStat(5, new Limits(0, 10, Rate.Never));
                break;
            case 3:
                bake.Set(new Limits(0, 10, Rate.Never));
                break;
            default:
                throw new TimeoutException("a Bake failed");
        }
    }
}

// A keyed trait baking a stat through Loum's own SetStat, as vitals does: each unit its own value
// from 0 to 100, for what reads a trait's values (merges, trees, the bake). A stat named in the
// data is a named trait's (decision 304): `calm: { stats: { value: { ... } } }`, as the tests write it.
// A type may hold its own through `shared` (decisions 288, 289 and 334), baked on its companion.
[TraitData("moods", KeyedBy = "mood", On = [typeof(UnitEntry), typeof(FactionEntry)], Sharing = Sharing.Yes)]
public partial struct MoodData
{
    [Percent(Min = 0, Max = 100)]
    public long Start;

    [Rate(UnitKind.Percent, Min = 0)]
    public Rate? Decay;

    private static void Bake(in MoodData mood, TraitBake bake) =>
        bake.SetStat(mood.Start, new Limits(0, 10_000, mood.Decay ?? Rate.Never));
}

// A stat (decision 150), for the stat systems: each unit its own value from 0 to `max`, decaying
// by `decay`, or by `fault`'s broken limits (Max below Min).
[TraitData("vitals", KeyedBy = "vital", On = [typeof(UnitEntry)])]
public partial struct VitalData
{
    [Count]
    public long Start;

    [Count(Min = 0)]
    public long Max;

    [Rate(UnitKind.Integer)]
    public Rate? Decay;

    [Count]
    public long? Floor;

    private static void Bake(in VitalData vital, TraitBake bake) =>
        bake.SetStat(vital.Start, new Limits(vital.Floor ?? 0, vital.Max, vital.Decay ?? Rate.Never));
}

// Maps inside a trait (decision 293): keyed by ids and by names, merged key by key down a chain.
// No Bake: read, checked and merged, not in the sim.
[TraitData("stocks", On = [typeof(UnitEntry), typeof(FamilyEntry)])]
public partial struct StockData
{
    // Required: a value written in part takes it from further up its chain (decision 292).
    [Count(Min = 0)]
    public long Size;

    [Count(Min = 0)]
    public IdMap<UnitEntry, long>? Kept;

    [Count]
    public NameMap? Grades;

    // A stat a trait's field names, as a section's can (decision 306: left unset when it names none).
    public Stat? Watched;
}

// Blocks nested in a trait (decision 501), a block in a block among them, each merged field by field down a chain,
// its maps key by key. No Bake: read, checked and merged, not in the sim.
[TraitData("works", On = [typeof(UnitEntry), typeof(FamilyEntry)])]
public partial struct WorkData
{
    [Count(Min = 0)]
    public long? Pace;

    public NeedsBlock? Needs;
}

[BlockData]
public partial struct NeedsBlock
{
    // Required once the block is written: from any level of the chain (decision 292).
    [Count(Min = 0)]
    public long Points;

    [Count(Min = 1)]
    public IdMap<UnitEntry, long>? Crew;

    [Count]
    public NameMap? Goods;

    // Left unset when it names no stat (decision 306).
    public Stat? Watched;

    public TierBlock? Tier;
}

[BlockData]
public partial struct TierBlock
{
    [Count(Min = 1)]
    public long Level;

    [Count]
    public long? Bonus;
}

// Quotas (decision 502): a count of units per family and `any`, merged key by key down a chain, `any` one more key,
// in a trait and in a block, as a building site's crew will be. No Bake: read, checked and merged, not in the sim.
[TraitData("sites", On = [typeof(UnitEntry), typeof(FamilyEntry)])]
public partial struct SiteData
{
    [Count(Min = 1)]
    public IdQuota<FamilyEntry>? Crew;

    public CrewBlock? Start;
}

[BlockData]
public partial struct CrewBlock
{
    [Count(Min = 1)]
    public IdQuota<FamilyEntry>? Families;

    [Count(Min = 0)]
    public long? Points;

    // The one quota of factions: `any` is reserved in a section a quota inside a block names too.
    [Count(Min = 1)]
    public IdQuota<FactionEntry>? Squads;
}

// The one quota of templates, which inherit from each other within their section: merged down a chain, the quota still
// walks a unit's chain up the section, loaded or baked (decision 502). No Bake: read and merged, not in the sim.
[TraitData("packs", On = [typeof(TemplateEntry)])]
public partial struct PackData
{
    [Count(Min = 1)]
    public IdQuota<TemplateEntry>? Herd;
}

// A block in a line (decisions 318 and 501): a line is whole as written, so is a block in it, its required fields
// checked as read. No Bake: read and checked, not in the sim.
[TraitData("drills", Lines = true, On = [typeof(UnitEntry)])]
public partial struct DrillData
{
    [Count(Min = 1)]
    public long Reps;

    public TierBlock? Tier;

    public AimBlock? Aim;
}

// A required block of optional fields, in a trait and in a line (decision 501): written with no field, it stays written,
// a trait's taking every field from further up. No Bake: read and checked, not in the sim.
[TraitData("tasks", On = [typeof(UnitEntry), typeof(FamilyEntry)])]
public partial struct TaskData
{
    [Count]
    public long? Pace;

    public OptsBlock Opts;
}

[TraitData("routines", Lines = true, On = [typeof(UnitEntry)])]
public partial struct RoutineData
{
    [Count(Min = 1)]
    public long Reps;

    public OptsBlock Opts;
}

[BlockData]
public partial struct OptsBlock
{
    [Count]
    public long? Extra;

    public Stat? Watch;
}

// A required stat inside an optional block: naming no stat, it leaves its line out whole (decisions 306 and 501).
[BlockData]
public partial struct AimBlock
{
    public StatPath Path;
}

// A game's own line trait (decision 318): its lines add up, its first field a stat with its part
// (decision 322), the short form. No Bake: read and checked, not in the sim.
[TraitData("marks", Lines = true, On = [typeof(UnitEntry), typeof(FamilyEntry)])]
public partial struct MarkData
{
    public StatPath Stat;

    [Count(Min = 0)]
    public long? Weight;

    // Optional: naming no stat leaves it unset, the line kept (decision 306).
    public StatPath? Also;
}

/// <summary>A dose's amount: one key of two, each with its unit (decision 324).</summary>
public enum DoseKind
{
    /// <summary><c>flat: 1.5</c>, a number with two decimals.</summary>
    [Decimal(Min = -100, Max = 100)]
    Flat,

    /// <summary><c>percent: 50</c>, a whole percent.</summary>
    [Count(Min = -100, Max = 100)]
    Percent,
}

// A choice merged down a chain as one field (decision 324): a level writing one key replaces the other.
[TraitData("doses", On = [typeof(UnitEntry), typeof(FamilyEntry)])]
public partial struct DoseData
{
    public Choice<DoseKind, long> Amount;

    // A stat with its part in a trait holding one value, merged down a chain (decision 322).
    public StatPath? Aim;
}

// A shared state a trait bakes (decision 42): one value on the prefab, which play may change for
// every unit below at once (decision 294: a prefab bakes only the traits its level gives).
[SharedState]
public struct Banner
{
    public long Color;
}

[TraitData("banner", On = [typeof(UnitEntry), typeof(FamilyEntry)])]
public partial struct BannerData
{
    [Count]
    public long Color;

    private static void Bake(in BannerData banner, TraitBake bake) => bake.Set(new Banner { Color = banner.Color });
}

// A one-block section naming entries: what the bake writes after every id it names; its check, reported at `rules:`.
[SectionData("rules", Single = true)]
public partial struct RuleSettings
{
    public Id<UnitEntry>? Leader;

    [Count(Min = 1)]
    public IdMap<UnitEntry, long>? Garrison;

    // The sub-tiles a side a tile is cut into (decision 445): what FootprintCommand writes the rows at.
    [Count(Min = 2, Max = 8)]
    public long? SubTiles;

    // The one quota of critters, in a section's own fields: `any` is reserved there too, and critters inherit from each
    // other within their section, so a unit fills any place its chain reaches there (decision 502).
    [Count(Min = 1)]
    public IdQuota<CritterEntry>? Herd;

    private static void Check(in RuleSettings rules, DataCheck check)
    {
        if (rules.Leader is not { } leader || rules.Garrison is not { } garrison)
            return;
        foreach (var (unit, _) in garrison)
        {
            if (ReferenceEquals(unit, leader))
                check.Error(nameof(Garrison), unit, $"`{check.Data.Key(leader)}` leads: it isn't in the garrison too.");
        }
        if (garrison.Count > 2)
            check.Error(nameof(Leader), $"`{check.Data.Key(leader)}` leads {garrison.Count} kinds: at most 2.");
    }
}

// A check that misuses DataCheck: programming errors, refused at load.
[SectionData("probes")]
public partial struct ProbeEntry
{
    [Count]
    public long? Misnamed;

    [Count]
    public long? NoIds;

    [Count]
    public IdMap<UnitEntry, long>? Units;

    private static void Check(in ProbeEntry probe, Id<ProbeEntry> self, DataCheck check)
    {
        if (probe.Misnamed is not null)
            check.Error("Misnamd", "never reported");
        if (probe.NoIds is not null)
            check.Error(nameof(NoIds), self, "never reported"); // a field holding no ids
        if (probe.Units is not null)
            check.Error(nameof(Units), self, "never reported"); // ids of units, not probes
    }
}

// Names the designer picks (decision 425's `moves`), one required and one not, and a check that warns.
[SectionData("gaits")]
public partial struct GaitEntry
{
    public string Moves;

    public string? Else;

    private static void Check(in GaitEntry gait, Id<GaitEntry> self, DataCheck check)
    {
        if (gait.Else == gait.Moves)
            check.Warning(nameof(Else), $"`{check.Data.Key(self)}` moves by `{gait.Moves}` either way.");
    }
}

// Footprints' fields (decisions 437, 444 and 500): a tile from another, rows of sub-tiles and shapes, one of each
// required and one not, and a footprint drawn as whole tiles.
[SectionData("plots")]
public partial struct PlotEntry
{
    public TileOffset From;

    public TileRows Rows;

    public TileOffset? Shift;

    public TileRows? Spare;

    public Shapes? Outline;

    public TileGrid? Grid;
}

// Footprints as a game declares them (decisions 441 and 444): a section keyed by its critters' ids, what
// FootprintCommand writes into its generated file (#143).
[SectionData("footprints")]
public partial struct FootprintEntry
{
    public Shapes Shapes;

    public TileOffset? From;

    public TileRows Rows;
}

// A game's own event (decision 342): `on_poke` hooks fire on the entity poked, raised by a test's system.
[HookEvent("poke")]
public readonly record struct Poked(Entity Target) : IHookEvent
{
    /// <summary>The entity poked.</summary>
    public Entity Subject => Target;
}

// A game's own effect form (decision 337): read and checked, left to the game's system, never run
// by Loum's effects pass, so reported new and left out.
[EffectData("shout")]
public partial struct Shout
{
    [Count(Min = 1)]
    public long Times;

    // The one quota of gaits, in an effect's fields: `any` is reserved there too (decision 502).
    [Count(Min = 1)]
    public IdQuota<GaitEntry>? Crowd;
}
