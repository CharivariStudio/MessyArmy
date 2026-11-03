using Messy.Core.Defs;
using YamlDotNet.RepresentationModel;

namespace Messy.Authoring;

public sealed partial class Baker
{
    // ---------------------------------------------------------------- traits

    private TraitSet Traits(YamlNode node)
    {
        var traits = new List<TraitDef>();
        var events = new Dictionary<EventKey, IReadOnlyList<EffectDef>>();
        foreach (var (key, _, value) in Yaml.Pairs((YamlMappingNode)node))
        {
            if (key.StartsWith("on_", StringComparison.Ordinal))
                events[Event(key[3..])] = Effects(value);
            else
                traits.Add(Trait(key, value));
        }
        return new TraitSet(traits, events);
    }

    private TraitDef Trait(string name, YamlNode value)
    {
        var map = value as YamlMappingNode;
        int Field(string key, UnitKind kind = UnitKind.Integer) => OptInt(map!, key, kind) ?? 0;

        switch (name)
        {
            case "modifiers":
                return new ModifiersDef(((YamlSequenceNode)value).Children.Select(Modifier).ToList());
            case "while":
                return new WhileListDef(While(value));
            case "destructible":
                return new DestructibleDef(Field("health"), Field("defense"));
            case "combatant":
                return new CombatantDef(Field("attack"));
            case "mobile":
                return new MobileDef(Field("speed", UnitKind.TilesPerSecond));
            case "builder":
                return new BuilderDef(Field("rate"));
            case "harvester":
                return new HarvesterDef(Field("rate"));
            case "carrier":
                return new CarrierDef(Field("weight"));
            case "respawn":
                return new RespawnDef(Field("max_deaths"));
            case "needs":
                return new NeedsDef(Yaml.Pairs(map!).Select(p =>
                {
                    var need = (YamlMappingNode)p.Value;
                    return new NeedDef(p.Key, OptInt(need, "start", UnitKind.NeedPercent) ?? 0,
                        Yaml.Get(need, "decay") is { } decay ? Rate(decay, UnitKind.NeedPercent) : null);
                }).ToList());
            case "digests":
                return new DigestsDef(OptTicks(map!, "after") ?? 0,
                    Id<MapObjectDef>(Yaml.Get(map!, "waste")!, Schema.MapObjects));
            case "slots":
                return new SlotsDef(CountMap<CategoryDef>(value, Schema.Categories));
            case "storage":
                return new StorageDef(
                    OptInt(map!, "capacity"),
                    Yaml.Get(map!, "start") is { } start ? CountMap<ResourceDef>(start, Schema.Resources) : new Dictionary<Id<ResourceDef>, int>(),
                    Yaml.Get(map!, "refill") is { } refill ? Rate(refill, UnitKind.Integer) : null,
                    OptTicks(map!, "grows"),
                    Bool(Yaml.Get(map!, "camp")));
            case "constructible":
            {
                var requires = Yaml.Get(map!, "requires") as YamlMappingNode;
                return new ConstructibleDef(
                    Field("points"),
                    OptInt(map!, "builders"),
                    requires is not null && Yaml.Get(requires, "families") is { } f ? CountMap<FamilyDef>(f, Schema.Families) : new Dictionary<Id<FamilyDef>, int>(),
                    requires is not null && Yaml.Get(requires, "resources") is { } r ? CountMap<ResourceDef>(r, Schema.Resources) : new Dictionary<Id<ResourceDef>, int>());
            }
            case "workplace":
            {
                var workers = Yaml.Get(map!, "workers");
                var byKind = new Dictionary<ChainRef, int>();
                if (workers is YamlMappingNode kinds)
                    foreach (var (key, _, count) in Yaml.Pairs(kinds))
                        byKind[UnitChainRef(key)] = Int(count);
                return new WorkplaceDef(
                    workers is YamlScalarNode ? Int(workers) : 0,
                    byKind,
                    Yaml.Get(map!, "gathers") is { } g ? IdList<MapObjectDef>(g, Schema.MapObjects) : [],
                    Bool(Yaml.Get(map!, "hauls")),
                    Field("radius", UnitKind.Tiles));
            }
            case "producer":
                return new ProducerDef(Yaml.Pairs(map!).Select(p =>
                {
                    var recipe = (YamlMappingNode)p.Value;
                    var requires = Yaml.Get(recipe, "requires") as YamlMappingNode;
                    return new RecipeDef(
                        Thing(p.Key),
                        OptInt(recipe, "points") ?? 0,
                        requires is not null && Yaml.Get(requires, "resources") is { } r ? CountMap<ResourceDef>(r, Schema.Resources) : new Dictionary<Id<ResourceDef>, int>());
                }).ToList());
            case "restores":
                return new RestoresDef(
                    Yaml.Get(map!, "needs") is YamlMappingNode needs
                        ? Yaml.Pairs(needs).ToDictionary(p => p.Key, p => Int(p.Value, UnitKind.NeedPercent))
                        : new Dictionary<string, int>(),
                    Field("users"));
            case "drain":
                return new DrainDef(((YamlSequenceNode)value).Children.Select(item =>
                {
                    var drain = (YamlMappingNode)item;
                    var stat = Stat(Yaml.Get(drain, "stat")!);
                    return new DrainItem(stat, Long(Yaml.Get(drain, "amount")!, StatKind(stat)), OptTicks(drain, "every") ?? 0);
                }).ToList());
            case "aura":
                return new AuraDef(
                    Field("radius", UnitKind.Tiles),
                    Yaml.Get(map!, "only_if") is { } auraIf ? Condition(auraIf) : null,
                    Yaml.Get(map!, "grants") is { } grants ? Traits(grants) : TraitSet.Empty);
            case "harvestable":
                return new HarvestableDef(Field("points"), Yaml.Get(map!, "only_if") is { } onlyIf ? Condition(onlyIf) : null);
            case "edible":
                return new EdibleDef(Field("nutrition", UnitKind.NeedPercent));
            case "use":
                return new UseDef(
                    Yaml.Get(map!, "targets") is { } targets ? IdList<MapObjectDef>(targets, Schema.MapObjects) : [],
                    Field("points"));
            case "unlocks":
                return new UnlocksDef(((YamlSequenceNode)value).Children.Select(n => Yaml.Str(n) ?? "").ToList());
            case "unlocks_meta":
                return new UnlocksMetaDef(((YamlSequenceNode)value).Children.Select(n => Yaml.Str(n) ?? "").ToList());
            case "lucky_expedition":
                return new LuckyExpeditionDef(Field("percent"));
            case "lucky_loot":
                return new LuckyLootDef(Yaml.Str(Yaml.Get(map!, "source")) ?? "", Field("percent"));
            default:
                throw new InvalidOperationException(
                    $"trait `{name}` is in the vocabulary but the baker doesn't know it; add it to Baker.Trait");
        }
    }

    /// <summary>A `workers` key: the first of family, faction or unit that has it.</summary>
    private ChainRef UnitChainRef(string key) => Chain(key).First(r => r.Kind is DefKind.Family or DefKind.Faction or DefKind.Unit);

    private ThingRef Thing(string key) => _index[Schema.Resources].TryGetValue(key, out var r)
        ? new ThingRef(false, r)
        : new ThingRef(true, Index(Schema.MapObjects, key));

    private ModifierDef Modifier(YamlNode node)
    {
        var map = (YamlMappingNode)node;
        var stat = Stat(Yaml.Get(map, "stat")!);
        var percent = Yaml.Get(map, "percent");
        return new ModifierDef(
            stat,
            percent is null ? Long(Yaml.Get(map, "flat")!, StatKind(stat)) : 0,
            percent is null ? 0 : Int(percent),
            percent is not null,
            Scope(Yaml.Get(map, "scope")));
    }

    private List<WhileDef> While(YamlNode node) => ((YamlSequenceNode)node).Children.Select(item =>
    {
        var map = (YamlMappingNode)item;
        return new WhileDef(Condition(Yaml.Get(map, "when")!), Scope(Yaml.Get(map, "scope")), Traits(Yaml.Get(map, "grants")!));
    }).ToList();

    // ---------------------------------------------------------------- events

    private EventKey Event(string name)
    {
        foreach (var (prefix, kind) in LevelEventKinds)
            if (name.StartsWith(prefix, StringComparison.Ordinal) && _levels.TryGetValue(name[prefix.Length..], out var level))
                return new EventKey(kind, level);
        return new EventKey(name switch
        {
            "die" => EventKind.Die,
            "shit" => EventKind.Shit,
            "eaten" => EventKind.Eaten,
            "used" => EventKind.Used,
            "empty" => EventKind.Empty,
            "harvested" => EventKind.Harvested,
            _ => throw new InvalidOperationException($"event `{name}` is checked but not baked; add it to Baker.Event"),
        });
    }

    // faction_ first: "faction_enter_x" must not be read as an `enter_` event.
    private static readonly (string Prefix, EventKind Kind)[] LevelEventKinds =
    [
        ("faction_enter_", EventKind.FactionEnter),
        ("faction_exit_", EventKind.FactionExit),
        ("enter_", EventKind.Enter),
        ("exit_", EventKind.Exit),
    ];

    private static RequestEvent RequestEventOf(string name) => name switch
    {
        "success" => RequestEvent.Success,
        "fail" => RequestEvent.Fail,
        "decline" => RequestEvent.Decline,
        "ignore" => RequestEvent.Ignore,
        _ => throw new InvalidOperationException($"request event `{name}` is checked but not baked"),
    };

    // ---------------------------------------------------------------- conditions

    private ConditionDef Condition(YamlNode node)
    {
        if (node is YamlSequenceNode all)
            return new AllOf(all.Children.Select(Condition).ToList());

        var map = (YamlMappingNode)node;
        var items = new List<ConditionDef>();
        string? level = null, min = null, max = null;
        foreach (var (key, _, value) in Yaml.Pairs(map))
        {
            switch (key)
            {
                case "level" or "zone" or "has": level = Yaml.Str(value); break;   // decisions 174 and 176
                case "min": min = Yaml.Str(value); break;
                case "max": max = Yaml.Str(value); break;
                case "recruited": items.Add(new Recruited(IdList<FactionDef>(value, Schema.Factions))); break;
                case "is": items.Add(new IsInChain(ChainList(value))); break;
                case "held": items.Add(new Held()); break;
                case "not": items.Add(new Not(Condition(value))); break;
            }
        }
        if (level is not null || min is not null || max is not null)
            items.Insert(0, LevelCondition(map, level, min, max));
        return items.Count == 1 ? items[0] : new AllOf(items);
    }

    private ConditionDef LevelCondition(YamlMappingNode map, string? level, string? min, string? max)
    {
        var scope = Scope(Yaml.Get(map, "scope"));
        if (level is not null)
        {
            var at = _levels[level];
            return new LevelIn(at.State, at.Level, at.Level, scope);
        }
        var low = min is null ? (LevelRef?)null : _levels[min];
        var high = max is null ? (LevelRef?)null : _levels[max];
        var state = (low ?? high)!.Value.State;
        if (low is not null && high is not null && low.Value.State != high.Value.State)
            _d.Error(map, $"`min: {min}` and `max: {max}` are levels of different states");
        var top = (byte)(_states[state].Levels.Count - 1);
        return new LevelIn(state, low?.Level ?? 0, high?.Level ?? top, scope);
    }

    // ---------------------------------------------------------------- effects

    private List<EffectDef> Effects(YamlNode node) =>
        ((YamlSequenceNode)node).Children.Select(item =>
        {
            var (key, _, value) = Yaml.Pairs((YamlMappingNode)item).Single();
            var args = (YamlMappingNode)value;
            return Effect(key, args) with
            {
                Chance = OptInt(args, "chance") ?? 100,
                Scope = Scope(Yaml.Get(args, "scope")),
            };
        }).ToList();

    private EffectDef Effect(string key, YamlMappingNode args)
    {
        switch (key)
        {
            case "add":
            {
                if (Yaml.Get(args, "stat") is { } statNode)
                {
                    var stat = Stat(statNode);
                    if (Yaml.Get(args, "amount") is { } amount) return new AddToStat(stat, Amount(amount, StatKind(stat)));
                    return new AddModifier(Modifier(args));
                }
                var value = Amount(Yaml.Get(args, "amount")!, UnitKind.Integer);
                if (Yaml.Get(args, "resource") is { } resource)
                    return new AddResource(Id<ResourceDef>(resource, Schema.Resources), value);
                var relation = Yaml.Str(Yaml.Get(args, "relation"));
                return new AddRelation(relation == "chosen" ? null : new Id<FactionDef>(Index(Schema.Factions, relation!)), value);
            }
            case "drop":
            {
                var thing = Yaml.Get(args, "resource") is { } r
                    ? new ThingRef(false, Index(Schema.Resources, Yaml.Str(r)!))
                    : new ThingRef(true, Index(Schema.MapObjects, Yaml.Str(Yaml.Get(args, "map_object"))!));
                var amount = Yaml.Get(args, "amount") is { } a ? Amount(a, UnitKind.Integer) : Core.Defs.Amount.Fixed(1);
                return new Drop(thing, amount);
            }
            case "kill" or "leave":
            {
                var (target, section) = Yaml.Get(args, "unit") is not null ? (TargetKind.Unit, Schema.Units)
                    : Yaml.Get(args, "building") is not null ? (TargetKind.Building, Schema.Buildings)
                    : (TargetKind.Subject, "");
                var id = target == TargetKind.Subject ? null : Yaml.Str(Yaml.Get(args, target == TargetKind.Unit ? "unit" : "building"));
                return new RemoveTarget(
                    key == "leave",
                    target,
                    id is null or "any" ? null : Index(section, id),
                    OptInt(args, "count") ?? 1,
                    Yaml.Str(Yaml.Get(args, "pick")) == "weakest" ? Pick.Weakest : Pick.Random);
            }
            case "unlock":
                return new Unlock(
                    Yaml.Get(args, "units") is { } u ? IdList<UnitDef>(u, Schema.Units) : [],
                    Yaml.Get(args, "buildings") is { } b ? IdList<BuildingDef>(b, Schema.Buildings) : [],
                    Yaml.Get(args, "factions") is { } f ? IdList<FactionDef>(f, Schema.Factions) : []);
            case "offer":
                return new Offer(Id<RequestDef>(Yaml.Get(args, "request")!, Schema.Requests), OptTicks(args, "after") ?? 0);
            case "game_over":
                return new GameOver();
            default:
                throw new InvalidOperationException($"effect `{key}` is checked but not baked; add it to Baker.Effect");
        }
    }

    // ---------------------------------------------------------------- requests

    private RequestDef BuildRequest(Entry e, ushort index)
    {
        var fields = MergedFields(e);
        YamlNode? F(string key) => fields.GetValueOrDefault(key);

        var events = new Dictionary<RequestEvent, IReadOnlyList<EffectDef>>();
        foreach (var (key, value) in fields)
            if (key.StartsWith("on_", StringComparison.Ordinal))
                events[RequestEventOf(key[3..])] = Effects(value);

        return new RequestDef
        {
            Key = e.Id,
            Index = index,
            Name = AuthoredText.Parse(Yaml.Str(F("name"))),
            Description = AuthoredText.Parse(Yaml.Str(F("description"))),
            From = From(F("from")),
            Tone = Yaml.Str(F("tone")) switch { "bonus" => Tone.Bonus, "malus" => Tone.Malus, _ => Tone.None },
            Trigger = F("trigger") is YamlMappingNode t ? Trigger(t) : null,
            OnlyIf = F("only_if") is { } onlyIf ? Condition(onlyIf) : null,
            Goal = F("goal") is YamlMappingNode g ? Goal(g) : null,
            DeadlineTicks = F("deadline") is { } deadline ? Ticks(deadline) : null,
            CompetesFor = F("competes_for") is YamlSequenceNode tags ? tags.Children.Select(n => Yaml.Str(n)!).ToList() : [],
            EndsIf = F("ends_if") is { } endsIf ? Condition(endsIf) : null,
            Forced = Bool(F("forced")),
            Options = F("options") is { } options ? IdList<RequestDef>(options, Schema.Requests) : [],
            Events = events,
        };
    }

    /// <summary>The request's fields over its template chain's: each field replaces the template's.</summary>
    private Dictionary<string, YamlNode> MergedFields(Entry request)
    {
        var chain = new List<YamlMappingNode> { request.Node };
        var templates = _doc.Entries(Schema.Templates).ToDictionary(t => t.Id);
        for (var parent = Yaml.Str(Yaml.Get(request.Node, "is")); parent is not null;)
        {
            var template = templates[parent];
            chain.Add(template.Node);
            parent = Yaml.Str(Yaml.Get(template.Node, "is"));
        }

        var fields = new Dictionary<string, YamlNode>();
        for (var i = chain.Count - 1; i >= 0; i--)
            foreach (var (key, _, value) in Yaml.Pairs(chain[i]))
                if (key != "is")
                    fields[key] = value;
        return fields;
    }

    private FromDef From(YamlNode? node) => node switch
    {
        null => FromDef.None,
        YamlMappingNode map => new FromDef(FromKind.Chain, ChainList(Yaml.Get(map, "is")!)),
        _ => Yaml.Str(node) == "camp" ? new FromDef(FromKind.Camp, []) : new FromDef(FromKind.World, []),
    };

    private TriggerDef Trigger(YamlMappingNode map) => Yaml.Get(map, "event") is { } eventNode
        ? new EventTrigger(Event(Yaml.Str(eventNode)!))
        : new TimerTrigger(OptTicks(map, "every") ?? 0, OptInt(map, "chance") ?? 100);

    private GoalDef Goal(YamlMappingNode map)
    {
        var (key, _, spec) = Yaml.Pairs(map).Single();
        return key switch
        {
            "deliver" => new DeliverGoal(Yaml.Pairs((YamlMappingNode)spec).ToDictionary(
                p => _index[Schema.Resources].TryGetValue(p.Key, out var r)
                    ? new ResourceOrCategory(false, r)
                    : new ResourceOrCategory(true, Index(Schema.Categories, p.Key)),
                p => Amount(p.Value, UnitKind.Integer))),
            "build" => new BuildGoal(CountMap<BuildingDef>(spec, Schema.Buildings)),
            _ => new ReachGoal(Condition(spec)),
        };
    }
}
