using Loum.Authoring;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// A prefab's modifiers on one stat, summed per part (decisions 152 and 153): what the stats system
/// adds up the <c>is</c> chain when it computes a unit. Flats in the stat's sim units, percents whole.
/// </summary>
internal readonly record struct StatMods(
    long ValueFlat,
    long ValuePercent,
    long DecayFlat,
    long DecayPercent,
    long MinFlat,
    long MinPercent,
    long MaxFlat,
    long MaxPercent
)
{
    /// <summary>The sums with one more modifier.</summary>
    public StatMods With(in ModifierData modifier) =>
        modifier.Part switch
        {
            StatPart.Value => this with
            {
                ValueFlat = ValueFlat + modifier.Flat,
                ValuePercent = ValuePercent + modifier.Percent,
            },
            StatPart.Decay => this with
            {
                DecayFlat = DecayFlat + modifier.Flat,
                DecayPercent = DecayPercent + modifier.Percent,
            },
            StatPart.Min => this with { MinFlat = MinFlat + modifier.Flat, MinPercent = MinPercent + modifier.Percent },
            StatPart.Max => this with { MaxFlat = MaxFlat + modifier.Flat, MaxPercent = MaxPercent + modifier.Percent },
            _ => throw new ArgumentOutOfRangeException(
                nameof(modifier),
                modifier.Part,
                "A stat part Loum doesn't know."
            ),
        };

    /// <summary>Each sum's name, by its word in <see cref="WriteTo"/>: what the Explorer and a save call it.</summary>
    public static IReadOnlyList<string> PartNames { get; } =
    [
        "value_flat",
        "value_percent",
        "decay_flat",
        "decay_percent",
        "min_flat",
        "min_percent",
        "max_flat",
        "max_percent",
    ];

    /// <summary>The sums as words (<see cref="Companions.PassedMods"/>'s), each long's bits as they are.</summary>
    public void WriteTo(Span<ulong> words)
    {
        words[0] = unchecked((ulong)ValueFlat);
        words[1] = unchecked((ulong)ValuePercent);
        words[2] = unchecked((ulong)DecayFlat);
        words[3] = unchecked((ulong)DecayPercent);
        words[4] = unchecked((ulong)MinFlat);
        words[5] = unchecked((ulong)MinPercent);
        words[6] = unchecked((ulong)MaxFlat);
        words[7] = unchecked((ulong)MaxPercent);
    }

    /// <summary>The sums <see cref="WriteTo"/> wrote.</summary>
    public static StatMods Read(ReadOnlySpan<ulong> words) =>
        new(
            unchecked((long)words[0]),
            unchecked((long)words[1]),
            unchecked((long)words[2]),
            unchecked((long)words[3]),
            unchecked((long)words[4]),
            unchecked((long)words[5]),
            unchecked((long)words[6]),
            unchecked((long)words[7])
        );

    /// <summary>A unit's own sums (decision 172), as the chain's are kept.</summary>
    public static StatMods Of(in OwnMods own) =>
        new(
            own.ValueFlat,
            own.ValuePercent,
            own.DecayFlat,
            own.DecayPercent,
            own.MinFlat,
            own.MinPercent,
            own.MaxFlat,
            own.MaxPercent
        );

    /// <summary>The sums <paramref name="count"/> times: a trait's modifiers once per stack (decision 351), or taken back for a negative count (decision 353's cap).</summary>
    public StatMods Times(long count) =>
        new(
            ValueFlat * count,
            ValuePercent * count,
            DecayFlat * count,
            DecayPercent * count,
            MinFlat * count,
            MinPercent * count,
            MaxFlat * count,
            MaxPercent * count
        );

    /// <summary>Two prefabs' sums, added: a unit's are its chain's (decision 153).</summary>
    public static StatMods operator +(StatMods a, StatMods b) =>
        new(
            a.ValueFlat + b.ValueFlat,
            a.ValuePercent + b.ValuePercent,
            a.DecayFlat + b.DecayFlat,
            a.DecayPercent + b.DecayPercent,
            a.MinFlat + b.MinFlat,
            a.MinPercent + b.MinPercent,
            a.MaxFlat + b.MaxFlat,
            a.MaxPercent + b.MaxPercent
        );
}

/// <summary>
/// Which prefab a unit comes from: on every prefab, naming itself, so a unit reads its own prefab's
/// through <c>IsA</c> (the nearest wins), and the stats system walks the chain from there (decision 153).
/// </summary>
[SharedFixed]
internal readonly record struct OwnPrefab(Entity Prefab);
