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
/// <param name="Block">A block's class, the property's type (decision 518); null for any other slot.</param>
internal sealed record GodotSlot(LookField Field, string Name, string Stored, GodotClass? Block = null);

/// <summary>
/// A look class: a section's; an entry's that adds fields of its own, deriving the section's; a block's (decision 518);
/// or an entry's that adds fields to a block, deriving the block's.
/// </summary>
/// <param name="Name">Its name, its file's too (<c>BuildingLook</c>).</param>
/// <param name="Base">The class it derives, for an entry's; null for a section's or a block's.</param>
/// <param name="Slots">Its own slots, in the order written.</param>
internal sealed record GodotClass(string Name, string? Base, IReadOnlyList<GodotSlot> Slots);

/// <summary>Every look class of the data, named and checked by <see cref="GodotLookFiles.Plan"/>.</summary>
internal sealed class GodotLookPlan
{
    /// <summary>Each section's class, by the section's key.</summary>
    public Dictionary<string, GodotClass> Sections { get; } = new(StringComparer.Ordinal);

    /// <summary>Each entry's class adding slots of its own, by its section's key and its own.</summary>
    public Dictionary<(string Section, string Key), GodotClass> Entries { get; } = [];

    /// <summary>
    /// Each block's class (decision 518), in the order found, with where each block it's the class of is declared
    /// (<c>critters.look_schema.badge</c>): blocks of the same key and slots share one.
    /// </summary>
    public List<(GodotClass Type, List<string> Places)> Blocks { get; } = [];

    /// <summary>
    /// Each entry's class adding slots to a block, in the order planned, with its section's key, its own, and the
    /// block's path in the look (<c>badge</c>, <c>badge.frame</c>).
    /// </summary>
    public List<(string Section, string Key, string Path, GodotClass Type)> EntryBlocks { get; } = [];

    /// <summary>The class of the entry's block at <paramref name="path"/> adding slots to it; null when it adds none.</summary>
    public GodotClass? EntryBlock(string section, string key, string path)
    {
        foreach (var block in EntryBlocks)
        {
            if (block.Section == section && block.Key == key && block.Path == path)
                return block.Type;
        }
        return null;
    }
}

/// <summary>A resource of an entry's look: the look's own, or a block's, a sub-resource of the look's <c>.tres</c>.</summary>
/// <param name="Type">Its class: the entry's, or for a block the entry's deriving it, or else the block's.</param>
/// <param name="Slots">Every slot of it, its own class's first, then its base's, as Godot orders their properties.</param>
/// <param name="Path">The look's path to it, which its slots' values' fields start with: none, or <c>badge.</c>.</param>
/// <param name="Id">Its sub-resource's id in the file, <c>rat_badge</c>; none for the look's own.</param>
/// <param name="Blocks">Each of its blocks' resource, by the block slot's stored name.</param>
internal sealed record GodotResource(
    GodotClass Type,
    IReadOnlyList<GodotSlot> Slots,
    string Path,
    string Id,
    IReadOnlyDictionary<string, GodotResource> Blocks
);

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

    // The kit's look with a prefab, which a class declaring the look's own prefab slot implements (decision 518).
    private const string PrefabLook = "global::Loum.GodotKit.IPrefabLook";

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
    /// The classes for <paramref name="sections"/>, named and checked: a section's <c>BuildingLook</c>; an entry's adding
    /// fields, <c>GoblinShamanLook</c>, or with its section's name when another class has that already
    /// (<c>GoblinShamanUnitLook</c>); a block's, after its key, <c>BadgeLook</c>, or with its section's name when another
    /// class with other slots has that already (<c>UnitBadgeLook</c>), blocks of the same key and slots sharing one; an
    /// entry's adding fields to a block, <c>GoblinShamanBadgeLook</c> (decision 518). A name taken so is said in
    /// <paramref name="notes"/>. What C# or Godot would refuse (a slot named as a member every resource has, as its class,
    /// or as a sound's key; a sound without the game's keys) is said in <paramref name="refused"/>, and leaves its class
    /// out.
    /// </summary>
    public static GodotLookPlan Plan(
        IReadOnlyList<LookSection> sections,
        LookTarget target,
        List<string> notes,
        List<string> refused
    )
    {
        var planner = new Planner(target, notes, refused);
        var plan = planner.Plan;
        var names = new Dictionary<string, string>(StringComparer.Ordinal); // each section's class name: looked up only
        foreach (var section in sections)
        {
            var name = DataKeys.Pascal(DataKeys.Singular(section.Key)) + Suffix;
            if (!planner.Taken.Add(name))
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
            names.Add(section.Key, name);
        }
        foreach (var section in sections)
        {
            if (
                names.TryGetValue(section.Key, out var name)
                && planner.Slots($"{section.Key}.look_schema.", section.Key, name, section.Fields, []) is { } slots
            )
            {
                plan.Sections.Add(section.Key, new GodotClass(name, null, slots));
            }
        }
        foreach (var section in sections)
        {
            if (!plan.Sections.TryGetValue(section.Key, out var sectionClass))
                continue;
            foreach (var entry in section.Entries)
            {
                var (own, blocks) = Split(entry.Added, sectionClass.Slots);
                if (own.Count > 0)
                    planner.Entry(section.Key, entry.Key, own, sectionClass);
                foreach (var (added, slot) in blocks)
                    planner.EntryBlock(section.Key, entry.Key, added.Name, added, slot.Block!); // !: Split's blocks have one
            }
        }
        return plan;
    }

    // An entry's additions at a place of its look: the fields new there, and those adding fields to a block its section
    // has there, each with that block's slot.
    private static (List<LookField> Own, List<(LookField Added, GodotSlot Slot)> Blocks) Split(
        IReadOnlyList<LookField> added,
        IReadOnlyList<GodotSlot> slots
    )
    {
        var own = new List<LookField>();
        var blocks = new List<(LookField, GodotSlot)>();
        foreach (var field in added)
        {
            if (
                field.Type == LookType.Block
                && slots.AsValueEnumerable().FirstOrDefault(s => s.Field.Name == field.Name) is { Block: not null } slot
            )
            {
                blocks.Add((field, slot));
            }
            else
            {
                own.Add(field);
            }
        }
        return (own, blocks);
    }

    // The planning of the classes: the names taken, and each block class's slots, as Shape writes them.
    private sealed class Planner
    {
        private readonly LookTarget _target;
        private readonly List<string> _notes;
        private readonly List<string> _refused;

        // Each block class's slots, by its name: a block of the same key and slots takes it. Looked up only.
        private readonly Dictionary<string, string> _shapes = new(StringComparer.Ordinal);

        public Planner(LookTarget target, List<string> notes, List<string> refused)
        {
            _target = target;
            _notes = notes;
            _refused = refused;
            Taken = new HashSet<string>(StringComparer.Ordinal) { target.Service, Extensions(target) };
        }

        public GodotLookPlan Plan { get; } = new();

        /// <summary>Every class's name planned, and the service's and its extensions': looked up only.</summary>
        public HashSet<string> Taken { get; }

        /// <summary>An entry's class, adding <paramref name="fields"/> to its section's class <paramref name="above"/>.</summary>
        public void Entry(string section, string key, IReadOnlyList<LookField> fields, GodotClass above)
        {
            if (Name(DataKeys.Pascal(key), section, "", $"{section}.{key}", "the entry") is not { } name)
                return;
            if (Slots($"{section}.{key}.look_schema.", section, name, fields, above.Slots) is { } slots)
                Plan.Entries.Add((section, key), new GodotClass(name, above.Name, slots));
        }

        /// <summary>
        /// An entry's class for the block at <paramref name="path"/> it adds fields to, deriving the block's class
        /// <paramref name="above"/>, when it adds some there; then the same for each block in it it adds fields to.
        /// </summary>
        public void EntryBlock(string section, string key, string path, LookField added, GodotClass above)
        {
            var (own, blocks) = Split(added.Fields, above.Slots);
            if (
                own.Count > 0
                && Name(
                    DataKeys.Pascal(key),
                    section,
                    DataKeys.Pascal(added.Name),
                    $"{section}.{key}.look_schema.{path}",
                    "the block"
                )
                    is { } name
                && Slots($"{section}.{key}.look_schema.{path}.", section, name, own, above.Slots) is { } slots
            )
            {
                Plan.EntryBlocks.Add((section, key, path, new GodotClass(name, above.Name, slots)));
            }
            foreach (var (inner, slot) in blocks)
                EntryBlock(section, key, $"{path}.{inner.Name}", inner, slot.Block!); // !: Split's blocks have one
        }

        // A new class's name, `<first><then>Look`, or with its section's name between them when another class has that,
        // said; null, said, when both are taken.
        private string? Name(string first, string section, string then, string place, string what)
        {
            var name = first + then + Suffix;
            if (Taken.Add(name))
                return name;
            var qualified = first + DataKeys.Pascal(DataKeys.Singular(section)) + then + Suffix;
            if (!Taken.Add(qualified))
            {
                _refused.Add(
                    $"`{place}`'s looks would be `{name}` or `{qualified}`, which other classes are: rename {what}."
                );
                return null;
            }
            _notes.Add($"{place}: `{name}` was taken, its class named `{qualified}`");
            return qualified;
        }

        // The class of the block `field` declared at `where`: the class of a block of the same key and slots when one is
        // planned already; else a new one after its key, `BadgeLook`, or with its section's name before when another
        // class has that (`UnitBadgeLook`), said; null, said, when it can't be.
        private GodotClass? Block(string where, string section, LookField field)
        {
            var place = where + field.Name;
            var shape = Shape(field.Fields);
            var name = DataKeys.Pascal(field.Name) + Suffix;
            var qualified = DataKeys.Pascal(DataKeys.Singular(section)) + name;
            foreach (var candidate in new[] { name, qualified })
            {
                if (
                    Plan.Blocks.AsValueEnumerable().FirstOrDefault(b => b.Type.Name == candidate) is
                    { Type: not null } same
                )
                {
                    if (_shapes[candidate] == shape)
                    {
                        Shared(place, same.Type);
                        return same.Type;
                    }
                    continue;
                }
                if (!Taken.Add(candidate))
                    continue;
                if (candidate == qualified)
                    _notes.Add($"{place}: `{name}` was taken, its class named `{qualified}`");
                _shapes.Add(candidate, shape);
                if (Slots($"{place}.", section, candidate, field.Fields, []) is not { } slots)
                    return null;
                var type = new GodotClass(candidate, null, slots);
                Plan.Blocks.Add((type, [place]));
                return type;
            }
            _refused.Add(
                $"`{place}` (at {field.At.Place}) would be the class `{name}` or `{qualified}`, which other classes are: rename the block."
            );
            return null;
        }

        // A block declared at `place` sharing `type`: that place added to its class's, and each block's in it to theirs.
        private void Shared(string place, GodotClass type)
        {
            Plan.Blocks.AsValueEnumerable().First(b => b.Type == type).Places.Add(place);
            foreach (var slot in type.Slots)
            {
                if (slot.Block is { } inner)
                    Shared($"{place}.{slot.Field.Name}", inner);
            }
        }

        // A block's slots, each by its name and type, a block's by its own: blocks of the same key and shape share a class.
        private static string Shape(IReadOnlyList<LookField> fields) =>
            fields
                .AsValueEnumerable()
                .Select(static f =>
                    f.Type == LookType.Block
                        ? $"{f.Name}{{{Shape(f.Fields)}}}"
                        : $"{f.Name}:{Authoring.Looks.Name(f.Type)}"
                )
                .JoinToString(',');

        /// <summary>
        /// A class's own slots, each named, a block's with its class; null, said, when one can't be: not snake_case, a
        /// member every resource has, its own class, a sound's key's name another slot has (above it too:
        /// <paramref name="above"/>), a sound without the game's keys, or a block whose class can't be.
        /// </summary>
        /// <param name="where">Where the fields are declared, as said: <c>critters.look_schema.</c>.</param>
        public List<GodotSlot>? Slots(
            string where,
            string section,
            string type,
            IReadOnlyList<LookField> fields,
            IReadOnlyList<GodotSlot> above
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
                    _refused.Add(
                        $"`{where}{field.Name}` (at {field.At.Place}) can't name a property: {DataKeys.Refusal(field.Name)}"
                    );
                    fine = false;
                    continue;
                }
                var name = DataKeys.Pascal(field.Name);
                var stored = field.Type == LookType.Sound ? name + "Key" : name;
                var why =
                    field.Type == LookType.Sound && _target.Sounds is null
                        ? "a sound, and the game names no sound keys for its looks"
                    : Reserved.Contains(name) || Reserved.Contains(stored)
                        ? $"`{(Reserved.Contains(name) ? name : stored)}`, which every Godot resource has"
                    : name == type || stored == type ? $"`{type}`, its own class's name"
                    : !names.Add(name) || (stored != name && !names.Add(stored))
                        ? $"`{name}`{(stored == name ? "" : $" and `{stored}`")}, which another slot is"
                    : null;
                if (why is not null)
                {
                    _refused.Add($"`{where}{field.Name}` (at {field.At.Place}) would be {why}: rename the slot.");
                    fine = false;
                    continue;
                }
                if (field.Type != LookType.Block)
                {
                    slots.Add(new GodotSlot(field, name, stored));
                }
                else if (Block(where, section, field) is { } block)
                {
                    slots.Add(new GodotSlot(field, name, stored, block));
                }
                else
                {
                    fine = false;
                }
            }
            return fine ? slots : null;
        }
    }

    /// <summary>
    /// <paramref name="entry"/>'s look as its <c>.tres</c> holds it: its class and every slot, and each block's resource
    /// below, its id <c>&lt;key&gt;_&lt;block&gt;</c> (<c>rat_badge</c>, <c>rat_badge_frame</c>), the same in every
    /// rewrite; null, said in <paramref name="refused"/>, when two blocks would have one id.
    /// </summary>
    public static GodotResource? Look(GodotLookPlan plan, LookSection section, LookEntry entry, List<string> refused)
    {
        var sectionClass = plan.Sections[section.Key];
        var own = plan.Entries.GetValueOrDefault((section.Key, entry.Key));
        var ids = new HashSet<string>(StringComparer.Ordinal); // looked up only
        var fine = true;
        var look = Resource(
            own ?? sectionClass,
            own is null ? sectionClass.Slots : [.. own.Slots, .. sectionClass.Slots],
            ""
        );
        return fine ? look : null;

        GodotResource Resource(GodotClass type, IReadOnlyList<GodotSlot> slots, string path)
        {
            var blocks = new Dictionary<string, GodotResource>(StringComparer.Ordinal);
            foreach (var slot in slots)
            {
                if (slot.Block is not { } block)
                    continue;
                var at = path + slot.Field.Name;
                var mine = plan.EntryBlock(section.Key, entry.Key, at);
                var resource = Resource(
                    mine ?? block,
                    mine is null ? block.Slots : [.. mine.Slots, .. block.Slots],
                    at + "."
                );
                if (!ids.Add(resource.Id))
                {
                    refused.Add(
                        $"`{section.Key}.{entry.Key}`'s blocks would have two sub-resources `{resource.Id}`, `{at}` one of them: rename a block."
                    );
                    fine = false;
                }
                blocks.Add(slot.Stored, resource);
            }
            return new GodotResource(
                type,
                slots,
                path,
                path.Length == 0 ? "" : $"{entry.Key}_{path.TrimEnd('.').Replace('.', '_')}",
                blocks
            );
        }
    }

    // Whether `field` is the look's own prefab, which the kit's spawner instances: a slot named `prefab` of that kind on
    // a section's or an entry's class. A block's is a look visual (decision 518), so a block's class never implements it.
    private static bool IsPrefab(LookField field) => field is { Name: "prefab", Type: LookType.Prefab };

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
    /// null for <paramref name="section"/>'s own class, else the key of the entry adding slots whose class it is. A
    /// class declaring the look's own <c>prefab</c> implements the kit's <c>IPrefabLook</c> (decision 518).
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
        Body(
            text,
            type,
            entry is not null,
            "decisions 97 and 504",
            "An empty look, every slot unset: what Godot makes when it loads an entry's <c>.tres</c>, before setting the slots the file holds. Read a look through the kit's <see cref=\"global::Loum.GodotKit.ILooks\"/> rather than making one.",
            target,
            type.Slots.AsValueEnumerable().Any(static s => IsPrefab(s.Field)) ? PrefabLook : null
        );
        return text.ToString();
    }

    /// <summary>
    /// A block's class's text (decision 518): a <c>[GlobalClass]</c> resource, a property a slot of the block, each with
    /// what it is; <paramref name="places"/>, where each block it's the class of is declared
    /// (<c>critters.look_schema.badge</c>).
    /// </summary>
    public static string BlockText(GodotClass type, IReadOnlyList<string> places, LookTarget target)
    {
        var text = new StringBuilder();
        Header(text);
        text.Append(CultureInfo.InvariantCulture, $"namespace {target.Namespace};\n\n");
        var declared =
            places.Count == 1
                ? $"<c>{SecurityElement.Escape(places[0])}</c>"
                : $"{places.AsValueEnumerable().Take(places.Count - 1).Select(static p => $"<c>{SecurityElement.Escape(p)}</c>").JoinToString(", ")} and <c>{SecurityElement.Escape(places[^1])}</c>";
        text.Append("/// <summary>\n");
        text.Append(
            "/// A block of slots in the game's looks: each entry's look holds its own, a sub-resource of the entry's <c>.tres</c>,\n"
        );
        text.Append(
            "/// which the look's property of the block's name gives, never null. A value the data writes shows read-only in\n"
        );
        text.Append(
            "/// Godot's inspector, and an asset slot the data leaves out is the artist's, set there. Declared at\n"
        );
        text.Append(CultureInfo.InvariantCulture, $"/// {declared}.\n");
        text.Append("/// </summary>\n");
        Body(text, type, isSealed: false, "decisions 504 and 518", EmptyBlock, target);
        return text.ToString();
    }

    /// <summary>
    /// The text of the class of <paramref name="entry"/>'s block at <paramref name="path"/> (<c>badge</c>,
    /// <c>badge.frame</c>), adding slots to the block's class (decision 518).
    /// </summary>
    public static string EntryBlockText(GodotClass type, string section, string entry, string path, LookTarget target)
    {
        var property = path.Split('.').AsValueEnumerable().Select(DataKeys.Pascal).JoinToString('.');
        var text = new StringBuilder();
        Header(text);
        text.Append(CultureInfo.InvariantCulture, $"namespace {target.Namespace};\n\n");
        text.Append("/// <summary>\n");
        text.Append(
            CultureInfo.InvariantCulture,
            $"/// What <c>{section}.{entry}</c> shows in its block <c>{path}</c> beyond every entry of <c>{section}:</c>: the slots its\n"
        );
        text.Append(
            CultureInfo.InvariantCulture,
            $"/// own <c>look_schema</c> adds there. Its look's <c>{property}</c> gives it as the block's <see cref=\"{type.Base}\"/>: cast\n"
        );
        text.Append(
            "/// it to this class to read them. A value the data writes shows read-only in Godot's inspector, and an asset slot\n"
        );
        text.Append("/// the data leaves out is the artist's, set there.\n");
        text.Append("/// </summary>\n");
        Body(text, type, isSealed: true, "decisions 504 and 518", EmptyBlock, target);
        return text.ToString();
    }

    // A block's constructor's summary.
    private const string EmptyBlock =
        "An empty block, every slot unset: what Godot makes when it loads an entry's <c>.tres</c>, before setting the slots the file holds. Read it from its look rather than making one.";

    // A class's remarks, its declaration and its members, after its summary: its constructor, written out as C# would
    // write it to carry its summary (X8), the reference listing it all the same; then a property a slot. `implements`,
    // the kit's interface it implements beside its base, or null.
    private static void Body(
        StringBuilder text,
        GodotClass type,
        bool isSealed,
        string decisions,
        string constructor,
        LookTarget target,
        string? implements = null
    )
    {
        text.Append(
            CultureInfo.InvariantCulture,
            $"/// <remarks>Written by Write looks from the data's look schemas ({decisions}): never edit it.</remarks>\n"
        );
        text.Append("[global::Godot.GlobalClass]\n");
        text.Append(
            CultureInfo.InvariantCulture,
            $"public {(isSealed ? "sealed " : "")}partial class {type.Name} : {type.Base ?? "global::Godot.Resource"}{(implements is null ? "" : $", {implements}")}\n{{\n"
        );
        Summary(text, constructor);
        text.Append(CultureInfo.InvariantCulture, $"    public {type.Name}() {{ }}\n");
        foreach (var slot in type.Slots)
        {
            text.Append('\n');
            Property(text, slot, target);
        }
        text.Append("}\n");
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
            case LookType.Block:
                var block = slot.Block!; // !: a block's slot has its class (Plan)
                Summary(
                    text,
                    $"<c>{field}</c>: a block of slots, its own resource, a sub-resource of each entry's <c>.tres</c>; never null. For an entry adding slots to it, a class deriving <see cref=\"{block.Name}\"/>: cast it to read them."
                );
                text.Append(
                    CultureInfo.InvariantCulture,
                    $"    [global::Godot.Export]\n    public {block.Name} {slot.Name} {{ get; set; }} = new();\n"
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
    /// The artist's to-do of an entry (decisions 101 and 505): each asset slot of <paramref name="look"/>, by its field's
    /// path in their order (<c>icon</c>, a block's <c>badge.icon</c>), that <paramref name="values"/>, what the entry's
    /// <c>look</c> writes, leaves out and <paramref name="existing"/>, its <c>.tres</c> (null for none), doesn't hold as
    /// the artist's: what <see cref="ResourceText"/> leaves unset.
    /// </summary>
    public static List<string> Unset(GodotResource look, IReadOnlyList<LookValue> values, GodotResourceText? existing)
    {
        var unset = new List<string>();
        Add(look, existing?.Properties);
        return unset;

        void Add(GodotResource resource, IReadOnlyList<(string Name, string Value)>? had)
        {
            var wasData = WasData(had);
            foreach (var slot in resource.Slots)
            {
                if (slot.Block is not null)
                {
                    Add(resource.Blocks[slot.Stored], BlockHad(existing, had, slot)?.Properties);
                    continue;
                }
                var path = resource.Path + slot.Field.Name;
                if (
                    slot.Field.Type is not (LookType.Text or LookType.Color or LookType.Number)
                    && !values.AsValueEnumerable().Any(v => v.Field == path)
                    && Artists(slot, had, wasData, existing) is null
                )
                {
                    unset.Add(path);
                }
            }
        }
    }

    // Whether `value` names a block's sub-resource Write looks wrote: one holding the data's sources, even none.
    private static bool IsBlock(GodotResourceText? existing, string? value) =>
        existing?.SubResource(value) is { } sub
        && GodotResourceText.Find(sub.Properties, $"metadata/{LookSources.Metadata}") is not null;

    // The sub-resource of a block the file had: the one its property names, `SubResource("rat_badge")`; null for none.
    private static GodotSubResource? BlockHad(
        GodotResourceText? existing,
        IReadOnlyList<(string Name, string Value)>? had,
        GodotSlot slot
    ) => had is null ? null : existing?.SubResource(GodotResourceText.Find(had, slot.Stored));

    // The slots a resource's data set before, from its sources (decision 100): none for no resource.
    private static Dictionary<string, string> WasData(IReadOnlyList<(string Name, string Value)>? had) =>
        had is not null && GodotResourceText.Find(had, $"metadata/{LookSources.Metadata}") is { } meta
            ? GodotResourceText.Sources(meta) ?? []
            : new Dictionary<string, string>(StringComparer.Ordinal);

    // An asset slot the data doesn't write, as the artist set it in the resource; null when unset there, when the data
    // set it there before, which goes with the data's line, or when it held a block, the slot one before (decision 518).
    // A text, color or number slot is the data's always (decision 101): one it doesn't write is its check's error, never
    // the artist's.
    private static string? Artists(
        GodotSlot slot,
        IReadOnlyList<(string Name, string Value)>? had,
        Dictionary<string, string> wasData,
        GodotResourceText? existing
    ) =>
        slot.Field.Type is LookType.Text or LookType.Color or LookType.Number ? null
        : had is not null
        && GodotResourceText.Find(had, slot.Stored) is { } artist
        && !wasData.ContainsKey(slot.Stored)
        && !IsBlock(existing, artist)
            ? artist
        : null;

    /// <summary>
    /// An entry's <c>.tres</c>, as Godot 4.8 writes it: its class's script, each value the data writes set and listed
    /// as the data's with its source (<see cref="LookSources"/>), and from <paramref name="existing"/>, the file there
    /// (null for none), each asset slot the data leaves out as the artist set it, with what it names, and the
    /// resource's own properties and other metadata, as they were; the ids and uids it had kept. Each block is a
    /// sub-resource of its class, with its id, its values and its sources, the artist's slots in it kept so too (decision
    /// 518), written even when nothing in it is set. A slot left unset in both is left out, the artist's to-do
    /// (<see cref="Unset"/>); what it drops of the file is in <paramref name="notes"/>.
    /// </summary>
    /// <param name="look">The entry's look: its class and slots, each block's below.</param>
    /// <param name="values">What the entry's <c>look</c> writes.</param>
    /// <param name="script">A class's file, a <c>res://</c> path.</param>
    /// <param name="assets">The data's assets root, a <c>res://</c> path ending in <c>/</c> (decision 102).</param>
    /// <exception cref="FormatException"><paramref name="existing"/> names a resource it doesn't hold.</exception>
    public static string ResourceText(
        GodotResource look,
        IReadOnlyList<LookValue> values,
        Func<GodotClass, string> script,
        string assets,
        GodotResourceText? existing,
        List<string> notes
    ) => new TresText(values, script, assets, existing, notes).Write(look);

    // An entry's `.tres` being written: its resources, the look's and its blocks', what they keep of the file, and the
    // external resources they name.
    private sealed class TresText(
        IReadOnlyList<LookValue> values,
        Func<GodotClass, string> script,
        string assets,
        GodotResourceText? existing,
        List<string> notes
    )
    {
        private readonly List<GodotExternal> _externals = [];

        // The new external resources, their ids given once all are known.
        private readonly List<(string Type, string Path, string Name)> _new = [];

        // Each resource written, by its id (the look's none), its properties' values made once every id is known.
        private readonly Dictionary<string, List<(string Name, Func<string> Value)>> _written = new(
            StringComparer.Ordinal
        );

        // The values kept as they were: what they name is kept too.
        private readonly List<string> _kept = [];

        public string Write(GodotResource look)
        {
            Resource(look, existing?.Properties, "");

            // What the kept values name, and what that names in turn, kept with its id: ext_resources and sub_resources.
            var subs = new Dictionary<string, GodotSubResource>(StringComparer.Ordinal); // looked up only
            var pending = new Queue<string>(_kept);
            while (pending.TryDequeue(out var value))
            {
                var (externalIds, subIds) = GodotResourceText.References(value);
                foreach (var id in externalIds)
                {
                    if (_externals.AsValueEnumerable().Any(e => e.Id == id))
                        continue;
                    _externals.Add(
                        existing!.Externals.AsValueEnumerable().FirstOrDefault(e => e.Id == id) // !: kept values are its
                            ?? throw new FormatException($"it names `ExtResource(\"{id}\")`, which it doesn't have")
                    );
                }
                foreach (var id in subIds)
                {
                    if (_written.ContainsKey(id) || subs.ContainsKey(id))
                        continue;
                    var sub =
                        existing!.SubResources.AsValueEnumerable().FirstOrDefault(s => s.Id == id) // !: kept values are its
                        ?? throw new FormatException($"it names `SubResource(\"{id}\")`, which it doesn't have");
                    subs.Add(id, sub);
                    foreach (var (_, inner) in sub.Properties)
                        pending.Enqueue(inner);
                }
            }
            Number(_externals, _new);
            _externals.Sort((a, b) => Natural(a.Id, b.Id));

            // Each of ours, its values made now that every id is known: looked up only.
            var resources = new Dictionary<string, List<(string Name, string Value)>>(StringComparer.Ordinal);

            // The sub-resources as Godot orders them: each after what it names, walking each resource's properties in
            // the order of their names.
            var order = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal); // looked up only
            Walk(Ours("")!); // !: the look's own is written

            var text = new StringBuilder();
            text.Append(
                CultureInfo.InvariantCulture,
                $"[gd_resource type=\"Resource\" script_class=\"{look.Type.Name}\" format=3{(existing?.Attribute("uid") is { } uid ? $" uid={GodotResourceText.Quote(uid)}" : "")}]\n\n"
            );
            foreach (var external in _externals)
                text.Append(external.Line).Append('\n');
            text.Append('\n');
            foreach (var id in order)
            {
                if (Ours(id) is { } ours)
                {
                    text.Append(CultureInfo.InvariantCulture, $"[sub_resource type=\"Resource\" id=\"{id}\"]\n");
                    Properties(text, ours);
                }
                else
                {
                    text.Append(subs[id].HeaderLine).Append('\n');
                    if (subs[id].Body.Length > 0)
                        text.Append(subs[id].Body).Append('\n');
                }
                text.Append('\n');
            }
            text.Append("[resource]\n");
            Properties(text, Ours("")!); // !: the look's own is written
            return text.ToString();

            void Walk(IReadOnlyList<(string Name, string Value)> properties)
            {
                foreach (
                    var (_, value) in properties.AsValueEnumerable().OrderBy(static p => p.Name, StringComparer.Ordinal)
                )
                {
                    foreach (var id in GodotResourceText.References(value).Sub)
                    {
                        if (!seen.Add(id))
                            continue;
                        Walk(Ours(id) ?? subs[id].Properties);
                        order.Add(id);
                    }
                }
            }

            // One of our resources' properties, its values made once; null for a sub-resource kept from the file.
            List<(string Name, string Value)>? Ours(string id)
            {
                if (resources.TryGetValue(id, out var made))
                    return made;
                if (!_written.TryGetValue(id, out var properties))
                    return null;
                made = [.. properties.AsValueEnumerable().Select(static p => (p.Name, p.Value()))];
                resources.Add(id, made);
                return made;
            }
        }

        private static void Properties(StringBuilder text, List<(string Name, string Value)> properties)
        {
            foreach (var (name, value) in properties)
                text.Append(name).Append(" = ").Append(value).Append('\n');
        }

        // A resource of the look, the look's own or a block's, `had` what the file held for it (null for nothing):
        // written as the look is, each block's below it. `where` names its properties in notes: none, or `Badge.`.
        private void Resource(GodotResource resource, IReadOnlyList<(string Name, string Value)>? had, string where)
        {
            var wasData = WasData(had);
            var sources = new SortedDictionary<string, string>(StringComparer.Ordinal); // Godot sorts a dictionary's keys
            var properties = new List<(string Name, Func<string> Value)>();
            foreach (var slot in resource.Slots)
            {
                if (slot.Block is not null)
                {
                    var block = resource.Blocks[slot.Stored];
                    var value = had is null ? null : GodotResourceText.Find(had, slot.Stored);
                    var sub = BlockHad(existing, had, slot);
                    if (value is not null && sub is null)
                        notes.Add($"`{where}{slot.Stored}` named no sub-resource of the file: written anew");
                    Resource(block, sub?.Properties, $"{where}{slot.Stored}.");
                    properties.Add((slot.Stored, () => $"SubResource(\"{block.Id}\")"));
                    continue;
                }
                var path = resource.Path + slot.Field.Name;
                if (values.AsValueEnumerable().FirstOrDefault(v => v.Field == path) is { } written)
                {
                    sources[slot.Stored] = LookSources.Of(written.At.File, written.At.Line);
                    if (Written(slot, written) is { } text)
                        properties.Add((slot.Stored, text));
                    continue;
                }
                if (Artists(slot, had, wasData, existing) is { } artist)
                {
                    properties.Add((slot.Stored, () => artist));
                    _kept.Add(artist);
                }
                else if (had is not null && IsBlock(existing, GodotResourceText.Find(had, slot.Stored)))
                {
                    notes.Add($"`{where}{slot.Stored}` was a block: dropped, the slot unset");
                }
            }

            // The resource's own properties and other metadata, kept; a property no slot has any more, dropped, said.
            var before = new List<(string Name, Func<string> Value)>(); // Resource's own, before the script, as Godot writes them
            var metadata = new List<(string Name, Func<string> Value)>();
            var sourcesLine = $"metadata/{LookSources.Metadata}";
            var sourcesAt = -1;
            foreach (var (name, value) in had ?? [])
            {
                if (name == "script" || resource.Slots.AsValueEnumerable().Any(s => s.Stored == name))
                    continue;
                if (name == sourcesLine)
                {
                    sourcesAt = metadata.Count;
                    continue;
                }
                if (name.StartsWith("resource_", StringComparison.Ordinal))
                {
                    before.Add((name, () => value));
                }
                else if (name.StartsWith("metadata/", StringComparison.Ordinal))
                {
                    metadata.Add((name, () => value));
                }
                else
                {
                    notes.Add($"`{where}{name}` dropped: no slot is named so any more");
                    continue;
                }
                _kept.Add(value);
            }
            var data = Dictionary(sources);
            metadata.Insert(sourcesAt < 0 ? metadata.Count : sourcesAt, (sourcesLine, () => data));

            // The script last among the new ones, as Godot finds it after the slots.
            var scriptId = External("Script", script(resource.Type), "script");
            _written.Add(
                resource.Id,
                [.. before, ("script", () => $"ExtResource(\"{scriptId()}\")"), .. properties, .. metadata]
            );
        }

        // A value the data writes as Godot writes it, its external resource added; null for the class's default, which
        // Godot leaves out (`""` text, `0` a number). An asset's id isn't known until every new one is numbered: its text
        // is made then.
        private Func<string>? Written(GodotSlot slot, LookValue value)
        {
            switch (slot.Field.Type)
            {
                case LookType.Text:
                    return value.Value.Length == 0 ? null : () => GodotResourceText.Quote(value.Value);
                case LookType.Color:
                    var color = LookColor.Parse(value.Value);
                    return () => $"Color({Channel(color.Red)}, {Channel(color.Green)}, {Channel(color.Blue)}, 1)";
                case LookType.Number:
                    var number = (float)
                        decimal.Parse(
                            value.Value,
                            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                            CultureInfo.InvariantCulture
                        );
                    return number == 0f ? null : () => GodotResourceText.Float(number, whole: true);
                default:
                    var id = External(Assets[slot.Field.Type].Godot, assets + value.Value, slot.Field.Name);
                    return () => $"ExtResource(\"{id()}\")";
            }
        }

        // The external resource of `path`: the file's own when it has one (its id and uid kept), else a new one, numbered
        // later; its id, once known.
        private Func<string> External(string type, string path, string name)
        {
            if (_externals.AsValueEnumerable().FirstOrDefault(e => e.Path == path && e.Type == type) is { } known)
                return () => known.Id;
            if (
                existing?.Externals.AsValueEnumerable().FirstOrDefault(e => e.Path == path && e.Type == type) is { } had
            )
            {
                _externals.Add(had);
                return () => had.Id;
            }
            // One external resource a file, as Godot has it, however many slots name it.
            if (!_new.AsValueEnumerable().Any(e => e.Type == type && e.Path == path))
                _new.Add((type, path, name));
            return () => _externals.AsValueEnumerable().First(e => e.Path == path && e.Type == type).Id;
        }
    }

    private static string Channel(byte channel) => GodotResourceText.Float(channel / 255f, whole: false);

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
