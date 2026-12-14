using Loum.Authoring;
using Loum.Core;
using Loum.Presentation;
using Loum.Presentation.Console;
using Loum.Presentation.Looks;
using Loum.TestGame;
using Loum.Tests.Core;
using Loum.Tests.Support;

namespace Loum.Tests.Presentation;

/// <summary>A question of these tests' own (decision 517): its answer is <paramref name="Value"/>, <paramref name="Times"/> times.</summary>
/// <param name="Value">What each item is.</param>
/// <param name="Times">How many items: below 0, the handler throws after adding one.</param>
public readonly record struct Echo(int Value, int Times) : IQuery<int>;

/// <summary>
/// Queries in a session (decision 517): asked through its generated methods, answered by the system that knows, ready
/// in the same frame or, with the dev delay, by the next one, let go by the next step, and in the console.
/// </summary>
public sealed class QueriesTests
{
    private static readonly GameData Beasts = Load(AssigningTests.Text);

    // Diggers 1 to 3, idler 4, vole 5; digging and resting added.
    private static SimSession Diggers()
    {
        var sim = new Sim(
            1,
            Beasts,
            SimStart
                .Empty.Spawn(Beasts.Find<BeastEntry>("digger"), 3)
                .Spawn(Beasts.Find<BeastEntry>("idler"), 1)
                .Spawn(Beasts.Find<BeastEntry>("vole"), 1),
            threads: 1
        );
        sim.Add(static setup => new Digging(setup));
        sim.Add(static setup => new Resting(setup));
        return new SimSession(sim);
    }

    private static SimSession Echoes()
    {
        var sim = new Sim(1, TestSims.Minimal, SimStart.Empty);
        sim.Add(static setup => new Echoing(setup));
        return new SimSession(sim);
    }

    private static GameData Load(string text) =>
        GameData
            .Load([("beasts.yaml", text)], Loum.TestGame.LoumGame.Definition, Path.Combine(Path.GetTempPath(), "x"))
            .Data!; // !: the tests' data has no error

    private static SimId Id(long value) => new(value);

    private static int[] Items(QueryHandle<int> handle)
    {
        Assert.True(handle.TryGet(out var answer));
        return answer.Items.ToArray();
    }

    [Fact]
    public void Crew_of_answers_what_the_jobs_index_holds_on_every_layer_active_or_not()
    {
        using var session = Diggers();
        session.Send(new AssignDigger(Id(1), Id(5)));
        session.Send(new AssignDigger(Id(2), Id(5)));
        session.Send(new GoRest(Id(2), Id(5), 0)); // unit 2's dig paused under its rest, both on 5
        session.Send(new AssignDigger(Id(3), Id(4))); // another crew
        session.Step(1);

        var crew = session.CrewOf(Id(5));

        Assert.True(crew.TryGet(out var answer));
        CrewMember[] expected = [new(Id(1), 1, true), new(Id(2), 0, true), new(Id(2), 1, false)];
        Assert.Equal(expected, answer.Items.ToArray());
        var held = new List<CrewMember>();
        foreach (var holder in session.Sim.Assigning.On(Id(5)))
            held.Add(new CrewMember(holder.Unit, holder.Layer, holder.Active));
        Assert.Equal(held, answer.Items.ToArray());
        Assert.Equal(1, answer.Tick);
    }

    // #382: each entity's template, the number the snapshot holds for it.
    [Fact]
    public void Entry_of_answers_the_template_each_entity_was_made_from()
    {
        using var session = Diggers();
        var (looks, snapshot) = (session.Looks, session.Snapshot);
        var digger = looks.TemplateOf(new EntryKey<BeastEntry>("digger"));
        var vole = looks.TemplateOf(new EntryKey<BeastEntry>("vole"));

        Assert.True(session.EntryOf(Id(1)).TryGet(out var first));
        Assert.Equal([new MadeFrom(digger)], first.Items.ToArray());
        Assert.True(session.EntryOf(Id(5)).TryGet(out var last));
        Assert.Equal([new MadeFrom(vole)], last.Items.ToArray());
        Assert.Equal(vole, snapshot.Templates.Current(snapshot.SlotOf(Id(5)))); // the snapshot's number
    }

    [Fact]
    public void Entry_of_an_id_no_entity_has_answers_none()
    {
        using var session = Diggers();

        Assert.True(session.EntryOf(Id(99)).TryGet(out var none));
        Assert.True(none.IsEmpty);
    }

    [Fact]
    public void The_looks_name_a_templates_entry_and_give_an_entrys_template()
    {
        using var session = Diggers();
        var vole = session.Looks.TemplateOf(new EntryKey<BeastEntry>("vole"));

        Assert.Equal(new LookId("beasts", "vole"), session.Looks.Entry(vole));
        Assert.Equal(ContentLooks.None, session.Looks.TemplateOf(new EntryKey<BeastEntry>("none_such")));
    }

    [Fact]
    public void A_made_from_says_its_template_for_the_console() =>
        Assert.Equal("template 2", new MadeFrom(2).ToString());

    [Fact]
    public void A_target_nobody_works_on_has_an_empty_crew()
    {
        using var session = Diggers();

        Assert.True(session.CrewOf(Id(5)).TryGet(out var answer));
        Assert.True(answer.IsEmpty);
        Assert.Equal(0, answer.Length);
    }

    [Fact]
    public void An_answer_is_ready_in_the_frame_it_is_asked_stamped_with_the_tick()
    {
        using var session = Echoes();
        session.Step(3);

        var echo = session.Echo(7, 2);

        Assert.True(echo.Ready);
        Assert.False(echo.Waiting);
        Assert.True(echo.TryGet(out var answer));
        Assert.Equal([7, 7], answer.Items.ToArray());
        Assert.Equal(3, answer.Tick);
        Assert.Equal(7, answer[1]);
    }

    [Fact]
    public void Several_asks_in_a_frame_each_read_their_own_answer()
    {
        using var session = Echoes();

        var (one, two, three) = (session.Echo(1, 1), session.Echo(2, 0), session.Echo(3, 3));

        Assert.Equal([1], Items(one));
        Assert.Empty(Items(two));
        Assert.Equal([3, 3, 3], Items(three));
    }

#if LOUM_NAMES
    [Fact]
    public void With_the_delay_an_answer_waits_for_the_next_step_and_reads_the_sim_then()
    {
        using var session = Echoes();
        session.DelayAnswers = true;

        var echo = session.Echo(4, 1);

        Assert.True(echo.Waiting);
        Assert.False(echo.Ready);
        Assert.False(echo.TryGet(out var none));
        Assert.True(none.IsEmpty);

        session.Step(2);

        Assert.True(echo.Ready);
        Assert.False(echo.Waiting);
        Assert.True(echo.TryGet(out var answer));
        Assert.Equal([4], answer.Items.ToArray());
        Assert.Equal(2, answer.Tick);
    }

    [Fact]
    public void With_the_delay_a_frame_without_a_tick_answers_too()
    {
        using var session = Echoes();
        session.DelayAnswers = true;
        var echo = session.Echo(4, 1);

        session.Step(0);

        Assert.Equal([4], Items(echo));
    }

    [Fact]
    public void An_answer_given_at_once_beside_one_that_waits_is_let_go_by_the_step_that_answers_the_other()
    {
        using var session = Echoes();
        session.DelayAnswers = true;
        var waits = session.Echo(1, 1);
        session.DelayAnswers = false;
        var now = session.Echo(2, 1);
        Assert.Equal([2], Items(now));

        session.Step(1);

        Assert.Equal([1], Items(waits));
        Assert.Throws<InvalidOperationException>(() => now.TryGet(out _));
        session.Step(1);
        Assert.Throws<InvalidOperationException>(() => waits.TryGet(out _));
    }

    [Fact]
    public void With_the_delay_a_handler_that_throws_makes_the_step_throw_once_every_other_ask_is_answered()
    {
        using var session = Echoes();
        session.DelayAnswers = true;
        var crew = session.CrewOf(Id(1)); // another kind
        var thrown = session.Echo(9, -1);
        var after = session.Echo(3, 1); // the same kind, after it

        Assert.Throws<InvalidOperationException>(() => session.Step(1));

        Assert.True(crew.TryGet(out var nobody));
        Assert.True(nobody.IsEmpty);
        Assert.Equal([3], Items(after));
        Assert.False(thrown.Ready);
        Assert.False(thrown.Waiting);
        var refused = Assert.Throws<InvalidOperationException>(() => thrown.TryGet(out _));
        Assert.Contains("Step threw", refused.Message, StringComparison.Ordinal);
    }
#endif

    [Theory]
    [InlineData(false)]
#if LOUM_NAMES
    [InlineData(true)]
#endif
    public void An_answer_kept_past_the_next_step_is_refused(bool delay)
    {
        using var session = Echoes();
        Delay(session, delay);
        var echo = session.Echo(1, 1);
        if (delay)
            session.Step(1); // answered here

        session.Step(1);

        Assert.False(echo.Ready);
        Assert.False(echo.Waiting);
        var refused = Assert.Throws<InvalidOperationException>(() => echo.TryGet(out _));
        Assert.Contains("ask again each frame", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_answer_longer_than_the_buffer_has_every_item()
    {
        using var session = Echoes();

        var echo = session.Echo(5, 100);

        Assert.Equal(ValueEnumerable.Repeat(5, 100).ToArray(), Items(echo));
    }

    [Fact]
    public void A_handle_never_asked_is_neither_waiting_nor_ready_and_refused()
    {
        var handle = default(QueryHandle<int>);

        Assert.False(handle.Ready);
        Assert.False(handle.Waiting);
        Assert.Throws<InvalidOperationException>(() => handle.TryGet(out _));
    }

    [Fact]
    public void Handles_are_equal_for_the_same_ask_only()
    {
        using var session = Echoes();
        var (one, two) = (session.Echo(1, 1), session.Echo(1, 1));
        var same = one;

        Assert.True(one == same);
        Assert.True(one != two);
        Assert.Equal(one.GetHashCode(), same.GetHashCode());
        Assert.False(one.Equals((object)two));
        Assert.True(one.Equals((object)same));
    }

    [Theory]
    [InlineData(false)]
#if LOUM_NAMES
    [InlineData(true)]
#endif
    public void Asking_a_query_no_system_answers_is_refused_at_once(bool delay)
    {
        using var session = new SimSession(new Sim(1, TestSims.Minimal, SimStart.Empty));
        Delay(session, delay);

        var refused = Assert.Throws<InvalidOperationException>(() => session.Echo(1, 1));

        Assert.Contains("No system answers Echo", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_handler_that_throws_has_what_it_added_taken_back()
    {
        using var sim = new Sim(1, TestSims.Minimal, SimStart.Empty);
        sim.Add(static setup => new Echoing(setup));
        var buffer = new Answer<int>();
        _ = sim.Answer(new Echo(1, 2), buffer);

        Assert.Throws<InvalidOperationException>(() => sim.Answer(new Echo(9, -1), buffer));

        Assert.Equal(2, buffer.Count);
    }

    [Fact]
    public void A_handler_that_throws_at_once_passes_its_exception_to_the_asker_and_the_next_ask_reads_its_own()
    {
        using var session = Echoes();

        var thrown = Assert.Throws<InvalidOperationException>(() => session.Echo(9, -1));
        var after = session.Echo(2, 1);

        Assert.Equal("Echo's handler threw.", thrown.Message);
        Assert.Equal([2], Items(after));
    }

    [Fact]
    public void An_answer_kept_by_its_handler_past_its_call_is_closed()
    {
        using var session = Echoes();
        _ = session.Echo(1, 1);

        var refused = Assert.Throws<InvalidOperationException>(() => Echoing.Kept!.Add(1));

        Assert.Contains("closed", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_disposed_sessions_asks_and_handles_are_refused()
    {
        var session = Echoes();
        var echo = session.Echo(1, 1);

        session.Dispose();

        Assert.False(echo.Ready);
        Assert.False(echo.Waiting);
        Assert.Throws<ObjectDisposedException>(() => echo.TryGet(out _));
        Assert.Throws<ObjectDisposedException>(() => session.Echo(1, 1));
    }

    [Fact]
    public void A_second_handler_of_a_query_is_refused_when_the_sim_is_built()
    {
        using var sim = new Sim(1, TestSims.Minimal, SimStart.Empty);
        sim.Add(static setup => new Echoing(setup));

        var refused = Assert.Throws<InvalidOperationException>(() => sim.Add(static setup => new EchoingToo(setup)));

        Assert.Contains("Echo has a handler already", refused.Message, StringComparison.Ordinal);
        Assert.True(sim.Answers<Echo>()); // the first's kept
    }

    [Fact]
    public void A_query_handler_that_isnt_the_system_is_refused_and_forgotten()
    {
        using var sim = new Sim(1, TestSims.Minimal, SimStart.Empty);

        var refused = Assert.Throws<InvalidOperationException>(() => sim.Add(static setup => new Lending(setup)));

        Assert.Contains("setup.Answer<...>(this)", refused.Message, StringComparison.Ordinal);
        Assert.False(sim.Answers<Echo>());
    }

    [Fact]
    public void The_slot_of_an_id_is_the_slot_holding_its_entity()
    {
        using var session = Diggers();

        var slot = session.Snapshot.SlotOf(Id(3));

        Assert.Equal(Id(3), session.Snapshot.IdOf(slot));
    }

    [Fact]
    public void An_id_no_snapshot_held_has_no_slot()
    {
        using var session = Diggers();

        Assert.Equal(Snapshot.NoSlot, session.Snapshot.SlotOf(Id(99)));
    }

    // Sets the dev delay; a release build has none, and runs the cases without it alone.
    private static void Delay(SimSession session, bool delay)
    {
#if LOUM_NAMES
        session.DelayAnswers = delay;
#else
        Assert.False(delay);
        _ = session;
#endif
    }

    [Fact]
    public void A_crew_member_reads_as_its_unit_layer_and_whether_active()
    {
        Assert.Equal("unit 3, layer 1, active", new CrewMember(Id(3), 1, true).ToString());
        Assert.Equal("unit 4, layer 0, paused", new CrewMember(Id(4), 0, false).ToString());
    }

    // Answers an Echo, keeping its answer to show it closed once the call is over.
    private sealed class Echoing : ISystem, IQueryHandler<Echo, int>
    {
        public Echoing(SystemSetup setup) => setup.Answer<Echo, int>(this);

        public static Answer<int>? Kept { get; private set; }

        public void Run(in Tick tick) { }

        public void Answer(in Echo query, Answer<int> answer)
        {
            Kept = answer;
            if (query.Times < 0)
            {
                answer.Add(query.Value);
                throw new InvalidOperationException("Echo's handler threw.");
            }
            for (var i = 0; i < query.Times; i++)
                answer.Add(query.Value);
        }
    }

    private sealed class EchoingToo : ISystem, IQueryHandler<Echo, int>
    {
        public EchoingToo(SystemSetup setup) => setup.Answer<Echo, int>(this);

        public void Run(in Tick tick) { }

        public void Answer(in Echo query, Answer<int> answer) { }
    }

    // A system whose factory registers another object as the handler.
    private sealed class Lending : ISystem
    {
        public Lending(SystemSetup setup) => setup.Answer<Echo, int>(new Lent());

        public void Run(in Tick tick) { }

        private sealed class Lent : IQueryHandler<Echo, int>
        {
            public void Answer(in Echo query, Answer<int> answer) { }
        }
    }
}

/// <summary>Queries in the console (decision 517): <c>crew_of</c> typed says the crew, at once or after the next step.</summary>
public sealed class QueryConsoleTests : IDisposable
{
    private readonly SimSession _session;
    private readonly CommandConsole _console = new();
    private readonly SimCommands _commands;

    public QueryConsoleTests()
    {
        var data = GameData
            .Load(
                [("beasts.yaml", AssigningTests.Text)],
                Loum.TestGame.LoumGame.Definition,
                Path.Combine(Path.GetTempPath(), "loum-no-assets")
            )
            .Data!; // !: the tests' data has no error
        var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<BeastEntry>("digger"), 3), threads: 1);
        sim.Add(static setup => new Digging(setup));
        _session = new SimSession(sim);
        _console.Context.Data = data;
        _commands = new SimCommands(
            CommandCatalogue.Combine(Loum.LoumCommands.Catalogue, Loum.TestGame.LoumCommands.Catalogue),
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
    public void Loums_catalogue_lists_crew_of_and_entry_of_with_their_fields()
    {
        var queries = Loum.LoumCommands.Catalogue.Queries;

        // A dev build's has the debug views' queries of the map too (#381): MapQueriesTests.
        var crew = queries.ToArray().AsValueEnumerable().Single(static query => query.Name == "crew_of");
        var entry = queries.ToArray().AsValueEnumerable().Single(static query => query.Name == "entry_of"); // #382
#if !LOUM_NAMES
        Assert.Equal(4, queries.Length); // crew_of, entry_of, and the map's tiles_of and placed_of (#383)
#endif
        Assert.Equal("target", crew.Fields[0].Name);
        Assert.StartsWith("Who works on Target", crew.Summary, StringComparison.Ordinal);
        Assert.Equal("entity", entry.Fields[0].Name);
        Assert.StartsWith("Which entry of the data Entity", entry.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Crew_of_typed_says_the_crew_at_once()
    {
        var first = _console.Submit("assign_digger 1 3 0");
        var second = _console.Submit("assign_digger 2 3 0");
        Step();
        Assert.Equal((ConsoleStatus.Done, ConsoleStatus.Done), (await first, await second));

        var asked = _console.Submit("crew_of 3");

        Assert.Equal(ConsoleStatus.Done, await asked);
        Assert.Equal("2 at tick 1:\nunit 1, layer 1, active\nunit 2, layer 1, active", LastText);
    }

    [Fact]
    public async Task Crew_of_nobody_says_none()
    {
        var asked = _console.Submit("crew_of 3");

        Assert.Equal(ConsoleStatus.Done, await asked);
        Assert.Equal("none, at tick 0", LastText);
    }

#if LOUM_NAMES
    [Fact]
    public async Task With_the_delay_crew_of_says_the_crew_after_the_next_step()
    {
        _session.DelayAnswers = true;
        var assigned = _console.Submit("assign_digger 1 3 0");

        var asked = _console.Submit("crew_of 3");
        Assert.False(asked.IsCompleted);
        Step();

        Assert.Equal(ConsoleStatus.Done, await assigned);
        Assert.Equal(ConsoleStatus.Done, await asked);
        Assert.Equal("1 at tick 1:\nunit 1, layer 1, active", LastText);
    }

    [Fact]
    public async Task A_query_waiting_when_the_session_ends_fails()
    {
        _session.DelayAnswers = true;
        var asked = _console.Submit("crew_of 3");

        _commands.Abandon("the game ended");

        Assert.Equal(ConsoleStatus.Failed, await asked);
        Assert.Equal("the game ended", LastText);
    }

    [Fact]
    public async Task A_query_whose_answer_a_step_let_go_unread_fails()
    {
        _session.DelayAnswers = true;
        var asked = _console.Submit("crew_of 3");
        _session.Step(1); // answered, then let go unread by the next
        _session.Step(1);

        _commands.Answer();

        Assert.Equal(ConsoleStatus.Failed, await asked);
        Assert.Contains("ask again each frame", LastText, StringComparison.Ordinal);
    }
#endif

    [Fact]
    public void Catalogues_naming_a_query_twice_are_refused()
    {
        var queries = new CommandCatalogue(
            [],
            Loum.LoumCommands.Catalogue.Queries.ToArray()
                .AsValueEnumerable()
                .Where(static query => query.Name == "crew_of")
                .ToArray()
        );

        var twice = Assert.Throws<ArgumentException>(() => CommandCatalogue.Combine(queries, queries));

        Assert.Contains("a query or a command `crew_of`", twice.Message, StringComparison.Ordinal);
    }
}

#if LOUM_NAMES
/// <summary>
/// A typed query whose handler throws as a step answers it, the dev delay on (decision 517): its line fails, the step
/// throwing as the session says, and the console's other lines are answered.
/// </summary>
public sealed class FailedQueryConsoleTests
{
    [Fact]
    public async Task A_query_whose_handler_threw_fails_its_line_and_the_others_are_answered()
    {
        var sim = new Sim(1, TestSims.Minimal, SimStart.Empty);
        sim.Add(static setup => new Throwing(setup));
        using var session = new SimSession(sim);
        var console = new CommandConsole();
        var commands = new SimCommands(Loum.Tests.LoumCommands.Catalogue, session, console);
        console.Add(commands);
        session.DelayAnswers = true;
        var failed = console.Submit("echo 9 -1");
        var answered = console.Submit("echo 2 1");

        Assert.Throws<InvalidOperationException>(() => session.Step(1));
        commands.Answer();

        Assert.Equal(ConsoleStatus.Failed, await failed);
        Assert.Equal(ConsoleStatus.Done, await answered);
        Assert.Equal("1 at tick 1:\n2", console.Log.Last?.Text);
    }

    // Answers an Echo as QueriesTests' does: throwing for a count below 0.
    private sealed class Throwing : ISystem, IQueryHandler<Echo, int>
    {
        public Throwing(SystemSetup setup) => setup.Answer<Echo, int>(this);

        public void Run(in Tick tick) { }

        public void Answer(in Echo query, Answer<int> answer)
        {
            if (query.Times < 0)
                throw new InvalidOperationException("Echo's handler threw.");
            for (var i = 0; i < query.Times; i++)
                answer.Add(query.Value);
        }
    }
}
#endif

/// <summary>Asking and reading an answer allocate nothing once the query kind's buffers have grown (decision 517).</summary>
[Collection(AllocationGuardCollection.Name)]
public sealed class QueryAllocationTests
{
    [Fact]
    public void Asking_reading_and_stepping_allocate_nothing_once_grown()
    {
        var sim = new Sim(1, TestSims.Minimal, SimStart.Empty);
        sim.Add(static setup => new Lister(setup));
        using var session = new SimSession(sim);
        var read = 0;

        AllocationGuard.AssertNone(
            () =>
            {
                for (var i = 0; i < 4; i++)
                {
                    var echo = session.Echo(i, 3);
                    if (echo.TryGet(out var answer))
                    {
                        foreach (var item in answer)
                            read += item;
                    }
                    var crew = session.CrewOf(default);
                    if (crew.TryGet(out var members))
                        read += members.Length;
                    var entry = session.EntryOf(default); // #382: no entity, so none; Messy's tests ask real ones
                    if (entry.TryGet(out var made))
                        read += made.Length;
                }
                session.Step(1);
            },
            times: 100
        );
        Assert.True(read > 0);
    }

#if LOUM_NAMES
    [Fact]
    public void With_the_delay_asking_and_stepping_allocate_nothing_once_grown()
    {
        var sim = new Sim(1, TestSims.Minimal, SimStart.Empty);
        sim.Add(static setup => new Lister(setup));
        using var session = new SimSession(sim);
        session.DelayAnswers = true;
        var read = 0;
        var waiting = default(QueryHandle<int>);

        AllocationGuard.AssertNone(
            () =>
            {
                if (!waiting.Waiting && waiting.Ready && waiting.TryGet(out var answer))
                    read += answer.Length;
                waiting = session.Echo(1, 3);
                session.Step(0);
            },
            times: 100
        );
        Assert.True(read > 0);
    }
#endif

    // Answers an Echo, as the tests' own does, with nothing kept.
    private sealed class Lister : ISystem, IQueryHandler<Echo, int>
    {
        public Lister(SystemSetup setup) => setup.Answer<Echo, int>(this);

        public void Run(in Tick tick) { }

        public void Answer(in Echo query, Answer<int> answer)
        {
            for (var i = 0; i < query.Times; i++)
                answer.Add(query.Value);
        }
    }
}
