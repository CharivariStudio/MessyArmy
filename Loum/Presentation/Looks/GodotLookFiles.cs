using System.Globalization;
using System.Security;
using System.Text;
using Loum.Authoring;

namespace Loum.Presentation.Looks;

/// <summary>A section's looks as the data declares them (decisions 97 and 100): its schema's fields and its entries.</summary>
/// <param name="Key">The section's key: <c>buildings</c>.</param>
/// <param name="Entry">Its entries' type, the bake's handles' (<c>EntryKey&lt;BuildingEntry&gt;</c>).</param>
/// <param name="Fields">Its <c>look_schema</c>'s fields, in the order written; none when it writes none.</param>
/// <param name="Entries">Its entries, in the data's order.</param>
internal sealed record LookSection(
    string Key,
    Type Entry,
    IReadOnlyList<LookField> Fields,
    IReadOnlyList<LookEntry> Entries
);

/// <summary>An entry's look: its key, the fields its own <c>look_schema</c> adds, and the values its <c>look</c> writes.</summary>
internal sealed record LookEntry(string Key, IReadOnlyList<LookField> Added, IReadOnlyList<LookValue> Values);

/// <summary>A slot as Godot's code names it: its field, its property, and for a sound the exported key's name.</summary>
/// <param name="Field">The schema's field.</param>
/// <param name="Name">The C# property presenters read (<c>Prefab</c>).</param>
/// <param name="Stored">The property Godot stores and the inspector shows: <see cref="Name"/>, or a sound's key's name (<c>FootstepKey</c>).</param>
internal sealed record GodotSlot(LookField Field, string Name, string Stored);

/// <summary>A look class: a section's, or an entry's that adds fields of its own, deriving the section's.</summary>
/// <param name="Name">Its name, its file's too (<c>BuildingLook</c>).</param>
/// <param name="Base">The section's class it derives, for an entry's; null for a section's.</param>
/// <param name="Slots">Its own slots, in the order written.</param>
internal sealed record GodotClass(string Name, string? Base, IReadOnlyList<GodotSlot> Slots);

/// <summary>
/// The Godot side of the looks (decisions 97, 100 and 504), as text: a <c>[GlobalClass]</c> <c>Resource</c> per section
/// and per entry adding fields, the game's service, and each entry's <c>.tres</c>, merged with the one there so that the
/// artist's slots survive. Godot names a script class by its file, so a class's file is <c>BuildingLook.cs</c>: a
/// <c>.g.cs</c> would be no script, and Godot would register no class. Every text is the same on every machine: LF, no
/// time, in the data's order, as Godot 4.8 itself writes a resource, so an artist's save in the editor and a rewrite
/// here give the same bytes.
/// </summary>
internal static class GodotLookFiles
{
    /// <summary>Where, in the looks' folder, the classes and the service are.</summary>
    public const string Classes = "Generated";

    /// <summary>A section's or an entry's class name's end: <c>BuildingLook</c>.</summary>
    private const string Suffix = "Look";

    // Every member a slot's property would hide in a class deriving Godot's Resource (CS0108, and a script Godot then
    // reads wrongly): Resource's own and its bases' in GodotSharp 4.8, read from its assembly, what Godot's generators
    // add to every script class, `Script`, which stands for the object's script in GDScript, and object's own.
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "AddUserSignal",
        "Call",
        "CallDeferred",
        "Callv",
        "CanTranslateMessages",
        "CancelFree",
        "Changed",
        "Connect",
        "ConnectFlags",
        "CopyFromResource",
        "DeepDuplicateMode",
        "Disconnect",
        "Dispose",
        "Duplicate",
        "DuplicateDeep",
        "EmitChanged",
        "EmitSignal",
        "EmitSignalChanged",
        "EmitSignalPropertyListChanged",
        "EmitSignalScriptChanged",
        "EmitSignalSetupLocalToSceneRequested",
        "Equals",
        "Finalize",
        "Free",
        "GenerateSceneUniqueId",
        "Get",
        "GetClass",
        "GetGodotClassPropertyValue",
        "GetGodotMethodList",
        "GetGodotPropertyDefaultValues",
        "GetGodotPropertyList",
        "GetGodotSignalList",
        "GetHashCode",
        "GetIdForPath",
        "GetIncomingConnections",
        "GetIndexed",
        "GetInstanceId",
        "GetLocalScene",
        "GetMeta",
        "GetMetaList",
        "GetMethodArgumentCount",
        "GetMethodList",
        "GetName",
        "GetPath",
        "GetPropertyList",
        "GetReferenceCount",
        "GetRid",
        "GetSceneUniqueId",
        "GetScript",
        "GetSignalConnectionList",
        "GetSignalList",
        "GetTranslationDomain",
        "GetType",
        "HasConnections",
        "HasGodotClassMethod",
        "HasGodotClassSignal",
        "HasMeta",
        "HasMethod",
        "HasSignal",
        "HasUserSignal",
        "InitRef",
        "InstanceFromId",
        "InvokeGodotClassMethod",
        "IsBlockingSignals",
        "IsBuiltIn",
        "IsClass",
        "IsConnected",
        "IsInstanceIdValid",
        "IsInstanceValid",
        "IsLocalToScene",
        "IsQueuedForDeletion",
        "MemberwiseClone",
        "MethodName",
        "NativeConstructorNotFoundException",
        "NativeInstance",
        "NativeMemberNotFoundException",
        "NativeMethodBindNotFoundException",
        "Notification",
        "NotificationExtensionReloaded",
        "NotificationPostinitialize",
        "NotificationPredelete",
        "NotifyPropertyListChanged",
        "PropertyCanRevert",
        "PropertyGetRevert",
        "PropertyListChanged",
        "PropertyName",
        "RaiseGodotClassSignalCallbacks",
        "Reference",
        "ReferenceEquals",
        "RemoveMeta",
        "RemoveUserSignal",
        "ResetState",
        "ResourceLocalToScene",
        "ResourceName",
        "ResourcePath",
        "ResourceSceneUniqueId",
        "RestoreGodotObjectData",
        "SaveGodotObjectData",
        "Script",
        "ScriptChanged",
        "Set",
        "SetBlockSignals",
        "SetDeferred",
        "SetGodotClassPropertyValue",
        "SetIdForPath",
        "SetIndexed",
        "SetLocalToScene",
        "SetMessageTranslation",
        "SetMeta",
        "SetName",
        "SetPath",
        "SetPathCache",
        "SetSceneUniqueId",
        "SetScript",
        "SetTranslationDomain",
        "SetupLocalToScene",
        "SetupLocalToSceneRequested",
        "SignalName",
        "TakeOverPath",
        "ToSignal",
        "ToString",
        "Tr",
        "TrN",
        "Unreference",
        "WeakRef",
    };

    // The service's own members, and object's: no section's list of looks takes their names.
    private static readonly string[] ServiceMembers =
    [
        "Of",
        "Preload",
        "Equals",
        "GetHashCode",
        "GetType",
        "MemberwiseClone",
        "ReferenceEquals",
        "ToString",
    ];

    // The files each asset type is, by extension, as Godot imports or loads them; a data path to another is refused.
    private static readonly Dictionary<LookType, (string Godot, string[] Extensions, string Said)> Assets = new()
    {
        [LookType.Texture] = (
            "Texture2D",
            [".png", ".jpg", ".jpeg", ".webp", ".svg", ".bmp", ".tga", ".exr", ".hdr", ".dds", ".ktx"],
            "an image Godot imports as a texture"
        ),
        [LookType.Animation] = ("SpriteFrames", [".tres", ".res"], "a SpriteFrames resource, `.tres` or `.res`"),
        [LookType.Prefab] = ("PackedScene", [".tscn", ".scn"], "a scene, `.tscn` or `.scn`"),
    };

    /// <summary>
    /// The classes for <paramref name="sections"/>, each section's then each entry's adding fields, named and checked: a
    /// section's <c>BuildingLook</c>, an entry's <c>GoblinShamanLook</c>, or with its section's name when another class
    /// has that already (<c>GoblinUnitLook</c>), said in <paramref name="notes"/>. What C# or Godot would refuse (a slot
    /// named as a member every resource has, as its class, or as a sound's key; a sound without the game's keys) is said
    /// in <paramref name="refused"/>, and leaves its class out.
    /// </summary>
    public static (
        Dictionary<string, GodotClass> Sections,
        Dictionary<(string Section, string Key), GodotClass> Entries
    ) Plan(IReadOnlyList<LookSection> sections, LookTarget target, List<string> notes, List<string> refused)
    {
        var taken = new HashSet<string>(StringComparer.Ordinal) { target.Service, Extensions(target) }; // looked up only
        var classes = new Dictionary<string, GodotClass>(StringComparer.Ordinal);
        var entries = new Dictionary<(string, string), GodotClass>();
        foreach (var section in sections)
        {
            var name = DataKeys.Pascal(DataKeys.Singular(section.Key)) + Suffix;
            if (!taken.Add(name))
            {
                refused.Add($"`{section.Key}`'s looks would be `{name}`, which another class is: rename the section.");
                continue;
            }
            if (
                Array.IndexOf(ServiceMembers, DataKeys.Pascal(section.Key)) >= 0
                || DataKeys.Pascal(section.Key) == target.Service
            )
            {
                refused.Add(
                    $"`{section.Key}`'s list of looks would be `{target.Service}.{DataKeys.Pascal(section.Key)}`, a member every service has or the service itself: rename the section."
                );
                continue;
            }
            if (Slots(section.Key, name, section.Fields, [], target, refused) is { } slots)
                classes.Add(section.Key, new GodotClass(name, null, slots));
        }
        foreach (var section in sections)
        {
            if (!classes.TryGetValue(section.Key, out var sectionClass))
                continue;
            foreach (var entry in section.Entries)
            {
                if (entry.Added.Count == 0)
                    continue;
                var name = DataKeys.Pascal(entry.Key) + Suffix;
                if (!taken.Add(name))
                {
                    var qualified =
                        DataKeys.Pascal(entry.Key) + DataKeys.Pascal(DataKeys.Singular(section.Key)) + Suffix;
                    if (!taken.Add(qualified))
                    {
                        refused.Add(
                            $"`{section.Key}.{entry.Key}`'s looks would be `{name}` or `{qualified}`, which other classes are: rename the entry."
                        );
                        continue;
                    }
                    notes.Add($"{section.Key}.{entry.Key}: `{name}` was taken, its class named `{qualified}`");
                    name = qualified;
                }
                if (
                    Slots($"{section.Key}.{entry.Key}", name, entry.Added, sectionClass.Slots, target, refused) is
                    { } slots
                )
                {
                    entries.Add((section.Key, entry.Key), new GodotClass(name, sectionClass.Name, slots));
                }
            }
        }
        return (classes, entries);
    }

    // A class's own slots, each named; null, said, when one can't be: not snake_case, a member every resource has, its own
    // class, a sound's key's name another slot has (above it too: `above`), or a sound without the game's keys.
    private static List<GodotSlot>? Slots(
        string where,
        string type,
        IReadOnlyList<LookField> fields,
        IReadOnlyList<GodotSlot> above,
        LookTarget target,
        List<string> refused
    )
    {
        var slots = new List<GodotSlot>(fields.Count);
        var names = new HashSet<string>(StringComparer.Ordinal); // looked up only
        foreach (var slot in above)
        {
            _ = names.Add(slot.Name);
            _ = names.Add(slot.Stored);
        }
        var fine = true;
        foreach (var field in fields)
        {
            // A property is named after its slot as a handle after its key (decision 131): one way, snake_case.
            if (!DataKeys.IsSnakeCase(field.Name))
            {
                refused.Add(
                    $"`{where}.look_schema.{field.Name}` (at {field.At.Place}) can't name a property: {DataKeys.Refusal(field.Name)}"
                );
                fine = false;
                continue;
            }
            var name = DataKeys.Pascal(field.Name);
            var stored = field.Type == LookType.Sound ? name + "Key" : name;
            var why =
                field.Type == LookType.Sound && target.Sounds is null
                    ? "a sound, and the game names no sound keys for its looks"
                : Reserved.Contains(name) || Reserved.Contains(stored)
                    ? $"`{(Reserved.Contains(name) ? name : stored)}`, which every Godot resource has"
                : name == type || stored == type ? $"`{type}`, its own class's name"
                : !names.Add(name) || (stored != name && !names.Add(stored))
                    ? $"`{name}`{(stored == name ? "" : $" and `{stored}`")}, which another slot is"
                : null;
            if (why is not null)
            {
                refused.Add(
                    $"`{where}.look_schema.{field.Name}` (at {field.At.Place}) would be {why}: rename the slot."
                );
                fine = false;
                continue;
            }
            slots.Add(new GodotSlot(field, name, stored));
        }
        return fine ? slots : null;
    }

    /// <summary>
    /// Why <paramref name="section"/>'s looks can't have their folder: one named as the classes' folder, in any letter case,
    /// as a file system ignoring case would mix the two; null when they can.
    /// </summary>
    public static string? FolderRefusal(string section) =>
        string.Equals(section, Classes, StringComparison.OrdinalIgnoreCase)
            ? $"`{section}`'s looks would go in `{Classes}/`, the classes' folder: rename the section."
            : null;

    /// <summary>The class holding each section's typed <c>Of</c>, beside the service: <c>MessyLooksExtensions</c>.</summary>
    public static string Extensions(LookTarget target) => target.Service + "Extensions";

    /// <summary>A class's file, in the classes' folder: its name, so that Godot finds it as a script.</summary>
    public static string ClassFile(GodotClass type) => $"{type.Name}.cs";

    /// <summary>The service's file, in the classes' folder: no script of Godot's, so a generated file's name.</summary>
    public static string ServiceFile(LookTarget target) => $"{target.Service}.g.cs";

    /// <summary>
    /// A class's text: a <c>[GlobalClass]</c> resource, a property a slot, each with what it is; <paramref name="entry"/>
    /// null for <paramref name="section"/>'s own class, else the key of the entry adding slots whose class it is.
    /// </summary>
    public static string ClassText(GodotClass type, LookSection section, string? entry, LookTarget target)
    {
        var key = section.Key;
        var folder = SecurityElement.Escape($"res://{target.Folder.Trim('/')}/{key}");
        var text = new StringBuilder();
        Header(text);
        text.Append(CultureInfo.InvariantCulture, $"namespace {target.Namespace};\n\n");
        text.Append("/// <summary>\n");
        if (entry is null)
        {
            // A call as presenters write it, the section's first entry's handle: <c>looks.Of(Buildings.Bath)</c>.
            var example =
                section.Entries.Count > 0
                    ? $"<c>looks.Of({DataKeys.Handle(key, section.Entries[0].Key)})</c>"
                    : "<c>looks.Of(handle)</c>";
            text.Append(
                CultureInfo.InvariantCulture,
                $"/// What an entry of <c>{key}:</c> in the game's data shows on screen: a property per slot of the section's\n"
            );
            text.Append(
                CultureInfo.InvariantCulture,
                $"/// <c>look_schema</c>. Read an entry's look by its handle from the kit's <see cref=\"global::Loum.GodotKit.ILooks\"/>, {example}.\n"
            );
            text.Append(
                CultureInfo.InvariantCulture,
                $"/// Each entry's look is the resource <c>{folder}/&lt;key&gt;.tres</c>:\n"
            );
            text.Append(
                "/// a value the data writes shows read-only in Godot's inspector, and an asset slot the data leaves out is the\n"
            );
            text.Append("/// artist's, set there.\n");
        }
        else
        {
            text.Append(
                CultureInfo.InvariantCulture,
                $"/// What <c>{key}.{entry}</c> shows beyond every entry of <c>{key}:</c>: the slots its own <c>look_schema</c>\n"
            );
            text.Append(
                CultureInfo.InvariantCulture,
                $"/// adds. <c>looks.Of({DataKeys.Handle(key, entry)})</c> gives it as its section's <see cref=\"{type.Base}\"/>: cast it\n"
            );
            text.Append(
                CultureInfo.InvariantCulture,
                $"/// to this class to read them. Its look is the resource <c>{folder}/{SecurityElement.Escape(entry)}.tres</c>:\n"
            );
            text.Append(
                "/// a value the data writes shows read-only in Godot's inspector, and an asset slot the data leaves out is the\n"
            );
            text.Append("/// artist's, set there.\n");
        }
        text.Append("/// </summary>\n");
        text.Append(
            "/// <remarks>Written by Write looks from the data's look schemas (decisions 97 and 504): never edit it.</remarks>\n"
        );
        text.Append("[global::Godot.GlobalClass]\n");
        text.Append(
            CultureInfo.InvariantCulture,
            $"public {(entry is null ? "" : "sealed ")}partial class {type.Name} : {type.Base ?? "global::Godot.Resource"}\n{{\n"
        );
        // Written out, as C# would write it, to carry its summary (X8): the reference lists it all the same.
        Summary(
            text,
            "An empty look, every slot unset: what Godot makes when it loads an entry's <c>.tres</c>, before setting the slots the file holds. Read a look through the kit's <see cref=\"global::Loum.GodotKit.ILooks\"/> rather than making one."
        );
        text.Append(CultureInfo.InvariantCulture, $"    public {type.Name}() {{ }}\n");
        foreach (var slot in type.Slots)
        {
            text.Append('\n');
            Property(text, slot, target);
        }
        text.Append("}\n");
        return text.ToString();
    }

    // A slot's property: exported, so Godot stores it and the inspector shows it; a sound's an exported key's name and
    // the key it names.
    private static void Property(StringBuilder text, GodotSlot slot, LookTarget target)
    {
        var field = slot.Field.Name;
        switch (slot.Field.Type)
        {
            case LookType.Text:
                Summary(text, $"<c>{field}</c>: a text the data writes, read-only in Godot's inspector.");
                text.Append(
                    CultureInfo.InvariantCulture,
                    $"    [global::Godot.Export]\n    public string {slot.Name} {{ get; set; }} = \"\";\n"
                );
                break;
            case LookType.Color:
                Summary(text, $"<c>{field}</c>: a colour the data writes, read-only in Godot's inspector.");
                text.Append(
                    CultureInfo.InvariantCulture,
                    $"    [global::Godot.Export]\n    public global::Godot.Color {slot.Name} {{ get; set; }}\n"
                );
                break;
            case LookType.Number:
                Summary(text, $"<c>{field}</c>: a number the data writes, read-only in Godot's inspector.");
                text.Append(
                    CultureInfo.InvariantCulture,
                    $"    [global::Godot.Export]\n    public float {slot.Name} {{ get; set; }}\n"
                );
                break;
            case LookType.Sound:
                var sounds = target.Sounds!; // !: a sound slot is refused without the game's keys (Plan)
                Summary(
                    text,
                    $"<c>{field}</c>: a sound, set in Godot: the key whose name <see cref=\"{slot.Stored}\"/> holds; none (<c>default</c>) when no key has it."
                );
                text.Append(
                    CultureInfo.InvariantCulture,
                    $"    internal {sounds.KeyType} {slot.Name} =>\n        global::System.Array.Find({sounds.Keys}, key => key.Name == {slot.Stored});\n\n"
                );
                Summary(
                    text,
                    $"<c>{field}</c>: the name of the sound key it plays, as the game's sounds name it, which the artist picks in Godot's inspector."
                );
                text.Append(
                    CultureInfo.InvariantCulture,
                    $"    [global::Godot.Export]\n    public string {slot.Stored} {{ get; set; }} = \"\";\n"
                );
                break;
            default:
                var asset = Assets[slot.Field.Type];
                Summary(
                    text,
                    $"<c>{field}</c>: {(slot.Field.Type == LookType.Prefab ? "a prefab, a scene to instance in the world" : $"{Article(Authoring.Looks.Name(slot.Field.Type))} {Authoring.Looks.Name(slot.Field.Type)}")}, which the data writes or, where it doesn't, the artist sets in Godot's inspector; null until one of them sets it."
                );
                text.Append(
                    CultureInfo.InvariantCulture,
                    $"    [global::Godot.Export]\n    public global::Godot.{asset.Godot}? {slot.Name} {{ get; set; }}\n"
                );
                break;
        }
    }

    private static string Article(string word) => "aeiou".Contains(word[0], StringComparison.Ordinal) ? "an" : "a";

    private static void Summary(StringBuilder text, string summary) =>
        text.Append(CultureInfo.InvariantCulture, $"    /// <summary>{summary}</summary>\n");

    // Every generated file's first lines: what wrote it and how to write it again, then nullable on, as generated code
    // has it off.
    private static void Header(StringBuilder text) =>
        text.Append(
                "// <auto-generated/> by Write looks (decision 504), from the data's look schemas: never edit it.\n"
            )
            .Append(
                "// Project > Tools > Loum > Write looks writes it again, or `looks <data folder>` of the game's program.\n"
            )
            .Append("#nullable enable\n\n");

    /// <summary>
    /// The service's text: the game's <see cref="LookTarget.Service"/>, deriving the kit's <c>LookService</c> on the looks'
    /// folder, each section's looks listed for a preload; and beside it, each section's typed <c>Of</c> on the kit's
    /// <c>ILooks</c>, taking the bake's handle.
    /// </summary>
    public static string ServiceText(
        IReadOnlyList<LookSection> sections,
        IReadOnlyDictionary<string, GodotClass> classes,
        LookTarget target
    )
    {
        var folder = $"res://{target.Folder.Trim('/')}";
        var text = new StringBuilder();
        Header(text);
        text.Append(CultureInfo.InvariantCulture, $"namespace {target.Namespace};\n\n");
        // A call as presenters write it, the first entry's handle: <c>looks.Of(Buildings.Bath)</c>.
        var example =
            sections
                .AsValueEnumerable()
                .Where(s => classes.ContainsKey(s.Key) && s.Entries.Count > 0)
                .Select(static s => $"<c>looks.Of({DataKeys.Handle(s.Key, s.Entries[0].Key)})</c>")
                .FirstOrDefault()
            ?? "<c>looks.Of(handle)</c>";
        text.Append("/// <summary>\n");
        text.Append(
            CultureInfo.InvariantCulture,
            $"/// The game's looks, each entry's resource under <c>{SecurityElement.Escape(folder)}</c>: loaded the first time it's\n"
        );
        text.Append(
            "/// asked for and kept, a set preloaded for a loading screen. Bound in the composition as the kit's ILooks: a node\n"
        );
        text.Append(
            CultureInfo.InvariantCulture,
            $"/// takes it by <c>[Inject]</c> and reads an entry's look by the bake's handle, {example}.\n"
        );
        text.Append("/// </summary>\n");
        text.Append(
            "/// <remarks>Written by Write looks from the data's look schemas (decision 504): never edit it.</remarks>\n"
        );
        text.Append(
            CultureInfo.InvariantCulture,
            $"internal sealed class {target.Service} : global::Loum.GodotKit.LookService\n{{\n"
        );
        text.Append(
            CultureInfo.InvariantCulture,
            $"    /// <summary>The looks under <c>{SecurityElement.Escape(folder)}</c>.</summary>\n"
        );
        text.Append(
            CultureInfo.InvariantCulture,
            $"    public {target.Service}()\n        : base(\"{folder}\") {{ }}\n"
        );
        foreach (var section in sections)
        {
            if (!classes.ContainsKey(section.Key))
                continue;
            text.Append('\n');
            text.Append(
                CultureInfo.InvariantCulture,
                $"    /// <summary>Every look of <c>{section.Key}:</c>, in the data's order: what a loading screen preloads.</summary>\n"
            );
            text.Append(
                CultureInfo.InvariantCulture,
                $"    public static global::System.Collections.Generic.IReadOnlyList<global::Loum.Presentation.Looks.LookId> {DataKeys.Pascal(section.Key)} {{ get; }} =\n"
            );
            if (section.Entries.Count == 0)
            {
                text.Append("    [];\n");
                continue;
            }
            text.Append("    [\n");
            foreach (var entry in section.Entries)
            {
                text.Append(
                    CultureInfo.InvariantCulture,
                    $"        new({ContentCode.Text(section.Key)}, {ContentCode.Text(entry.Key)}),\n"
                );
            }
            text.Append("    ];\n");
        }
        text.Append("}\n\n");
        text.Append(
            CultureInfo.InvariantCulture,
            $"/// <summary>Each section's look, typed, from the kit's ILooks: {example}.</summary>\n"
        );
        text.Append(CultureInfo.InvariantCulture, $"internal static class {Extensions(target)}\n{{\n");
        var first = true;
        foreach (var section in sections)
        {
            if (!classes.TryGetValue(section.Key, out var type))
                continue;
            if (!first)
                text.Append('\n');
            first = false;
            text.Append(
                CultureInfo.InvariantCulture,
                $"    /// <summary>The look of an entry of <c>{section.Key}:</c>: a <see cref=\"{type.Name}\"/>, or for an entry adding slots, its class deriving it.</summary>\n"
            );
            text.Append(
                CultureInfo.InvariantCulture,
                $"    public static {type.Name} Of(\n        this global::Loum.GodotKit.ILooks looks,\n        global::Loum.Authoring.EntryKey<{ContentCode.TypeName(section.Entry)}> entry\n    ) => looks.Of<{type.Name}>(global::Loum.Presentation.Looks.LookId.Of(entry));\n"
            );
        }
        text.Append("}\n");
        return text.ToString();
    }

    /// <summary>
    /// The artist's to-do of an entry (decisions 101 and 505): each asset slot of <paramref name="slots"/>, by its field's
    /// name in their order, that <paramref name="values"/>, what the entry's <c>look</c> writes, leaves out and
    /// <paramref name="existing"/>, its <c>.tres</c> (null for none), doesn't hold as the artist's: what
    /// <see cref="ResourceText"/> leaves unset.
    /// </summary>
    public static List<string> Unset(
        IReadOnlyList<GodotSlot> slots,
        IReadOnlyList<LookValue> values,
        GodotResourceText? existing
    )
    {
        var wasData = WasData(existing);
        var unset = new List<string>();
        foreach (var slot in slots)
        {
            if (
                slot.Field.Type is not (LookType.Text or LookType.Color or LookType.Number)
                && !values.AsValueEnumerable().Any(v => v.Field == slot.Field.Name)
                && Artists(slot, existing, wasData) is null
            )
            {
                unset.Add(slot.Field.Name);
            }
        }
        return unset;
    }

    // The slots the file's data set before, from its sources (decision 100): none for no file.
    private static Dictionary<string, string> WasData(GodotResourceText? existing) =>
        existing?.Property($"metadata/{LookSources.Metadata}") is { } meta
            ? GodotResourceText.Sources(meta) ?? []
            : new Dictionary<string, string>(StringComparer.Ordinal);

    // An asset slot the data doesn't write, as the artist set it in the file; null when unset there, or when the data set
    // it there before, which goes with the data's line. A text, color or number slot is the data's always (decision 101):
    // one it doesn't write is its check's error, never the artist's.
    private static string? Artists(GodotSlot slot, GodotResourceText? existing, Dictionary<string, string> wasData) =>
        slot.Field.Type is LookType.Text or LookType.Color or LookType.Number ? null
        : existing?.Property(slot.Stored) is { } artist && !wasData.ContainsKey(slot.Stored) ? artist
        : null;

    /// <summary>
    /// An entry's <c>.tres</c>, as Godot 4.8 writes it: its class's script, each value the data writes set and listed
    /// as the data's with its source (<see cref="LookSources"/>), and from <paramref name="existing"/>, the file there
    /// (null for none), each asset slot the data leaves out as the artist set it, with what it names, and the
    /// resource's own properties and other metadata, as they were; the ids and uids it had kept. A slot left unset in
    /// both is left out, the artist's to-do (<see cref="Unset"/>); what it drops of the file is in <paramref name="notes"/>.
    /// </summary>
    /// <param name="type">The entry's class.</param>
    /// <param name="slots">Every slot of it, its own first, then its base's, as Godot orders their properties.</param>
    /// <param name="values">What the entry's <c>look</c> writes.</param>
    /// <param name="script">The class's file, a <c>res://</c> path.</param>
    /// <param name="assets">The data's assets root, a <c>res://</c> path ending in <c>/</c> (decision 102).</param>
    /// <exception cref="FormatException"><paramref name="existing"/> names a resource it doesn't hold.</exception>
    public static string ResourceText(
        GodotClass type,
        IReadOnlyList<GodotSlot> slots,
        IReadOnlyList<LookValue> values,
        string script,
        string assets,
        GodotResourceText? existing,
        List<string> notes
    )
    {
        var wasData = WasData(existing);
        var externals = new List<GodotExternal>();
        var newExternals = new List<(string Type, string Path, string Name)>(); // their ids given once all are known
        var sources = new SortedDictionary<string, string>(StringComparer.Ordinal); // Godot sorts a dictionary's keys
        var properties = new List<(string Name, Func<List<GodotExternal>, string> Value)>(); // asset ids known at the end
        var kept = new List<string>(); // the values kept as they were: what they name is kept too

        foreach (var slot in slots)
        {
            var value = values.AsValueEnumerable().FirstOrDefault(v => v.Field == slot.Field.Name);
            if (value is not null)
            {
                sources[slot.Stored] = LookSources.Of(value.At.File, value.At.Line);
                if (Written(slot, value, assets, existing, externals, newExternals) is { } written)
                    properties.Add((slot.Stored, written));
                continue;
            }
            if (Artists(slot, existing, wasData) is { } artist)
            {
                properties.Add((slot.Stored, _ => artist));
                kept.Add(artist);
            }
        }

        // The resource's own properties and other metadata, kept; a property no slot has any more, dropped, said.
        var before = new List<(string Name, string Value)>(); // Resource's own, before the script, as Godot writes them
        var metadata = new List<(string Name, string Value)>();
        var sourcesLine = $"metadata/{LookSources.Metadata}";
        var sourcesAt = -1;
        foreach (var (name, value) in existing?.Properties ?? [])
        {
            if (name == "script" || slots.AsValueEnumerable().Any(s => s.Stored == name))
                continue;
            if (name == sourcesLine)
            {
                sourcesAt = metadata.Count;
                continue;
            }
            if (name.StartsWith("resource_", StringComparison.Ordinal))
            {
                before.Add((name, value));
            }
            else if (name.StartsWith("metadata/", StringComparison.Ordinal))
            {
                metadata.Add((name, value));
            }
            else
            {
                notes.Add($"`{name}` dropped: no slot is named so any more");
                continue;
            }
            kept.Add(value);
        }
        metadata.Insert(sourcesAt < 0 ? metadata.Count : sourcesAt, (sourcesLine, Dictionary(sources)));

        // What the kept values name, and what that names in turn, kept with its id: ext_resources and sub_resources.
        var subs = new List<GodotSubResource>();
        var pending = new Queue<string>(kept);
        while (pending.TryDequeue(out var value))
        {
            var (externalIds, subIds) = GodotResourceText.References(value);
            foreach (var id in externalIds)
            {
                if (externals.AsValueEnumerable().Any(e => e.Id == id))
                    continue;
                externals.Add(
                    existing!.Externals.AsValueEnumerable().FirstOrDefault(e => e.Id == id) // !: kept values are its
                        ?? throw new FormatException($"it names `ExtResource(\"{id}\")`, which it doesn't have")
                );
            }
            foreach (var id in subIds)
            {
                if (subs.AsValueEnumerable().Any(s => s.Id == id))
                    continue;
                var sub =
                    existing!.SubResources.AsValueEnumerable().FirstOrDefault(s => s.Id == id) // !: kept values are its
                    ?? throw new FormatException($"it names `SubResource(\"{id}\")`, which it doesn't have");
                subs.Add(sub);
                pending.Enqueue(sub.Body);
            }
        }
        // In the file's order: a sub-resource comes before what names it.
        subs.Sort((a, b) => IndexOf(existing!, a).CompareTo(IndexOf(existing!, b))); // !: only kept ones are listed

        // The script last among the new ones, as Godot finds it after the slots.
        var scriptId = External("Script", script, "script", existing, externals, newExternals);
        Number(externals, newExternals);
        externals.Sort((a, b) => Natural(a.Id, b.Id));

        var text = new StringBuilder();
        text.Append(
            CultureInfo.InvariantCulture,
            $"[gd_resource type=\"Resource\" script_class=\"{type.Name}\" format=3{(existing?.Attribute("uid") is { } uid ? $" uid={GodotResourceText.Quote(uid)}" : "")}]\n\n"
        );
        foreach (var external in externals)
            text.Append(external.Line).Append('\n');
        text.Append('\n');
        foreach (var sub in subs)
        {
            text.Append(sub.HeaderLine).Append('\n');
            if (sub.Body.Length > 0)
                text.Append(sub.Body).Append('\n');
            text.Append('\n');
        }
        text.Append("[resource]\n");
        foreach (var (name, value) in before)
            text.Append(name).Append(" = ").Append(value).Append('\n');
        text.Append(CultureInfo.InvariantCulture, $"script = ExtResource(\"{scriptId()}\")\n");
        foreach (var (name, value) in properties)
            text.Append(name).Append(" = ").Append(value(externals)).Append('\n');
        foreach (var (name, value) in metadata)
            text.Append(name).Append(" = ").Append(value).Append('\n');
        return text.ToString();
    }

    // A value the data writes as Godot writes it, its external resource added; null for the class's default, which
    // Godot leaves out (`""` text, `0` a number). An asset's id isn't known until every new one is numbered: its text is
    // made then.
    private static Func<List<GodotExternal>, string>? Written(
        GodotSlot slot,
        LookValue value,
        string assets,
        GodotResourceText? existing,
        List<GodotExternal> externals,
        List<(string Type, string Path, string Name)> newExternals
    )
    {
        switch (slot.Field.Type)
        {
            case LookType.Text:
                return value.Value.Length == 0 ? null : _ => GodotResourceText.Quote(value.Value);
            case LookType.Color:
                var color = LookColor.Parse(value.Value);
                return _ => $"Color({Channel(color.Red)}, {Channel(color.Green)}, {Channel(color.Blue)}, 1)";
            case LookType.Number:
                var number = (float)
                    decimal.Parse(
                        value.Value,
                        NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture
                    );
                return number == 0f ? null : _ => GodotResourceText.Float(number, whole: true);
            default:
                var id = External(
                    Assets[slot.Field.Type].Godot,
                    assets + value.Value,
                    slot.Field.Name,
                    existing,
                    externals,
                    newExternals
                );
                return _ => $"ExtResource(\"{id()}\")";
        }
    }

    private static string Channel(byte channel) => GodotResourceText.Float(channel / 255f, whole: false);

    // The external resource of `path`: the file's own when it has one (its id and uid kept), else a new one, numbered
    // later; its id, once known.
    private static Func<string> External(
        string type,
        string path,
        string name,
        GodotResourceText? existing,
        List<GodotExternal> externals,
        List<(string Type, string Path, string Name)> newExternals
    )
    {
        if (externals.AsValueEnumerable().FirstOrDefault(e => e.Path == path && e.Type == type) is { } known)
            return () => known.Id;
        if (existing?.Externals.AsValueEnumerable().FirstOrDefault(e => e.Path == path && e.Type == type) is { } had)
        {
            externals.Add(had);
            return () => had.Id;
        }
        // One external resource a file, as Godot has it, however many slots name it.
        if (!newExternals.AsValueEnumerable().Any(e => e.Type == type && e.Path == path))
            newExternals.Add((type, path, name));
        return () => externals.AsValueEnumerable().First(e => e.Path == path && e.Type == type).Id;
    }

    // The new external resources numbered after those kept, in the order found, as Godot numbers them: `3_icon`.
    private static void Number(
        List<GodotExternal> externals,
        List<(string Type, string Path, string Name)> newExternals
    )
    {
        var next = 1;
        foreach (var external in externals)
        {
            var underscore = external.Id.IndexOf('_', StringComparison.Ordinal);
            if (
                underscore > 0
                && int.TryParse(
                    external.Id.AsSpan(0, underscore),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var n
                )
            )
            {
                next = Math.Max(next, n + 1);
            }
        }
        foreach (var (type, path, name) in newExternals)
        {
            var id = string.Create(CultureInfo.InvariantCulture, $"{next++}_{name}");
            while (externals.AsValueEnumerable().Any(e => e.Id == id))
                id = string.Create(CultureInfo.InvariantCulture, $"{next++}_{name}");
            externals.Add(new GodotExternal(type, null, path, id));
        }
    }

    private static int IndexOf(GodotResourceText file, GodotSubResource sub)
    {
        for (var i = 0; i < file.SubResources.Count; i++)
        {
            if (file.SubResources[i].Id == sub.Id)
                return i;
        }
        return -1;
    }

    // The sources as Godot writes a dictionary: `{}` when empty, else a pair a line, its keys sorted.
    private static string Dictionary(SortedDictionary<string, string> sources)
    {
        if (sources.Count == 0)
            return "{}";
        var text = new StringBuilder("{\n");
        var first = true;
        foreach (var (key, value) in sources)
        {
            if (!first)
                text.Append(",\n");
            first = false;
            text.Append(GodotResourceText.Quote(key)).Append(": ").Append(GodotResourceText.Quote(value));
        }
        return text.Append("\n}").ToString();
    }

    /// <summary>
    /// Godot's order of two ids: natural, ignoring case, a run of digits read as its number (<c>2_a</c> before
    /// <c>10_a</c>), as it orders a resource's external resources.
    /// </summary>
    internal static int Natural(string a, string b)
    {
        var i = 0;
        var j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsAsciiDigit(a[i]) && char.IsAsciiDigit(b[j]))
            {
                var startA = i;
                var startB = j;
                while (i < a.Length && char.IsAsciiDigit(a[i]))
                    i++;
                while (j < b.Length && char.IsAsciiDigit(b[j]))
                    j++;
                var numberA = a.AsSpan(startA, i - startA).TrimStart('0');
                var numberB = b.AsSpan(startB, j - startB).TrimStart('0');
                if (numberA.Length != numberB.Length)
                    return numberA.Length.CompareTo(numberB.Length);
                var digits = numberA.SequenceCompareTo(numberB);
                if (digits != 0)
                    return digits;
                continue;
            }
            var letter = char.ToLowerInvariant(a[i]).CompareTo(char.ToLowerInvariant(b[j]));
            if (letter != 0)
                return letter;
            i++;
            j++;
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }

    /// <summary>
    /// Why the data's asset <paramref name="value"/> can't be a slot of its type in Godot: a sound, whose data path no
    /// key of the game's names yet; a file of another kind than its type; null when it can.
    /// </summary>
    public static string? Refusal(LookType type, string value)
    {
        if (type == LookType.Sound)
        {
            return "a sound written in the data: no key of the game's sounds stands for a file yet, so leave the slot to the artist, set in Godot (decision 504)";
        }
        if (!Assets.TryGetValue(type, out var asset))
            return null;
        var extension = Path.GetExtension(value);
        return asset
            .Extensions.AsValueEnumerable()
            .Any(e => string.Equals(e, extension, StringComparison.OrdinalIgnoreCase))
            ? null
            : $"`{value}`: {Article(Authoring.Looks.Name(type))} {Authoring.Looks.Name(type)} is {asset.Said} ({string.Join(", ", asset.Extensions)})";
    }
}
