using Loum.Authoring;
using Loum.Core;
using Loum.Presentation;
using Loum.Presentation.Console;
using Loum.TestGame;
using Loum.Tests.Core;

namespace Loum.Tests.Presentation;

/// <summary>
/// Loum's own command in the console (decision 512): <c>unassign</c> is in Loum's catalogue, which Loum.Generators writes
/// from <see cref="Assigning"/>'s handler, with its refusals by name; a game's console takes it beside its own commands.
/// </summary>
public sealed class UnassignConsoleTests : IDisposable
{
    private readonly SimSession _session;
    private readonly CommandConsole _console = new();
    private readonly SimCommands _commands;

    public UnassignConsoleTests()
    {
        var load = GameData.Load(
            [("beasts.yaml", AssigningTests.Text)],
            Loum.TestGame.LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );
        var data = load.Data!; // !: the tests' data has no error
        var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<BeastEntry>("digger"), 2), threads: 1);
        sim.Add(static setup => new Digging(setup));
        _session = new SimSession(sim);
        _console.Context.Data = data;
        // #382: the two catalogues as a presenter gives them, which can't call CommandCatalogue.Combine.
        _commands = new SimCommands(
            [Loum.LoumCommands.Catalogue, Loum.TestGame.LoumCommands.Catalogue],
            _session,
            _console
        );
        _console.Add(_commands);
    }

    public void Dispose() => _session.Dispose();

    private string LastText => _console.Log.Last?.Text ?? "";

    private void Step()
    {
        _session.Step(1);
        _commands.Answer();
    }

    [Fact]
    public void Loums_catalogue_lists_unassign_its_unit_and_its_refusals()
    {
        var names = new List<string>();
        foreach (var command in Loum.LoumCommands.Catalogue.Commands)
            names.Add(command.Name);
        var unassign = Loum.LoumCommands.Catalogue.Commands[0];

        Assert.Equal(["unassign"], names);
        Assert.Equal("unit", unassign.Fields[0].Name);
        Assert.Equal(("NoSuchUnit", "NoJob"), (unassign.Reason(1), unassign.Reason(2)));
    }

    [Fact]
    public async Task Unassign_typed_ends_a_units_job_and_says_why_it_refuses_one()
    {
        var assigned = _console.Submit("assign_digger 1 2 0");
        Step();
        Assert.Equal(ConsoleStatus.Done, await assigned);

        var ran = _console.Submit("unassign 1");
        Step();
        Assert.Equal(ConsoleStatus.Done, await ran);
        var again = _console.Submit("unassign 1");
        Step();

        Assert.Equal(ConsoleStatus.Failed, await again);
        Assert.Equal("rejected: NoJob", LastText);
    }

    [Fact]
    public void A_combined_catalogue_lists_its_commands_by_name()
    {
        var combined = CommandCatalogue.Combine(Loum.LoumCommands.Catalogue, Loum.TestGame.LoumCommands.Catalogue);
        var names = new List<string>();
        foreach (var command in combined.Commands)
            names.Add(command.Name);

        Assert.Equal(["assign_digger", "assign_hauler", "finish_dig", "go_rest", "place_dug", "unassign"], names);
    }

    [Fact]
    public void Catalogues_naming_a_command_twice_are_refused()
    {
        var refused = Assert.Throws<ArgumentException>(() =>
            CommandCatalogue.Combine(Loum.LoumCommands.Catalogue, Loum.LoumCommands.Catalogue)
        );

        Assert.Contains("Two catalogues have a command `unassign`", refused.Message, StringComparison.Ordinal);
    }

    // #382: as a presenter gives them, refused by the argument it passed them as.
    [Fact]
    public void A_console_given_a_catalogue_twice_is_refused_naming_its_catalogues()
    {
        var refused = Assert.Throws<ArgumentException>(() =>
            new SimCommands([Loum.LoumCommands.Catalogue, Loum.LoumCommands.Catalogue], _session, _console)
        );

        Assert.Equal("catalogues", refused.ParamName);
        Assert.Contains("Two catalogues have a command `unassign`", refused.Message, StringComparison.Ordinal);
    }
}
