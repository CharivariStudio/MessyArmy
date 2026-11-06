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

/// <summary>A modifier's amount (decisions 323 and 324): the key written, <c>flat</c> or <c>percent</c>, each with its unit.</summary>
public enum AmountKind
{
    /// <summary><c>flat: -20</c>: added to the stat, in its own unit, a number with two decimals (decisions 170 and 284).</summary>
    [Decimal(Min = -StatData.BoundWritten, Max = StatData.BoundWritten)]
    Flat,

    /// <summary><c>percent: 50</c>: added to 100 % of it, a whole percent.</summary>
    [Count(Min = -StatData.BoundWritten, Max = StatData.BoundWritten)]
    Percent,
}

/// <summary>
/// One modifier (decisions 152, 170, 304 and 318), a line of Loum's <c>modifiers</c> trait:
/// <c>{ stat: happiness.value, flat: -20 }</c> or <c>{ stat: hunger.value.decay, percent: 50 }</c>,
/// stacking as <c>(base + Σflat) × (100 + Σpercent) / 100</c>. Its lines come and go with the block
/// holding them, every level's adding up (decision 317); one on a stat no named trait declares yet
/// is new and left out, never a modifier. In a <c>shared</c> block it acts where its stat lives
/// (decision 332): a unit's stat on every unit below, through one sum for the type.
/// </summary>
[TraitData("modifiers", Lines = true, Sharing = Sharing.Yes)]
public partial struct ModifierData
{
    /// <summary>The stat it modifies, and what of it.</summary>
    public StatPath Stat;

    /// <summary>How much: <c>flat</c> or <c>percent</c>, one of them.</summary>
    public Choice<AmountKind, long> Amount;

    /// <summary>Added, in sim units of the stat (a stat's number ×100, decision 284: 10 is 1 000); 0 for a percent.</summary>
    public readonly long Flat => Amount.Kind == AmountKind.Flat ? Amount.Value : 0;

    /// <summary>Added to 100 % of it, a whole percent; 0 for a flat amount.</summary>
    public readonly long Percent => Amount.Kind == AmountKind.Percent ? Amount.Value : 0;

    /// <summary>What of the stat it changes.</summary>
    public readonly StatPart Part => Stat.Part;

    /// <summary>The trait's shape, for Loum's own code.</summary>
    internal static TraitShape<ModifierData> Trait => Of<ModifierData>();

    private static TraitShape<T> Of<T>()
        where T : struct, ITraitData<T> => T.Shape;
}
