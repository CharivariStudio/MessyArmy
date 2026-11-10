using System.Buffers.Binary;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Loum.Core;
using Loum.Ecs;

namespace Loum.TestSupport;

/// <summary>
/// Every value a sim holds on what a save can name, saved or not, the game's components among them (decision 386's
/// test): each unit by its <see cref="SimId"/> and each entity the build made by its name, every column, tag and pair it
/// holds, <c>[Fixed]</c> and <c>[Derived]</c> included, its sparse values, and what a unit reads from its prefab. A pair's
/// target and an <c>Entity</c> field read as what they name, a dead one by the order it's met, so two sims whose
/// entities' ids differ compare by what they hold. A companion's stat it doesn't hold now sleeps: its derived columns are
/// left out, as <see cref="SimColumns"/> leaves them. Reading changes nothing: its queries take no id.
/// </summary>
internal sealed class EveryColumn
{
    private const int Shown = 12; // the differences a comparison lists at most

    private readonly Sim _sim;
    private readonly World _world;
    private readonly Dictionary<Entity, string> _names = []; // looked up only (D2)
    private readonly (Entity Entity, string Name)[] _named; // by name
    private readonly Dictionary<ulong, SavedLayout> _layouts = []; // looked up only (D2): by component id
    private readonly Dictionary<ulong, int[]> _entities = []; // looked up only (D2): each component's Entity fields' offsets
    private readonly Dictionary<ulong, string> _relationships = []; // looked up only (D2): by id
    private readonly List<(ulong First, ulong Second, int Size, string Name)> _shared = []; // what a unit may read from a prefab
    private readonly List<(ulong Id, string Name, int Size)> _sparse = [];

    /// <summary>A reader of <paramref name="sim"/>'s values: what names its entities, worked out once.</summary>
    public EveryColumn(Sim sim)
    {
        _sim = sim;
        _world = sim.World;
        var save = sim.DescribeSave();
        var named = new List<(Entity Entity, string Name, int Place)>();
        foreach (var (entity, name) in save.Entities)
        {
            _names[entity] = name.Whole(save.KeyTable);
            named.Add((entity, _names[entity], named.Count));
        }
        // By name, two alike by their place in the save's list: SaveKit.Duplicates is what finds those.
        named.Sort(
            static (a, b) =>
                string.CompareOrdinal(a.Name, b.Name) is var order and not 0 ? order : a.Place.CompareTo(b.Place)
        );
        _named = [.. named.AsValueEnumerable().Select(static n => (n.Entity, n.Name))];
        foreach (var layout in save.Components)
            _layouts[layout.IdIn(_world)] = layout;
        foreach (var (_, id, kind, words) in _world.Registered)
        {
            // A saved one by its list; a [Fixed], [Derived] or [SharedFixed], which has none, by its struct's fields.
            if (_layouts.TryGetValue(id, out var layout))
            {
                _entities[id] =
                [
                    .. layout
                        .Fields.AsValueEnumerable()
                        .Where(static f => f.Kind == SavedKind.Entity)
                        .Select(static f => f.Offset),
                ];
            }
            else if (!words && kind != ComponentKind.Tag && _world.TypeOfId(id) is { } type)
            {
                _entities[id] = EntityOffsets(type);
            }
        }
        foreach (var (name, relationship) in _world.Relationships)
            _relationships[relationship.Entity.Id] = name;
        var seen = new HashSet<(ulong, ulong)>(); // looked up only (D2)
        foreach (var prefab in sim.Content.SavedPrefabs())
        {
            foreach (var (first, second, size) in _world.TypeOf(prefab))
            {
                if (
                    size > 0
                    && _world.KindOfId(first) is ComponentKind.SharedFixed or ComponentKind.SharedState
                    && seen.Add((first, second))
                )
                {
                    _shared.Add((first, second, size, $"{Label(first, second)} from its prefab"));
                }
            }
        }
        foreach (var (name, id, kind, _) in _world.Registered)
        {
            if (kind == ComponentKind.Sparse)
                _sparse.Add((id, name, _layouts[id].Size));
        }
    }

    /// <summary>Every value the sim holds, between two ticks, by what holds it.</summary>
    public SortedDictionary<string, string> Read()
    {
        var rows = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var dead = new Dictionary<Entity, int>(); // looked up only (D2): each dead handle by the order it's met
        foreach (var (entity, key) in Walked())
            Hold(rows, entity, key, dead);
        // A sparse component's holders and targets come in no promised order: each by its key, so a dead handle in a
        // value is numbered in the same order in any sim. A holder or a target is alive: its key numbers none.
        foreach (var (id, name, size) in _sparse)
        {
            var targets = new List<(string Key, Entity Target)> { ("", Entity.None) };
            foreach (var target in _world.SparseTargets(id))
                targets.Add((Key(target, dead), target));
            targets.Sort(static (a, b) => string.CompareOrdinal(a.Key, b.Key));
            foreach (var (targetKey, target) in targets)
            {
                var (holders, values) = _world.SparseHolders(id, target, size);
                var label = target.IsNone ? name : $"{name} of {targetKey}";
                var held = new List<(string Key, int Row)>();
                for (var i = 0; i < holders.Length; i++)
                    held.Add((Key(new Entity(holders[i]), dead), i));
                held.Sort(static (a, b) => string.CompareOrdinal(a.Key, b.Key));
                foreach (var (holder, i) in held)
                    rows[$"{holder}: {label}"] = Value(id, values.AsSpan(i * size, size), dead);
            }
        }
        return rows;
    }

    /// <summary>The first differences between what <paramref name="now"/> and <paramref name="expected"/> hold, each a line; none when alike.</summary>
    public static IReadOnlyList<string> Differences(
        SortedDictionary<string, string> now,
        SortedDictionary<string, string> expected
    )
    {
        var lines = new List<string>();
        foreach (var (row, value) in expected)
        {
            if (lines.Count == Shown)
                return lines;
            if (!now.TryGetValue(row, out var held))
                lines.Add($"{row}: gone, was {value}");
            else if (held != value)
                lines.Add($"{row}: {held}, was {value}");
        }
        foreach (var (row, value) in now)
        {
            if (lines.Count == Shown)
                return lines;
            if (!expected.ContainsKey(row))
                lines.Add($"{row}: {value}, wasn't there");
        }
        return lines;
    }

    // Every unit in SimId order, then every entity the build made, by name: the order dead handles are met in.
    private List<(Entity Entity, string Key)> Walked()
    {
        var units = new List<(long Id, Entity Entity)>();
        using (var query = _world.Query().With<SimId>(Access.Read, Source.Self).BuildTransient())
        {
            foreach (var chunk in query)
            {
                var ids = chunk.Field<SimId>(0);
                var entities = chunk.Entities;
                for (var i = 0; i < ids.Length; i++)
                    units.Add((ids[i].Value, entities[i]));
            }
        }
        units.Sort(static (a, b) => a.Id.CompareTo(b.Id)); // D5: a SimId is one unit's
        var walked = new List<(Entity, string)>();
        foreach (var (id, entity) in units)
            walked.Add((entity, string.Create(CultureInfo.InvariantCulture, $"unit {id}")));
        foreach (var (entity, name) in _named)
            walked.Add((entity, name));
        return walked;
    }

    // What one entity holds, each row by its component and target: its own, then what a unit reads from its prefab.
    private void Hold(SortedDictionary<string, string> rows, Entity entity, string key, Dictionary<Entity, int> dead)
    {
        var held = new List<(string Label, ulong First, ulong Second, int Size)>();
        var owned = new HashSet<(ulong, ulong)>(); // looked up only (D2)
        foreach (var (first, second, size) in _world.TypeOf(entity))
        {
            owned.Add((first, second));
            var derived = _world.KindOfId(first) == ComponentKind.Derived;
            if (derived && second != 0 && SimColumns.Sleeps(_sim, entity, new Entity(second)))
                continue; // stale since it was lost, read by nothing
            held.Add((Label(first, second, dead), first, second, size));
        }
        held.Sort(static (a, b) => string.CompareOrdinal(a.Label, b.Label)); // a pair's target is never a dead one
        foreach (var (label, first, second, size) in held)
        {
            var bytes = new byte[size];
            if (size > 0)
                _world.GetBytes(entity, first, second, bytes);
            rows[$"{key}: {label}"] = Value(first, bytes, dead);
        }
        if (!key.StartsWith("unit ", StringComparison.Ordinal))
            return;
        foreach (var (first, second, size, name) in _shared)
        {
            if (owned.Contains((first, second)))
                continue;
            var bytes = new byte[size];
            if (_world.TryGetBytes(entity, first, second, bytes))
                rows[$"{key}: {name}"] = Value(first, bytes, dead);
        }
    }

    private string Label(ulong first, ulong second, Dictionary<Entity, int>? dead = null)
    {
        var name =
            _world.ComponentName(first)
            ?? _relationships.GetValueOrDefault(first)
            ?? string.Create(CultureInfo.InvariantCulture, $"component {first}");
        return second == 0 ? name : $"{name} of {Key(new Entity(second), dead ?? [])}";
    }

    // What an entity is, as a save would name it: a unit by its SimId, a name, none, or a dead one by when it's met.
    private string Key(Entity entity, Dictionary<Entity, int> dead)
    {
        if (entity.IsNone)
            return "none";
        if (_names.TryGetValue(entity, out var name))
            return name;
        if (_world.TryLookup<SimId>(entity, out var id, out _))
            return string.Create(CultureInfo.InvariantCulture, $"unit {id.Value}");
        if (!_world.IsAlive(entity))
        {
            if (!dead.TryGetValue(entity, out var number))
                dead.Add(entity, number = dead.Count + 1);
            return string.Create(CultureInfo.InvariantCulture, $"dead {number}");
        }
        // No save names it, so nothing tells it in another sim: its id would compare alike with another entity's.
        throw new InvalidOperationException(
            string.Create(
                CultureInfo.InvariantCulture,
                $"Can't compare: entity {entity.Id} is alive, with no SimId and no name, so nothing tells it in another sim."
            )
        );
    }

    /// <summary>Where each <see cref="Ecs.Entity"/> field of <paramref name="type"/> is, a nested struct's among them, in bytes from its start.</summary>
    internal static int[] EntityOffsets(Type type) =>
        (int[])
            typeof(EveryColumn)
                .GetMethod(nameof(OffsetsOf), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(type)
                .Invoke(null, null)!; // !: a method of this class, which returns one

    private static int[] OffsetsOf<T>()
        where T : unmanaged
    {
        var leaves = new List<(string Name, FieldInfo[] Path, Type Type)>();
        SaveKit.Collect(typeof(T), "", [], leaves);
        var offsets = new List<int>();
        foreach (var (_, path, type) in leaves)
        {
            if (type != typeof(Entity))
                continue;
            object boxed = default(T);
            SaveKit.SetAllOnes(boxed, path, 0);
            var value = (T)boxed;
            offsets.Add(MemoryMarshal.AsBytes(new Span<T>(ref value)).IndexOfAnyExcept((byte)0));
        }
        offsets.Sort();
        return [.. offsets];
    }

    // Its bytes in hex, each Entity field read as what it names.
    private string Value(ulong component, ReadOnlySpan<byte> bytes, Dictionary<Entity, int> dead)
    {
        if (!_entities.TryGetValue(component, out var offsets) || offsets.Length == 0)
            return Convert.ToHexString(bytes); // a component of words, or one with no Entity field
        var text = new StringBuilder();
        var at = 0;
        foreach (var offset in offsets)
        {
            text.Append(Convert.ToHexString(bytes[at..offset]));
            var held = new Entity(BinaryPrimitives.ReadUInt64LittleEndian(bytes[offset..]));
            text.Append('[').Append(Key(held, dead)).Append(']');
            at = offset + sizeof(ulong);
        }
        return text.Append(Convert.ToHexString(bytes[at..])).ToString();
    }
}
