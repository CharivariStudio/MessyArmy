using Loum.Authoring;
using Loum.Core;

namespace Loum.Tests.Authoring;

// The declarations the loader's tests read data with, through this assembly's generated
// LoumData.Shapes: one of each kind the reader knows.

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
    [Count(Min = 1)] public IdMap<UnitEntry, long>? Recruits;

    private static void Check(in FactionEntry faction, Id<FactionEntry> self, DataCheck check)
    {
        if (faction.Recruits is null) return;
        foreach (var (unit, _) in faction.Recruits)
            if (!check.Data.Chain(unit).Contains(self))
                check.Error(nameof(Recruits), unit, $"`{check.Data.Key(unit)}` isn't a `{check.Data.Key(self)}`.");
    }
}

[Section("units")]
public partial struct UnitEntry
{
    public Id<FactionEntry> Is;
    public Traits Traits;
    public Id<FactionEntry>? Rival;
    [Count(Min = 0)] public long? Cost;
}

[Section("templates")]
public partial struct TemplateEntry
{
    public Id<TemplateEntry>? Is;
}

[Word("needs", KeyedBy = "need", On = [typeof(UnitEntry)])]
public partial struct NeedData
{
    [Percent(Min = 0, Max = 100)] public long Start;
    [Rate(UnitKind.Percent, Min = 0, Exclusive = true)] public Rate? Decay;
}

[Word("mobile", On = [typeof(UnitEntry), typeof(FamilyEntry)])]
public partial struct MobileData
{
    [Count(Min = 1)] public long Speed;
}

// A check that misuses DataCheck: programming errors, refused at load.
[Section("probes")]
public partial struct ProbeEntry
{
    [Count] public long? Misnamed;
    [Count] public long? NoIds;
    [Count] public IdMap<UnitEntry, long>? Units;

    private static void Check(in ProbeEntry probe, Id<ProbeEntry> self, DataCheck check)
    {
        if (probe.Misnamed is not null) check.Error("Misnamd", "never reported");
        if (probe.NoIds is not null) check.Error(nameof(NoIds), self, "never reported");   // a field holding no ids
        if (probe.Units is not null) check.Error(nameof(Units), self, "never reported");   // ids of units, not probes
    }
}
