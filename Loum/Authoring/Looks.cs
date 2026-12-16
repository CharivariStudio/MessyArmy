using System.Globalization;
using System.Text.RegularExpressions;

namespace Loum.Authoring;

/// <summary>A look field's type (decision 97): who sets it, and how it's checked.</summary>
internal enum LookType
{
    Text,
    Color,
    Number,
    Texture,
    Animation,
    Sound,

    /// <summary>A <c>.tscn</c> instanced in the world (decision 504): never one of the game's scenes, nor a template's prefab.</summary>
    Prefab,

    /// <summary>
    /// A block of fields, a map in a <c>look_schema</c> (decision 518): its fields any look type, a block among them,
    /// each written in the entry's <c>look</c> under the block's key. Never a value's type.
    /// </summary>
    Block,
}

/// <summary>One field of a look schema, and where it's declared: a slot, or a block holding fields of its own.</summary>
/// <param name="Fields">A block's fields, in the order written; empty for any other type.</param>
internal sealed record LookField(string Name, LookType Type, SourceRange At, IReadOnlyList<LookField> Fields)
{
    /// <summary>A field of any type but a block.</summary>
    public LookField(string name, LookType type, SourceRange at)
        : this(name, type, at, []) { }
}

/// <summary>A value an entry's <c>look</c> writes (decision 100): text, a color, a number, or an asset's path.</summary>
/// <param name="Field">The field's path, a block's names before it: <c>name</c>, <c>badge.label</c> (decision 518).</param>
internal sealed record LookValue(string Field, LookType Type, string Value, SourceRange At);

/// <summary>
/// The looks (decisions 97, 100 to 102): each section's <c>look_schema</c>, each entry's own additions, and its
/// <c>look</c> values checked against them, a block's fields under its key at any depth (decision 518), kept out of the
/// world for presenters (decision 72). Loum knows the types only; what an asset is, is each engine kit's.
/// </summary>
internal sealed partial class Looks
{
    /// <summary>Each look type's name in a <c>look_schema</c>, by <see cref="LookType"/>: what completion offers there.</summary>
    internal static IReadOnlyList<string> Types => Array.AsReadOnly(TypeNames);

    private static readonly string[] TypeNames = ["text", "color", "number", "texture", "animation", "sound", "prefab"];

    // Look types renamed, each with its new name and the decision that renamed it: what a data file still writing the
    // old one is told.
    private static readonly (string Old, string New, int Decision)[] Renamed = [("scene", "prefab", 504)];

    private readonly Diagnostics _diagnostics;
    private readonly string _assets;
    private readonly Dictionary<string, IReadOnlyList<LookField>> _schemas = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Section, int Index), IReadOnlyList<LookField>> _added = [];
    private readonly Dictionary<(string Section, int Index), IReadOnlyList<LookValue>> _values = [];

    /// <param name="assets">Our content's assets root (decision 102): an unprefixed path is a file under it.</param>
    public Looks(Diagnostics diagnostics, string assets)
    {
        _diagnostics = diagnostics;
        _assets = assets;
    }

    /// <summary>Looks given whole by the bake (decision 114): values only, checked when they were baked.</summary>
    public static Looks Baked() => new(new Diagnostics(), "");

    /// <summary>A look type's name in the data (<c>texture</c>); a block's, which the data writes as a map, <c>block</c>.</summary>
    public static string Name(LookType type) => type == LookType.Block ? "block" : TypeNames[(int)type];

    /// <summary>The look type a name in the data stands for.</summary>
    /// <exception cref="ArgumentException">No look type has that name.</exception>
    public static LookType TypeOf(string name) =>
        Array.IndexOf(TypeNames, name) is var at and >= 0
            ? (LookType)at
            : throw new ArgumentException($"`{name}` isn't a look type.", nameof(name));

    /// <summary>An entry's values, given whole by the bake.</summary>
    public void Set(string section, int index, IReadOnlyList<LookValue> values) => _values[(section, index)] = values;

    /// <summary>An entry's values, or none.</summary>
    public IReadOnlyList<LookValue> Of(string section, int index) =>
        _values.TryGetValue((section, index), out var values) ? values : [];

    /// <summary>
    /// A section's <c>look_schema</c>, its fields in the order written; null when no file writes one. Read from the
    /// YAML only: what an engine kit's classes are written from (decision 504), never given by the bake.
    /// </summary>
    public IReadOnlyList<LookField>? Schema(string section) =>
        _schemas.TryGetValue(section, out var fields) ? fields : null;

    /// <summary>
    /// The fields an entry's own <c>look_schema</c> adds to its section's, in the order written; none when it adds
    /// none. A block of the section's it adds fields to is there with those fields only (decision 518). Read from the
    /// YAML only, as <see cref="Schema"/>.
    /// </summary>
    public IReadOnlyList<LookField> Added(string section, int index) =>
        _added.TryGetValue((section, index), out var fields) ? fields : [];

    /// <summary>
    /// <paramref name="schema"/>'s fields with <paramref name="added"/>, an entry's additions: a block both write holding
    /// the section's fields then the entry's, merged so at every depth, as decision 292 merges a trait's fields.
    /// </summary>
    public static IReadOnlyList<LookField> Merged(IReadOnlyList<LookField> schema, IReadOnlyList<LookField> added)
    {
        if (added.Count == 0)
            return schema;
        var fields = new List<LookField>(schema.Count + added.Count);
        foreach (var field in schema)
        {
            fields.Add(
                field.Type == LookType.Block
                && added.AsValueEnumerable().FirstOrDefault(a => a.Name == field.Name) is { Type: LookType.Block } more
                    ? field with
                    {
                        Fields = Merged(field.Fields, more.Fields),
                    }
                    : field
            );
        }
        foreach (var field in added)
        {
            if (!schema.AsValueEnumerable().Any(f => f.Name == field.Name))
                fields.Add(field);
        }
        return fields;
    }

    /// <summary>Reads a section's <c>look_schema</c>.</summary>
    public void ReadSchema(string section, DataNode schema) => _schemas[section] = Fields(schema, [], "");

    /// <summary>Reads an entry's <c>look_schema</c> additions and its <c>look</c> values.</summary>
    /// <param name="shown">Where the entry is written, as messages name it (<c>units.grunt</c>).</param>
    public void ReadEntry(string section, int index, string shown, DataValue id, DataMap entry)
    {
        var sectionFields = _schemas.TryGetValue(section, out var declared) ? declared : [];
        var fields = sectionFields;
        if (entry.Get(DataReader.LookSchema) is { } schema && Fields(schema, sectionFields, "") is { Count: > 0 } added)
        {
            fields = Merged(sectionFields, added);
            _added[(section, index)] = added;
        }
        var look = entry.Get(DataReader.Look);
        if (look is not null && fields.Count == 0)
        {
            _diagnostics.Error(look.Range, $"`{section}` has no `look_schema`: declare there what its entries show.");
            return;
        }
        if (fields.Count == 0)
            return;

        var values = new List<LookValue>();
        var map = look switch
        {
            DataMap written => written,
            null or DataValue { IsNull: true } => new DataMap(id.Range, []),
            _ => null,
        };
        if (map is null)
        {
            _diagnostics.Error(
                look!.Range, // !: not null, the switch's arms
                "`look` is a map of the values its schema asks for: `look: { name: Goblin }`."
            );
            return;
        }
        Values(section, shown, id, map, fields, "", values);
        _values[(section, index)] = values;
    }

    // The values `map` writes for `fields`, those of a block under `path` (`badge.`), each checked; then each text, color
    // and number field it leaves out, which the data must write (decision 101), inside a block it leaves out too.
    private void Values(
        string section,
        string shown,
        DataValue id,
        DataMap map,
        IReadOnlyList<LookField> fields,
        string path,
        List<LookValue> values
    )
    {
        foreach (var (name, value) in map.Pairs)
        {
            if (fields.AsValueEnumerable().FirstOrDefault(field => field.Name == name.Text) is not { } field)
            {
                _diagnostics.NotImplemented(
                    name.Range,
                    $"{section}.look.{path}{name.Text}",
                    name.Text,
                    fields.AsValueEnumerable().Select(f => f.Name).ToArray(),
                    $"{shown}.look.{path}{name.Text}"
                );
                continue;
            }
            if (field.Type == LookType.Block)
            {
                if (Block(value) is { } block)
                {
                    Values(section, shown, id, block, field.Fields, $"{path}{field.Name}.", values);
                }
                else
                {
                    _diagnostics.Error(
                        value.Range,
                        $"`{path}{field.Name}` is a block, a map of its fields: `{field.Name}: {{ {field.Fields.AsValueEnumerable().Select(static f => $"{f.Name}: ...").JoinToString(", ")} }}`."
                    );
                }
                continue;
            }
            if (Value(field, value, path) is { } text)
                values.Add(new LookValue(path + field.Name, field.Type, text, value.Range));
        }
        foreach (var field in fields)
        {
            if (map.Get(field.Name) is not null)
                continue;
            if (field.Type is LookType.Text or LookType.Color or LookType.Number)
                _diagnostics.Error(id.Range, $"`{shown}` needs `{path}{field.Name}` in its `look`."); // decision 101
            else if (field.Type == LookType.Block)
                Values(section, shown, id, new DataMap(id.Range, []), field.Fields, $"{path}{field.Name}.", values);
        }
    }

    // A block's map as the entry's `look` writes it, nothing being an empty one; null when it's no map.
    private static DataMap? Block(DataNode value) =>
        value switch
        {
            DataMap map => map,
            DataValue { IsNull: true } => new DataMap(value.Range, []),
            _ => null,
        };

    // The fields of a `look_schema`, or of a block in one under `path` (`badge.`); `section`, the section's fields at
    // that place when it's an entry's, which it adds to and never changes. A block the section has too is the entry's
    // additions to it, left out when it adds none.
    private List<LookField> Fields(DataNode schema, IReadOnlyList<LookField> section, string path)
    {
        var fields = new List<LookField>();
        if (schema is DataValue { IsNull: true })
            return fields;
        if (schema is not DataMap map)
        {
            _diagnostics.Error(
                schema.Range,
                "`look_schema` is a map of fields and their types: `look_schema: { name: text, icon: texture }`."
            );
            return fields;
        }
        foreach (var (name, type) in map.Pairs)
        {
            // A value's field is its path, a block's names before it (decision 518): a `.` in a name would read as one.
            if (name.Text.Contains('.', StringComparison.Ordinal))
            {
                _diagnostics.Error(
                    name.Range,
                    $"`{path}{name.Text}`: a look field's name has no `.`, which goes between a block's name and its fields: write the block, `{name.Text[..name.Text.IndexOf('.', StringComparison.Ordinal)]}: {{ ... }}`, or name it otherwise."
                );
                continue;
            }
            var existing = section.AsValueEnumerable().FirstOrDefault(field => field.Name == name.Text);
            if (type is DataMap block)
            {
                if (existing is { Type: LookType.Block })
                {
                    if (Fields(block, existing.Fields, $"{path}{name.Text}.") is { Count: > 0 } more)
                        fields.Add(new LookField(name.Text, LookType.Block, name.Range, more));
                }
                else if (existing is not null)
                {
                    Changed(name, path, existing);
                }
                else
                {
                    fields.Add(
                        new LookField(name.Text, LookType.Block, name.Range, Fields(block, [], $"{path}{name.Text}."))
                    );
                }
                continue;
            }
            if (type is not DataValue { IsNull: false, Quoted: false } typeName)
            {
                _diagnostics.Error(
                    type.Range,
                    $"`{path}{name.Text}`'s type is one word, {string.Join(", ", TypeNames)}, or a map of its fields, a block: `badge: {{ icon: texture }}`."
                );
                continue;
            }
            var at = Array.IndexOf(TypeNames, typeName.Text);
            if (at < 0)
            {
                var message = $"`{typeName.Text}` isn't implemented yet as a look type";
                if (Array.FindIndex(Renamed, renamed => renamed.Old == typeName.Text) is var was and >= 0)
                    message += $": did you mean `{Renamed[was].New}`, its new name (decision {Renamed[was].Decision})?";
                else if (Suggestions.Closest(typeName.Text, TypeNames) is { } closest)
                    message += $": did you mean `{closest}`?";
                _diagnostics.NotImplemented(typeName.Range, $"look type {typeName.Text}", message);
                continue;
            }
            if (existing is not null)
            {
                Changed(name, path, existing);
                continue;
            }
            fields.Add(new LookField(name.Text, (LookType)at, name.Range));
        }
        return fields;
    }

    // An entry's `look_schema` writing a field its section's has: never changed, a block for a slot nor a slot for one.
    private void Changed(DataValue name, string path, LookField existing) =>
        _diagnostics.Error(
            name.Range,
            $"`{path}{name.Text}` is already in the section's `look_schema` at {existing.At.Place}: an entry adds look fields, never changes one."
        );

    // A value of `field`, in a block under `path` (`badge.`): its text, or null when it's refused, said.
    private string? Value(LookField field, DataNode node, string path)
    {
        if (node is not DataValue { IsNull: false } value)
        {
            _diagnostics.Error(node.Range, $"`{path}{field.Name}` is {Describe(field.Type)}.");
            return null;
        }
        switch (field.Type)
        {
            case LookType.Text:
                return value.Text;
            case LookType.Color when ColorPattern().IsMatch(value.Text):
                return value.Text;
            case LookType.Number
                when !value.Quoted
                    && decimal.TryParse(
                        value.Text,
                        NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture,
                        out _
                    ):
                return value.Text;
            case LookType.Color or LookType.Number:
                _diagnostics.Error(value.Range, $"`{path}{field.Name}` is {value.Text}: write {Describe(field.Type)}.");
                return null;
            default:
                return Asset(field, value, path);
        }
    }

    // Decision 102: relative to our assets root; `messy:` and the like name another content's root,
    // which comes with mods. `at`: the block's path before the field (`badge.`), as messages name it.
    private string? Asset(LookField field, DataValue value, string at)
    {
        var path = value.Text;
        // A drive (`C:`) is an absolute path on every OS, refused below; any longer prefix names another content.
        var colon = path.IndexOf(':', StringComparison.Ordinal);
        if (colon > 1 && path.IndexOf('/', StringComparison.Ordinal) is var slash && (slash < 0 || colon < slash))
        {
            _diagnostics.NotImplemented(
                value.Range,
                "asset paths of another content",
                $"`{path[..(colon + 1)]}` paths (another content's assets) aren't implemented yet: they come with mods"
            );
            return null;
        }
        if (
            path.Length == 0
            || colon == 1
            || Path.IsPathRooted(path)
            || path.Contains('\\', StringComparison.Ordinal)
            || path.Split('/').AsValueEnumerable().Any(static part => part is "" or "." or "..")
        )
        {
            _diagnostics.Error(
                value.Range,
                $"`{at}{field.Name}` is `{path}`: write a path under the assets root, with `/` between names, no `.` or `..`."
            );
            return null;
        }
        if (!ExistsAsWritten(path))
        {
            _diagnostics.Error(
                value.Range,
                $"`{path}` isn't a file under the assets root `{_assets}` (letter case counts)."
            );
            return null;
        }
        return path;
    }

    // Each folder and the file, with the case as written: Windows and macOS ignore case, Linux and
    // packed games don't, so `check` must answer the same everywhere.
    private bool ExistsAsWritten(string path)
    {
        var at = _assets;
        var parts = path.Split('/');
        for (var i = 0; i < parts.Length; i++)
        {
            if (!Directory.Exists(at))
                return false;
            var last = i == parts.Length - 1;
            var names = last ? Directory.EnumerateFiles(at) : Directory.EnumerateDirectories(at);
            if (
                !names
                    .AsValueEnumerable()
                    .Any(name => string.Equals(Path.GetFileName(name), parts[i], StringComparison.Ordinal))
            )
            {
                return false;
            }

            at = Path.Combine(at, parts[i]);
        }
        return true;
    }

    private static string Describe(LookType type) =>
        type switch
        {
            LookType.Text => "text",
            LookType.Color => "a color, `\"#5A8C3C\"`",
            LookType.Number => "a number",
            _ => $"a path to a {TypeNames[(int)type]} under the assets root",
        };

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex ColorPattern();
}
