using Loum.Authoring;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// The data, built into a sim's world (decisions 69 and 104): one prefab per entry, <c>IsA</c> the
/// prefab of its <c>is</c>; one entity per key of each keyed word (<c>hunger</c>); each word's
/// <c>Bake</c> run on the prefab of the entry it's on. Built once, when the sim is made.
/// </summary>
internal sealed class SimContent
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
    private readonly Dictionary<Entity, (Type Section, int Index)> _entries = []; // each prefab's entry; looked up only
    private readonly Dictionary<Type, int> _firstEntry; // each section's first entry number (decision 216's entry bits)
    private readonly Dictionary<Type, int> _sectionNumber; // each section's number among those with prefabs (decision 285's bits); looked up only
    private readonly Dictionary<Entity, ulong[]> _templates = []; // each prefab's template bits; looked up only
    private readonly List<(ThresholdKey Key, Stat Path)> _thresholdKeys; // each distinct threshold, its hidden trait's bit NamedCount + its place
    private readonly Dictionary<(Entity Prefab, Entity Stat), int> _starts = []; // each linked stat's start on a prefab whose units can gain it; looked up only (D2)

    private SimContent(GameData data, TraitBits bits, Companions companions)
    {
        _data = data;
        Bits = bits;
        Companions = companions;
        _tables = data.Tables.AsValueEnumerable().ToDictionary(static table => table.Shape.Type);
        _firstEntry = FirstEntries(data);
        _sectionNumber = SectionNumbers(data);
        _thresholdKeys = ThresholdKeys(data);
    }

    // A threshold as the data writes it: its stat, by word and key, which side, its bound and margin in sim units.
    private readonly record struct ThresholdKey(WordShape Word, int Key, bool AtLeast, long Bound, long Margin);

    // Decision 217: every distinct threshold the data's `while`s read on their subject, in the
    // blocks' order (D2), shared by every `while` testing the same one.
    private static List<(ThresholdKey Key, Stat Path)> ThresholdKeys(GameData data)
    {
        var keys = new List<(ThresholdKey Key, Stat Path)>();
        foreach (var (_, _, own) in data.WrittenBlocks())
        {
            foreach (var rule in own.Whiles)
            {
                foreach (var op in rule.When)
                {
                    // Its subject's own stat only, as Compile reads it: another scope waits for c1d.
                    if (op.Scope is { Kind: not WhileScope.ScopeKind.Self })
                        continue;
                    if (Key(op) is { } key && keys.FindIndex(k => k.Key == key) < 0)
                        keys.Add((key, op.Threshold.Stat!)); // !: a key is of a resolved stat
                }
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
            LinkedOf(data).Count
        );
    }

    // A named trait is a bundle of words its includers bake (decision 165), a one-block section a
    // block of settings: neither has prefabs.
    private static bool HasPrefabs(SectionTable table) => !table.Shape.Single && table.Shape.Type != typeof(TraitEntry);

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
        return new Companions(world, bits.TraitCount, bits.Template.Words, ScopeSections(data));
    }

    // The sections declaring a scope word, in the data's order: a relationship each.
    private static List<Type> ScopeSections(GameData data)
    {
        var scopes = new List<Type>();
        foreach (var table in data.Tables)
        {
            if (HasCompanions(table) && table.Shape.Scope is not null)
                scopes.Add(table.Shape.Type);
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

    // Who can hold a `while` written in a block, as a message names them: those with a named
    // trait, those below a section's own block (decision 285, at index -1), those below an entry.
    private string HoldersOf(Type? section, int index) =>
        section == typeof(TraitEntry) ? $"with `{_data.KeyAt(section, index)}`"
        : index < 0 ? $"below `{_data.AllOf(section!)}`" // !: a written one has its section
        : $"below `{_data.KeyAt(section!, index)} ({_data.Shape(section!).Key})`"; // !: a written one has both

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
            || !companions.Scopes.AsValueEnumerable().SequenceEqual(ScopeSections(data))
        )
        {
            throw new ArgumentException(
                "These companions were registered for other data: register them with RegisterCompanions on this data.",
                nameof(companions)
            );
        }
        var content = new SimContent(data, bits, companions);
        foreach (var word in data.Words)
        {
            if (word.KeyedBy is null)
                continue;
            var keys = new Entity[data.KeyCount(word)];
            for (var i = 0; i < keys.Length; i++)
                keys[i] = world.CreateEntity();
            content._keys.Add(word.Type, keys);
        }
        foreach (var table in data.Tables)
        {
            if (HasPrefabs(table))
                content._prefabs.Add(table.Shape.Type, new Entity[table.Keys.Count]);
        }
        // Decision 244: the companions before any prefab, so each prefab's pairs reach them when
        // it's made; in the data's order, so the same data gives the same entities on every run.
        // Each gets its view once its prefab is baked (BuildViews).
        var live = new ulong[companions.Live.Words];
        foreach (var table in data.Tables)
        {
            if (!HasCompanions(table))
                continue;
            var made = new Entity[table.Keys.Count];
            for (var i = 0; i < made.Length; i++)
            {
                made[i] = world.CreateEntity();
                world.SetWords(made[i], companions.Live, live);
            }
            content._companions.Add(table.Shape.Type, made);
        }

        var bake = new WordBake(world);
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
                            content._keys[k.Key.Word.Type][k.Key.Key],
                            k.Key.AtLeast,
                            (int)k.Key.Bound, // a stat's hundredths, within ±Limits.Bound: an int
                            (int)k.Key.Margin,
                            bits.NamedCount + i,
                            k.Path
                        )
                        {
                            Held = content.HeldBy(content._keys[k.Key.Word.Type][k.Key.Key]),
                        }
                ),
        ];
        if (bits.TraitCount != bits.NamedCount + content._thresholdKeys.Count)
        {
            throw new ArgumentException(
                $"The bits hold {bits.TraitCount - bits.NamedCount} threshold(s), the data {content._thresholdKeys.Count}: register them with RegisterBits on this data.",
                nameof(bits)
            );
        }
        content.NumberWhiles();
        content.TraitGrants =
        [
            .. ValueEnumerable
                .Range(0, bits.TraitCount)
                .Select(t => content.Sums(data.OwnTraitsOf(typeof(TraitEntry), t)?.Modifiers ?? [])),
        ];
        foreach (var table in data.Tables)
        {
            if (!HasPrefabs(table))
                continue;
            for (var i = 0; i < table.Keys.Count; i++)
                content.Prefab(world, bake, table.Shape.Type, i);
        }

        content.StatKeys = bake.StatKeys;
        content.CheckThresholdStats(world);
        content.WatchAverages(world);
        content.Views = content.BuildViews(world);
        content.CheckScopes();

        return content;
    }

    /// <summary>The static part of what conditions read at a template's scope (decision 238).</summary>
    public TemplateViews.Data Views { get; private set; } = null!; // set by Build, before anything reads it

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
            Companions.Live
        );
    }

    // Decision 241: a condition's scope no holder below its `while`'s template can reach is an error
    // at its line: a typo, or the `while` written where no unit has that level.
    private void CheckScopes()
    {
        var grantable = Grantable();
        foreach (var info in Whiles.Written)
        {
            if (info.Rule is not { } rule || info.Steps is null)
                continue;
            var (section, index) = info.Writer;
            var carrier = Carrier(section, index);
            var anywhere = section == typeof(TraitEntry) && TraitBits.Test(grantable, index);
            foreach (var op in rule.When)
            {
                if (
                    op.Scope is not { Kind: WhileScope.ScopeKind.Relative } scope
                    || Reached(scope, carrier, anywhere).Count > 0
                )
                {
                    continue;
                }
                throw new InvalidOperationException(
                    $"{rule.At}: `{rule.Text(_data, design: true)}`: no unit {HoldersOf(section, index)} has a `{scope.Text(_data)}` (decision 241): this condition can never be true."
                );
            }
        }
    }

    /// <summary>
    /// A template's average watched in a gauge (decision 197): the companion holding it, the
    /// gauge's place among <see cref="GaugeInfos"/>, and the entry it's of.
    /// </summary>
    internal sealed record AverageInfo(Entity Companion, int Gauge, Type Section, int Index);

    /// <summary>Every watched average, in the order the data's <c>while</c>s first read them.</summary>
    public IReadOnlyList<AverageInfo> Averages { get; private set; } = [];

    /// <summary>
    /// How the threshold pass sums the watched averages by unit type (decision 258): its gauge
    /// queries grouped by <see cref="Companions.Type"/>, a chunk's group its units' type's
    /// companion, whose slot its values are added into; after the gauge's barrier, each average
    /// adds up the slots of the types below its template. Built with the sim, no state.
    /// </summary>
    /// <param name="Slots">Each companion's slot, as a unit type: every companion, in the data's order.</param>
    /// <param name="Feeding">By gauge and slot: the type's units count in an average of the gauge.</param>
    /// <param name="Rollup">By place in <see cref="Averages"/>: the slots of the types whose chain holds its template.</param>
    internal sealed record AverageTypes(IReadOnlyDictionary<Entity, int> Slots, bool[][] Feeding, int[][] Rollup);

    /// <summary>How the threshold pass sums the watched averages; null when none is watched.</summary>
    public AverageTypes? Types { get; private set; }

    // The traits a unit can gain in play, so held on any prefab: grants' and zones', with what they include.
    private ulong[] Grantable()
    {
        var grantable = new ulong[Bits.Own.Words];
        foreach (var info in Whiles.Written)
        {
            for (var w = 0; w < grantable.Length; w++)
                grantable[w] |= info.Granted[w];
        }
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

    // Decision 197: an average is watched when a `while` reads its zones at a template's scope, a
    // zone's trait (`has: furious, scope: faction`) or a range of them (`min: tense, scope:
    // faction`): on each template the `while`'s holders reach there, or the one a named scope
    // names. Each starts with no zone on its companion (decision 239).
    private void WatchAverages(World world)
    {
        var averages = new List<AverageInfo>();
        var grantable = Grantable();
        foreach (var info in Whiles.Written)
        {
            if (info.Rule is not { } rule)
                continue;
            var (section, index) = info.Writer;
            var carrier = Carrier(section, index);
            var anywhere = section == typeof(TraitEntry) && TraitBits.Test(grantable, index);
            foreach (var op in rule.When)
            {
                // A threshold at a template's scope (`stat: ..., below: 20, scope: faction`) has no user
                // in the data yet (decision 242's c1d): the loader reports it as not in the sim, unwatched.
                var trait = op.Code switch
                {
                    ConditionCode.Has => op.Trait,
                    ConditionCode.Zones => Math.Max(op.Range.Min, op.Range.Max), // either bound's zone: one gauge
                    _ => -1,
                };
                if (op.Scope is not { } scope || ZoneOf(trait) is not { } gauge)
                    continue;
                foreach (var entry in Reached(scope, carrier, anywhere))
                {
                    var average = new AverageInfo(
                        Companion(entry.Section, entry.Index),
                        gauge,
                        entry.Section,
                        entry.Index
                    );
                    if (!averages.Contains(average))
                        averages.Add(average);
                }
            }
        }
        foreach (var average in averages)
            world.Set(average.Companion, GaugeInfos[average.Gauge].Gauge, TemplateAverage.Empty);
        Averages = averages;
        Types = averages.Count == 0 ? null : TypesOf(averages);
    }

    // Decision 258: a slot per companion, each a unit type; an average rolls up the types whose
    // chain holds its template, and a type feeds a gauge when one of the gauge's averages rolls it up.
    private AverageTypes TypesOf(List<AverageInfo> averages)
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
        var rollup = new int[averages.Count][];
        var feeding = new bool[GaugeInfos.Count][];
        for (var g = 0; g < feeding.Length; g++)
            feeding[g] = new bool[chains.Count];
        for (var a = 0; a < averages.Count; a++)
        {
            var template = (averages[a].Section, averages[a].Index);
            rollup[a] = [.. ValueEnumerable.Range(0, chains.Count).Where(t => chains[t].Contains(template))];
            foreach (var slot in rollup[a])
                feeding[averages[a].Gauge][slot] = true;
        }
        return new AverageTypes(slots, feeding, rollup);
    }

    // The gauge one of whose zones holds this trait, its own or one it includes (a unit in serene
    // holds `calmness` when serene includes it), or null for a trait no zone holds.
    private int? ZoneOf(int trait)
    {
        if (trait < 0)
            return null;
        for (var g = 0; g < GaugeInfos.Count; g++)
        {
            if (GaugeInfos[g].ZoneTraits.AsSpan().Contains(trait))
                return g;
            foreach (var mask in GaugeInfos[g].ZoneMasks)
            {
                if (TraitBits.Test(mask, trait))
                    return g;
            }
        }
        return null;
    }

    // The entries a scope reaches from the holders of a `while` carried by `carrier` (decision
    // 220's holders: prefabs below the entry writing it, or including the trait carrying it, every
    // prefab when that trait can be granted in play), in the data's order; a named scope, its
    // entry alone. A holder whose chain lacks the scope's section reaches none (decision 241).
    private List<(Type Section, int Index)> Reached(WhileScope scope, int carrier, bool anywhere)
    {
        var reached = new List<(Type Section, int Index)>();
        if (scope.Kind == WhileScope.ScopeKind.Named)
        {
            if (_companions.ContainsKey(scope.Section!)) // !: a named scope names its section
                reached.Add((scope.Section!, scope.Index));
            return reached;
        }
        if (scope.Kind is not (WhileScope.ScopeKind.Relative or WhileScope.ScopeKind.Type))
            return reached;
        foreach (var table in _data.Tables)
        {
            if (!HasCompanions(table))
                continue;
            for (var i = 0; i < table.Keys.Count; i++)
            {
                var prefab = _prefabs[table.Shape.Type][i];
                if (!anywhere && (carrier < 0 || !TraitBits.Test(_templates[prefab], carrier)))
                    continue;
                var chain = Chain(_data, table.Shape.Type, i);
                var at = scope.Kind == WhileScope.ScopeKind.Type ? 0 : chain.FindIndex(e => e.Section == scope.Section);
                if (at >= 0 && !reached.Contains(chain[at]))
                    reached.Add(chain[at]);
            }
        }
        return reached;
    }

    // Decision 220: a threshold is false on a unit without its stat, and an error when no prefab
    // that can hold its `while` has the stat: those below the entry writing it, or including the
    // named trait carrying it (every prefab, when a `while` can grant that trait).
    private void CheckThresholdStats(World world)
    {
        var grantable = Grantable();
        foreach (var info in Whiles.Written)
        {
            var (section, index) = info.Writer;
            var carrier = Carrier(section, index);
            var anywhere = section == typeof(TraitEntry) && TraitBits.Test(grantable, index);
            foreach (var step in info.Steps ?? [])
            {
                if (step.Code != StepCode.Bit || step.Operand < Bits.NamedCount || step.Operand >= Bits.TraitCount)
                    continue;
                var threshold = Thresholds[step.Operand - Bits.NamedCount];
                var held = false;
                foreach (var table in _data.Tables) // D2: the data's order, never the dictionary's
                {
                    if (!HasPrefabs(table))
                        continue;
                    foreach (var prefab in _prefabs[table.Shape.Type])
                    {
                        held |=
                            (anywhere || TraitBits.Test(_templates[prefab], carrier))
                            && world.Has<StatValue>(prefab, threshold.Stat);
                    }
                }
                if (!held)
                {
                    throw new InvalidOperationException(
                        $"{info.Rule!.At}: `{info.Rule.Text(_data, design: true)}`: `{threshold.Path}` is on no unit {HoldersOf(section, index)}: this threshold can never be true (decision 220)."
                    );
                }
            }
        }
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
            gauges[i] = new GaugeInfo(
                world.CreateEntity(),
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
    public Entity GaugeOf(WordKey<StatData> stat)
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
        var live = new ulong[Companions.Live.Words];
        world.GetWords(companion, Companions.Live, live);
        for (var t = TraitBits.Next(live, 0); t >= 0; t = TraitBits.Next(live, t + 1))
            lines.Add(_data.GrantedLine(t, ["live"]));
        foreach (var average in Averages)
        {
            if (average.Companion != companion)
                continue;
            var at = world.Get<TemplateAverage>(companion, GaugeInfos[average.Gauge].Gauge);
            lines.Add(_data.AverageLine(average.Gauge, at.Zone, at.Value, at.Count));
        }
        return lines;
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
        if (
            !world.IsAlive(entity)
            || !world.Has<OwnPrefab>(entity)
            || !_entries.TryGetValue(world.Get<OwnPrefab>(entity).Prefab, out var entry)
        )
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
            lines.AddRange(GameData.GrantModifierLines(info.Rule!, source));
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

        return lines;
    }

    // Modifiers summed per stat, in the order each stat first comes.
    private (Entity Stat, StatMods Mods)[] Sums(IEnumerable<Modifier> modifiers)
    {
        var sums = new List<(Entity Stat, StatMods Mods)>();
        foreach (var modifier in modifiers)
            Add(sums, modifier);
        return [.. sums];
    }

    /// <summary>
    /// Each named trait's own modifiers, its includes' not with them (they have bits of their own),
    /// summed per stat, by trait bit (decision 219): what a trait held in play gives, once.
    /// </summary>
    public IReadOnlyList<(Entity Stat, StatMods Mods)[]> TraitGrants { get; private set; } = [];

    private void Add(List<(Entity Stat, StatMods Mods)> sums, Modifier modifier)
    {
        var stat = _keys[typeof(StatData)][modifier.Stat.Index]; // a loaded modifier's stat is resolved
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
        foreach (var (section, index, own) in _data.WrittenBlocks())
        {
            var carrier = Carrier(section, index);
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
                        Sums(self.AsValueEnumerable().SelectMany(static b => b.Modifiers).ToArray())
                    )
                    {
                        Steps = Compile(rule, carrier),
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
    private ConditionStep[]? Compile(WhileRule rule, int carrier)
    {
        var parts = new Stack<List<ConditionStep>>();
        foreach (var op in rule.When)
        {
            var scoped = op.IsLeaf && op.Scope is { Kind: not WhileScope.ScopeKind.Self };
            if (scoped && op.Code is ConditionCode.AtLeast or ConditionCode.Below)
                return null; // no view registered for it: a `while` reading only that never holds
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
                default: // AtLeast, Below: the threshold's hidden trait (decision 217)
                    var at = Key(op) is { } key ? _thresholdKeys.FindIndex(k => k.Key == key) : -1;
                    parts.Push([Leaf(at < 0 ? -1 : Bits.NamedCount + at)]);
                    break;
            }
        }
        if (parts.Count != 1)
        {
            throw new InvalidOperationException(
                $"`{rule.Text(_data, design: true)}` doesn't leave one truth: the loader's operations are broken."
            );
        }
        var steps = Fold(
            [
                [Leaf(carrier)],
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
    private Entity Prefab(World world, WordBake bake, Type section, int index)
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
        // Decision 294: the words, and keys, its own level gives, each whole, its chain's fields
        // merged in; those it doesn't give stay its base's through IsA, so a shared state set on
        // the base still reaches it (decision 42). Then its own modifiers (decision 153).
        if (_data.TraitsOf(section, index) is { } traits)
        {
            bake.Target(prefab);
            var held = _data.HeldOf(section, index) ?? traits;
            foreach (var word in _data.Words)
                word.Bake(held, bake, _keys.TryGetValue(word.Type, out var keys) ? keys : [], only: traits);
            // This prefab's own modifiers (decision 153).
            foreach (var modifier in traits.Modifiers)
            {
                var stat = _keys[typeof(StatData)][modifier.Stat.Index];
                _ownMods[(prefab, stat)] = _ownMods.GetValueOrDefault((prefab, stat)).With(modifier);
            }
        }
        SetBits(world, prefab, @base, section, index);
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
    private void BakeLinked(World world, WordBake bake, Entity prefab)
    {
        var template = _templates[prefab];
        foreach (var linked in Linked)
        {
            if (TraitBits.Test(template, linked.Trait) || !CanGain(template, linked.Trait))
                continue;
            if (!world.Has<StatValue>(prefab, linked.Stat))
            {
                bake.Target(prefab);
                StatData.Word.BakeKey(
                    _data.TraitsOf(typeof(TraitEntry), linked.Trait)!, // !: a trait declaring stats writes words
                    bake,
                    linked.Stat,
                    linked.Key
                );
            }
            _starts[(prefab, linked.Stat)] = world.Get<StatValue>(prefab, linked.Stat).Value;
        }
    }

    // Decision 220's holders: a prefab whose template carries a written `while` granting the trait
    // its subject, or any prefab when that `while`'s named trait can itself be granted.
    private bool CanGain(ulong[] template, int trait)
    {
        var grantable = Grantable();
        foreach (var info in Whiles.Written)
        {
            if (!TraitBits.Test(info.Granted, trait))
                continue;
            var (section, index) = info.Writer;
            if (section == typeof(TraitEntry) && TraitBits.Test(grantable, index))
                return true;
            var carrier = Carrier(section, index);
            if (carrier >= 0 && TraitBits.Test(template, carrier))
                return true;
        }
        return false;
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
        if (Bits.Started is { } started)
            world.SetWords(prefab, started, new ulong[started.Words]); // decision 305: no linked stat started yet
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
    /// (decisions 139 and 140).
    /// </summary>
    /// <returns>The next <see cref="SimId"/> to give.</returns>
    public long Spawn(World world, SimStart start, long next)
    {
        // The new entities aren't kept: one buffer, reused batch after batch, however many units.
        var size = Math.Min(SpawnBatch, MaxCount(start));
        var buffer = new Entity[size];
        var ids = new SimId[size];
        foreach (var spawn in start.Spawns)
        {
            for (var left = spawn.Count; left > 0; left -= SpawnBatch)
            {
                var count = Math.Min(left, SpawnBatch);
                for (var i = 0; i < count; i++)
                    ids[i] = new SimId(next + i);
                world.Spawn(_prefabs[spawn.Section][spawn.Index], buffer.AsSpan(0, count), ids.AsSpan(0, count));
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
                "A named trait is a bundle of words baked into what includes it (decision 165): it has no entity."
            );
        }

        return _prefabs.TryGetValue(typeof(T), out var prefabs)
            ? prefabs[id.Index]
            : throw new InvalidOperationException($"`{T.Shape.Key}` is a one-block section: it has no prefab.");
    }

    /// <summary>The entity of a keyed word's key (<c>hunger</c>), the target of its pairs.</summary>
    /// <exception cref="InvalidOperationException">The key comes from another load of the data.</exception>
    // A key exists only for a keyed word the data was loaded with (Own refuses the rest), and every
    // such word has its entities: the lookup can't miss.
    public Entity KeyOf<T>(WordKey<T> key)
        where T : struct, IWordData<T> => _keys[typeof(T)][_data.Own(key)];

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
