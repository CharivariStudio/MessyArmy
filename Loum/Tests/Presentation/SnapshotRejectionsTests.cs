using Loum.Authoring;
using Loum.Core;
using Loum.Presentation;
using Loum.Tests.Authoring;

namespace Loum.Tests.Presentation;

/// <summary>Why a <see cref="Narrow"/> was refused: an enum one byte wide, signed.</summary>
public enum NarrowRefusal : sbyte
{
    /// <summary>Below.</summary>
    Below = -1,

    /// <summary>Above.</summary>
    Above = 1,
}

/// <summary>Why a <see cref="Wide"/> was refused: an enum two bytes wide, unsigned, a member past a short's.</summary>
public enum WideRefusal : ushort
{
    /// <summary>Low.</summary>
    Low = 1,

    /// <summary>High.</summary>
    High = 40_000,
}

/// <summary>A command always refused with <paramref name="Code"/>, its enum a byte wide.</summary>
/// <param name="Code">The refusal's code.</param>
[ConsoleHidden]
[Refusals(typeof(NarrowRefusal))]
public readonly record struct Narrow(int Code);

/// <summary>A command always refused with <paramref name="Code"/>, its enum two bytes wide.</summary>
/// <param name="Code">The refusal's code.</param>
[ConsoleHidden]
[Refusals(typeof(WideRefusal))]
public readonly record struct Wide(int Code);

/// <summary>
/// The player's rejections in the snapshot (decision 515): each frame's, in order, the session player's only, each
/// naming its command by the sequence <c>Send</c> returned and its reason in the command's own refusal enum, by name or
/// typed, whatever the enum's width; a late one in a later frame; none after a frame that ran no tick.
/// </summary>
public sealed class SnapshotRejectionsTests : IDisposable
{
    private static readonly Ref<UnitEntry> Walker = SimCommandsTests.Loaded.Find<UnitEntry>("walker").AsRef;

    private readonly SimSession _session;

    public SnapshotRejectionsTests()
    {
        var sim = new Sim(1, SimCommandsTests.Loaded, SimStart.Empty);
        sim.Add(setup => new SimCommandsTests.Nudging(setup));
        sim.Add(setup => new Refusing(setup));
        _session = new SimSession(sim);
    }

    public void Dispose() => _session.Dispose();

    // A nudge by `by`: below 0 refused TooFar in its tick, 0 refused Late two ticks later, 9 refused with code 9.
    private long Nudge(int by) => _session.Send(new Nudge(new SimId(4), by, NudgeWay.Left, Walker));

    private long[] Sequences()
    {
        var sequences = new List<long>();
        foreach (var rejection in _session.Snapshot.Rejections)
            sequences.Add(rejection.Sequence);
        return [.. sequences];
    }

    [Fact]
    public void A_frame_s_rejections_are_in_the_snapshot_in_the_order_refused_its_player_s_only()
    {
        var first = Nudge(-1);
        _session.Sim.Send(1, new Nudge(new SimId(4), -1, NudgeWay.Left, Walker)); // another player's
        Nudge(3); // runs
        var second = Nudge(9);

        _session.Step(1);

        Assert.Equal([first, second], Sequences());
    }

    [Fact]
    public void Is_reads_the_reason_as_its_command_s_refusal_enum_and_as_no_other()
    {
        Nudge(-1);
        _session.Step(1);
        var rejection = Assert.Single(_session.Snapshot.Rejections.ToArray());

        Assert.True(rejection.Is(out NudgeRefusal why));
        Assert.Equal(NudgeRefusal.TooFar, why);
        Assert.False(rejection.Is(out JobHow other));
        Assert.Equal(default, other);
    }

    [Fact]
    public void A_reason_is_named_by_its_enum_member_its_value_the_handler_s_code()
    {
        Nudge(-1);
        _session.Step(1);
        var rejection = Assert.Single(_session.Snapshot.Rejections.ToArray());

        Assert.Equal(("TooFar", "TooFar"), (rejection.Name, rejection.Refusal.Name));
        Assert.Equal((int)NudgeRefusal.TooFar, rejection.Refusal.Value);
    }

    [Fact]
    public void A_reason_reads_typed_and_named_whatever_its_enum_s_width_and_sign()
    {
        var below = _session.Send(new Narrow((int)NarrowRefusal.Below));
        var high = _session.Send(new Wide((int)WideRefusal.High));
        _session.Step(1);

        Assert.True(_session.Snapshot.Rejected(below, out NarrowRefusal narrow));
        Assert.True(_session.Snapshot.Rejected(high, out WideRefusal wide));
        Assert.Equal((NarrowRefusal.Below, WideRefusal.High), (narrow, wide));
        Assert.Equal(["Below", "High"], [_session.Snapshot.Rejections[0].Name, _session.Snapshot.Rejections[1].Name]);
    }

    [Fact]
    public void A_reason_its_enum_has_no_member_for_has_no_name_and_reads_as_its_value()
    {
        Nudge(9);
        _session.Step(1);
        var rejection = Assert.Single(_session.Snapshot.Rejections.ToArray());

        Assert.Equal("", rejection.Name);
        Assert.True(rejection.Is(out NudgeRefusal why));
        Assert.Equal(9, (int)why);
    }

    [Fact]
    public void A_rejection_says_itself_as_its_number_and_its_reason_s_name_or_value()
    {
        Nudge(-1);
        Nudge(9);
        _session.Step(1);
        var rejections = _session.Snapshot.Rejections.ToArray();

        Assert.Equal(["1: TooFar", "2: 9"], [rejections[0].ToString(), rejections[1].ToString()]);
        Assert.Equal(["TooFar", "9"], [rejections[0].Refusal.ToString(), rejections[1].Refusal.ToString()]);
    }

    [Fact]
    public void Rejected_finds_a_refused_order_by_its_number_and_never_one_that_ran()
    {
        var refused = Nudge(-1);
        var ran = Nudge(3);

        Assert.False(_session.Snapshot.Rejected(refused, out NudgeRefusal _)); // waiting for its tick
        _session.Step(1);

        Assert.True(_session.Snapshot.Rejected(refused, out NudgeRefusal why));
        Assert.Equal(NudgeRefusal.TooFar, why);
        Assert.False(_session.Snapshot.Rejected(refused, out JobHow _)); // another command's enum
        Assert.False(_session.Snapshot.Rejected(ran, out NudgeRefusal _));
    }

    [Fact]
    public void A_frame_that_ran_no_tick_has_none_and_the_next_tick_only_its_own()
    {
        Nudge(-1);
        _session.Step(1);
        Assert.Equal(1, _session.Snapshot.Rejections.Length);

        _session.Step(0);
        Assert.Equal(0, _session.Snapshot.Rejections.Length);

        _session.Step(1);
        Assert.Equal(0, _session.Snapshot.Rejections.Length);
    }

    [Fact]
    public void A_rejection_after_its_command_s_tick_comes_in_a_later_frame_by_its_number()
    {
        var late = Nudge(0);
        _session.Step(1);
        Assert.Empty(Sequences());

        _session.Step(1);
        Assert.Empty(Sequences());
        _session.Step(1);

        Assert.Equal([late], Sequences());
        Assert.True(_session.Snapshot.Rejected(late, out NudgeRefusal why));
        Assert.Equal(NudgeRefusal.Late, why);
    }

    [Fact]
    public void A_rejection_of_a_command_the_session_didnt_send_has_its_number_and_value_but_no_kind()
    {
        var sequence = _session.Sim.Send(0, new Nudge(new SimId(4), -1, NudgeWay.Left, Walker)).Sequence;
        _session.Step(1);
        var rejection = Assert.Single(_session.Snapshot.Rejections.ToArray());

        Assert.Equal((sequence, (int)NudgeRefusal.TooFar), (rejection.Sequence, rejection.Refusal.Value));
        Assert.False(rejection.Is(out NudgeRefusal _));
        Assert.Equal("", rejection.Name);
    }

    [Fact]
    public void The_same_reason_of_the_same_command_is_one_refusal()
    {
        Nudge(-1);
        Nudge(-1);
        Nudge(9);
        _session.Sim.Send(0, new Nudge(new SimId(4), -1, NudgeWay.Left, Walker)); // no kind: the session didn't send it
        _session.Step(1);
        var rejections = _session.Snapshot.Rejections.ToArray();

        Assert.Equal(rejections[0].Refusal, rejections[1].Refusal);
        Assert.NotEqual(rejections[0], rejections[1]); // two commands
        Assert.NotEqual(rejections[0].Refusal, rejections[2].Refusal);
        Assert.NotEqual(rejections[0].Refusal, rejections[3].Refusal);
        Assert.Equal(rejections[0].Refusal.GetHashCode(), rejections[1].Refusal.GetHashCode());
    }

    [Fact]
    public void A_rejection_finds_no_kind_in_a_slot_an_older_command_holds()
    {
        for (var i = 0; i < SentKinds.Remembered; i++)
            Nudge(3); // sequences 1 to 1024, all run
        var sequence = _session.Sim.Send(0, new Nudge(new SimId(4), -1, NudgeWay.Left, Walker)).Sequence;
        _session.Step(1);
        var rejection = Assert.Single(_session.Snapshot.Rejections.ToArray());

        Assert.Equal(1, sequence % SentKinds.Remembered); // the slot sequence 1's kind holds
        Assert.False(rejection.Is(out NudgeRefusal _));
        Assert.Equal("", rejection.Name);
    }

    [Fact]
    public void Between_two_snapshots_the_last_rejections_are_kept_the_oldest_dropped()
    {
        var first = Nudge(-1);
        for (var i = 0; i < SnapshotRejections.Kept; i++)
            Nudge(-1);

        _session.Step(1);

        var rejections = _session.Snapshot.Rejections;
        Assert.Equal(SnapshotRejections.Kept, rejections.Length);
        Assert.Equal(first + 1, rejections[0].Sequence);
    }

    // Narrow's and Wide's handler: each refused with its code, in its tick.
    private sealed class Refusing : ISystem, ICommandHandler<Narrow>, ICommandHandler<Wide>
    {
        private readonly CommandRejections _rejections;

        public Refusing(SystemSetup setup)
        {
            _rejections = setup.Rejections();
            setup.Handle<Narrow>(this);
            setup.Handle<Wide>(this);
        }

        public void Handle(in Tick tick, in Command<Narrow> command) =>
            _rejections.Reject(command.Stamp, command.Value.Code);

        public void Handle(in Tick tick, in Command<Wide> command) =>
            _rejections.Reject(command.Stamp, command.Value.Code);

        public void Run(in Tick tick) { }
    }
}
