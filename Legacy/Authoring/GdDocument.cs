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

        return new GdDocument(root);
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
