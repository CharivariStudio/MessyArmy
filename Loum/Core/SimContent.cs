using Loum.Authoring;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// The data, built into a sim's world (decisions 69 and 104): one prefab per entry, <c>IsA</c> the
/// prefab of its <c>is</c>; one entity per key of each keyed trait (<c>hunger</c>); the
/// <c>Bake</c> of each trait declared in C# run on the prefab of the entry it's on. Built once,
/// when the sim is made.
/// </summary>
internal sealed partial class SimContent
{
    private readonly GameData _data;
    private readonly Dictionary<Type, SectionTable> _tables;
    private readonly Dictionary<Type, Entity[]> _prefabs = [];
    private readonly Dictionary<Type, Entity[]> _companions = []; // each entry's companion, by section (decision 244)
    private readonly List<(WhileScope.ScopeKind Kind, Type? Section, int Index)> _views = []; // the scopes conditions read (decision 238)
    private readonly Dictionary<Type, Entity[]> _keys = [];
    private GaugeInfo[]? _gauges; // null until every gauge's entity is made: then each prefab baked gets its zones
    private readonly Dictionary<(Entity Prefab, Entity Stat), StatMods> _ownMods = []; // looked up only (D2)
    private readonly Dictionary<Entity, Entity> _bases = []; // each prefab's `is`, None at the top; looked up only
    private readonly Dictionary<Entity, (Type Section, int Index)> _entries = []; // each prefab's entry; iterated only to fill maps looked up only (D2)
    private readonly Dictionary<Type, int> _firstEntry; // each section's first entry number (decision 216's entry bits)
    private readonly Dictionary<Type, int> _sectionNumber; // each section's number among those with prefabs (decision 285's bits); looked up only
    private readonly Dictionary<Entity, ulong[]> _templates = []; // each prefab's template bits; looked up only
    private readonly List<(ThresholdKey Key, Stat Path, bool Units, bool Templates)> _thresholdKeys; // each distinct threshold, its hidden trait's bit NamedCount + its place
    private readonly PrintedKeys _names; // a save's names' keys (decision 399), each line made when a name first asks for it
    private readonly List<Effect<AddModifier>> _modifierLines; // each permanent modifier's line, its hidden trait's bit FirstLine + its place (decision 253)
    private readonly Dictionary<(Entity Prefab, Entity Stat), int> _starts = []; // each linked stat's start on a prefab whose units can gain it; looked up only (D2)

    private SimContent(GameData data, TraitBits bits, Companions companions)
    {
        _data = data;
        _names = new PrintedKeys(data, saved: true);
        Bits = bits;
        Companions = companions;
        _tables = data.Tables.AsValueEnumerable().ToDictionary(static table => table.Shape.Type);
        _firstEntry = FirstEntries(data);
        _sectionNumber = SectionNumbers(data);
        _thresholdKeys = ThresholdKeys(data);
        _modifierLines = ModifierLines(data);
    }

    /// <summary>The data the sim was made with.</summary>
    internal GameData Data => _data;

    /// <summary>
    /// Every entry's prefab, in the data's order of sections and entries, with its section's key, its entry's index and
    /// the prefab of its <c>is</c> (<see cref="Entity.None"/> at the top): what a presenter's looks are read by (#104).
    /// </summary>
    internal List<(string Section, int Index, Entity Prefab, Entity Base)> Prefabs()
    {
        var prefabs = new List<(string, int, Entity, Entity)>();
        foreach (var table in _data.Tables)
        {
            if (!_prefabs.TryGetValue(table.Shape.Type, out var made))
                continue;
            for (var i = 0; i < made.Length; i++)
                prefabs.Add((table.Shape.Key, i, made[i], _bases.GetValueOrDefault(made[i])));
        }
        return prefabs;
    }

    // Decision 253: every permanent modifier's line the hooks write, in BuildHooks' order (D2), each
    // a hidden trait after the thresholds', holding its one modifier.
    private static List<Effect<AddModifier>> ModifierLines(GameData data)
    {
        var lines = new List<Effect<AddModifier>>();
        foreach (var (_, _, block, _) in data.HookBlocks())
        {
            foreach (var hook in block.Hooks)
            {
                foreach (var effect in hook.Effects)
                {
                    if (effect is Effect<AddModifier> line)
                        lines.Add(line);
                }
            }
        }
        return lines;
    }

    // A threshold as the data writes it: its stat, by trait and key, which side, its bound and margin in sim units.
    private readonly record struct ThresholdKey(TraitShape Trait, int Key, bool AtLeast, long Bound, long Margin);

    // Decisions 217 and 336: every distinct threshold the data's `while`s read, in the blocks' order
    // (D2), shared by every `while` testing the same one: on a unit (its own stat, unscoped in a
    // block units hold), on a template (at a scope, or unscoped where a type runs the `while`), or both.
    private static List<(ThresholdKey Key, Stat Path, bool Units, bool Templates)> ThresholdKeys(GameData data)
    {
        var keys = new List<(ThresholdKey Key, Stat Path, bool Units, bool Templates)>();
        void Add(ConditionOp op, bool units)
        {
            if (Key(op) is not { } key)
                return;
            var at = keys.FindIndex(k => k.Key == key);
            if (at < 0)
                keys.Add((key, op.Threshold.Stat!, units, !units)); // !: a key is of a resolved stat
            else
                keys[at] = keys[at] with { Units = keys[at].Units || units, Templates = keys[at].Templates || !units };
        }
        foreach (var (section, index, own) in data.WrittenBlocks())
        {
            var typeHeld = section == typeof(TraitEntry) && data.TypeHeld(index); // decision 331: run on types too
            foreach (var rule in own.Whiles)
            {
                foreach (var op in rule.When)
                {
                    var scoped = op.Scope is { Kind: not WhileScope.ScopeKind.Self };
                    Add(op, units: !scoped);
                    if (!scoped && typeHeld)
                        Add(op, units: false);
                }
            }
        }
        foreach (var (_, _, shared) in data.SharedBlocks())
        {
            foreach (var rule in shared.Whiles)
            {
                foreach (var op in rule.When)
                    Add(op, units: false);
            }
        }

        return keys;
    }

    // A threshold leaf's key; null for any other operation. A loaded threshold's stat is resolved.
    private static ThresholdKey? Key(ConditionOp op) =>
        op.Code is ConditionCode.AtLeast or ConditionCode.Below && op.Threshold.Stat is { } stat
            ? new ThresholdKey(
                stat.Shape!, // !: an unresolved stat is an error at load
                stat.Index,
                op.Code == ConditionCode.AtLeast,
                op.Threshold.Bound,
                op.Threshold.Margin
            )
            : null;

    /// <summary>
    /// A threshold the threshold pass checks (decision 217): its stat's key entity, which side,
    /// its bound and margin in sim units, its hidden trait's bit, and its stat's path for messages.
    /// </summary>
    internal sealed record ThresholdInfo(Entity Stat, bool AtLeast, int Bound, int Margin, int Bit, Stat Path)
    {
        /// <summary>The trait whose bit says a unit holds the stat, a linked one's (decision 305); -1 for a stat held as long as the unit.</summary>
        public int Held { get; init; } = -1;

        /// <summary>True when a unit reads it on its own stat: the threshold pass sets its bit on units.</summary>
        public bool Units { get; init; } = true;

        /// <summary>True when a template's value is read with it (decision 336): the type-stats pass sets its bit on companions.</summary>
        public bool Templates { get; init; }
    }

    /// <summary>Every threshold of the data, by its place: its bit is <see cref="TraitBits.NamedCount"/> plus it.</summary>
    public IReadOnlyList<ThresholdInfo> Thresholds { get; private set; } = [];

    /// <summary>
    /// Registers the components holding the data's traits and <c>while</c>s as bits (decision
    /// 216), sized by the data, into <paramref name="world"/> before its components are sealed.
    /// </summary>
    public static TraitBits RegisterBits(World world, GameData data)
    {
        var entries = 0;
        foreach (var table in data.Tables)
        {
            if (HasPrefabs(table))
                entries += table.Keys.Count;
        }
        var whiles = 0;
        foreach (var (_, _, own) in data.WrittenBlocks())
            whiles += own.Whiles.Count;
        return new TraitBits(
            world,
            data.Ids<TraitEntry>().Length,
            entries,
            whiles,
            ThresholdKeys(data).Count,
            SectionNumbers(data).Count,
            LinkedOf(data).Count,
            ModifierLines(data).Count,
            granted: world.Grants.Count > 0 || JobsGrant(world, data) // decision 511: the traits components grant, a source of their own; a job's too (decision 512)
        );
    }

    // A named trait is a bundle of traits its includers bake (decision 165), a one-block section a
    // block of settings: neither has prefabs.
    // Decision 512: nor a job, which nothing spawns or inherits from, its entry its kind and its look.
    private static bool HasPrefabs(SectionTable table) =>
        !table.Shape.Single && table.Shape.Type != typeof(TraitEntry) && table.Shape.Type != typeof(JobEntry);

    // Decision 244: every entry a unit can spawn from or inherit has a companion.
    private static bool HasCompanions(SectionTable table) => HasPrefabs(table);

    /// <summary>
    /// Registers the templates' companions' components and makes the relationships to them
    /// (decisions 228, 238, 244 and 255), one per scope word the data declares, into
    /// <paramref name="world"/> before its components are sealed.
    /// </summary>
    public static Companions RegisterCompanions(World world, GameData data, TraitBits bits)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(bits);
        return new Companions(
            world,
            bits.TraitCount,
            bits.Template.Words,
            ScopeSections(data),
            TypeWhileCount(data),
            data.KeyCount(StatData.Trait),
            OwnableStats(data).Length
        );
    }

    // Decisions 332 and 334: every named stat some type may hold as its own, in the stats' order: a
    // `shared` modifier on one acts on the type holding it, never on the units below.
    private static int[] OwnableStats(GameData data)
    {
        var stats = new SortedSet<int>();
        foreach (var table in data.Tables)
        {
            if (!HasCompanions(table))
                continue;
            for (var i = 0; i < table.Keys.Count; i++)
            {
                foreach (var (stat, _, _) in data.OwnStatsOf(table.Shape.Type, i))
                    stats.Add(stat);
            }
        }
        return [.. stats];
    }

    // Decision 287: the bits a type's `while`s take: every written one's (a named trait's may run on
    // a type holding it, decision 331), then the `shared` ones'.
    private static int TypeWhileCount(GameData data)
    {
        var count = 0;
        foreach (var (_, _, own) in data.WrittenBlocks())
            count += own.Whiles.Count;
        foreach (var (_, _, shared) in data.SharedBlocks())
            count += shared.Whiles.Count;
        return count;
    }

    // The sections declaring a scope word, in the data's order: a relationship each.
    private static List<(Type Section, string Word)> ScopeSections(GameData data)
    {
        var scopes = new List<(Type, string)>();
        foreach (var table in data.Tables)
        {
            if (HasCompanions(table) && table.Shape.Scope is { } word)
                scopes.Add((table.Shape.Type, word));
        }
        return scopes;
    }

    // An entry and the entries up its `is` chain, its own first; the data has no `is` cycle (an error at load).
    private static List<(Type Section, int Index)> Chain(GameData data, Type section, int index)
    {
        var chain = new List<(Type, int)> { (section, index) };
        while (data.TryBase(section, index, out var at))
        {
            chain.Add(at);
            (section, index) = at;
        }
        return chain;
    }

    // Each section with prefabs, numbered in the sections' order: its own block's bit (decision 285).
    private static Dictionary<Type, int> SectionNumbers(GameData data)
    {
        var numbers = new Dictionary<Type, int>();
        foreach (var table in data.Tables)
        {
            if (HasPrefabs(table))
                numbers.Add(table.Shape.Type, numbers.Count);
        }
        return numbers;
    }

    // What carries a `while` written in a block (decision 216): a named trait's own bit, an entry's,
    // a section's own block's (decision 285, at index -1); -1 for a block with no prefab.
    private int Carrier(Type? section, int index) =>
        section == typeof(TraitEntry) ? index
        : section is null || !_firstEntry.TryGetValue(section, out var first) ? -1
        : index < 0 ? Bits.SectionBit(_sectionNumber[section])
        : Bits.EntryBit(first + index);

    // Each entry with a prefab numbered, sections in the data's order then entries (D2).
    private static Dictionary<Type, int> FirstEntries(GameData data)
    {
        var first = new Dictionary<Type, int>();
        var next = 0;
        foreach (var table in data.Tables)
        {
            if (!HasPrefabs(table))
                continue;
            first.Add(table.Shape.Type, next);
            next += table.Keys.Count;
        }
        return first;
    }

    /// <summary>The components holding the traits and <c>while</c>s as bits (decision 216).</summary>
    public TraitBits Bits { get; }

    /// <summary>The templates' companions and the prefabs' relationships to them (decisions 228 and 255).</summary>
    public Companions Companions { get; }

    /// <summary>
    /// Builds the prefabs and the keys' entities into <paramref name="world"/>, whose components are
    /// registered, <paramref name="bits"/> among them. A prefab is baked before any prefab derives
    /// from it: a prefab's list of per-unit components is fixed once one derives from it (decision 45).
    /// </summary>
    public static SimContent Build(World world, GameData data, TraitBits bits, Companions companions)
    {
        if (
            companions.View.Words != 2 * bits.Template.Words
            || !companions
                .Scopes.AsValueEnumerable()
                .SequenceEqual(ScopeSections(data).AsValueEnumerable().Select(static s => s.Section))
        )
        {
            throw new ArgumentException(
                "These companions were registered for other data: register them with RegisterCompanions on this data.",
                nameof(companions)
            );
        }
        var content = new SimContent(data, bits, companions);
        foreach (var trait in data.TraitShapes)
        {
            if (trait.KeyedBy is null)
                continue;
            var keys = new Entity[data.KeyCount(trait)];
            var names = data.KeyNames(trait);
            for (var i = 0; i < keys.Length; i++)
                keys[i] = world.CreateEntity(KeyPath(trait.Key, names[i])); // decision 361: a stat's pairs read by name
            content._keys.Add(trait.Type, keys);
        }
        foreach (var table in data.Tables)
        {
            if (HasPrefabs(table))
                content._prefabs.Add(table.Shape.Type, new Entity[table.Keys.Count]);
        }
        // Decision 244: the companions before any prefab, so each prefab's pairs reach them when
        // it's made; in the data's order, so the same data gives the same entities on every run.
        // Each gets its view once its prefab is baked (BuildViews).
        // Decision 333: each holds what its type's `shared` blocks include from the start; its
        // `while`s none yet, nothing passed down before the first tick composes it.
        var live = new ulong[companions.Live.Words];
        var holds = new ulong[companions.Holds.Words];
        var passed = new ulong[companions.Passed.Words];
        var passedMods = new ulong[companions.PassedMods.Words];
        var thresholds = new ulong[companions.Thresholds.Words];
        var none = new ulong[companions.Effects.Words]; // decisions 346 and 348: nothing added or removed yet
        foreach (var table in data.Tables)
        {
            if (!HasCompanions(table))
                continue;
            var made = new Entity[table.Keys.Count];
            for (var i = 0; i < made.Length; i++)
            {
                made[i] = world.CreateEntity(CompanionPath(table.Shape.Key, table.Keys[i])); // decision 361: found by name in the Explorer
                live.AsSpan().Clear();
                foreach (var trait in data.TypeSharedOf(table.Shape.Type, i)?.Static ?? [])
                    TraitBits.Set(live, trait);
                world.SetWords(made[i], companions.Live, live);
                world.SetWords(made[i], companions.Holds, holds);
                world.SetWords(made[i], companions.Passed, passed);
                world.SetWords(made[i], companions.PassedMods, passedMods);
                world.SetWords(made[i], companions.Thresholds, thresholds);
                world.SetWords(made[i], companions.Effects, none);
                world.SetWords(made[i], companions.Removed, none);
            }
            content._companions.Add(table.Shape.Type, made);
        }

        var bake = new TraitBake(world, data);
        content.Linked =
        [
            .. LinkedOf(data)
                .AsValueEnumerable()
                .Select((l, slot) => new LinkedStat(content._keys[typeof(StatData)][l.Key], l.Key, l.Trait, slot)),
        ];
        if (bits.LinkedCount != content.Linked.Count)
        {
            throw new ArgumentException(
                $"The bits hold {bits.LinkedCount} linked stat(s), the data {content.Linked.Count}: register them with RegisterBits on this data.",
                nameof(bits)
            );
        }
        content._gauges = content.Gauges(world);
        content.Thresholds =
        [
            .. content
                ._thresholdKeys.AsValueEnumerable()
                .Select(
                    (k, i) =>
                        new ThresholdInfo(
                            content._keys[k.Key.Trait.Type][k.Key.Key],
                            k.Key.AtLeast,
                            (int)k.Key.Bound, // a stat's hundredths, within ±Limits.Bound: an int
                            (int)k.Key.Margin,
                            bits.NamedCount + i,
                            k.Path
                        )
                        {
                            Held = content.HeldBy(content._keys[k.Key.Trait.Type][k.Key.Key]),
                            Units = k.Units,
                            Templates = k.Templates,
                        }
                ),
        ];
        if (
            bits.FirstLine != bits.NamedCount + content._thresholdKeys.Count
            || bits.TraitCount != bits.FirstLine + content._modifierLines.Count
        )
        {
            throw new ArgumentException(
                $"The bits hold {bits.FirstLine - bits.NamedCount} threshold(s) and {bits.TraitCount - bits.FirstLine} permanent modifier(s), the data {content._thresholdKeys.Count} and {content._modifierLines.Count}: register them with RegisterBits on this data.",
                nameof(bits)
            );
        }
        content.NumberWhiles();
        content.NumberSharedWhiles();
        content.TraitGrants =
        [
            .. ValueEnumerable
                .Range(0, bits.TraitCount)
                .Select(t =>
                    t >= bits.FirstLine
                        ? content.Sums([content._modifierLines[t - bits.FirstLine].Data.Modifier]) // decision 253: its line's one
                        : content.Sums(ModifiersOf(data.OwnTraitsOf(typeof(TraitEntry), t)))
                ),
        ];
        content.Jobs = LinkJobs(world, data); // decision 512: each job's component and its entry, both ways
        content.FindTableTags(world); // decision 511: before any prefab, each tagged as it's made
        foreach (var table in data.Tables)
        {
            if (!HasPrefabs(table))
                continue;
            for (var i = 0; i < table.Keys.Count; i++)
                content.Prefab(world, bake, table.Shape.Type, i);
        }

        content.BakeTypes(world, bake);
        content.StatKeys = bake.StatKeys;
        content.DeclareAverages(world);
        content.Views = content.BuildViews(world);
        content.NamedReach = content.BuildNamedReach();
        content.GivenInPlay = content.BuildGivenInPlay(world);
        content.TypeSide = content.BuildTypes();
        content.TypeStats = content.BuildTypeStats();
        content.Hooks = content.BuildHooks(world);
        content.Held = content.BuildHeld(world); // decision 511: after every prefab, each tagged

        return content;
    }

    /// <summary>The static part of what conditions read at a template's scope (decision 238).</summary>
    public TemplateViews.Data Views { get; private set; } = null!; // set by Build, before anything reads it

    /// <summary>The static part of the types' side of <c>shared</c> (decisions 287 and 331 to 333); null when no type has one.</summary>
    public TypeWhiles.Data? TypeSide { get; private set; }

    /// <summary>The static part of the types' own stats and template thresholds (decisions 334 and 336); null with neither.</summary>
    public TypeStats.Data? TypeStats { get; private set; }

    /// <summary>The data's hooks, for the effects pass (decisions 248 and 270); null when none is written.</summary>
    public HookTable? Hooks { get; private set; }

    // Decisions 248, 270, 271 and 340: every bound hook by its event, a unit's by its block's carrier
    // (decision 216's), a type's `shared` one by its companion, its section's block's before its
    // entry's; each effect compiled, its line keyed by its block, event and place for its draws.
    private HookTable? BuildHooks(World world)
    {
        var blocks = _data.HookBlocks();
        if (!blocks.AsValueEnumerable().Any(static b => b.Block.Hooks.Count > 0))
            return null;
        var (companions, entries) = CompanionsInOrder();
        var count = companions.Count;
        var placeOf = new Dictionary<(Type, int), int>(); // looked up only (D2)
        var places = new Dictionary<Entity, int>(); // looked up only (D2)
        for (var c = 0; c < count; c++)
        {
            placeOf[entries[c]] = c;
            places[companions[c]] = c;
        }
        var chains = new int[count][];
        var below = new List<int>[count];
        for (var c = 0; c < count; c++)
        {
            chains[c] =
            [
                .. Chain(_data, entries[c].Section, entries[c].Index).AsValueEnumerable().Select(e => placeOf[e]),
            ];
            below[c] = [];
        }
        for (var u = 0; u < count; u++)
        {
            if (!GameData.Spawns(entries[u].Section))
                continue;
            foreach (var c in chains[u])
                below[c].Add(u); // D2: the units' types in the data's order
        }
        var typeOf = new Dictionary<Entity, int>(); // looked up only (D2)
        foreach (var (prefab, entry) in _entries) // D2: fills a map looked up only, whatever the order
        {
            if (placeOf.TryGetValue(entry, out var place))
                typeOf[prefab] = place;
        }
        var carriers = Bits.Template.Words * 64;
        var sets =
            new Dictionary<
                HookKey,
                (
                    ulong[] Mask,
                    CompiledEffect[]?[] ByCarrier,
                    List<CompiledEffect>?[] Section,
                    List<CompiledEffect>?[] Entry
                )
            >();
        var all = new List<CompiledEffect>();
        var hookOf = new List<string>(); // by effect number: its hook as written
        var identities = new List<SavedText>(); // by effect number: its identity in a save (decision 391)
        var names = new SavedNameBook(_names.Table);
        var sourceNames = new List<(Entity, SavedText)>(); // each stack's source, by its identity in a save (decision 391)
        var typeStats = new SortedSet<int>(); // stats a one-shot names, by their place (D2): each one's units reachable from a type
        foreach (var (section, index, block, shared) in blocks)
        {
            var path = BlockPath(section, index, shared);
            foreach (var hook in block.Hooks)
            {
                var key = hook.Key!.Value; // !: bound at load, or by the builder
                if (!sets.TryGetValue(key, out var set))
                {
                    set = (
                        new ulong[Bits.Template.Words],
                        new CompiledEffect[]?[carriers],
                        new List<CompiledEffect>?[count],
                        new List<CompiledEffect>?[count]
                    );
                    sets[key] = set;
                }
                var compiled = new List<CompiledEffect>();
                var same = new Dictionary<string, int>(StringComparer.Ordinal); // looked up only (D2): a line's text met before in its hook
                for (var e = 0; e < hook.Effects.Count; e++)
                {
                    var written = hook.Effects[e]; // only what runs is kept, at load and by the builder (decision 337)
                    // Decision 340: a line keyed by its block, event and own canonical dump (decision 119,
                    // sim units: stable, unlike what's shown), a twin by its count, so a line added or
                    // edited changes no other line's draws.
                    var dump = new DataDump(_data, design: false);
                    written.Dump("", dump);
                    var text = dump.ToString();
                    var twin = same.GetValueOrDefault(text);
                    same[text] = twin + 1;
                    var effect = Compile(
                        world,
                        written,
                        $"{path}.{Hook.Prefix}{hook.Event}/{text}#{twin}",
                        all.Count,
                        placeOf
                    );
                    all.Add(effect);
                    hookOf.Add($"{Hook.Prefix}{hook.Event}");
                    var owner = HookName(section, index, shared, hook);
                    var writer = BlockIdentity(section, index, shared);
                    var identity = names.Add(
                        new SavedTextBuilder().Add(owner).Text(" ").Add(EffectIdentity(written)).Build(),
                        writer
                    );
                    identities.Add(identity);
                    for (var s = 0; s < effect.Sources.Length; s++)
                    {
                        var trait = effect.Traits[s];
                        sourceNames.Add(
                            (
                                effect.Sources[s],
                                trait >= Bits.FirstLine // a permanent line's one
                                    ? identity.After("source ")
                                    : names.Add(
                                        new SavedTextBuilder()
                                            .Text("source ")
                                            .Add(owner)
                                            .Text(" add ")
                                            .Key(_names.Trait(trait))
                                            .Build(),
                                        writer
                                    )
                            )
                        );
                    }
                    compiled.Add(effect);
                    if (written is Effect<AddAmount> && written.StatNamed is { } stat)
                        typeStats.Add(stat.Index); // any may aim at a type: a named trait's fires on a type holding it (decision 331)
                }
                if (!shared)
                {
                    var carrier = Carrier(section, index);
                    if (carrier < 0)
                        continue; // a block nothing holds in the world
                    TraitBits.Set(set.Mask, carrier);
                    set.ByCarrier[carrier] = [.. compiled];
                    continue;
                }
                // Decision 271: on the type, its section's own block's for every type of the section.
                for (var c = 0; c < count; c++)
                {
                    if (entries[c].Section != section || index >= 0 && entries[c].Index != index)
                        continue;
                    var into = index < 0 ? set.Section : set.Entry;
                    (into[c] ??= []).AddRange(compiled);
                }
            }
        }
        var keys = _keys[typeof(StatData)];
        return new HookTable
        {
            Events = sets.AsValueEnumerable() // D2: a map looked up only, whatever the order
                .ToDictionary(
                    static pair => pair.Key,
                    pair => new HookTable.HookSet(
                        pair.Value.Mask,
                        pair.Value.ByCarrier,
                        [
                            .. ValueEnumerable
                                .Range(0, count)
                                .Select(c =>
                                    pair.Value.Section[c] is null && pair.Value.Entry[c] is null
                                        ? null
                                        : (CompiledEffect[])
                                            [.. pair.Value.Section[c] ?? [], .. pair.Value.Entry[c] ?? []]
                                ),
                        ]
                    )
                ),
            Effects = [.. all],
            EffectNames = [.. identities],
            SourceNames = [.. sourceNames],
            Written = names.All,
            Companions = [.. companions],
            Places = places,
            Chains = chains,
            Sections = [.. entries.AsValueEnumerable().Select(static e => e.Section)],
            UnitTypesBelow = [.. below.AsValueEnumerable().Select(static b => b.ToArray())],
            TypeOf = typeOf,
            Subjects = [.. companions.AsValueEnumerable().Select(c => SimRandom.StreamOf(CompanionName(c)!))], // !: every companion has a name
            TypeStats = [.. typeStats.AsValueEnumerable().Select(s => keys[s])],
            SourcesOf = SourcesOf(all),
            SourceHooks = SourceHooks(all, hookOf),
            Caps =
            [
                .. ValueEnumerable
                    .Range(0, Bits.TraitCount)
                    .Select(t => t < Bits.NamedCount ? (int)(_data.TraitCap(t) ?? 0) : 0), // decision 355: a line has none
            ],
        };
    }

    // By trait bit, as SourcesOf: each source's hook as written.
    private string[][] SourceHooks(List<CompiledEffect> effects, List<string> hookOf)
    {
        var hooks = new List<string>[Bits.TraitCount];
        for (var t = 0; t < hooks.Length; t++)
            hooks[t] = [];
        foreach (var effect in effects)
        {
            for (var i = 0; i < effect.Sources.Length; i++)
                hooks[effect.Traits[i]].Add(hookOf[effect.Number]);
        }
        return [.. hooks.AsValueEnumerable().Select(static h => h.ToArray())];
    }

    // Decision 350: by trait bit, the sources of the effects adding it, in the effects' order: a
    // named trait's, or a permanent modifier's line's, its own (decision 253).
    private Entity[][] SourcesOf(List<CompiledEffect> effects)
    {
        var sources = new List<Entity>[Bits.TraitCount];
        for (var t = 0; t < sources.Length; t++)
            sources[t] = [];
        foreach (var effect in effects)
        {
            for (var i = 0; i < effect.Sources.Length; i++)
                sources[effect.Traits[i]].Add(effect.Sources[i]);
        }
        return [.. sources.AsValueEnumerable().Select(static s => s.ToArray())];
    }

    // Where a block is written, for its lines' keys (decision 340) and a save's names (decision 391):
    // `units.goblin`, `traits.riot`, a section's own block by its key alone, an entry's `shared` one with
    // `.shared` after it, and a section's own marked as the dump marks it, so no entry keyed `shared` can be it.
    private string BlockPath(Type section, int index, bool shared) =>
        BlockName(section, index, shared).Whole(_names.Table.Keys);

    // The same with a hole for its key (decision 399), a section's or an entry's.
    private SavedText BlockName(Type section, int index, bool shared)
    {
        var name = new SavedTextBuilder();
        if (index < 0)
        {
            name.Key(_names.Section(section));
            return (shared ? name.Text($"[{DataSet.Shared}]") : name).Build();
        }
        name.Key(_names.Entry(section, index));
        return (shared ? name.Text($".{DataSet.Shared}") : name).Build();
    }

    // One effect of a form the pass runs (decision 337); an `add: { traits }`'s sources made, one
    // plain entity per trait it names (decision 350), the same on every run of the same data.
    private CompiledEffect Compile(
        World world,
        Effect effect,
        string line,
        int number,
        Dictionary<(Type, int), int> placeOf
    )
    {
        var (kind, stat, min, max, traits) = effect switch
        {
            Effect<AddAmount> add => (
                EffectKind.Amount,
                _keys[typeof(StatData)][add.Data.Stat.Index],
                add.Data.Amount.Min,
                add.Data.Amount.Max,
                Array.Empty<int>()
            ),
            { TraitsAdded: { } added } => (EffectKind.AddTraits, Entity.None, 0L, 0L, BitsOf(added)),
            // Decision 253: a permanent modifier adds its line's hidden trait, a stack each time.
            Effect<AddModifier> modifier => (EffectKind.AddTraits, Entity.None, 0L, 0L, [LineBit(modifier)]),
            { TraitsRemoved: { } removed } => (EffectKind.RemoveTraits, Entity.None, 0L, 0L, BitsOf(removed)),
            _ => throw new InvalidOperationException(
                $"`{effect.Text(_data)}` is of a form the effects pass doesn't run: only what runs is kept (decision 337)."
            ),
        };
        var scope = effect.Scope;
        var sources = kind == EffectKind.AddTraits ? new Entity[traits.Length] : [];
        for (var i = 0; i < sources.Length; i++)
        {
            sources[i] = world.CreateEntity(SourcePath(traits[i])); // named for the Explorer: `(Stacks, famine_scar::source_0)`
            world.NoteSparseTarget<Stacks>(sources[i]); // ahead of its first stack: a tick takes no memory of ours for it
        }
        return new CompiledEffect(
            number,
            kind,
            stat,
            min,
            max,
            traits,
            sources,
            scope.Kind,
            scope.Kind == WhileScope.ScopeKind.Named ? placeOf[(scope.Section!, scope.Index)] : -1, // !: a named scope names its template
            scope.Kind == WhileScope.ScopeKind.Relative ? scope.Section : null,
            effect.Chance,
            SimRandom.StreamOf(line),
            effect.Text(_data)
        );
    }

    // Decision 253: a permanent modifier's line's hidden trait, numbered with the bits (ModifierLines).
    private int LineBit(Effect<AddModifier> line)
    {
        var at = _modifierLines.IndexOf(line);
        if (at < 0)
        {
            throw new InvalidOperationException(
                $"`{line.Text(_data)}` wasn't numbered with the bits: the hooks changed after RegisterBits read them."
            );
        }
        return Bits.FirstLine + at;
    }

    // Each trait's sources made so far, by bit, numbering the next (SourcePath).
    private int[] _sourcesMade = [];

    // A stack source's name (decisions 350 and 361): its trait's key, or its permanent modifier's line, and its number.
    private string SourcePath(int trait)
    {
        if (_sourcesMade.Length != Bits.TraitCount)
            _sourcesMade = new int[Bits.TraitCount];
        var number = _sourcesMade[trait]++;
        var key =
            trait < Bits.NamedCount ? _data.KeyAt(typeof(TraitEntry), trait) : $"modifier_{trait - Bits.FirstLine}";
        return IsPlainSegment(key) ? $"{key}::source_{number}" : "";
    }

    // A data key's name (decision 361): its trait's key, then its own with its dots as "::", "" when not plain.
    private static string KeyPath(string trait, string key) =>
        Name(trait, key.Replace(".", "::", StringComparison.Ordinal));

    // A companion's name (decision 361): its entry's path and `companion`, "" when the path isn't plain.
    private static string CompanionPath(string section, string key) =>
        Name(section, key) is { Length: > 0 } path ? $"{path}::companion" : "";

    // A traits' effect's traits, by bit: a named trait's bit is its index (TraitBits).
    private static int[] BitsOf(IdList<TraitEntry> traits)
    {
        var bits = new int[traits.Count];
        for (var t = 0; t < bits.Length; t++)
            bits[t] = traits.Items[t].Index;
        return bits;
    }

    // Each companion's own stats, as baked: the type-stats pass's; its Companion a place in _ownCompanions.
    private readonly List<TypeStats.Own> _ownStats = [];
    private Entity[] _ownCompanions = [];

    // Every companion with its entry, in the data's order: the views' and the types' side's order.
    private (List<Entity> Companions, List<(Type Section, int Index)> Entries) CompanionsInOrder()
    {
        var companions = new List<Entity>();
        var entries = new List<(Type Section, int Index)>();
        foreach (var table in _data.Tables)
        {
            if (!HasCompanions(table))
                continue;
            for (var i = 0; i < table.Keys.Count; i++)
            {
                companions.Add(_companions[table.Shape.Type][i]);
                entries.Add((table.Shape.Type, i));
            }
        }
        return (companions, entries);
    }

    // Decisions 288, 289 and 334: each type's own stats on its companion, the columns a unit's stat
    // has, a stat gained in play among them (started when gained); and the game's traits a type
    // holds as one (`Sharing.Yes`), baked on it, the stats they set its own too. Each companion
    // holding stats is marked so the units' passes never compute or decay them.
    private void BakeTypes(World world, TraitBake bake)
    {
        var (companions, entries) = CompanionsInOrder();
        _ownCompanions = [.. companions];
        var keys = _keys[typeof(StatData)];
        for (var c = 0; c < companions.Count; c++)
        {
            var (section, index) = entries[c];
            var companion = companions[c];
            // Its own stats, each with its base (a companion isn't a prefab, so the type-stats pass
            // keeps it) and the trait it's held by in play, -1 from load: in the order set (D2).
            var owned = new List<(Entity Key, Limits Limits, int Held)>();
            foreach (var (stat, trait, held) in _data.OwnStatsOf(section, index)) // one trait declares each
            {
                var declared = _data.OwnStat(section, index, stat, trait);
                var bounds = StatData.LimitsOf(declared);
                StatColumns.SetOwn(world, companion, keys[stat], declared.Start, bounds);
                owned.Add((keys[stat], bounds, held ? -1 : trait));
            }
            // Decision 289: the game's traits a type holds as one, baked on its companion, the stats
            // they set its own: its section's `shared` block, the traits it holds from load, then its
            // entry's, so a key written twice is the nearest block's.
            bake.TargetType(companion, owned);
            var blocks = new List<TraitsData>();
            if (_data.SharedBlockOf(section) is { } sectionShared)
                blocks.Add(sectionShared);
            foreach (var trait in _data.TypeSharedOf(section, index)?.Static ?? [])
            {
                if (_data.OwnTraitsOf(typeof(TraitEntry), trait) is { } held)
                    blocks.Add(held);
            }
            if (_data.SharedOf(section, index) is { } entryShared)
                blocks.Add(entryShared);
            foreach (var block in blocks)
            {
                foreach (var trait in _data.TraitShapes)
                {
                    if (!trait.Bakes || trait.Sharing != Sharing.Yes || !trait.Has(block))
                        continue;
                    var traitKeys = _keys.TryGetValue(trait.Type, out var found) ? found : [];
                    trait.Bake(block, bake, traitKeys, only: block);
                }
            }
            if (owned.Count == 0)
                continue;
            world.Add<TypeOwnStats>(companion);
            foreach (var (key, bounds, held) in owned)
            {
                var gauge = -1;
                for (var g = 0; g < GaugeInfos.Count && gauge < 0; g++)
                {
                    if (GaugeInfos[g].Stat == key)
                        gauge = g;
                }
                if (gauge >= 0)
                    world.Set(companion, GaugeInfos[gauge].Gauge, new GaugeZone(-1)); // none before its first tick (decision 161)
                var start = world.Get<StatValue>(companion, key).Value;
                _ownStats.Add(new TypeStats.Own(c, key, StatIndex(key), gauge, held, start, bounds));
            }
        }
    }

    // Decisions 334 and 336: the type-stats pass's data; null with no own stat and no template threshold.
    private TypeStats.Data? BuildTypeStats()
    {
        ThresholdInfo[] thresholds = [.. Thresholds.AsValueEnumerable().Where(static t => t.Templates)];
        if (_ownStats.Count == 0 && thresholds.Length == 0)
            return null;
        var keys = _keys[typeof(StatData)];
        var gaugeOf = new int[keys.Length];
        for (var stat = 0; stat < keys.Length; stat++)
        {
            gaugeOf[stat] = -1;
            for (var g = 0; g < GaugeInfos.Count && gaugeOf[stat] < 0; g++)
            {
                if (GaugeInfos[g].Stat == keys[stat])
                    gaugeOf[stat] = g;
            }
        }
        return new TypeStats.Data([.. CompanionsInOrder().Companions], [.. _ownStats], thresholds, keys, gaugeOf);
    }

    /// <summary>
    /// The stats what a type passes down can change in play (decision 332): those of the traits a
    /// type holds or gains through <c>shared</c>, of its blocks' lines and its <c>while</c>s' grants.
    /// </summary>
    public IReadOnlyList<Entity> PassedStats { get; private set; } = [];

    /// <summary>
    /// The stats a type may hold as its own (decision 334), by key, in their slots' order in
    /// <see cref="Companions.Passed"/>: on each, what reaches the units below its first owner.
    /// </summary>
    public IReadOnlyList<Entity> OwnableKeys { get; private set; } = [];

    /// <summary>A stat's place among the data's stats, by its key's entity: its sums' in <see cref="Companions.PassedMods"/>; -1 for none.</summary>
    public int StatIndex(Entity stat) => Array.IndexOf(_keys[typeof(StatData)], stat);

    // Decisions 287 and 331 to 333: what each companion holds from its blocks, the `while`s running
    // on it and where they read, what they grant, and the sums of what passes down.
    // Each trait an effect can give with what it includes, by bit, Own's words each: what an entity
    // holds of a trait an effect gave it, or of a `shared` include (decisions 346 and 348); a
    // permanent modifier's line its own alone (decision 253), a threshold's nothing.
    private ulong[] BuildNamedReach()
    {
        var own = Bits.Own.Words;
        var reach = new ulong[Bits.TraitCount * own];
        for (var t = 0; t < Bits.NamedCount; t++)
            Reach(t, reach.AsSpan(t * own, own));
        for (var t = Bits.FirstLine; t < Bits.TraitCount; t++)
            TraitBits.Set(reach.AsSpan(t * own, own), t);
        return reach;
    }

    // The traits effects can give a unit (decision 348), each with what it includes, Own's words:
    // what its stats' second pass sums in play beside zones and grants; with those its components can
    // grant it (decision 511), alike.
    private ulong[] BuildGivenInPlay(World world)
    {
        var given = new ulong[Bits.Own.Words];
        foreach (var trait in _data.AddedInPlay())
            TraitBits.Set(given, trait);
        for (var t = Bits.FirstLine; t < Bits.TraitCount; t++)
            TraitBits.Set(given, t); // decision 253: a permanent modifier's, wherever it lands, its stat summed in play for a type's too
        var traits = _tables[typeof(TraitEntry)];
        foreach (var (_, _, _, component) in world.Grants)
        {
            foreach (var (index, _, _, key, _) in world.TraitComponents)
            {
                if (index == component && traits.TryIndex(key, out var trait))
                    Reach(trait, given);
            }
        }
        var jobs = (SectionTable<JobEntry>)_tables[typeof(JobEntry)];
        foreach (var job in Jobs)
        {
            if (jobs.Entries[job.Entry].Grants is { } granted)
                Reach(granted.Index, given); // decision 512: what a job grants, as a component's grant
        }
        return given;
    }

    private TypeWhiles.Data? BuildTypes()
    {
        if (_data.SharedBlocks().Count == 0 && !_data.TypesGain)
            return null; // no type holds anything of its own, nor can an effect give it (decision 348)
        int own = Bits.Own.Words,
            holds = Companions.Holds.Words,
            stats = _keys[typeof(StatData)].Length,
            views = _views.Count;
        var companions = new List<Entity>();
        var entries = new List<(Type Section, int Index)>();
        foreach (var table in _data.Tables) // D2: the data's order, as the views'
        {
            if (!HasCompanions(table))
                continue;
            for (var i = 0; i < table.Keys.Count; i++)
            {
                companions.Add(_companions[table.Shape.Type][i]);
                entries.Add((table.Shape.Type, i));
            }
        }
        var count = companions.Count;
        var chains = new int[count][];
        var named = new ulong[count * own];
        var present = new ulong[count * holds];
        var sources = new int[count * views];
        var lines = new StatMods[count * stats];
        var sectionOf = new int[count];
        var sections = new List<Type>(); // with companions, in the data's order
        var sectionLines = new List<StatMods>();
        var prefabs = new ulong[count * own];
        for (var c = 0; c < count; c++)
        {
            var (section, index) = entries[c];
            var chain = Chain(_data, section, index);
            chains[c] = [.. chain.AsValueEnumerable().Select(e => entries.IndexOf(e))];
            foreach (var trait in _data.TypeSharedOf(section, index)?.Named ?? [])
                TraitBits.Set(named.AsSpan(c * own, own), trait);
            foreach (var info in Whiles.Shared)
            {
                if (info.Writer == (section, index) || info.Writer == (section, -1))
                    TraitBits.Set(present.AsSpan(c * holds, holds), info.TypeSlot);
            }
            for (var v = 0; v < views; v++)
            {
                var (kind, scope, at) = _views[v];
                sources[(c * views) + v] = kind switch
                {
                    WhileScope.ScopeKind.Self or WhileScope.ScopeKind.Type => c, // a type's own: itself
                    WhileScope.ScopeKind.Named => entries.IndexOf((scope!, at)), // !: a named scope names its template
                    _ => chain
                        .AsValueEnumerable()
                        .Where(e => e.Section == scope)
                        .Select(e => entries.IndexOf(e))
                        .FirstOrDefault(-1),
                };
            }
            // Decision 332: its own block's lines, every unit below adding them; its section's block's
            // apart, added once in a chain (decision 285's rule, two levels of one section in it).
            var sums = lines.AsSpan(c * stats, stats);
            foreach (var modifier in ModifiersOf(_data.SharedOf(section, index)))
                sums[modifier.Stat.Stat.Index] = sums[modifier.Stat.Stat.Index].With(modifier); // a stat's key is its place
            sectionOf[c] = sections.IndexOf(section);
            if (sectionOf[c] < 0)
            {
                sectionOf[c] = sections.Count;
                sections.Add(section);
                var block = new StatMods[stats];
                foreach (var modifier in ModifiersOf(_data.SharedBlockOf(section)))
                    block[modifier.Stat.Stat.Index] = block[modifier.Stat.Stat.Index].With(modifier);
                sectionLines.AddRange(block);
            }
            _templates[_prefabs[section][index]].AsSpan(0, own).CopyTo(prefabs.AsSpan(c * own, own));
        }
        var typeCount = Whiles.TypeCount;
        var carried = new ulong[Bits.NamedCount * holds];
        var steps = new ConditionStep[]?[typeCount];
        var granted = new ulong[typeCount * own];
        var slotMods = new (int Stat, StatMods Mods)[typeCount][];
        foreach (var info in Whiles.Written.AsValueEnumerable().Concat(Whiles.Shared))
        {
            steps[info.TypeSlot] = info.TypeSteps;
            info.Granted.AsSpan().CopyTo(granted.AsSpan(info.TypeSlot * own, own));
            slotMods[info.TypeSlot] = [.. info.Grants.AsValueEnumerable().Select(g => (StatIndex(g.Stat), g.Mods))];
            if (info.TypeSteps is not null && info.Writer.Section == typeof(TraitEntry))
                TraitBits.Set(carried.AsSpan(info.Writer.Index * holds, holds), info.TypeSlot);
        }
        (int Stat, StatMods Mods)[][] traitMods =
        [
            .. TraitGrants
                .AsValueEnumerable()
                .Select(g => g.AsValueEnumerable().Select(m => (StatIndex(m.Stat), m.Mods)).ToArray()),
        ];
        // Decision 332: every stat a type's traits, lines or grants touch, in the stats' order (D2).
        var touched = new SortedSet<int>();
        for (var c = 0; c < count; c++)
        {
            var (section, index) = entries[c];
            if (_data.TypeSharedOf(section, index) is { } held)
            {
                foreach (var trait in held.Static.AsValueEnumerable().Concat(held.Gainable))
                {
                    foreach (var (stat, _) in traitMods[trait])
                        touched.Add(stat);
                }
            }
            for (var stat = 0; stat < stats; stat++)
            {
                if (lines[(c * stats) + stat] != default || sectionLines[(sectionOf[c] * stats) + stat] != default)
                    touched.Add(stat);
            }
        }
        foreach (var mods in slotMods)
        {
            foreach (var (stat, _) in mods ?? [])
                touched.Add(stat);
        }
        // Decision 332: each stat a type may own, and where each companion owns it, held from load
        // or by a trait gained in play: from there up, its lines act on the type.
        var ownable = OwnableStats(_data);
        var owned = new (int Slot, int Held)[count][];
        for (var c = 0; c < count; c++)
        {
            owned[c] =
            [
                .. _ownStats
                    .AsValueEnumerable()
                    .Where(o => o.Companion == c && o.StatIndex >= 0)
                    .Select(o => (Array.IndexOf(ownable, o.StatIndex), o.Held)),
            ];
        }
        PassedStats = [.. touched.AsValueEnumerable().Select(stat => _keys[typeof(StatData)][stat])];
        OwnableKeys = [.. ownable.AsValueEnumerable().Select(stat => _keys[typeof(StatData)][stat])];
        return new TypeWhiles.Data(
            [.. companions],
            chains,
            named,
            NamedReach,
            present,
            carried,
            steps,
            granted,
            sources,
            views,
            lines,
            [.. sectionLines],
            sectionOf,
            traitMods,
            slotMods,
            prefabs,
            stats,
            own,
            holds,
            ownable,
            owned
        );
    }

    // Decisions 238, 255 and 268: each companion's static view, its chain and averages, and where a
    // chunk finds each view the data's conditions read; each companion's View written with its
    // static view, no flip.
    private TemplateViews.Data BuildViews(World world)
    {
        var words = Bits.Template.Words;
        var companions = new List<Entity>();
        var entries = new List<(Type Section, int Index)>();
        foreach (var table in _data.Tables) // D2: the data's order
        {
            if (!HasCompanions(table))
                continue;
            for (var i = 0; i < table.Keys.Count; i++)
            {
                companions.Add(_companions[table.Shape.Type][i]);
                entries.Add((table.Shape.Type, i));
            }
        }
        var statics = new ulong[companions.Count * words];
        var chains = new int[companions.Count][];
        var averages = new (Entity, ulong[][])[companions.Count][];
        var initial = new ulong[Companions.View.Words]; // a companion's View at build: its static view, no flip
        for (var c = 0; c < companions.Count; c++)
        {
            var (section, index) = entries[c];
            _templates[_prefabs[section][index]].AsSpan().CopyTo(statics.AsSpan(c * words, words));
            // Decision 268: the view it starts with, for any reader before the first tick: no live
            // trait yet, no average's zone (decision 239).
            statics.AsSpan(c * words, words).CopyTo(initial);
            world.SetWords(companions[c], Companions.View, initial);
            chains[c] = [.. Chain(_data, section, index).AsValueEnumerable().Select(e => entries.IndexOf(e))];
            averages[c] =
            [
                .. Averages
                    .AsValueEnumerable()
                    .Where(a => a.Companion == companions[c])
                    .Select(a => (GaugeInfos[a.Gauge].Gauge, GaugeInfos[a.Gauge].ZoneMasks)),
            ];
        }
        var reach = new ulong[Bits.NamedCount][];
        for (var t = 0; t < reach.Length; t++)
        {
            reach[t] = new ulong[words];
            Reach(t, reach[t]);
        }
        // Decision 255: a chunk reads `type`'s view and a relative scope's up their relationship;
        // a named scope is one companion for every chunk, read at its place (decision 267).
        var sources = _views
            .AsValueEnumerable()
            .Select(view =>
                view.Kind switch
                {
                    WhileScope.ScopeKind.Type => new TemplateViews.Source(Companions.Type, -1),
                    WhileScope.ScopeKind.Named => new TemplateViews.Source(
                        null,
                        _companions.ContainsKey(view.Section!) // !: a named scope names its section
                            ? entries.IndexOf((view.Section!, view.Index))
                            : -1
                    ),
                    _ => new TemplateViews.Source(Companions.Scope(view.Section!), -1), // !: a relative scope names its section
                }
            )
            .ToArray();
        // Decision 288: each companion's own stats' zones.
        var ownZones = new (Entity, ulong[][])[companions.Count][];
        for (var c = 0; c < companions.Count; c++)
        {
            ownZones[c] =
            [
                .. _ownStats
                    .AsValueEnumerable()
                    .Where(o => o.Companion == c && o.Gauge >= 0)
                    .Select(o => (GaugeInfos[o.Gauge].Gauge, GaugeInfos[o.Gauge].ZoneMasks)),
            ];
        }
        return new TemplateViews.Data(
            _views.Count,
            words,
            [.. companions],
            statics,
            chains,
            averages,
            reach,
            sources,
            Companions.View,
            Companions.Live,
            ownZones,
            Companions.Thresholds
        );
    }

    /// <summary>
    /// A template's average of a gauge's stat (decisions 310 and 313 to 315): the companion holding
    /// it, the gauge's place among <see cref="GaugeInfos"/>, the entry it's of, and how it counts:
    /// every unit below it once, or each template directly below it once (the default).
    /// </summary>
    internal sealed record AverageInfo(Entity Companion, int Gauge, Type Section, int Index, bool ByUnits = false)
    {
        /// <summary>True when a line of it is held from load: it always averages, <see cref="ByUnits"/> its way.</summary>
        public bool Static { get; init; } = true;

        /// <summary>Its lines gained in play (decisions 317 and 328), in their order, its template's own level's first.</summary>
        public AverageHold[] Holds { get; init; } = [];

        /// <summary>True when how it counts follows a line gained in play on its own level, none held there from load (decision 315).</summary>
        public bool Dynamic { get; init; }
    }

    /// <summary>
    /// A line of an average gained in play (decisions 317 and 328): held while the companion of
    /// the level writing it holds the named trait <see cref="Trait"/> carrying it, or while the
    /// <c>while</c> at type bit <see cref="Slot"/> holds there (-1 for the other); <see cref="Own"/>
    /// on the template's own level, whose line says how it counts (<see cref="Units"/>, decision 315).
    /// </summary>
    internal readonly record struct AverageHold(Entity Companion, int Trait, int Slot, bool Own, bool Units);

    /// <summary>
    /// Every template's average, deepest templates first so each is taken after those it's made
    /// of, then in the data's order (D2).
    /// </summary>
    public IReadOnlyList<AverageInfo> Averages { get; private set; } = [];

    /// <summary>
    /// How the threshold pass sums the watched averages by unit type (decision 258): its gauge
    /// queries grouped by <see cref="Companions.Type"/>, a chunk's group its units' type's
    /// companion, whose slot its values are added into; after the gauge's barrier, each average
    /// adds up the slots of the types below its template. Built with the sim, no state.
    /// </summary>
    /// <param name="Slots">Each companion's slot, as a unit type: every companion, in the data's order.</param>
    /// <param name="Feeding">By gauge and slot: the type's units count in an average of the gauge.</param>
    /// <param name="Rollup">By place in <see cref="Averages"/>: the slots of the types whose chain holds its template, for one counting every unit.</param>
    /// <param name="Own">By place in <see cref="Averages"/>: its template's own slot, its own units (a unit type's), one of what it averages.</param>
    /// <param name="Children">By place in <see cref="Averages"/>: the averages of the same gauge of the templates directly below it, taken before it (decision 313).</param>
    /// <param name="OwnChildren">By place in <see cref="Averages"/>: the companions (by their place in data order) of the templates directly below it holding the stat as their own, each one part (decision 335).</param>
    internal sealed record AverageTypes(
        IReadOnlyDictionary<Entity, int> Slots,
        bool[][] Feeding,
        int[][] Rollup,
        int[] Own,
        int[][] Children,
        int[][]? OwnChildren = null
    );

    /// <summary>How the threshold pass sums the watched averages; null when none is watched.</summary>
    public AverageTypes? Types { get; private set; }

    // The traits a unit can gain in play, so held on any prefab: grants', effects' (decision 348)
    // and zones', with what they include.
    private ulong[] Grantable()
    {
        var grantable = new ulong[Bits.Own.Words];
        foreach (var info in Whiles.Written)
        {
            for (var w = 0; w < grantable.Length; w++)
                grantable[w] |= info.Granted[w];
        }
        foreach (var trait in _data.AddedInPlay())
            TraitBits.Set(grantable, trait);
        foreach (var gauge in GaugeInfos)
        {
            foreach (var mask in gauge.ZoneMasks)
            {
                for (var w = 0; w < grantable.Length; w++)
                    grantable[w] |= mask[w];
            }
        }
        return grantable;
    }

    // Decisions 310 and 313 to 315: each template's averages as the data declares them, of a stat
    // with zones (decision 330), deepest templates first; each starts with no zone on its
    // companion (decision 239).
    private void DeclareAverages(World world)
    {
        var averages = new List<(AverageInfo Info, int Depth, int Order)>();
        var gauges = _data.Gauges;
        foreach (var table in _data.Tables) // D2: the data's order
        {
            if (!HasCompanions(table))
                continue;
            for (var i = 0; i < table.Keys.Count; i++)
            {
                foreach (var entry in _data.AverageEntriesOf(table.Shape.Type, i))
                {
                    var gauge = -1;
                    for (var g = 0; g < gauges.Length && gauge < 0; g++)
                    {
                        if (gauges[g].Index == entry.Stat)
                            gauge = g;
                    }
                    if (gauge < 0)
                        continue; // a stat with no zones: left out at load (decision 330)
                    var info = new AverageInfo(
                        Companion(table.Shape.Type, i),
                        gauge,
                        table.Shape.Type,
                        i,
                        entry.By == AverageBy.Units
                    )
                    {
                        Static = entry.Static,
                        Holds =
                        [
                            .. entry
                                .Sources.AsValueEnumerable()
                                .Where(static s => !s.Static)
                                .Select(s => new AverageHold(
                                    Companion(s.Level.Section, s.Level.Index),
                                    s.Trait,
                                    s.Rule is { } rule ? TypeSlotOf(rule) : -1,
                                    s.Own,
                                    s.By == AverageBy.Units
                                )),
                        ],
                        Dynamic =
                            !entry.Sources.AsValueEnumerable().Any(static s => s.Own && s.Static)
                            && entry.Sources.AsValueEnumerable().Any(static s => s.Own && !s.Static),
                    };
                    averages.Add((info, Chain(_data, table.Shape.Type, i).Count, averages.Count));
                }
            }
        }
        // D5: deepest first, then the data's order among templates as deep.
        averages.Sort(static (a, b) => a.Depth != b.Depth ? b.Depth.CompareTo(a.Depth) : a.Order.CompareTo(b.Order));
        var ordered = averages.AsValueEnumerable().Select(static a => a.Info).ToArray();
        foreach (var average in ordered)
            world.Set(average.Companion, GaugeInfos[average.Gauge].Gauge, TemplateAverage.Empty);
        Averages = ordered;
        Types = ordered.Length == 0 ? null : TypesOf(ordered);
    }

    // A `while`'s type bit, by its rule: a written one's or a `shared` one's.
    private int TypeSlotOf(WhileRule rule)
    {
        foreach (var info in Whiles.Written.AsValueEnumerable().Concat(Whiles.Shared))
        {
            if (ReferenceEquals(info.Rule, rule))
                return info.TypeSlot;
        }
        throw new InvalidOperationException(
            "A `while` an average's line comes from isn't numbered: number the `while`s first."
        );
    }

    // Decision 258: a slot per companion, each a unit type; an average rolls up the types whose
    // chain holds its template, and a type feeds a gauge when one of the gauge's averages rolls it up.
    private AverageTypes TypesOf(AverageInfo[] averages)
    {
        var slots = new Dictionary<Entity, int>();
        var chains = new List<List<(Type Section, int Index)>>();
        foreach (var table in _data.Tables) // D2: the data's order
        {
            if (!HasCompanions(table))
                continue;
            for (var i = 0; i < table.Keys.Count; i++)
            {
                slots.Add(_companions[table.Shape.Type][i], chains.Count);
                chains.Add(Chain(_data, table.Shape.Type, i));
            }
        }
        var rollup = new int[averages.Length][];
        var own = new int[averages.Length];
        var children = new int[averages.Length][];
        var feeding = new bool[GaugeInfos.Count][];
        for (var g = 0; g < feeding.Length; g++)
            feeding[g] = new bool[chains.Count];
        for (var a = 0; a < averages.Length; a++)
        {
            var template = (averages[a].Section, averages[a].Index);
            rollup[a] = [.. ValueEnumerable.Range(0, chains.Count).Where(t => chains[t].Contains(template))];
            foreach (var slot in rollup[a])
                feeding[averages[a].Gauge][slot] = true;
        }
        // Decision 313: what each average is made of, its own units and the templates directly below.
        for (var a = 0; a < averages.Length; a++)
        {
            var (gauge, section, index) = (averages[a].Gauge, averages[a].Section, averages[a].Index);
            own[a] = slots[averages[a].Companion];
            children[a] =
            [
                .. ValueEnumerable
                    .Range(0, averages.Length)
                    .Where(c =>
                        averages[c].Gauge == gauge
                        && _data.TryBase(averages[c].Section, averages[c].Index, out var above)
                        && above == (section, index)
                    ),
            ];
        }
        // Decision 335: the templates directly below holding the stat as their own, each a part.
        var (_, entries) = CompanionsInOrder();
        var ownChildren = new int[averages.Length][];
        for (var a = 0; a < averages.Length; a++)
        {
            var (stat, section, index) = (GaugeInfos[averages[a].Gauge].Stat, averages[a].Section, averages[a].Index);
            ownChildren[a] =
            [
                .. _ownStats
                    .AsValueEnumerable()
                    .Where(o =>
                        o.Stat == stat
                        && _data.TryBase(entries[o.Companion].Section, entries[o.Companion].Index, out var above)
                        && above == (section, index)
                    )
                    .Select(static o => o.Companion),
            ];
        }
        return new AverageTypes(slots, feeding, rollup, own, children, ownChildren);
    }

    /// <summary>
    /// What a gauge is in the sim (decisions 159 and 286): its entity, the target of its
    /// <see cref="GaugeZone"/> pairs; its stat's key entity, its trait's own; each zone's lower bound and the
    /// margin, in sim units: its ordered thresholds (decision 198); the number in
    /// <see cref="Whiles"/> of the <c>while</c> each zone is lowered into, which holds its grants;
    /// and each zone's trait's bit in <see cref="TraitBits.Own"/> (decision 209), none in a bare
    /// world, where nothing reads them.
    /// </summary>
    internal sealed record GaugeInfo(Entity Gauge, Entity Stat, int[] Bounds, int Margin, int[] Whiles)
    {
        /// <summary>Each zone's trait's bit, by zone; empty when no bits are kept.</summary>
        public int[] ZoneTraits { get; init; } = [];

        /// <summary>
        /// Each zone's trait's bit with those of every trait it includes, by zone, as
        /// <see cref="TraitBits.Own"/>'s words; none in a bare world, where a zone is its trait alone.
        /// </summary>
        public ulong[][] ZoneMasks { get; init; } = [];

        /// <summary>
        /// The trait whose bit in <see cref="TraitBits.Own"/> says a unit holds the stat, a linked
        /// one's (decision 305): a unit without it is in no zone. -1 for a stat held as long as the unit.
        /// </summary>
        public int Held { get; init; } = -1;
    }

    /// <summary>
    /// A linked stat (decision 305): one a named trait gained in play declares, held while the
    /// trait's bit is on. Its key's entity and place among the stats' keys, the trait, and its bit
    /// in <see cref="TraitBits.Started"/>.
    /// </summary>
    internal sealed record LinkedStat(Entity Stat, int Key, int Trait, int Slot);

    /// <summary>Every linked stat of the data (decision 305), by its bit in <see cref="TraitBits.Started"/>.</summary>
    public IReadOnlyList<LinkedStat> Linked { get; private set; } = [];

    /// <summary>The trait whose bit says a unit holds <paramref name="stat"/>, a linked stat's (decision 305); -1 for another stat.</summary>
    internal int HeldBy(Entity stat)
    {
        foreach (var linked in Linked)
        {
            if (linked.Stat == stat)
                return linked.Trait;
        }
        return -1;
    }

    /// <summary>Each linked stat's start on each prefab whose units can gain it (decision 279), for the <c>while</c> service.</summary>
    internal IReadOnlyDictionary<(Entity Prefab, Entity Stat), int> Starts => _starts;

    // Decision 305: each stat a named trait a `while` grants declares, in the traits' order, then the keys'.
    private static List<(int Trait, int Key)> LinkedOf(GameData data)
    {
        var linked = new List<(int, int)>();
        foreach (var trait in data.LinkedTraits())
        {
            foreach (var key in data.DeclaredStats(trait))
                linked.Add((trait, key));
        }
        return linked;
    }

    /// <summary>
    /// Every <c>while</c> of the data, numbered (decision 199): each gauge's zones first, their
    /// grants its trait's modifiers summed per stat, includes expanded; then every <c>while</c> the data writes, in the
    /// blocks' order (decision 216).
    /// </summary>
    public WhileRegistry Whiles { get; } = new();

    /// <summary>
    /// The modifiers on <paramref name="stat"/> of <paramref name="prefab"/> and every prefab above it,
    /// summed (decision 153): three lookups for a unit type, its faction and its family.
    /// </summary>
    internal StatMods ChainMods(Entity prefab, Entity stat)
    {
        var sum = default(StatMods);
        for (var at = prefab; !at.IsNone; at = _bases.GetValueOrDefault(at))
            sum += _ownMods.GetValueOrDefault((at, stat));
        return sum;
    }

    /// <summary>The data's gauges, in its order: what Loum's threshold pass runs (decisions 159 and 286).</summary>
    public IReadOnlyList<GaugeInfo> GaugeInfos => _gauges ?? [];

    // Every gauge's entity first, before any prefab with a stat is baked: a prefab's per-unit
    // components are fixed once one derives from it (decision 45), so its zones go on as it's baked.
    // A gauge is a named trait's stat with zones (decisions 286 and 304): its entity is a plain one,
    // the target of its zone pairs.
    private GaugeInfo[] Gauges(World world)
    {
        var gauges = new GaugeInfo[_data.Gauges.Length];
        for (var i = 0; i < gauges.Length; i++)
        {
            var zones = _data.GaugeZones(i);
            var stat = _data.GaugeStat(i);
            var bounds = new int[zones.Length];
            for (var zone = 0; zone < bounds.Length; zone++)
                bounds[zone] = (int)zones[zone].Value; // a stat's number ×100, within ±Limits.Bound: an int
            // Each zone lowered into the `while` holding its trait (decision 198).
            var whiles = new int[bounds.Length];
            var traits = new int[bounds.Length];
            var masks = new ulong[bounds.Length][];
            for (var zone = 0; zone < bounds.Length; zone++)
            {
                var trait = _data.ZoneTrait(i, zone).Index;
                whiles[zone] = Whiles.AddZone(i, zone);
                traits[zone] = trait;
                masks[zone] = new ulong[Bits.Own.Words];
                Reach(trait, masks[zone]); // its trait and what it includes (decision 209)
            }
            var path = KeyPath(StatData.Trait.Key, _data.KeyNames(StatData.Trait)[stat.Index]);
            gauges[i] = new GaugeInfo(
                world.CreateEntity(path.Length == 0 ? "" : $"{path}::gauge"),
                _keys[typeof(StatData)][stat.Index],
                bounds,
                (int)_data.GaugeMargin(i),
                whiles
            )
            {
                ZoneTraits = traits,
                ZoneMasks = masks,
                Held = HeldBy(_keys[typeof(StatData)][stat.Index]),
            };
        }

        return gauges;
    }

    /// <summary>A gauge's entity (decisions 286 and 304), the target of its <see cref="GaugeZone"/> pairs, by its stat.</summary>
    /// <exception cref="InvalidOperationException">The key comes from another load of the data.</exception>
    /// <exception cref="ArgumentException">The stat has no zones: it's no gauge.</exception>
    public Entity GaugeOf(TraitKey<StatData> stat)
    {
        var gauge = _data.GaugeOf(stat);
        return gauge >= 0
            ? GaugeInfos[gauge].Gauge
            : throw new ArgumentException(
                $"`{_data.Key(stat)}` has no zones: it's no gauge; pass one of the data's Gauges.",
                nameof(stat)
            );
    }

    /// <summary>
    /// A template's traits in play (decision 243), as a unit's are listed: its entry's tree
    /// (decision 166), then each live trait its companion holds, then each watched average's zone
    /// with the average and its units (decisions 197, 239 and 247), the template's own; null when
    /// <paramref name="section"/> and <paramref name="key"/> name no entry with a companion.
    /// </summary>
    public IReadOnlyList<TraitLine>? TemplateTraitsOf(World world, string section, string key)
    {
        var table = _data.Tables.AsValueEnumerable().FirstOrDefault(t => t.Shape.Key == section);
        if (table is null || !HasCompanions(table) || !table.TryIndex(key, out var index))
            return null;
        var lines = new List<TraitLine>(_data.TraitTree(table.Shape.Type, index));
        var companion = _companions[table.Shape.Type][index];
        // What it gained in play, its blocks' own in its tree already: what its `while`s grant
        // (decision 287), then what effects gave it (decision 348), then anything else live.
        var live = new ulong[Companions.Live.Words];
        world.GetWords(companion, Companions.Live, live);
        var effects = new ulong[Companions.Effects.Words];
        world.GetWords(companion, Companions.Effects, effects);
        var granted = TypeGrants(world, table.Shape.Type, index, lines, mine: true);
        var held = _data.TypeSharedOf(table.Shape.Type, index)?.Static;
        var stacked = new List<(int Line, int Trait, int Stacks)>();
        for (var t = TraitBits.Next(live, 0); t >= 0; t = TraitBits.Next(live, t + 1))
        {
            if (TraitBits.Test(effects, t))
                AddEffectLine(world, companion, t, "", lines, stacked); // decision 350: its stacks, whatever else holds it
            else if (!granted.Contains(t) && held?.Contains(t) != true)
                lines.Add(_data.GrantedLine(t, ["live"]));
        }
        // Decision 353: the stacks of the levels above count on it too, unlisted here.
        foreach (var level in Chain(_data, table.Shape.Type, index).AsValueEnumerable().Skip(1))
        {
            if (!_companions.ContainsKey(level.Section))
                continue;
            var above = _companions[level.Section][level.Index];
            world.GetWords(above, Companions.Effects, effects);
            for (var t = TraitBits.Next(effects, 0); t >= 0; t = TraitBits.Next(effects, t + 1))
                stacked.Add((-1, t, StacksOf(world, above, t)));
        }
        Capped(lines, stacked);
        foreach (var average in Averages)
        {
            if (average.Companion != companion)
                continue;
            var at = world.Get<TemplateAverage>(companion, GaugeInfos[average.Gauge].Gauge);
            lines.Add(_data.AverageLine(average.Gauge, at.Zone.Index, at.Value, at.Count));
        }
        // Decision 334: its own stats, each as read with its zone; one gained in play while held.
        foreach (var own in _ownStats)
        {
            if (_ownCompanions[own.Companion] != companion)
                continue;
            var holding = own.Held < 0 || TraitBits.Test(live, own.Held);
            var zone =
                holding && own.Gauge >= 0 ? world.Get<GaugeZone>(companion, GaugeInfos[own.Gauge].Gauge).Index : -1;
            lines.Add(
                _data.OwnStatLine(
                    StatName(own.Stat),
                    own.Gauge,
                    zone,
                    holding ? world.GetStat(companion, own.Stat).Value : null
                )
            );
        }
        return lines;
    }

    // A stat's name as the data writes it: `happiness.value` for a named trait's, `moods.joy` for a game trait's.
    private string StatName(Entity stat)
    {
        var (shape, at) = FindStat(stat);
        return shape == StatData.Trait ? _data.KeyNames(shape)[at] : $"{shape.Key}.{_data.KeyNames(shape)[at]}";
    }

    // A stat's keyed trait and its place among that trait's keys.
    private (TraitShape Shape, int Index) FindStat(Entity stat)
    {
        foreach (var shape in _data.TraitShapes)
        {
            if (!_keys.TryGetValue(shape.Type, out var keys))
                continue;
            var at = Array.IndexOf(keys, stat);
            if (at >= 0)
                return (shape, at);
        }
        throw new ArgumentException("Not a stat of this data.", nameof(stat));
    }

    /// <summary>
    /// A unit's traits (decision 178): its entry's tree (decision 166), then what each <c>while</c>
    /// holding on it gives, by number (decision 199): each zone it's in (decision 180), its source
    /// the zone; then each written <c>while</c> holding (decision 214), its grants' traits and
    /// modifiers, their source its condition and the block writing it.
    /// </summary>
    /// <exception cref="ArgumentException">The entity isn't alive, or is neither an entry's prefab nor spawned from one.</exception>
    public IReadOnlyList<TraitLine> TraitsOf(World world, Entity entity)
    {
        if (!TryEntryOf(world, entity, out var entry))
        {
            throw new ArgumentException(
                "The entity is neither an entry's prefab nor spawned from one in this sim: take a unit from a query or an event.",
                nameof(entity)
            );
        }
        var lines = new List<TraitLine>(_data.TraitTree(entry.Section, entry.Index));
        // A zone's `while` holds while the unit is in it: each gauge's zone index says which
        // (decision 198), read once a gauge.
        for (var g = 0; g < GaugeInfos.Count; g++)
        {
            var gauge = GaugeInfos[g];
            if (!world.Has<GaugeZone>(entity, gauge.Gauge))
                continue; // a unit without the gauge's stat has no zone of it
            var zone = world.Get<GaugeZone>(entity, gauge.Gauge).Index;
            if (zone < 0)
                continue; // none before its first tick (decision 161)
            var held = Whiles.All[gauge.Whiles[zone]];
            lines.Add(_data.ZoneLine(held.Gauge, held.Zone));
        }
        // Each written `while` holding on it (decisions 214 and 216), by its bit: a prefab holds none.
        // What its grant blocks write themselves, then each trait granted once with every `while`
        // granting it (decision 219); one its template has is in its tree already.
        var holds = new ulong[Bits.Holds.Words];
        world.GetWords(entity, Bits.Holds, holds);
        var template = new ulong[Bits.Template.Words];
        world.GetWords(entity, Bits.Template, template);
        var granted = new SortedDictionary<int, List<string>>(); // D2: in the traits' order
        for (var slot = TraitBits.Next(holds, 0); slot >= 0; slot = TraitBits.Next(holds, slot + 1))
        {
            var info = Whiles.Written[slot];
            var source = _data.WhileSource(info.Rule!, info.Writer.Section!, info.Writer.Index); // !: a written one has both
            lines.AddRange(_data.GrantLines(info.Rule!, source));
            foreach (var trait in GameData.GrantedTraits(info.Rule!))
            {
                if (TraitBits.Test(template, trait))
                    continue;
                if (!granted.TryGetValue(trait, out var sources))
                    granted.Add(trait, sources = []);
                sources.Add(source);
            }
        }
        foreach (var (trait, sources) in granted)
            lines.Add(_data.GrantedLine(trait, sources));
        // Decision 511: what its components grant it, each trait once with every component granting it; one its
        // template has is in its tree already.
        if (Held is { Grants.Length: > 0 } heldData)
        {
            var tags = new ulong[world.TagWords?.Words ?? 0];
            if (world.TagWords is { } words && world.HasWords(entity, words))
                world.GetWords(entity, words, tags);
            var byComponents = new SortedDictionary<int, List<string>>(); // D2: in the traits' order
            foreach (var (granter, tagBit, trait, name) in heldData.Grants)
            {
                var holding = tagBit >= 0 ? TraitBits.Test(tags, tagBit) : world.HasId(entity, granter);
                if (!holding || TraitBits.Test(template, trait))
                    continue;
                if (!byComponents.TryGetValue(trait, out var sources))
                    byComponents.Add(trait, sources = []);
                sources.Add($"granted by {name}");
            }
            foreach (var (trait, sources) in byComponents)
                lines.Add(_data.GrantedLine(trait, sources));
        }
        // Decision 348: what effects gave it, until an effect takes it, with its stacks (decision 350).
        var effects = new ulong[Bits.Effects.Words];
        world.GetWords(entity, Bits.Effects, effects);
        var stacked = new List<(int Line, int Trait, int Stacks)>();
        for (var t = TraitBits.Next(effects, 0); t >= 0; t = TraitBits.Next(effects, t + 1))
            AddEffectLine(world, entity, t, "", lines, stacked);
        // Decisions 272 and 288: what its types gained in play through `shared`, as theirs.
        foreach (var level in Chain(_data, entry.Section, entry.Index))
        {
            if (!_companions.ContainsKey(level.Section))
                continue;
            TypeGrants(world, level.Section, level.Index, lines, mine: false);
            var companion = _companions[level.Section][level.Index];
            var holder = $", held by {_data.KeyAt(level.Section, level.Index)} ({_data.Shape(level.Section).Key})";
            world.GetWords(companion, Companions.Effects, effects);
            for (var t = TraitBits.Next(effects, 0); t >= 0; t = TraitBits.Next(effects, t + 1))
                AddEffectLine(world, companion, t, holder, lines, stacked);
        }
        Capped(lines, stacked);
        return lines;
    }

    // A trait effects gave an entity (decision 348): `famine_scar ×3`, its sources each with what it
    // gave (decision 350), `on_enter_starving ×3`; `effect` when it holds no stack, `held` saying
    // whose when it's a type's above the reader. Noted in `stacked` for its cap (Capped).
    private void AddEffectLine(
        World world,
        Entity entity,
        int trait,
        string held,
        List<TraitLine> lines,
        List<(int Line, int Trait, int Stacks)> stacked
    )
    {
        var sources = new List<string>();
        var total = 0;
        var of = Hooks?.SourcesOf[trait] ?? [];
        for (var i = 0; i < of.Length; i++)
        {
            if (!world.Has<Stacks>(entity, of[i]))
                continue;
            var count = world.Get<Stacks>(entity, of[i]).Count;
            total += count;
            sources.Add($"{Hooks!.SourceHooks[trait][i]} ×{count}"); // !: a source comes with the hooks
        }
        var source = sources.Count == 0 ? $"effect{held}" : $"{string.Join(", ", sources)}{held}";
        var line =
            trait >= Bits.FirstLine
                ? _data.ModifierLine(_modifierLines[trait - Bits.FirstLine], [source]) // decision 356
                : _data.GrantedLine(trait, [source]);
        stacked.Add((lines.Count, trait, total));
        lines.Add(total > 1 ? line with { Text = $"{line.Text} ×{total}" } : line);
    }

    // What every source gave an entity of a trait, summed (decision 350).
    private int StacksOf(World world, Entity entity, int trait)
    {
        var total = 0;
        foreach (var source in Hooks?.SourcesOf[trait] ?? [])
            total += world.Has<Stacks>(entity, source) ? world.Get<Stacks>(entity, source).Count : 0;
        return total;
    }

    // Decisions 353 and 354: a trait whose stacks counting on the entity reach its cap says so on
    // each of its lines, `famine_scar ×4 (at most 5)`: the stacks kept may be more than count. Its
    // whole passes the cap only then, one other source at most counting with them. A line of -1 is
    // a level's above the reader, counted but not listed.
    private void Capped(List<TraitLine> lines, List<(int Line, int Trait, int Stacks)> stacked)
    {
        if (Hooks is not { } hooks)
            return;
        foreach (var (line, trait, _) in stacked)
        {
            if (line < 0)
                continue;
            var cap = hooks.Caps[trait];
            var stacks = 0;
            foreach (var other in stacked)
                stacks += other.Trait == trait ? other.Stacks : 0;
            if (cap > 0 && stacks >= cap)
                lines[line] = lines[line] with { Text = $"{lines[line].Text} (at most {cap})" };
        }
    }

    // The lines a type's holding `while`s grant (decision 287), each with its condition and the
    // block writing it, `held by orc (factions)` when they're a type's above the reader; the traits
    // they grant, each once with every source.
    private SortedSet<int> TypeGrants(World world, Type section, int index, List<TraitLine> lines, bool mine)
    {
        var holds = new ulong[Companions.Holds.Words];
        world.GetWords(_companions[section][index], Companions.Holds, holds);
        var holder = mine ? "" : $", held by {_data.KeyAt(section, index)} ({_data.Shape(section).Key})";
        var granted = new SortedDictionary<int, List<string>>(); // D2: in the traits' order
        for (var slot = TraitBits.Next(holds, 0); slot >= 0; slot = TraitBits.Next(holds, slot + 1))
        {
            var info = slot < Whiles.Written.Count ? Whiles.Written[slot] : Whiles.Shared[slot - Whiles.Written.Count];
            var rule = info.Rule!; // !: a type's bit is a written or a `shared` `while`'s, each with its rule
            var source = $"{_data.WhileSource(rule, info.Writer.Section!, info.Writer.Index)}{holder}"; // !: and its writer
            lines.AddRange(_data.GrantLines(rule, source));
            foreach (var trait in GameData.GrantedTraits(rule))
            {
                if (!granted.TryGetValue(trait, out var sources))
                    granted.Add(trait, sources = []);
                sources.Add(source);
            }
        }
        foreach (var (trait, sources) in granted)
            lines.Add(_data.GrantedLine(trait, sources));
        return [.. granted.Keys];
    }

    // Modifiers summed per stat, in the order each stat first comes.
    private (Entity Stat, StatMods Mods)[] Sums(IEnumerable<ModifierData> modifiers)
    {
        var sums = new List<(Entity Stat, StatMods Mods)>();
        foreach (var modifier in modifiers)
            Add(sums, modifier);
        return [.. sums];
    }

    // The modifiers a block writes (decision 318), in the order written; none for no block.
    private static List<ModifierData> ModifiersOf(TraitsData? traits)
    {
        var modifiers = new List<ModifierData>();
        foreach (var (modifier, _, _) in traits?.LinesOf<ModifierData>() ?? [])
            modifiers.Add(modifier);
        return modifiers;
    }

    /// <summary>
    /// Each named trait's own modifiers, its includes' not with them (they have bits of their own),
    /// summed per stat, by trait bit (decision 219): what a trait held in play gives, once.
    /// </summary>
    public IReadOnlyList<(Entity Stat, StatMods Mods)[]> TraitGrants { get; private set; } = [];

    /// <summary>Each named trait with what it includes, <see cref="TraitBits.Own"/>'s words each (decisions 346 and 348).</summary>
    public ulong[] NamedReach { get; private set; } = [];

    /// <summary>The traits effects (decision 348) and components (decision 511) can give a unit, with what they include, <see cref="TraitBits.Own"/>'s words.</summary>
    public ulong[] GivenInPlay { get; private set; } = [];

    private void Add(List<(Entity Stat, StatMods Mods)> sums, in ModifierData modifier)
    {
        var stat = _keys[typeof(StatData)][modifier.Stat.Stat.Index]; // a loaded modifier's stat is resolved
        var at = sums.FindIndex(s => s.Stat == stat);
        if (at < 0)
            sums.Add((stat, default(StatMods).With(modifier)));
        else
            sums[at] = (stat, sums[at].Mods.With(modifier));
    }

    // Every `while` the data writes, numbered after the zones' in the blocks' order (decision 216):
    // its condition compiled, what carries it first; its grants to the subject itself, as sums and
    // as trait bits. Grants to another receiver wait for templates (c1d).
    private void NumberWhiles()
    {
        // Decision 331: a named trait's `while`s also run on each type holding it through `shared`.
        var typeHeld = new SortedSet<int>(); // D2: in the traits' order
        foreach (var table in _data.Tables)
        {
            for (var i = 0; i < table.Keys.Count; i++)
            {
                if (_data.TypeSharedOf(table.Shape.Type, i) is not { } held)
                    continue;
                typeHeld.UnionWith(held.Static);
                typeHeld.UnionWith(held.Gainable);
            }
        }
        foreach (var (section, index, own) in _data.WrittenBlocks())
        {
            var carrier = Carrier(section, index);
            var onTypes = section == typeof(TraitEntry) && typeHeld.Contains(index);
            foreach (var rule in own.Whiles)
            {
                var self = rule
                    .Grants.AsValueEnumerable()
                    .Where(static g => g.Receiver.Kind == WhileScope.ScopeKind.Self)
                    .Select(static g => g.Traits)
                    .ToArray();
                var granted = new ulong[TraitBits.WordsFor(Bits.TraitCount)];
                foreach (var block in self)
                {
                    foreach (var (trait, _) in block.Includes)
                        Reach(trait, granted);
                }
                Whiles.AddWritten(
                    // Decision 219: the modifiers its grant blocks write themselves; its traits' come from their bits.
                    new WhileRegistry.WhileInfo(
                        -1,
                        -1,
                        -1,
                        Sums(self.AsValueEnumerable().SelectMany(static b => ModifiersOf(b)).ToArray())
                    )
                    {
                        Steps = Compile(rule, carrier),
                        TypeSteps = onTypes && WhileRule.EvaluatedOnType(rule) ? Compile(rule, null) : null,
                        Granted = granted,
                        Writer = (section, index),
                        Rule = rule,
                    }
                );
            }
        }
    }

    // Decision 287: every `while` a `shared` block writes, numbered after the written ones, its
    // condition compiled for its type, what it grants the type as bits and sums.
    private void NumberSharedWhiles()
    {
        foreach (var (section, index, shared) in _data.SharedBlocks())
        {
            foreach (var rule in shared.Whiles)
            {
                var self = rule
                    .Grants.AsValueEnumerable()
                    .Where(static g => g.Receiver.Kind == WhileScope.ScopeKind.Self)
                    .Select(static g => g.Traits)
                    .ToArray();
                var granted = new ulong[TraitBits.WordsFor(Bits.TraitCount)];
                foreach (var block in self)
                {
                    foreach (var (trait, _) in block.Includes)
                        Reach(trait, granted);
                }
                Whiles.AddShared(
                    new WhileRegistry.WhileInfo(
                        -1,
                        -1,
                        -1,
                        Sums(self.AsValueEnumerable().SelectMany(static b => ModifiersOf(b)).ToArray())
                    )
                    {
                        TypeSteps = WhileRule.EvaluatedOnType(rule) ? Compile(rule, null) : null,
                        Granted = granted,
                        Writer = (section, index),
                        Rule = rule,
                    }
                );
            }
        }
    }

    // A named trait's bit and every trait it includes, through theirs (the load refuses cycles).
    private void Reach(int trait, Span<ulong> bits)
    {
        TraitBits.Set(bits, trait);
        foreach (var (included, _) in _data.OwnTraitsOf(typeof(TraitEntry), trait)?.Includes ?? [])
            Reach(included, bits);
    }

    // A condition as steps (decision 204), behind whether the subject has what carries it: true
    // only while both are. Each `all` and `any` folds its items two at a time (a, b, ALL 2, c, ALL
    // 2), so a list's width costs no depth: only nesting does, which the parser bounds. A threshold
    // is its hidden trait's bit (decision 217). A leaf at a template's scope reads that scope's
    // view (decisions 238 and 247). Null when it reads a threshold at another scope (no user yet,
    // decision 242): such a `while` never holds.
    private ConditionStep[]? Compile(WhileRule rule, int? carrier)
    {
        var parts = new Stack<List<ConditionStep>>();
        foreach (var op in rule.When)
        {
            var scoped = op.IsLeaf && op.Scope is { Kind: not WhileScope.ScopeKind.Self };
            var view = scoped ? View(op.Scope!) : -1; // !: scoped
            switch (op.Code)
            {
                case ConditionCode.Has:
                    parts.Push([Leaf(op.Trait, view)]);
                    break;
                case ConditionCode.Is:
                    var (section, index) = op.Entry;
                    var entry =
                        section is not null && _firstEntry.TryGetValue(section, out var first)
                            ? Bits.EntryBit(first + index)
                            : -1;
                    parts.Push([Leaf(entry, view)]);
                    break;
                case ConditionCode.Zones:
                    var zones = _data.ZoneRange(op.Range);
                    if (zones.Length == 0)
                    {
                        parts.Push([Leaf(-1)]);
                        break;
                    }
                    var leaves = zones
                        .AsValueEnumerable()
                        .Select(trait => new List<ConditionStep> { Leaf(trait, view) })
                        .ToArray();
                    parts.Push(Fold(leaves, StepCode.Any));
                    break;
                case ConditionCode.Not:
                    parts.Peek().Add(new ConditionStep(StepCode.Not, 0));
                    break;
                case ConditionCode.All:
                case ConditionCode.Any:
                    var items = new List<ConditionStep>[op.Count];
                    for (var i = op.Count - 1; i >= 0; i--)
                        items[i] = parts.Pop();
                    parts.Push(Fold(items, op.Code == ConditionCode.All ? StepCode.All : StepCode.Any));
                    break;
                default: // AtLeast, Below: the threshold's hidden trait (decision 217), a template's in its view (decision 336)
                    var at = Key(op) is { } key ? _thresholdKeys.FindIndex(k => k.Key == key) : -1;
                    parts.Push([Leaf(at < 0 ? -1 : Bits.NamedCount + at, view)]);
                    break;
            }
        }
        if (parts.Count != 1)
        {
            throw new InvalidOperationException(
                $"`{rule.Text(_data, design: true)}` doesn't leave one truth: the loader's operations are broken."
            );
        }
        // On a unit, what carries it as its own (decision 331); on a type, what it holds says (TypeWhiles).
        var steps = carrier is not { } carried
            ? parts.Pop()
            : Fold(
                [
                    [carried < 0 ? new ConditionStep(StepCode.False, 0) : new ConditionStep(StepCode.Carrier, carried)],
                    parts.Pop(),
                ],
                StepCode.All
            );
        if (Conditions.Depth([.. steps]) < 0)
        {
            throw new InvalidOperationException(
                $"`{rule.Text(_data, design: true)}` nests more than {Conditions.MaxDepth - 1} conditions deep: write it flatter."
            );
        }

        return [.. steps];
    }

    // Items combined two at a time: the first, then each next followed by `code` 2.
    private static List<ConditionStep> Fold(List<ConditionStep>[] items, StepCode code)
    {
        var steps = items[0];
        for (var i = 1; i < items.Length; i++)
        {
            steps.AddRange(items[i]);
            steps.Add(new ConditionStep(code, 2));
        }

        return steps;
    }

    // A bit of the subject's, or of the template it reaches at `view` (none: -1).
    private static ConditionStep Leaf(int bit, int view = -1) =>
        bit < 0 ? new ConditionStep(StepCode.False, 0)
        : view < 0 ? new ConditionStep(StepCode.Bit, bit)
        : new ConditionStep(StepCode.ScopeBit, bit, view);

    // Decision 238: the scopes the data's conditions read, each a view a chunk reads once; the
    // first time one is met, its place.
    private int View(WhileScope scope)
    {
        var key = (scope.Kind, scope.Section, scope.Index);
        var at = _views.IndexOf(key);
        if (at >= 0)
            return at;
        _views.Add(key);
        return _views.Count - 1;
    }

    /// <summary>The key of every stat the data gives (<c>hunger</c>, <c>sleep</c>), in bake order: what Loum's stat systems iterate.</summary>
    public IReadOnlyList<Entity> StatKeys { get; private set; } = [];

    /// <summary>The prefab of an entry, made (with its base first) and baked the first time it's asked for.</summary>
    private Entity Prefab(World world, TraitBake bake, Type section, int index)
    {
        var prefabs = _prefabs[section];
        if (!prefabs[index].IsNone)
            return prefabs[index];
        // The data has no `is` cycle (reported as an error at load), so this ends.
        var @base = _data.TryBase(section, index, out var at) ? Prefab(world, bake, at.Section, at.Index) : Entity.None;
        var table = _tables[section];
        var prefab = world.CreatePrefab(Name(table.Shape.Key, table.Keys[index]), @base);
        _bases[prefab] = @base;
        _entries[prefab] = (section, index);
        world.Set(prefab, new OwnPrefab(prefab));
        // Decision 508: targeted whatever its level gives, so its owners of components start as its base's and a child
        // further down the chain finds them through it.
        bake.Target(prefab, @base);
        // Decision 294: the traits, and keys, its own level gives, each whole, its chain's fields
        // merged in; those it doesn't give stay its base's through IsA, so a shared state set on
        // the base still reaches it (decision 42). Then its own modifiers (decision 153).
        if (_data.TraitsOf(section, index) is { } traits)
        {
            var held = _data.HeldOf(section, index) ?? traits;
            foreach (var trait in _data.TraitShapes)
                trait.Bake(held, bake, _keys.TryGetValue(trait.Type, out var keys) ? keys : [], only: traits);
            // This prefab's own modifiers (decision 153).
            foreach (var (modifier, _, _) in traits.LinesOf<ModifierData>())
            {
                var stat = _keys[typeof(StatData)][modifier.Stat.Stat.Index];
                _ownMods[(prefab, stat)] = _ownMods.GetValueOrDefault((prefab, stat)).With(modifier);
            }
        }
        SetBits(world, prefab, @base, section, index);
        TagPrefab(world, prefab, section, index); // decision 511: its table traits' tags, before it ever spawns
        BakeLinked(world, bake, prefab);
        // Decision 161: a prefab with a gauge's stat, its own or inherited, starts each unit at no zone.
        foreach (var gauge in _gauges ?? [])
        {
            if (world.Has<StatValue>(prefab, gauge.Stat))
                world.Set(prefab, gauge.Gauge, GaugeZone.None);
        }
        if (_companions.ContainsKey(section))
            SetPairs(world, prefab, section, index);
        return prefabs[index] = prefab;
    }

    // Decision 305: each linked stat on a prefab whose units can gain its trait and don't hold it
    // from their data: its columns from the trait's definition, as any stat's, before anything
    // derives from the prefab (decision 45); one its base has comes through IsA. Its start is
    // remembered for each such prefab, for when the trait comes (decision 279).
    private void BakeLinked(World world, TraitBake bake, Entity prefab)
    {
        var template = _templates[prefab];
        foreach (var linked in Linked)
        {
            if (TraitBits.Test(template, linked.Trait) || !CanGain(template, linked.Trait))
                continue;
            if (!world.Has<StatValue>(prefab, linked.Stat))
            {
                bake.Target(prefab);
                StatData.Trait.BakeKey(
                    _data.TraitsOf(typeof(TraitEntry), linked.Trait)!, // !: a trait declaring stats writes traits
                    bake,
                    linked.Stat,
                    linked.Key
                );
            }
            _starts[(prefab, linked.Stat)] = world.Get<StatValue>(prefab, linked.Stat).Value;
        }
    }

    // Decision 220's holders: a prefab whose template carries a written `while` granting the trait
    // its subject, or a hook adding it to its subject (decision 348); or any prefab when that
    // `while`'s or hook's named trait can itself be gained.
    private bool CanGain(ulong[] template, int trait)
    {
        var grantable = Grantable();
        foreach (var info in Whiles.Written)
        {
            if (TraitBits.Test(info.Granted, trait) && Carried(info.Writer.Section!, info.Writer.Index)) // !: a written one has its writer
                return true;
        }
        var added = new ulong[Bits.Own.Words];
        foreach (var (section, index, block, shared) in _data.HookBlocks())
        {
            if (shared)
                continue; // a type's: its own, never a unit's
            added.AsSpan().Clear();
            foreach (var hook in block.Hooks)
            {
                foreach (var effect in hook.Effects)
                {
                    if (effect is not { TraitsAdded: { } traits, Scope.Kind: WhileScope.ScopeKind.Self })
                        continue;
                    foreach (var id in traits)
                        Reach(id.Index, added);
                }
            }
            if (TraitBits.Test(added, trait) && Carried(section, index))
                return true;
        }
        return false;

        // The block's carrier on this template, or its named trait gainable anywhere.
        bool Carried(Type section, int index)
        {
            if (section == typeof(TraitEntry) && TraitBits.Test(grantable, index))
                return true;
            var carrier = Carrier(section, index);
            return carrier >= 0 && TraitBits.Test(template, carrier);
        }
    }

    // Decision 255: the prefab's pairs, copied to its units at spawn: its own entry's companion as
    // its type, the nearest of each scope's section, none where the chain has none (decision 241).
    // Before anything derives from it or spawns; each replaces what it copied from its base
    // (decision 266).
    private void SetPairs(World world, Entity prefab, Type section, int index)
    {
        var chain = Chain(_data, section, index);
        world.Add(prefab, Companions.Type, Companion(section, index));
        foreach (var scope in Companions.Scopes)
        {
            var nearest = chain.FindIndex(at => at.Section == scope);
            if (nearest >= 0)
                world.Add(prefab, Companions.Scope(scope), Companion(scope, chain[nearest].Index));
        }
    }

    /// <summary>An effect as the data writes it, by its number in an <see cref="EffectApplied"/> (decision 325's text).</summary>
    /// <exception cref="ArgumentOutOfRangeException">No effect of the data has that number.</exception>
    public string EffectText(EffectRef effect) => EffectOf(effect).Text;

    /// <summary>True for an effect that changes a stat's value by an amount, the one-shot <c>add</c>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">No effect of the data has that number.</exception>
    public bool EffectHasAmount(EffectRef effect) => EffectOf(effect).Kind == EffectKind.Amount;

    private CompiledEffect EffectOf(EffectRef effect) =>
        Hooks is { } hooks && !effect.IsNone && effect.Index < hooks.Effects.Length
            ? hooks.Effects[effect.Index]
            : throw new ArgumentOutOfRangeException(nameof(effect), "No effect of the data has that number.");

    /// <summary>The entry a companion is of, as the data names it: <c>factions.skeleton</c>; null for another entity.</summary>
    public string? CompanionName(Entity entity)
    {
        foreach (var (section, companions) in _companions) // D2: one section holds it, whatever the order
        {
            var index = Array.IndexOf(companions, entity);
            if (index >= 0)
                return $"{_tables[section].Shape.Key}.{_tables[section].Keys[index]}";
        }
        return null;
    }

    /// <summary>
    /// The entry <paramref name="entity"/> was spawned from, as the data names it, <c>buildings.warehouse</c>; null for
    /// one spawned from no entry's prefab, or not alive: what a test asks of a unit (<c>SimUnits.TemplateOf</c>).
    /// </summary>
    internal string? EntryNameOf(World world, Entity entity) =>
        TryEntryOf(world, entity, out var entry)
            ? $"{_tables[entry.Section].Shape.Key}.{_tables[entry.Section].Keys[entry.Index]}"
            : null;

    /// <summary>
    /// The entry of <typeparamref name="T"/>'s section <paramref name="entity"/> was spawned from, its prefab's own (each
    /// level of an <c>is</c> chain names itself): null for one not alive, from no entry's prefab, or from another
    /// section's entry (<see cref="Spawning.EntryOf{T}"/>).
    /// </summary>
    internal Id<T>? EntryOf<T>(World world, Entity entity)
        where T : struct, ISectionData<T> =>
        TryEntryOf(world, entity, out var entry) && entry.Section == typeof(T) ? _data.Ids<T>()[entry.Index] : null;

    // The entry `entity` was spawned from, or is the prefab of: false for one not alive or from no entry's prefab.
    private bool TryEntryOf(World world, Entity entity, out (Type Section, int Index) entry)
    {
        entry = default;
        return world.IsAlive(entity)
            && world.Has<OwnPrefab>(entity)
            && _entries.TryGetValue(world.Get<OwnPrefab>(entity).Prefab, out entry);
    }

    /// <summary>The companion of an entry with one (decision 244).</summary>
    /// <exception cref="InvalidOperationException">The entry's section has no companions: an <c>is</c> into a gauge.</exception>
    internal Entity Companion(Type section, int index) =>
        _companions.TryGetValue(section, out var companions)
            ? companions[index]
            : throw new InvalidOperationException(
                $"`{_tables[section].Shape.Key}` has no companions (decision 244): an entry units inherit can't be `is` one of them."
            );

    // Decisions 209, 210 and 216: the prefab's template bits, its base's with the traits its own
    // block and its section's (decision 285) include, its own entry's bit and its section block's,
    // shared by its units; each unit's own bits copied
    // from it at spawn, empty: no zone, no grant, nothing seen, nothing holding.
    private void SetBits(World world, Entity prefab, Entity @base, Type section, int index)
    {
        var template = new ulong[Bits.Template.Words];
        if (!@base.IsNone)
            _templates[@base].CopyTo(template, 0);
        foreach (var (trait, _) in _data.OwnTraitsOf(section, index)?.Includes ?? [])
            Reach(trait, template);
        TraitBits.Set(template, Bits.EntryBit(_firstEntry[section] + index));
        // Decision 285: its section's own block, what it includes and the bit carrying its `while`s.
        if (_data.BlockOf(section) is { } block)
        {
            foreach (var (trait, _) in block.Includes)
                Reach(trait, template);
            TraitBits.Set(template, Bits.SectionBit(_sectionNumber[section]));
        }
        _templates[prefab] = template;
        world.SetWords(prefab, Bits.Template, template);
        world.SetWords(prefab, Bits.Own, new ulong[Bits.Own.Words]);
        world.SetWords(prefab, Bits.Seen, new ulong[Bits.Seen.Words]);
        world.SetWords(prefab, Bits.Holds, new ulong[Bits.Holds.Words]);
        world.SetWords(prefab, Bits.Effects, new ulong[Bits.Effects.Words]); // decision 348: no effect's trait yet
        if (Bits.Started is { } started)
            world.SetWords(prefab, started, new ulong[started.Words]); // decision 305: no linked stat started yet
        // Decision 511: nothing granted yet, no code tag held as bits; each unit gets its own copy, so a grant or a tag
        // flips its bit in place.
        if (Bits.Granted is { } granted)
            world.SetWords(prefab, granted, new ulong[granted.Words]);
        if (world.TagWords is { } tags)
            world.SetWords(prefab, tags, new ulong[tags.Words]);
    }

    /// <summary>Checks that every spawn of <paramref name="start"/> names an entry of <paramref name="data"/>: before any world exists.</summary>
    /// <exception cref="ArgumentException">A spawn names an entry from another load of the data (decision 112).</exception>
    public static void Check(GameData data, SimStart start)
    {
        foreach (var spawn in start.Spawns)
        {
            if (!data.Owns(spawn.Section, spawn.Index, spawn.Id))
            {
                throw new ArgumentException(
                    $"The start names a `{spawn.SectionKey}` entry from another load of the data: build the start from the data the sim is made with.",
                    nameof(start)
                );
            }
        }
    }

    /// <summary>
    /// Spawns <paramref name="start"/>'s instances, checked by <see cref="Check"/>, in its order
    /// (decision 73), each with its <see cref="SimId"/>, counted on from <paramref name="next"/>
    /// (decisions 139 and 140), and writes each in <paramref name="bySimId"/> (decision 141).
    /// </summary>
    /// <returns>The next <see cref="SimId"/> to give.</returns>
    public long Spawn(World world, SimStart start, long next, EntitiesBySimId bySimId)
    {
        // One buffer, reused batch after batch, however many units: the lookup keeps each batch's entities.
        var size = Math.Min(SpawnBatch, MaxCount(start));
        var buffer = new Entity[size];
        var ids = new SimId[size];
        bySimId.Reserve(next - 1 + TotalCount(start)); // room for the whole start at once, not doubled batch by batch
        foreach (var spawn in start.Spawns)
        {
            for (var left = spawn.Count; left > 0; left -= SpawnBatch)
            {
                var count = Math.Min(left, SpawnBatch);
                for (var i = 0; i < count; i++)
                    ids[i] = new SimId(next + i);
                world.Spawn(_prefabs[spawn.Section][spawn.Index], buffer.AsSpan(0, count), ids.AsSpan(0, count));
                bySimId.Add(ids.AsSpan(0, count), buffer.AsSpan(0, count));
                next += count;
            }
        }
        return next;
    }

    private const int SpawnBatch = 4_096;

    private static int MaxCount(SimStart start)
    {
        var max = 0;
        foreach (var spawn in start.Spawns)
            max = Math.Max(max, spawn.Count);
        return max;
    }

    private static long TotalCount(SimStart start)
    {
        var total = 0L;
        foreach (var spawn in start.Spawns)
            total += spawn.Count;
        return total;
    }

    /// <summary>The companion holding an entry's state in play (decisions 228 and 244).</summary>
    /// <exception cref="InvalidOperationException">The id comes from another load of the data, or its entry has no companion.</exception>
    public Entity CompanionOf<T>(Id<T> id)
        where T : struct, ISectionData<T>
    {
        CheckOwned(id);
        return _companions.TryGetValue(typeof(T), out var companions)
            ? companions[id.Index]
            : throw new InvalidOperationException(
                $"`{T.Shape.Key}` has no companions: only an entry units spawn from or inherit has one (decision 244)."
            );
    }

    private void CheckOwned<T>(Id<T> id)
        where T : struct, ISectionData<T>
    {
        ArgumentNullException.ThrowIfNull(id);
        if (!_data.Owns(typeof(T), id.Index, id))
        {
            throw new InvalidOperationException(
                $"This id of `{T.Shape.Key}` comes from another load of the data: take ids from the data the sim is made with."
            );
        }
    }

    /// <summary>The prefab an entry was built into.</summary>
    /// <exception cref="InvalidOperationException">The id comes from another load of the data.</exception>
    public Entity PrefabOf<T>(Id<T> id)
        where T : struct, ISectionData<T>
    {
        CheckOwned(id);

        if (typeof(T) == typeof(TraitEntry))
        {
            throw new InvalidOperationException(
                "A named trait is a bundle of traits baked into what includes it (decision 165): it has no entity."
            );
        }

        return _prefabs.TryGetValue(typeof(T), out var prefabs)
            ? prefabs[id.Index]
            : throw new InvalidOperationException($"`{T.Shape.Key}` is a one-block section: it has no prefab.");
    }

    /// <summary>The entity of a keyed trait's key (<c>hunger</c>), the target of its pairs.</summary>
    /// <exception cref="InvalidOperationException">The key comes from another load of the data.</exception>
    // A key exists only for a keyed trait the data was loaded with (Own refuses the rest), and every
    // such trait has its entities: the lookup can't miss.
    public Entity KeyOf<T>(TraitKey<T> key)
        where T : struct, ITraitData<T> => _keys[typeof(T)][_data.Own(key)];

    // Flecs names are a debugging aid (dev builds only): `units::goblin` when the id is a plain
    // Flecs segment (name characters only, and not `_` or `this`, Flecs' "any" and "this"),
    // anonymous otherwise, so an unusual id never fails a build, in any configuration.
    internal static string Name(string section, string key)
    {
        var path = $"{section}::{key}";
        return path.Split("::").AsValueEnumerable().All(IsPlainSegment) ? path : "";
    }

    // The native side's rule for one segment of a path (is_plain_segment in loum_ecs.cpp).
    private static bool IsPlainSegment(string segment) =>
        segment.Length > 0
        && segment is not ("_" or "this")
        && segment.AsValueEnumerable().All(static c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
}
