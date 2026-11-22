using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Loum.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Loum.Godot.Generators.Injection;

/// <summary>
/// What an engine adds to the injection rules (decision 477): the base type the engine constructs, the member and
/// class marks injection can't live with, and the guard that keeps injection out of its editor. Godot's is
/// <see cref="GodotEngine"/>; a Unity one would inject in <c>Awake</c> instead of a constructor.
/// </summary>
internal interface IEngine
{
    /// <summary>The base type whose objects the engine constructs, by full name: only they get a constructor.</summary>
    string HostType { get; }

    /// <summary>A mark a member can't carry with [Inject], by full name, and the error it gets.</summary>
    (string Attribute, DiagnosticDescriptor Error) ExcludedMember { get; }

    /// <summary>A mark a class with [Inject] members can't carry, by full name, and the error it gets.</summary>
    (string Attribute, DiagnosticDescriptor Error) ExcludedClass { get; }

    /// <summary>The condition under which the generated code injects: the game running, not the editor.</summary>
    string InjectWhen { get; }
}

/// <summary>Godot's rules: a node is constructed by Godot, its editor constructs [Tool] nodes, exports come after.</summary>
internal sealed class GodotEngine : IEngine
{
    public static readonly GodotEngine Instance = new();

    public string HostType => "Godot.Node";

    public (string Attribute, DiagnosticDescriptor Error) ExcludedMember =>
        ("Godot.ExportAttribute", Diagnostics.Exported);

    public (string Attribute, DiagnosticDescriptor Error) ExcludedClass => ("Godot.ToolAttribute", Diagnostics.Tool);

    public string InjectWhen => "!global::Godot.Engine.IsEditorHint()";
}

/// <summary>How the class's parameterless constructor comes about.</summary>
internal enum ConstructorKind
{
    /// <summary>The class declares none: the generator writes it.</summary>
    Generated,

    /// <summary>The class declares it <c>partial</c>, with no body: the generator writes its body.</summary>
    Partial,

    /// <summary>The class writes its own: it calls the generated <c>InjectDependencies()</c>.</summary>
    Own,
}

/// <summary>A place in a source file, kept by value so the incremental pipeline can compare it.</summary>
internal readonly record struct Place(string Path, TextSpan Span, LinePositionSpan Lines)
{
    public static Place Of(Location location) =>
        new(location.SourceTree?.FilePath ?? "", location.SourceSpan, location.GetLineSpan().Span);

    public Location ToLocation() => Location.Create(Path, Span, Lines);
}

/// <summary>An error to report, by value.</summary>
internal sealed record Problem(DiagnosticDescriptor Descriptor, Place Place, string Argument)
{
    public Diagnostic ToDiagnostic() => Diagnostic.Create(Descriptor, Place.ToLocation(), Argument);
}

/// <summary>
/// What the generator writes for an injected class: its file's name, its name and nesting, and how its constructor
/// comes about. No place in a file: a code edit that only moves the class doesn't rewrite it.
/// </summary>
internal sealed record InjectedSource(
    string HintName,
    string? Namespace,
    EquatableArray<string> Containers,
    string Declaration,
    string Name,
    ConstructorKind Constructor,
    string PartialModifiers
);

/// <summary>
/// A class with [Inject] members the engine constructs: what's wrong with it, where it is, and what's written for it,
/// null when nothing is (a broken rule, or a base class that injects for it).
/// </summary>
internal sealed record InjectedClass(
    string FullName,
    string Name,
    Place Place,
    EquatableArray<Problem> Problems,
    InjectedSource? Source
);

/// <summary>Finds a class's injection: the engine-agnostic rules, then the engine's own.</summary>
internal static class InjectedClasses
{
    /// <summary>The attribute that marks a member to inject.</summary>
    public const string Inject = "Loum.Presentation.InjectAttribute";

    /// <summary>
    /// The class a marked member belongs to, described; null when the engine doesn't construct it (a class the
    /// composition builds gets its members filled by Pure.DI alone), or when the mark is on a constructor's parameter,
    /// which Pure.DI's builders don't fill.
    /// </summary>
    public static InjectedClass? Describe(ISymbol marked, IEngine engine, CancellationToken token)
    {
        if (
            marked is IParameterSymbol
            {
                ContainingSymbol: IMethodSymbol
                {
                    MethodKind: not (MethodKind.Ordinary or MethodKind.ExplicitInterfaceImplementation)
                }
            }
        )
        {
            return null;
        }

        var type = marked switch
        {
            IParameterSymbol parameter => parameter.ContainingSymbol.ContainingType,
            _ => marked.ContainingType,
        };
        if (type is null || type.TypeKind != TypeKind.Class || !DerivesFrom(type, engine.HostType))
            return null;
        token.ThrowIfCancellationRequested();

        var problems = new List<Problem>();
        var place = PlaceOf(type);

        foreach (var member in type.GetMembers().Where(IsMarked))
        {
            if (HasAttribute(member, engine.ExcludedMember.Attribute))
                problems.Add(new Problem(engine.ExcludedMember.Error, PlaceOf(member), $"{type.Name}.{member.Name}"));
            if (Unassignable(member) is { } reason)
            {
                problems.Add(
                    new Problem(Diagnostics.Unassignable, PlaceOf(member), $"{type.Name}.{member.Name} {reason}")
                );
            }
        }

        if (HasAttribute(type, engine.ExcludedClass.Attribute))
            problems.Add(new Problem(engine.ExcludedClass.Error, place, type.Name));

        // A base class with [Inject] members injects for the whole object: its constructor builds up the runtime
        // type, so this class writes nothing of its own.
        var injectedBase = Bases(type).Any(baseType => baseType.GetMembers().Any(IsMarked));

        var containers = Containers(type);
        var primary = PrimaryConstructor(type);
        if (!injectedBase)
        {
            if (!IsPartial(type) || !containers.All(IsPartial))
                problems.Add(new Problem(Diagnostics.NotPartial, place, type.Name));
            if (type.IsFileLocal)
                problems.Add(new Problem(Diagnostics.FileLocal, place, type.Name));
            if (primary)
                problems.Add(new Problem(Diagnostics.PrimaryConstructor, place, type.Name));
        }

        var (constructor, modifiers, ownWithoutCall) = Constructor(type);
        // A primary constructor has no body to call it from: its own error says so.
        if (!injectedBase && !primary && ownWithoutCall is { } own)
            problems.Add(new Problem(Diagnostics.ConstructorWithoutInjection, own, type.Name));

        // A broken rule is an error, and nothing is written for the class.
        var source =
            injectedBase || problems.Count > 0
                ? null
                : new InjectedSource(
                    HintName(type),
                    type.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() : null,
                    new EquatableArray<string>(containers.Select(Declaration).ToImmutableArray()),
                    Declaration(type),
                    type.Name,
                    constructor,
                    modifiers
                );
        return new InjectedClass(
            type.ToDisplayString(),
            type.Name,
            place,
            new EquatableArray<Problem>(problems.ToImmutableArray()),
            source
        );
    }

    /// <summary>Whether a member, or one of a method's parameters, is marked [Inject].</summary>
    public static bool IsMarked(ISymbol member) =>
        HasAttribute(member, Inject)
        || member switch
        {
            IMethodSymbol { MethodKind: MethodKind.Ordinary or MethodKind.ExplicitInterfaceImplementation } method =>
                method.Parameters.Any(parameter => HasAttribute(parameter, Inject)),
            IPropertySymbol { IsIndexer: true } indexer => indexer.Parameters.Any(parameter =>
                HasAttribute(parameter, Inject)
            ),
            _ => false,
        };

    /// <summary>Whether every declaration of the type says partial.</summary>
    public static bool IsPartial(INamedTypeSymbol type) =>
        type.DeclaringSyntaxReferences.Length > 0
        && type.DeclaringSyntaxReferences.All(reference =>
            reference.GetSyntax() is TypeDeclarationSyntax declaration
            && declaration.Modifiers.Any(SyntaxKind.PartialKeyword)
        );

    /// <summary>"partial class Name&lt;T&gt;", as a part of the type is declared.</summary>
    public static string Declaration(INamedTypeSymbol type)
    {
        var keyword = type switch
        {
            { IsRecord: true, TypeKind: TypeKind.Struct } => "record struct",
            { IsRecord: true } => "record",
            { TypeKind: TypeKind.Struct } => "struct",
            { TypeKind: TypeKind.Interface } => "interface",
            _ => "class",
        };
        var parameters =
            type.TypeParameters.Length == 0 ? "" : $"<{string.Join(", ", type.TypeParameters.Select(p => p.Name))}>";
        return $"partial {keyword} {type.Name}{parameters}";
    }

    /// <summary>The type's containers, outermost first.</summary>
    public static ImmutableArray<INamedTypeSymbol> Containers(INamedTypeSymbol type)
    {
        var containers = ImmutableArray.CreateBuilder<INamedTypeSymbol>();
        for (var current = type.ContainingType; current is not null; current = current.ContainingType)
            containers.Insert(0, current);
        return containers.ToImmutable();
    }

    /// <summary>Where the symbol is first declared.</summary>
    public static Place PlaceOf(ISymbol symbol) =>
        Place.Of(symbol.Locations.FirstOrDefault(location => location.IsInSource) ?? Location.None);

    // A file name for the type's part: metadata names (Door`1), no character AddSource refuses.
    private static string HintName(INamedTypeSymbol type)
    {
        var names = Containers(type).Select(container => container.MetadataName).Append(type.MetadataName);
        var ns = type.ContainingNamespace is { IsGlobalNamespace: false } containing
            ? containing.ToDisplayString() + "."
            : "";
        return ns + string.Join(".", names).Replace('`', '_') + ".Inject.g.cs";
    }

    private static bool HasAttribute(ISymbol symbol, string fullName) =>
        symbol
            .GetAttributes()
            .Any(attribute =>
                attribute.AttributeClass is { } attributeClass
                && (
                    attributeClass.ToDisplayString() == fullName
                    || Bases(attributeClass).Any(b => b.ToDisplayString() == fullName)
                )
            );

    private static bool DerivesFrom(INamedTypeSymbol type, string fullName) =>
        Bases(type).Any(baseType => baseType.OriginalDefinition.ToDisplayString() == fullName);

    private static IEnumerable<INamedTypeSymbol> Bases(INamedTypeSymbol type)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
            yield return current;
    }

    // Why Pure.DI won't fill a marked member, which would stay null: it fills only internal and public instance
    // members (its Semantic.IsAccessible), a property through a setter as visible, after Godot's constructor; null
    // when it will.
    private static string? Unassignable(ISymbol member)
    {
        const string Private =
            "isn't internal or public, and Pure.DI fills only those: make it internal, or keep the storage private and "
            + "assign it from an [Inject] internal method";
        if (member.IsStatic)
            return "is static, and [Inject] fills a node's own members: make it an instance member";
        if (
            member
            is IPropertySymbol { ExplicitInterfaceImplementations.Length: > 0 }
                or IMethodSymbol { MethodKind: MethodKind.ExplicitInterfaceImplementation }
        )
        {
            return "is an explicit interface implementation, which Pure.DI can't reach: inject an internal member, "
                + "and implement the interface with it";
        }

        var visible = member.DeclaredAccessibility is Accessibility.Internal or Accessibility.Public;
        return member switch
        {
            IMethodSymbol => visible ? null : "is a method Pure.DI can't call: make it internal",
            IFieldSymbol { IsReadOnly: true } =>
                "is readonly, which C# assigns only during construction, and Pure.DI fills a node after Godot's "
                    + "constructor: drop readonly",
            IFieldSymbol => visible ? null : Private,
            IPropertySymbol { IsIndexer: true } =>
                "is an indexer, which Pure.DI doesn't fill: use a property or a method",
            IPropertySymbol { SetMethod: null or { IsInitOnly: true } } =>
                "has no setter, or an init one, and Pure.DI fills a node after Godot's constructor: give it a set",
            IPropertySymbol when !visible => Private,
            // The composition is in the node's assembly: a protected internal setter is as reachable as an
            // internal one.
            IPropertySymbol
            {
                SetMethod.DeclaredAccessibility: not (
                    Accessibility.Internal
                    or Accessibility.Public
                    or Accessibility.ProtectedOrInternal
                ),
            } => "has a setter less visible than it, which Pure.DI can't call: make the setter internal",
            _ => null,
        };
    }

    // A primary constructor's declaration is the type's own.
    private static bool PrimaryConstructor(INamedTypeSymbol type) =>
        type.InstanceConstructors.Any(constructor =>
            constructor.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax() is TypeDeclarationSyntax)
        );

    // How the parameterless constructor comes about; for one the class writes, where it is when it doesn't call
    // InjectDependencies().
    private static (ConstructorKind Kind, string Modifiers, Place? OwnWithoutCall) Constructor(INamedTypeSymbol type)
    {
        var parameterless = type.InstanceConstructors.FirstOrDefault(c =>
            c.Parameters.Length == 0 && !c.IsImplicitlyDeclared
        );
        if (parameterless is null)
            return (ConstructorKind.Generated, "public", null);

        // A partial constructor is two declarations, the defining one and the one with the body, each its own symbol.
        var declarations = parameterless
            .DeclaringSyntaxReferences.Concat(
                parameterless.PartialImplementationPart?.DeclaringSyntaxReferences
                    ?? ImmutableArray<SyntaxReference>.Empty
            )
            .Select(reference => reference.GetSyntax())
            .OfType<ConstructorDeclarationSyntax>()
            .ToList();
        var bodies = declarations.Where(d => d.Body is not null || d.ExpressionBody is not null).ToList();
        if (
            bodies.Count == 0
            && declarations.FirstOrDefault(d => d.Modifiers.Any(SyntaxKind.PartialKeyword)) is { } partial
        )
        {
            var modifiers = string.Join(
                " ",
                partial.Modifiers.Where(m => !m.IsKind(SyntaxKind.PartialKeyword)).Select(m => m.Text)
            );
            return (ConstructorKind.Partial, modifiers, null);
        }

        var calls = bodies.Any(body =>
            body.DescendantNodes()
                .OfType<InvocationExpressionSyntax>()
                .Any(invocation =>
                    invocation.Expression switch
                    {
                        IdentifierNameSyntax name => name.Identifier.Text == "InjectDependencies",
                        MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } access => access
                            .Name
                            .Identifier
                            .Text == "InjectDependencies",
                        _ => false,
                    }
                )
        );
        return (ConstructorKind.Own, "", calls ? null : PlaceOf(parameterless));
    }
}
