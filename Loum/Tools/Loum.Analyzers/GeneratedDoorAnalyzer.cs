using System.Collections.Immutable;
using System.ComponentModel;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Loum.Analyzers;

/// <summary>
/// A door for generated code is used only by generated code (decisions 43 and 417, CSharpRules A4). Loum marks such a
/// door <c>[EditorBrowsable(Never)]</c>, on itself or on its type: <c>QueryRegistration</c>, which builds a query term by
/// term, among them. Code written by hand reaching one skips what the generator checks: a query built by hand from a
/// watcher's view could ask for a term that writes. So LOUM2006 refuses, outside Loum and outside generated files, any
/// call, member read, delegate or creation of a Loum symbol so marked. Generated files aren't analyzed at all.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class GeneratedDoorAnalyzer : DiagnosticAnalyzer
{
    /// <summary>LOUM2006: a door for generated code used by hand.</summary>
    public static readonly DiagnosticDescriptor ByHand = new(
        "LOUM2006",
        "A door for generated code is used only by generated code",
        "'{0}' is a door for generated code (decisions 43 and 417): declare the query or the data with its attributes and let the generator write the call",
        "Loum.Binding",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(ByHand);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None); // generated code is the door's user
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (start.Compilation.AssemblyName == "Loum")
                return; // Loum's own code holds its doors
            var hidden = start.Compilation.GetTypeByMetadataName(typeof(EditorBrowsableAttribute).FullName!);
            if (hidden is null)
                return;
            start.RegisterOperationAction(
                use => Check(use, hidden),
                OperationKind.Invocation,
                OperationKind.PropertyReference,
                OperationKind.FieldReference,
                OperationKind.MethodReference,
                OperationKind.EventReference,
                OperationKind.ObjectCreation
            );
        });
    }

    private static void Check(OperationAnalysisContext context, INamedTypeSymbol hidden)
    {
        ISymbol? used = context.Operation switch
        {
            IInvocationOperation call => call.TargetMethod,
            IMemberReferenceOperation member => member.Member,
            IObjectCreationOperation creation => creation.Constructor,
            _ => null,
        };
        if (used is null || used.ContainingAssembly?.Name != "Loum")
            return;
        for (ISymbol? at = used.OriginalDefinition; at is not null and not INamespaceSymbol; at = at.ContainingSymbol)
        {
            if (IsDoor(at, hidden))
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        ByHand,
                        context.Operation.Syntax.GetLocation(),
                        $"{used.ContainingType?.Name}.{used.Name}"
                    )
                );
                return;
            }
        }
    }

    private static bool IsDoor(ISymbol symbol, INamedTypeSymbol hidden) =>
        symbol
            .GetAttributes()
            .Any(attribute =>
                SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, hidden)
                && attribute.ConstructorArguments.FirstOrDefault().Value is int state
                && state == (int)EditorBrowsableState.Never
            );
}
