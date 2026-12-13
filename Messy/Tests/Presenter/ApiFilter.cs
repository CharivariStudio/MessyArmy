using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace Messy.Tests.Presenter;

/// <summary>What a DocFX filter rule matches a symbol by: DocFX's <c>type</c> values, as flags.</summary>
[Flags]
internal enum SymbolKinds
{
    None = 0,
    Namespace = 1 << 0,
    Class = 1 << 1,
    Struct = 1 << 2,
    Enum = 1 << 3,
    Interface = 1 << 4,
    Delegate = 1 << 5,
    Event = 1 << 6,
    Field = 1 << 7,
    Method = 1 << 8,
    Property = 1 << 9,
    Type = Class | Struct | Enum | Interface | Delegate,
    Member = Event | Field | Method | Property,
}

/// <summary>An attribute on a symbol, as a filter's <c>hasAttribute</c> compares it.</summary>
/// <param name="Uid">The attribute type's uid, its full name.</param>
/// <param name="Arguments">Its constructor's arguments as text, an enum's value as <c>Type.Name</c>.</param>
internal sealed record ApiAttribute(string Uid, IReadOnlyList<string> Arguments);

/// <summary>A namespace, a type or a member, as DocFX's filter sees it.</summary>
/// <param name="Uid">DocFX's uid: the documentation id without its prefix.</param>
/// <param name="Kind">Exactly one kind.</param>
/// <param name="Attributes">Its attributes, for <c>hasAttribute</c>.</param>
/// <param name="Container">The type or namespace holding it; null under the global namespace.</param>
internal sealed record ApiSymbol(
    string Uid,
    SymbolKinds Kind,
    IReadOnlyList<ApiAttribute> Attributes,
    ApiSymbol? Container
)
{
    /// <summary>The documentation id, as BannedSymbols files name symbols: <c>T:Messy.Game.MoveUnit</c>.</summary>
    public string DocId =>
        Kind switch
        {
            SymbolKinds.Namespace => "N:",
            SymbolKinds.Event => "E:",
            SymbolKinds.Field => "F:",
            SymbolKinds.Method => "M:",
            SymbolKinds.Property => "P:",
            _ => "T:",
        } + Uid;
}

/// <summary>One rule of a filter's list, and where the file has it.</summary>
internal sealed record ApiRule(
    bool Include,
    Regex? UidRegex,
    SymbolKinds Kind,
    string? AttributeUid,
    IReadOnlyList<string>? AttributeArguments,
    string Text,
    int Line
)
{
    /// <summary>Whether the rule matches the symbol, as DocFX's <c>ConfigFilterRuleItem.IsMatch</c> does.</summary>
    public bool Matches(ApiSymbol symbol) =>
        (UidRegex is null || UidRegex.IsMatch(symbol.Uid))
        && (Kind == SymbolKinds.None || (Kind & symbol.Kind) != 0)
        && (AttributeUid is null || symbol.Attributes.AsValueEnumerable().Any(HasAttribute));

    private bool HasAttribute(ApiAttribute attribute) =>
        attribute.Uid == AttributeUid
        && (AttributeArguments is null || AttributeArguments.AsValueEnumerable().SequenceEqual(attribute.Arguments));
}

/// <summary>
/// DocFX's filter (<c>Docs/Presenter/filterConfig.yml</c>, decision 514) read as DocFX 2.81 reads it, so a test sees
/// the surface its reference shows: the rules tried in order, the first that matches deciding, none matching letting
/// the symbol through, and a symbol shown only if its container is (DocFX's <c>SymbolFilter.IncludeApi</c>). DocFX's
/// own default api rule, after the file's, hides what's <c>[EditorBrowsable(Never)]</c>. Only the keys and kinds below
/// are read: any other is refused, so an edit of the file this reader would misread fails the test instead.
/// </summary>
internal sealed class ApiFilter
{
    /// <summary>DocFX's <c>defaultfilterconfig.yml</c>'s one api rule, tried after the file's.</summary>
    private static readonly ApiRule HiddenFromEditors = new(
        Include: false,
        UidRegex: null,
        Kind: SymbolKinds.None,
        AttributeUid: "System.ComponentModel.EditorBrowsableAttribute",
        AttributeArguments: ["System.ComponentModel.EditorBrowsableState.Never"],
        Text: "DocFX's default: [EditorBrowsable(Never)]",
        Line: 0
    );

    private static readonly string[] RuleKeys = ["uidRegex", "type", "hasAttribute"];

    private readonly ApiRule[] _apiRules;
    private readonly ApiRule[] _attributeRules;

    private ApiFilter(ApiRule[] apiRules, ApiRule[] attributeRules)
    {
        _apiRules = apiRules;
        _attributeRules = attributeRules;
    }

    /// <summary>Reads a filter file.</summary>
    public static ApiFilter Load(string path) => Parse(File.ReadAllText(path));

    /// <summary>Reads a filter's text; throws <see cref="InvalidDataException"/> on what it doesn't read.</summary>
    public static ApiFilter Parse(string yaml)
    {
        var stream = new YamlStream();
        using (var reader = new StringReader(yaml))
        {
            stream.Load(reader);
        }
        var root =
            stream.Documents.Count == 1
                ? Mapping(stream.Documents[0].RootNode)
                : throw new InvalidDataException("filterConfig.yml: one YAML document was expected.");
        ApiRule[] apiRules = [HiddenFromEditors];
        ApiRule[] attributeRules = [];
        foreach (var (key, value) in root.Children)
        {
            var name = Scalar(key);
            var rules = Sequence(value).Children.AsValueEnumerable().Select(Rule).ToArray();
            if (name == "apiRules")
            {
                apiRules = [.. rules, HiddenFromEditors];
            }
            else if (name == "attributeRules")
            {
                attributeRules = rules;
            }
            else
            {
                throw Refused(key, $"'{name}' is no section this reader knows (apiRules, attributeRules)");
            }
        }
        return new ApiFilter(apiRules, attributeRules);
    }

    /// <summary>Whether DocFX documents the symbol: its rule, then its containers', up to the global one.</summary>
    public bool Includes(ApiSymbol symbol) => Includes(_apiRules, symbol);

    /// <summary>Whether DocFX shows an attribute of this type (by the file's attribute rules alone).</summary>
    public bool ShowsAttribute(ApiSymbol attributeType) => Includes(_attributeRules, attributeType);

    /// <summary>
    /// The api rules naming one type or member exactly (<c>^Messy\.Game\.MoveUnit$</c>, a <c>Type</c> or a member
    /// kind), each of which must match something the assemblies have: DocFX drops one that matches nothing without a
    /// word (decision 514). A namespace's rule, a prefix (<c>^Loum\.Presentation\.</c>) or a catch-all is no name.
    /// </summary>
    public ApiRule[] NamingRules =>
        _apiRules
            .AsValueEnumerable()
            .Where(static rule =>
                rule.UidRegex?.ToString() is { } pattern
                && pattern.StartsWith('^')
                && pattern.EndsWith('$')
                && rule.Kind != SymbolKinds.None
                && (rule.Kind & SymbolKinds.Namespace) == 0
            )
            .ToArray();

    /// <summary>The rule deciding the symbol or, if none matches it, its nearest container; null if none.</summary>
    public ApiRule? Decider(ApiSymbol symbol)
    {
        for (var current = symbol; current is not null; current = current.Container)
        {
            var rule = First(_apiRules, current);
            if (rule is not null)
            {
                return rule;
            }
        }
        return null;
    }

    private static bool Includes(ApiRule[] rules, ApiSymbol symbol)
    {
        for (var current = symbol; current is not null; current = current.Container)
        {
            if (First(rules, current) is { Include: false })
            {
                return false;
            }
        }
        return true;
    }

    private static ApiRule? First(ApiRule[] rules, ApiSymbol symbol) =>
        rules.AsValueEnumerable().FirstOrDefault(rule => rule.Matches(symbol));

    private static ApiRule Rule(YamlNode node)
    {
        var item = Mapping(node);
        if (item.Children.Count != 1)
        {
            throw Refused(node, "a rule is one 'include' or 'exclude'");
        }
        var (verb, body) = item.Children.AsValueEnumerable().First();
        var include = Scalar(verb) switch
        {
            "include" => true,
            "exclude" => false,
            var other => throw Refused(verb, $"'{other}' is neither 'include' nor 'exclude'"),
        };
        Regex? uidRegex = null;
        var kind = SymbolKinds.None;
        string? attributeUid = null;
        string[]? attributeArguments = null;
        foreach (var (key, value) in Mapping(body).Children)
        {
            switch (Scalar(key))
            {
                case "uidRegex":
                    uidRegex = new Regex(Scalar(value), RegexOptions.None, TimeSpan.FromSeconds(1));
                    break;
                case "type":
                    kind = Kind(value);
                    break;
                case "hasAttribute":
                    (attributeUid, attributeArguments) = Attribute(value);
                    break;
                default:
                    throw Refused(
                        key,
                        $"'{Scalar(key)}' is no rule key this reader knows ({string.Join(", ", RuleKeys)})"
                    );
            }
        }
        var text = $"{(include ? "include" : "exclude")} {uidRegex?.ToString() ?? attributeUid} {kind}";
        return new ApiRule(include, uidRegex, kind, attributeUid, attributeArguments, text, (int)node.Start.Line);
    }

    private static SymbolKinds Kind(YamlNode value) =>
        Enum.TryParse<SymbolKinds>(Scalar(value), ignoreCase: false, out var kind)
        && kind != SymbolKinds.None
        && Enum.IsDefined(kind)
            ? kind
            : throw Refused(value, $"'{Scalar(value)}' is no symbol type this reader knows");

    private static (string Uid, string[]? Arguments) Attribute(YamlNode node)
    {
        string? uid = null;
        string[]? arguments = null;
        foreach (var (key, value) in Mapping(node).Children)
        {
            switch (Scalar(key))
            {
                case "uid":
                    uid = Scalar(value);
                    break;
                case "ctorArguments":
                    arguments = [.. Sequence(value).Children.AsValueEnumerable().Select(Scalar)];
                    break;
                default:
                    throw Refused(
                        key,
                        $"'{Scalar(key)}' is no hasAttribute key this reader knows (uid, ctorArguments)"
                    );
            }
        }
        return (uid ?? throw Refused(node, "hasAttribute needs a uid"), arguments);
    }

    private static string Scalar(YamlNode node) =>
        node is YamlScalarNode { Value: { } value } ? value : throw Refused(node, "a single value was expected");

    private static YamlMappingNode Mapping(YamlNode node) =>
        node as YamlMappingNode ?? throw Refused(node, "keys and values were expected");

    private static YamlSequenceNode Sequence(YamlNode node) =>
        node as YamlSequenceNode ?? throw Refused(node, "a list was expected");

    private static InvalidDataException Refused(YamlNode node, string why) =>
        new($"filterConfig.yml line {node.Start.Line}: {why}. Teach Messy/Tests/Presenter/ApiFilter.cs to read it.");
}
