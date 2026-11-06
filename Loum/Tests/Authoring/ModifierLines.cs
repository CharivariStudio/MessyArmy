using Loum.Authoring;

namespace Loum.Tests.Authoring;

/// <summary>
/// Modifiers as tests read and build them (decision 318): a block's <c>modifiers</c> lines, and
/// lines given to the bake's builder.
/// </summary>
internal static class ModifierLines
{
    /// <summary>The modifier lines a block writes, as the trait tree shows each (decision 325): <c>{ stat: calm.value, flat: 1 }</c>.</summary>
    public static string[] Texts(GameData data, TraitsData traits) =>
        [
            .. traits
                .LinesOf<ModifierData>()
                .AsValueEnumerable()
                .Select(line => ModifierData.Trait.LineText(in line.Data, line.Written, data)),
        ];

    /// <summary>The modifiers a block writes, each whole.</summary>
    public static ModifierData[] Of(TraitsData traits) =>
        [.. traits.LinesOf<ModifierData>().AsValueEnumerable().Select(static line => line.Data)];

    /// <summary>Modifier lines for <paramref name="builder"/>, each writing its stat and its amount.</summary>
    public static BakedTrait Modifiers(
        this GameDataBuilder builder,
        params (Stat Stat, StatPart Part, AmountKind Kind, long Value)[] lines
    ) =>
        builder.Lines([
            .. lines
                .AsValueEnumerable()
                .Select(line =>
                    (
                        new ModifierData
                        {
                            Stat = builder.StatPath(line.Stat, line.Part),
                            Amount = new(line.Kind, line.Value),
                        },
                        Both
                    )
                ),
        ]);

    // A line's two fields written: its stat, then its amount.
    private const ulong Both = 0b11;
}
