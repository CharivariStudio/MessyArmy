using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;

namespace Loum.TestSupport;

/// <summary>
/// What any game's tests call on its own data and systems (decision 394), through this assembly's
/// public doors: what a save of its sim holds, as text a snapshot can hold, and whether what it says is
/// so; and whether a load gives back the sim it was taken from: the round trip and the continuation.
/// </summary>
public static partial class SaveKit
{
    /// <summary>
    /// The sim's schema (decision 376), to keep as a <c>.verified</c> file: every saved component's, event
    /// kind's and table's fields and version (decision 449), each command kind's fields (decision 414), and each random
    /// stream and event reader by its system's type, so a change fails a test until someone reads it and says what it
    /// is; and the code's words the names
    /// read through, each section's key and scope word, each keyed trait's and event's. The data's own names aren't in
    /// it: a component of words lists its fields, each repeated for a stat once, with no bit and no place,
    /// so an edit of the data alone fails it only when it brings the first of a kind: the first hook makes
    /// the effects pass's readers, the first linked stat its words, the first stat a type owns its slices.
    /// </summary>
    public static string Schema(Sim sim)
    {
        ArgumentNullException.ThrowIfNull(sim);
        var save = sim.DescribeSave();
        var text = new StringBuilder();
        foreach (var word in save.CodeWords)
            text.AppendLine(word);
        foreach (var tag in save.Tags)
            text.AppendLine(CultureInfo.InvariantCulture, $"tag {tag}");
        foreach (var relationship in save.Relationships)
            text.AppendLine(CultureInfo.InvariantCulture, $"relationship {relationship}");
        foreach (var component in save.Components)
        {
            if (component.Typed)
                Layout(text, $"component {component.Name} v{component.Version} {component.Kind}", component);
            else
                Words(text, component);
        }
        foreach (var kind in save.Events)
            Layout(text, $"event {kind.Name} v{kind.Version}", kind);
        foreach (var table in sim.Tables) // decision 449: a system's table, by its row
            Layout(text, $"table {table.Layout.Name} v{table.Layout.Version} of {table.System}", table.Layout);
        foreach (var command in sim.CommandLayouts) // decision 414: a command kind, as the command log writes it
            Layout(text, $"command {command.Name}", command);
        foreach (var stream in save.Streams)
            text.AppendLine(CultureInfo.InvariantCulture, $"stream {stream}");
        foreach (var (system, kind) in save.Readers)
            text.AppendLine(CultureInfo.InvariantCulture, $"reader {system} {kind}");
        return text.ToString();
    }

    /// <summary>
    /// Every name the sim's save holds, whole, and the table of keys they read through (decision 399): to
    /// keep as a <c>.verified</c> file on data of a test's own, so rewording a printer fails a test until
    /// someone reads it. Not on a game's real data, every edit of which would fail it.
    /// </summary>
    public static string Names(Sim sim)
    {
        ArgumentNullException.ThrowIfNull(sim);
        var save = sim.DescribeSave();
        var table = save.KeyTable;
        var text = new StringBuilder();
        for (var line = 0; line < table.Count; line++)
        {
            var (key, owner) = table[line];
            var whole = owner < 0 ? key : $"#{owner}.{key}";
            text.AppendLine(CultureInfo.InvariantCulture, $"#{line} = {whole}");
        }
        var lists = new Dictionary<string, string>(StringComparer.Ordinal); // looked up only: a list of bits, where it's first printed
        foreach (var component in save.Components)
        {
            foreach (var field in component.Fields)
            {
                var where = $"{component.Name} {field.Text?.Whole(table) ?? field.Name}";
                if (field.Text is not null)
                    text.AppendLine(CultureInfo.InvariantCulture, $"field {where}");
                if (field.Bits is not { } bits)
                    continue;
                var whole = bits.AsValueEnumerable().Select(b => b.Whole(table)).ToArray();
                if (!lists.TryAdd(string.Join('\n', whole), where))
                {
                    text.AppendLine(
                        CultureInfo.InvariantCulture,
                        $"bits {where}: as {lists[string.Join('\n', whole)]}"
                    );
                    continue;
                }
                text.AppendLine(CultureInfo.InvariantCulture, $"bits {where}:");
                for (var bit = 0; bit < whole.Length; bit++)
                    text.AppendLine(CultureInfo.InvariantCulture, $"  {bit}: {whole[bit]}");
            }
        }
        foreach (var gauge in save.Gauges)
        {
            var zones = gauge.Zones.AsValueEnumerable().Select(z => z.Whole(table)).JoinToString(", ");
            text.AppendLine(CultureInfo.InvariantCulture, $"gauge {gauge.Stat.Whole(table)}: {zones}");
        }
        foreach (var effect in save.Effects)
            text.AppendLine(CultureInfo.InvariantCulture, $"effect {effect.Whole(table)}");
        foreach (var keys in save.Keys)
        {
            var places = keys.Keys.AsValueEnumerable().Select(k => k.Whole(table)).JoinToString(", ");
            text.AppendLine(CultureInfo.InvariantCulture, $"keys {keys.Target}: {places}");
        }
        foreach (var (_, name) in save.Entities)
            text.AppendLine(CultureInfo.InvariantCulture, $"entity {name.Whole(table)}");
        return text.ToString();
    }

    /// <summary>
    /// What a save would lose (decision 400): a save holds a template's <c>[SharedState]</c> and nothing
    /// else of its prefab, a load's spawning giving the rest from the data, so nothing else of a prefab may
    /// change in play; and what's <c>[Fixed]</c> on anything else the build made, a companion, a key, a gauge or
    /// a source, a load's build gives it again. This runs a sim <paramref name="ticks"/> ticks and compares
    /// each entity the build made with a sim just built from the same data: a prefab's every column, tag and
    /// relationship, its sparse values, a <c>[SharedState]</c> by whether it's there alone; anything else's
    /// <c>[Fixed]</c> columns, a save holding its sparse values.
    /// Each line is a difference, naming the entity and the component; none when there's none.
    /// </summary>
    /// <param name="newSim">Makes a sim, as the game does; called twice.</param>
    /// <param name="ticks">How many ticks to run the one that plays.</param>
    public static IReadOnlyList<string> TemplateChanges(Func<Sim> newSim, int ticks)
    {
        ArgumentNullException.ThrowIfNull(newSim);
        ArgumentOutOfRangeException.ThrowIfNegative(ticks);
        using var played = newSim();
        using var fresh = newSim();
        for (var tick = 0; tick < ticks; tick++)
            played.Step();
        return TemplateChanges(played, fresh);
    }

    /// <summary>What differs between each entity the build made in <paramref name="played"/> and in <paramref name="fresh"/>, as <see cref="TemplateChanges(Func{Sim}, int)"/> says it.</summary>
    internal static IReadOnlyList<string> TemplateChanges(Sim played, Sim fresh)
    {
        var found = new List<string>();
        var playedNames = EntityNames(played);
        var freshNames = EntityNames(fresh);
        var playedByName = new Dictionary<string, Entity>(StringComparer.Ordinal); // looked up only (D2)
        foreach (var (entity, name) in playedNames)
            playedByName.Add(name, entity);
        var prefabs = new HashSet<Entity>(fresh.Content.SavedPrefabs()); // looked up only (D2)
        var playedSparse = SparseOnPrefabs(played, playedNames);
        var freshSparse = SparseOnPrefabs(fresh, freshNames);
        var save = fresh.DescribeSave();
        foreach (var (entity, saved) in save.Entities)
        {
            var whole = saved.Whole(save.KeyTable);
            if (!playedByName.TryGetValue(whole, out var now))
            {
                found.Add($"{whole} is gone");
                continue;
            }
            var isPrefab = prefabs.Contains(entity);
            var was = BuiltRows(fresh, entity, isPrefab, freshNames, freshSparse);
            var rows = BuiltRows(played, now, isPrefab, playedNames, playedSparse);
            foreach (var (name, value) in was)
            {
                if (!rows.TryGetValue(name, out var held))
                    found.Add($"{whole}: {name} is gone from it");
                else if (!value.AsSpan().SequenceEqual(held))
                    found.Add($"{whole}: {name} changed in play");
            }
            foreach (var (name, _) in rows)
            {
                if (!was.ContainsKey(name))
                    found.Add($"{whole}: {name} came to it in play");
            }
        }
        found.Sort(StringComparer.Ordinal);
        return found;
    }

    private static Dictionary<Entity, string> EntityNames(Sim sim)
    {
        var save = sim.DescribeSave();
        var names = new Dictionary<Entity, string>();
        foreach (var (entity, name) in save.Entities)
            names[entity] = name.Whole(save.KeyTable);
        return names;
    }

    // What each prefab holds of a sparse component, in no table, so no type says it: only a walk of its holders can.
    private static Dictionary<Entity, List<(string Row, byte[] Value)>> SparseOnPrefabs(
        Sim sim,
        Dictionary<Entity, string> names
    )
    {
        var world = sim.World;
        var prefabs = new HashSet<Entity>(sim.Content.SavedPrefabs()); // looked up only (D2)
        var found = new Dictionary<Entity, List<(string, byte[])>>(); // looked up only (D2)
        foreach (var layout in sim.DescribeSave().Components)
        {
            if (layout.Kind != ComponentKind.Sparse)
                continue;
            var id = layout.IdIn(world);
            Holders(Entity.None);
            foreach (var target in world.SparseTargets(id))
                Holders(target);

            void Holders(Entity target)
            {
                var (holders, values) = world.SparseHolders(id, target, layout.Size);
                for (var i = 0; i < holders.Length; i++)
                {
                    var holder = new Entity(holders[i]);
                    if (!prefabs.Contains(holder))
                        continue;
                    if (!found.TryGetValue(holder, out var rows))
                        found.Add(holder, rows = []);
                    var value = values.AsSpan(i * layout.Size, layout.Size).ToArray();
                    rows.Add(($"{layout.Name}{TargetName(target, names)}", value));
                }
            }
        }
        return found;
    }

    // A pair's target as a row names it. With no name: its id, which a fresh sim building alike shares.
    private static string TargetName(Entity target, Dictionary<Entity, string> names) =>
        target.IsNone ? "" : $" of {names.GetValueOrDefault(target, $"entity {target.Id}")}";

    // What a load gives an entity from the build, by what each is, a pair's target by its name. A prefab: all it
    // holds, a save's [SharedState] with no value, since a save holds that. Anything else: what's fixed, since
    // a save's groups and columns say the rest.
    private static SortedDictionary<string, byte[]> BuiltRows(
        Sim sim,
        Entity entity,
        bool isPrefab,
        Dictionary<Entity, string> names,
        Dictionary<Entity, List<(string Row, byte[] Value)>> sparse
    )
    {
        var world = sim.World;
        var rows = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (first, second, size) in world.TypeOf(entity))
        {
            var kind = world.KindOfId(first);
            if (!isPrefab && kind is not (ComponentKind.Fixed or ComponentKind.SharedFixed))
                continue;
            var component = world.ComponentName(first) ?? RelationshipName(world, first);
            var value = new byte[kind == ComponentKind.SharedState ? 0 : size];
            if (value.Length > 0)
                world.GetBytes(entity, first, second, value);
            rows[$"{component}{TargetName(new Entity(second), names)}"] = value;
        }
        if (sparse.TryGetValue(entity, out var held))
        {
            foreach (var (row, value) in held)
                rows[row] = value;
        }
        return rows;
    }

    private static string RelationshipName(World world, ulong id)
    {
        foreach (var (name, relationship) in world.Relationships)
        {
            if (relationship.Entity.Id == id)
                return name;
        }
        return $"component {id}";
    }

    /// <summary>
    /// What reads alike in the sim's save and shouldn't (decision 391): two bits, effects or entities of
    /// one list with one name, and a <c>#n</c> twin of another block's, a collision its number hides, which
    /// a load would take for the other block's. None when each has its own, which a game's test asks of
    /// its real data.
    /// </summary>
    public static IReadOnlyList<string> Duplicates(Sim sim)
    {
        ArgumentNullException.ThrowIfNull(sim);
        var save = sim.DescribeSave();
        var table = save.KeyTable;
        var lists = new List<(string Where, IEnumerable<string> Names)>
        {
            ("effects", save.Effects.AsValueEnumerable().Select(e => e.Whole(table)).ToArray()),
            ("entities", save.Entities.AsValueEnumerable().Select(e => e.Name.Whole(table)).ToArray()),
        };
        foreach (var component in save.Components)
        {
            foreach (var field in component.Fields)
            {
                if (field.Bits is { } bits)
                {
                    lists.Add(
                        (
                            $"{component.Name} {field.Name}",
                            bits.AsValueEnumerable().Select(b => b.Whole(table)).ToArray()
                        )
                    );
                }
            }
        }
        var found = new List<string>();
        foreach (var (where, names) in lists)
            found.AddRange(Repeats(where, names));
        found.AddRange(Collisions(save.Written, table));
        return found;
    }

    /// <summary>The names a list holds twice, each time it does.</summary>
    internal static IReadOnlyList<string> Repeats(string where, IEnumerable<string> names)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal); // looked up only
        var found = new List<string>();
        foreach (var name in names)
        {
            if (!seen.Add(name))
                found.Add($"{where}: {name}");
        }
        return found;
    }

    /// <summary>The names reading alike from different blocks: twins are always of one block.</summary>
    internal static IReadOnlyList<string> Collisions(IReadOnlyList<SavedName> names, IReadOnlyList<SavedKey> table)
    {
        var first = new Dictionary<string, string>(StringComparer.Ordinal); // looked up only: what reads alike, its first block
        var found = new List<string>();
        foreach (var name in names)
        {
            var alike = name.Name.Alike(table);
            if (!first.TryAdd(alike, name.Block) && first[alike] != name.Block)
                found.Add($"{name.Name.Whole(table)}: written by {first[alike]} and by {name.Block}");
        }
        return found;
    }

    /// <summary>
    /// Whether each saved component's and event kind's list is what the runtime lays out, for any game's
    /// structs (decision 387): each field the struct has listed once, as what it is, its bytes exactly where
    /// the list says. Each line is a field that isn't; none when every list is right.
    /// </summary>
    public static IReadOnlyList<string> Layouts(Sim sim)
    {
        ArgumentNullException.ThrowIfNull(sim);
        var save = sim.DescribeSave();
        var found = new List<string>();
        foreach (var layout in save.Components.AsValueEnumerable().Concat(save.Events))
        {
            if (layout.Typed)
                found.AddRange(LayoutProblems(layout));
        }
        return found;
    }

    /// <summary>What's wrong with one struct's list; empty when it's right.</summary>
    internal static IReadOnlyList<string> LayoutProblems(SavedLayout layout)
    {
        var check = typeof(SaveKit)
            .GetMethod(nameof(Check), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(layout.GetType().GetGenericArguments()[0]); // a typed list is a SavedLayout<T>
        return (IReadOnlyList<string>)check.Invoke(null, [layout])!; // !: it's a method of this class, and returns one
    }

    private static List<string> Check<T>(SavedLayout layout)
        where T : unmanaged
    {
        var found = new List<string>();
        var leaves = new List<(string Name, FieldInfo[] Path, Type Type)>();
        Collect(typeof(T), "", [], leaves);
        var listed = new HashSet<string>(StringComparer.Ordinal); // looked up only
        foreach (var field in layout.Fields)
        {
            if (!listed.Add(field.Name))
                found.Add($"{layout.Name}: its list has {field.Name} twice");
            var at = leaves.FindIndex(l => l.Name == field.Name);
            if (at < 0)
            {
                found.Add($"{layout.Name}: its list has {field.Name}, the struct doesn't");
                continue;
            }
            CheckKind(layout, field, leaves[at].Type, found);
            object boxed = default(T);
            SetAllOnes(boxed, leaves[at].Path, 0);
            var value = (T)boxed;
            var bytes = MemoryMarshal.AsBytes(new Span<T>(ref value));
            var held = 0;
            for (var b = 0; b < bytes.Length; b++)
            {
                if (bytes[b] == 0)
                    continue;
                if (b >= field.Offset && b < field.Offset + field.Width)
                    held++;
                else
                    found.Add($"{layout.Name}: {field.Name} is at {field.Offset} for {field.Width}, but sets byte {b}");
            }
            if (held == 0)
            {
                found.Add($"{layout.Name}: {field.Name} is at {field.Offset} for {field.Width}, and sets none of them");
            }
            else if (held != field.Width)
            {
                found.Add(
                    $"{layout.Name}: {field.Name} is at {field.Offset} for {field.Width}, but holds {held} bytes"
                );
            }
        }
        foreach (var (name, _, _) in leaves)
        {
            if (!listed.Contains(name))
                found.Add($"{layout.Name}: the struct has {name}, its list doesn't");
        }
        return found;
    }

    // What the list says it holds against what the struct does, a Ref's target too: a position is read by this (S1b).
    private static void CheckKind(SavedLayout layout, SavedField field, Type type, List<string> found)
    {
        var kind = KindOf(type);
        if (kind != field.Kind)
            found.Add($"{layout.Name}: {field.Name} is listed as {field.Kind}, but is {kind?.ToString() ?? type.Name}");
        var target = kind == SavedKind.Ref ? type.GetGenericArguments()[0].FullName?.Replace('+', '.') : null;
        if (target != field.Target)
            found.Add($"{layout.Name}: {field.Name} points at {target}, its list says {field.Target}");
    }

    // A field's kind, as the generator lists it; null for what it can't.
    private static SavedKind? KindOf(Type type)
    {
        if (type == typeof(Entity))
            return SavedKind.Entity;
        if (type == typeof(GaugeRef))
            return SavedKind.Gauge;
        if (type == typeof(ZoneRef))
            return SavedKind.Zone;
        if (type == typeof(EffectRef))
            return SavedKind.Effect;
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Ref<>))
            return SavedKind.Ref;
        return Type.GetTypeCode(type.IsEnum ? Enum.GetUnderlyingType(type) : type) switch
        {
            TypeCode.Boolean => SavedKind.Bool,
            TypeCode.SByte => SavedKind.I8,
            TypeCode.Byte => SavedKind.U8,
            TypeCode.Int16 => SavedKind.I16,
            TypeCode.UInt16 or TypeCode.Char => SavedKind.U16,
            TypeCode.Int32 => SavedKind.I32,
            TypeCode.UInt32 => SavedKind.U32,
            TypeCode.Int64 => SavedKind.I64,
            TypeCode.UInt64 => SavedKind.U64,
            TypeCode.Single => SavedKind.F32,
            TypeCode.Double => SavedKind.F64,
            _ => null,
        };
    }

    // Every field a list names, a nested struct's flat, a position or an Entity as one: one int or long inside.
    internal static void Collect(Type type, string prefix, FieldInfo[] path, List<(string, FieldInfo[], Type)> into)
    {
        foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            var name = prefix + Plain(field.Name);
            FieldInfo[] here = [.. path, field];
            if (IsOneValue(field.FieldType))
            {
                // The one value it holds, what a set writes.
                var inner = field.FieldType.GetFields(
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
                );
                into.Add((name, [.. here, inner.AsValueEnumerable().Single()], field.FieldType));
            }
            else if (field.FieldType.IsPrimitive || field.FieldType.IsEnum)
            {
                into.Add((name, here, field.FieldType));
            }
            else
            {
                Collect(field.FieldType, $"{name}.", here, into);
            }
        }
    }

    private static bool IsOneValue(Type type) =>
        type == typeof(Entity)
        || type == typeof(GaugeRef)
        || type == typeof(ZoneRef)
        || type == typeof(EffectRef)
        || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Ref<>));

    // As the generator names one: a property's backing field by the property.
    private static string Plain(string field)
    {
        const string Backing = ">k__BackingField";
        return field.StartsWith('<', StringComparison.Ordinal) && field.EndsWith(Backing, StringComparison.Ordinal)
            ? field[1..^Backing.Length]
            : field;
    }

    // Every bit of the field at the end of `path` set, through the boxes of what holds it.
    internal static void SetAllOnes(object holder, FieldInfo[] path, int at)
    {
        var field = path[at];
        if (at == path.Length - 1)
        {
            var ones = typeof(SaveKit)
                .GetMethod(nameof(AllOnes), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(field.FieldType); // !: it's a method of this class
            field.SetValue(holder, ones.Invoke(null, null));
            return;
        }
        var nested = field.GetValue(holder)!; // !: a struct's field
        SetAllOnes(nested, path, at + 1);
        field.SetValue(holder, nested);
    }

    // A value of every bit set, whatever it is: the bytes are all this asks of it.
    private static object AllOnes<T>()
        where T : unmanaged
    {
        var value = default(T);
        MemoryMarshal.AsBytes(new Span<T>(ref value)).Fill(byte.MaxValue);
        return value;
    }

    private static void Words(StringBuilder text, SavedLayout layout)
    {
        text.AppendLine(CultureInfo.InvariantCulture, $"component {layout.Name} v{layout.Version} {layout.Kind} words");
        var seen = new HashSet<string>(StringComparer.Ordinal); // looked up only: a field repeated per stat, once
        foreach (var field in layout.Fields)
        {
            var line =
                field.Kind == SavedKind.Bits ? $"  {field.Name} Bits" : $"  {field.Name} {field.Kind} {field.Width}";
            if (seen.Add(line))
                text.AppendLine(line);
        }
    }

    private static void Layout(StringBuilder text, string title, SavedLayout layout)
    {
        text.AppendLine(CultureInfo.InvariantCulture, $"{title} {layout.Size} bytes");
        foreach (var field in layout.Fields)
        {
            var target = field.Target is null ? "" : $" {field.Target}";
            text.AppendLine(
                CultureInfo.InvariantCulture,
                $"  {field.Name} {field.Kind}{target} @{field.Offset} {field.Width}"
            );
        }
    }
}
