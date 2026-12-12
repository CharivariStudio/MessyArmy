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

    public static readonly DiagnosticDescriptor BitsNotTag = new(
        "LOUM1010",
        "Only a tag is stored as bits",
        "{0} is a [{1}] with Storage = Storage.Bits: only a [Tag] may be held as a bit (decision 511), a component with fields holding values a bit can't; drop the Storage, or make it a [Tag]",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor GrantsNotTrait = new(
        "LOUM1011",
        "A grant names a named trait's component",
        "{0} names {1}, which isn't a named trait's component: [Grants<T>] and [TraitStorage<T>] name a [TraitComponent] struct the bake writes from the data (decision 511)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor GrantedWithStats = new(
        "LOUM1012",
        "A granted trait has no stats",
        "{0} grants {1}, a trait with stats ({2}): a granted trait's columns would come and go in play, so a trait with stats isn't granted for now (decision 511); grant a trait without stats, or give {1} to the units that need it through their template",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor GrantsOnKind = new(
        "LOUM1013",
        "A tag or a state grants a trait",
        "{0} is a [{1}]: only a [Tag] or a [State] grants a named trait (decision 511), what a unit gains and loses in play",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor TraitShape = new(
        "LOUM1014",
        "A trait's component is a top-level readonly partial struct",
        "{0} is a [TraitComponent], which the generator writes its stats into: a readonly partial struct in a namespace, as the bake writes it (decision 511)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor JobShape = new(
        "LOUM1015",
        "A job's component is a [State] implementing IJob",
        "{0} is a [Job], the component a unit holds while on a job: a [State] implementing Loum.Core.IJob, its fields the job's own and its Target what it works on (decision 512)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor JobKey = new(
        "LOUM1016",
        "A job's key is a snake_case word",
        "{0}'s [Job] names `{1}`, which no entry of `jobs:` can be: a job's key is snake_case (decision 131), the constant the bake writes, `[Job(Jobs.Build)]` (decision 512)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor LayerShape = new(
        "LOUM1017",
        "A job layer's bit is a [Tag] held as bits",
        "{0} is a [JobLayer], the bit set on a unit whose active job is on that layer: a [Tag(Storage = Storage.Bits)], as the bake writes it, Active.Task (decision 513)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor LayerKey = new(
        "LOUM1018",
        "A job layer's key is a snake_case word",
        "{0}'s [JobLayer] names `{1}`, which no layer of `jobs.layers` can be: a layer's key is snake_case (decisions 131 and 513)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
}
