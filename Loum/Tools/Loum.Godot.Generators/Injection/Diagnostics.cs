using Microsoft.CodeAnalysis;

namespace Loum.Godot.Generators.Injection;

/// <summary>
/// The injection generator's errors (decisions 477 and 486): each says what's wrong and what to do. Ids LOUM1401 and up, listed
/// in AnalyzerReleases.Unshipped.md.
/// </summary>
internal static class Diagnostics
{
    private const string Category = "Loum.Injection";

    public static readonly DiagnosticDescriptor NotPartial = new(
        "LOUM1401",
        "An injected node is partial",
        "{0} has [Inject] members or [ProvideToScene], so its constructor is generated: declare it partial, and each class it's nested in",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor Exported = new(
        "LOUM1402",
        "An injected member isn't exported",
        "{0} is both [Inject] and [Export]: Godot sets an exported value after the constructor, over what was injected; keep one of the two",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor Tool = new(
        "LOUM1403",
        "An injected node isn't a tool",
        "{0} is a [Tool] with [Inject] members or [ProvideToScene]: the editor would construct it, and injection and providing only run in the game; take its services another way",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor ConstructorWithoutInjection = new(
        "LOUM1404",
        "A node's own constructor calls InjectDependencies",
        "{0} declares its parameterless constructor, so none is generated: call InjectDependencies() in it (its [Inject] members and what it provides to its scene), or declare it 'public partial {0}();' and the generator writes it",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor NoComposition = new(
        "LOUM1405",
        "An assembly with injected nodes names its composition",
        "{0} has [Inject] members, but the assembly names no composition: add [assembly: Loum.Presentation.LoumComposition(typeof(Composition))] beside the Pure.DI setup",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor FileLocal = new(
        "LOUM1407",
        "An injected node isn't file-local",
        "{0} is file-local, so what's generated for it can't be written in another file: declare it internal or public",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor PrimaryConstructor = new(
        "LOUM1408",
        "An injected node has no primary constructor",
        "{0} has a primary constructor: Godot constructs a node with no argument, so mark what it needs [Inject] instead",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor Unassignable = new(
        "LOUM1409",
        "An injected member is one Pure.DI fills",
        "{0}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor NotProvided = new(
        "LOUM1410",
        "A node provides to its scene what it is",
        "{0}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor FromScene = new(
        "LOUM1411",
        "A member injected from its scene is a partial get-only property of a partial node",
        "{0}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor CompositionNotPartial = new(
        "LOUM1406",
        "The composition is a partial class of the assembly",
        "{0}, which [LoumComposition] names, must be a partial class (not a record) declared in this assembly, in partial classes if nested: the generator writes its Shared instance into it",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
}
