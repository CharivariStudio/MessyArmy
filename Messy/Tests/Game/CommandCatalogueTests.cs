using Loum.Core;
using Messy.Game;
using Messy.Game.Commands;
using GameCommands = Messy.Game.LoumCommands; // the game's catalogue, not this assembly's own

namespace Messy.Tests.Game;

/// <summary>
/// Messy's command catalogue (#226), as Loum.Generators writes it from its handlers: each command by its console
/// name, its fields in order, and its refusals by the names of the enum its record names.
/// </summary>
public sealed class CommandCatalogueTests
{
    [Fact]
    public void Each_of_messys_commands_is_in_the_catalogue_with_its_fields()
    {
        var commands = Commands();

        Assert.Contains("move_unit(unit, to)", commands);
        Assert.Contains("set_terrain(x, y, width, height, terrain)", commands);
    }

    [Fact]
    public void A_rejections_reason_is_named_by_its_commands_refusals()
    {
        var move = Info("move_unit");
        var terrain = Info("set_terrain");

        Assert.Equal(nameof(MoveRefusal.Unreachable), move.Reason((int)MoveRefusal.Unreachable));
        Assert.Equal(nameof(MoveRefusal.NotMobile), move.Reason((int)MoveRefusal.NotMobile));
        Assert.Equal(nameof(TerrainRefusal.NoSuchTerrain), terrain.Reason((int)TerrainRefusal.NoSuchTerrain));
        Assert.Null(terrain.Reason(99));
    }

    [Fact]
    public void The_building_commands_are_in_the_catalogue_with_their_fields_and_refusals()
    {
        Assert.Equal(
            [
                "assign_builder(unit, site)",
                "move_unit(unit, to)",
                "place_building(building, x, y)",
                "remove_building(building)",
                "set_terrain(x, y, width, height, terrain)",
            ],
            Commands()
        );
        Assert.Equal(
            nameof(BuilderRefusal.NotABuilder),
            Info("assign_builder").Reason((int)BuilderRefusal.NotABuilder)
        );
        Assert.Equal(nameof(PlaceRefusal.Blocked), Info("place_building").Reason((int)PlaceRefusal.Blocked));
        Assert.Equal(
            nameof(RemoveRefusal.NoSuchBuilding),
            Info("remove_building").Reason((int)RemoveRefusal.NoSuchBuilding)
        );
    }

    // Each command as `name(field, ...)`, in the catalogue's order.
    private static List<string> Commands()
    {
        var commands = new List<string>();
        foreach (var command in GameCommands.Catalogue.Commands)
        {
            var fields = new List<string>();
            foreach (var field in command.Fields)
                fields.Add(field.Name);
            commands.Add($"{command.Name}({string.Join(", ", fields)})");
        }
        return commands;
    }

    private static CommandInfo Info(string name)
    {
        foreach (var command in GameCommands.Catalogue.Commands)
        {
            if (command.Name == name)
                return command;
        }

        throw new InvalidOperationException($"no command {name}");
    }
}
