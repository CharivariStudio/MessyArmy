using System.Globalization;

namespace Loum.Authoring;

/// <summary>
/// A state (decisions 158 to 161): a stat split into levels, each from its lower bound to the
/// next one, so a unit is always in one level. Loum's own section, read for every host that has
/// its stat: <c>hunger_level: { stat: needs.hunger, margin: 2, levels: { starving: 0, hungry: 20, fed: 50 } }</c>.
/// </summary>
[Section("states")]
public partial struct StateEntry
{
    /// <summary>The stat it splits, a value from 0 to 100 % (decision 160).</summary>
    public Stat Stat;

    /// <summary>
    /// How far below a level's bound a unit goes back down: up a level at the bound, down only
    /// this much below it, so a value at a bound doesn't flicker. None without it.
    /// </summary>
    [Percent(Min = 0, Max = 100)]
    public long? Margin;

    /// <summary>Each level's lower bound, in %: the first at 0, each above the one before.</summary>
    [Percent(Min = 0, Max = 100)]
    public NameMap Levels;

    // The header's rules for states: the first level at the stat's minimum (a stat runs from 0 %),
    // bounds rising, and level names unique across every state (an event names a level alone).
    private static void Check(in StateEntry state, Id<StateEntry> self, DataCheck check)
    {
        var levels = state.Levels.Items;
        if (levels.Length == 0)
        {
            check.Error(nameof(Levels), "A state needs at least one level.");
            return;
        }
        if (levels[0].Value != 0)
        {
            check.Error(
                nameof(Levels),
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The first level, `{levels[0].Name}`, starts at the stat's minimum: 0, not {levels[0].Value / 100m} %."
                )
            );
        }

        for (var i = 1; i < levels.Length; i++)
        {
            if (levels[i].Value <= levels[i - 1].Value)
            {
                check.Error(
                    nameof(Levels),
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"`{levels[i].Name}` starts at {levels[i].Value / 100m} %, not above `{levels[i - 1].Name}`: each level starts above the one before."
                    )
                );
            }
            // The margin keeps a unit from flickering inside a level: as wide as a level, it would
            // keep a unit from ever going back down into the one below.
            else if (state.Margin is { } margin && margin >= levels[i].Value - levels[i - 1].Value)
            {
                check.Error(
                    nameof(Margin),
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"A margin of {margin / 100m} % is as wide as `{levels[i - 1].Name}`, {(levels[i].Value - levels[i - 1].Value) / 100m} %: a unit that left it would never come back down; make the margin narrower than every level."
                    )
                );
            }
        }

        var data = check.Data;
        var ids = data.Ids<StateEntry>();
        foreach (var (name, _) in levels)
        {
            for (var other = 0; other < self.Index; other++)
            {
                foreach (var (taken, _) in data.Entry(ids[other]).Levels)
                {
                    if (taken == name)
                    {
                        check.Error(
                            nameof(Levels),
                            $"`{name}` is a level of `{data.Key(ids[other])}` too: level names are unique across states."
                        );
                    }
                }
            }
        }
    }
}
