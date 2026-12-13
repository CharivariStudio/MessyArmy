using System.Globalization;
using Loum.Authoring;
using Loum.Core;
using Loum.Presentation.Console;
using Loum.Tests.Authoring;
using Loum.Tests.Core;
using Loum.Tests.Support;

namespace Loum.Tests.Presentation;

/// <summary>
/// The console (#225), on command classes Loum.Presentation.Generators writes here: a line typed runs its command with
/// its arguments read typed, every way a line can fail says why, commands that answer later answer in the log, and
/// help, completion, hints and history work from the commands' own descriptions.
/// </summary>
public sealed partial class ConsoleTests
{
    private const string Data = """
        sim: { ticks_per_second: 20 }
        families:
          look_schema: { color: color }
          types:
            brute: { look: { color: "#102030" }, traits: {} }
        factions:
          look_schema: { color: color }
          types:
            orc: { look: { color: "#8C3C3C" }, is: brute, traits: {} }
        units:
          types:
            walker: { is: orc, traits: {} }
            runner: { is: orc, traits: {} }
        """;

    private static readonly GameData Loaded = TestSims.Load(Data);

    private readonly CommandConsole _console = new();
    private readonly Camera _camera = new();

    public ConsoleTests() => _console.Add(_camera);

    private string LastText => _console.Log.Last?.Text ?? "";

    private ConsoleStatus LastStatus => _console.Log.Last?.Status ?? ConsoleStatus.Done;

    /// <summary>A command's place among its object's.</summary>
    internal static int Index(IConsoleCommands commands, string name)
    {
        var infos = commands.Commands;
        for (var i = 0; i < infos.Length; i++)
        {
            if (infos[i].Name == name)
                return i;
        }

        throw new InvalidOperationException($"no command {name}");
    }

    /// <summary>Whether a run ended then and there, as a command that says nothing does.</summary>
    internal static bool Done(ValueTask<ConsoleResult> run) => run.IsCompletedSuccessfully;

    // An array of its arguments, for an expected value (CA1861 refuses an array written in a call).
    private static T[] Of<T>(params T[] items) => items;

    private static string[] Names(IConsoleCommands commands)
    {
        var names = new List<string>();
        foreach (var info in commands.Commands)
            names.Add(info.Name);
        return [.. names];
    }

    [Fact]
    public async Task A_command_runs_with_its_parsed_arguments()
    {
        var status = await _console.Submit("camera.goto 40 -3");

        Assert.Equal(ConsoleStatus.Done, status);
        Assert.Equal((40, -3), _camera.CentredOn);
    }

    [Fact]
    public async Task The_line_typed_is_logged_then_its_answer()
    {
        await _console.Submit("camera.goto 1 2");

        var entries = new List<ConsoleEntry>();
        _console.Log.CopyTo(entries);
        Assert.Equal(
            Of((ConsoleEntryKind.Input, "camera.goto 1 2"), (ConsoleEntryKind.Output, "done")),
            entries.AsValueEnumerable().Select(entry => (entry.Kind, entry.Text)).ToArray()
        );
    }

    [Fact]
    public async Task A_string_returned_is_a_success_saying_it()
    {
        var status = await _console.Submit("camera.say hello");

        Assert.Equal(ConsoleStatus.Done, status);
        Assert.Equal("hello", LastText);
    }

    [Fact]
    public async Task An_optional_argument_left_out_takes_its_default_and_one_typed_is_read()
    {
        await _console.Submit("camera.zoom");
        Assert.Equal(1.5f, _camera.Zoomed);

        await _console.Submit("camera.say hello true");
        Assert.Equal("HELLO", LastText);
    }

    [Fact]
    public async Task A_number_takes_a_point_for_decimals_whatever_the_culture()
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        try
        {
            await _console.Submit("camera.zoom 2.5");
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }

        Assert.Equal(2.5f, _camera.Zoomed);
    }

    [Fact]
    public async Task A_failed_result_is_logged_failed_with_its_text()
    {
        var status = await _console.Submit("camera.zoom -1");

        Assert.Equal(ConsoleStatus.Failed, status);
        Assert.Equal((ConsoleStatus.Failed, "the zoom is above 0"), (LastStatus, LastText));
    }

    [Fact]
    public async Task A_warning_is_logged_as_one()
    {
        var status = await _console.Submit("camera.zoom 9");

        Assert.Equal(ConsoleStatus.Warning, status);
        Assert.Equal("zoomed far out", LastText);
    }

    [Fact]
    public async Task What_a_command_throws_is_its_failure()
    {
        var status = await _console.Submit("camera.broken");

        Assert.Equal(ConsoleStatus.Failed, status);
        Assert.Contains("the camera is broken", LastText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_argument_its_parser_refuses_fails_naming_its_parameter_and_the_command_never_runs()
    {
        var status = await _console.Submit("camera.goto 4 north");

        Assert.Equal(ConsoleStatus.Failed, status);
        Assert.Equal("y: 'north' isn't a whole number", LastText);
        Assert.Null(_camera.CentredOn);
    }

    [Theory]
    [InlineData("camera.goto 4")]
    [InlineData("camera.goto 4 5 6")]
    public async Task A_wrong_count_of_arguments_says_how_the_command_is_typed(string line)
    {
        var status = await _console.Submit(line);

        Assert.Equal(ConsoleStatus.Failed, status);
        Assert.Equal("camera.goto takes camera.goto <x: int> <y: int>", LastText);
    }

    [Fact]
    public async Task An_unknown_command_a_typo_away_names_the_nearest()
    {
        await _console.Submit("camera.zom 2");

        Assert.Equal("unknown command camera.zom, did you mean camera.zoom?", LastText);
    }

    [Fact]
    public async Task An_unknown_command_far_from_any_points_to_help()
    {
        var status = await _console.Submit("teleport 4");

        Assert.Equal(ConsoleStatus.Failed, status);
        Assert.Equal("unknown command teleport: help lists them", LastText);
    }

    [Fact]
    public async Task A_quoted_argument_keeps_its_spaces_and_an_open_quote_runs_to_the_end()
    {
        await _console.Submit("camera.say \"hello there\"");
        Assert.Equal("hello there", LastText);

        await _console.Submit("camera.say \"good bye");
        Assert.Equal("good bye", LastText);
    }

    [Fact]
    public async Task A_blank_line_runs_nothing_and_logs_nothing()
    {
        var status = await _console.Submit("   ");

        Assert.Equal(ConsoleStatus.Done, status);
        Assert.Equal(0, _console.Log.Count);
    }

    [Fact]
    public async Task A_command_that_answers_later_is_pending_until_it_does()
    {
        var waits = new Waits();
        _console.Add(waits);

        var run = _console.Submit("wait");
        Assert.False(run.IsCompleted);
        Assert.True(_console.Log.Last?.Pending);
        var version = _console.Log.Version;

        waits.Answer.SetResult(ConsoleResult.Failed("rejected: Unreachable"));
        Assert.Equal(ConsoleStatus.Failed, await run);
        Assert.False(_console.Log.Last?.Pending);
        Assert.Equal("rejected: Unreachable", LastText);
        Assert.True(_console.Log.Version > version);
    }

    [Fact]
    public async Task A_task_of_nothing_and_a_wait_for_text_answer_when_they_end()
    {
        var waits = new Waits();
        _console.Add(waits);

        var plain = _console.Submit("wait.plain");
        var text = _console.Submit("wait.text");
        waits.Plain.SetResult();

        Assert.Equal(ConsoleStatus.Done, await plain);
        Assert.Equal(ConsoleStatus.Done, await text);
        var entries = new List<ConsoleEntry>();
        _console.Log.CopyTo(entries);
        Assert.Equal(Of("done", "waited"), Of(entries[1].Text, entries[3].Text));
    }

    [Fact]
    public async Task A_command_that_throws_while_waiting_fails_then()
    {
        var waits = new Waits();
        _console.Add(waits);

        var run = _console.Submit("wait");
        waits.Answer.SetException(new InvalidOperationException("the sim stopped"));

        Assert.Equal(ConsoleStatus.Failed, await run);
        Assert.Contains("the sim stopped", LastText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_dev_builds_failure_names_the_exception_and_its_methods_but_no_file()
    {
        await _console.Submit("camera.broken");

#if LOUM_NAMES
        Assert.StartsWith("InvalidOperationException: the camera is broken\n", LastText, StringComparison.Ordinal);
        Assert.Contains("Broken", LastText, StringComparison.Ordinal);
        Assert.DoesNotContain(".cs:line", LastText, StringComparison.Ordinal);
#else
        Assert.Equal("the camera is broken", LastText);
#endif
    }

    [Fact]
    public async Task A_dev_builds_failure_says_each_inner_exception_of_the_chain()
    {
        _console.Add(new Waits());

        await _console.Submit("nested");

#if LOUM_NAMES
        Assert.Contains(
            "TypeInitializationException: The type initializer for 'Broken' threw an exception.",
            LastText,
            StringComparison.Ordinal
        );
        Assert.Contains("\n---> InvalidOperationException: the inner cause\n", LastText, StringComparison.Ordinal);
#else
        Assert.StartsWith("The type initializer for 'Broken' threw", LastText, StringComparison.Ordinal);
#endif
    }

    [Fact]
    public async Task A_removed_objects_commands_are_gone_and_removing_it_again_is_nothing()
    {
        _console.Remove(_camera);
        _console.Remove(_camera);

        Assert.Equal(ConsoleStatus.Failed, await _console.Submit("camera.goto 1 1"));
        Assert.Null(_camera.CentredOn);
    }

    [Fact]
    public async Task Removing_an_object_leaves_another_objects_command_of_the_same_name()
    {
        var other = new Camera();
        _console.Remove(other);

        await _console.Submit("camera.goto 1 1");
        Assert.Equal((1, 1), _camera.CentredOn);
    }

    [Fact]
    public async Task A_name_another_object_holds_is_refused_and_nothing_of_the_refused_one_is_added()
    {
        // Partly's first command, a.fresh, is free; its second, camera.goto, is the camera's.
        var error = Assert.Throws<InvalidOperationException>(() => _console.Add(new Partly()));

        Assert.Contains("camera.goto is Camera's already", error.Message, StringComparison.Ordinal);
        Assert.Equal(ConsoleStatus.Failed, await _console.Submit("a.fresh"));
        await _console.Submit("commands");
        Assert.DoesNotContain("a.fresh", LastText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_parser_that_throws_fails_its_line_and_offers_no_completion_or_hint()
    {
        _console.Context.Parsers.Add(new ThrowingParser());
        _console.Add(new Pointer());

        Assert.Equal(ConsoleStatus.Failed, await _console.Submit("point 1,2"));
        Assert.Contains("the parser broke", LastText, StringComparison.Ordinal);
        Assert.Empty(_console.Complete("point o", 7).Items);
        Assert.Null(_console.Hint("point ", 6));
    }

    [Fact]
    public async Task A_pending_line_is_replaced_by_its_answer_and_an_answer_after_clear_adds_nothing()
    {
        var waits = new Waits();
        _console.Add(waits);

        var run = _console.Submit("wait");
        var pending = _console.Log.Last;
        await _console.Submit("clear");
        waits.Answer.SetResult(ConsoleResult.Done("late"));

        Assert.Equal(ConsoleStatus.Done, await run);
        Assert.Equal(0, _console.Log.Count);
        Assert.True(pending?.Pending);
        Assert.Equal("…", pending?.Text);
    }

    [Fact]
    public void A_quoted_word_is_completed_whole_with_the_caret_on_either_quote()
    {
        // camera.say hi "t" : loud's quoted word, its opening quote at 14 (true and false offered), the caret after
        // its closing one at 17 (true).
        Assert.Equal((14, 3, 2), Word(_console.Complete("camera.say hi \"t\"", 14)));
        Assert.Equal((14, 3, 1), Word(_console.Complete("camera.say hi \"t\"", 17)));
        Assert.Equal(0, _console.Hint("camera.say \"t\"", 14)?.Parameter);

        // camera.say hi "t : an open quote's word, the caret at its end.
        var open = _console.Complete("camera.say hi \"t", 16);
        Assert.Equal((14, 2), (open.Start, open.Length));
        Assert.Equal(Of("true"), open.Items);
    }

    private static (int Start, int Length, int Count) Word(ConsoleCompletions completions) =>
        (completions.Start, completions.Length, completions.Items.Count);

    [Fact]
    public void An_object_added_twice_is_refused()
    {
        var error = Assert.Throws<InvalidOperationException>(() => _console.Add(_camera));

        Assert.Contains("already in the console", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_command_named_as_one_of_the_consoles_own_is_refused()
    {
        var error = Assert.Throws<InvalidOperationException>(() => _console.Add(new Helpful()));

        Assert.Contains("help is the console's own", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_parameter_of_the_games_type_is_refused_until_its_parser_is_added()
    {
        var error = Assert.Throws<InvalidOperationException>(() => _console.Add(new Pointer()));
        Assert.Contains("parameter at has no parser", error.Message, StringComparison.Ordinal);

        _console.Context.Parsers.Add(new PointParser());
        _console.Add(new Pointer());
    }

    [Fact]
    public async Task The_games_parser_reads_its_type_and_completes_it()
    {
        _console.Context.Parsers.Add(new PointParser());
        _console.Add(new Pointer());

        await _console.Submit("point 3,4");
        Assert.Equal("(3, 4)", LastText);
        Assert.Equal(Of("origin"), _console.Complete("point o", 7).Items);
        Assert.Equal("point <at: point>", _console.Hint("point ", 6)?.Signature);
    }

    [Fact]
    public void A_completion_with_a_space_is_quoted_as_one_word()
    {
        _console.Context.Parsers.Add(new PointParser());
        _console.Add(new Pointer());

        Assert.Equal(Of("\"far away\""), _console.Complete("point \"far a", 12).Items);
    }

    [Fact]
    public void Each_of_loums_parsers_names_its_type_and_a_number_completes_to_nothing()
    {
        _console.Add(new Counts());
        _console.Add(new Waits());

        Assert.Equal("camera.count <count: long>", _console.Hint("camera.count", 0)?.Signature);
        Assert.Equal("camera.half <value: double>", _console.Hint("camera.half", 0)?.Signature);
        Assert.Equal("pick <unit: UnitEntry> <who: unit>", _console.Hint("pick", 0)?.Signature);
        Assert.Equal("turn <facing: Facing>", _console.Hint("turn", 0)?.Signature);
        Assert.Empty(_console.Complete("camera.count 1", 14).Items);
        Assert.Empty(_console.Complete("camera.half 1", 13).Items);
        Assert.Empty(_console.Complete("camera.zoom 1", 13).Items);
        Assert.Empty(_console.Complete("camera.goto 1", 13).Items);
        Assert.Empty(_console.Complete("camera.say h", 12).Items);
        Assert.Empty(_console.Complete("pick walker 1", 13).Items);
    }

    [Fact]
    public async Task An_enum_is_read_by_its_members_name_in_any_case()
    {
        _console.Add(new Waits());

        await _console.Submit("turn wEST");
        Assert.Equal("West", LastText);

        Assert.Equal(ConsoleStatus.Failed, await _console.Submit("turn up"));
        Assert.Equal("facing: 'up' isn't one of North, East, South, West", LastText);
    }

    [Fact]
    public async Task An_entry_is_read_by_its_key_from_the_data()
    {
        _console.Add(new Waits());
        _console.Context.Data = Loaded;

        await _console.Submit("pick runner 7");
        Assert.Equal("runner 7", LastText);

        await _console.Submit("pick flyer 7");
        Assert.Equal("unit: no UnitEntry is keyed 'flyer'", LastText);
    }

    [Fact]
    public async Task An_entry_before_the_data_is_loaded_says_so()
    {
        _console.Add(new Waits());

        await _console.Submit("pick runner 7");

        Assert.Equal("unit: the game's data isn't loaded yet", LastText);
    }

    [Fact]
    public async Task A_unit_is_its_id_from_1_or_the_selected_one_when_the_parser_knows_it()
    {
        _console.Add(new Waits());
        _console.Context.Data = Loaded;

        Assert.Equal(ConsoleStatus.Failed, await _console.Submit("pick walker 0"));
        Assert.Equal("who: '0' isn't a unit's id (from 1)", LastText);
        Assert.Equal(ConsoleStatus.Failed, await _console.Submit("pick walker selected"));

        SimId? selected = null;
        _console.Context.Parsers.Add(new SimIdParser(() => selected));
        await _console.Submit("pick walker selected");
        Assert.Equal("who: no unit is selected", LastText);

        selected = new SimId(12);
        await _console.Submit("pick walker SELECTED");
        Assert.Equal("walker 12", LastText);
        await _console.Submit("pick walker x");
        Assert.Equal("who: 'x' isn't a unit's id (from 1) or selected", LastText);
    }

    [Fact]
    public async Task Help_lists_every_command_in_order_with_its_summary()
    {
        await _console.Submit("help");

        var lines = LastText.Split('\n');
        Assert.Equal(
            Of(
                "camera.broken — Breaks.",
                "camera.goto — Centres the camera on a tile, Camera's own.",
                "camera.say",
                "camera.zoom — Sets the zoom.",
                "clear — Clears the log.",
                "commands — Lists the commands' names.",
                "help — Lists the commands, or says how one is typed: help <command>."
            ),
            lines[1..]
        );
    }

    [Fact]
    public async Task Help_on_a_command_says_how_it_is_typed_and_what_each_parameter_is()
    {
        await _console.Submit("help camera.goto");

        Assert.Equal(
            "camera.goto <x: int> <y: int>\n  Centres the camera on a tile, Camera's own.\n  x: The tile's column, x.",
            LastText
        );
    }

    [Fact]
    public async Task Help_on_the_consoles_own_command_or_an_unknown_one_says_so()
    {
        await _console.Submit("help clear");
        Assert.Equal("Clears the log.", LastText);

        await _console.Submit("help nothing");
        Assert.Equal("unknown command nothing: help lists them", LastText);
    }

    [Fact]
    public async Task Commands_lists_the_names_and_clear_empties_the_log()
    {
        await _console.Submit("commands");
        Assert.Equal("camera.broken, camera.goto, camera.say, camera.zoom, clear, commands, help", LastText);

        await _console.Submit("clear");
        Assert.Equal(0, _console.Log.Count);
        Assert.Null(_console.Log.Last);
    }

    [Fact]
    public void A_dev_only_command_is_there_in_a_dev_build()
    {
#if LOUM_NAMES
        Assert.Equal(Of("camera.free", "camera.cheat"), Names(new Cheats()));
#else
        Assert.Equal(Of("camera.free"), Names(new Cheats()));
#endif
    }

    [Fact]
    public void A_name_is_completed_from_the_commands_and_the_consoles_own()
    {
        var completions = _console.Complete("camera.z", 8);

        Assert.Equal((0, 8), (completions.Start, completions.Length));
        Assert.Equal(Of("camera.zoom"), completions.Items);
        Assert.Equal(Of("commands"), _console.Complete("co", 2).Items);
    }

    [Fact]
    public void An_argument_is_completed_by_its_parameters_parser()
    {
        _console.Add(new Waits());
        _console.Context.Data = Loaded;

        Assert.Equal(Of("true"), _console.Complete("camera.say hi t", 15).Items);
        Assert.Equal(Of("South"), _console.Complete("turn s", 6).Items);
        Assert.Equal(Of("walker"), _console.Complete("pick w", 6).Items);
        Assert.Equal(Of("camera.goto"), _console.Complete("help camera.g", 13).Items);
    }

    [Fact]
    public void A_new_word_after_a_space_is_completed_from_nothing()
    {
        _console.Add(new Waits());

        var completions = _console.Complete("turn ", 5);

        Assert.Equal((5, 0), (completions.Start, completions.Length));
        Assert.Equal(Of("North", "East", "South", "West"), completions.Items);
    }

    [Fact]
    public void Nothing_completes_past_the_last_parameter_or_after_an_unknown_command()
    {
        Assert.Empty(_console.Complete("camera.zoom 2 3", 15).Items);
        Assert.Empty(_console.Complete("teleport x", 10).Items);
        Assert.Empty(_console.Complete("camera.goto 1", 13).Items);
    }

    [Fact]
    public void The_hint_names_the_command_and_the_parameter_at_the_caret()
    {
        var hint = _console.Hint("camera.goto 4 5", 14);

        Assert.Equal("camera.goto <x: int> <y: int>", hint?.Signature);
        Assert.Equal(1, hint?.Parameter);
        Assert.Equal(-1, _console.Hint("camera.goto 4 5", 3)?.Parameter);
        Assert.Null(_console.Hint("teleport 4", 10));
        Assert.Null(_console.Hint("", 0));
    }

    [Fact]
    public void A_caret_outside_the_line_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _console.Complete("help", 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => _console.Hint("help", -1));
    }

    [Fact]
    public void A_signature_brackets_an_optional_parameter()
    {
        Assert.Equal("camera.say <text: text> [loud: bool]", _console.Hint("camera.say", 0)?.Signature);
    }

    [Fact]
    public async Task The_history_browses_back_and_forth_keeping_a_line_typed_twice_once()
    {
        await _console.Submit("camera.goto 1 1");
        await _console.Submit("camera.zoom 2");
        await _console.Submit("camera.zoom 2");
        await _console.Submit(" ");

        var history = _console.History;
        Assert.Equal(2, history.Count);
        Assert.Equal("camera.zoom 2", history.Previous());
        Assert.Equal("camera.goto 1 1", history.Previous());
        Assert.Null(history.Previous());
        Assert.Equal("camera.zoom 2", history.Next());
        Assert.Equal("", history.Next());
        Assert.Null(history.Next());
    }

    [Fact]
    public async Task The_history_keeps_its_last_lines_only()
    {
        for (var i = 0; i < ConsoleHistory.Capacity + 3; i++)
            await _console.Submit($"camera.goto {i} 0");

        Assert.Equal(ConsoleHistory.Capacity, _console.History.Count);
        string? oldest = null;
        while (_console.History.Previous() is { } line)
            oldest = line;
        Assert.Equal("camera.goto 3 0", oldest);
    }

    [Fact]
    public void The_log_keeps_its_last_lines_and_says_what_is_written_to_it()
    {
        for (var i = 0; i < ConsoleLog.Capacity + 1; i++)
            _console.Write($"line {i}", ConsoleStatus.Warning);

        var entries = new List<ConsoleEntry>();
        var version = _console.Log.CopyTo(entries);
        Assert.Equal(ConsoleLog.Capacity, entries.Count);
        Assert.Equal("line 1", entries[0].Text);
        Assert.Equal((ConsoleStatus.Warning, ConsoleEntryKind.Output), (entries[^1].Status, entries[^1].Kind));
        Assert.Equal(ConsoleLog.Capacity + 1, version);
    }

    [Fact]
    public void A_result_from_a_string_is_a_success()
    {
        ConsoleResult result = "said";

        Assert.Equal(ConsoleResult.Done("said"), result);
        Assert.Equal(result, ConsoleResult.FromString("said"));
        Assert.Equal(new ConsoleResult(ConsoleStatus.Done, null), ConsoleResult.Done());
    }

    [Fact]
    public void Arguments_the_console_never_made_are_none()
    {
        var none = default(ConsoleArguments);

        Assert.Equal(0, none.Count);
        Assert.Equal(7, none.Get(0, 7));
        Assert.Throws<ArgumentOutOfRangeException>(() => none.Get<int>(0));
    }

    [Fact]
    public void An_argument_past_those_typed_is_out_of_range()
    {
        var info = ((IConsoleCommands)_camera).Commands[Index(_camera, "camera.goto")];
        var arguments = new ConsoleArguments("camera.goto 1", [0..11, 12..13], info, _console.Context);

        Assert.Equal(1, arguments.Count);
        Assert.Throws<ArgumentOutOfRangeException>(() => arguments.Get<int>(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => arguments.Get<int>(-1));
    }

    [Fact]
    public void An_argument_read_as_another_type_than_its_parameters_is_refused()
    {
        var info = ((IConsoleCommands)_camera).Commands[Index(_camera, "camera.goto")];
        var arguments = new ConsoleArguments("camera.goto 1 2", [0..11, 12..13, 14..15], info, _console.Context);

        var error = Assert.Throws<InvalidOperationException>(() => arguments.Get<string>(0));

        Assert.Contains("isn't a String", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_command_out_of_range_is_refused()
    {
        var info = ((IConsoleCommands)_camera).Commands[0];
        var arguments = new ConsoleArguments("camera.goto", [0..11], info, _console.Context);

        Assert.Throws<ArgumentOutOfRangeException>(() => Done(((IConsoleCommands)_camera).Run(99, arguments)));
    }

    [Theory]
    [InlineData("a b", new[] { "a", "b" })]
    [InlineData("  a\t\"b c\"  d ", new[] { "a", "b c", "d" })]
    [InlineData("\"\"", new[] { "" })]
    [InlineData("", new string[0])]
    public void A_line_splits_into_its_words(string line, string[] words)
    {
        var ranges = new List<Range>();
        CommandConsole.Split(line, ranges);

        Assert.Equal(words, ranges.AsValueEnumerable().Select(range => line[range]).ToArray());
    }

    [Theory]
    [InlineData("long", "camera.count 9000000000", "9000000000")]
    [InlineData("double", "camera.half 5", "2.5")]
    [InlineData("bool off", "camera.say hi off", "hi")]
    public async Task Each_of_loums_parsers_reads_its_type(string what, string line, string said)
    {
        _console.Add(new Counts());

        Assert.Equal(ConsoleStatus.Done, await _console.Submit(line));
        Assert.True(said == LastText, what);
    }

    [Theory]
    [InlineData("camera.count x", "count: 'x' isn't a whole number")]
    [InlineData("camera.half NaN", "value: 'NaN' isn't a number (a point for decimals: 2.5)")]
    [InlineData("camera.zoom x", "zoom: 'x' isn't a number (a point for decimals: 2.5)")]
    [InlineData("camera.say hi maybe", "loud: 'maybe' isn't true or false")]
    public async Task Each_of_loums_parsers_says_why_it_refuses(string line, string said)
    {
        _console.Add(new Counts());

        Assert.Equal(ConsoleStatus.Failed, await _console.Submit(line));
        Assert.Equal(said, LastText);
    }

    /// <summary>The camera's commands, for the tests.</summary>
    internal sealed partial class Camera
    {
        public (int X, int Y)? CentredOn { get; private set; }

        public float Zoomed { get; private set; } = 1;

        /// <summary>Centres the camera on a tile, <see cref="Camera"/>'s own.</summary>
        /// <param name="x">The tile's column, <paramref name="x"/>.</param>
        [ConsoleCommand("camera.goto")]
        public void GoTo(int x, int y) => CentredOn = (x, y);

        /// <summary>Sets the zoom.</summary>
        [ConsoleCommand("camera.zoom")]
        public ConsoleResult Zoom(float zoom = 1.5f)
        {
            if (zoom <= 0)
                return ConsoleResult.Failed("the zoom is above 0");
            Zoomed = zoom;
            return zoom > 8 ? ConsoleResult.Warning("zoomed far out") : ConsoleResult.Done();
        }

        [ConsoleCommand("camera.say")]
        public static string Say(string text, bool loud = false) => loud ? text.ToUpperInvariant() : text;

        /// <summary>Breaks.</summary>
        [ConsoleCommand("camera.broken")]
        public static void Broken() => throw new InvalidOperationException("the camera is broken");
    }

    /// <summary>A dev-only command beside one that isn't.</summary>
    internal sealed partial class Cheats
    {
        [ConsoleCommand("camera.cheat", DevOnly = true)]
        public static string Cheat() => "cheated";

        [ConsoleCommand("camera.free")]
        public static string Free() => "free";
    }

    /// <summary>Commands that answer later, and the parameters with their own parsers.</summary>
    internal sealed partial class Waits
    {
        public TaskCompletionSource<ConsoleResult> Answer { get; } = new();

        public TaskCompletionSource Plain { get; } = new();

        [ConsoleCommand("wait")]
        public ValueTask<ConsoleResult> Wait() => new(Answer.Task);

        [ConsoleCommand("wait.plain")]
        public Task WaitPlain() => Plain.Task;

        [ConsoleCommand("wait.text")]
        public async ValueTask<string> WaitText()
        {
            await Plain.Task;
            return "waited";
        }

        [ConsoleCommand("nested")]
        public static void Nested() =>
            throw new TypeInitializationException("Broken", new InvalidOperationException("the inner cause"));

        [ConsoleCommand("turn")]
        public static string Turn(Facing facing) => facing.ToString();

        [ConsoleCommand("pick")]
        public static string Pick(Ref<UnitEntry> unit, SimId who) =>
            $"{Loaded.Key(Loaded.IdOf(unit))} {who.Value.ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>The other types Loum reads.</summary>
    internal sealed partial class Counts
    {
        [ConsoleCommand("camera.count")]
        public static string Count(long count) => count.ToString(CultureInfo.InvariantCulture);

        [ConsoleCommand("camera.half")]
        public static string Half(double value) => (value / 2).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Commands written by hand, one named as the console's own: the generator refuses that name (LOUM1512), so only
    /// an object it didn't write reaches the console's own check.
    /// </summary>
    internal sealed class Helpful : IConsoleCommands
    {
        private static readonly ConsoleCommandInfo[] Infos = [new("help", "", [])];

        public ReadOnlySpan<ConsoleCommandInfo> Commands => Infos;

        public ValueTask<ConsoleResult> Run(int command, ConsoleArguments arguments) => new(ConsoleResult.Done());
    }

    /// <summary>A new command, then one the camera holds.</summary>
    internal sealed partial class Partly
    {
        [ConsoleCommand("a.fresh")]
        public static void Fresh() { }

        [ConsoleCommand("camera.goto")]
        public static void GoTo() { }
    }

    /// <summary>A game's parser that throws whatever it's asked.</summary>
    [ConsoleParser(typeof(Point))]
    internal sealed class ThrowingParser : IConsoleParser<Point>
    {
        public string TypeName => throw new InvalidOperationException("the parser broke");

        public bool TryParse(ReadOnlySpan<char> text, ConsoleContext context, out Point value, out string? problem) =>
            throw new InvalidOperationException("the parser broke");

        public void Complete(ReadOnlySpan<char> start, ConsoleContext context, List<string> into) =>
            throw new InvalidOperationException("the parser broke");
    }

    /// <summary>A command taking a type of the game's.</summary>
    internal sealed partial class Pointer
    {
        [ConsoleCommand("point")]
        public static string Point(Point at) => $"({at.X}, {at.Y})";
    }

    internal enum Facing
    {
        North,
        East,
        South,
        West,
    }

    internal readonly record struct Point(int X, int Y);

    /// <summary>Reads <c>3,4</c>; completes <c>origin</c>, which it reads too.</summary>
    [ConsoleParser(typeof(Point))]
    internal sealed class PointParser : IConsoleParser<Point>
    {
        public string TypeName => "point";

        public bool TryParse(ReadOnlySpan<char> text, ConsoleContext context, out Point value, out string? problem)
        {
            value = default;
            problem = null;
            if (text.SequenceEqual("origin"))
                return true;
            var comma = text.IndexOf(',');
            if (
                comma > 0
                && int.TryParse(text[..comma], CultureInfo.InvariantCulture, out var x)
                && int.TryParse(text[(comma + 1)..], CultureInfo.InvariantCulture, out var y)
            )
            {
                value = new Point(x, y);
                return true;
            }

            problem = $"'{text}' isn't x,y";
            return false;
        }

        public void Complete(ReadOnlySpan<char> start, ConsoleContext context, List<string> into)
        {
            Completions.AddStarting(into, start, "origin");
            Completions.AddStarting(into, start, "far away");
        }
    }
}

/// <summary>A command that says nothing runs without allocating, nor does a console sitting idle (#225).</summary>
[Collection(AllocationGuardCollection.Name)]
public sealed class ConsoleAllocationTests
{
    [Fact]
    public void A_command_that_says_nothing_runs_without_allocating()
    {
        var console = new CommandConsole();
        var camera = new ConsoleTests.Camera();
        IConsoleCommands commands = camera;
        var goTo = ConsoleTests.Index(commands, "camera.goto");
        var arguments = new ConsoleArguments(
            "camera.goto 1 2",
            [0..11, 12..13, 14..15],
            commands.Commands[goTo],
            console.Context
        );

        AllocationGuard.AssertNone(() => Assert.True(ConsoleTests.Done(commands.Run(goTo, arguments))));
    }

    [Fact]
    public void A_console_sitting_idle_allocates_nothing()
    {
        var console = new CommandConsole();
        console.Add(new ConsoleTests.Camera());
        console.Write("ready");

        AllocationGuard.AssertNone(() =>
        {
            _ = console.Log.Version;
            _ = console.Log.Last;
            _ = console.Log.Count;
        });
    }
}
