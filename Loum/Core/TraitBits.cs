using System.Numerics;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// An entity's traits and <c>while</c>s as bits (decisions 199, 203, 209, 210 and 216), in
/// components the bake sizes. On each unit: <see cref="Own"/>, the traits it holds in play (its
/// zones', set by the threshold pass, and its grants', by the <c>while</c> system);
/// <see cref="Seen"/>, those bits with its template's traits as the service last evaluated
/// them (decision 224), and one more bit once it has; <see cref="Holds"/>, one bit per
/// <c>while</c> of the data that isn't a zone's, set while it holds; <see cref="Effects"/>, the
/// named traits effects gave it (decision 348). On each prefab, shared by its units:
/// <see cref="Template"/>, the traits its chain's entries include, then one bit per entry of the
/// chain, which <c>is</c> reads, then one bit per section whose own block its chain holds
/// (decision 285), carrying that block's <c>while</c>s. A named trait's bit is its index among the
/// data's named traits; a threshold's hidden trait (decision 217) follows them, from
/// <see cref="NamedCount"/>, then a permanent modifier's line's (decision 253), from
/// <see cref="FirstLine"/>; an entry's is <see cref="TraitCount"/> plus its number. With linked
/// stats (decision 305), <see cref="Started"/> on each unit too, one bit per linked stat; with components granting
/// traits (decision 511), <see cref="Granted"/>, the traits they grant it, a source its own bits are made whole from. Made
/// before the world's components are sealed.
/// </summary>
internal sealed class TraitBits
{
    /// <summary>Registers the four components, each sized for these counts.</summary>
    /// <param name="world">The world, its components not sealed yet.</param>
    /// <param name="traits">How many named traits the data has, zones' included.</param>
    /// <param name="entries">How many entries have a prefab.</param>
    /// <param name="whiles">How many <c>while</c>s the data has that aren't a zone's.</param>
    /// <param name="thresholds">How many distinct thresholds the data's <c>while</c>s read: hidden traits after the named ones.</param>
    /// <param name="sections">How many sections have prefabs: one bit each after the entries' (decision 285).</param>
    /// <param name="linked">How many stats a trait gained in play declares (decision 305): one bit each in <see cref="Started"/>, none without.</param>
    /// <param name="lines">How many permanent modifiers' lines the data's hooks write (decision 253): hidden traits after the thresholds'.</param>
    /// <param name="granted">True when a component grants a named trait (decision 511): <see cref="Granted"/> is registered.</param>
    public TraitBits(
        World world,
        int traits,
        int entries,
        int whiles,
        int thresholds = 0,
        int sections = 0,
        int linked = 0,
        int lines = 0,
        bool granted = false
    )
    {
        ArgumentOutOfRangeException.ThrowIfNegative(traits);
        ArgumentOutOfRangeException.ThrowIfNegative(entries);
        ArgumentOutOfRangeException.ThrowIfNegative(whiles);
        ArgumentOutOfRangeException.ThrowIfNegative(thresholds);
        ArgumentOutOfRangeException.ThrowIfNegative(sections);
        ArgumentOutOfRangeException.ThrowIfNegative(linked);
        ArgumentOutOfRangeException.ThrowIfNegative(lines);
        NamedCount = traits;
        traits += thresholds;
        FirstLine = traits;
        traits += lines;
        TraitCount = traits;
        EntryCount = entries;
        SectionCount = sections;
        WhileCount = whiles;
        Own = world.RegisterWords("Loum::Traits", WordsFor(traits), ComponentKind.State);
        Seen = world.RegisterWords("Loum::SeenTraits", WordsFor(traits + 1), ComponentKind.State);
        Holds = world.RegisterWords("Loum::WhileHolds", WordsFor(whiles), ComponentKind.State);
        Effects = world.RegisterWords("Loum::EffectTraits", WordsFor(traits), ComponentKind.State);
        Template = world.RegisterWords(
            "Loum::TemplateTraits",
            WordsFor(traits + entries + sections),
            ComponentKind.SharedFixed // decision 382: from the data, never changed in play, a companion's Live doing that
        );
        LinkedCount = linked;
        Started = linked == 0 ? null : world.RegisterWords("Loum::StartedStats", WordsFor(linked), ComponentKind.State);
        Granted = granted ? world.RegisterWords("Loum::GrantedTraits", WordsFor(traits), ComponentKind.State) : null;
    }

    /// <summary>How many stats a trait gained in play declares (decision 305): the bits of <see cref="Started"/>.</summary>
    public int LinkedCount { get; }

    /// <summary>
    /// One bit per linked stat (decision 305), set once the stat has started since its trait was
    /// last gained (decision 279) and cleared when the trait goes: the edge the while system
    /// starts a stat on. Whether the unit holds the stat is its trait's bit in <see cref="Own"/>.
    /// Null with no linked stat.
    /// </summary>
    public WordsComponent? Started { get; }

    /// <summary>
    /// The named traits the components a unit holds grant it (decision 511, <c>[Grants]</c>), computed again at the
    /// SpawnSystem slot from what it holds after its changes: the fourth source <see cref="Own"/> is made whole from,
    /// as <see cref="Effects"/> is, each with what it includes. Null when no component grants a trait.
    /// </summary>
    public WordsComponent? Granted { get; }

    /// <summary>How many named traits the data has: the first bits of <see cref="Own"/>.</summary>
    public int NamedCount { get; }

    /// <summary>
    /// The bits of <see cref="Own"/>: the named traits, then each threshold's hidden trait, set by
    /// the threshold pass (decision 217) and never shown, then each permanent modifier's line's,
    /// given by effects (decision 253).
    /// </summary>
    public int TraitCount { get; }

    /// <summary>The first permanent modifier's line's bit (decision 253): the thresholds' end; <see cref="TraitCount"/> with none.</summary>
    public int FirstLine { get; }

    /// <summary>How many entries have a prefab: the bits of <see cref="Template"/> after its traits'.</summary>
    public int EntryCount { get; }

    /// <summary>How many sections have prefabs: the last bits of <see cref="Template"/>.</summary>
    public int SectionCount { get; }

    /// <summary>How many <c>while</c>s aren't a zone's: the bits of <see cref="Holds"/>.</summary>
    public int WhileCount { get; }

    /// <summary>The traits a unit holds in play: its zones' and its grants'.</summary>
    public WordsComponent Own { get; }

    /// <summary>
    /// <see cref="Own"/> with the template's traits as last evaluated (decision 224), then the bit
    /// saying it was (<see cref="TraitCount"/>).
    /// </summary>
    public WordsComponent Seen { get; }

    /// <summary>One bit per <c>while</c> that isn't a zone's, set while it holds.</summary>
    public WordsComponent Holds { get; }

    /// <summary>
    /// The named traits effects gave the unit (decisions 265 and 348), until an effect takes them:
    /// the third source <see cref="Own"/> is made whole from, beside its zones and its grants, each
    /// with what it includes. Only the trait named, never what it includes.
    /// </summary>
    public WordsComponent Effects { get; }

    /// <summary>On a prefab: the traits its chain includes, then its chain's entries, then the sections whose blocks it holds.</summary>
    public WordsComponent Template { get; }

    /// <summary>The bit of an entry, by its number: after every trait's.</summary>
    public int EntryBit(int entry) => TraitCount + entry;

    /// <summary>The bit of a section's own block (decision 285), by the section's number: after every entry's.</summary>
    public int SectionBit(int section) => TraitCount + EntryCount + section;

    /// <summary>How many 64-bit words hold <paramref name="bits"/> bits: at least one.</summary>
    public static int WordsFor(int bits) => Math.Max(1, (bits + 63) / 64);

    /// <summary>True when the bit is set; false past the words' end.</summary>
    public static bool Test(ReadOnlySpan<ulong> words, int bit) =>
        (uint)(bit >> 6) < (uint)words.Length && (words[bit >> 6] & (1UL << (bit & 63))) != 0;

    /// <summary>Sets a bit.</summary>
    public static void Set(Span<ulong> words, int bit) => words[bit >> 6] |= 1UL << (bit & 63);

    /// <summary>Clears a bit.</summary>
    public static void Clear(Span<ulong> words, int bit) => words[bit >> 6] &= ~(1UL << (bit & 63));

    /// <summary>The next set bit at or after <paramref name="from"/>, or -1.</summary>
    public static int Next(ReadOnlySpan<ulong> words, int from)
    {
        for (var w = from >> 6; w < words.Length; w++)
        {
            var word = w == from >> 6 ? words[w] & (ulong.MaxValue << (from & 63)) : words[w];
            if (word != 0)
                return (w << 6) + BitOperations.TrailingZeroCount(word);
        }

        return -1;
    }
}
