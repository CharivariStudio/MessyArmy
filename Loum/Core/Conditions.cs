namespace Loum.Core;

/// <summary>What one step of a compiled condition does (decision 204).</summary>
internal enum StepCode : byte
{
    /// <summary>Pushes whether the subject has a bit: its own traits' or its template's (decision 210).</summary>
    Bit,

    /// <summary>Pushes false: a leaf no unit can have (an entry no unit is below, a carrier with no prefab, an empty range of zones).</summary>
    False,

    /// <summary>Negates the truth on top.</summary>
    Not,

    /// <summary>Pops <see cref="ConditionStep.Operand"/> truths, pushes true when all are.</summary>
    All,

    /// <summary>Pops <see cref="ConditionStep.Operand"/> truths, pushes true when any is.</summary>
    Any,
}

/// <summary>
/// One step of a condition compiled for the sim (decision 204): a code and its operand, a bit for
/// <see cref="StepCode.Bit"/>, a count for <see cref="StepCode.All"/> and <see cref="StepCode.Any"/>.
/// </summary>
internal readonly record struct ConditionStep(StepCode Code, int Operand);

/// <summary>
/// The interpreter of compiled conditions (decision 204): their steps in postfix order, read with a
/// stack of truths kept in one 64-bit word, so nothing is allocated and any worker runs it. Every
/// leaf is a bit test (decisions 209 and 210): <c>has</c> a trait's bit, own or its template's;
/// <c>is</c> an entry's bit, its template's; a range of zones, each zone's trait's.
/// </summary>
internal static class Conditions
{
    /// <summary>How many truths a condition's stack holds at most: one word's bits.</summary>
    public const int MaxDepth = 64;

    /// <summary>
    /// The truths a condition stacks at most, checked once, when it's compiled: below
    /// <see cref="MaxDepth"/>, and exactly one left at its end; -1 for steps that don't.
    /// </summary>
    public static int Depth(ReadOnlySpan<ConditionStep> steps)
    {
        int depth = 0,
            max = 0;
        foreach (var step in steps)
        {
            switch (step.Code)
            {
                case StepCode.Bit:
                case StepCode.False:
                    depth++;
                    break;
                case StepCode.Not:
                    if (depth < 1)
                        return -1;
                    break;
                default:
                    if (step.Operand < 1 || step.Operand > depth)
                        return -1;
                    depth -= step.Operand - 1;
                    break;
            }
            max = Math.Max(max, depth);
        }

        return depth == 1 && max <= MaxDepth ? max : -1;
    }

    /// <summary>
    /// True when the condition holds on a subject with these <paramref name="own"/> bits and its
    /// <paramref name="template"/>'s; the steps are ones <see cref="Depth"/> accepts.
    /// </summary>
    public static bool Evaluate(
        ReadOnlySpan<ConditionStep> steps,
        ReadOnlySpan<ulong> own,
        ReadOnlySpan<ulong> template
    )
    {
        var stack = 0UL; // the top in bit 0
        foreach (var step in steps)
        {
            switch (step.Code)
            {
                case StepCode.Bit:
                    var has = TraitBits.Test(template, step.Operand) || TraitBits.Test(own, step.Operand);
                    stack = (stack << 1) | (has ? 1UL : 0);
                    break;
                case StepCode.False:
                    stack <<= 1;
                    break;
                case StepCode.Not:
                    stack ^= 1;
                    break;
                default:
                    var count = step.Operand;
                    var mask = count == 64 ? ulong.MaxValue : (1UL << count) - 1;
                    var top = stack & mask;
                    var truth = step.Code == StepCode.All ? top == mask : top != 0;
                    stack = (count == 64 ? 0 : stack >> count) << 1 | (truth ? 1UL : 0);
                    break;
            }
        }

        return (stack & 1) != 0;
    }
}
