using System.Globalization;
using System.Text;

namespace Loum.Authoring;

/// <summary>
/// The canonical dump of loaded data (decision 119): one line per value, in the order of the
/// sections' keys, then of the entries' ids and the fields' declarations, ids written as their
/// keys. Any two loads of the same content give the same text, so the bake's check compares two
/// dumps, and a difference fails at its line.
/// </summary>
/// <example>
/// <code>
/// units.goblin:
/// units.goblin.is: factions.goblin
/// units.goblin.traits.stats.hunger:
/// units.goblin.traits.stats."hunger.value".decay: 50 every 100
/// units.goblin.look.name: text "Goblin"
/// </code>
/// </example>
/// <remarks>
/// In design mode (decision 226), numbers, rates, conditions and modifiers are printed in their
/// design units instead, <c>stats."hunger.value".decay: 0.5 every 5 s (0.1/s)</c>: the trait list's
/// lines, never the bake's comparison.
/// </remarks>
internal sealed class DataDump(GameData data, bool design)
{
    private readonly StringBuilder _text = new();

    /// <summary>The data being dumped, for the keys of ids.</summary>
    public GameData Data { get; } = data;

    /// <summary>
    /// A key (an entry's id, a trait's key) as the dump writes it: as is when it's plain
    /// (<c>[a-z0-9_]</c>), quoted and escaped otherwise, so no key can pass for the dump's own
    /// <c>.</c>, <c>: </c>, <c>, </c> or line breaks.
    /// </summary>
    public static string Key(string key) =>
        key.Length > 0 && key.AsValueEnumerable().All(static c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_')
            ? key
            : ContentCode.Text(key);

    /// <summary>A whole number as the dump writes it: plain, in sim units.</summary>
    public static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>True in design mode: values in their design units, for people (decision 226).</summary>
    public bool Design { get; } = design;

    /// <summary>A number of <paramref name="kind"/>: in sim units, or in its design unit in design mode.</summary>
    public string Value(long simValue, UnitKind kind) =>
        Design ? DesignUnits.Format(simValue, kind, Data.TicksPerSecond) : Number(simValue);

    /// <summary>A rate whose amount is of <paramref name="kind"/>: <c>50 every 100</c>, or in design mode as written then per second.</summary>
    public string Rate(Values.Rate rate, UnitKind kind) =>
        Design
            ? DesignUnits.Rate(rate, kind, Data.TicksPerSecond)
            : $"{Number(rate.Amount)} every {Number(rate.Every)}";

    /// <summary>A line holding one value.</summary>
    public void Line(string path, string value) => _text.Append(path).Append(": ").Append(value).Append('\n');

    /// <summary>A line marking an entry or a trait's value, so one with no field set still shows.</summary>
    public void Entry(string path) => _text.Append(path).Append(":\n");

    /// <summary>The traits of one entry, in the order of their keys.</summary>
    public void Traits(TraitsData traits, string path)
    {
        if (traits.Includes.Count > 0)
        {
            var ids = Data.Ids<TraitEntry>().ToArray();
            Line(
                $"{path}.include",
                traits
                    .Includes.AsValueEnumerable()
                    .Select(include => Key(Data.Key(ids[include.Trait])))
                    .JoinToString(", ")
            );
        }
        // Decision 196: each `while` in one line, as the data writes it, then each grants block with its scope (decision 212).
        for (var i = 0; i < traits.Whiles.Count; i++)
        {
            var rule = traits.Whiles[i];
            Line($"{path}.while[{i}]", rule.Text(Data, Design));
            for (var g = 0; g < rule.Grants.Count; g++)
            {
                var grant = rule.Grants[g];
                Line($"{path}.while[{i}].grants[{g}].scope", grant.Receiver.Text(Data));
                Traits(grant.Traits, $"{path}.while[{i}].grants[{g}]");
            }
        }
        // Decision 248: each hook under its key, its effects in order (decision 341).
        foreach (var hook in traits.Hooks)
        {
            var at = $"{path}.{Hook.Prefix}{hook.Event}";
            Entry(at);
            for (var e = 0; e < hook.Effects.Count; e++)
                hook.Effects[e].Dump($"{at}[{e}]", this);
        }
        foreach (var trait in Data.TraitShapes)
            trait.Dump(traits, $"{path}.{trait.Key}", this);
    }

    public override string ToString() => _text.ToString();
}
