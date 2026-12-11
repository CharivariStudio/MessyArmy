using System.Globalization;
using System.Reflection;
using System.Text;
using Loum.Authoring;
using Loum.Ecs;

namespace Loum.Core;

// A save's names for what the build numbered (decision 391): nobody writes or sees them, and a same-data
// load copies every bit, but after an edit each goes by what it is. A named bit by its key. A threshold
// by its whole definition, two alike being one bit already. A `while` by its owner and condition, twins
// holding together so that telling them apart by order changes nothing. A permanent line by its owner,
// hook, stat and kind, so a value edited keeps its stacks and a line inserted moves no other; only lines
// alike in all four go by order. Each name is text with holes for its keys (decision 399): the printers
// here write pieces, so a rename changes one line of the table and nothing ever parses a saved name.
internal sealed partial class SimContent
{
    // How a field repeated for each stat names the stat in `SavedField.Name`, no key of the data being there.
    internal const string StatHole = "<stat>";

    /// <summary>What a template's prefab's saved name starts with, before its entry's key: what tells a load across a data edit a template gone (decision 381) from any other entity of the build gone.</summary>
    internal const string PrefabWord = "prefab ";

    /// <summary>What a template's companion's saved name starts with, before its entry's key, as <see cref="PrefabWord"/>.</summary>
    internal const string CompanionWord = "companion ";

    /// <summary>What a gauge's saved name starts with, before its stat's key: what a load notes a gauge gone by.</summary>
    internal const string GaugeWord = "gauge ";

    private ulong? _contentHash; // the dump is taken once, on the first save

    // A block by the data's own places, not by how its path reads: what tells twins from a collision.
    private static string BlockIdentity(Type section, int index, bool shared) =>
        $"{section.FullName}/{index.ToString(CultureInfo.InvariantCulture)}/{(shared ? "shared" : "own")}";

    // An effect by what it changes, its amount, chance and scope left out. Only a form that runs reaches
    // here (decision 337: Compile refused any other), so one neither adding a stat nor traits removes traits.
    private SavedText EffectIdentity(Effect effect)
    {
        var text = new SavedTextBuilder();
        if (effect is Effect<AddAmount> add)
            return text.Text("add ").Key(_names.Stat(add.Data.Stat)).Build();
        if (effect is Effect<AddModifier> line)
        {
            var part = line.Data.Stat.Part;
            text.Text("add ").Key(_names.Stat(line.Data.Stat.Stat));
            if (part != StatPart.Value)
                text.Text($".{part.ToString().ToLowerInvariant()}");
            return text.Text(line.Data.Amount.Kind == AmountKind.Flat ? " flat" : " percent").Build();
        }
        return effect.TraitsAdded is { } added
            ? text.Text("add traits ").List(TraitLines(added)).Build()
            : text.Text("remove traits ").List(TraitLines(effect.TraitsRemoved!)).Build(); // !: as above
    }

    // A traits' effect's traits, as lines of the table: marked as a list, they read sorted whatever the data writes.
    private int[] TraitLines(IdList<TraitEntry> traits) =>
        [.. traits.Items.ToArray().AsValueEnumerable().Select(t => _names.Trait(_data.Key(t)))];

    // A hook of a block: `beasts.cub.on_enter_` and a hole for the zone's trait, or `beasts.cub.` and one for a declared event's word.
    private SavedText HookName(Type section, int index, bool shared, Hook hook)
    {
        var name = new SavedTextBuilder().Add(BlockName(section, index, shared));
        var key = hook.Key!.Value; // !: bound at load, or by the builder
        return (
            key.Kind switch
            {
                HookKind.Enter => name.Text($".{Hook.Prefix}{Hook.Enter}").Key(_names.Trait(key.Index)),
                HookKind.Exit => name.Text($".{Hook.Prefix}{Hook.Exit}").Key(_names.Trait(key.Index)),
                _ => name.Text(".").Key(_names.Event(hook.Event)),
            }
        ).Build();
    }

    /// <summary>
    /// The code's own words the names read through (decision 399), one to a line: each section's key and
    /// scope word, each keyed trait's key, each event's. Rewording one in C# would read as a key gone, so
    /// they go in the schema snapshot; no data edit moves them.
    /// </summary>
    internal IReadOnlyList<string> SavedCodeWords()
    {
        var words = new List<string>();
        foreach (var table in _data.Tables)
        {
            var key = table.Shape.Key;
            words.Add(table.Shape.Scope is { } scope ? $"section {key} scope {scope}" : $"section {key}");
        }
        foreach (var trait in _data.TraitShapes)
        {
            if (trait.KeyedBy is not null)
                words.Add($"trait {trait.Key}");
        }
        foreach (var hook in _data.Events)
            words.Add($"hook {hook.Name}");
        return words;
    }

    /// <summary>Every template's prefab, in the sections' order (decision 400's Q3 reads their <c>[SharedState]</c>).</summary>
    internal IReadOnlyList<Entity> SavedPrefabs()
    {
        var prefabs = new List<Entity>();
        foreach (var table in _data.Tables)
        {
            if (HasPrefabs(table))
                prefabs.AddRange(_prefabs[table.Shape.Type]);
        }
        return prefabs;
    }

    /// <summary>The build this sim runs on (decision 376): Loum's assembly and the game's, each with its informational version, which carries the commit, so Debug and Release are one build.</summary>
    internal IReadOnlyList<SaveBuild> SavedBuilds() => BuildsOf(_data);

    /// <summary>The build a sim of <paramref name="data"/> runs on, as <see cref="SavedBuilds"/> says it: what a load compares before building anything.</summary>
    internal static IReadOnlyList<SaveBuild> BuildsOf(GameData data)
    {
        var builds = new List<SaveBuild> { BuildOf(typeof(SimContent).Assembly) };
        foreach (var origin in data.Game.Origins)
        {
            var build = BuildOf(origin.Assembly);
            if (!builds.Contains(build))
                builds.Add(build);
        }
        return builds;
    }

    private static SaveBuild BuildOf(Assembly assembly) =>
        new(
            assembly.GetName().Name ?? "",
            assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? ""
        );

    /// <summary>The hash of the data this sim was built from (decision 376), the same baked or loaded: its canonical dump's XXH64.</summary>
    internal ulong SavedContentHash() => _contentHash ??= ContentHashOf(_data);

    /// <summary>The hash of <paramref name="data"/>, as <see cref="SavedContentHash"/> says it: what a load compares before building anything.</summary>
    internal static ulong ContentHashOf(GameData data) => SaveBlock.Hash(Encoding.UTF8.GetBytes(data.Dump()), 0);

    /// <summary>The table the names below read through (decision 399), as it stands: each name's lines are made as it's written.</summary>
    internal IReadOnlyList<SavedKey> SavedKeyTable() => [.. _names.Table.Keys];

    /// <summary>Every saved component of words (decision 391), its bits by name: a template's own words aren't one, from the data.</summary>
    internal IReadOnlyList<SavedLayout> SavedWords(World world)
    {
        SavedLayout Words(WordsComponent component, params SavedField[] fields) =>
            new SavedWordsLayout(world.NameOf(component), component, fields);

        var traits = TraitBitNames();
        var template = TemplateBitNames(traits);
        var own = Bits.Own.Words;
        var layouts = new List<SavedLayout>
        {
            Words(Bits.Own, Slice("traits", 0, own, traits)),
            Words(Bits.Effects, Slice("traits", 0, own, traits)),
            Words(Bits.Seen, Slice("traits+evaluated", 0, Bits.Seen.Words, [.. traits, SavedText.Of("evaluated")])),
            Words(Bits.Holds, Slice("whiles", 0, Bits.Holds.Words, WhileBitNames(Whiles.Written))),
            Words(Companions.Live, Slice("traits", 0, own, traits)),
            Words(Companions.Effects, Slice("traits", 0, own, traits)),
            Words(Companions.Removed, Slice("traits", 0, own, traits)),
            Words(Companions.Thresholds, Slice("traits", 0, own, traits)),
            Words(
                Companions.Holds,
                Slice(
                    "whiles",
                    0,
                    Companions.Holds.Words,
                    WhileBitNames([.. Whiles.Written.AsValueEnumerable().Concat(Whiles.Shared)])
                )
            ),
            Words(Companions.View, ViewFields(template)),
            Words(Companions.Passed, PassedFields(traits)),
            Words(Companions.PassedMods, PassedModsFields()),
        };
        if (Bits.Started is { } started)
        {
            SavedText[] linked = [.. Linked.AsValueEnumerable().Select(l => SavedText.OfKey(StatLine(l.Stat)))];
            layouts.Add(Words(started, Slice("stats", 0, started.Words, linked)));
        }
        // Decision 511: the bits are saved, what components grant and the code tags held as bits, each by its name; a
        // table trait's tag is derived from them, never saved.
        if (Bits.Granted is { } granted)
            layouts.Add(Words(granted, Slice("traits", 0, own, traits)));
        if (world.TagWords is { } tags)
        {
            SavedText[] names = [.. world.BitsTagNames.AsValueEnumerable().Select(static n => SavedText.Of(n))];
            layouts.Add(Words(tags, Slice("tags", 0, tags.Words, names)));
        }
        return layouts;
    }

    // `words` words of bits from word `at`, each named.
    private static SavedField Slice(string name, int at, int words, IReadOnlyList<SavedText> bits) =>
        new(name, SavedKind.Bits, at * sizeof(ulong), words * sizeof(ulong), Bits: bits);

    // The trait bits' names: the named traits', the thresholds', the permanent modifiers' lines'.
    private SavedText[] TraitBitNames()
    {
        var names = new SavedText[Bits.TraitCount];
        for (var t = 0; t < Bits.NamedCount; t++)
            names[t] = SavedText.OfKey(_names.Trait(t));
        for (var i = 0; i < _thresholdKeys.Count; i++)
        {
            var (threshold, path, _, _) = _thresholdKeys[i];
            var side = threshold.AtLeast ? "at_least" : "below";
            names[Bits.NamedCount + i] = new SavedTextBuilder()
                .Text("threshold ")
                .Key(_names.Stat(path))
                .Text($" {side} {DataDump.Number(threshold.Bound)} margin {DataDump.Number(threshold.Margin)}")
                .Build();
        }
        var lines = 0;
        for (var e = 0; e < (Hooks?.Effects.Length ?? 0); e++)
        {
            // !: an effect is only numbered with the hooks; a modifier's line in the bits' order (LineBit).
            if (Hooks!.Effects[e].Traits is [var bit] && bit >= Bits.FirstLine)
            {
                names[bit] = Hooks.EffectNames[e];
                lines++;
            }
        }
        if (lines != Bits.TraitCount - Bits.FirstLine)
        {
            throw new InvalidOperationException(
                $"{lines} of {Bits.TraitCount - Bits.FirstLine} permanent modifiers' lines have an effect: the hooks changed after RegisterBits read them."
            );
        }
        return names;
    }

    // A template's bits' names: its traits', then each entry its chain holds, then each section's own block.
    private SavedText[] TemplateBitNames(SavedText[] traits)
    {
        var names = new SavedText[Bits.TraitCount + Bits.EntryCount + Bits.SectionCount];
        traits.AsSpan().CopyTo(names);
        foreach (var table in _data.Tables)
        {
            if (!_firstEntry.TryGetValue(table.Shape.Type, out var first))
                continue;
            for (var i = 0; i < table.Keys.Count; i++)
                names[Bits.EntryBit(first + i)] = SavedText.OfKey(_names.Entry(table.Shape.Type, i));
            names[Bits.SectionBit(_sectionNumber[table.Shape.Type])] = SavedText.OfKey(
                _names.Section(table.Shape.Type)
            );
        }
        return names;
    }

    // Each `while`'s name, by its slot in `whiles`: its block's path and condition, in sim units.
    private SavedText[] WhileBitNames(IReadOnlyList<WhileRegistry.WhileInfo> whiles) =>
        [.. WhileNames(whiles).All.AsValueEnumerable().Select(static n => n.Name)];

    private SavedNameBook WhileNames(IReadOnlyList<WhileRegistry.WhileInfo> whiles)
    {
        var book = new SavedNameBook(_names.Table);
        foreach (var info in whiles)
        {
            var (section, index) = info.Writer;
            var shared = info.Slot < 0;
            // !: a written or shared one has both.
            var name = new SavedTextBuilder()
                .Add(BlockName(section!, index, shared))
                .Text(" ")
                .Add(info.Rule!.Parts(_data, _names, design: false))
                .Build();
            book.Add(name, BlockIdentity(section!, index, shared));
        }
        return book;
    }

    /// <summary>Every name that can have a twin, with the block writing it (decision 391): the <c>while</c>s', the effects' and the stacks' sources'.</summary>
    internal IReadOnlyList<SavedName> SavedTwinnable() =>
        [.. WhileNames([.. Whiles.Written.AsValueEnumerable().Concat(Whiles.Shared)]).All, .. Hooks?.Written ?? []];

    // A type's view (decision 238): its bits as a template's, then the bits that flipped since its units read them.
    private SavedField[] ViewFields(SavedText[] template)
    {
        var half = Companions.View.Words / 2;
        return [Slice("view", 0, half, template), Slice("flipped", half, half, template)];
    }

    // What a type passes down (decisions 333 and 353): its bits, the flips, then each slice's counted
    // and stacks-only traits, the first slice for every stat, one more for each a type may own.
    private SavedField[] PassedFields(SavedText[] traits)
    {
        var words = Bits.Own.Words;
        var fields = new List<SavedField>
        {
            Slice("passed", 0, words, traits),
            Slice("flipped", words, words, traits),
            Slice("counted", Companions.PassedAt(0, words), words, traits),
            Slice("stacks_only", Companions.PassedAt(0, words) + words, words, traits),
        };
        for (var s = 0; s < OwnableKeys.Count; s++)
        {
            var stat = StatLine(OwnableKeys[s]);
            var at = Companions.PassedAt(1 + s, words);
            fields.Add(StatSlice("counted ", stat, at, words, traits));
            fields.Add(StatSlice("stacks_only ", stat, at + words, words, traits));
        }
        return [.. fields];
    }

    // A slice repeated for a stat: `Name` says what the code wrote, `<stat>` for the stat, and `Text` holds the hole.
    private static SavedField StatSlice(string name, int stat, int at, int words, SavedText[] traits) =>
        Slice($"{name}{StatHole}", at, words, traits) with
        {
            Text = new SavedTextBuilder().Text(name).Key(stat).Build(),
        };

    // The sums a type passes down (decision 332): each stat's eight, then whether they changed this tick.
    private SavedField[] PassedModsFields()
    {
        var parts = StatMods.PartNames;
        var stats = _keys[typeof(StatData)];
        var fields = new List<SavedField>((stats.Length * parts.Count) + 1);
        for (var s = 0; s < stats.Length; s++)
        {
            var stat = _names.Key(StatData.Trait, s);
            for (var p = 0; p < parts.Count; p++)
            {
                var at = ((s * Companions.ModWords) + p) * sizeof(long);
                var text = new SavedTextBuilder().Key(stat).Text($".{parts[p]}").Build();
                fields.Add(new SavedField($"{StatHole}.{parts[p]}", SavedKind.I64, at, sizeof(long), Text: text));
            }
        }
        fields.Add(
            new SavedField("changed", SavedKind.U64, stats.Length * Companions.ModWords * sizeof(long), sizeof(ulong))
        );
        return [.. fields];
    }

    // The table's line for a stat by its entity, whichever keyed trait's it is.
    private int StatLine(Entity stat)
    {
        var (shape, index) = FindStat(stat);
        return _names.Key(shape, index);
    }

    /// <summary>Each gauge's stat and zones' names, by its place among the data's gauges (decision 392).</summary>
    internal IReadOnlyList<SavedGauge> SavedGauges()
    {
        var gauges = new SavedGauge[GaugeInfos.Count];
        for (var g = 0; g < gauges.Length; g++)
        {
            var zones = _data.GaugeZones(g);
            var names = new SavedText[zones.Length];
            for (var z = 0; z < names.Length; z++)
                names[z] = SavedText.OfKey(_names.Trait(zones[z].Name));
            gauges[g] = new SavedGauge(SavedText.OfKey(_names.Stat(_data.GaugeStat(g))), names);
        }
        return gauges;
    }

    /// <summary>Each section's entries and keyed trait's keys, by place: what a <c>Ref&lt;T&gt;</c> names (decision 394).</summary>
    internal IReadOnlyList<SavedKeys> SavedKeys()
    {
        var keys = new List<SavedKeys>();
        foreach (var table in _data.Tables)
        {
            if (table.Shape.Single)
                continue; // one block: no key the data writes, and no Ref can point at it (LOUM1007)
            var type = table.Shape.Type;
            var entries = new SavedText[table.Keys.Count];
            for (var i = 0; i < entries.Length; i++)
                entries[i] = SavedText.OfKey(_names.Entry(type, i));
            keys.Add(new SavedKeys(TargetOf(type), entries));
        }
        foreach (var trait in _data.TraitShapes)
        {
            if (trait.KeyedBy is null)
                continue;
            var entries = new SavedText[_data.KeyNames(trait).Count];
            for (var k = 0; k < entries.Length; k++)
                entries[k] = SavedText.OfKey(_names.Key(trait, k));
            keys.Add(new SavedKeys(TargetOf(trait.Type), entries));
        }
        return keys;
    }

    private static string TargetOf(Type type) => type.FullName!.Replace('+', '.'); // !: a concrete type's; as the generator writes it

    /// <summary>
    /// Every entity the build made, by a name of its own (decision 392): what a value or a pair's target
    /// names when it isn't a unit. An entry's prefab and companion, a keyed trait's key, a gauge, a stack's
    /// source, this by its line's owner and hook and the one trait it adds, so a line naming one more
    /// trait keeps what it added of the others (decision 391's history).
    /// </summary>
    internal IReadOnlyList<(Entity Entity, SavedText Name)> SavedEntities()
    {
        var entities = new List<(Entity, SavedText)>();
        foreach (var table in _data.Tables)
        {
            if (!HasPrefabs(table))
                continue;
            var type = table.Shape.Type;
            for (var i = 0; i < table.Keys.Count; i++)
            {
                var entry = _names.Entry(type, i);
                entities.Add((_prefabs[type][i], new SavedTextBuilder().Text(PrefabWord).Key(entry).Build()));
                entities.Add((_companions[type][i], new SavedTextBuilder().Text(CompanionWord).Key(entry).Build()));
            }
        }
        foreach (var trait in _data.TraitShapes)
        {
            if (trait.KeyedBy is null)
                continue;
            var keys = _keys[trait.Type];
            for (var k = 0; k < keys.Length; k++)
                entities.Add((keys[k], new SavedTextBuilder().Text("key ").Key(_names.Key(trait, k)).Build()));
        }
        for (var g = 0; g < GaugeInfos.Count; g++)
        {
            var stat = _names.Stat(_data.GaugeStat(g));
            entities.Add((GaugeInfos[g].Gauge, new SavedTextBuilder().Text(GaugeWord).Key(stat).Build()));
        }
        entities.AddRange(Hooks?.SourceNames ?? []);
        return entities;
    }
}
