namespace Loum.Authoring;

/// <summary>What a modifier changes of a stat (decision 152): its value as read, its decay, or a limit.</summary>
public enum StatPart
{
    /// <summary><c>needs.happiness</c>: the value as read, never the stored one.</summary>
    Value,

    /// <summary><c>needs.hunger.decay</c>: the rate.</summary>
    Decay,

    /// <summary><c>needs.hunger.min</c>.</summary>
    Min,

    /// <summary><c>needs.hunger.max</c>.</summary>
    Max,
}

/// <summary>
/// One modifier (decisions 152, 169 and 170): <c>{ stat: needs.happiness, flat: -20 }</c> or
/// <c>{ stat: needs.hunger.decay, percent: 50 }</c>, written under a block of words's
/// <c>modifiers:</c>, stacking as <c>(base + Σflat) × (100 + Σpercent) / 100</c>. Its stat
/// unresolved (<see cref="Stat"/> with no word) when it names a word not implemented yet: then it's
/// reported as new and left out of the sim.
/// </summary>
public sealed record Modifier
{
    internal Modifier(Stat stat, StatPart part, long flat, long percent)
    {
        Stat = stat;
        Part = part;
        Flat = flat;
        Percent = percent;
    }

    /// <summary>The stat it modifies.</summary>
    public Stat Stat { get; }

    /// <summary>What of the stat.</summary>
    public StatPart Part { get; }

    /// <summary>Added, in sim units of the stat (its design unit converted: 10 % is 1 000).</summary>
    public long Flat { get; }

    /// <summary>Added to 100 % of it: a whole percent.</summary>
    public long Percent { get; }

    /// <summary>The modifier as the data writes it, in sim units, the same on every machine: <c>needs.hunger.decay percent 50</c>.</summary>
    public override string ToString() => Text(design: false);

    /// <summary>
    /// The modifier as the data writes it: <c>needs.happiness flat 500</c>, or in design mode
    /// (decision 226) <c>needs.happiness flat 5 %</c>, a word of stats being in % (decision 160).
    /// </summary>
    internal string Text(bool design) =>
        $"{Stat}{(Part == StatPart.Value ? "" : "." + Part.ToString().ToLowerInvariant())} {(Flat != 0 ? "flat " + (design ? DesignUnits.Percent(Flat) : DataDump.Number(Flat)) : "percent " + DataDump.Number(Percent))}";
}
