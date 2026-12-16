namespace Loum.Authoring;

/// <summary>What a completion item names, which an editor shows as its icon.</summary>
internal enum CompletionKind
{
    /// <summary>A section at the root: <c>units</c>.</summary>
    Section,

    /// <summary>A trait under <c>traits:</c>: <c>needs</c>.</summary>
    Trait,

    /// <summary>A field of a section's entry or of a trait: <c>is</c>, <c>start</c>.</summary>
    Field,

    /// <summary>One of the reader's own keys: <c>include</c>, <c>while</c>, <c>has</c>.</summary>
    Keyword,

    /// <summary>A name from the data: an entry's id, a keyed trait's key, a zone, a stat's path.</summary>
    Name,
}

/// <summary>One completion: what's inserted, its kind, a line saying what it is and its doc comment.</summary>
internal sealed record CompletionItem(string Label, CompletionKind Kind, string Detail, string Documentation);

/// <summary>
/// The language server's completion and hover (decision 81): what may be written at a place of a
/// data file, from the <c>[SectionData]</c> and <c>[TraitData]</c> declarations (sections, fields, traits
/// only on their sections, decision 95) and from the data (ids, keys of keyed traits, zones,
/// stats), never from a list of its own; the reader's own keys (<c>include</c>, <c>while</c>,
/// conditions) are the reader's grammar.
/// </summary>
internal sealed class DataCompletion(DataShapes shapes, DataIndex index, DocComments docs)
{
    private const string LookField = "a field of the section's `look_schema`";
    private const string LookBlock = "a block of the section's `look_schema`, a map of its fields (decision 518)";

    // The reader's grammar beyond the declarations (DataReader): a block's keys, a `while`, a
    // grant, a condition, and a scope's own words (decision 205). A modifier is a trait's line (decision 318).
    private static readonly string[] BlockKeys = [DataReader.Include, DataReader.While];
    private static readonly string[] WhileKeys = ["when", "grants"];
    private static readonly string[] GrantKeys = ["scope", DataReader.Include, "stacks"];
    private static readonly string[] ConditionKeys =
    [
        "has",
        "is",
        "min",
        "max",
        "stat",
        "at_least",
        "below",
        "margin",
        "not",
        "any",
        "scope",
    ];
    private static readonly string[] StatParts = ["decay", "min", "max"];
    private const string LayersDetail = "the job layers, top first: a job on each, the highest active (decision 513)";
    private const string SharedDetail =
        "the traits the section's types share, read for what's below them (decision 327)";

    /// <summary>What may be written at the cursor; empty in a comment, a string, or where nothing is known.</summary>
    public IReadOnlyList<CompletionItem> Complete(CursorPlace place)
    {
        ArgumentNullException.ThrowIfNull(place);
        var items = new List<CompletionItem>();
        var keys = place.Keys;
        Items(keys, place.ValueOf, items);
        // `- ber` under `include:`: a list item of its own line is a value of the list's key.
        if (place.InItem && keys.Count > 0)
            Items([.. keys.AsValueEnumerable().Take(keys.Count - 1)], keys[^1], items);
        return Distinct(items);
    }

    /// <summary>
    /// The hover of the key <paramref name="key"/> at <paramref name="place"/> (a section, a trait, a
    /// field): its kind and its declaration's doc comment, as Markdown; null when it isn't declared.
    /// </summary>
    public string? Hover(CursorPlace place, string key)
    {
        ArgumentNullException.ThrowIfNull(place);
        var items = new List<CompletionItem>();
        Items(place.Keys, null, items);
        var item = items.AsValueEnumerable().FirstOrDefault(i => i.Label == key && i.Kind != CompletionKind.Name);
        if (item is null)
            return null;
        var text = $"**{item.Label}**: {item.Detail}";
        return item.Documentation.Length == 0 ? text : $"{text}\n\n{item.Documentation}";
    }

    private static List<CompletionItem> Distinct(List<CompletionItem> items)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal); // looked up only
        return [.. items.AsValueEnumerable().Where(item => seen.Add(item.Label))];
    }

    private SectionShape? Section(string key) => shapes.Sections.AsValueEnumerable().FirstOrDefault(s => s.Key == key);

    private TraitShape? Trait(string key) => shapes.TraitShapes.AsValueEnumerable().FirstOrDefault(w => w.Key == key);

    // What the map at `path` takes: its keys when `valueOf` is null, else the values of that key.
    private void Items(IReadOnlyList<string> path, string? valueOf, List<CompletionItem> items)
    {
        if (path.Count == 0)
        {
            if (valueOf is null)
            {
                foreach (var section in shapes.Sections)
                    items.Add(SectionItem(section));
            }
            return;
        }
        if (Section(path[0]) is not { } shape)
            return;
        var rest = path.AsValueEnumerable().Skip(1).ToArray();
        if (shape.Single)
        {
            Fields(shape.Type, shape.Fields, rest, valueOf, items);
            return;
        }
        // Decision 285: the section's entries under `types:`, beside its own block and look schema.
        var block = shape.HoldsBlock;
        if (rest.Length == 0)
        {
            if (valueOf is null)
            {
                items.Add(Keyword(DataSet.Types, "the section's entries, each keyed by its id (decision 285)"));
                items.Add(Keyword(DataIndex.LookSchema, "the fields each entry's `look` has (decision 97)"));
                if (block)
                    items.Add(Keyword(DataSet.Block, "the traits every entry of the section holds (decision 285)"));
                if (shape.HoldsShared)
                    items.Add(Keyword(DataSet.Shared, SharedDetail));
                if (shape.Type == typeof(JobEntry))
                    items.Add(Keyword(DataSet.Layers, LayersDetail));
            }
            return;
        }
        if (rest[0] == DataIndex.LookSchema)
        {
            if (valueOf is not null) // a block's fields too (decision 518): `look_schema: { badge: { icon: | } }`
                items.AddRange(Looks.Types.AsValueEnumerable().Select(t => Name(t, "a look field's type")).ToArray());
            return;
        }
        if (rest[0] == DataSet.Block)
        {
            if (block)
                Block(rest[1..], valueOf, shape.Type, [], items);
            return;
        }
        if (rest[0] == DataSet.Shared)
        {
            if (shape.HoldsShared)
                Shared(rest[1..], valueOf, items);
            return;
        }
        if (rest[0] != DataSet.Types || rest.Length < 2)
            return;
        if (shape.Type == typeof(TraitEntry))
        {
            NamedTrait(rest[1], rest[2..], valueOf, items);
            return;
        }
        Entry(shape, rest[2..], valueOf, items);
    }

    // The fields of a section's entry, its `look` and its `traits:`.
    private void Entry(SectionShape shape, string[] rest, string? valueOf, List<CompletionItem> items)
    {
        if (rest.Length == 0 && valueOf is null)
            items.Add(Keyword(DataReader.Look, "what the entry shows, by its section's `look_schema` (decision 97)"));
        if (rest.Length > 0 && rest[0] == DataReader.Look)
        {
            // In a block too, its fields (decision 518): `look: { badge: { | } }`.
            if (valueOf is null)
            {
                var block = rest[1..];
                foreach (var field in index.LookFields(shape.Key, block))
                {
                    items.Add(
                        new CompletionItem(
                            field,
                            CompletionKind.Field,
                            index.IsLookBlock(shape.Key, [.. block, field]) ? LookBlock : LookField,
                            ""
                        )
                    );
                }
            }
            return;
        }
        if (rest.Length > 0 && shape.Fields.AsValueEnumerable().Any(f => f.Name == rest[0] && f.HoldsTraits))
        {
            Block(rest[1..], valueOf, shape.Type, [], items);
            return;
        }
        if (rest.Length > 0 && shape.Fields.AsValueEnumerable().Any(f => f.Name == rest[0] && f.HoldsShared))
        {
            Shared(rest[1..], valueOf, items);
            return;
        }
        Fields(shape.Type, shape.Fields, rest, valueOf, items);
    }

    // A `shared:` block (decisions 327 and 287): the traits read there, each with its fields, and a
    // block's `include` and `while`.
    private void Shared(string[] rest, string? valueOf, List<CompletionItem> items)
    {
        if (rest.Length == 0)
        {
            if (valueOf is null)
            {
                foreach (var trait in shapes.TraitShapes)
                {
                    if (trait.ReadInShared)
                        items.Add(TraitItem(trait));
                }
                foreach (var key in BlockKeys)
                    items.Add(Keyword(key, BlockKeyDetail(key)));
                items.AddRange(HookKeys("once on the type (decision 271)"));
            }
            else if (valueOf == DataReader.Include)
            {
                items.AddRange(Traits(zones: false));
            }
            return;
        }
        switch (rest[0])
        {
            case DataReader.Include:
                items.AddRange(Traits(zones: false));
                return;
            case DataReader.While:
                While(rest[1..], valueOf, items);
                return;
        }
        if (rest[0].StartsWith(Hook.Prefix, StringComparison.Ordinal))
        {
            Effects(rest[1..], valueOf, items);
            return;
        }
        if (Trait(rest[0]) is { ReadInShared: true } shape)
            TraitFields(shape, rest[1..], valueOf, items);
    }

    // A struct's fields at `rest` below it: their names, a field's value, a rate's own keys.
    private void Fields(
        Type owner,
        IReadOnlyList<FieldShape> fields,
        string[] rest,
        string? valueOf,
        List<CompletionItem> items
    )
    {
        if (rest.Length == 0)
        {
            if (valueOf is null)
            {
                foreach (var field in fields)
                    items.AddRange(FieldItems(owner, field));
            }
            else if (
                fields.AsValueEnumerable().FirstOrDefault(f => f.Names.AsValueEnumerable().Contains(valueOf)) is
                { } field
            )
            {
                Value(field, items);
            }
            return;
        }
        if (
            fields.AsValueEnumerable().FirstOrDefault(f => f.Names.AsValueEnumerable().Contains(rest[0]))
            is not { } inside
        )
        {
            return;
        }
        // A block (decision 501): its own fields, at any depth.
        if (inside.Inner is { } block)
        {
            Fields(block.Type, block.Fields, rest[1..], valueOf, items);
            return;
        }
        if (rest.Length != 1 || valueOf is not null)
            return;
        // `recruits: { gob` is a map keyed by ids; `decay: { am` a rate's own keys; `families: { an` a quota's ids and
        // its `any` (decision 502).
        if (inside.Target is { } target)
            items.AddRange(Ids(target));
        foreach (var key in inside.SubKeys)
            items.Add(Keyword(key, inside.SubKeyDetail(key)));
    }

    private void Value(FieldShape field, List<CompletionItem> items)
    {
        // A quota's value alone is a number, `{ any: n }` (decision 502): its ids go inside it.
        if (field.Target is { } target && !field.IsQuota)
            items.AddRange(Ids(target));
        else if (field.IsStat)
            items.AddRange(Stats(parts: field.TakesParts));
        foreach (var value in field.Values)
            items.Add(Name(value, $"a value of `{field.Name}`"));
    }

    // A named trait is written flat (decision 167): its traits beside its `look`, any trait, and its
    // stats (decision 304), `hunger: { stats: { value: { start, margin, zones: { starving: { from,
    // look, ... } } } } }`, each zone a trait of its own (decision 180).
    private void NamedTrait(string self, string[] rest, string? valueOf, List<CompletionItem> items)
    {
        if (rest.Length > 0 && rest[0] == StatData.Trait.Key)
        {
            // The stats' names are the designer's; each a stat's fields, its zones each a bound and a trait.
            if (rest.Length > 2 && rest[2] == StatData.FieldName(nameof(StatData.Zones)))
            {
                if (rest.Length > 3)
                    Block(rest[4..], valueOf, null, [StatData.From, DataReader.Look], items, tunes: null, zone: true);
                return;
            }
            if (rest.Length > 1)
                Fields(typeof(StatData), StatData.Trait.Fields, rest[2..], valueOf, items);
            return;
        }
        Block(rest, valueOf, null, [DataReader.Look, StatData.Trait.Key, TraitStacks], items, tunes: self);
    }

    // A block of traits: an entry's `traits:`, a named trait, a zone. `on` is the section the traits
    // must be declared on (decision 95); null where any trait goes (a named trait, a zone). Every
    // named trait's stat may be tuned there (decision 283) but `tunes`, the trait being written,
    // which writes its own; none in a zone (null), which holds no stat. A zone's hooks fire on
    // units only (decision 343), said by `zone`.
    private void Block(
        string[] rest,
        string? valueOf,
        Type? on,
        string[] extras,
        List<CompletionItem> items,
        string? tunes = "",
        bool zone = false
    )
    {
        if (rest.Length == 0)
        {
            if (valueOf is null)
            {
                foreach (var trait in shapes.TraitShapes)
                {
                    // `stats` is a named trait's for now (decisions 296 and 304): offered as its own key;
                    // an average is held by a type, never by the units holding a block (decision 328).
                    if (trait.Type != typeof(StatData) && !trait.SharedOnly && (on is null || trait.IsOn(on)))
                        items.Add(TraitItem(trait));
                }
                foreach (var key in BlockKeys)
                    items.Add(Keyword(key, BlockKeyDetail(key)));
                items.AddRange(HookKeys(zone ? ZoneHooks : "on each unit holding it (decision 271)"));
                foreach (var key in extras)
                    items.Add(Keyword(key, ExtraDetail(key)));
                // Decision 283: a level tunes a named trait's stats by the trait's name.
                foreach (var trait in index.Stats.AsValueEnumerable().Select(GameData.TraitOfStat).Distinct())
                {
                    if (tunes is not null && trait != tunes)
                        items.Add(Name(trait, "tunes the named trait's stats (decision 283)"));
                }
            }
            else if (valueOf == DataReader.Include)
            {
                items.AddRange(Traits(zones: false));
            }
            return;
        }
        switch (rest[0])
        {
            case DataReader.Include:
                items.AddRange(Traits(zones: false));
                return;
            case DataReader.While:
                While(rest[1..], valueOf, items);
                return;
        }
        if (rest[0].StartsWith(Hook.Prefix, StringComparison.Ordinal))
        {
            Effects(rest[1..], valueOf, items);
            return;
        }
        if (index.StatsOf(rest[0]).AsValueEnumerable().Any())
        {
            // `hunger: { stats: { value: { decay: ... } } }` (decisions 283 and 304): its zones and margin are its definition's.
            var stats = StatData.Trait.Key;
            if (rest.Length == 1)
            {
                if (valueOf is null)
                    items.Add(Keyword(stats, "the trait's stats, tuned field by field (decision 278)"));
            }
            else if (rest[1] == stats && rest.Length == 2)
            {
                if (valueOf is null)
                {
                    items.AddRange(
                        index
                            .StatsOf(rest[0])
                            .AsValueEnumerable()
                            .Select(stat => Name(stat, $"a stat of `{rest[0]}`"))
                            .ToArray()
                    );
                }
            }
            else if (rest[1] == stats)
            {
                var tuned = StatData
                    .Trait.Fields.AsValueEnumerable()
                    .Where(static f => f.Member is not (nameof(StatData.Zones) or nameof(StatData.Margin)))
                    .ToArray();
                Fields(typeof(StatData), tuned, rest[3..], valueOf, items);
            }
            return;
        }
        if (Trait(rest[0]) is not { } shape || shape.Type == typeof(StatData))
            return;
        TraitFields(shape, rest[1..], valueOf, items);
    }

    // A trait's fields at `fields` below its key, past its own keys when it's keyed.
    private void TraitFields(TraitShape shape, string[] fields, string? valueOf, List<CompletionItem> items)
    {
        if (shape.KeyedBy is not null)
        {
            if (fields.Length == 0)
            {
                if (valueOf is null)
                    items.AddRange(Keys(shape.Key));
                return;
            }
            fields = fields[1..];
        }
        Fields(shape.Type, shape.Fields, fields, valueOf, items);
    }

    // Decision 343: whom a zone's own hooks fire on, said where they're written.
    private const string ZoneHooks =
        "on each unit holding it, never on a type whose average or own stat enters it: a type's are written in its `shared` block (decision 343)";

    // Decisions 339 and 342: a hook for each zone's entering and leaving, and each declared event.
    private List<CompletionItem> HookKeys(string fires)
    {
        var items = new List<CompletionItem>();
        foreach (var zone in index.Zones)
        {
            items.Add(Keyword($"{Hook.Prefix}{Hook.Enter}{zone}", $"effects run on entering `{zone}`, {fires}"));
            items.Add(Keyword($"{Hook.Prefix}{Hook.Exit}{zone}", $"effects run on leaving `{zone}`, {fires}"));
        }
        foreach (var declared in shapes.Events)
            items.Add(Keyword($"{Hook.Prefix}{declared.Name}", $"effects run when `{declared.Name}` happens, {fires}"));
        return items;
    }

    // A hook's effects (decision 341): each a verb, then the fields of its forms with `scope` and `chance`.
    private void Effects(string[] rest, string? valueOf, List<CompletionItem> items)
    {
        if (rest.Length == 0)
        {
            if (valueOf is null)
            {
                foreach (var verb in shapes.Effects.AsValueEnumerable().Select(static e => e.Verb).Distinct())
                {
                    var listed = shapes
                        .Effects.AsValueEnumerable()
                        .Where(e => e.Verb == verb)
                        .Select(static e => e.Form)
                        .JoinToString(", ");
                    items.Add(Keyword(verb, $"an effect: {listed}"));
                }
            }
            return;
        }
        EffectShape[] forms = [.. shapes.Effects.AsValueEnumerable().Where(e => e.Verb == rest[0])];
        if (forms.Length == 0)
            return;
        if (rest.Length == 1 && valueOf is null)
        {
            items.Add(Keyword(EffectShape.Scope, "where it applies: `self` by default (decision 338)"));
            items.Add(Keyword(EffectShape.Chance, "how often it happens, a whole percent (decision 340)"));
        }
        if (rest.Length == 1 && valueOf == EffectShape.Scope)
        {
            items.AddRange(Scopes());
            return;
        }
        foreach (var form in forms)
            Fields(form.Type, form.Fields, rest[1..], valueOf, items);
    }

    private void While(string[] rest, string? valueOf, List<CompletionItem> items)
    {
        if (rest.Length == 0)
        {
            if (valueOf is null)
            {
                foreach (var key in WhileKeys)
                    items.Add(Keyword(key, key == "when" ? "the condition" : "what's granted while it holds"));
            }
            return;
        }
        if (rest[0] == "when")
        {
            Condition(rest[1..], valueOf, items);
            return;
        }
        if (rest[0] != "grants")
            return;
        if (rest.Length == 1)
        {
            if (valueOf is null)
            {
                foreach (var key in GrantKeys)
                    items.Add(Keyword(key, key == "scope" ? "who gets it (decision 212)" : BlockKeyDetail(key)));
                // Decisions 154 and 318: what a grant gains in play, a line trait's lines; never an
                // average, a type's (decision 328).
                foreach (var trait in shapes.TraitShapes)
                {
                    if (trait.Lines && !trait.SharedOnly)
                        items.Add(TraitItem(trait));
                }
            }
            else if (valueOf == "scope")
            {
                items.AddRange(Scopes());
            }
            else if (valueOf == DataReader.Include)
            {
                items.AddRange(Traits(zones: false));
            }
            return;
        }
        if (rest[1] == DataReader.Include)
            items.AddRange(Traits(zones: false));
        else if (Trait(rest[1]) is { Lines: true } lines)
            Fields(lines.Type, lines.Fields, rest[2..], valueOf, items);
    }

    // `{ has: furious }`, `{ min: satisfied, max: happy }`, `{ is: factions.goblin }`, nested in `not` and `any`.
    private void Condition(string[] rest, string? valueOf, List<CompletionItem> items)
    {
        var inner = rest.AsValueEnumerable().SkipWhile(static key => key is "not" or "any").ToArray();
        if (inner.Length == 1 && valueOf is null)
            valueOf = inner[0]; // `has:` with its ids as a block list below it
        else if (inner.Length > 0)
            return;
        switch (valueOf)
        {
            case null:
                foreach (var key in ConditionKeys)
                    items.Add(Keyword(key, "a condition"));
                break;
            case "has":
                items.AddRange(Traits(zones: true));
                break;
            case "min" or "max":
                items.AddRange(index.Zones.AsValueEnumerable().Select(z => Name(z, "a zone")).ToArray());
                break;
            case "is":
                items.AddRange(Qualified());
                break;
            case "stat":
                items.AddRange(Stats(parts: false));
                break;
            case "scope":
                items.AddRange(Scopes());
                break;
        }
    }

    private CompletionItem[] Ids(Type section)
    {
        var shape = shapes.Sections.AsValueEnumerable().First(s => s.Type == section);
        return [.. index.Entries(shape.Key).AsValueEnumerable().Select(id => Name(id, $"in `{shape.Key}`"))];
    }

    private CompletionItem[] Keys(string trait) =>
        [
            .. index
                .TraitKeys(trait)
                .AsValueEnumerable()
                .Select(key => Name(key, $"a key of `{trait}`{(Trait(trait)?.KeyedBy is { } by ? $", a {by}" : "")}")),
        ];

    private List<CompletionItem> Traits(bool zones)
    {
        var section = TraitEntry.Section.Key;
        List<CompletionItem> items =
        [
            .. index.Entries(section).AsValueEnumerable().Select(t => Name(t, "a named trait")),
        ];
        if (zones)
            items.AddRange(index.Zones.AsValueEnumerable().Select(z => Name(z, "a zone's trait")).ToArray());
        return items;
    }

    // `hunger.value`: a named trait's stat, by its trait and its name (decisions 276 and 304); with its parts for a StatPath (decision 322).
    private List<CompletionItem> Stats(bool parts)
    {
        var items = new List<CompletionItem>();
        foreach (var stat in index.Stats)
        {
            items.Add(Name(stat, "a stat"));
            if (!parts)
                continue;
            foreach (var part in StatParts)
                items.Add(Name($"{stat}.{part}", $"the stat's {part}"));
        }
        return items;
    }

    // `factions.goblin`: an entry of a chain named with its section (decision 206).
    private List<CompletionItem> Qualified()
    {
        var items = new List<CompletionItem>();
        foreach (var section in shapes.Sections)
        {
            if (!section.OfTemplates)
                continue;
            items.AddRange(
                index
                    .Entries(section.Key)
                    .AsValueEnumerable()
                    .Select(id => Name($"{section.Key}.{id}", $"an entry of `{section.Key}`"))
                    .ToArray()
            );
        }
        return items;
    }

    // `self`, `type`, each section's scope word, then templates with their section (decision 205).
    private List<CompletionItem> Scopes()
    {
        List<CompletionItem> items =
        [
            Keyword("self", "the subject itself (the default)"),
            Keyword("type", "the subject's own type"),
        ];
        foreach (var section in shapes.Sections)
        {
            if (section.Scope is { } scope)
                items.Add(Keyword(scope, $"the subject's level of `{section.Key}`"));
        }
        items.AddRange(Qualified());
        return items;
    }

    // A named trait's own `stacks` (decision 264).
    private static string TraitStacks => TraitEntry.FieldName(nameof(TraitEntry.Stacks));

    private static string ExtraDetail(string key) =>
        key switch
        {
            StatData.From => "the zone's lower bound, on its stat",
            _ when key == StatData.Trait.Key => "the trait's stats, each named (decision 304)",
            _ when key == TraitStacks =>
                "the most times its modifiers count on an entity, its types' stacks included: every source but effects once, each stack once more (decisions 264, 351 and 353)",
            _ => "what it shows",
        };

    private static string BlockKeyDetail(string key) =>
        key switch
        {
            DataReader.Include => "named traits it includes (decision 165)",
            _ => "conditional traits (decision 196)",
        };

    private static CompletionItem Keyword(string key, string detail) => new(key, CompletionKind.Keyword, detail, "");

    private static CompletionItem Name(string name, string detail) => new(name, CompletionKind.Name, detail, "");

    private CompletionItem SectionItem(SectionShape section) =>
        new(
            section.Key,
            CompletionKind.Section,
            section.Single ? "a section, one block" : "a section of entries keyed by id",
            docs.Of(section.Type)
        );

    private CompletionItem TraitItem(TraitShape trait)
    {
        var on = trait
            .On.AsValueEnumerable()
            .Select(type => Section(type)?.Key ?? type.Name)
            .Select(static key => $"`{key}`")
            .JoinToString(", ");
        var detail =
            trait.KeyedBy is { } by ? $"a trait, one entry per {by}"
            : trait.Lines ? $"a trait, a list of {trait.LineNoun}s that add up (decision 318)"
            : "a trait";
        var notes = new List<string>
        {
            trait.SharedOnly ? "Only in a type's `shared` block (decision 328)."
            : trait.On.Count == 0 ? "In any block."
            : $"On {on}.",
        };
        if (!trait.Bakes)
            notes.Add("No `Bake` yet: read and checked, not in the sim (decision 108).");
        if (docs.Of(trait.Type) is { Length: > 0 } doc)
            notes.Insert(0, doc);
        return new CompletionItem(trait.Key, CompletionKind.Trait, detail, string.Join("\n\n", notes));
    }

    private SectionShape? Section(Type type) => shapes.Sections.AsValueEnumerable().FirstOrDefault(s => s.Type == type);

    // A field's key, or each of a choice's (decision 324).
    private CompletionItem[] FieldItems(Type owner, FieldShape field) =>
        field
            .Names.AsValueEnumerable()
            .Select(key => new CompletionItem(
                key,
                CompletionKind.Field,
                field.Required ? field.Kind : $"{field.Kind} (optional)",
                docs.Of(owner, field.Member)
            ))
            .ToArray();
}
