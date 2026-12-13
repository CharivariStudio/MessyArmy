using Microsoft.CodeAnalysis;

namespace Loum.Generators.Queries;

/// <summary>
/// The query generator's errors (LOUM1101 and up; the component generator's are LOUM1001 and up):
/// each says what's wrong and what to do. Listed in AnalyzerReleases.Unshipped.md.
/// </summary>
internal static class Diagnostics
{
    private const string Category = "Loum.Queries";

    public static readonly DiagnosticDescriptor NotReadonlyPartialStruct = new(
        "LOUM1101",
        "A query is a readonly partial struct",
        "{0} declares a query: make it a readonly partial struct, not generic, with its terms on one part, nested only in partial non-generic types (decision 48)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor Unmarked = new(
        "LOUM1102",
        "A query's component is marked",
        "{1}, a term of {0}, carries none of [Fixed], [State], [Derived], [SharedFixed], [SharedState], [Tag] or [Sparse] (decisions 42, 259 and 382): mark it",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor WriteNotState = new(
        "LOUM1103",
        "A query writes [State] or [Derived] only",
        "{0} writes {1}, a [{2}]: a query writes [State] and [Derived] components only (decisions 42 and 382); read it, or change a [SharedState] with SetShared",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor ReadsTag = new(
        "LOUM1104",
        "A tag has no data to read",
        "{0} reads or writes {1}, a [Tag], which holds no data: use With<{1}> or Without<{1}>",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor BadName = new(
        "LOUM1105",
        "A target or name is an identifier",
        "{0} uses \"{1}\": a target is \"$name\" (a variable) or \"name\" (a fixed target), and a Name is an identifier, letters, digits and _",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor LoneVariable = new(
        "LOUM1106",
        "A variable links two terms",
        "{0} uses ${1} in one term only: a variable makes several terms match the same target; check its spelling, or use a fixed target",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor TooMany = new(
        "LOUM1107",
        "A query has at most 16 terms and 8 variables",
        "{0} has {1}: a query has at most 16 terms and 8 variables (LOUM_MAX_TERMS, LOUM_MAX_VARS)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor SameName = new(
        "LOUM1108",
        "A query's chunk and row members have different names",
        "{0} would have two chunk or row members or Build parameters named {1} (Chunk, Row, Count, Entities, Entity, world and object's own members are taken): give one term a Name, or rename the target",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor UnboundVariable = new(
        "LOUM1110",
        "A variable is bound by a term that must match",
        "{0} uses ${1} only in optional or Without terms: Flecs binds a variable only through a term that must match (Read, Write or With); add one, or use a fixed target",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor StatTerm = new(
        "LOUM1111",
        "A stat is read or written, with its target",
        "{0} uses Bounded in a With, Without or optional term, or without a target: a stat is a Read or a Write, paired with its key (\"$need\" or \"hunger\"), as its columns are pairs (decision 150)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor SparseTerm = new(
        "LOUM1112",
        "A query never names a sparse component",
        "{0} names {1}, a [Sparse] component: it's kept apart from the tables and looked up on its entity, on the sim's thread, never queried (decisions 182 and 259)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor HeldTerm = new(
        "LOUM1113",
        "A named trait or a tag held as bits is one term with no target",
        "{0} names {1} with a target: a named trait's component, or a [Tag] held as bits, is one term matching what holds it, its stats read by name (decision 511); write it with no target",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor ReadsStatlessTrait = new(
        "LOUM1114",
        "A trait with no stats has no data to read",
        "{0} reads or writes {1}, a named trait with no stats: its component is its presence alone (decision 511); use With<{1}> or Without<{1}>",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor ActiveNotJob = new(
        "LOUM1115",
        "Active<T> names a job's component",
        "{0} names Active<{1}>, but {1} isn't a job's component: a [State, Job(Jobs.X)] implementing Loum.Core.IJob, whose running units the term matches (decision 513)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor ActiveNoLayer = new(
        "LOUM1116",
        "Active<T> takes its job's layer from the handle its [Job] names",
        "{0} names Active<{1}>, but {1}'s [Job] names no handle marked with its layer: name it by the constant the bake writes, [Job(Jobs.X)], whose [HeldOn] gives the layer's bit, and build again if the data changed (decision 513)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor NothingMustMatch = new(
        "LOUM1109",
        "A query has a term that must match",
        "{0} has only optional and Without terms: it would match every entity with no component; add a Read, Write or With term",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
}
