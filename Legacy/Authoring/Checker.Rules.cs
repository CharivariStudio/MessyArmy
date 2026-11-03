using YamlDotNet.RepresentationModel;

namespace Messy.Authoring;

public sealed partial class Checker
{
    private static readonly string[] UnitChain = [Schema.Families, Schema.Factions, Schema.Units];

    // ---------------------------------------------------------------- states

    private void CollectLevels()
    {
        foreach (var state in _doc.Entries(Schema.States))
        {
            if (Yaml.Get(state.Node, "levels") is not YamlMappingNode levels) continue;
            foreach (var (name, keyNode, _) in Yaml.Pairs(levels))
                if (!_levels.TryAdd(name, keyNode))
                    _d.Error(keyNode, $"states.{state.Id}: level `{name}` is already a level of another state");
        }
    }

    private void CheckStates()
    {
        if (_doc.Section(Schema.States) is not { } section) return;
        if (AsMap(section, "states") is null) return;
        foreach (var state in _doc.Entries(Schema.States))
        {
            var what = $"states.{state.Id}";
            Fields(state.Node, ["stat", "margin", "levels", "while"], what);
            if (Yaml.Get(state.Node, "stat") is { } stat) StatPath(stat, $"{what}.stat");
            else _d.Error(state.KeyNode, $"{what}: missing `stat`");
            if (Yaml.Get(state.Node, "margin") is { } margin) Number(margin, UnitKind.NeedPercent, $"{what}.margin");
            if (Yaml.Get(state.Node, "while") is { } whileNode) While(whileNode, $"{what}.while");

            if (Yaml.Get(state.Node, "levels") is not { } levelsNode)
            {
                _d.Error(state.KeyNode, $"{what}: missing `levels`");
                continue;
            }
            if (AsMap(levelsNode, $"{what}.levels") is not { } levels) continue;
            long? previous = null;
            foreach (var (name, _, value) in Yaml.Pairs(levels))
            {
                var bound = Number(value, UnitKind.NeedPercent, $"{what}.levels.{name}");
                if (bound is null) continue;
                if (previous is null && bound != 0)
                    _d.Error(value, $"{what}: the first level must start at 0 (the stat's minimum)");
                if (previous is not null && bound <= previous)
                    _d.Error(value, $"{what}: level `{name}` must start above the level before it");
                previous = bound;
            }
        }
    }

    // ---------------------------------------------------------------- traits

    private void Traits(YamlNode node, HostLevel host, string what)
    {
        if (AsMap(node, what) is not { } traits) return;
        foreach (var (key, keyNode, value) in Yaml.Pairs(traits))
        {
            var at = $"{what}.{key}";
            if (key.StartsWith("on_", StringComparison.Ordinal))
            {
                HostEvent(keyNode, key[3..], what);
                Effects(value, at);
                continue;
            }
            if (key == "include")
            {
                // Named traits (decisions 165 to 167): the new loader checks them; here, only the shape.
                AsSeq(value, at);
                continue;
            }
            if (!Vocabulary.Traits.TryGetValue(key, out var word))
            {
                _d.Error(keyNode, $"{what}: unknown trait `{key}`");
                continue;
            }
            Use(word);
            if (word.Stateful && host == HostLevel.TypeLevel)
                _d.Error(keyNode, $"{what}: `{key}` holds per-entity state, so it can't go on a type-level host " +
                                  "(families, factions, categories, resources)");
            if (word.Fields is not null && value is YamlMappingNode fields) Fields(fields, word.Fields, at);
            Trait(key, value, at);
        }
    }

    private void Trait(string name, YamlNode value, string what)
    {
        switch (name)
        {
            case "modifiers":
                if (AsSeq(value, what) is { } modifiers)
                    foreach (var m in modifiers.Children) Modifier(m, what);
                break;
            case "while":
                While(value, what);
                break;
            case "destructible":
                Ints(value, what, "health", "defense");
                break;
            case "combatant":
                Ints(value, what, "attack");
                break;
            case "builder" or "harvester":
                Ints(value, what, "rate");
                break;
            case "carrier":
                Ints(value, what, "weight");
                break;
            case "respawn":
                Ints(value, what, "max_deaths");
                break;
            case "mobile":
                if (AsMap(value, what) is { } mobile && Yaml.Get(mobile, "speed") is { } speed)
                    Number(speed, UnitKind.TilesPerSecond, $"{what}.speed");
                break;
            case "needs":
                Needs(value, what);
                break;
            case "digests":
                if (AsMap(value, what) is { } digests)
                {
                    if (Yaml.Get(digests, "after") is { } after) Duration(after, $"{what}.after");
                    if (Yaml.Get(digests, "waste") is { } waste) Ref(waste, Schema.MapObjects, $"{what}.waste");
                }
                break;
            case "slots":
                CountMap(value, Schema.Categories, what);
                break;
            case "storage":
                Storage(value, what);
                break;
            case "constructible":
                Constructible(value, what);
                break;
            case "workplace":
                Workplace(value, what);
                break;
            case "producer":
                Producer(value, what);
                break;
            case "restores":
                if (AsMap(value, what) is { } restores)
                {
                    if (Yaml.Get(restores, "needs") is { } needs && AsMap(needs, $"{what}.needs") is { } map)
                        foreach (var (need, _, rate) in Yaml.Pairs(map))
                            Number(rate, UnitKind.NeedPercent, $"{what}.needs.{need}");
                    if (Yaml.Get(restores, "users") is { } users) Number(users, UnitKind.Integer, $"{what}.users");
                }
                break;
            case "drain":
                if (AsSeq(value, what) is { } drains)
                    foreach (var d in drains.Children)
                    {
                        if (AsMap(d, what) is not { } drain) continue;
                        Fields(drain, ["stat", "amount", "every"], what);
                        var kind = Yaml.Get(drain, "stat") is { } stat ? StatPath(stat, $"{what}.stat") : UnitKind.Integer;
                        if (Yaml.Get(drain, "amount") is { } amount) Number(amount, kind, $"{what}.amount");
                        if (Yaml.Get(drain, "every") is { } every) Duration(every, $"{what}.every");
                    }
                break;
            case "aura":
                if (AsMap(value, what) is { } aura)
                {
                    if (Yaml.Get(aura, "radius") is { } radius) Number(radius, UnitKind.Tiles, $"{what}.radius");
                    if (Yaml.Get(aura, "only_if") is { } onlyIf) Condition(onlyIf, $"{what}.only_if");
                    if (Yaml.Get(aura, "grants") is { } grants) Traits(grants, HostLevel.Instance, $"{what}.grants");
                }
                break;
            case "harvestable":
                if (AsMap(value, what) is { } harvestable)
                {
                    if (Yaml.Get(harvestable, "points") is { } points) Number(points, UnitKind.Integer, $"{what}.points");
                    if (Yaml.Get(harvestable, "only_if") is { } onlyIf) Condition(onlyIf, $"{what}.only_if");
                }
                break;
            case "edible":
                if (AsMap(value, what) is { } edible && Yaml.Get(edible, "nutrition") is { } nutrition)
                    Number(nutrition, UnitKind.NeedPercent, $"{what}.nutrition");
                break;
            case "use":
                if (AsMap(value, what) is { } use)
                {
                    if (Yaml.Get(use, "targets") is { } targets) RefList(targets, Schema.MapObjects, $"{what}.targets");
                    if (Yaml.Get(use, "points") is { } points) Number(points, UnitKind.Integer, $"{what}.points");
                }
                break;
            case "unlocks" or "unlocks_meta":
                AsSeq(value, what);
                break;
            case "lucky_expedition" or "lucky_loot":
                if (AsMap(value, what) is { } lucky && Yaml.Get(lucky, "percent") is { } percent)
                    Percent(percent, $"{what}.percent");
                break;
        }
    }

    private void Ints(YamlNode value, string what, params string[] fields)
    {
        if (AsMap(value, what) is not { } map) return;
        foreach (var field in fields)
            if (Yaml.Get(map, field) is { } v) Number(v, UnitKind.Integer, $"{what}.{field}");
    }

    private void Needs(YamlNode value, string what)
    {
        if (AsMap(value, what) is not { } needs) return;
        foreach (var (need, _, spec) in Yaml.Pairs(needs))
        {
            var at = $"{what}.{need}";
            if (AsMap(spec, at) is not { } map) continue;
            Fields(map, ["start", "decay"], at);
            if (Yaml.Get(map, "start") is { } start) Number(start, UnitKind.NeedPercent, $"{at}.start");
            if (Yaml.Get(map, "decay") is { } decay) Rate(decay, UnitKind.NeedPercent, $"{at}.decay");
        }
    }

    private void Storage(YamlNode value, string what)
    {
        if (AsMap(value, what) is not { } storage) return;
        if (Yaml.Get(storage, "capacity") is { } capacity) Number(capacity, UnitKind.Integer, $"{what}.capacity");
        if (Yaml.Get(storage, "start") is { } start) CountMap(start, Schema.Resources, $"{what}.start");
        if (Yaml.Get(storage, "refill") is { } refill) Rate(refill, UnitKind.Integer, $"{what}.refill");
        if (Yaml.Get(storage, "grows") is { } grows) Duration(grows, $"{what}.grows");
        if (Yaml.Get(storage, "camp") is { } camp) Bool(camp, $"{what}.camp");
        if (Yaml.Get(storage, "refill") is not null && Yaml.Get(storage, "start") is null)
            _d.Error(value, $"{what}: `refill` refills up to `start`, so it needs a `start`");
    }

    private void Constructible(YamlNode value, string what)
    {
        if (AsMap(value, what) is not { } constructible) return;
        if (Yaml.Get(constructible, "points") is { } points) Number(points, UnitKind.Integer, $"{what}.points");
        if (Yaml.Get(constructible, "builders") is { } builders) Number(builders, UnitKind.Integer, $"{what}.builders");
        if (Yaml.Get(constructible, "requires") is { } requiresNode && AsMap(requiresNode, $"{what}.requires") is { } requires)
        {
            Fields(requires, ["families", "resources"], $"{what}.requires");
            if (Yaml.Get(requires, "families") is { } families) CountMap(families, Schema.Families, $"{what}.requires.families");
            if (Yaml.Get(requires, "resources") is { } resources) CountMap(resources, Schema.Resources, $"{what}.requires.resources");
        }
    }

    private void Workplace(YamlNode value, string what)
    {
        if (AsMap(value, what) is not { } workplace) return;
        if (Yaml.Get(workplace, "workers") is { } workers)
        {
            if (workers is YamlMappingNode byKind)
                CountMap(byKind, Schema.Families, $"{what}.workers", Schema.Factions, Schema.Units);
            else
                Number(workers, UnitKind.Integer, $"{what}.workers");
        }
        if (Yaml.Get(workplace, "gathers") is { } gathers) RefList(gathers, Schema.MapObjects, $"{what}.gathers");
        if (Yaml.Get(workplace, "hauls") is { } hauls) Bool(hauls, $"{what}.hauls");
        if (Yaml.Get(workplace, "radius") is { } radius) Number(radius, UnitKind.Tiles, $"{what}.radius");
        var reaches = Yaml.Get(workplace, "gathers") is not null || Yaml.Get(workplace, "hauls") is not null;
        if (reaches && Yaml.Get(workplace, "radius") is null)
            _d.Error(value, $"{what}: `gathers` and `hauls` need a `radius`");
    }

    private void Producer(YamlNode value, string what)
    {
        if (AsMap(value, what) is not { } outputs) return;
        foreach (var (output, keyNode, spec) in Yaml.Pairs(outputs))
        {
            var at = $"{what}.{output}";
            RefAny(keyNode, [Schema.Resources, Schema.MapObjects], what);
            if (AsMap(spec, at) is not { } recipe) continue;
            Fields(recipe, ["points", "requires"], at);
            if (Yaml.Get(recipe, "points") is { } points) Number(points, UnitKind.Integer, $"{at}.points");
            else _d.Error(keyNode, $"{at}: missing `points`");
            if (Yaml.Get(recipe, "requires") is { } requiresNode && AsMap(requiresNode, $"{at}.requires") is { } requires)
            {
                Fields(requires, ["resources"], $"{at}.requires");
                if (Yaml.Get(requires, "resources") is { } resources)
                    CountMap(resources, Schema.Resources, $"{at}.requires.resources");
            }
        }
    }

    private void Modifier(YamlNode node, string what)
    {
        if (AsMap(node, what) is not { } modifier) return;
        Fields(modifier, ["stat", "flat", "percent", "scope"], what);
        var kind = Yaml.Get(modifier, "stat") is { } stat ? StatPath(stat, $"{what}.stat") : UnitKind.Integer;
        if (Yaml.Get(modifier, "stat") is null) _d.Error(node, $"{what}: a modifier needs a `stat`");
        var flat = Yaml.Get(modifier, "flat");
        var percent = Yaml.Get(modifier, "percent");
        if ((flat is null) == (percent is null))
            _d.Error(node, $"{what}: a modifier has either `flat` or `percent`");
        if (flat is not null) Number(flat, kind, $"{what}.flat");
        if (percent is not null) Number(percent, UnitKind.Integer, $"{what}.percent");
        if (Yaml.Get(modifier, "scope") is { } scope) Scope(scope, $"{what}.scope");
    }

    private void While(YamlNode node, string what)
    {
        if (AsSeq(node, what) is not { } list) return;
        foreach (var item in list.Children)
        {
            if (AsMap(item, what) is not { } entry) continue;
            Fields(entry, ["when", "grants"], what);
            if (Yaml.Get(entry, "when") is { } when) Condition(when, $"{what}.when");
            else _d.Error(item, $"{what}: missing `when`");
            if (Yaml.Get(entry, "grants") is not { } grants)
            {
                _d.Error(item, $"{what}: missing `grants`");
                continue;
            }
            // Decision 212: a block, or a list of blocks, each with its receiver; decision 211: `stacks`.
            IEnumerable<YamlNode> blocks = grants is YamlSequenceNode many ? many.Children : [grants];
            foreach (var block in blocks)
            {
                if (AsMap(block, $"{what}.grants") is not { } map) continue;
                if (Yaml.Get(map, "scope") is { } scope) Scope(scope, $"{what}.grants.scope");
                if (Yaml.Get(map, "stacks") is { } stacks) Number(stacks, UnitKind.Integer, $"{what}.grants.stacks");
                var words = new YamlMappingNode();
                foreach (var (key, keyNode, value) in Yaml.Pairs(map))
                {
                    if (key is not ("scope" or "stacks")) words.Add(keyNode, value);
                }
                Traits(words, HostLevel.Instance, $"{what}.grants");
            }
        }
    }

    /// <summary>Checks `trait.field` and returns the unit its values use.</summary>
    private UnitKind StatPath(YamlNode node, string what)
    {
        var path = Yaml.Str(node) ?? "";
        var trait = path.Split('.')[0];
        if (!path.Contains('.') || !Vocabulary.Traits.ContainsKey(trait))
            _d.Warning(node, $"{what}: `{path}` is not a stat of a known trait (trait.field)");
        return trait == "needs" ? UnitKind.NeedPercent : UnitKind.Integer;
    }

    // Decisions 205 and 206: an entry named with its section (`factions.goblin`), never ambiguous.
    private void Qualified(YamlNode node, IReadOnlyList<string> sections, string what)
    {
        var text = Yaml.Str(node);
        var dot = text?.IndexOf('.', StringComparison.Ordinal) ?? -1;
        if (text is not null && dot > 0 && sections.Contains(text[..dot]) && Has(text[..dot], text[(dot + 1)..])) return;
        _d.Error(node, $"{what}: `{text}` is not an entry named with its section ({string.Join(", ", sections.Select(s => $"`{s}.id`"))})");
    }

    // Decision 205: a level of the subject's chain, or a template named with its section.
    private void Scope(YamlNode node, string what)
    {
        string[] levels = ["self", "type", "faction", "family", "camp"];
        var text = Yaml.Str(node);
        if (text is not null && levels.Contains(text)) return;
        var dot = text?.IndexOf('.', StringComparison.Ordinal) ?? -1;
        if (text is not null && dot > 0 && text[..dot] is Schema.Units or Schema.Factions or Schema.Families
            && Has(text[..dot], text[(dot + 1)..])) return;
        _d.Error(node, $"{what}: `{text}` is not {string.Join(", ", levels.Select(l => $"`{l}`"))}, or a template named with its section (`factions.goblin`)");
    }

    // ---------------------------------------------------------------- events, conditions, effects

    private void HostEvent(YamlNode keyNode, string name, string what, bool asKey = true)
    {
        if (Vocabulary.HostEvents.TryGetValue(name, out var word))
        {
            Use(word);
            return;
        }
        if (IsLevelEvent(name)) return;
        _d.Error(keyNode, $"{what}: unknown event `{(asKey ? "on_" : "")}{name}`");
    }

    private void RequestEvent(YamlNode keyNode, string name, string what)
    {
        if (Vocabulary.RequestEvents.TryGetValue(name, out var word)) Use(word);
        else _d.Error(keyNode, $"{what}: unknown request event `on_{name}` (success, fail, decline, ignore)");
    }

    private bool IsLevelEvent(string name)
    {
        foreach (var prefix in Vocabulary.LevelEventPrefixes)
            if (name.StartsWith(prefix, StringComparison.Ordinal) && _levels.ContainsKey(name[prefix.Length..]))
                return true;
        return false;
    }

    private void Condition(YamlNode node, string what)
    {
        if (node is YamlSequenceNode all)
        {
            foreach (var item in all.Children) Condition(item, what);
            return;
        }
        if (AsMap(node, what) is not { } condition) return;
        if (condition.Children.Count == 0) _d.Error(node, $"{what}: empty condition");
        foreach (var (key, keyNode, value) in Yaml.Pairs(condition))
        {
            // A threshold (decisions 202 and 207): the new loader checks its stat, bound and margin.
            if (key is "stat" or "at_least" or "below" or "margin") continue;
            if (!Vocabulary.Conditions.TryGetValue(key, out var word))
            {
                _d.Error(keyNode, $"{what}: unknown condition `{key}`");
                continue;
            }
            Use(word);
            switch (key)
            {
                case "level" or "zone" or "has" or "min" or "max":   // `zone`, then `has`: the new loader's `level` (decisions 174 and 176)
                    var level = Yaml.Str(value) ?? "";
                    if (!_levels.ContainsKey(level)) _d.Error(value, $"{what}: unknown level `{level}`");
                    break;
                case "recruited":
                    foreach (var (_, idNode) in Yaml.IdOrList(value)) Ref(idNode, Schema.Factions, $"{what}.recruited");
                    break;
                case "is":
                    foreach (var (_, idNode) in Yaml.IdOrList(value)) Qualified(idNode, Schema.ChainSections, $"{what}.is");
                    break;
                case "held":
                    if (!Yaml.TryBool(value, out var held) || !held) _d.Error(value, $"{what}: write `held: true`");
                    break;
                case "not":
                    Condition(value, $"{what}.not");
                    break;
                case "scope":
                    Scope(value, $"{what}.scope");
                    break;
            }
        }
    }

    private void Effects(YamlNode node, string what)
    {
        if (AsSeq(node, what) is not { } effects) return;
        foreach (var item in effects.Children)
        {
            if (item is not YamlMappingNode { Children.Count: 1 } effect)
            {
                _d.Error(item, $"{what}: each effect is a one-key map like `- add: {{ ... }}`");
                continue;
            }
            var (key, keyNode, value) = Yaml.Pairs(effect).Single();
            if (!Vocabulary.Effects.TryGetValue(key, out var word))
            {
                _d.Error(keyNode, $"{what}: unknown effect `{key}`");
                continue;
            }
            Use(word);
            var at = $"{what}.{key}";
            if (AsMap(value, at) is not { } args) continue;
            Fields(args, word.Fields!, at);
            if (Yaml.Get(args, "chance") is { } chance) Percent(chance, $"{at}.chance");
            if (Yaml.Get(args, "scope") is { } scope) Scope(scope, $"{at}.scope");
            Effect(key, args, at);
        }
    }

    private void Effect(string key, YamlMappingNode args, string what)
    {
        switch (key)
        {
            case "add":
                Add(args, what);
                break;
            case "drop":
                var resource = Yaml.Get(args, "resource");
                var mapObject = Yaml.Get(args, "map_object");
                if ((resource is null) == (mapObject is null))
                    _d.Error(args, $"{what}: drop either a `resource` or a `map_object`");
                if (resource is not null) Ref(resource, Schema.Resources, $"{what}.resource");
                if (mapObject is not null) Ref(mapObject, Schema.MapObjects, $"{what}.map_object");
                if (Yaml.Get(args, "amount") is { } amount) Amount(amount, UnitKind.Integer, $"{what}.amount");
                break;
            case "kill" or "leave":
                if (Yaml.Get(args, "unit") is not null && Yaml.Get(args, "building") is not null)
                    _d.Error(args, $"{what}: `unit` or `building`, not both");
                if (Yaml.Get(args, "unit") is { } unit) RefAny(unit, [Schema.Units], $"{what}.unit", "any");
                if (Yaml.Get(args, "building") is { } building)
                    RefAny(building, [Schema.Buildings], $"{what}.building", "any");
                if (Yaml.Get(args, "count") is { } count) Number(count, UnitKind.Integer, $"{what}.count");
                if (Yaml.Get(args, "pick") is { } pick) OneOf(pick, $"{what}.pick", "random", "weakest");
                break;
            case "unlock":
                if (Yaml.Get(args, "units") is { } units) RefList(units, Schema.Units, $"{what}.units");
                if (Yaml.Get(args, "buildings") is { } buildings) RefList(buildings, Schema.Buildings, $"{what}.buildings");
                if (Yaml.Get(args, "factions") is { } factions) RefList(factions, Schema.Factions, $"{what}.factions");
                break;
            case "offer":
                if (Yaml.Get(args, "request") is { } request) Ref(request, Schema.Requests, $"{what}.request");
                else _d.Error(args, $"{what}: missing `request`");
                if (Yaml.Get(args, "after") is { } after) Duration(after, $"{what}.after");
                break;
        }
    }

    private void Add(YamlMappingNode args, string what)
    {
        var stat = Yaml.Get(args, "stat");
        var resource = Yaml.Get(args, "resource");
        var relation = Yaml.Get(args, "relation");
        if (new[] { stat, resource, relation }.Count(n => n is not null) != 1)
        {
            _d.Error(args, $"{what}: add exactly one of `stat`, `resource` or `relation`");
            return;
        }
        var amount = Yaml.Get(args, "amount");
        var flat = Yaml.Get(args, "flat");
        var percent = Yaml.Get(args, "percent");
        if (stat is not null)
        {
            var kind = StatPath(stat, $"{what}.stat");
            if (new[] { amount, flat, percent }.Count(n => n is not null) != 1)
                _d.Error(args, $"{what}: a stat takes `amount` (once) or `flat`/`percent` (a modifier)");
            if (amount is not null) Amount(amount, kind, $"{what}.amount");
            if (flat is not null) Number(flat, kind, $"{what}.flat");
            if (percent is not null) Number(percent, UnitKind.Integer, $"{what}.percent");
            return;
        }
        if (flat is not null || percent is not null)
            _d.Error(args, $"{what}: `flat` and `percent` are modifiers, only for a `stat`");
        if (resource is not null) Ref(resource, Schema.Resources, $"{what}.resource");
        if (relation is not null) RefAny(relation, [Schema.Factions], $"{what}.relation", "chosen");
        if (amount is not null) Amount(amount, UnitKind.Integer, $"{what}.amount");
        else _d.Error(args, $"{what}: missing `amount`");
    }

    // ---------------------------------------------------------------- requests

    private void RequestField(string key, YamlNode value, string what)
    {
        switch (key)
        {
            case "from":
                if (Yaml.Str(value) is { } where)
                {
                    if (where is not ("camp" or "world")) _d.Error(value, $"{what} must be camp, world or {{ is: id }}");
                }
                else if (AsMap(value, what) is { } from)
                {
                    Fields(from, ["is"], what);
                    if (Yaml.Get(from, "is") is { } isNode)
                        foreach (var (_, idNode) in Yaml.IdOrList(isNode))
                            Qualified(idNode, Schema.ChainSections, $"{what}.is");
                }
                break;
            case "tone":
                OneOf(value, what, "bonus", "malus");
                break;
            case "trigger":
                Trigger(value, what);
                break;
            case "only_if" or "ends_if":
                Condition(value, what);
                break;
            case "goal":
                Goal(value, what);
                break;
            case "deadline":
                Duration(value, what);
                break;
            case "competes_for":
                if (AsSeq(value, what) is { } tags)
                    foreach (var tag in tags.Children)
                        if (tag is not YamlScalarNode) _d.Error(tag, $"{what}: tags are plain words");
                break;
            case "forced":
                Bool(value, what);
                break;
            case "options":
                RefList(value, Schema.Requests, what);
                break;
        }
    }

    private void Trigger(YamlNode value, string what)
    {
        if (AsMap(value, what) is not { } trigger) return;
        if (Yaml.Get(trigger, "event") is { } eventNode)
        {
            Fields(trigger, ["event"], what);
            var name = Yaml.Str(eventNode) ?? "";
            if (name.StartsWith("on_", StringComparison.Ordinal))
                _d.Error(eventNode, $"{what}: name the event without `on_`");
            else
                HostEvent(eventNode, name, what, asKey: false);
            return;
        }
        Fields(trigger, ["every", "chance"], what);
        if (Yaml.Get(trigger, "every") is { } every) Duration(every, $"{what}.every");
        else _d.Error(value, $"{what}: a trigger is `{{ event }}` or `{{ every, chance }}`");
        if (Yaml.Get(trigger, "chance") is { } chance) Percent(chance, $"{what}.chance");
    }

    private void Goal(YamlNode value, string what)
    {
        if (AsMap(value, what) is not { } goal) return;
        if (goal.Children.Count != 1)
        {
            _d.Error(value, $"{what}: one of `deliver`, `build` or `reach`");
            return;
        }
        var (key, keyNode, spec) = Yaml.Pairs(goal).Single();
        switch (key)
        {
            case "deliver":
                if (AsMap(spec, $"{what}.deliver") is not { } deliver) break;
                foreach (var (_, idNode, amount) in Yaml.Pairs(deliver))
                {
                    RefAny(idNode, [Schema.Resources, Schema.Categories], $"{what}.deliver");
                    Amount(amount, UnitKind.Integer, $"{what}.deliver");
                }
                break;
            case "build":
                CountMap(spec, Schema.Buildings, $"{what}.build");
                break;
            case "reach":
                Condition(spec, $"{what}.reach");
                break;
            default:
                _d.Error(keyNode, $"{what}: unknown goal `{key}` (deliver, build, reach)");
                break;
        }
    }
}
