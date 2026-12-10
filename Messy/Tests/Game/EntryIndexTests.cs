using Loum.Authoring;
using Messy.Content;
using Messy.Game;
using Messy.Game.Tables;
using Messy.Tests.Data;

namespace Messy.Tests.Game;

/// <summary>
/// A section's entries numbered as the sim's tables index them (#280): in the data's order, by key, and the same number
/// whether asked by key, by handle or by the value a command or a save holds.
/// </summary>
public sealed class EntryIndexTests
{
    private static GameData Data => GameDataFileTests.Data;

    [Fact]
    public void The_datas_buildings_are_numbered_in_its_order_of_keys()
    {
        var index = EntryIndex<BuildingEntry>.Of(Data);

        var ids = Data.Ids<BuildingEntry>();
        Assert.Equal(ids.Length, index.Count);
        for (var i = 0; i < ids.Length; i++)
            Assert.Equal(Data.Key(ids[i]), index.Keys[i]);
        Assert.Equal(index.Keys.AsValueEnumerable().Order(StringComparer.Ordinal).ToArray(), index.Keys);
        Assert.True(index.FromData);
    }

    [Fact]
    public void A_key_a_handle_and_a_value_give_the_same_number_and_back()
    {
        var index = EntryIndex<BuildingEntry>.Of(Data);
        var warehouse = Data.Id(Buildings.Warehouse).AsRef;

        var number = index.NumberOf(warehouse);

        Assert.Equal((number, number), (index.NumberOf("warehouse"), index.NumberOf(Buildings.Warehouse)));
        Assert.Equal("warehouse", index.Keys[number]);
        Assert.Equal(warehouse, index.RefOf(number));
    }

    [Fact]
    public void What_names_no_entry_has_no_number()
    {
        var index = EntryIndex<BuildingEntry>.Of(Data);

        Assert.Equal(
            (-1, -1, -1),
            (
                index.NumberOf("castle"),
                index.NumberOf(new EntryKey<BuildingEntry>("castle")),
                index.NumberOf(default(Ref<BuildingEntry>))
            )
        );
    }

    // A test's own index names no entry of the data: its keys are numbered, and no value a command holds is one of them.
    [Fact]
    public void A_tests_own_index_numbers_its_keys_and_names_no_entry_of_the_data()
    {
        var index = EntryIndex<BuildingEntry>.Own("hut", "inn");
        var warehouse = Data.Id(Buildings.Warehouse).AsRef;

        Assert.Equal((2, 0, 1), (index.Count, index.NumberOf("hut"), index.NumberOf("inn")));
        Assert.False(index.FromData);
        Assert.True(index.RefOf(0).IsNone);
        Assert.Equal(-1, index.NumberOf(warehouse));
    }

    [Fact]
    public void An_index_of_no_entry_counts_as_the_datas()
    {
        var index = EntryIndex<BuildingEntry>.Own();

        Assert.Equal((0, true), (index.Count, index.FromData));
    }

    // Decision 507: a spawn takes the data's id, which the number gives back.
    [Fact]
    public void A_number_gives_back_the_datas_id_and_a_tests_own_index_has_none()
    {
        var index = EntryIndex<BuildingEntry>.Of(Data);

        Assert.Equal(Data.Id(Buildings.Warehouse), index.IdOf(index.NumberOf(Buildings.Warehouse)));
        var error = Assert.Throws<InvalidOperationException>(() => EntryIndex<BuildingEntry>.Own("hut").IdOf(0));
        Assert.StartsWith("A test's own index names no entry of the data", error.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentOutOfRangeException>(() => index.IdOf(index.Count));
    }

    [Fact]
    public void A_number_that_is_no_entrys_is_refused_saying_where_numbers_come_from()
    {
        var index = EntryIndex<BuildingEntry>.Own("hut");

        var error = Assert.Throws<ArgumentOutOfRangeException>(() => index.RefOf(-1));
        Assert.StartsWith(
            "An entry's number is 0 to 0: take it from NumberOf",
            error.Message,
            StringComparison.Ordinal
        );
        Assert.Throws<ArgumentOutOfRangeException>(() => index.RefOf(1));
    }

    // A test's own index stands for a section, whose keys are given and unique.
    [Fact]
    public void A_tests_own_index_refuses_a_key_missing_or_given_twice()
    {
        Assert.Throws<ArgumentNullException>(() => EntryIndex<BuildingEntry>.Own("hut", null!)); // !: what's tested
        var error = Assert.Throws<ArgumentException>(() => EntryIndex<BuildingEntry>.Own("hut", "inn", "hut"));
        Assert.StartsWith("`hut` is given twice", error.Message, StringComparison.Ordinal);
    }
}
