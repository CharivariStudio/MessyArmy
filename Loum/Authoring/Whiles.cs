namespace Loum.Authoring;

/// <summary>
/// Where a condition reads its traits, or where a <c>while</c>'s grants go (decisions 205 and 208):
/// a level of the subject's own chain (<c>self</c>, <c>type</c>, or a scope word a section declares,
/// such as <c>faction</c>), or a template named with its section (<c>factions.goblin</c>).
/// </summary>
public sealed class WhileScope
{
    private WhileScope(ScopeKind kind, Type? section, int index)
    {
        Kind = kind;
        Section = section;
        Index = index;
    }

    /// <summary>What a scope names: the entity, its entry, a section's level of its chain, or one template.</summary>
    internal enum ScopeKind
    {
        Self,
        Type,
        Relative,
        Named,
    }

    /// <summary>What it names.</summary>
    internal ScopeKind Kind { get; }

    /// <summary>The section a relative scope or a named template is of; null for <c>self</c> and <c>type</c>.</summary>
    internal Type? Section { get; }

    /// <summary>A named template's index in its section; -1 otherwise.</summary>
    internal int Index { get; }

    /// <summary>The entity itself: the default.</summary>
    public static WhileScope Self { get; } = new(ScopeKind.Self, null, -1);

    /// <summary>The entity's own entry (<c>units.grunt</c> for a grunt).</summary>
    public static WhileScope Type { get; } = new(ScopeKind.Type, null, -1);

    /// <summary>The entry of <paramref name="section"/> in the subject's chain, named by the section's scope word.</summary>
    internal static WhileScope Relative(Type section) => new(ScopeKind.Relative, section, -1);

    /// <summary>One template, named with its section.</summary>
    internal static WhileScope Named(Type section, int index) => new(ScopeKind.Named, section, index);

    /// <summary>The scope as the data writes it: <c>self</c>, <c>faction</c>, <c>factions.goblin</c>.</summary>
    internal string Text(GameData data) =>
        Kind switch
        {
            ScopeKind.Self => "self",
            ScopeKind.Type => "type",
            ScopeKind.Relative => data.Shape(Section!).Scope!, // !: a relative scope is of a section declaring one
            _ => $"{data.Shape(Section!).Key}.{data.KeyAt(Section!, Index)}", // !: a named one is of a section
        };
}

/// <summary>What one operation of a condition does (decision 204).</summary>
internal enum ConditionCode
{
    /// <summary>True when the subject has the trait: from its chain, an include, a zone or a grant.</summary>
    Has,

    /// <summary>True when the entry is in the subject's chain.</summary>
    Is,

    /// <summary>True when the subject is in one of a range of one gauge's zones.</summary>
    Zones,

    /// <summary>True when the stat's value as read is at least the bound (decision 207).</summary>
    AtLeast,

    /// <summary>True when the stat's value as read is below the bound (decision 207).</summary>
    Below,

    /// <summary>The operation before it, negated.</summary>
    Not,

    /// <summary>True when every one of the <see cref="ConditionOp.Count"/> before it is.</summary>
    All,

    /// <summary>True when any of the <see cref="ConditionOp.Count"/> before it is.</summary>
    Any,
}

/// <summary>
/// One operation of a condition, written in postfix order (decision 204): <c>IS brute · HAS
/// furious · ANY 1 · ALL 2</c>. A leaf (<see cref="ConditionCode.Has"/> to
/// <see cref="ConditionCode.Below"/>) pushes a truth read on its <see cref="Scope"/>; <c>Not</c>,
/// <c>All</c> and <c>Any</c> pop theirs. Made by the loader or a builder, never changed.
/// </summary>
public sealed class ConditionOp
{
    internal ConditionOp(ConditionCode code, WhileScope? scope)
    {
        Code = code;
        Scope = scope;
    }

    /// <summary>What it does.</summary>
    internal ConditionCode Code { get; }

    /// <summary>Whose traits a leaf reads; null for <c>Not</c>, <c>All</c> and <c>Any</c>.</summary>
    internal WhileScope? Scope { get; }

    /// <summary><c>Has</c>: the named trait or zone, by index in <c>traits</c>.</summary>
    internal int Trait { get; init; } = -1;

    /// <summary><c>Zones</c>: the lowest and highest zone of the range, by trait index; -1 when unbounded.</summary>
    internal (int Min, int Max) Range { get; init; } = (-1, -1);

    /// <summary><c>Is</c>: the entry's section and index.</summary>
    internal (Type? Section, int Index) Entry { get; init; } = (null, -1);

    /// <summary><c>AtLeast</c> and <c>Below</c>: the stat, its bound and its margin, in sim units (decisions 202 and 207).</summary>
    internal (Stat? Stat, long Bound, long Margin) Threshold { get; init; }

    /// <summary><c>All</c> and <c>Any</c>: how many operations before it they combine, at least one.</summary>
    internal int Count { get; init; }

    /// <summary>Where it's written, for an error found once the data is linked; nothing for a builder's.</summary>
    internal SourceRange At { get; init; }

    /// <summary>True for an operation that reads the subject, false for one that combines others.</summary>
    internal bool IsLeaf => Code is not (ConditionCode.Not or ConditionCode.All or ConditionCode.Any);

    /// <summary>
    /// The condition as the data writes it, rebuilt from its operations (decision 204): what the
    /// dump, the inspector and the tests show. Null when the operations don't leave exactly one
    /// truth.
    /// </summary>
    /// <param name="design">In design units (decision 226), <c>at_least: 90 %</c>, rather than sim units.</param>
    internal static string? Text(IReadOnlyList<ConditionOp> ops, GameData data, bool design)
    {
        var stack = new Stack<string>();
        foreach (var op in ops)
        {
            if (op.IsLeaf)
            {
                var scope = op.Scope is { Kind: not WhileScope.ScopeKind.Self } s ? $", scope: {s.Text(data)}" : "";
                stack.Push($"{{ {op.Leaf(data, design)}{scope} }}");
                continue;
            }
            var count = op.Code == ConditionCode.Not ? 1 : op.Count;
            if (count < 1 || stack.Count < count)
                return null;
            var parts = new string[count];
            for (var i = count - 1; i >= 0; i--)
                parts[i] = stack.Pop();
            stack.Push(
                op.Code switch
                {
                    ConditionCode.Not => $"{{ not: {parts[0]} }}",
                    ConditionCode.All => count == 1 ? parts[0] : $"[{string.Join(", ", parts)}]",
                    _ => $"{{ any: [{string.Join(", ", parts)}] }}",
                }
            );
        }

        return stack.Count == 1 ? stack.Pop() : null;
    }

    private static IReadOnlyList<string> NamedTraitKeys(GameData data) =>
        [.. ValueEnumerable.Range(0, data.Ids<TraitEntry>().Length).Select(i => data.KeyAt(typeof(TraitEntry), i))];

    // A leaf's own key and value: `has: furious`, `is: factions.goblin`, `stat: joy.value, at_least: 8000`.
    private string Leaf(GameData data, bool design)
    {
        string Bound(long value) => design ? DesignUnits.Stat(value) : DataDump.Number(value);
        var traits = NamedTraitKeys(data);
        return Code switch
        {
            ConditionCode.Has => $"has: {traits[Trait]}",
            ConditionCode.Is => $"is: {data.Shape(Entry.Section!).Key}.{data.KeyAt(Entry.Section!, Entry.Index)}", // !: an Is names an entry
            ConditionCode.Zones => string.Join(
                ", ",
                new[]
                {
                    Range.Min >= 0 ? $"min: {traits[Range.Min]}" : null,
                    Range.Max >= 0 ? $"max: {traits[Range.Max]}" : null,
                }
                    .AsValueEnumerable()
                    .Where(static part => part is not null)
                    .ToArray()
            ),
            _ =>
                $"stat: {Threshold.Stat}, {(Code == ConditionCode.AtLeast ? "at_least" : "below")}: {Bound(Threshold.Bound)}"
                    + (Threshold.Margin == 0 ? "" : $", margin: {Bound(Threshold.Margin)}"),
        };
    }
}

/// <summary>
/// One block of a <c>while</c>'s grants (decision 212): what <see cref="Receiver"/> holds while
/// the condition is true. Made by the loader or a builder's <c>Grant</c>.
/// </summary>
public sealed class WhileGrant
{
    internal WhileGrant(WhileScope receiver, TraitsData traits)
    {
        Receiver = receiver;
        Traits = traits;
    }

    /// <summary>Who holds it: the entity itself by default.</summary>
    internal WhileScope Receiver { get; }

    /// <summary>What it holds: modifiers and named traits (decision 154: what can be gained in play).</summary>
    internal TraitsData Traits { get; }
}

/// <summary>
/// One <c>while</c> (decision 196): each of its <see cref="Grants"/> held by its receiver while
/// <see cref="When"/> is true (decision 212). Written in a block of traits, an entry's or a named trait's.
/// </summary>
public sealed class WhileRule
{
    internal WhileRule(IReadOnlyList<ConditionOp> when, IReadOnlyList<WhileGrant> grants, SourceRange at)
    {
        When = when;
        Grants = grants;
        At = at;
    }

    /// <summary>The condition, in postfix order (decision 204).</summary>
    internal IReadOnlyList<ConditionOp> When { get; }

    /// <summary>What it grants while true, one block a receiver, at least one.</summary>
    internal IReadOnlyList<WhileGrant> Grants { get; }

    /// <summary>Where it's written; nothing for a builder's.</summary>
    internal SourceRange At { get; }

    /// <summary>
    /// True when the sim evaluates it now: its condition reads its subject's own traits, zones,
    /// thresholds and <c>is</c>, or a template's at a scope (c1d, decision 238) but for a threshold
    /// there (no user yet, decision 242), and it grants to its subject only; a grant to another
    /// receiver waits for buildings (decision 242).
    /// </summary>
    internal static bool Evaluated(WhileRule rule) =>
        rule.When.AsValueEnumerable()
            .All(static op =>
                op.Scope is null or { Kind: WhileScope.ScopeKind.Self }
                || op.Code is not (ConditionCode.AtLeast or ConditionCode.Below)
            ) && rule.Grants.AsValueEnumerable().All(static g => g.Receiver.Kind == WhileScope.ScopeKind.Self);

    /// <summary>
    /// True when the sim evaluates it on a type (decision 287): a <c>shared</c> <c>while</c>, or one
    /// of a trait the type holds through <c>shared</c> (decision 331). Its condition reads the
    /// type's traits, zones and <c>is</c>, its own or a template's at a scope, never a threshold (a
    /// type's own stat comes with e1-0d, another scope's with its first user, decision 242), and it
    /// grants to the type only.
    /// </summary>
    internal static bool EvaluatedOnType(WhileRule rule) =>
        rule.When.AsValueEnumerable().All(static op => op.Code is not (ConditionCode.AtLeast or ConditionCode.Below))
        && rule.Grants.AsValueEnumerable().All(static g => g.Receiver.Kind == WhileScope.ScopeKind.Self);

    /// <summary>
    /// The rule's condition as the data writes it, in one line: <c>when { has: furious }</c>; its
    /// thresholds in design units when <paramref name="design"/> (decision 226), else in sim units.
    /// </summary>
    internal string Text(GameData data, bool design) =>
        $"when {ConditionOp.Text(When, data, design) ?? "(broken condition)"}";
}
