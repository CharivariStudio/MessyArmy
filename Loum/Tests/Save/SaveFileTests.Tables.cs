using Loum.Core;
using Loum.Ecs;

namespace Loum.Tests.Save;

/// <summary>
/// The tables a game's systems save (decision 449), as the file holds them: format 5's list after the columns, none in
/// format 4, which this build still reads (#142); and what a header can't say of one.
/// </summary>
public sealed partial class SaveFileTests
{
    // A table of `rows` rows at `width` a line, a row of one int, none of its blocks written: a header's only.
    private static SaveTableEntry EmptyTable(string name, long rows = 0, int width = 1) =>
        new(new SavedLayout(name, null, 1, 4, [new SavedField("Value", SavedKind.I32, 0, 4)]), rows, width, 0, []);

    // A table whose row holds an entity, which no table's may.
    private static readonly SaveTableEntry EntityTable = new(
        new SavedLayout("Some::Row", null, 1, 8, [new SavedField("Who", SavedKind.Entity, 0, 8)]),
        0,
        1,
        0,
        []
    );

    [Fact]
    public void A_file_of_format_4_holds_no_table_and_still_reads_dumps_and_loads()
    {
        SavedAt(2);
        var path = Forged(InFolder("a.sav"), "older.sav", static h => h with { Format = 4, Log = SaveLogEntry.None });

        Assert.Equal(4, BitConverter.ToInt32(File.ReadAllBytes(path), 8));
        using var text = new StringWriter();
        Assert.Null(SaveDump.Write(path, text));
        Assert.StartsWith("save format 4", text.ToString().TrimStart('﻿'), StringComparison.Ordinal);
        var load = LoadOf(path); // the test game saves no table: the same sim, its checksum the same
        Assert.True(load.Sim is not null, $"Refused: {load.Refusal}");
        load.Sim.Dispose();
    }

    [Fact]
    public void A_header_of_format_4_with_a_table_is_refused_when_written()
    {
        SavedAt(2);
        Assert.Null(SaveFile.Open(InFolder("a.sav"), out var file));
        using (file)
        {
            var older = file!.Header with { Format = 4, Tables = [EmptyTable("Some::Row")] }; // !: no refusal, a file
            Assert.Throws<ArgumentException>(() => SaveFormat.Head(older));
        }
    }

    [Fact]
    public void A_table_of_no_width_is_refused()
    {
        SavedAt(2);
        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            static h => h with { Tables = [EmptyTable("Some::Row", 0, 0)] }
        );

        Assert.Equal(SaveRefusal.HeaderCorrupt, SaveInfo.Read(path).Refusal);
    }

    [Fact]
    public void A_table_twice_or_one_holding_an_entity_is_refused()
    {
        SavedAt(2);
        var twice = Forged(
            InFolder("a.sav"),
            "twice.sav",
            static h => h with { Tables = [EmptyTable("Some::Row"), EmptyTable("Some::Row")] }
        );
        var entity = Forged(InFolder("a.sav"), "entity.sav", static h => h with { Tables = [EntityTable] });

        Assert.Equal(SaveRefusal.HeaderCorrupt, SaveInfo.Read(twice).Refusal);
        Assert.Equal(SaveRefusal.HeaderCorrupt, SaveInfo.Read(entity).Refusal);
    }

    [Fact]
    public void A_table_no_system_saves_is_refused_by_a_strict_load_and_dropped_by_a_tolerant_one()
    {
        SavedAt(2);
        var strict = Forged(InFolder("a.sav"), "strict.sav", static h => h with { Tables = [EmptyTable("Some::Row")] });

        Assert.Equal(SaveRefusal.HeaderCorrupt, LoadOf(strict).Refusal);
        var empty = FromAnotherBuild(static h => h with { Tables = [EmptyTable("Some::Row")] });
        var load = Tolerant(Path.GetFileName(empty), Data);
        Assert.True(load.Sim is not null, $"Refused: {load.Refusal}");
        using var loaded = load.Sim;
        Assert.Contains(new LoadNote(LoadChange.Dropped, LoadItem.Table, "Some::Row"), load.Report);
    }
}
