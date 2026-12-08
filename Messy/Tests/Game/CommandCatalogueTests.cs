using Loum.Core;
using Messy.Game;
using Messy.Game.Commands;

namespace Messy.Tests.Game;

/// <summary>
/// Messy's command catalogue (#226), as Loum.Generators writes it from its handlers: each command by its console
/// name, its fields in order, and its refusals by the names of the enum its record names.
/// </summary>
public sealed class CommandCatalogueTests
{
    // #280: these expect `place_building`, which the catalogue lists once a system handles PlaceBuilding: the Buildings
    // system (decision 507). Turned back on by removing their Skip once it does.
    private const string UntilBuildings = "Until the Buildings system handles PlaceBuilding (#280, decision 507).";

    [Fact(Skip = UntilBuildings)]
    public void Each_of_messys_commands_is_in_the_catalogue_with_its_fields()
    {
        var commands = new List<string>();
        foreach (var command in LoumCommands.Catalogue.Commands)
        {
            var fields = new List<string>();
            foreach (var field in command.Fields)
                fields.Add(field.Name);
            commands.Add($"{command.Name}({string.Join(", ", fields)})");
        }

        Assert.Equal(
            ["move_unit(unit, to)", "place_building(building, x, y)", "set_terrain(x, y, width, height, terrain)"],
            commands
        );
    }

    [Fact(Skip = UntilBuildings)]
    public void A_rejections_reason_is_named_by_its_commands_refusals()
    {
        var move = Info("move_unit");
        var terrain = Info("set_terrain");

        Assert.Equal(nameof(MoveRefusal.Unreachable), move.Reason((int)MoveRefusal.Unreachable));
        Assert.Equal(nameof(MoveRefusal.NotMobile), move.Reason((int)MoveRefusal.NotMobile));
        Assert.Equal(nameof(TerrainRefusal.NoSuchTerrain), terrain.Reason((int)TerrainRefusal.NoSuchTerrain));
        Assert.Null(terrain.Reason(99));
        Assert.Equal(nameof(PlaceRefusal.Blocked), Info("place_building").Reason((int)PlaceRefusal.Blocked));
    }

    private static CommandInfo Info(string name)
    {
        foreach (var command in LoumCommands.Catalogue.Commands)
        {
            if (command.Name == name)
                return command;
        }

        throw new InvalidOperationException($"no command {name}");
    }
}
