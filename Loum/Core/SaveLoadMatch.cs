using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using Loum.Ecs;

namespace Loum.Core;

// s5a: a load of what another build or other data wrote, matched by name (decisions 376, 378, 388, 391, 397 and 398).
// Every field by its name, every bit by its own, every zone and effect by its identity, every entity of the build by its
// saved name. What the save holds and the build doesn't is dropped; what the build has and the save doesn't stays as a
// spawn gives it; both are in the report. A template gone and a component whose meaning changed are refused (decisions
// 381 and 421). A load of the same build and data never comes here: it refuses any difference as a forged file.
internal sealed partial class SaveLoader
{
    private readonly List<LoadNote> _report = [];
    private readonly Dictionary<(LoadChange, LoadItem, string, string?), int> _noted = []; // looked up only (D2): a note's line
    private readonly Dictionary<(LoadChange, LoadItem, string, string?), CountedRows> _rowsOf = []; // looked up only (D2): a note's distinct rows
    private readonly Dictionary<long, (int, long)> _goneRowOf = []; // looked up only (D2): a gone entity's own named row, by its cell
    private readonly List<(LoadChange, LoadItem, string, string?)> _rowNotes = []; // the notes counted by rows, in the order met
    private readonly List<(IReaderPlace Place, string Kind)> _newReaders = []; // readers the save holds none of (decision 424)
    private readonly Dictionary<Entity, (HashSet<(ulong, ulong)> Gave, string Key)> _gave = []; // looked up only (D2): by prefab, what it gave at the save, and its key
    private Dictionary<ulong, string>? _idNames; // looked up only (D2): this build's components, tags and relationships by id
    private Dictionary<Entity, string>? _entityNames; // looked up only (D2): this build's entities by their saved names
    private Entity[] _goneDead = []; // by the file's name: a dead handle for an entity of the build gone (decision 424)
    private string?[] _fileNames = []; // by the file's name: its whole text, once asked
    private readonly HashSet<Entity> _new = []; // looked up only (D2): entities of the build the file doesn't name
    private readonly HashSet<ulong> _described = []; // looked up only (D2): components, tags and relationships the file can say
    private readonly Dictionary<string, List<long>> _droppedEvents = new(StringComparer.Ordinal); // looked up only (D2): by kind, ascending
    private readonly Dictionary<Entity, int> _gaugeOf = []; // looked up only (D2): a gauge's entity, its place here
    private readonly Dictionary<string, int[]> _refs = new(StringComparer.Ordinal); // looked up only (D2): by data struct, the file's key to this sim's, -1 gone
    private readonly HashSet<string> _refsMoved = new(StringComparer.Ordinal); // looked up only (D2): data structs whose keys moved
    private bool[] _gone = []; // by the file's name: an entity of the build no longer made
    private readonly HashSet<long> _goneTemplates = []; // looked up only (D2): the file's names of templates gone, a Dev load dropping their units (decision 396)
    private Entity[] _droppedDead = []; // a dead handle for each unit a Dev load drops, in the groups' order
    private bool[] _droppedUnit = []; // by unit, as _units: one a Dev load dropped
    private int[] _goneRows = []; // by group: its named rows of an entity of the build gone, or every row of a unit group a Dev load dropped
    private long[] _skipped = []; // by the file's column: rows of groups whose template no longer gives it (decision 423)
    private bool[] _givenDone = []; // by group: what its template gave noted already
    private readonly HashSet<(int, ulong, ulong)> _keptGiven = []; // looked up only (D2): by group, what its template gives anew
    private bool[] _dropped = []; // by the file's column: its component or its pair's target gone
    private RowMap?[] _maps = []; // by the file's component: null when its rows are this sim's as they are
    private int[] _gauges = []; // by the file's gauge: this sim's, -1 gone
    private int[][] _zones = []; // by the file's gauge and zone: this sim's zone, -1 gone
    private int[] _fileGauges = []; // by this sim's gauge: the file's, -1 new
    private int[] _effects = []; // by the file's effect: this sim's, -1 gone
    private bool _gaugesMoved; // a gauge or a zone at another place
    private bool _effectsMoved; // an effect at another place
    private bool _twice; // a name the file says twice in one list: a forged header

    // A line of the report, once, `count` more rows, values or events covered by it.
    private void Note(LoadChange change, LoadItem item, string key, string? of = null, long count = 0)
    {
        if (_noted.TryGetValue((change, item, key, of), out var line))
        {
            _report[line] = _report[line] with { Count = _report[line].Count + count };
            return;
        }
        _noted.Add((change, item, key, of), _report.Count);
        _report.Add(new LoadNote(change, item, key, of, count));
    }

    // The file's name at a cell below 0, whole.
    private string FileName(long cell)
    {
        var place = (int)(-cell - 1);
        if (_fileNames.Length != _header.Entities.Count)
            _fileNames = new string?[_header.Entities.Count];
        return _fileNames[place] ??= _header.Entities[place].Whole(_header.Keys);
    }

    // Decision 424: a note counts each unit, value or event it covers once, however many of its columns, pairs or fields
    // say it. `row` is a group's row (group, row); an event, EventRow; an entity in no group, (-1, its cell). Whole
    // groups are noted as groups (NoteGroup), so a note never holds a row a header claims and no value says.
    private void NoteRow(LoadChange change, LoadItem item, string key, string? of, (int, long) row)
    {
        var rows = RowsOf(change, item, key, of);
        if (rows.Each.Add(row))
            rows.Order.Add(row);
    }

    // Every row of a group, each once.
    private void NoteGroup(LoadChange change, LoadItem item, string key, int group) =>
        RowsOf(change, item, key, null).Groups.Add(group);

    private CountedRows RowsOf(LoadChange change, LoadItem item, string key, string? of)
    {
        var note = (change, item, key, of);
        if (!_rowsOf.TryGetValue(note, out var rows))
        {
            Note(change, item, key, of);
            _rowsOf.Add(note, rows = new CountedRows());
            _rowNotes.Add(note);
        }
        return rows;
    }

    /// <summary>A note's units, values and events: whole groups, and rows of no whole group's, in the order met.</summary>
    private sealed class CountedRows
    {
        public HashSet<int> Groups { get; } = []; // looked up only (D2)
        public HashSet<(int, long)> Each { get; } = []; // looked up only (D2)
        public List<(int, long)> Order { get; } = [];
    }

    // Every row of the groups holding a column, each once.
    private void NoteColumnRows(LoadItem item, string key, int column)
    {
        foreach (var g in _holding[column])
        {
            if (!TemplateDropped(_header.Groups[g])) // a Dev load's dropped units count for their template alone
                NoteGroup(LoadChange.Dropped, item, key, g);
        }
    }

    // An event as a row of the report's counts: its kind's place, below every group's and -1, and its place among its kind's.
    private static (int, long) EventRow(int kind, long place) => (-2 - kind, place);

    // The row a live entity is; a gone entity's own row (`_goneRowOf`); a cell's when it's in no group.
    private (int, long) RowOf(long cell, Entity entity)
    {
        if (Gone(cell) && _goneRowOf.TryGetValue(cell, out var gone))
            return gone;
        var (group, row) = entity.IsNone ? (-1, -1) : PlaceOf(entity);
        return group >= 0 ? (group, row) : (-1, cell);
    }

    // Decision 424's counts once the values are read: each note's whole groups' rows, and its other rows.
    private void Counted()
    {
        foreach (var (change, item, key, of) in _rowNotes)
        {
            var rows = _rowsOf[(change, item, key, of)];
            var count = 0L;
            for (var g = 0; g < _header.Groups.Count; g++)
            {
                if (rows.Groups.Contains(g))
                    count += _header.Groups[g].Rows;
            }
            foreach (var (group, _) in rows.Order)
            {
                if (group < 0 || !rows.Groups.Contains(group))
                    count++;
            }
            Note(change, item, key, of, count);
        }
    }

    // Decision 424: a reader the save holds none of, at its stream's end.
    private bool NewReadersAtTheEnd()
    {
        foreach (var (place, kind) in _newReaders)
        {
            foreach (var events in _events.Saved)
            {
                var layout = _world.SavedEventOf(events.Kind)!; // !: DescribeSave refused a kind with none
                if (layout.Name == kind && !place.Restore(events.First + (events.Rows.Length / layout.Size)))
                    return false;
            }
        }
        return true;
    }

    // A refusal naming what it's about.
    private SaveRefusal Refused(SaveRefusal refusal, SaveRefusalDetail detail)
    {
        Detail = detail;
        Subject = detail.Subject;
        return refusal;
    }

    // Decision 376: the build's assemblies the save's didn't have alike, a version moved among them.
    private void NoteBuilds()
    {
        var builds = Builds!; // !: matching
        foreach (var build in builds)
        {
            if (!_header.Builds.AsValueEnumerable().Contains(build))
                Note(LoadChange.New, LoadItem.Build, build.Assembly);
        }
        foreach (var saved in _header.Builds)
        {
            if (!builds.AsValueEnumerable().Any(b => b.Assembly == saved.Assembly))
                Note(LoadChange.Dropped, LoadItem.Build, saved.Assembly);
        }
    }

    // The key of a template's prefab or companion, as its saved name holds it; null for any other entity of the build.
    private string? TemplateOf(SavedText name)
    {
        if (
            name.Parts is [{ Literal: SimContent.PrefabWord or SimContent.CompanionWord }, { Keys: [var line] }]
            && line >= 0
            && line < _header.Keys.Count
        )
        {
            return SavedKey.Whole(_header.Keys, line);
        }
        return null;
    }

    // ---------- what each template gave (decision 423)

    /// <summary>What a unit group's template gave at the save, as this sim's ids, by the group it's for.</summary>
    private sealed record Given(HashSet<(ulong, ulong)> Gave, string Template, int Group, long Rows);

    // Each template's ids at the save, as this sim's: what a column, tag or pair the build has, on an entity it still
    // makes, is here. Null, or why the header can't say them: a template listed twice, or a unit group's not listed.
    private SaveRefusal? TemplatesGave()
    {
        _givenDone = new bool[_header.Groups.Count];
        foreach (var template in _header.Templates)
        {
            var place = -template.Template - 1;
            if (_goneTemplates.Contains(place))
                continue; // decision 396: its units dropped, what it gave matters to none
            if (place < 0 || place >= _names.Length || _gone[place] || !_prefabs.Contains(_names[place]))
                return SaveRefusal.HeaderCorrupt;
            var gave = new HashSet<(ulong, ulong)>(); // looked up only (D2)
            foreach (var (component, target) in template.Columns)
            {
                if (_layouts[component] is not null && !Gone(target))
                    gave.Add((_ids[component], NamedTarget(target)));
            }
            foreach (var tag in template.Tags)
            {
                if (_tags[tag] != 0)
                    gave.Add((_tags[tag], 0));
            }
            foreach (var (relationship, target) in template.Relationships)
            {
                if (_relationships[relationship] != 0 && !Gone(target))
                    gave.Add((_relationships[relationship], NamedTarget(target)));
            }
            if (TemplateOf(_header.Entities[(int)place]) is not { } key)
                return SaveRefusal.HeaderCorrupt; // a name reading as a prefab's, not written as one
            if (!_gave.TryAdd(_names[place], (gave, key)))
                return SaveRefusal.HeaderCorrupt; // a template twice
        }
        foreach (var group in _header.Groups)
        {
            var place = -group.Template - 1;
            if (
                group.Kind == SaveGroupKind.Unit
                && place >= 0
                && place < _names.Length
                && !_gone[place]
                && !_gave.ContainsKey(_names[place])
            )
            {
                return SaveRefusal.HeaderCorrupt; // what its template gave unsaid
            }
        }
        return null;
    }

    // What a unit group's template gave at the save, on a matching load; null for any other group, or any other load.
    private Given? GivenOf(int g)
    {
        var group = _header.Groups[g];
        if (!Matching || group.Kind != SaveGroupKind.Unit || TemplateDropped(group))
            return null;
        var place = (int)(-group.Template - 1);
        var (gave, key) = _gave[_names[place]];
        return new Given(gave, key, g, group.Rows);
    }

    // Decision 423: what a template gives anew, kept, or no longer gives, taken off; once for its group, its rows counted.
    // What no longer given is a column of the group's, its rows go unwritten.
    private void NoteGiven(LoadChange change, ulong first, ulong second, Given given)
    {
        if (_givenDone[given.Group])
            return; // the group fitted twice: spawned shaped, refused, then moved
        Note(change, LoadItem.Given, GivenName(first, second), given.Template, given.Rows);
        if (change != LoadChange.Dropped)
        {
            _keptGiven.Add((given.Group, first, second));
            return;
        }
        foreach (var c in _header.Groups[given.Group].Columns)
        {
            var column = _header.Columns[c];
            if (!_dropped[c] && _ids[column.Component] == first && NamedTarget(column.Target) == second)
                _skipped[c] += given.Rows;
        }
    }

    // Whether a unit holds a column of the file's because its template gives it anew, the file's group of it not listing it.
    private bool KeptGiven(Entity row, int component, Entity target)
    {
        if (_keptGiven.Count == 0)
            return false;
        var (group, _) = PlaceOf(row);
        return group >= 0 && _keptGiven.Contains((group, _ids[component], target.Id));
    }

    // A component, tag or relationship's pair by this build's names: `Loum::Ecs::StatValue of key traits.pride.value`.
    private string GivenName(ulong first, ulong second)
    {
        if (_idNames is null)
        {
            _idNames = [];
            foreach (var layout in _save.Components)
                _idNames.TryAdd(layout.IdIn(_world), layout.Name);
            foreach (var (name, id) in _world.Tags)
                _idNames.TryAdd(id, name);
            foreach (var (name, relationship) in _world.Relationships)
                _idNames.TryAdd(relationship.Entity.Id, name);
            _entityNames = [];
            foreach (var (entity, name) in _save.Entities)
                _entityNames.TryAdd(entity, name.Whole(_save.KeyTable));
        }
        var what = _idNames.GetValueOrDefault(first, "");
        return second == 0
            ? what
            : string.Concat(what, " of ", _entityNames!.GetValueOrDefault(new Entity(second), "")); // !: made with the names
    }

    // A kind of the file's as a matching load holds its events, this build's row of it; 0 when it's held as the file's
    // bytes, the load being of the same, or when this build has none of it (dropped) or the place names no kind (forged).
    private int BuiltEventSize(int kind)
    {
        if (!Matching || kind < 0 || kind >= _header.EventKinds.Count)
            return 0;
        var name = _header.EventKinds[kind].Name;
        return _save.Events.AsValueEnumerable().FirstOrDefault(e => e.Name == name)?.Size ?? 0;
    }

    // Whether a cell names an entity of the build no longer made.
    private bool Gone(long cell)
    {
        var place = -cell - 1;
        return cell < 0 && place < _gone.Length && _gone[place];
    }

    // Whether a cell names a template's prefab or companion gone from the data, its units dropped by a Dev load (decision 396).
    private bool GoneTemplate(long cell) => cell < 0 && _goneTemplates.Contains(-cell - 1);

    // Whether a column is a pair's on a unit a Dev load dropped (decision 396), gone with it.
    private bool ColumnDropped(int column) => DroppedUnit(_header.Columns[column].Target);

    // Whether the file can say a component, a tag or a relationship's pair on `second`: what it can't say stays as the
    // build gives it. Everything, on the same build and data.
    private bool Described(ulong first, ulong second) =>
        !Matching || (_described.Contains(first) && (second == 0 || !_new.Contains(new Entity(second))));

    // ---------- positions (decision 398)

    // Each gauge by its stat, each zone by its name in its gauge, each effect by its identity, each key a Ref points at by
    // its name: what a position the file holds is in this sim. Null, or why the header can't say them: a name twice.
    private SaveRefusal? MatchPositions()
    {
        var gauges = new Dictionary<string, int>(StringComparer.Ordinal); // looked up only (D2)
        for (var g = 0; g < _save.Gauges.Count; g++)
            gauges.Add(_save.Gauges[g].Stat.Whole(_save.KeyTable), g);
        for (var g = 0; g < _content.GaugeInfos.Count; g++)
            _gaugeOf.Add(_content.GaugeInfos[g].Gauge, g);
        _gauges = new int[_header.Gauges.Count];
        _zones = new int[_header.Gauges.Count][];
        _fileGauges = new int[_save.Gauges.Count];
        _fileGauges.AsSpan().Fill(-1);
        _gaugesMoved = _header.Gauges.Count != _save.Gauges.Count;
        for (var g = 0; g < _gauges.Length; g++)
        {
            var saved = _header.Gauges[g];
            var stat = saved.Stat.Whole(_header.Keys);
            _gauges[g] = gauges.GetValueOrDefault(stat, -1);
            _gaugesMoved |= _gauges[g] != g;
            if (_gauges[g] < 0)
            {
                _zones[g] = new int[saved.Zones.Count];
                _zones[g].AsSpan().Fill(-1); // its gauge gone, noted with its name
                continue;
            }
            _twice |= _fileGauges[_gauges[g]] >= 0; // a stat's gauge twice: which one its zones are is anyone's guess
            _fileGauges[_gauges[g]] = g;
            var here = _save.Gauges[_gauges[g]];
            var (map, moved) = Places(saved.Zones, _header.Keys, here.Zones, LoadItem.Zone, stat);
            _zones[g] = map;
            _gaugesMoved |= moved;
        }
        (_effects, _effectsMoved) = Places(_header.Effects, _header.Keys, _save.Effects, LoadItem.Effect, null);
        var keys = new Dictionary<string, SavedKeys>(StringComparer.Ordinal); // looked up only (D2)
        foreach (var here in _save.Keys)
            keys.Add(here.Target, here);
        foreach (var saved in _header.RefKeys)
        {
            var built = keys.GetValueOrDefault(saved.Target)?.Keys ?? [];
            var (map, moved) = Places(saved.Keys, _header.Keys, built, LoadItem.Key, saved.Target);
            _twice |= !_refs.TryAdd(saved.Target, map);
            if (moved)
                _refsMoved.Add(saved.Target);
        }
        return _twice ? SaveRefusal.HeaderCorrupt : null;
    }

    // Each of the file's names, at its place, as this sim's place, -1 gone, noted; and whether any is elsewhere. A name
    // the file says twice is a forged header (`_twice`): no build writes one.
    private (int[] Map, bool Moved) Places(
        IReadOnlyList<SavedText> saved,
        IReadOnlyList<SavedKey> savedKeys,
        IReadOnlyList<SavedText> built,
        LoadItem item,
        string? of
    )
    {
        var here = new Dictionary<string, int>(StringComparer.Ordinal); // looked up only (D2)
        for (var i = 0; i < built.Count; i++)
            here.TryAdd(built[i].Whole(_save.KeyTable), i);
        var map = new int[saved.Count];
        var met = new bool[built.Count];
        var moved = saved.Count != built.Count;
        var names = new HashSet<string>(StringComparer.Ordinal); // looked up only (D2)
        for (var i = 0; i < map.Length; i++)
        {
            var name = saved[i].Whole(savedKeys);
            _twice |= !names.Add(name);
            map[i] = here.GetValueOrDefault(name, -1);
            if (map[i] < 0)
            {
                Note(LoadChange.Dropped, item, name, of);
            }
            else
            {
                met[map[i]] = true;
                if (map[i] != i)
                    Note(LoadChange.Remapped, item, name, of);
            }
            moved |= map[i] != i;
        }
        for (var i = 0; i < met.Length; i++)
        {
            if (!met[i])
                Note(LoadChange.New, item, built[i].Whole(_save.KeyTable), of);
        }
        return (map, moved);
    }

    // The file's gauge a column's pair is on, its zones' gauge: -1 for a pair on no gauge.
    private int FileGaugeOf(Entity target) => _gaugeOf.TryGetValue(target, out var g) ? _fileGauges[g] : -1;

    // ---------- layouts (decisions 376, 378 and 421)

    // A component or event kind whose meaning changed, refused naming both versions, kinds or marks (decision 421); one
    // whose list can't hold together, as a forged header; null for one whose values can be read field by field.
    // D7: a refusal's names are written once, invariant, never on a tick: an enum's name or a version number, keys a
    // presenter looks up as it does a refusal's other subjects.
    private SaveRefusal? Changed(SavedLayout file, SavedLayout here)
    {
        if (file.Kind != here.Kind)
        {
            return Refused(
                SaveRefusal.ComponentChanged,
                new SaveRefusalDetail(file.Name, null, file.Kind?.ToString(), here.Kind?.ToString())
            );
        }
        if (file.Version != here.Version)
        {
            return Refused(
                SaveRefusal.ComponentChanged,
                new SaveRefusalDetail(
                    file.Name,
                    null,
                    file.Version.ToString(CultureInfo.InvariantCulture),
                    here.Version.ToString(CultureInfo.InvariantCulture)
                )
            );
        }
        if (file.Size <= 0)
            return SaveRefusal.HeaderCorrupt;
        var fields = new Dictionary<string, SavedField>(StringComparer.Ordinal); // looked up only (D2)
        foreach (var field in here.Fields)
            fields.TryAdd(FieldName(field, _save.KeyTable), field);
        var met = new HashSet<string>(StringComparer.Ordinal); // looked up only (D2)
        foreach (var field in file.Fields)
        {
            var name = FieldName(field, _header.Keys);
            if (field.Offset < 0 || field.Width <= 0 || field.Offset > file.Size - field.Width || !met.Add(name))
                return SaveRefusal.HeaderCorrupt;
            if (
                field.Kind == SavedKind.Bits
                && (field.Width % sizeof(ulong) != 0 || (field.Bits?.Count ?? 0) > field.Width * 8)
            )
            {
                return SaveRefusal.HeaderCorrupt; // a bit no word holds
            }
            if (!fields.TryGetValue(name, out var built))
                continue;
            if (field.Kind != built.Kind || field.Target != built.Target)
            {
                return Refused(
                    SaveRefusal.ComponentChanged,
                    new SaveRefusalDetail(file.Name, name, KindName(field), KindName(built))
                );
            }
            if (field.Kind != SavedKind.Bits && field.Width != built.Width)
                return SaveRefusal.HeaderCorrupt; // one kind, one width: what a generator writes
        }
        return null;
    }

    private static string KindName(SavedField field) =>
        field.Target is { } target ? $"{field.Kind} {target}" : field.Kind.ToString();

    // A field's name: a component of words' field repeated for each stat by its stat (decision 399).
    private static string FieldName(SavedField field, IReadOnlyList<SavedKey> keys) =>
        field.Text?.Whole(keys) ?? field.Name;

    // How a row the file holds is written as this sim's (Changed has checked it holds together): null when it's a copy,
    // every field at its place, every position and bit where it was.
    private RowMap? MapOf(SavedLayout file, SavedLayout here)
    {
        var fields = new Dictionary<string, SavedField>(StringComparer.Ordinal); // looked up only (D2)
        foreach (var field in here.Fields)
            fields.TryAdd(FieldName(field, _save.KeyTable), field);
        var gaugeAt =
            file.Fields.AsValueEnumerable().FirstOrDefault(static f => f.Kind == SavedKind.Gauge)?.Offset ?? -1;
        var copies = new List<(int From, int To, int Width)>();
        var entities = new List<(int From, int To)>();
        var positions = new List<Position>();
        var bits = new List<BitsMap>();
        var straight = file.Size == here.Size && file.Fields.Count == here.Fields.Count;
        var met = new HashSet<string>(StringComparer.Ordinal); // looked up only (D2)
        var dropped = new List<string>();
        foreach (var field in file.Fields)
        {
            var name = FieldName(field, _header.Keys);
            if (!fields.TryGetValue(name, out var built))
            {
                Note(LoadChange.Dropped, LoadItem.Field, name, file.Name); // counted once its rows are (Counted)
                dropped.Add(name);
                straight = false;
                continue;
            }
            met.Add(name);
            straight &= field.Offset == built.Offset && field.Width == built.Width;
            switch (field.Kind)
            {
                case SavedKind.Entity:
                    entities.Add((field.Offset, built.Offset));
                    break;
                case SavedKind.Gauge or SavedKind.Zone:
                    positions.Add(new Position(field.Offset, built.Offset, field.Kind, gaugeAt, null));
                    straight &= !_gaugesMoved;
                    break;
                case SavedKind.Effect:
                    positions.Add(new Position(field.Offset, built.Offset, field.Kind, -1, null));
                    straight &= !_effectsMoved;
                    break;
                case SavedKind.Ref:
                    positions.Add(new Position(field.Offset, built.Offset, field.Kind, -1, field.Target));
                    straight &= field.Target is null || !_refsMoved.Contains(field.Target);
                    break;
                case SavedKind.Bits:
                    var map = BitsOf(field, built);
                    bits.Add(
                        new BitsMap(
                            field.Offset,
                            field.Width / sizeof(ulong),
                            built.Offset,
                            built.Width,
                            map,
                            [.. (field.Bits ?? []).AsValueEnumerable().Select(t => t.Whole(_header.Keys))]
                        )
                    );
                    for (var b = 0; straight && b < map.Length; b++)
                        straight = map[b] == b;
                    straight &= (field.Bits?.Count ?? 0) == (built.Bits?.Count ?? 0);
                    break;
                default:
                    copies.Add((field.Offset, built.Offset, field.Width));
                    break;
            }
        }
        foreach (var field in here.Fields)
        {
            var name = FieldName(field, _save.KeyTable);
            if (!met.Contains(name))
                Note(LoadChange.New, LoadItem.Field, name, file.Name); // as the template gives it (decision 397)
        }
        if (straight)
            return null;
        return new RowMap(
            file.Size,
            here.Size,
            file.Name,
            file.Kind is null,
            [.. copies],
            [.. entities],
            [.. positions],
            [.. bits],
            [.. dropped]
        );
    }

    // Decision 378: each of the file's bits by its name, as this sim's bit, -1 gone; each noted gone, moved or new once,
    // whichever components hold it.
    private int[] BitsOf(SavedField file, SavedField here)
    {
        var (map, _) = Places(file.Bits ?? [], _header.Keys, here.Bits ?? [], LoadItem.Bit, null);
        return map;
    }

    // ---------- values

    // A row of the file's written as this sim's onto `to`, which holds what the spawn gave: a field the file holds
    // replaces it, a position and a bit by name. A component's position gone is none (decision 398), placed as a new unit
    // is; an event's is the event dropped (`dropped` true), noted with what's gone. Null, or why the row can't be read.
    // `pairGauge` is the file's gauge of a column's pair, which a zone with no gauge of its own is in.
    // `row` is the unit, value or event it is, counted once by each note it's in (decision 424).
    private SaveRefusal? Convert(
        RowMap map,
        ReadOnlySpan<byte> from,
        Span<byte> to,
        int pairGauge,
        (int, long) row,
        out bool dropped
    )
    {
        dropped = false;
        foreach (var (at, _) in map.Entities)
        {
            var cell = BinaryPrimitives.ReadInt64LittleEndian(from[at..]);
            if (!Gone(cell) && !Resolve(cell, out _, out _))
                return SaveRefusal.BlockCorrupt; // a cell naming nothing of the file's, dropped or not
        }
        // An event's position gone drops it before anything of it is counted.
        foreach (var position in map.Positions)
        {
            var value = BinaryPrimitives.ReadInt32LittleEndian(from[position.From..]);
            if (Mapped(position, value, from, pairGauge, out var mapped) is { } refusal)
                return refusal;
            if (value != 0 && mapped == 0)
            {
                var (item, gone, of) = GoneName(position, value, from, pairGauge);
                if (map.Event)
                {
                    NoteRow(LoadChange.Dropped, LoadItem.Event, map.Name, gone, row);
                    dropped = true;
                    return null;
                }
                NoteRow(LoadChange.Dropped, item, gone, of, row); // none, as decision 398 has a zone gone
            }
            BinaryPrimitives.WriteInt32LittleEndian(to[position.To..], mapped);
        }
        foreach (var (at, into, width) in map.Copies)
            from.Slice(at, width).CopyTo(to.Slice(into, width));
        foreach (var (at, into) in map.Entities)
        {
            if (EntityOf(BinaryPrimitives.ReadInt64LittleEndian(from[at..]), row, out var entity) is { } refusal)
                return refusal;
            BinaryPrimitives.WriteUInt64LittleEndian(to[into..], entity.Id);
        }
        foreach (var bits in map.Bits)
            MoveBits(bits, from, to, row);
        foreach (var name in map.DroppedFields)
            NoteRow(LoadChange.Dropped, LoadItem.Field, name, map.Name, row);
        return null;
    }

    // A position's value, its place from 1 and 0 for none, as this sim's: 0 for one gone (decisions 398 and 424).
    private SaveRefusal? Mapped(Position position, int value, ReadOnlySpan<byte> from, int pairGauge, out int mapped)
    {
        mapped = 0;
        if (value == 0)
            return null;
        var place = value - 1;
        int[]? map;
        switch (position.Kind)
        {
            case SavedKind.Gauge:
                map = _gauges;
                break;
            case SavedKind.Zone:
                var gauge = GaugeOf(position, from, pairGauge);
                if (gauge < 0 || gauge >= _zones.Length)
                    return SaveRefusal.BlockCorrupt; // a zone of no gauge the file has
                map = _zones[gauge];
                break;
            case SavedKind.Effect:
                map = _effects;
                break;
            default:
                map = position.Target is { } target ? _refs.GetValueOrDefault(target) : null;
                break;
        }
        if (map is null || place < 0 || place >= map.Length)
            return SaveRefusal.BlockCorrupt; // a place past what the header names
        mapped = map[place] + 1;
        return null;
    }

    // The file's gauge a zone is in: its struct's gauge field's, or its pair's.
    private static int GaugeOf(Position position, ReadOnlySpan<byte> from, int pairGauge) =>
        position.GaugeAt >= 0 ? BinaryPrimitives.ReadInt32LittleEndian(from[position.GaugeAt..]) - 1 : pairGauge;

    // What a position gone named, as the file names it and a note says it: a zone of its gauge's stat, a gauge by its
    // stat, an effect, a key of its data struct.
    private (LoadItem Item, string Name, string? Of) GoneName(
        Position position,
        int value,
        ReadOnlySpan<byte> from,
        int pairGauge
    ) =>
        position.Kind switch
        {
            SavedKind.Zone => (
                LoadItem.Zone,
                _header.Gauges[GaugeOf(position, from, pairGauge)].Zones[value - 1].Whole(_header.Keys),
                _header.Gauges[GaugeOf(position, from, pairGauge)].Stat.Whole(_header.Keys)
            ),
            SavedKind.Gauge => (
                LoadItem.Name,
                string.Concat(SimContent.GaugeWord, _header.Gauges[value - 1].Stat.Whole(_header.Keys)), // the gauge's saved name
                null
            ),
            SavedKind.Effect => (LoadItem.Effect, _header.Effects[value - 1].Whole(_header.Keys), null),
            _ => (
                LoadItem.Key,
                _header
                    .RefKeys.AsValueEnumerable()
                    .First(k => k.Target == position.Target)
                    .Keys[value - 1]
                    .Whole(_header.Keys),
                position.Target
            ),
        };

    // Decision 378: each bit set in the file's words, at its bit here; one gone, dropped; one new, 0 until the next tick
    // sets it if it holds.
    private void MoveBits(in BitsMap bits, ReadOnlySpan<byte> from, Span<byte> to, (int, long) row)
    {
        var into = to.Slice(bits.To, bits.ToWidth);
        into.Clear();
        for (var w = 0; w < bits.FromWords; w++)
        {
            var word = BinaryPrimitives.ReadUInt64LittleEndian(from[(bits.From + (w * sizeof(ulong)))..]);
            while (word != 0)
            {
                var bit = (w * 64) + BitOperations.TrailingZeroCount(word);
                word &= word - 1;
                if (bit >= bits.Map.Length)
                    continue; // a bit no name says
                if (bits.Map[bit] < 0)
                {
                    NoteRow(LoadChange.Dropped, LoadItem.Bit, bits.Names[bit], null, row); // gone (decision 424)
                    continue;
                }
                var target = bits.Map[bit];
                var at = into[((target >> 6) * sizeof(ulong))..];
                BinaryPrimitives.WriteUInt64LittleEndian(
                    at,
                    BinaryPrimitives.ReadUInt64LittleEndian(at) | (1UL << (target & 63))
                );
            }
        }
    }

    // A kind's events as this sim's, those whose zone, gauge or effect is gone dropped (decision 398), with where its
    // last tick's end lands among those kept.
    private (byte[] Rows, int ThisTick, SaveRefusal? Refusal) Remapped(
        RowMap map,
        SaveEventEntry entry,
        string kind,
        byte[] rows
    )
    {
        var kept = new byte[entry.Rows * map.BuildSize];
        var count = 0;
        var thisTick = (int)entry.ThisTick;
        List<long>? dropped = null;
        for (var i = 0; i < entry.Rows; i++)
        {
            var into = kept.AsSpan(count * map.BuildSize, map.BuildSize);
            var refusal = Convert(
                map,
                rows.AsSpan(i * map.FileSize, map.FileSize),
                into,
                -1,
                EventRow(entry.Kind, i),
                out var gone
            );
            if (refusal is not null)
                return ([], 0, refusal);
            if (!gone)
            {
                count++;
                continue;
            }
            into.Clear();
            (dropped ??= []).Add(entry.First + i);
            if (i < entry.ThisTick)
                thisTick--;
        }
        if (dropped is not null)
            _droppedEvents[kind] = dropped;
        return (kept[..(count * map.BuildSize)], thisTick, null);
    }

    // How many of a kind's events the load dropped before sequence number `seen`.
    private long DroppedBefore(string kind, long seen)
    {
        if (!_droppedEvents.TryGetValue(kind, out var dropped))
            return 0;
        var found = dropped.BinarySearch(seen);
        return found >= 0 ? found : ~found;
    }

    /// <summary>A position field: where it is in the file's row and in this sim's, its kind, its struct's gauge field in the file's row (-1 for its pair's), a Ref's data struct.</summary>
    private readonly record struct Position(int From, int To, SavedKind Kind, int GaugeAt, string? Target);

    /// <summary>A field of bits: its words in the file's row, its bytes in this sim's, each of the file's bits as this sim's, -1 gone, and each one's name.</summary>
    private readonly record struct BitsMap(int From, int FromWords, int To, int ToWidth, int[] Map, string[] Names);

    /// <summary>How the file's rows of one component or event kind are written as this sim's, field by field.</summary>
    /// <param name="FileSize">The file's row.</param>
    /// <param name="BuildSize">This sim's.</param>
    /// <param name="Name">The component's or event kind's name.</param>
    /// <param name="Event">Whether it's an event kind, whose row is dropped for a position gone.</param>
    /// <param name="Copies">The fields copied as they are.</param>
    /// <param name="Entities">The Entity fields, each a cell.</param>
    /// <param name="Positions">The gauge, zone, effect and Ref fields.</param>
    /// <param name="Bits">The fields of bits.</param>
    /// <param name="DroppedFields">The file's fields this sim has none of.</param>
    private sealed record RowMap(
        int FileSize,
        int BuildSize,
        string Name,
        bool Event,
        (int From, int To, int Width)[] Copies,
        (int From, int To)[] Entities,
        Position[] Positions,
        BitsMap[] Bits,
        string[] DroppedFields
    );
}
