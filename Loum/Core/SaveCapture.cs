using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>Where a walk over a sim's values writes: raw blocks, or a hash (decision 384), so there's one list of what a save holds.</summary>
internal interface ISaveSink
{
    /// <summary>A column of <paramref name="bytes"/> bytes starts, <paramref name="rowSize"/> a row: its blocks, as it makes them.</summary>
    IReadOnlyList<SaveRawBlock> BeginColumn(long bytes, int rowSize);

    /// <summary>The next of its bytes, in file order.</summary>
    void Write(ReadOnlySpan<byte> bytes);
}

/// <summary>One block of a capture: its raw bytes until compressed, then its compressed ones until written.</summary>
internal sealed class SaveRawBlock : IDisposable
{
    /// <summary>A block of <paramref name="rawSize"/> raw bytes, to compress at <paramref name="width"/>.</summary>
    public SaveRawBlock(long rawSize, int width)
    {
        RawSize = rawSize;
        Width = width;
        Raw = new SaveBuffer(rawSize);
    }

    /// <summary>Its bytes once decompressed.</summary>
    public long RawSize { get; }

    /// <summary>The width it's compressed at.</summary>
    public int Width { get; }

    /// <summary>Its raw bytes, null once compressed.</summary>
    public SaveBuffer? Raw { get; set; }

    /// <summary>Its compressed bytes, null before.</summary>
    public SaveBuffer? Compressed { get; set; }

    /// <summary>Their size.</summary>
    public long Size { get; set; }

    /// <summary>Its first byte after the header's hash.</summary>
    public long Offset { get; set; }

    /// <inheritdoc/>
    public void Dispose()
    {
        Raw?.Dispose();
        Raw = null;
        Compressed?.Dispose();
        Compressed = null;
    }
}

/// <summary>Writes a walk into raw blocks, each a whole number of rows, split past <c>maxBlock</c> (decision 385).</summary>
internal sealed class SaveBlockSink(long maxBlock) : ISaveSink, IDisposable
{
    private readonly List<SaveRawBlock> _all = [];
    private int _next;
    private long _at;

    /// <summary>Every block made, in file order.</summary>
    public List<SaveRawBlock> All => _all;

    /// <inheritdoc/>
    public IReadOnlyList<SaveRawBlock> BeginColumn(long bytes, int rowSize)
    {
        var width = SaveFormat.ChunkWidth(rowSize);
        var most = Math.Max(rowSize, maxBlock / rowSize * rowSize);
        var made = new List<SaveRawBlock>();
        _next = _all.Count;
        _at = 0;
        for (var left = bytes; left > 0; left -= Math.Min(left, most))
        {
            var block = new SaveRawBlock(Math.Min(left, most), width);
            _all.Add(block); // as it's made: memory running out partway frees the others
            made.Add(block);
        }
        return made;
    }

    /// <inheritdoc/>
    public void Write(ReadOnlySpan<byte> bytes)
    {
        while (!bytes.IsEmpty)
        {
            var block = _all[_next];
            var size = (int)Math.Min(block.RawSize - _at, bytes.Length);
            block.Raw!.Write(_at, bytes[..size]); // !: a capture's blocks are raw until it's written
            bytes = bytes[size..];
            _at += size;
            if (_at == block.RawSize)
            {
                _next++;
                _at = 0;
            }
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        foreach (var block in _all)
            block.Dispose();
    }
}

/// <summary>Hashes a walk's bytes (decision 384): the same walk, pointed at a hash.</summary>
internal sealed class SaveHashSink(ChainHash chain) : ISaveSink
{
    /// <inheritdoc/>
    public IReadOnlyList<SaveRawBlock> BeginColumn(long bytes, int rowSize) => [];

    /// <inheritdoc/>
    public void Write(ReadOnlySpan<byte> bytes) => chain.Add(bytes);
}

/// <summary>
/// One walk over a sim's state, between two ticks: its groups and columns (decision 392), found when it's
/// made, and its values, in file order, handed to a sink. Each saved component's rows are found by a query
/// made for the walk, so all a sim keeps for saving is each sparse pair's target (<see cref="World.SparseTargets"/>).
/// </summary>
internal sealed class SaveWalk
{
    private readonly World _world;
    private readonly SimContent _content;
    private readonly SaveDescription _save;
    private readonly Entity _sim;
    private readonly (ISavedEvents Events, Plan Plan)[] _events;
    private readonly Plan[] _plans;
    private readonly Dictionary<ulong, int> _planOf = []; // looked up only (D2)
    private readonly Dictionary<Entity, long> _named = []; // looked up only (D2)
    private readonly Dictionary<Entity, long> _dead = []; // looked up only (D2): each dead reference's number, from 1, as met
    private readonly Dictionary<ulong, int> _tagOf = []; // looked up only (D2)
    private readonly Dictionary<ulong, string> _relationshipOf = []; // looked up only (D2)
    private readonly Dictionary<string, int> _relationshipPlace = new(StringComparer.Ordinal); // looked up only (D2)
    private readonly string[] _wholeNames;
    private readonly HashSet<Entity> _prefabs; // looked up only (D2)
    private readonly Dictionary<Entity, Group> _groupOf = []; // looked up only (D2)
    private readonly List<Group> _groups = [];
    private readonly Dictionary<(int Plan, Entity Target), Column> _columnOf = []; // looked up only (D2)
    private readonly List<Column> _columns = [];
    private byte[] _scratch = new byte[64 * 1024];
    private IReadOnlyList<SaveRawBlock>[] _eventBlocks = [];

    /// <summary>A walk over the sim made of these, as <paramref name="save"/> describes it.</summary>
    public SaveWalk(World world, SimContent content, SimEvents events, SaveDescription save, Entity sim)
    {
        _world = world;
        _content = content;
        _save = save;
        _sim = sim;
        _prefabs = [.. content.SavedPrefabs()];
        _wholeNames = new string[save.Entities.Count];
        for (var i = 0; i < _wholeNames.Length; i++)
        {
            _wholeNames[i] = save.Entities[i].Name.Whole(save.KeyTable);
            _named.Add(save.Entities[i].Entity, -(i + 1L));
        }
        _plans = new Plan[save.Components.Count];
        for (var i = 0; i < _plans.Length; i++)
        {
            _plans[i] = new Plan(i, save.Components[i], save.Components[i].IdIn(world));
            _planOf.Add(_plans[i].Id, i);
        }
        _events = new (ISavedEvents, Plan)[events.Saved.Count];
        for (var i = 0; i < _events.Length; i++)
        {
            var kind = events.Saved[i];
            var layout = world.SavedEventOf(kind.Kind)!; // !: DescribeSave refused a kind with none
            var place = 0;
            while (save.Events[place] != layout)
                place++;
            _events[i] = (kind, new Plan(place, layout, 0));
        }
        Array.Sort(_events, static (a, b) => a.Plan.Place.CompareTo(b.Plan.Place));
        foreach (var (name, id) in world.Tags)
        {
            var place = 0;
            while (save.Tags[place] != name)
                place++;
            _tagOf.Add(id, place);
        }
        for (var i = 0; i < save.Relationships.Count; i++)
            _relationshipPlace.Add(save.Relationships[i], i);
        foreach (var (name, relationship) in world.Relationships)
            _relationshipOf.Add(relationship.Entity.Id, name);
        Discover();
    }

    /// <summary>What the walk was made from.</summary>
    public SaveDescription Save => _save;

    /// <summary>The groups, as a header writes them.</summary>
    public SaveGroupEntry[] Groups { get; private set; } = [];

    /// <summary>What each template the units come from gave them (decision 423), in the groups' order.</summary>
    public SaveTemplateEntry[] Templates { get; private set; } = [];

    /// <summary>How many dead references the walk has met so far (decision 400).</summary>
    public long DeadCount => _dead.Count;

    /// <summary>The events' places, as of this walk: a capture outlives the tick.</summary>
    public (int Kind, long First, long ThisTick, long Rows)[] EventPlaces { get; private set; } = [];

    // What a list says of its rows, once: where each row needs more than a straight copy.
    private sealed class Plan
    {
        public Plan(int place, SavedLayout layout, ulong id)
        {
            Place = place;
            Layout = layout;
            Id = id;
            Size = layout.Size;
            var entities = new List<(int, string)>();
            var gaps = new List<(int, int)>();
            var covered = 0;
            foreach (var field in layout.Fields) // by offset, as each list is
            {
                if (field.Kind == SavedKind.Entity)
                    entities.Add((field.Offset, $"{layout.Name}.{field.Name}")); // once: said only if it's refused
                if (field.Offset > covered)
                    gaps.Add((covered, field.Offset - covered));
                covered = Math.Max(covered, field.Offset + field.Width);
            }
            if (covered < Size)
                gaps.Add((covered, Size - covered));
            Entities = [.. entities];
            Gaps = [.. gaps];
            ZoneOnPair =
                layout.Fields.AsValueEnumerable().Any(static f => f.Kind == SavedKind.Zone)
                && !layout.Fields.AsValueEnumerable().Any(static f => f.Kind == SavedKind.Gauge);
        }

        /// <summary>
        /// Whether a zone it holds is in its pair's gauge, having no gauge of its own (decision 398): saved only as a pair
        /// on a gauge, so a load reads its zones by that gauge's names.
        /// </summary>
        public bool ZoneOnPair { get; }

        public int Place { get; }

        public SavedLayout Layout { get; }

        public ulong Id { get; }

        public int Size { get; }

        public (int Offset, string Where)[] Entities { get; }

        public (int Offset, int Length)[] Gaps { get; } // padding: zeroed, so the same state writes the same bytes

        public bool Straight => Entities.Length == 0 && Gaps.Length == 0;
    }

    private sealed class Group
    {
        public required Entity First { get; init; }
        public required SaveGroupKind Kind { get; init; }
        public required int Rows { get; init; }
        public long FirstId { get; init; } // its first SimId, in order; 0 for one with none
        public string? FirstName { get; init; } // its first name, in order; null for one with SimIds
        public long Template { get; init; }
        public Entity Prefab { get; init; } // a unit group's template; none for any other
        public long[] RowCells { get; init; } = [];
        public int[]? Order { get; init; } // each row in the file, as a row of its table; null for the same
        public List<int> Tags { get; } = [];
        public List<(int, long)> Relationships { get; } = [];
        public List<Column> Columns { get; } = [];
    }

    private sealed class Column
    {
        public required int Plan { get; init; }
        public required Entity Target { get; init; }
        public required long TargetCell { get; init; }
        public required string TargetName { get; init; }
        public int Place { get; set; }
        public List<Group> Groups { get; } = [];
        public long Rows { get; set; }
        public long[] SparseTargets { get; set; } = []; // a sparse column's, by row
        public long[]? Holders { get; set; } // a sparse column's, by row
        public byte[] SparseValues { get; set; } = []; // a sparse column's, as read
        public int[] SparseOrder { get; set; } = []; // by row, its place among those values
        public IReadOnlyList<SaveRawBlock> TargetBlocks { get; set; } = [];
        public IReadOnlyList<SaveRawBlock> Blocks { get; set; } = [];
        public IReadOnlyList<SaveRawBlock> ValueBlocks { get; set; } = [];
    }

    private void Discover()
    {
        UnitGroups();
        foreach (var plan in _plans)
        {
            switch (plan.Layout.Kind)
            {
                case ComponentKind.State:
                    TableColumns(plan);
                    break;
                case ComponentKind.Sparse:
                    SparseColumns(plan);
                    break;
                default:
                    break; // [SharedState]: the prefabs' below
            }
        }
        OtherGroups();
        PrefabGroups();
        // Groups by first SimId, then by first name (decision 392); no two share either.
        _groups.Sort(
            static (a, b) =>
                a.FirstName is null == b.FirstName is null
                    ? a.FirstName is null
                        ? a.FirstId.CompareTo(b.FirstId)
                        : string.CompareOrdinal(a.FirstName, b.FirstName)
                    : a.FirstName is null
                        ? -1
                        : 1
        );
        foreach (var group in _groups) // once sorted: a dead target's number follows the file's order
        {
            if (group.Kind != SaveGroupKind.Prefab)
                DescribeTable(group);
        }
        _columns.Sort(CompareColumns);
        for (var c = 0; c < _columns.Count; c++)
            _columns[c].Place = c;
        var placeOf = new Dictionary<Group, int>(); // looked up only (D2)
        for (var g = 0; g < _groups.Count; g++)
            placeOf.Add(_groups[g], g);
        foreach (var column in _columns)
            column.Groups.Sort((a, b) => placeOf[a].CompareTo(placeOf[b]));
        Groups =
        [
            .. _groups
                .AsValueEnumerable()
                .Select(static g => new SaveGroupEntry(
                    g.Kind,
                    g.Template,
                    [.. g.Tags],
                    [.. g.Relationships],
                    g.Rows,
                    g.RowCells,
                    [.. g.Columns.AsValueEnumerable().Select(static c => c.Place).Order()]
                )),
        ];
        var templates = new List<SaveTemplateEntry>();
        var met = new HashSet<long>(); // looked up only (D2)
        foreach (var group in _groups)
        {
            if (group.Kind == SaveGroupKind.Unit && met.Add(group.Template))
                templates.Add(TemplateOf(group.Template, group.Prefab));
        }
        Templates = [.. templates];
    }

    // Decision 423: what a spawn of `prefab` holds that a save says, as its own table holds what Flecs copies to an
    // instance, and the SimId a spawn adds.
    private SaveTemplateEntry TemplateOf(long cell, Entity prefab)
    {
        var columns = new List<(int, long)>();
        var tags = new List<int>();
        var relationships = new List<(int, long)>();
        var simId = _world.Id<SimId>();
        var held = false;
        foreach (var (first, second, _) in _world.TypeOf(prefab))
        {
            held |= first == simId;
            if (_planOf.TryGetValue(first, out var plan) && _plans[plan].Layout.Kind == ComponentKind.State)
                columns.Add((plan, second == 0 ? 0 : Cell(new Entity(second), "a template's pair")));
            else if (_tagOf.TryGetValue(first, out var tag) && second == 0)
                tags.Add(tag);
            else if (_relationshipOf.TryGetValue(first, out var name) && name.Length > 0)
                relationships.Add((_relationshipPlace[name], Cell(new Entity(second), $"{name}'s pair")));
        }
        if (!held)
            columns.Add((_planOf[simId], 0));
        columns.Sort(); // D5: a component holds a target once
        tags.Sort();
        relationships.Sort();
        return new SaveTemplateEntry(cell, [.. columns], [.. tags], [.. relationships]);
    }

    private int CompareColumns(Column a, Column b)
    {
        var order = a.Plan.CompareTo(b.Plan);
        if (order != 0)
            return order;
        order = string.CompareOrdinal(a.TargetName, b.TargetName);
        return order != 0 ? order : a.TargetCell.CompareTo(b.TargetCell);
    }

    // Every table of units, each in SimId order: usually already so; else through a permutation.
    private void UnitGroups()
    {
        using var query = _world.Query().With<SimId>(Access.Read, Source.Self).BuildTransient();
        foreach (var chunk in query)
        {
            var ids = chunk.Field<SimId>(0);
            var entities = chunk.Entities;
            var first = entities[0];
            var sorted = true;
            for (var i = 1; i < ids.Length && sorted; i++)
                sorted = ids[i - 1].Value < ids[i].Value;
            var order = sorted ? null : OrderOf(ids);
            var prefab = _world.Has<OwnPrefab>(first) ? _world.Get<OwnPrefab>(first).Prefab : Entity.None;
            var template = prefab.IsNone ? 0 : Cell(prefab, "a unit's prefab");
            var group = new Group
            {
                First = first,
                Kind = template != 0 ? SaveGroupKind.Unit : SaveGroupKind.Plain,
                Rows = ids.Length,
                FirstId = ids[order?[0] ?? 0].Value,
                Template = template,
                Prefab = prefab,
                Order = order,
            };
            _groups.Add(group);
            _groupOf.Add(first, group);
        }
    }

    private static int[] OrderOf(ReadOnlySpan<SimId> ids)
    {
        var keys = new long[ids.Length];
        var order = new int[ids.Length];
        for (var i = 0; i < keys.Length; i++)
        {
            keys[i] = ids[i].Value;
            order[i] = i;
        }
        Array.Sort(keys, order); // D5: a SimId is one unit's
        return order;
    }

    private void TableColumns(Plan plan)
    {
        using (var query = _world.Query().WithId(plan.Id).BuildTransient())
        {
            foreach (var chunk in query)
                Note(plan, Entity.None, chunk.Entities);
        }
        if (!plan.Layout.Typed)
            return; // a component of words is never a pair
        var builder = _world.Query();
        var target = builder.Var();
        using var pairs = builder.WithId(plan.Id, target).BuildTransient();
        foreach (var chunk in pairs)
            Note(plan, chunk.Var(target), chunk.Entities);
    }

    // Every other table holding something registered: it may have no column to find it by, and nothing else
    // refuses a row of it with no SimId and no name. A sparse component is in no table.
    private void OtherGroups()
    {
        foreach (var (name, id, kind, isWords) in _world.Registered)
        {
            if (kind == ComponentKind.Sparse)
                continue;
            GroupsHolding(name, id, pairs: !isWords); // a component of words is never a pair
        }
        foreach (var (name, relationship) in _world.Relationships)
            GroupsHolding(name, relationship.Entity.Id, pairs: true);
    }

    private void GroupsHolding(string name, ulong id, bool pairs)
    {
        using (var query = _world.Query().WithId(id).BuildTransient())
        {
            foreach (var chunk in query)
                _ = GroupOf(name, chunk.Entities);
        }
        if (!pairs)
            return;
        var builder = _world.Query();
        using var paired = builder.WithId(id, builder.Var()).BuildTransient();
        foreach (var chunk in paired)
            _ = GroupOf(name, chunk.Entities);
    }

    private void Note(Plan plan, Entity target, ReadOnlySpan<Entity> rows)
    {
        var group = GroupOf(plan.Layout.Name, rows);
        var column = ColumnOf(plan, target);
        column.Groups.Add(group);
        column.Rows += group.Rows;
        group.Columns.Add(column);
    }

    private Column ColumnOf(Plan plan, Entity target)
    {
        if (_columnOf.TryGetValue((plan.Place, target), out var column))
            return column;
        if (plan.Layout.Kind != ComponentKind.Sparse)
            ZoneGauge(plan, target); // a sparse column's targets are its rows', checked as they're read
        var cell = target.IsNone ? 0 : Cell(target, $"{plan.Layout.Name}'s pair");
        column = new Column
        {
            Plan = plan.Place,
            Target = target,
            TargetCell = cell,
            TargetName = cell < 0 && -cell <= _wholeNames.Length ? _wholeNames[-cell - 1] : "",
        };
        _columnOf.Add((plan.Place, target), column);
        _columns.Add(column);
        return column;
    }

    // Decision 398: a zone with no gauge of its own is in its pair's, so a value of it held otherwise names no zone a load
    // could match after a data edit. Refused here, before it reaches a save.
    private void ZoneGauge(Plan plan, Entity target)
    {
        if (!plan.ZoneOnPair || _content.GaugeInfos.AsValueEnumerable().Any(g => g.Gauge == target))
            return;
        throw new InvalidOperationException(
            $"{plan.Layout.Name} holds a zone and no gauge, so its zone is its pair's gauge's (decision 398), but it's held "
                + (target.IsNone ? "with no pair" : "as a pair on something that isn't a gauge")
                + ": a save couldn't say which zone it is. Give it a GaugeRef field, or hold it as a pair on a gauge."
        );
    }

    // A table with no SimId: its rows go by name, so each must have one (decision 392).
    private Group GroupOf(string held, ReadOnlySpan<Entity> rows)
    {
        var first = rows[0];
        if (_groupOf.TryGetValue(first, out var group))
            return group;
        var names = new string[rows.Length];
        var cells = new long[rows.Length];
        var order = new int[rows.Length];
        for (var i = 0; i < rows.Length; i++)
        {
            if (!_named.TryGetValue(rows[i], out var cell))
            {
                throw new InvalidOperationException(
                    $"A row of {held} has no SimId and no name: a save can't say which it is. Make it from the data, or give it a SimId."
                );
            }
            cells[i] = cell;
            names[i] = _wholeNames[-cell - 1];
            order[i] = i;
        }
        Array.Sort(names, order, StringComparer.Ordinal); // D5: a name is one entity's
        var sortedCells = new long[cells.Length];
        for (var i = 0; i < cells.Length; i++)
            sortedCells[i] = cells[order[i]];
        var kind = KindOf(rows[order[0]]);
        for (var i = 1; i < rows.Length; i++)
        {
            if (KindOf(rows[order[i]]) != kind)
            {
                throw new InvalidOperationException(
                    $"A table holds {names[0]} and {names[i]}, which aren't the same kind of row: a save's group is one kind. Give one of them something the other hasn't."
                );
            }
        }
        group = new Group
        {
            First = first,
            Kind = kind,
            Rows = rows.Length,
            FirstName = names[0],
            RowCells = sortedCells,
            Order = order,
        };
        _groups.Add(group);
        _groupOf.Add(first, group);
        return group;
    }

    private SaveGroupKind KindOf(Entity row) =>
        row == _sim ? SaveGroupKind.Sim
        : _content.CompanionName(row) is not null ? SaveGroupKind.Companion
        : SaveGroupKind.Plain;

    // Decision 400's Q3: a prefab's [SharedState] alone, a group of its own; spawning gives the rest.
    private void PrefabGroups()
    {
        if (!_plans.AsValueEnumerable().Any(static p => p.Layout.Kind == ComponentKind.SharedState))
            return;
        foreach (var prefab in _content.SavedPrefabs())
        {
            var held = _world
                .TypeOf(prefab)
                .AsValueEnumerable()
                .Where(row =>
                    _planOf.TryGetValue(row.First, out var plan)
                    && _plans[plan].Layout.Kind == ComponentKind.SharedState
                )
                .ToArray();
            if (held.Length == 0)
                continue;
            var cell = _named[prefab];
            var group = new Group
            {
                First = prefab,
                Kind = SaveGroupKind.Prefab,
                Rows = 1,
                FirstName = _wholeNames[-cell - 1],
                RowCells = [cell],
            };
            _groups.Add(group);
            foreach (var (first, second, _) in held)
            {
                var column = ColumnOf(_plans[_planOf[first]], new Entity(second));
                column.Groups.Add(group);
                column.Rows += 1;
                group.Columns.Add(column);
            }
        }
    }

    // A sparse component is in no table: one column, whatever its targets (decision 403), its rows by target's cell,
    // then holder's. Each target is asked for its holders alone, Flecs' walk over a component's pairs stopping early
    // (World.SparseTargets), into one buffer, so its pause goes by how many there are and takes no array for each.
    private void SparseColumns(Plan plan)
    {
        var size = plan.Size;
        var holders = new ulong[16];
        var values = new byte[holders.Length * size];
        var count = 0;
        var byTarget = new List<(long Cell, int First, int Rows)>();
        var whose = $"{plan.Layout.Name}'s pair"; // once: said only if it's refused
        Read(Entity.None);
        foreach (var target in _world.SparseTargets(plan.Id))
            Read(target);
        if (count == 0)
            return;
        byTarget.Sort(static (a, b) => a.Cell.CompareTo(b.Cell)); // D5: a cell is one target's

        var targetCells = new long[count];
        var holderCells = new long[count];
        var order = new int[count];
        var where = $"a holder of {plan.Layout.Name}"; // as above
        var row = 0;
        foreach (var (cell, first, rows) in byTarget)
        {
            for (var i = first; i < first + rows; i++, row++)
            {
                targetCells[row] = cell;
                holderCells[row] = Cell(new Entity(holders[i]), where);
                order[row] = i;
            }
            Array.Sort(holderCells, order, row - rows, rows); // D5: a holder holds an id once
        }
        var column = ColumnOf(plan, Entity.None);
        column.Rows = count;
        column.SparseTargets = targetCells;
        column.Holders = holderCells;
        column.SparseValues = values;
        column.SparseOrder = order;

        // A target with no holder but a prefab says nothing, and needs no cell: an index a dead target left, say.
        void Read(Entity target)
        {
            var id = _world.SparseId(plan.Id, target);
            var found = _world.SparseHolders(id, size, holders.AsSpan(count), values.AsSpan(count * size));
            if (found > holders.Length - count)
            {
                var room = Grown(holders.Length, checked(count + found), size);
                Array.Resize(ref holders, room);
                Array.Resize(ref values, checked(room * size));
                found = _world.SparseHolders(id, size, holders.AsSpan(count), values.AsSpan(count * size));
            }
            var kept = 0;
            for (var i = count; i < count + found; i++)
            {
                if (_prefabs.Contains(new Entity(holders[i])))
                    continue; // decision 401: spawning gives a prefab's the rest, and SaveKit.TemplateChanges sees it change
                if (i != count + kept)
                {
                    holders[count + kept] = holders[i];
                    values.AsSpan(i * size, size).CopyTo(values.AsSpan((count + kept) * size));
                }
                kept++;
            }
            if (kept == 0)
                return;
            ZoneGauge(plan, target);
            byTarget.Add((target.IsNone ? 0 : Cell(target, whose), count, kept));
            count += kept;
        }
    }

    /// <summary>
    /// How many holders a sparse column's buffers grow to, from <paramref name="length"/>, to hold <paramref name="needed"/>
    /// values of <paramref name="size"/> bytes: doubled, but never past what an array of values holds, so the limit is
    /// that array's, about 2 GB, not half of it.
    /// </summary>
    /// <exception cref="OverflowException">The values needed are past what an array holds.</exception>
    internal static int Grown(int length, int needed, int size)
    {
        var most = Array.MaxLength / size;
        if (needed > most)
            throw new OverflowException($"{needed} values of {size} bytes are past what an array holds.");
        return (int)Math.Clamp(length * 2L, needed, most);
    }

    // A table's tags and relationships, from its first row (decision 392).
    private void DescribeTable(Group group)
    {
        foreach (var (first, second, _) in _world.TypeOf(group.First))
        {
            if (_tagOf.TryGetValue(first, out var tag))
            {
                if (second != 0)
                {
                    throw new InvalidOperationException(
                        $"A row saved holds a pair of the tag {_save.Tags[tag]}: a group says its tags with no target. Make it a relationship."
                    );
                }
                group.Tags.Add(tag);
                continue;
            }
            if (!_relationshipOf.TryGetValue(first, out var name))
                continue;
            if (name.Length == 0)
            {
                throw new InvalidOperationException(
                    "A row saved holds a pair of a relationship made with no name: a save couldn't say which. Name it."
                );
            }
            group.Relationships.Add((_relationshipPlace[name], Cell(new Entity(second), $"{name}'s pair")));
        }
        group.Tags.Sort();
        group.Relationships.Sort();
    }

    /// <summary>
    /// An entity as a save holds it (decisions 392 and 400): 0 for none, its <see cref="SimId"/>, or below 0
    /// its place among the header's names and then among the dead references, numbered as they're met.
    /// </summary>
    /// <exception cref="InvalidOperationException">It's alive with no <see cref="SimId"/> and no name, or was never an entity of ours: nothing could say which it is.</exception>
    private long Cell(Entity entity, string where)
    {
        if (entity.IsNone)
            return 0;
        if (_named.TryGetValue(entity, out var cell))
            return cell;
        if (_world.TryLookup<SimId>(entity, out var id, out var dead))
            return id.Value;
        if (dead)
        {
            if (!_dead.TryGetValue(entity, out var number))
            {
                number = _dead.Count + 1;
                _dead.Add(entity, number);
            }
            return -(_wholeNames.Length + number);
        }
        throw new InvalidOperationException(
            $"{where} holds a live entity with no SimId and no name, or an id no entity of ours has: a save can't say which it is. Make it from the data, or give it a SimId."
        );
    }

    /// <summary>Hands every value to <paramref name="sink"/>, in file order: columns, then each kind's events.</summary>
    public void Emit(ISaveSink sink)
    {
        for (var at = 0; at < _columns.Count; )
        {
            var plan = _plans[_columns[at].Plan];
            var end = at;
            while (end < _columns.Count && _columns[end].Plan == plan.Place)
                end++;
            switch (plan.Layout.Kind)
            {
                case ComponentKind.Sparse:
                    EmitSparse(plan, _columns[at], sink);
                    break;
                case ComponentKind.SharedState:
                    EmitPrefabs(plan, at, end, sink);
                    break;
                default:
                    EmitTables(plan, at, end, sink);
                    break;
            }
            at = end;
        }
        _eventBlocks = new IReadOnlyList<SaveRawBlock>[_events.Length];
        EventPlaces = new (int, long, long, long)[_events.Length];
        for (var i = 0; i < _events.Length; i++)
        {
            var (events, plan) = _events[i];
            var rows = events.Rows;
            _eventBlocks[i] = sink.BeginColumn(rows.Length, plan.Size);
            WriteRows(plan, rows, null, rows.Length / plan.Size, sink);
            EventPlaces[i] = (plan.Place, events.First, events.ThisTick, rows.Length / plan.Size);
        }
    }

    private void EmitTables(Plan plan, int at, int end, ISaveSink sink)
    {
        using var whole = _world.Query().WithId(plan.Id).BuildTransient();
        var builder = _world.Query();
        var target = builder.Var();
        using var pairs = plan.Layout.Typed ? builder.WithId(plan.Id, target).BuildTransient() : null; // a component of words is never a pair
        var set = new ChunkSet();
        try
        {
            set.Add(whole, 0);
            if (pairs is not null)
                set.Add(pairs, 1);
            var chunkOf = new Dictionary<(Entity First, Entity Target), int>(); // looked up only (D2)
            for (var c = 0; c < set.Count; c++)
                chunkOf.Add((set.Entities(c)[0], set.Tag(c) == 1 ? set.Var(c, target) : Entity.None), c);
            for (var i = at; i < end; i++)
            {
                var column = _columns[i];
                column.Blocks = sink.BeginColumn(column.Rows * plan.Size, plan.Size);
                foreach (var group in column.Groups)
                {
                    var chunk = chunkOf[(group.First, column.Target)];
                    WriteRows(plan, set.Bytes(chunk, 0, plan.Size), group.Order, group.Rows, sink);
                }
            }
        }
        finally
        {
            set.Clear();
        }
    }

    private void EmitPrefabs(Plan plan, int at, int end, ISaveSink sink)
    {
        var row = new byte[plan.Size];
        for (var i = at; i < end; i++)
        {
            var column = _columns[i];
            column.Blocks = sink.BeginColumn(column.Rows * plan.Size, plan.Size);
            foreach (var group in column.Groups)
            {
                _world.GetBytes(group.First, plan.Id, column.Target.Id, row);
                WriteRows(plan, row, null, 1, sink);
            }
        }
    }

    private void EmitSparse(Plan plan, Column column, ISaveSink sink)
    {
        var holders = column.Holders!; // !: a sparse column's are found with it
        column.TargetBlocks = sink.BeginColumn(holders.Length * (long)sizeof(long), sizeof(long));
        sink.Write(MemoryMarshal.AsBytes(column.SparseTargets.AsSpan()));
        column.Blocks = sink.BeginColumn(holders.Length * (long)sizeof(long), sizeof(long));
        sink.Write(MemoryMarshal.AsBytes(holders.AsSpan()));
        column.ValueBlocks = sink.BeginColumn(holders.Length * (long)plan.Size, plan.Size);
        WriteRows(plan, column.SparseValues, column.SparseOrder, holders.Length, sink);
    }

    // Rows in file order, through a scratch when any needs more than a straight copy.
    private void WriteRows(Plan plan, ReadOnlySpan<byte> rows, int[]? order, int count, ISaveSink sink)
    {
        if (order is null && plan.Straight)
        {
            sink.Write(rows[..(count * plan.Size)]);
            return;
        }
        var size = plan.Size;
        if (plan.Straight)
        {
            WriteRuns(rows, order!, count, size, sink); // !: straight and in order went above
            return;
        }
        if (_scratch.Length < size)
            _scratch = new byte[size];
        var fit = _scratch.Length / size;
        var held = 0;
        for (var i = 0; i < count; i++)
        {
            var row = _scratch.AsSpan(held * size, size);
            rows.Slice((order?[i] ?? i) * size, size).CopyTo(row);
            foreach (var (offset, length) in plan.Gaps)
                row.Slice(offset, length).Clear();
            foreach (var (offset, where) in plan.Entities)
            {
                var entity = new Entity(BinaryPrimitives.ReadUInt64LittleEndian(row[offset..]));
                BinaryPrimitives.WriteInt64LittleEndian(row[offset..], Cell(entity, where));
            }
            if (++held == fit)
            {
                sink.Write(_scratch.AsSpan(0, held * size));
                held = 0;
            }
        }
        if (held > 0)
            sink.Write(_scratch.AsSpan(0, held * size));
    }

    // Rows a permutation moves, each run of neighbours in one write: after a few despawns nearly every row
    // still follows the one before.
    private static void WriteRuns(ReadOnlySpan<byte> rows, int[] order, int count, int size, ISaveSink sink)
    {
        for (var i = 0; i < count; )
        {
            var run = 1;
            while (i + run < count && order[i + run] == order[i] + run)
                run++;
            sink.Write(rows.Slice(order[i] * size, run * size));
            i += run;
        }
    }

    /// <summary>The columns and their blocks, once <see cref="Emit"/> made them.</summary>
    public SaveColumnDraft[] ColumnDrafts() =>
        [
            .. _columns
                .AsValueEnumerable()
                .Select(static c => new SaveColumnDraft(
                    c.Plan,
                    c.TargetCell,
                    c.Holders is not null,
                    c.Rows,
                    c.TargetBlocks,
                    c.Blocks,
                    c.ValueBlocks
                )),
        ];

    /// <summary>Each kind's blocks, once <see cref="Emit"/> made them, by the order of <see cref="EventPlaces"/>.</summary>
    public IReadOnlyList<SaveRawBlock>[] EventBlocks => _eventBlocks;
}

/// <summary>A column of a capture, its blocks not written yet.</summary>
internal readonly record struct SaveColumnDraft(
    int Component,
    long Target,
    bool Sparse,
    long Rows,
    IReadOnlyList<SaveRawBlock> Targets,
    IReadOnlyList<SaveRawBlock> Blocks,
    IReadOnlyList<SaveRawBlock> Values
);

/// <summary>A table of a capture (decision 449), its blocks not written yet.</summary>
internal readonly record struct SaveTableDraft(
    SavedLayout Layout,
    long Rows,
    int Width,
    ulong Hash,
    IReadOnlyList<SaveRawBlock> Blocks
);

/// <summary>What a capture's header will say: all but its blocks' sizes, the checksum and the file's length, known once compressed.</summary>
internal sealed record SaveDraft(
    SaveHeader Header,
    SaveColumnDraft[] Columns,
    IReadOnlyList<SaveRawBlock>[] EventBlocks,
    SaveTableDraft[] Tables,
    List<SaveRawBlock> Blocks,
    byte[] Structure,
    byte[] Places
)
{
    /// <summary>How many of <see cref="Blocks"/>, the first, the checksum covers: all but the command log's (decision 402).</summary>
    public int Hashed { get; init; } = int.MaxValue;

    /// <summary>The command log (decision 414, #304), its blocks last; null for none, as a test's draft has.</summary>
    public SaveLogDraft? Log { get; init; }

    private static SaveBlockEntry[] Entries(IReadOnlyList<SaveRawBlock> blocks)
    {
        var entries = new SaveBlockEntry[blocks.Count];
        for (var i = 0; i < entries.Length; i++)
            entries[i] = new SaveBlockEntry(blocks[i].Offset, blocks[i].Size, blocks[i].RawSize);
        return entries;
    }

    /// <summary>The header, once each block knows its size and place.</summary>
    public SaveHeader Whole(ulong checksum, long fileLength)
    {
        var columns = new SaveColumnEntry[Columns.Length];
        for (var i = 0; i < columns.Length; i++)
        {
            var c = Columns[i];
            columns[i] = new SaveColumnEntry(
                c.Component,
                c.Target,
                c.Sparse,
                c.Rows,
                Entries(c.Targets),
                Entries(c.Blocks),
                Entries(c.Values)
            );
        }
        var events = new SaveEventEntry[EventBlocks.Length];
        for (var i = 0; i < events.Length; i++)
            events[i] = Header.Events[i] with { Blocks = Entries(EventBlocks[i]) };
        var tables = new SaveTableEntry[Tables.Length];
        for (var i = 0; i < tables.Length; i++)
        {
            var t = Tables[i];
            tables[i] = new SaveTableEntry(t.Layout, t.Rows, t.Width, t.Hash, Entries(t.Blocks));
        }
        var log = Log is { } l
            ? new SaveLogEntry(
                l.From,
                l.Start,
                l.Commands,
                l.Pending,
                l.FirstTick,
                l.LastTick,
                Entries(l.Stamps),
                [
                    .. l
                        .Kinds.AsValueEnumerable()
                        .Select(static k => new SaveCommandKindEntry(k.Layout, k.Rows, Entries(k.Blocks))),
                ]
            )
            : Header.Log;
        return Header with
        {
            ValuesChecksum = checksum,
            FileLength = fileLength,
            Columns = columns,
            Events = events,
            Tables = tables,
            Log = log,
        };
    }
}

/// <summary>
/// A capture of a sim's state (decision 383): taken on the sim's thread, written from any. Dispose it if it's
/// never written; writing it frees what it holds. A failed write can be tried again: its compressed blocks
/// stay until one succeeds (decision 401).
/// </summary>
public sealed class SaveData : IDisposable
{
    private const int WritePiece = 1024 * 1024;

    private readonly SaveDraft _draft;
    private readonly ChainHash _values = new();
    private readonly Lock _gate = new();
    private State _state = State.Ready;
    private TaskCompletionSource? _write;

    // How far compressing got, so a retry goes on from there.
    private bool _structureHashed;
    private int _hashed;
    private int _compressed;
    private ulong? _checksum;
    private byte[]? _head;

    private enum State
    {
        Ready,
        Writing,
        Written,
        Disposed,
    }

    internal SaveData(SaveDraft draft) => _draft = draft;

    /// <summary>
    /// For a test to stop a write partway or hold it there: called with a step, each block's number before it's
    /// compressed, then the number of blocks more than it before it's written.
    /// </summary>
    // S1: no sim state, and null but in a test: nothing a tick reads.
    internal Action<int>? AtStep { get; set; }

    /// <summary>How many blocks it holds.</summary>
    internal int BlockCount => _draft.Blocks.Count;

    /// <summary>
    /// Compresses what the capture holds and writes it to <paramref name="path"/>, on a thread of its own: a
    /// temporary file beside it, flushed, then renamed, so a crash leaves any save already there whole. If it
    /// fails, as on a full disk, it can be called again: nothing is compressed twice.
    /// </summary>
    /// <exception cref="InvalidOperationException">It's being written, or has been, or was disposed.</exception>
    public Task WriteAsync(string path, CancellationToken cancel = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        TaskCompletionSource write;
        lock (_gate)
        {
            if (_state != State.Ready)
                throw new InvalidOperationException(NotReady());
            _state = State.Writing;
            write = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _write = write;
        }
        return Run(path, write, cancel);
    }

    /// <summary>
    /// Compresses what the capture holds and writes it to <paramref name="stream"/>, on this thread, as a reload keeps
    /// its save in memory (decision 422): the same bytes <see cref="WriteAsync"/> would write to a file. Once written,
    /// what it held is freed; if it fails, it can be called again, nothing compressed twice.
    /// </summary>
    /// <exception cref="InvalidOperationException">It's being written, or has been, or was disposed.</exception>
    internal void Write(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        // Writing has a task to wait on, here too: Dispose or WaitUntilWritten from another thread waits on it.
        var write = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_state != State.Ready)
                throw new InvalidOperationException(NotReady());
            _state = State.Writing;
            _write = write;
        }
        var finished = State.Ready;
        try
        {
            Compress(CancellationToken.None);
            WriteTo(stream, CancellationToken.None);
            FreeBlocks();
            finished = State.Written;
        }
        finally
        {
            lock (_gate)
                _state = finished;
            write.SetResult();
        }
    }

    // Why a capture that isn't ready can't be written, as its state says.
    private string NotReady() =>
        _state switch
        {
            State.Writing => "This capture is being written: wait for it.",
            State.Written => "This capture is written, and what it held is freed: capture again.",
            _ => "This capture is disposed.",
        };

    // An async method, so cancelling reads as cancelled whichever token said it: the work inside stops, and
    // puts the capture back, so it's never skipped by giving Task.Run the token.
    private async Task Run(string path, TaskCompletionSource write, CancellationToken cancel) =>
        await Task.Run(
                () =>
                {
                    var finished = State.Ready;
                    try
                    {
                        Compress(cancel);
                        WriteFile(path, cancel);
                        FreeBlocks();
                        finished = State.Written;
                    }
                    finally
                    {
                        lock (_gate)
                            _state = finished;
                        write.SetResult();
                    }
                },
                CancellationToken.None
            )
            .ConfigureAwait(false);

    // Each raw block is hashed, compressed and freed in turn (decision 401): the peak stays near one copy
    // and one block. The header can't be written before: it says each block's size.
    private void Compress(CancellationToken cancel)
    {
        if (_head is not null)
            return;
        var blocks = _draft.Blocks;
        if (!_structureHashed)
        {
            _values.Add(_draft.Structure);
            _structureHashed = true;
        }
        if (_compressed < blocks.Count)
        {
            var most = blocks.AsValueEnumerable().Skip(_compressed).Max(static b => b.RawSize);
            using var room = new SaveBuffer(SaveBlock.CompressBound(most));
            var piece = new byte[WritePiece];
            for (; _compressed < blocks.Count; _compressed++)
            {
                AtStep?.Invoke(_compressed);
                cancel.ThrowIfCancellationRequested();
                var block = blocks[_compressed];
                var raw = block.Raw!; // !: a block is raw until this loop passes it
                if (_hashed == _compressed && _compressed < _draft.Hashed) // decision 402: never the log's
                {
                    _values.Add(raw, block.RawSize);
                    _hashed++;
                }
                block.Size = raw.Compress(0, block.RawSize, block.Width, room, 0);
                block.Compressed = Kept(room, block.Size, piece);
                raw.Dispose();
                block.Raw = null;
            }
        }
        if (_checksum is null)
        {
            _values.Add(_draft.Places);
            _checksum = _values.Finish();
        }
        var offset = 0L;
        foreach (var block in blocks)
        {
            block.Offset = offset;
            offset += block.Size;
        }
        // The file's length is in the header, whose own length doesn't depend on it: every number is fixed width.
        var length = SaveFormat.Head(_draft.Whole(_checksum.Value, 0)).Length + offset + SaveFormat.HashSize;
        var head = SaveFormat.Head(_draft.Whole(_checksum.Value, length));
        // What can't be read back mustn't replace a save that can.
        if (SaveFormat.Parse(head, length, out _) is { } refusal)
        {
            throw new InvalidOperationException(
                $"This capture's header would be refused when read back ({refusal}): {head.Length} bytes, the most being {SaveFormat.MostHeader}, its names reading at most {SaveFormat.NameRoom} characters a byte. Is this much of the game named, or a pair given to this many targets?"
            );
        }
        _head = head;
    }

    // A compressed block alone, in as little as it takes.
    private static SaveBuffer Kept(SaveBuffer room, long size, byte[] piece)
    {
        var kept = new SaveBuffer(size);
        for (var at = 0L; at < size; at += piece.Length)
        {
            var part = piece.AsSpan(0, (int)Math.Min(piece.Length, size - at));
            room.Read(at, part);
            kept.Write(at, part);
        }
        return kept;
    }

    // Front to back, nothing patched afterwards (decision 401): the end hash covers everything before it, in file order.
    private void WriteFile(string path, CancellationToken cancel)
    {
        // A name of its own, so another writer's stays theirs. D3: it reaches no byte of a save, and no tick.
        var temporary = $"{path}.{Path.GetRandomFileName()}.tmp";
        var opened = false;
        try
        {
            using (
                var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024)
            )
            {
                opened = true;
                WriteTo(file, cancel);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            if (opened)
                TryDelete(temporary);
            throw;
        }
    }

    // The save's bytes, in order, to a file or a stream in memory: the head, each block compressed, the end hash.
    private void WriteTo(Stream file, CancellationToken cancel)
    {
        var head = _head!; // !: Compress made it
        var chain = new ChainHash();
        file.Write(head);
        chain.Add(head);
        var piece = new byte[WritePiece];
        var step = _draft.Blocks.Count;
        foreach (var block in _draft.Blocks)
        {
            AtStep?.Invoke(step++);
            cancel.ThrowIfCancellationRequested();
            var compressed = block.Compressed!; // !: Compress made every one
            for (var at = 0L; at < block.Size; at += piece.Length)
            {
                var part = piece.AsSpan(0, (int)Math.Min(piece.Length, block.Size - at));
                compressed.Read(at, part);
                chain.Add(part);
                file.Write(part);
            }
        }
        Span<byte> end = stackalloc byte[SaveFormat.HashSize];
        BinaryPrimitives.WriteUInt64LittleEndian(end, chain.Finish());
        file.Write(end);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // What wrote it has failed already, and that's what's reported.
        }
    }

    private void FreeBlocks()
    {
        foreach (var block in _draft.Blocks)
            block.Dispose();
    }

    /// <summary>Waits for a write under way; then refuses unless the capture is written or disposed (decision 383): what a later capture does.</summary>
    /// <exception cref="InvalidOperationException">It's neither.</exception>
    internal void WaitUntilWritten()
    {
        while (true)
        {
            Task running;
            lock (_gate)
            {
                if (_state == State.Ready)
                {
                    throw new InvalidOperationException(
                        "The last capture was never written. Write it, or dispose it, before taking another: only one is held at a time, and waiting for it here would never end."
                    );
                }
                if (_state != State.Writing)
                    return;
                running = _write!.Task; // !: writing always has one
            }
            running.Wait(); // outside the lock, which the write takes to finish; another may start before it's taken again
        }
    }

    /// <summary>Frees what it holds, after any write under way.</summary>
    public void Dispose()
    {
        while (true)
        {
            Task running;
            lock (_gate)
            {
                if (_state == State.Disposed)
                    return;
                if (_state != State.Writing)
                {
                    _state = State.Disposed;
                    break;
                }
                running = _write!.Task; // !: writing always has one
            }
            running.Wait(); // as above
        }
        FreeBlocks();
    }
}
