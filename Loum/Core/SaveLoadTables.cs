using System.Buffers.Binary;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>A save's tables, read before the game's systems are set up (decision 449).</summary>
internal sealed partial class SaveLoader
{
    /// <summary>
    /// Reads the file's tables (decision 449) as this build lays out each row and this data numbers its entries, before
    /// the game's systems are set up, so a system builds what it holds once, from them: each table whose row this build
    /// registers, by its row's name, into <paramref name="tables"/>. A matching load matches their fields by name and
    /// their <c>Ref</c>s by key, noting a table this build has no row for as dropped; a <c>Ref</c> whose key is gone
    /// refuses the save (<see cref="SaveRefusal.KeyRemoved"/>), but on a <c>SaveCheck.Dev</c> load, which makes it
    /// none and says how many rows. Null, or why not.
    /// </summary>
    public SaveRefusal? Tables(out Dictionary<string, LoadedRows> tables)
    {
        tables = new Dictionary<string, LoadedRows>(StringComparer.Ordinal); // looked up only (D2)
        if (_header.Tables.Count == 0)
            return null;
        if (Matching && MatchPositions() is { } unmatched)
            return unmatched;
        foreach (var entry in _header.Tables)
        {
            var file = entry.Layout;
            if (_world.SavedTableNamed(file.Name) is not { } here)
            {
                if (!Matching)
                    return SaveRefusal.HeaderCorrupt;
                Note(LoadChange.Dropped, LoadItem.Table, file.Name, null, entry.Rows); // every row of it gone (decision 376)
                continue;
            }
            RowMap? map = null;
            if (Matching)
            {
                if (Changed(file, here) is { } changed)
                    return changed;
                map = MapOf(file, here);
                if (_twice)
                    return SaveRefusal.HeaderCorrupt;
            }
            else if (!Alike(file, here))
            {
                return SaveRefusal.HeaderCorrupt;
            }
            if (entry.Rows * Math.Max(file.Size, here.Size) > Array.MaxLength)
                return SaveRefusal.TooLarge; // more than an array holds, whatever the machine
            var raw = new byte[entry.Rows * file.Size];
            if (_file.ReadRows(entry.Blocks, raw) is { } unread)
                return unread;
            if (SaveBlock.Hash(raw, 0) != entry.Hash)
                return SaveRefusal.BlockCorrupt; // what save info says of it isn't what it holds
            var rows = map is null ? raw : new byte[entry.Rows * here.Size];
            if ((map is null ? InRange(file, raw) : Rewritten(map, file, raw, rows, entry.Rows)) is { } refusal)
                return refusal;
            tables.Add(here.Name, new LoadedRows(here, entry.Width, rows));
        }
        return null;
    }

    // A load of the same: each Ref of the rows a place the file's keys have, never none, which no build writes in a
    // table (a matching load's key gone is a dev load's to make none); else the file is forged.
    private SaveRefusal? InRange(SavedLayout layout, byte[] rows)
    {
        foreach (var field in layout.Fields)
        {
            if (field.Kind != SavedKind.Ref)
                continue;
            var keys =
                _header.RefKeys.AsValueEnumerable().FirstOrDefault(k => k.Target == field.Target)?.Keys.Count ?? 0;
            for (var at = field.Offset; at < rows.Length; at += layout.Size)
            {
                var place = BinaryPrimitives.ReadInt32LittleEndian(rows.AsSpan(at));
                if (place < 1 || place > keys)
                    return SaveRefusal.BlockCorrupt;
            }
        }
        return null;
    }

    // A matching load's: each of the file's rows written as this build's, field by field (decision 376), a Ref by its key.
    // A key gone refuses the save but on a Dev load, which makes it none, noted with how many rows (decision 449).
    private SaveRefusal? Rewritten(RowMap map, SavedLayout file, byte[] from, byte[] to, long count)
    {
        var gone = new Dictionary<(int Field, int Value), long>(); // looked up only (D2): rows by the field and place gone
        for (var row = 0L; row < count; row++)
        {
            var source = from.AsSpan((int)(row * file.Size), file.Size);
            var target = to.AsSpan((int)(row * map.BuildSize), map.BuildSize);
            foreach (var (at, into, width) in map.Copies)
                source.Slice(at, width).CopyTo(target.Slice(into, width));
            for (var p = 0; p < map.Positions.Length; p++)
            {
                var position = map.Positions[p];
                var value = BinaryPrimitives.ReadInt32LittleEndian(source[position.From..]);
                if (value == 0)
                    return SaveRefusal.BlockCorrupt; // no build writes none in a table (decision 449)
                if (Mapped(position, value, source, -1, out var mapped) is { } refusal)
                    return refusal;
                if (value != 0 && mapped == 0)
                    gone[(p, value)] = gone.GetValueOrDefault((p, value)) + 1;
                BinaryPrimitives.WriteInt32LittleEndian(target[position.To..], mapped);
            }
        }
        foreach (var name in map.DroppedFields)
            Note(LoadChange.Dropped, LoadItem.Field, name, file.Name, count);
        // D5: by field, then by the file's place, whatever order the rows met them in.
        foreach (var ((field, value), rows) in gone.AsValueEnumerable().OrderBy(static g => g.Key))
        {
            var (_, key, _) = GoneName(map.Positions[field], value, [], -1);
            if (!DropsTemplates)
                return Refused(SaveRefusal.KeyRemoved, new SaveRefusalDetail(key, file.Name));
            Note(LoadChange.Dropped, LoadItem.TableRows, key, file.Name, rows);
        }
        return null;
    }
}
