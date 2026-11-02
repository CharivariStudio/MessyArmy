using Loum.Authoring;
using Loum.Tests.Ecs;
using Loum.Values;

namespace Loum.Tests.Authoring;

// The declarations the loader's and the sim's tests read data with, through this assembly's
// generated LoumGame.Definition: one of each kind the reader knows.

[Section("families")]
public partial struct FamilyEntry
{
    public Traits Traits;
}

[Section("factions")]
public partial struct FactionEntry
{
    public Id<FamilyEntry> Is;
    public Traits Traits;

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
    public Traits Traits;
    public Id<FactionEntry>? Rival;

    [Count(Min = 0)]
    public long? Cost;
}

[Section("templates")]
public partial struct TemplateEntry
{
    public Id<TemplateEntry>? Is;
    public Traits? Traits;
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

// A Bake that goes wrong, for the sim's failure paths: code 0 sets a tag, any other throws.
[Word("faults", On = [typeof(UnitEntry)])]
public partial struct FaultData
{
    [Count]
    public long Code;

    private static void Bake(in FaultData fault, WordBake bake)
    {
        if (fault.Code != 0)
            throw new TimeoutException("a Bake failed");
        bake.Set(new Asleep());
    }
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
