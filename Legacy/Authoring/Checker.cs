using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace Messy.Authoring;

/// <summary>The outcome of checking a data file.</summary>
public sealed record CheckResult(GdDocument? Document, Diagnostics Diagnostics, IReadOnlySet<Word> UsedWords)
{
    /// <summary>Words the file uses that the sim doesn't implement yet: the developer backlog.</summary>
    public IEnumerable<Word> PlannedWords =>
        UsedWords.Where(w => w.Status == WordStatus.Planned).OrderBy(w => w.Kind).ThenBy(w => w.Name);
}

/// <summary>
/// Checks a GD.yaml against the conventions in its header: sections and fields, ids and `is`
/// chains, states, design units, and the vocabulary. Collects every problem instead of stopping.
/// </summary>
public sealed partial class Checker
{
    private const int DefaultTicksPerSecond = 20;

    private readonly GdDocument _doc;
    private readonly Diagnostics _d;
    private readonly Dictionary<string, Dictionary<string, Entry>> _ids = new();
    private readonly Dictionary<string, YamlNode> _levels = new();
    private readonly HashSet<Word> _used = new();
    private int _ticksPerSecond = DefaultTicksPerSecond;

    private Checker(GdDocument doc, Diagnostics diagnostics)
    {
        _doc = doc;
        _d = diagnostics;
    }

    public static CheckResult Check(string yamlText)
    {
        var diagnostics = new Diagnostics();
        var doc = GdDocument.Parse(yamlText, diagnostics);
        if (doc is null) return new CheckResult(null, diagnostics, new HashSet<Word>());
        var checker = new Checker(doc, diagnostics);
        checker.Run();
        return new CheckResult(doc, diagnostics, checker._used);
    }

    private void Run()
    {
        CheckYaml11Keys(_doc.Root);
        CheckTopLevel();
        CheckSim();
        CollectIds();
        CollectLevels();
        CheckStates();
        foreach (var schema in Schema.Definitions)
            foreach (var entry in _doc.Entries(schema.Name))
                CheckEntry(schema, entry);
        CheckTemplateCycles();
        CheckStart();
        CheckDirector();
    }

    // ---------------------------------------------------------------- structure

    private void CheckYaml11Keys(YamlNode node)
    {
        switch (node)
        {
            case YamlMappingNode map:
                foreach (var (key, keyNode, value) in Yaml.Pairs(map))
                {
                    if (key is "on" or "off" or "yes" or "no" or "y" or "n")
                        _d.Error(keyNode, $"key `{key}`: YAML 1.1 parsers read it as a boolean; use another name");
                    CheckYaml11Keys(value);
                }
                break;
            case YamlSequenceNode seq:
                foreach (var item in seq.Children) CheckYaml11Keys(item);
                break;
        }
    }

    private void CheckTopLevel()
    {
        foreach (var (key, keyNode, _) in Yaml.Pairs(_doc.Root))
            if (!Schema.TopLevel.Contains(key) && key != "traits")   // named traits: the new loader's (decisions 98 and 167)
                _d.Error(keyNode, $"unknown section `{key}`");
        foreach (var schema in Schema.Definitions)
            if (_doc.Section(schema.Name) is { } section and not YamlMappingNode && !Yaml.IsNull(section))
                _d.Error(section, $"section `{schema.Name}` must be a map of id: definition");
    }

    private void CheckSim()
    {
        if (_doc.Section(Schema.Sim) is not YamlMappingNode sim)
        {
            _d.Error(_doc.Root, "missing section `sim` (ticks_per_second)");
            return;
        }
        Fields(sim, ["ticks_per_second"], "sim");
        if (Yaml.Get(sim, "ticks_per_second") is { } tps &&
            Number(tps, UnitKind.Integer, "sim.ticks_per_second") is { } value)
        {
            if (value <= 0) _d.Error(tps, "sim.ticks_per_second must be positive");
            else _ticksPerSecond = (int)value;
        }
    }

    private void CollectIds()
    {
        foreach (var schema in Schema.Definitions)
        {
            var ids = new Dictionary<string, Entry>();
            _ids[schema.Name] = ids;
            if (_doc.Section(schema.Name) is not YamlMappingNode section) continue;
            foreach (var (id, keyNode, value) in Yaml.Pairs(section))
            {
                if (id == GdDocument.LookSchema) continue;
                if (!IdPattern().IsMatch(id))
                    _d.Error(keyNode, $"{schema.Name}: id `{id}` must be snake_case");
                if (value is YamlMappingNode node)
                    ids[id] = new Entry(schema.Name, id, keyNode, GdDocument.WithLook(node));
                else
                    _d.Error(value, $"{schema.Name}.{id} must be a map of fields");
            }
        }
    }

    // ---------------------------------------------------------------- entries

    private void CheckEntry(SectionSchema schema, Entry entry)
    {
        var what = $"{schema.Name}.{entry.Id}";
        foreach (var field in schema.Required)
            if (Yaml.Get(entry.Node, field) is null)
                _d.Error(entry.KeyNode, $"{what}: missing `{field}` (write it even when empty)");

        foreach (var (key, keyNode, value) in Yaml.Pairs(entry.Node))
        {
            if (schema.AllowsEvents && key.StartsWith("on_", StringComparison.Ordinal))
            {
                RequestEvent(keyNode, key[3..], what);
                Effects(value, $"{what}.{key}");
                continue;
            }
            if (!schema.Required.Contains(key) && !schema.Optional.Contains(key))
            {
                _d.Error(keyNode, $"{what}: unknown field `{key}`");
                continue;
            }
            CheckEntryField(schema, entry, key, value, $"{what}.{key}");
        }
    }

    private void CheckEntryField(SectionSchema schema, Entry entry, string key, YamlNode value, string what)
    {
        switch (key)
        {
            case "name" or "description" or "icon":
                if (value is not YamlScalarNode) _d.Error(value, $"{what} must be text");
                break;
            case "color":
                if (!ColorPattern().IsMatch(Yaml.Str(value) ?? ""))
                    _d.Error(value, $"{what} must be a colour like \"#5A8C3C\"");
                break;
            case "is":
                Ref(value, schema.IsTarget!, what);
                break;
            case "faction":
                Ref(value, Schema.Factions, what);
                break;
            case "unlock_when":
                Condition(value, what);
                break;
            case "weight":
                if (Number(value, UnitKind.Integer, what) is < 1)
                    _d.Error(value, $"{what} must be at least 1 (a weight of 0 means unlimited carrying)");
                break;
            case "rarity":
                Number(value, UnitKind.Integer, what);
                break;
            case "traits":
                Traits(value, schema.Host, what);
                break;
            case "recruits":
                break;   // the new loader checks it (decision 98)
            default:
                RequestField(key, value, what);
                break;
        }
    }

    private void CheckTemplateCycles()
    {
        foreach (var section in new[] { Schema.Templates, Schema.Requests })
        foreach (var entry in _ids[section].Values)
        {
            var seen = new HashSet<string>();
            var current = entry;
            while (current is not null && Yaml.Str(Yaml.Get(current.Node, "is")) is { } parent)
            {
                if (!seen.Add(parent))
                {
                    _d.Error(entry.KeyNode, $"{section}.{entry.Id}: `is` chain loops through `{parent}`");
                    break;
                }
                current = _ids[Schema.Templates].GetValueOrDefault(parent);
            }
        }
    }

    // ---------------------------------------------------------------- start and director

    private void CheckStart()
    {
        if (_doc.Section(Schema.Start) is not { } node) return;
        if (AsMap(node, "start") is not { } start) return;
        Fields(start, ["factions", "resources"], "start");
        // start.factions is the new loader's now, a count (decision 120): skipped here (decision 98).
        if (Yaml.Get(start, "resources") is { } resources)
            CountMap(resources, Schema.Resources, "start.resources");
    }

    private void CheckDirector()
    {
        if (_doc.Section(Schema.Director) is not { } node) return;
        if (AsMap(node, "director") is not { } director) return;
        foreach (var (key, keyNode, value) in Yaml.Pairs(director))
        {
            var what = $"director.{key}";
            switch (key)
            {
                case "offer_every":
                    MinMax(value, what, v => Duration(v, what));
                    break;
                case "options":
                    MinMax(value, what, v => Number(v, UnitKind.Integer, what));
                    break;
                case "pressure":
                    if (AsMap(value, what) is { } pressure)
                    {
                        Fields(pressure, ["base", "per_faction"], what);
                        foreach (var (_, _, v) in Yaml.Pairs(pressure)) Number(v, UnitKind.Integer, what);
                    }
                    break;
                case "decision_time" or "forget_after":
                    Duration(value, what);
                    break;
                case "prefer_competing":
                    Percent(value, what);
                    break;
                case "on_ignore":
                    Use(Vocabulary.RequestEvents["ignore"]);
                    Effects(value, what);
                    break;
                default:
                    _d.Error(keyNode, $"director: unknown field `{key}`");
                    break;
            }
        }
    }

    // ---------------------------------------------------------------- helpers

    private void Use(Word word) => _used.Add(word);

    private bool Has(string section, string id) => _ids.TryGetValue(section, out var ids) && ids.ContainsKey(id);

    private void Ref(YamlNode node, string section, string what)
    {
        var id = Yaml.Str(node);
        if (id is null) _d.Error(node, $"{what} must be an id from `{section}`");
        else if (!Has(section, id)) _d.Error(node, $"{what}: unknown {section} id `{id}`");
    }

    private void RefList(YamlNode node, string section, string what)
    {
        if (AsSeq(node, what) is not { } seq) return;
        foreach (var item in seq.Children) Ref(item, section, what);
    }

    /// <summary>An id in any of `sections`, or one of the `words` (any, chosen...).</summary>
    private void RefAny(YamlNode node, IReadOnlyList<string> sections, string what, params string[] words)
    {
        var id = Yaml.Str(node);
        if (id is not null && (words.Contains(id) || sections.Any(s => Has(s, id)))) return;
        var allowed = string.Join(", ", sections.Concat(words.Select(w => $"`{w}`")));
        _d.Error(node, $"{what}: `{id}` is not an id from {allowed}");
    }

    /// <summary>A map of id: whole number (`{ wood: 10 }`).</summary>
    private void CountMap(YamlNode node, string section, string what, params string[] extraSections)
    {
        if (AsMap(node, what) is not { } map) return;
        foreach (var (_, keyNode, value) in Yaml.Pairs(map))
        {
            RefAny(keyNode, [section, .. extraSections], what);
            Number(value, UnitKind.Integer, what);
        }
    }

    private YamlMappingNode? AsMap(YamlNode node, string what)
    {
        if (node is YamlMappingNode map) return map;
        _d.Error(node, $"{what} must be a map");
        return null;
    }

    private YamlSequenceNode? AsSeq(YamlNode node, string what)
    {
        if (node is YamlSequenceNode seq) return seq;
        _d.Error(node, $"{what} must be a list");
        return null;
    }

    private void Fields(YamlMappingNode map, IReadOnlyList<string> allowed, string what)
    {
        foreach (var (key, keyNode, _) in Yaml.Pairs(map))
            if (!allowed.Contains(key))
                _d.Error(keyNode, $"{what}: unknown field `{key}` (expected {string.Join(", ", allowed)})");
    }

    private long? Number(YamlNode node, UnitKind kind, string what)
    {
        if (!Yaml.TryDecimal(node, out var value))
        {
            _d.Error(node, $"{what} must be a number");
            return null;
        }
        if (DesignUnits.TryConvert(value, kind, _ticksPerSecond, out var sim)) return sim;
        _d.Error(node, $"{what}: {value} is not {DesignUnits.Describe(kind)}");
        return null;
    }

    private void Percent(YamlNode node, string what)
    {
        if (Number(node, UnitKind.Integer, what) is < 0 or > 100)
            _d.Error(node, $"{what} is a % between 0 and 100");
    }

    /// <summary>A number, or a random `{ min, max }` range.</summary>
    private void Amount(YamlNode node, UnitKind kind, string what)
    {
        if (node is YamlMappingNode)
            MinMax(node, what, v => Number(v, kind, what));
        else
            Number(node, kind, what);
    }

    private void MinMax(YamlNode node, string what, Func<YamlNode, long?> read)
    {
        if (AsMap(node, what) is not { } map) return;
        Fields(map, ["min", "max"], what);
        var min = Yaml.Get(map, "min") is { } a ? read(a) : null;
        var max = Yaml.Get(map, "max") is { } b ? read(b) : null;
        if (Yaml.Get(map, "min") is null || Yaml.Get(map, "max") is null)
            _d.Error(node, $"{what} needs both `min` and `max`");
        else if (min > max)
            _d.Error(node, $"{what}: min is above max");
    }

    private long? Duration(YamlNode node, string what)
    {
        var text = Yaml.Str(node);
        if (!DesignUnits.TryParseDuration(text, out var seconds))
        {
            _d.Error(node, $"{what} must be a duration like 500ms, 30s or 5m");
            return null;
        }
        if (DesignUnits.TryToTicks(seconds, _ticksPerSecond, out var ticks)) return ticks;
        _d.Error(node, $"{what}: {text} is not a whole number of ticks at {_ticksPerSecond} ticks per second");
        return null;
    }

    /// <summary>`{ amount, every }`: `amount` once per `every`.</summary>
    private void Rate(YamlNode node, UnitKind amountKind, string what)
    {
        if (AsMap(node, what) is not { } map) return;
        Fields(map, ["amount", "every"], what);
        if (Yaml.Get(map, "amount") is { } amount) Number(amount, amountKind, $"{what}.amount");
        else _d.Error(node, $"{what}: missing `amount`");
        if (Yaml.Get(map, "every") is { } every) Duration(every, $"{what}.every");
        else _d.Error(node, $"{what}: missing `every`");
    }

    private void Bool(YamlNode node, string what)
    {
        if (!Yaml.TryBool(node, out _)) _d.Error(node, $"{what} must be true or false");
    }

    private void OneOf(YamlNode node, string what, params string[] values)
    {
        var value = Yaml.Str(node);
        if (value is null || !values.Contains(value))
            _d.Error(node, $"{what} must be one of {string.Join(", ", values)}");
    }

    [GeneratedRegex("^[a-z][a-z0-9_]*$")]
    private static partial Regex IdPattern();

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex ColorPattern();
}
