using System.Globalization;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Messy.Authoring;

/// <summary>Small readers over YamlDotNet's representation model.</summary>
internal static class Yaml
{
    public static string? Str(YamlNode? node) => node is YamlScalarNode s ? s.Value : null;

    public static YamlNode? Get(YamlMappingNode map, string key)
    {
        foreach (var (k, v) in map.Children)
            if (k is YamlScalarNode s && s.Value == key)
                return v;
        return null;
    }

    public static IEnumerable<(string Key, YamlNode KeyNode, YamlNode Value)> Pairs(YamlMappingNode map)
    {
        foreach (var (k, v) in map.Children)
            yield return (Str(k) ?? "", k, v);
    }

    /// <summary>A plain `~`, `null` or empty scalar.</summary>
    public static bool IsNull(YamlNode? node) =>
        node is YamlScalarNode { Style: ScalarStyle.Plain } s && s.Value is null or "" or "~" or "null";

    public static bool TryDecimal(YamlNode? node, out decimal value)
    {
        value = 0;
        return node is YamlScalarNode { Style: ScalarStyle.Plain } s && s.Value is not null &&
               decimal.TryParse(s.Value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                   CultureInfo.InvariantCulture, out value);
    }

    public static bool TryBool(YamlNode? node, out bool value)
    {
        value = false;
        if (node is not YamlScalarNode { Style: ScalarStyle.Plain } s) return false;
        switch (s.Value)
        {
            case "true": value = true; return true;
            case "false": return true;
            default: return false;
        }
    }

    /// <summary>An id, or a flow list of ids.</summary>
    public static IEnumerable<(string Id, YamlNode Node)> IdOrList(YamlNode node)
    {
        if (node is YamlSequenceNode seq)
        {
            foreach (var item in seq.Children)
                yield return (Str(item) ?? "", item);
        }
        else
        {
            yield return (Str(node) ?? "", node);
        }
    }
}
