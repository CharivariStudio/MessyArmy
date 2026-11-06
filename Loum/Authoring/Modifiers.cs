namespace Loum.Authoring;

/// <summary>What a modifier changes of a stat (decision 152): its value as read, its decay, or a limit.</summary>
public enum StatPart
{
    /// <summary><c>happiness.value</c>: the value as read, never the stored one.</summary>
    Value,

    /// <summary><c>hunger.value.decay</c>: the rate.</summary>
    Decay,

    /// <summary><c>hunger.value.min</c>.</summary>
    Min,

    /// <summary><c>hunger.value.max</c>.</summary>
    Max,
}

/// <summary>
/// One modifier (decisions 152, 170 and 304): <c>{ stat: happiness.value, flat: -20 }</c> or
/// <c>{ stat: hunger.value.decay, percent: 50 }</c>, written under a block of traits'
/// <c>modifiers:</c>, stacking as <c>(base + Σflat) × (100 + Σpercent) / 100</c>. One on a stat no
/// named trait declares is new until one does (decision 304): never one.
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

    /// <summary>Added, in sim units of the stat (a stat's number ×100, decision 284: 10 is 1 000).</summary>
    public long Flat { get; }

    /// <summary>Added to 100 % of it: a whole percent.</summary>
    public long Percent { get; }

    /// <summary>Where it's written, for a warning once the data is linked (decision 307); nothing for a builder's.</summary>
    internal SourceRange At { get; init; }

    /// <summary>The modifier as the data writes it, in sim units, the same on every machine: <c>hunger.value.decay percent 50</c>.</summary>
    public override string ToString() => Text(design: false);

    /// <summary>
    /// The modifier as the data writes it: <c>happiness flat 500</c>, or in design mode
    /// (decision 226) <c>happiness flat 5</c>, a stat having no unit (decision 284).
    /// </summary>
    internal string Text(bool design) =>
        $"{Stat}{(Part == StatPart.Value ? "" : "." + Part.ToString().ToLowerInvariant())} {(Flat != 0 ? "flat " + (design ? DesignUnits.Stat(Flat) : DataDump.Number(Flat)) : "percent " + DataDump.Number(Percent))}";
}
