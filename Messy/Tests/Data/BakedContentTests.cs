using System.Reflection;
using Loum.Authoring;
using Messy.Content;

namespace Messy.Tests.Data;

/// <summary>
/// Our content as the build bakes it into Messy.Content (decisions 115, 118 and 119): the same
/// data the YAML loads, line for line of the canonical dump, and a handle for each entry
/// (decisions 117, 129 and 130).
/// </summary>
public sealed class BakedContentTests
{
    [Fact]
    public void The_baked_content_is_the_YAML_content()
    {
        Assert.Equal(GameDataFileTests.Data.Dump(), BakedContent.Data.Dump());
    }

    [Fact]
    public void Every_handle_names_an_entry_of_the_YAML_load_and_of_the_baked_content()
    {
        var handles = typeof(BakedContent)
            .Assembly.GetTypes()
            .AsValueEnumerable()
            .SelectMany(static type => type.GetProperties(BindingFlags.Public | BindingFlags.Static))
            .Where(static property =>
                property.PropertyType.IsGenericType
                && property.PropertyType.GetGenericTypeDefinition() == typeof(EntryKey<>)
            )
            .ToList();
        var id = typeof(GameData).GetMethod(nameof(GameData.Id))!; // !: GameData has it
        var find = typeof(GameData).GetMethod(nameof(GameData.Find))!; // !: GameData has it

        Assert.Contains(
            handles,
            static property => property.DeclaringType == typeof(Factions) && property.Name == nameof(Factions.Goblin)
        );
        foreach (var handle in handles)
        {
            var section = handle.PropertyType.GetGenericArguments();
            var key = handle.GetValue(null);
            var name = (string)handle.PropertyType.GetProperty("Key")!.GetValue(key)!; // !: EntryKey's own
            foreach (var data in (GameData[])[GameDataFileTests.Data, BakedContent.Data])
            {
                Assert.Same(
                    find.MakeGenericMethod(section).Invoke(data, [name]),
                    id.MakeGenericMethod(section).Invoke(data, [key])
                );
            }
        }
    }
}
