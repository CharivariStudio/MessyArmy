using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Loum.Analyzers;

/// <summary>
/// A query's handler is read-only (decision 517): a query is asked on one machine and never sent to another, so an
/// answer that changed the sim would make the peers of a lockstep game part. In every method implementing
/// <c>Loum.Core.IQueryHandler&lt;TQuery, TAnswer&gt;.Answer</c>, its lambdas and local functions among it: LOUM2007
/// refuses a use of a query declared with a write term (<c>[Write&lt;T&gt;]</c>); LOUM2008 a call marked
/// <c>[ChangesSim]</c>, Loum's spawning, jobs and events, a game's own (Messy's walks); LOUM2009 a random draw, any
/// call on <c>SimRandom</c> or <c>KeyedRandom</c>. A method the handler calls is its own: what it does is reviewed.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class QueryReadOnlyAnalyzer : DiagnosticAnalyzer
{
    private const string Category = "Loum.Determinism";

    /// <summary>LOUM2007: a query's handler uses a query that writes.</summary>
    public static readonly DiagnosticDescriptor WriteTerm = new(
        "LOUM2007",
        "A query's handler uses no query that writes",
        "{0} answers a query, which changes nothing in the sim (decision 517), but uses {1}, which has a write term: read with a query of [Read] terms",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>LOUM2008: a query's handler makes a call that changes the sim.</summary>
    public static readonly DiagnosticDescriptor Changes = new(
        "LOUM2008",
        "A query's handler makes no call that changes the sim",
        "{0} answers a query, which changes nothing in the sim (decision 517), but calls {1}, which does: spawn, assign, walk or publish from a command's handler or a system's pass",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>LOUM2009: a query's handler draws a random number.</summary>
    public static readonly DiagnosticDescriptor Draw = new(
        "LOUM2009",
        "A query's handler draws no random number",
        "{0} answers a query, which changes nothing in the sim (decision 517), but draws from {1}: a draw moves its stream on, so answer from what the sim holds",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(WriteTerm, Changes, Draw);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var handler = start.Compilation.GetTypeByMetadataName("Loum.Core.IQueryHandler`2");
            if (handler is null)
                return; // no query can be answered here
            var marks = new Marks(
                handler,
                start.Compilation.GetTypeByMetadataName("Loum.Ecs.WriteAttribute`1"),
                start.Compilation.GetTypeByMetadataName("Loum.Core.ChangesSimAttribute"),
                start.Compilation.GetTypeByMetadataName("Loum.Core.SimRandom"),
                start.Compilation.GetTypeByMetadataName("Loum.Core.KeyedRandom")
            );
            start.RegisterOperationBlockStartAction(block =>
            {
                if (block.OwningSymbol is not IMethodSymbol method || !Answers(method, marks.Handler))
                    return;
                block.RegisterOperationAction(
                    use => Check(use, method, marks),
                    OperationKind.Invocation,
                    OperationKind.FieldReference,
                    OperationKind.PropertyReference,
                    OperationKind.LocalReference,
                    OperationKind.ParameterReference,
                    OperationKind.MethodReference
                );
            });
        });
    }

    // Whether the method implements a query handler's Answer, for any query.
    private static bool Answers(IMethodSymbol method, INamedTypeSymbol handler)
    {
        if (method.Name != "Answer" && method.ExplicitInterfaceImplementations.Length == 0)
            return false;
        foreach (var implemented in method.ContainingType.AllInterfaces)
        {
            if (!SymbolEqualityComparer.Default.Equals(implemented.OriginalDefinition, handler))
                continue;
            foreach (var member in implemented.GetMembers("Answer"))
            {
                if (
                    SymbolEqualityComparer.Default.Equals(
                        method.ContainingType.FindImplementationForInterfaceMember(member),
                        method
                    )
                )
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static void Check(OperationAnalysisContext context, IMethodSymbol method, Marks marks)
    {
        var where = $"{method.ContainingType.Name}.{method.Name}";
        switch (context.Operation)
        {
            case IInvocationOperation call:
                var target = call.TargetMethod;
                if (marks.Changes is not null && Marked(target, marks.Changes))
                {
                    Report(context, Changes, where, $"{target.ContainingType.Name}.{target.Name}");
                }
                else if (Is(target.ContainingType, marks.SimRandom) || Is(target.ContainingType, marks.KeyedRandom))
                {
                    Report(context, Draw, where, $"{target.ContainingType.Name}.{target.Name}");
                }
                else if (target.IsStatic && WriteQuery(target.ContainingType, marks.Write) is { } built)
                {
                    Report(context, WriteTerm, where, built.Name); // its Build
                }
                break;
            case IMethodReferenceOperation reference
                when marks.Changes is not null && Marked(reference.Method, marks.Changes):
                Report(context, Changes, where, $"{reference.Method.ContainingType.Name}.{reference.Method.Name}");
                break;
            case IMethodReferenceOperation:
                break;
            default:
                if (WriteQuery(context.Operation.Type, marks.Write) is { } query)
                    Report(context, WriteTerm, where, query.Name);
                break;
        }
    }

    private static void Report(
        OperationAnalysisContext context,
        DiagnosticDescriptor rule,
        string where,
        string what
    ) => context.ReportDiagnostic(Diagnostic.Create(rule, context.Operation.Syntax.GetLocation(), where, what));

    // A method marked [ChangesSim], or the definition of one so marked (a generic one's).
    private static bool Marked(IMethodSymbol method, INamedTypeSymbol changes) =>
        method
            .OriginalDefinition.GetAttributes()
            .Any(attribute => SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, changes));

    private static bool Is(ITypeSymbol? type, INamedTypeSymbol? expected) =>
        expected is not null && SymbolEqualityComparer.Default.Equals(type?.OriginalDefinition, expected);

    // The type when it's a query declared with a write term; null otherwise. Its rows and chunks come from it, so the
    // query's own use is the one refused.
    private static INamedTypeSymbol? WriteQuery(ITypeSymbol? type, INamedTypeSymbol? write) =>
        write is not null
        && type is INamedTypeSymbol query
        && query
            .GetAttributes()
            .Any(attribute =>
                SymbolEqualityComparer.Default.Equals(attribute.AttributeClass?.OriginalDefinition, write)
            )
            ? query
            : null;

    // What the rules look for, from the compilation.
    private sealed class Marks(
        INamedTypeSymbol handler,
        INamedTypeSymbol? write,
        INamedTypeSymbol? changes,
        INamedTypeSymbol? simRandom,
        INamedTypeSymbol? keyedRandom
    )
    {
        public INamedTypeSymbol Handler { get; } = handler;
        public INamedTypeSymbol? Write { get; } = write;
        public INamedTypeSymbol? Changes { get; } = changes;
        public INamedTypeSymbol? SimRandom { get; } = simRandom;
        public INamedTypeSymbol? KeyedRandom { get; } = keyedRandom;
    }
}
