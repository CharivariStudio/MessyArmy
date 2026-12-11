using Loum.Authoring;
using Loum.Ecs;

namespace Loum.Core;

// The Flecs Explorer's view of the bits (decision 360): each component of words described to
// Flecs' reflection as 32-bit flag fields, each flag named after its bit, so the Explorer shows
// a goblin's traits as `calm | raging | grit` rather than numbers.
internal sealed partial class SimContent
{
    // Flecs takes at most this many members in a struct, and named bits in a flags type.
    private const int MostMembers = 32;
    private const int BitsPerMember = 32;

    /// <summary>
    /// Describes each component of words to <paramref name="world"/>'s reflection, its bits by
    /// name (decision 360): a named trait by its key, an entry its chain holds as
    /// <c>is_factions_goblin</c>, a section's own block as <c>block_units</c>, a hidden bit by its
    /// kind and number (<c>threshold_3</c>, <c>modifier_0</c>, <c>while_2</c>), a name an earlier
    /// bit has already numbered after it (<c>is_factions_goblin_2</c>). One too large for Flecs'
    /// struct (more than 16 words) shows as its words.
    /// </summary>
    internal void DescribeBits(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        var types = new Dictionary<string, ulong>(StringComparer.Ordinal); // each kind of bits' type, made once; looked up only (D2)
        string[] traits = [.. TraitNames()];
        string[] template = [.. TemplateNames(traits)];
        var own = Members(world, types, "Traits", traits, Bits.Own.Words);
        WordsComponent[] traitSets =
        [
            Bits.Own,
            Bits.Effects,
            Companions.Live,
            Companions.Effects,
            Companions.Removed,
            Companions.Thresholds,
        ];
        foreach (var component in traitSets)
            Describe(world, component, own);
        if (Bits.Granted is { } granted)
            Describe(world, granted, own); // decision 511: what components grant, the fourth set of traits
        if (world.TagWords is { } tags)
        {
            var names = world.BitsTagNames.AsValueEnumerable().Select(static n => Plain(n)).ToArray();
            Describe(world, tags, Members(world, types, "Tags", names, tags.Words)); // decision 511: code tags held as bits
        }
        Describe(world, Bits.Seen, Members(world, types, "Seen", [.. traits, "evaluated"], Bits.Seen.Words));
        Describe(
            world,
            Bits.Holds,
            Members(world, types, "Whiles", Numbered("while", Whiles.Written.Count), Bits.Holds.Words)
        );
        Describe(world, Bits.Template, Members(world, types, "Template", template, Bits.Template.Words));
        if (Bits.Started is { } started)
        {
            var linked = Linked.AsValueEnumerable().Select(l => Plain(StatName(l.Stat))).ToArray();
            Describe(world, started, Members(world, types, "Linked", linked, started.Words));
        }
        Describe(
            world,
            Companions.Holds,
            Members(world, types, "TypeWhiles", Numbered("while", Whiles.TypeCount), Companions.Holds.Words)
        );
        DescribeView(world, types, template);
        DescribePassed(world, types, traits);
        DescribePassedMods(world);
    }

    // The trait bits' names: the named traits' keys, then the thresholds' and the permanent modifiers' lines'.
    private IEnumerable<string> TraitNames()
    {
        for (var t = 0; t < Bits.NamedCount; t++)
            yield return _data.KeyAt(typeof(TraitEntry), t);
        for (var t = Bits.NamedCount; t < Bits.FirstLine; t++)
            yield return $"threshold_{t - Bits.NamedCount}";
        for (var t = Bits.FirstLine; t < Bits.TraitCount; t++)
            yield return $"modifier_{t - Bits.FirstLine}";
    }

    // A template's bits' names: its traits', then each entry its chain holds, then each section's own block.
    private string[] TemplateNames(string[] traits)
    {
        var names = new string[Bits.TraitCount + Bits.EntryCount + Bits.SectionCount];
        traits.AsSpan().CopyTo(names);
        foreach (var table in _data.Tables)
        {
            if (!_firstEntry.TryGetValue(table.Shape.Type, out var first))
                continue;
            for (var i = 0; i < table.Keys.Count; i++)
                names[Bits.EntryBit(first + i)] = Plain($"is_{table.Shape.Key}_{table.Keys[i]}");
            if (_sectionNumber.TryGetValue(table.Shape.Type, out var section))
                names[Bits.SectionBit(section)] = Plain($"block_{table.Shape.Key}");
        }
        return [.. names.AsValueEnumerable().Select(static n => n ?? "")];
    }

    private static string[] Numbered(string kind, int count) =>
        [.. ValueEnumerable.Range(0, count).Select(i => $"{kind}_{i}")];

    // A name reflection takes: a stat's or a key's dots and colons as underscores.
    private static string Plain(string name) =>
        name.Replace("::", "_", StringComparison.Ordinal).Replace('.', '_').Replace(':', '_');

    // A bitset of `words` words as members: a flags field per 32 bits, its flags named; or, past
    // what one struct takes, its words.
    private static List<(string Name, ulong Type, int Count)> Members(
        World world,
        Dictionary<string, ulong> types,
        string kind,
        string[] names,
        int words
    )
    {
        var fields = words * sizeof(ulong) / sizeof(uint);
        if (fields > MostMembers)
            return [("words", world.DescribeType(new ComponentField("words", FieldKind.U64)), words)];
        var members = new List<(string, ulong, int)>(fields);
        for (var f = 0; f < fields; f++)
        {
            var key = $"Loum::Meta::{kind}::bits_{f}";
            if (!types.TryGetValue(key, out var type))
            {
                var bits = FlagNames(names, f);
                // Flecs makes no flags type of no flag: 32 bits none of which means anything are a number.
                type = bits.AsValueEnumerable().All(static b => b.Length == 0)
                    ? world.DescribeType(new ComponentField(key, FieldKind.U32))
                    : world.DescribeBits(key, bits);
                types.Add(key, type);
            }
            members.Add(($"bits_{f}", type, 1));
        }
        return members;
    }

    /// <summary>
    /// The names of the 32 flags of field <paramref name="field"/> of a bitset whose bits are
    /// named <paramref name="names"/>. Flecs shows no value holding a bit it has no name for, and
    /// names each bit once: a bit without a name is numbered, <c>bit_40</c>, and one sharing an
    /// earlier bit's (a trait keyed as an entry bit, <c>is_factions_orc</c>) is too,
    /// <c>is_factions_orc_2</c>. Past the bitset's own bits, where none is ever set, a flag is "".
    /// </summary>
    internal static string[] FlagNames(string[] names, int field)
    {
        var first = field * BitsPerMember;
        var bits = ValueEnumerable.Range(first, BitsPerMember).Select(b => b < names.Length ? names[b] : "").ToArray();
        for (var b = 0; b < bits.Length && first + b < names.Length; b++)
        {
            if (bits[b].Length == 0)
                bits[b] = Unique(bits, $"bit_{first + b}");
            else if (Array.IndexOf(bits, bits[b], 0, b) >= 0)
                bits[b] = Unique(bits, bits[b]);
        }
        return bits;
    }

    // `name`, or the first of `name_2`, `name_3`, ... that no bit of `bits` has.
    private static string Unique(string[] bits, string name)
    {
        var unique = name;
        for (var n = 2; Array.IndexOf(bits, unique) >= 0; n++)
            unique = $"{name}_{n}";
        return unique;
    }

    // Each stat's name as a member, its own: `a_b.c` and `a.b_c` are one flat, the later numbered.
    private string[] PlainNames(IReadOnlyList<Entity> stats)
    {
        var names = new string[stats.Count];
        for (var i = 0; i < names.Length; i++)
            names[i] = Unique(names, Plain(StatName(stats[i])));
        return names;
    }

    // A bitset's members as one struct type, made once, for a component holding several.
    private static ulong Nested(
        World world,
        Dictionary<string, ulong> types,
        string kind,
        List<(string Name, ulong Type, int Count)> members
    )
    {
        var key = $"Loum::Meta::{kind}";
        if (!types.TryGetValue(key, out var type))
        {
            type = world.DescribeStruct(0, key, members);
            types.Add(key, type);
        }
        return type;
    }

    private static void Describe(
        World world,
        WordsComponent component,
        List<(string Name, ulong Type, int Count)> members
    ) => world.DescribeStruct(component.Id, "", members);

    // A type's view (decision 238): its bits as a template's, then the bits that flipped since its units read them.
    private void DescribeView(World world, Dictionary<string, ulong> types, string[] template)
    {
        var half = Companions.View.Words / 2;
        var members = Members(world, types, "Template", template, half);
        var nested = Nested(world, types, "TemplateBits", members);
        Describe(world, Companions.View, [("view", nested, 1), ("flipped", nested, 1)]);
    }

    // What a type passes down (decisions 333 and 353): its bits, the flips, then each slice's counted and stacks-only traits.
    private void DescribePassed(World world, Dictionary<string, ulong> types, string[] traits)
    {
        var nested = Nested(world, types, "TraitBits", Members(world, types, "Traits", traits, Bits.Own.Words));
        var parts = new List<(string, ulong, int)>
        {
            ("passed", nested, 1),
            ("flipped", nested, 1),
            ("counted", nested, 1),
            ("stacks_only", nested, 1),
        };
        foreach (var name in PlainNames(OwnableKeys))
        {
            parts.Add(($"counted_{name}", nested, 1));
            parts.Add(($"stacks_only_{name}", nested, 1));
        }
        if (parts.Count > MostMembers)
        {
            parts =
            [
                ("words", world.DescribeType(new ComponentField("words", FieldKind.U64)), Companions.Passed.Words),
            ];
        }
        Describe(world, Companions.Passed, parts);
    }

    // The sums a type passes down (decision 332): each stat's, then whether they changed this tick.
    private void DescribePassedMods(World world)
    {
        var stats = _keys[typeof(StatData)];
        var i64 = world.DescribeType(new ComponentField("i64", FieldKind.I64));
        List<(string, ulong, int)> parts;
        if (stats.Length + 1 > MostMembers)
        {
            parts =
            [
                ("words", world.DescribeType(new ComponentField("words", FieldKind.U64)), Companions.PassedMods.Words),
            ];
        }
        else
        {
            var mods = world.DescribeStruct(
                0,
                "Loum::Meta::Mods",
                [.. StatMods.PartNames.AsValueEnumerable().Select(f => (f, i64, 1))]
            );
            parts = [.. PlainNames(stats).AsValueEnumerable().Select(n => (n, mods, 1)), ("changed", i64, 1)];
        }
        Describe(world, Companions.PassedMods, parts);
    }
}
