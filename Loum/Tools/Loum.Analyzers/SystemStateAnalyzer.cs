using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Loum.Analyzers;

/// <summary>
/// A system holds no state of its own (decisions 386 and 394): what it keeps in a field a load would
/// lose, silently. So on anything implementing <c>Loum.Core.ISystem</c>, or a class it derives from,
/// LOUM2003 refuses what can change between two ticks: a field that isn't <c>readonly</c>, an auto
/// property with a setter, a field or get-only property holding an array or a collection anyone can
/// write to, a tuple holding one, a field-like event, whose subscribers are a list, and a primary
/// constructor's parameter used past construction, which is a field C# never makes
/// <c>readonly</c>. <c>[NotSimState("why")]</c>, with a reason, says one isn't sim state, as a buffer
/// isn't; an event takes no mark. A <c>readonly</c> field of any other type passes: a query, an id,
/// an event reader, a service. Left to review (CSharpRules S1): what a class of Loum's keeps inside
/// itself, and the fields of a base class in another assembly, which the compiler doesn't show.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SystemStateAnalyzer : DiagnosticAnalyzer
{
    private const string SystemInterface = "Loum.Core.ISystem";
    private const string Mark = "Loum.Core.NotSimStateAttribute";

    /// <summary>LOUM2003: a system's field that could hold sim state.</summary>
    public static readonly DiagnosticDescriptor Holds = new(
        "LOUM2003",
        "A system holds no state of its own",
        "{0} of system '{1}' can change between two ticks, and a load would lose it (decisions 386 and 394): keep sim state in a component, or mark it [NotSimState(\"why\")] if it's a buffer or fixed at setup",
        "Loum.State",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Holds);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            // Loum's own: another assembly declaring the same names neither turns the rule on nor off.
            var compilation = start.Compilation;
            var system = compilation
                .GetTypesByMetadataName(SystemInterface)
                .FirstOrDefault(type => type.ContainingAssembly.Name == "Loum");
            var mark = compilation
                .GetTypesByMetadataName(Mark)
                .FirstOrDefault(type => type.ContainingAssembly.Name == "Loum");
            if (system is null || mark is null)
                return; // Loum isn't referenced: no system to check
            var known = new Known(
                system,
                mark,
                compilation.GetTypeByMetadataName("System.Collections.ICollection"),
                compilation.GetTypeByMetadataName("System.Collections.Generic.ICollection`1"),
                compilation.GetTypeByMetadataName("System.Memory`1"),
                compilation.GetTypeByMetadataName("System.Collections.Generic.PriorityQueue`2")
            );
            start.RegisterSymbolAction(type => CheckType(type, known), SymbolKind.NamedType);
        });
    }

    private sealed class Known(
        INamedTypeSymbol system,
        INamedTypeSymbol mark,
        INamedTypeSymbol? collection,
        INamedTypeSymbol? collectionOf,
        INamedTypeSymbol? memory,
        INamedTypeSymbol? priorityQueue
    )
    {
        public bool IsSystem(ITypeSymbol type) => type.AllInterfaces.Contains(system, SymbolEqualityComparer.Default);

        // The mark with a reason: an empty one says nothing to whoever reviews it.
        public bool IsMarked(ISymbol symbol) =>
            symbol
                .GetAttributes()
                .Any(attribute =>
                    SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, mark)
                    && attribute.ConstructorArguments.FirstOrDefault().Value is string why
                    && !string.IsNullOrWhiteSpace(why)
                );

        // An array, a tuple holding something writable, or a collection anyone holding it can write
        // to; what says it's read-only (an IReadOnlyList, a ReadOnlyCollection), and what can't change
        // (System.Collections.Immutable, Frozen), isn't.
        public bool IsWritableCollection(ITypeSymbol type)
        {
            if (type is IArrayTypeSymbol)
                return true;
            if (type is INamedTypeSymbol { IsTupleType: true } tuple)
                return tuple.TupleElements.Any(element => IsWritableCollection(element.Type));
            if (IsReadOnlyByType(type))
                return false;
            if (
                SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, memory)
                || SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, priorityQueue)
            )
            {
                return true;
            }
            var all = type.AllInterfaces.AsEnumerable();
            if (type is INamedTypeSymbol { TypeKind: TypeKind.Interface } self)
                all = all.Append(self);
            return all.Any(i =>
                SymbolEqualityComparer.Default.Equals(i, collection)
                || SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, collectionOf)
            );
        }

        // A type of those namespaces itself: a builder nested in one is as writable as a list.
        private static bool IsReadOnlyByType(ITypeSymbol type)
        {
            if (type.ContainingType is not null)
                return false;
            var space = type.ContainingNamespace?.ToDisplayString();
            return space is "System.Collections.Immutable" or "System.Collections.Frozen"
                || (
                    space == "System.Collections.ObjectModel"
                    && type.Name.StartsWith("ReadOnly", StringComparison.Ordinal)
                );
        }
    }

    // Its own fields, and those of the classes it derives from that aren't systems themselves: those
    // that are report for themselves.
    private static void CheckType(SymbolAnalysisContext context, Known known)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (!known.IsSystem(type))
            return;
        for (var at = type; at is not null && at.Locations.Any(l => l.IsInSource); at = at.BaseType)
        {
            if (!SymbolEqualityComparer.Default.Equals(at, type) && known.IsSystem(at))
                break;
            foreach (var member in at.GetMembers())
                Check(context, member, type, known);
        }
    }

    private static void Check(SymbolAnalysisContext context, ISymbol member, INamedTypeSymbol system, Known known)
    {
        // A field-like event: the compiler keeps its field out of the members, and it takes no mark.
        if (member is IEventSymbol { AddMethod.IsImplicitlyDeclared: true })
        {
            Report(context, member, "A field-like event", system);
            return;
        }
        if (member is not IFieldSymbol { IsConst: false } field)
            return;
        // A primary constructor's parameter used in a member: a field C# makes, never readonly.
        var parameter = CapturedBy(field);
        if (parameter is not null)
        {
            if (!known.IsMarked(parameter))
                Report(context, parameter, "A primary constructor's parameter used in a member", system);
            return;
        }
        var holder = (ISymbol?)field.AssociatedSymbol ?? field;
        if (known.IsMarked(field) || known.IsMarked(holder))
            return;
        if (!field.IsReadOnly)
            Report(context, holder, "A field that isn't readonly", system);
        else if (known.IsWritableCollection(field.Type))
            Report(context, holder, "An array or collection", system);
    }

    // The parameter a field holds, when the compiler made it for one: it has no property or event,
    // and its parameter's name.
    private static IParameterSymbol? CapturedBy(IFieldSymbol field)
    {
        if (!field.IsImplicitlyDeclared || field.AssociatedSymbol is not null)
            return null;
        foreach (var constructor in field.ContainingType.InstanceConstructors)
        {
            foreach (var parameter in constructor.Parameters)
            {
                if (field.Name == $"<{parameter.Name}>P")
                    return parameter;
            }
        }
        return null;
    }

    private static void Report(SymbolAnalysisContext context, ISymbol what, string kind, INamedTypeSymbol system) =>
        context.ReportDiagnostic(
            Diagnostic.Create(Holds, what.Locations.FirstOrDefault(), $"{kind}, '{what.Name}',", system.Name)
        );
}
