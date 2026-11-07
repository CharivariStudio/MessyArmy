using Loum.Authoring;
using Loum.Ecs;
using Loum.Values;

namespace Loum.Tests.Authoring;

/// <summary>
/// What an effect's form, a declared event and the builder refuse (decisions 337, 339, 341 and 342):
/// what the generator's checks say at compile time, said again where code builds them by hand.
/// </summary>
public sealed class EffectShapeTests
{
    // An event no game declares.
    private readonly record struct Stray(Entity Subject) : IHookEvent;

    [Theory]
    [InlineData("Bad")]
    [InlineData("enter_ruin")] // Loum's zone events' prefix
    [InlineData("exit_ruin")]
    public void A_declared_events_name_is_snake_case_and_never_a_zones(string name) =>
        Assert.Throws<ArgumentException>(() => new HookEventShape<Poked>(name));

    [Fact]
    public void An_effects_form_refuses_a_verb_not_snake_case_and_a_field_on_every_effects_keys()
    {
        Assert.Throws<ArgumentException>(() => new EffectShape<AddAmount>("Add", []));
        var chance = Field.Bool<AddAmount>("chance", "Chance", false, static (ref _, _) => { }, static (in _) => null);
        Assert.Throws<ArgumentException>(() => new EffectShape<AddAmount>("add", [chance]));
    }

    [Fact]
    public void Combining_refuses_an_event_named_twice_and_two_forms_of_one_verb_with_the_same_fields()
    {
        var poke = new DataShapes([], [], events: [DataShapes.Event<Poked>("poke")]);
        var add = new DataShapes([], [], effects: [DataShapes.Effect<AddAmount>()]);

        Assert.StartsWith(
            "The event `poke` is declared by both",
            Assert.Throws<ArgumentException>(() => DataShapes.Combine(poke, poke)).Message
        );
        Assert.Contains(
            "take the same fields",
            Assert.Throws<ArgumentException>(() => DataShapes.Combine(add, add)).Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void Combining_refuses_two_forms_whose_required_fields_would_both_match_the_same_keys()
    {
        // Decision 341: `drop: { stat }` would be both, whatever their other, optional, fields, as
        // many or not.
        static EffectShape Form(params string[] optional) =>
            new EffectShape<AddAmount>(
                "drop",
                [
                    Field.Stat<AddAmount>(
                        "stat",
                        "Stat",
                        true,
                        static (ref d, v) => d.Stat = v,
                        static (in d) => d.Stat
                    ),
                    .. optional
                        .AsValueEnumerable()
                        .Select(static o =>
                            Field.Bool<AddAmount>(o, o, false, static (ref _, _) => { }, static (in _) => null)
                        )
                        .ToArray(),
                ]
            );
        var at = new DataShapes([], [], effects: [Form("at")]);
        var tag = new DataShapes([], [], effects: [Form("tag")]);
        var tagged = new DataShapes([], [], effects: [Form("tag", "mark")]);

        Assert.Contains(
            "take the same fields",
            Assert.Throws<ArgumentException>(() => DataShapes.Combine(at, tag)).Message,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "take the same fields",
            Assert.Throws<ArgumentException>(() => DataShapes.Combine(at, tagged)).Message,
            StringComparison.Ordinal
        );
    }

    private static GameDataBuilder Started()
    {
        var builder = new GameDataBuilder(LoumGame.Definition);
        builder.Settings(new SimSettings { TicksPerSecond = 20 });
        return builder;
    }

    [Fact]
    public void A_builders_effects_and_hooks_refuse_what_the_loader_would()
    {
        var builder = Started();
        var traits = builder.Section<TraitEntry>(["calm", "riled"]);
        var stats = builder.Keys<StatData>(["calm.value"]);
        var calm = builder.Stat(stats[0]);
        var add = new AddAmount { Stat = calm, Amount = Amount.Of(100) };

        // A form not run yet (decision 337), a required field not written, a chance past 100.
        Assert.Throws<ArgumentException>(() =>
            builder.Effect(
                new AddModifier { Stat = builder.StatPath(calm, StatPart.Value), Amount = new(AmountKind.Flat, 100) }
            )
        );
        Assert.Throws<ArgumentException>(() => builder.Effect(add, 0x1UL, WhileScope.Self, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.Effect(add, 0x3UL, WhileScope.Self, 150));
        var effect = builder.Effect(add);
        // Another builder's effect, an event the game doesn't declare, a block answering one event twice.
        var other = Started();
        var elsewhere = other.Section<TraitEntry>(["x"]);
        Assert.Throws<ArgumentException>(() => other.OnEnter(elsewhere[0], [effect]));
        Assert.Throws<ArgumentException>(() => builder.On<Stray>([effect]));
        var hook = builder.OnEnter(traits[0], [effect]);
        Assert.Throws<ArgumentException>(() =>
            builder.Traits([], [], [], [hook, builder.OnEnter(traits[0], [effect])])
        );
        // A trait that is no zone: refused once zones are known, at Build (decision 339).
        builder.Entry(
            traits[0],
            new TraitEntry
            {
                Traits = builder.Traits([
                    builder.Keyed([(stats[0], new StatData { Start = 1 }, StatData.Bit(nameof(StatData.Start)))]),
                ]),
            }
        );
        builder.Entry(traits[1], new TraitEntry { Traits = builder.Traits([], [], [], [hook]) });

        Assert.Equal(
            "`on_enter_calm`: `calm` is no zone (decision 339).",
            Assert.Throws<InvalidOperationException>(builder.Build).Message
        );
    }

    [Fact]
    public void A_builders_id_list_refuses_none_another_builders_id_and_one_named_twice()
    {
        var builder = Started();
        var traits = builder.Section<TraitEntry>(["calm", "riled"]);
        var elsewhere = Started().Section<TraitEntry>(["x"]);

        Assert.Throws<ArgumentException>(() => builder.IdList<TraitEntry>([]));
        Assert.Throws<ArgumentException>(() => builder.IdList([elsewhere[0]]));
        Assert.Throws<ArgumentException>(() => builder.IdList([traits[0], traits[0]]));
        Assert.Equal([traits[0], traits[1]], builder.IdList([traits[1], traits[0]]).Items.ToArray()); // the ids' order
    }
}
