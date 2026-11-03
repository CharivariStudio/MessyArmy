using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Messy.Authoring;

/// <summary>One definition in a section: a family, a unit, a request...</summary>
public sealed record Entry(string Section, string Id, YamlNode KeyNode, YamlMappingNode Node);

/// <summary>A parsed GD.yaml. Sections are read lazily; nothing is converted yet.</summary>
public sealed class GdDocument
{
    private GdDocument(YamlMappingNode root) => Root = root;

    public YamlMappingNode Root { get; }

    /// <summary>Parses the text; on a syntax error, reports it and returns null.</summary>
    public static GdDocument? Parse(string text, Diagnostics diagnostics)
    {
        var stream = new YamlStream();
        try
        {
            stream.Load(new StringReader(text));
        }
        catch (YamlException e)
        {
            diagnostics.Add(Severity.Error, Convert.ToInt32(e.Start.Line), Convert.ToInt32(e.Start.Column),
                e.InnerException?.Message ?? e.Message);
            return null;
        }
        catch (ArgumentException e)
        {
            // YamlDotNet reports a duplicate key while building a mapping node.
            diagnostics.Add(Severity.Error, 0, 0, e.Message);
            return null;
        }

        if (stream.Documents.Count != 1 || stream.Documents[0].RootNode is not YamlMappingNode root)
        {
            diagnostics.Add(Severity.Error, 1, 1, "the file must hold one document whose root is a map of sections");
            return null;
        }

        return new GdDocument(WithStates(root, diagnostics));
    }

    /// <summary>
    /// The new loader's `gauges:` (decision 174), shown as the `states:` this checker reads:
    /// `gauges: { needs: { hunger: { zones: {...} } } }` becomes the state `hunger` with
    /// `stat: needs.hunger` and its `zones` as `levels`. Keys and values keep their places; the
    /// added `stat` (key and value) and `levels` key have none, so what's said of them points at 1:1.
    /// A `states:` beside it is refused: the new loader reads only `gauges:`.
    /// </summary>
    // Decision 180: `zones: { freezing: { from: 0, look: {...}, modifiers: [...] } }`, read here as
    // `levels: { freezing: 0 }`; a zone's trait is the new loader's to check.
    private static YamlNode Bounds(YamlNode zones)
    {
        if (zones is not YamlMappingNode map) return zones;
        var levels = new YamlMappingNode();
        foreach (var (_, keyNode, zone) in Yaml.Pairs(map))
            levels.Add(keyNode, zone is YamlMappingNode trait && Yaml.Get(trait, "from") is { } from ? from : zone);
        return levels;
    }

    private static YamlMappingNode WithStates(YamlMappingNode root, Diagnostics diagnostics)
    {
        if (Yaml.Get(root, "gauges") is not YamlMappingNode gauges) return root;
        var states = new YamlMappingNode();
        foreach (var (word, _, group) in Yaml.Pairs(gauges))
        {
            if (word == LookSchema || group is not YamlMappingNode keys) continue;
            foreach (var (key, keyNode, value) in Yaml.Pairs(keys))
            {
                if (value is not YamlMappingNode gauge) continue;
                if (states.Children.ContainsKey(keyNode))
                {
                    diagnostics.Error(keyNode, $"gauges.{word}.{key}: this checker reads gauges by their key, and `{key}` is another word's too");
                    continue;
                }
                var state = new YamlMappingNode { { "stat", $"{word}.{key}" } };
                foreach (var (field, fieldNode, fieldValue) in Yaml.Pairs(gauge))
                {
                    if (field == "stat") continue;   // the new loader's error: a gauge's stat is its path
                    if (field == "zones") state.Add("levels", Bounds(fieldValue));
                    else state.Add(fieldNode, fieldValue);
                }
                states.Add(keyNode, state);
            }
        }
        var shown = new YamlMappingNode();
        foreach (var (key, keyNode, value) in Yaml.Pairs(root))
        {
            if (key == "gauges") shown.Add("states", states);
            else if (key == "states") diagnostics.Error(keyNode, "`states:` is now `gauges:` (decision 174): move each state under its stat's word and key");
            else shown.Add(keyNode, value);
        }
        return shown;
    }

    public YamlNode? Section(string name) => Yaml.Get(Root, name);

    /// <summary>The entries of a section keyed by id; entries that aren't maps are skipped.</summary>
    public IEnumerable<Entry> Entries(string section)
    {
        if (Section(section) is not YamlMappingNode map) yield break;
        foreach (var (id, keyNode, value) in Yaml.Pairs(map))
            if (id != LookSchema && value is YamlMappingNode node)
                yield return new Entry(section, id, keyNode, WithLook(node));
    }

    /// <summary>
    /// The new loader's keys (decisions 97, 98, 100): a section's or an entry's `look_schema`, which
    /// this checker skips, and an entry's `look`, whose values it reads as the entry's own fields.
    /// </summary>
    public const string LookSchema = "look_schema";

    /// <summary>The entry with its `look` values in place of the `look` block, and no `look_schema`.</summary>
    public static YamlMappingNode WithLook(YamlMappingNode node)
    {
        if (Yaml.Get(node, "look") is not YamlMappingNode && Yaml.Get(node, LookSchema) is null) return node;
        var flat = new YamlMappingNode();   // messages point at its keys, which keep their places
        foreach (var (key, keyNode, value) in Yaml.Pairs(node))
        {
            if (key == LookSchema) continue;
            if (key == "look" && value is YamlMappingNode look)
            {
                // Only the fields this checker knows, and only once: a schema's added fields
                // (`title`) and an entry's own `name` beside its look are the new loader's to check.
                foreach (var (lookName, lookKey, lookValue) in Yaml.Pairs(look))
                    if (lookName is "name" or "description" or "icon" or "color" && Yaml.Get(node, lookName) is null)
                        flat.Add(lookKey, lookValue);
            }
            else if (!flat.Children.ContainsKey(keyNode)) flat.Add(keyNode, value);
        }
        return flat;
    }
}
