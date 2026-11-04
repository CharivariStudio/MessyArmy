using Loum.Core;

namespace Loum.Tests.Core;

/// <summary>
/// The interpreter of compiled conditions (decision 204): bit tests on the subject's own bits and
/// its template's, combined in postfix order with a stack of truths in one word; and the check
/// that refuses steps it couldn't run, done once when a condition is compiled.
/// </summary>
public sealed class ConditionsTests
{
    private static ConditionStep Bit(int bit) => new(StepCode.Bit, bit);

    private static ConditionStep Op(StepCode code, int count = 0) => new(code, count);

    private static ConditionStep[] Repeat(ConditionStep step, int count)
    {
        var steps = new ConditionStep[count];
        Array.Fill(steps, step);
        return steps;
    }

    // Bit 1 own, bit 70 the template's (its second word); 2 and 71 neither.
    private static readonly ulong[] Own = [0b10, 0];
    private static readonly ulong[] Template = [0, 1UL << 6];

    private static bool Holds(params ConditionStep[] steps)
    {
        Assert.True(Conditions.Depth(steps) >= 0);
        return Conditions.Evaluate(steps, Own, Template);
    }

    [Fact]
    public void A_bit_is_the_subjects_own_or_its_templates()
    {
        Assert.True(Holds(Bit(1)));
        Assert.True(Holds(Bit(70)));
        Assert.False(Holds(Bit(2)));
        Assert.False(Holds(Bit(200))); // past both: false, never read out of range
        Assert.False(Holds(Op(StepCode.False)));
    }

    [Fact]
    public void Not_all_and_any_combine_what_is_below_them()
    {
        Assert.True(Holds(Bit(2), Op(StepCode.Not)));
        Assert.True(Holds(Bit(1), Bit(70), Op(StepCode.All, 2)));
        Assert.False(Holds(Bit(1), Bit(2), Op(StepCode.All, 2)));
        Assert.True(Holds(Bit(2), Bit(70), Op(StepCode.Any, 2)));
        Assert.False(Holds(Bit(2), Bit(71), Op(StepCode.Any, 2)));
        // [ { has: 1 }, { any: [ { has: 2 }, { not: { has: 71 } } ] } ]: what's below an operation stays below it.
        Assert.True(Holds(Bit(1), Bit(2), Bit(71), Op(StepCode.Not), Op(StepCode.Any, 2), Op(StepCode.All, 2)));
        Assert.False(Holds(Bit(2), Bit(1), Bit(70), Op(StepCode.All, 2), Op(StepCode.All, 2)));
    }

    [Fact]
    public void A_stack_of_a_whole_word_is_combined_whole()
    {
        ConditionStep[] all = [.. Repeat(Bit(1), 64), Op(StepCode.All, 64)];
        ConditionStep[] one = [Bit(2), .. Repeat(Bit(1), 63), Op(StepCode.All, 64)];
        ConditionStep[] any = [Bit(1), .. Repeat(Bit(2), 63), Op(StepCode.Any, 64)];

        Assert.True(Holds(all));
        Assert.False(Holds(one)); // the deepest truth counts
        Assert.True(Holds(any));
    }

    [Fact]
    public void Steps_that_wouldnt_leave_one_truth_within_a_word_are_refused()
    {
        Assert.Equal(-1, Conditions.Depth([]));
        Assert.Equal(-1, Conditions.Depth([Bit(1), Bit(2)])); // two truths left
        Assert.Equal(-1, Conditions.Depth([Op(StepCode.Not)])); // nothing to negate
        Assert.Equal(-1, Conditions.Depth([Bit(1), Op(StepCode.All, 2)])); // more than the stack holds
        Assert.Equal(-1, Conditions.Depth([Bit(1), Op(StepCode.Any, 0)]));
        Assert.Equal(-1, Conditions.Depth([.. Repeat(Bit(1), 65), Op(StepCode.All, 65)])); // past a word
        Assert.Equal(64, Conditions.Depth([.. Repeat(Bit(1), 64), Op(StepCode.All, 64)]));
        Assert.Equal(2, Conditions.Depth([Bit(1), Bit(2), Op(StepCode.Any, 2)]));
    }
}
