using Microsoft.CodeAnalysis;

namespace Loum.Generators.Components;

/// <summary>
/// The component generator's errors: each says what's wrong and what to do. Ids LOUM1001 and up are
/// the generators' (the analyzers use LOUM0001 and up); listed in AnalyzerReleases.Unshipped.md.
/// </summary>
internal static class Diagnostics
{
    private const string Category = "Loum.Components";

    public static readonly DiagnosticDescriptor TwoMarks = new(
        "LOUM1001",
        "A component has one mark",
        "{0} has several marks, {1}: a component is exactly one of [Fixed], [State], [Derived], [SharedFixed], [SharedState], [Tag] or [Sparse] (decisions 42, 259 and 382), an event [HookEvent] or Loum's own [SavedEvent]",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor NotUnmanaged = new(
        "LOUM1002",
        "A component holds plain data only",
        "{0} holds a reference or a managed type, or is a ref struct: a component's fields are integers, Entity or other unmanaged structs, since Flecs stores it as raw bytes",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor TagWithFields = new(
        "LOUM1003",
        "A tag has no fields",
        "{0} is a [Tag], so it has no data, but it declares fields: remove them, or mark it [State] or [Fixed]",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor Generic = new(
        "LOUM1004",
        "A component is not generic",
        "{0} is generic, or nested in a generic type: a component is one concrete struct, registered once",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor NotAccessible = new(
        "LOUM1005",
        "A component is visible to its assembly",
        "{0} is private, protected or file-local: the generated registration can't name it; make it internal or public",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor DerivedOutsideEngine = new(
        "LOUM1006",
        "A [Derived] is the engine's",
        "{0} is a [Derived] outside the engine: a save leaves it out and nothing would rebuild it, so it would load as zero (decision 382); mark it [State], which a save keeps",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor Undescribable = new(
        "LOUM1007",
        "A save describes what it holds",
        "{0} is saved, but a save can't describe {1}: its field list holds integers, floats, bools, enums, Entity, Ref<T>, GaugeRef, ZoneRef, EffectRef and structs of this assembly's or Loum's in plain order (decision 387); change the field, or for a component play never changes, mark it [Fixed]",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor TableRow = new(
        "LOUM1009",
        "A table's row holds numbers and Refs, with no gap",
        "{0} is a saved table's row, but holds {1} (decision 449): a row's fields are integers, floats, bools, enums, Ref<T> and structs of them, one after another with no padding, so the same rows write the same bytes; move or change the field",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor BadVersion = new(
        "LOUM1008",
        "A save version starts at 1",
        "{0} says Version = {1}: a component's or event's version starts at 1, the default, and is bumped by hand when a value's meaning changes (decision 376)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
}
