using System.Globalization;

namespace Loum.Authoring;

/// <summary>
/// A gauge (decisions 158 to 161 and 174): a stat split into zones, each from its lower bound to
/// the next one, so a unit is always in one zone. Loum's own section, written under the stat's
/// word and keyed by its key, the gauge being its stat's: <c>gauges: { needs: { hunger: { margin: 2,
/// zones: { starving: 0, hungry: 20, fed: 50 } } } }</c>, read for every host that has the stat.
/// </summary>
[Section("gauges")]
public partial struct GaugeEntry
{
    /// <summary>The stat it splits, a value from 0 to 100 % (decision 160): its own path, never written.</summary>
    public Stat Stat;

    /// <summary>
    /// How far below a zone's bound a unit goes back down: up a zone at the bound, down only
    /// this much below it, so a value at a bound doesn't flicker. None without it.
    /// </summary>
    [Percent(Min = 0, Max = 100)]
    public long? Margin;

    /// <summary>Each zone's lower bound, in %: the first at 0, each above the one before.</summary>
    [Percent(Min = 0, Max = 100)]
    public NameMap Zones;

    /// <summary>The section's shape, for Loum's own code: its key and the field filled from the path.</summary>
    internal static SectionShape<GaugeEntry> Section => Of<GaugeEntry>();

    private static SectionShape<T> Of<T>()
        where T : struct, ISectionData<T> => T.Shape;

    // The header's rules for gauges: the first zone at the stat's minimum (a stat runs from 0 %),
    // bounds rising, and zone names unique across every gauge (an event names a zone alone).
    private static void Check(in GaugeEntry gauge, Id<GaugeEntry> self, DataCheck check)
    {
        var zones = gauge.Zones.Items;
        if (zones.Length == 0)
        {
            check.Error(nameof(Zones), "A gauge needs at least one zone.");
            return;
        }
        if (zones[0].Value != 0)
        {
            check.Error(
                nameof(Zones),
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The first zone, `{zones[0].Name}`, starts at the stat's minimum: 0, not {zones[0].Value / 100m} %."
                )
            );
        }

        for (var i = 1; i < zones.Length; i++)
        {
            if (zones[i].Value <= zones[i - 1].Value)
            {
                check.Error(
                    nameof(Zones),
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"`{zones[i].Name}` starts at {zones[i].Value / 100m} %, not above `{zones[i - 1].Name}`: each zone starts above the one before."
                    )
                );
            }
            // The margin keeps a unit from flickering inside a zone: as wide as a zone, it would
            // keep a unit from ever going back down into the one below.
            else if (gauge.Margin is { } margin && margin >= zones[i].Value - zones[i - 1].Value)
            {
                check.Error(
                    nameof(Margin),
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"A margin of {margin / 100m} % is as wide as `{zones[i - 1].Name}`, {(zones[i].Value - zones[i - 1].Value) / 100m} %: a unit that left it would never come back down; make the margin narrower than every zone."
                    )
                );
            }
        }

        var data = check.Data;
        var ids = data.Ids<GaugeEntry>();
        foreach (var (name, _) in zones)
        {
            for (var other = 0; other < self.Index; other++)
            {
                foreach (var (taken, _) in data.Entry(ids[other]).Zones)
                {
                    if (taken == name)
                    {
                        check.Error(
                            nameof(Zones),
                            $"`{name}` is a zone of `{data.Key(ids[other])}` too: zone names are unique across gauges."
                        );
                    }
                }
            }
        }
    }
}
