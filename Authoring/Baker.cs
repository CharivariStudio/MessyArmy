using System.Globalization;
using Messy.Core.Defs;
using Messy.Core.Enums;
using Messy.Core.Fields;
using YamlDotNet.RepresentationModel;

namespace Messy.Authoring;

/// <summary>The outcome of baking: the definitions, or null when the check or the bake failed.</summary>
public sealed record BakeResult(GameDefs? Defs, CheckResult Check)
{
    public Diagnostics Diagnostics => Check.Diagnostics;
}

/// <summary>
/// Turns a checked GD.yaml into <see cref="GameDefs"/>: ids become indexes, `is` becomes parent
/// links, values become integer sim units, and requests are merged with their templates.
/// It only runs on data that passed <see cref="Checker"/>, so it trusts the shapes it reads.
/// </summary>
public sealed partial class Baker
{
    private readonly GdDocument _doc;
    private readonly Diagnostics _d;
    private readonly int _tps;
    private readonly Dictionary<string, Dictionary<string, ushort>> _index = new();
    private readonly Dictionary<string, LevelRef> _levels = new();
    private readonly List<(string Key, List<string> Levels)> _states = new();

    private Baker(GdDocument doc, Diagnostics diagnostics)
    {
        _doc = doc;
        _d = diagnostics;
        _tps = (int)Long(Yaml.Get((YamlMappingNode)doc.Section(Schema.Sim)!, "ticks_per_second")!, UnitKind.Integer);
        foreach (var schema in Schema.Definitions)
        {
            var ids = new Dictionary<string, ushort>();
            foreach (var entry in doc.Entries(schema.Name)) ids[entry.Id] = (ushort)ids.Count;
            _index[schema.Name] = ids;
        }
        foreach (var state in doc.Entries(Schema.States))
        {
            var levels = new List<string>();
            if (Yaml.Get(state.Node, "levels") is YamlMappingNode map)
                foreach (var (name, _, _) in Yaml.Pairs(map))
                {
                    _levels[name] = new LevelRef((ushort)_states.Count, (byte)levels.Count);
                    levels.Add(name);
                }
            _states.Add((state.Id, levels));
        }
    }

    public static BakeResult Bake(string yamlText)
    {
        var check = Checker.Check(yamlText);
        if (check.Document is null || check.Diagnostics.HasErrors) return new BakeResult(null, check);
        var baker = new Baker(check.Document, check.Diagnostics);
        var defs = baker.Build();
        return new BakeResult(check.Diagnostics.HasErrors ? null : defs, check);
    }

    private GameDefs Build() => new()
    {
        Sim = new SimDef { TicksPerSecond = _tps },
        Start = BuildStart(),
        Director = BuildDirector(),
        States = _doc.Entries(Schema.States).Select((e, i) => BuildState(e, (ushort)i)).ToList(),
        Families = Section(Schema.Families, BuildFamily),
        Factions = Section(Schema.Factions, BuildFaction),
        Units = Section(Schema.Units, BuildUnit),
        Buildings = Section(Schema.Buildings, BuildBuilding),
        MapObjects = Section(Schema.MapObjects, (e, i) =>
        {
            var h = Parts(e);
            return new MapObjectDef { Key = e.Id, Index = i, Name = h.Name, Description = h.Description, Icon = h.Icon, Traits = h.Traits };
        }),
        Categories = Section(Schema.Categories, (e, i) =>
        {
            var h = Parts(e);
            return new CategoryDef { Key = e.Id, Index = i, Name = h.Name, Description = h.Description, Icon = h.Icon, Traits = h.Traits };
        }),
        Resources = Section(Schema.Resources, BuildResource),
        Requests = Section(Schema.Requests, BuildRequest),
    };

    private List<T> Section<T>(string name, Func<Entry, ushort, T> build) =>
        _doc.Entries(name).Select((e, i) => build(e, (ushort)i)).ToList();

    // ---------------------------------------------------------------- sections

    private StartDef BuildStart()
    {
        if (_doc.Section(Schema.Start) is not YamlMappingNode start) return new StartDef();
        return new StartDef
        {
            Factions = Yaml.Get(start, "factions") is { } f ? IdList<FactionDef>(f, Schema.Factions) : [],
            Resources = Yaml.Get(start, "resources") is { } r ? CountMap<ResourceDef>(r, Schema.Resources) : new Dictionary<Id<ResourceDef>, int>(),
        };
    }

    private DirectorDef BuildDirector()
    {
        if (_doc.Section(Schema.Director) is not YamlMappingNode d) return new DirectorDef();
        var pressure = Yaml.Get(d, "pressure") as YamlMappingNode;
        var options = Yaml.Get(d, "options") as YamlMappingNode;
        return new DirectorDef
        {
            OfferEvery = Yaml.Get(d, "offer_every") is YamlMappingNode every
                ? new TickRange(Ticks(Yaml.Get(every, "min")!), Ticks(Yaml.Get(every, "max")!))
                : default,
            PressureBase = pressure is null ? 100 : OptInt(pressure, "base") ?? 100,
            PressurePerFaction = pressure is null ? 0 : OptInt(pressure, "per_faction") ?? 0,
            Options = options is null ? (2, 3) : (OptInt(options, "min") ?? 2, OptInt(options, "max") ?? 3),
            DecisionTicks = OptTicks(d, "decision_time") ?? 0,
            PreferCompeting = OptInt(d, "prefer_competing") ?? 0,
            ForgetAfterTicks = OptTicks(d, "forget_after") ?? 0,
            OnIgnore = Yaml.Get(d, "on_ignore") is { } ignore ? Effects(ignore) : [],
        };
    }

    private StateDef BuildState(Entry e, ushort index)
    {
        var levels = (YamlMappingNode)Yaml.Get(e.Node, "levels")!;
        return new StateDef
        {
            Key = e.Id,
            Index = index,
            Stat = Stat(Yaml.Get(e.Node, "stat")!),
            Margin = OptInt(e.Node, "margin", UnitKind.NeedPercent) ?? 0,
            Levels = Yaml.Pairs(levels)
                .Select(p => new LevelDef { Key = p.Key, From = Int(p.Value, UnitKind.NeedPercent) }).ToList(),
            While = Yaml.Get(e.Node, "while") is { } w ? While(w) : [],
        };
    }

    private FamilyDef BuildFamily(Entry e, ushort index)
    {
        if (!Enum.TryParse<FamilyType>(e.Id, ignoreCase: true, out var type))
            _d.Error(e.KeyNode, $"families.{e.Id}: no FamilyType named `{e.Id}` in Core");
        var h = Parts(e);
        return new FamilyDef
        {
            Key = e.Id, Index = index, Name = h.Name, Description = h.Description, Icon = h.Icon, Traits = h.Traits,
            Color = Color(e),
            FamilyType = type,
        };
    }

    private FactionDef BuildFaction(Entry e, ushort index)
    {
        var h = Parts(e);
        return new FactionDef
        {
            Key = e.Id, Index = index, Name = h.Name, Description = h.Description, Icon = h.Icon, Traits = h.Traits,
            Color = Color(e),
            Family = Id<FamilyDef>(Yaml.Get(e.Node, "is")!, Schema.Families),
        };
    }

    private UnitDef BuildUnit(Entry e, ushort index)
    {
        var h = Parts(e);
        return new UnitDef
        {
            Key = e.Id, Index = index, Name = h.Name, Description = h.Description, Icon = h.Icon, Traits = h.Traits,
            Faction = Id<FactionDef>(Yaml.Get(e.Node, "is")!, Schema.Factions),
            UnlockWhen = Yaml.Get(e.Node, "unlock_when") is { } u ? Condition(u) : null,
        };
    }

    private BuildingDef BuildBuilding(Entry e, ushort index)
    {
        var h = Parts(e);
        return new BuildingDef
        {
            Key = e.Id, Index = index, Name = h.Name, Description = h.Description, Icon = h.Icon, Traits = h.Traits,
            Faction = Yaml.Get(e.Node, "faction") is { } f ? Id<FactionDef>(f, Schema.Factions) : null,
            UnlockWhen = Yaml.Get(e.Node, "unlock_when") is { } u ? Condition(u) : null,
        };
    }

    private ResourceDef BuildResource(Entry e, ushort index)
    {
        var h = Parts(e);
        return new ResourceDef
        {
            Key = e.Id, Index = index, Name = h.Name, Description = h.Description, Icon = h.Icon, Traits = h.Traits,
            Category = Id<CategoryDef>(Yaml.Get(e.Node, "is")!, Schema.Categories),
            Weight = Int(Yaml.Get(e.Node, "weight")!),
            Rarity = Int(Yaml.Get(e.Node, "rarity")!),
        };
    }

    /// <summary>The fields every host shares.</summary>
    private (AuthoredText Name, AuthoredText Description, AssetPath Icon, TraitSet Traits) Parts(Entry e) => (
        AuthoredText.Parse(Yaml.Str(Yaml.Get(e.Node, "name"))),
        AuthoredText.Parse(Yaml.Str(Yaml.Get(e.Node, "description"))),
        Yaml.Str(Yaml.Get(e.Node, "icon")) is { Length: > 0 } path ? new AssetPath(path) : AssetPath.Empty,
        Yaml.Get(e.Node, "traits") is { } t ? Traits(t) : TraitSet.Empty);

    // ---------------------------------------------------------------- readers

    private long Long(YamlNode node, UnitKind kind = UnitKind.Integer)
    {
        Yaml.TryDecimal(node, out var value);
        DesignUnits.TryConvert(value, kind, _tps, out var sim);
        return sim;
    }

    private int Int(YamlNode node, UnitKind kind = UnitKind.Integer) => checked((int)Long(node, kind));

    private int? OptInt(YamlMappingNode map, string key, UnitKind kind = UnitKind.Integer) =>
        Yaml.Get(map, key) is { } node ? Int(node, kind) : null;

    private int Ticks(YamlNode node)
    {
        DesignUnits.TryParseDuration(Yaml.Str(node), out var seconds);
        DesignUnits.TryToTicks(seconds, _tps, out var ticks);
        return checked((int)ticks);
    }

    private int? OptTicks(YamlMappingNode map, string key) => Yaml.Get(map, key) is { } node ? Ticks(node) : null;

    private RateDef Rate(YamlNode node, UnitKind amountKind)
    {
        var map = (YamlMappingNode)node;
        return new RateDef(Long(Yaml.Get(map, "amount")!, amountKind), Ticks(Yaml.Get(map, "every")!));
    }

    private Amount Amount(YamlNode node, UnitKind kind) => node is YamlMappingNode range
        ? new Amount(Long(Yaml.Get(range, "min")!, kind), Long(Yaml.Get(range, "max")!, kind))
        : Core.Defs.Amount.Fixed(Long(node, kind));

    private static bool Bool(YamlNode? node) => Yaml.TryBool(node, out var value) && value;

    private ushort Index(string section, string key) => _index[section][key];

    private Id<T> Id<T>(YamlNode node, string section) where T : Def => new(Index(section, Yaml.Str(node)!));

    private List<Id<T>> IdList<T>(YamlNode node, string section) where T : Def =>
        Yaml.IdOrList(node).Select(p => new Id<T>(Index(section, p.Id))).ToList();

    private Dictionary<Id<T>, int> CountMap<T>(YamlNode node, string section) where T : Def =>
        Yaml.Pairs((YamlMappingNode)node).ToDictionary(p => new Id<T>(Index(section, p.Key)), p => Int(p.Value));

    /// <summary>Every section an `is` id exists in (goblin is both a unit and a faction).</summary>
    private List<ChainRef> Chain(string key)
    {
        var refs = new List<ChainRef>();
        void Add(string section, DefKind kind)
        {
            if (_index[section].TryGetValue(key, out var i)) refs.Add(new ChainRef(kind, i));
        }
        Add(Schema.Families, DefKind.Family);
        Add(Schema.Factions, DefKind.Faction);
        Add(Schema.Units, DefKind.Unit);
        Add(Schema.Categories, DefKind.Category);
        Add(Schema.Resources, DefKind.Resource);
        return refs;
    }

    private List<ChainRef> ChainList(YamlNode node) => Yaml.IdOrList(node).SelectMany(p => Chain(p.Id)).ToList();

    private static StatPath Stat(YamlNode node)
    {
        var path = Yaml.Str(node)!;
        var dot = path.IndexOf('.');
        return dot < 0 ? new StatPath(path, "") : new StatPath(path[..dot], path[(dot + 1)..]);
    }

    private static UnitKind StatKind(StatPath stat) => stat.IsNeed ? UnitKind.NeedPercent : UnitKind.Integer;

    private ScopeDef Scope(YamlNode? node) => Yaml.Str(node) switch
    {
        null or "self" => ScopeDef.Self,
        "faction" => new ScopeDef(ScopeKind.Faction),
        "camp" => new ScopeDef(ScopeKind.Camp),
        var id => new ScopeDef(ScopeKind.NamedFaction, Index(Schema.Factions, id)),
    };

    private static Rgba32 Color(Entry e)
    {
        var hex = Yaml.Str(Yaml.Get(e.Node, "color"))!;
        float Channel(int at) => int.Parse(hex.AsSpan(at, 2), NumberStyles.HexNumber) / 255f;
        return new Rgba32(Channel(1), Channel(3), Channel(5));
    }
}
