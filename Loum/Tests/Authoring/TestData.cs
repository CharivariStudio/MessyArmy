using Loum.Authoring;
using Loum.Ecs;
using Loum.Tests.Ecs;
using Loum.Values;

namespace Loum.Tests.Authoring;

// The declarations the loader's and the sim's tests read data with, through this assembly's
// generated LoumGame.Definition: one of each kind the reader knows.

[Section("families", Scope = "family")]
public partial struct FamilyEntry
{
    public Words Traits;
}

[Section("factions", Scope = "faction")]
public partial struct FactionEntry
{
    public Id<FamilyEntry> Is;
    public Words Traits;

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

[Section("units", Spawns = true)]
public partial struct UnitEntry
{
    public Id<FactionEntry> Is;
    public Words Traits;
    public Id<FactionEntry>? Rival;

    [Count(Min = 0)]
    public long? Cost;
}

[Section("templates")]
public partial struct TemplateEntry
{
    public Id<TemplateEntry>? Is;
    public Words? Traits;

    // Names with numbers, empty or not (decision 160's NameMap beyond gauges).
    [Count]
    public NameMap? Tiers;
}

[Word("needs", KeyedBy = "need", On = [typeof(UnitEntry)])]
public partial struct NeedData
{
    [Percent(Min = 0, Max = 100)]
    public long Start;

    [Rate(UnitKind.Percent, Min = 0, Exclusive = true)]
    public Rate? Decay;

    private static void Bake(in NeedData need, WordBake bake)
    {
        bake.Set(new Hunger { Value = need.Start });
        bake.Set(new HungerLimits { Min = 0, Max = 10_000 });
    }
}

[Word("mobile", On = [typeof(UnitEntry), typeof(FamilyEntry), typeof(TemplateEntry)])]
public partial struct MobileData
{
    [Count(Min = 1)]
    public long Speed;

    private static void Bake(in MobileData mobile, WordBake bake) =>
        bake.Set(new Speed { MilliTilesPerTick = mobile.Speed });
}

// Read and checked, with no Bake yet: not in the sim, and reported as new (decision 108).
[Word("drafts", On = [typeof(UnitEntry)])]
public partial struct DraftData
{
    [Count(Min = 0)]
    public long Lines;
}

// A Bake that goes wrong, for the sim's failure paths: code 0 sets a tag, 2 a stat on a word with
// no key, 3 a stat's limits alone, any other throws.
[Word("faults", On = [typeof(UnitEntry)])]
public partial struct FaultData
{
    [Count]
    public long Code;

    private static void Bake(in FaultData fault, WordBake bake)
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

// Stats in %, as gauges read them (decisions 158 to 160): each unit its own value from 0 to 100 %.
[Word("moods", KeyedBy = "mood", On = [typeof(UnitEntry), typeof(FactionEntry)], Stats = true)]
public partial struct MoodData
{
    [Percent(Min = 0, Max = 100)]
    public long Start;

    [Rate(UnitKind.Percent, Min = 0)]
    public Rate? Decay;

    private static void Bake(in MoodData mood, WordBake bake) =>
        bake.SetStat(mood.Start, new Limits(0, 10_000, mood.Decay ?? Rate.Never));
}

// A word of stats whose Bake gives limits past 100 %, which SetStat refuses (decision 160).
[Word("sparks", KeyedBy = "spark", On = [typeof(UnitEntry)], Stats = true)]
public partial struct SparkData
{
    [Count(Min = 0)]
    public long Max;

    private static void Bake(in SparkData spark, WordBake bake) =>
        bake.SetStat(0, new Limits(0, spark.Max, Rate.Never));
}

// A word of stats with no Bake: a gauge over it would never have a unit.
[Word("silences", KeyedBy = "silence", On = [typeof(UnitEntry)], Stats = true)]
public partial struct SilenceData
{
    [Count]
    public long Depth;
}

// A stat (decision 150), for the stat systems: each unit its own value from 0 to `max`, decaying
// by `decay`, or by `fault`'s broken limits (Max below Min).
[Word("vitals", KeyedBy = "vital", On = [typeof(UnitEntry)])]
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

    private static void Bake(in VitalData vital, WordBake bake) =>
        bake.SetStat(vital.Start, new Limits(vital.Floor ?? 0, vital.Max, vital.Decay ?? Rate.Never));
}

// Maps inside a word (decision 293): keyed by ids and by names, merged key by key down a chain.
// No Bake: read, checked and merged, not in the sim.
[Word("stocks", On = [typeof(UnitEntry), typeof(FamilyEntry)])]
public partial struct StockData
{
    // Required: a value written in part takes it from further up its chain (decision 292).
    [Count(Min = 0)]
    public long Size;

    [Count(Min = 0)]
    public IdMap<UnitEntry, long>? Kept;

    [Count]
    public NameMap? Grades;
}

// A shared state a word bakes (decision 42): one value on the prefab, which play may change for
// every unit below at once (decision 294: a prefab bakes only the words its level gives).
[SharedState]
public struct Banner
{
    public long Color;
}

[Word("banner", On = [typeof(UnitEntry), typeof(FamilyEntry)])]
public partial struct BannerData
{
    [Count]
    public long Color;

    private static void Bake(in BannerData banner, WordBake bake) => bake.Set(new Banner { Color = banner.Color });
}

// A one-block section naming entries: what the bake writes after every id it names.
[Section("rules", Single = true)]
public partial struct RuleSettings
{
    public Id<UnitEntry>? Leader;

    [Count(Min = 1)]
    public IdMap<UnitEntry, long>? Garrison;
}

// A check that misuses DataCheck: programming errors, refused at load.
[Section("probes")]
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
