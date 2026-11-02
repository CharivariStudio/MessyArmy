using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace Loum.Analyzers;

/// <summary>
/// Nothing from a query's chunk outlives its iteration (decisions 54 and 57). A chunk's spans
/// point into Flecs' memory, valid until the loop moves on. The compiler keeps a <c>ref struct</c>
/// out of fields and closures, but lets a local declared before the loop take it. So, by place
/// rather than by tracking where data comes from:
/// <list type="bullet">
/// <item>LOUM2001: inside a <c>foreach</c> over a [LoopScoped] type, a value that can point into
/// memory (a span or other ref struct, a <c>ref</c>, a pointer) is never written to storage
/// outside the loop body, nor returned, whatever its source; and a memory-holding variable from
/// outside the loop is read-only inside it (no mutating method, getter or user-defined operator,
/// no <c>ref</c> or <c>&amp;</c> taken to it, no use the analyzer can't check).</item>
/// <item>LOUM2002: such a loop is only a <c>foreach</c>: no <c>GetEnumerator()</c> or
/// <c>Current</c> by hand, so every chunk has a <c>foreach</c> body as its scope, and every loop
/// ends in the <c>Dispose</c> that <c>foreach</c> calls.</item>
/// </list>
/// Lambdas and local functions inside the loop are left out: they can't capture the chunk (a ref
/// struct), so what they write isn't the chunk's. A span handed to a method that keeps it is
/// left to review (CSharpRules B2).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ChunkEscapeAnalyzer : DiagnosticAnalyzer
{
    private const string LoopScoped = "Loum.Ecs.LoopScopedAttribute";

    /// <summary>LOUM2001: memory stored outside a chunk's loop, or returned from it.</summary>
    public static readonly DiagnosticDescriptor Escapes = new(
        "LOUM2001",
        "Nothing that points into memory leaves a chunk's loop",
        "{0} inside the loop over '{1}': a span, ref or pointer can't be stored outside a chunk's loop nor returned from it, since a chunk points into Flecs' memory, valid until the loop moves on (decisions 54 and 57). Keep it in a local of the loop, or copy the values out (ToArray, CopyTo).",
        "Loum.Binding",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>LOUM2002: a query's loop written by hand.</summary>
    public static readonly DiagnosticDescriptor ByHand = new(
        "LOUM2002",
        "A query is iterated with foreach",
        "'{0}' iterates a query by hand: use foreach, which scopes each chunk to its body and always ends the loop (decision 57)",
        "Loum.Binding",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Escapes, ByHand);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None); // generated enumerators wrap Loum's by hand
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            // Loum's own: another assembly declaring the same name doesn't turn the rules off.
            var compilation = start.Compilation;
            var loopScoped = compilation
                .GetTypesByMetadataName(LoopScoped)
                .FirstOrDefault(type => type.ContainingAssembly.Name == "Loum");
            if (loopScoped is null)
                return; // Loum isn't referenced: no chunk to check
            start.RegisterOperationAction(loop => CheckLoop(loop, loopScoped), OperationKind.Loop);
            start.RegisterOperationAction(
                use => CheckByHand(use, loopScoped),
                OperationKind.PropertyReference,
                OperationKind.Invocation
            );
        });
    }

    private static void CheckLoop(OperationAnalysisContext context, INamedTypeSymbol loopScoped)
    {
        if (context.Operation is not IForEachLoopOperation loop)
            return;
        var element = loop
            .SemanticModel?.GetForEachStatementInfo((CommonForEachStatementSyntax)loop.Syntax)
            .ElementType;
        if (!IsLoopScoped(element, loopScoped))
            return;

        var name = loop.Locals.FirstOrDefault()?.Name ?? "the chunk";
        var scope = loop.Body.Syntax.Span;
        foreach (var operation in OwnOperations(loop.Body))
        {
            switch (operation)
            {
                case ISimpleAssignmentOperation assignment
                    when (assignment.IsRef || HoldsMemory(assignment.Target.Type))
                        && Outside(assignment.Target, scope) is { } target:
                    Report(context, assignment, $"Storing into '{target}'", name);
                    break;
                case IDeconstructionAssignmentOperation deconstruction:
                    foreach (var leaf in Leaves(deconstruction.Target).Where(leaf => HoldsMemory(leaf.Type)))
                    {
                        if (Outside(leaf, scope) is { } target)
                            Report(context, deconstruction, $"Deconstructing into '{target}'", name);
                    }

                    break;
                case IArgumentOperation { Parameter: { RefKind: RefKind.Out or RefKind.Ref } parameter } argument
                    when HoldsMemory(parameter.Type) && Outside(argument.Value, scope) is { } target:
                    Report(
                        context,
                        argument,
                        $"Passing '{target}' as {(parameter.RefKind == RefKind.Out ? "out" : "ref")}",
                        name
                    );
                    break;
                case IReturnOperation { ReturnedValue: { } value } returned
                    when HoldsMemory(value.Type) || ReturnsByRef(returned):
                    Report(context, returned, "Returning a span, ref or pointer", name);
                    break;
                case var reference
                    when OutsideVariable(reference, scope) is { } variable && Mutates(reference) is { } how:
                    Report(context, reference, $"{how} '{variable}', declared outside the loop,", name);
                    break;
            }
        }
    }

    // A memory-holding variable from outside the loop (a local declared before it, a parameter,
    // `this` of a ref struct, a static field), referenced here; null for anything else.
    private static string? OutsideVariable(IOperation operation, TextSpan scope) =>
        operation switch
        {
            ILocalReferenceOperation local
                when HoldsMemory(local.Type)
                    && !local.Local.DeclaringSyntaxReferences.Any(reference => scope.Contains(reference.Span)) => local
                .Local
                .Name,
            IParameterReferenceOperation parameter when HoldsMemory(parameter.Type) => parameter.Parameter.Name,
            IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance } self
                when HoldsMemory(self.Type) => "this",
            IFieldReferenceOperation { Instance: null } field when HoldsMemory(field.Type) => field.Field.Name,
            _ => null,
        };

    // How a use changes an outside variable, or null when it only reads it. Assignments and
    // out/ref arguments are checked above, with what they store; everything else that can change
    // the variable or let it be changed later is refused here, whatever is stored, and so is an
    // operation this analyzer doesn't know (a C# construct newer than it).
    private static string? Mutates(IOperation reference)
    {
        // Through the fields and properties of a mutable struct, and through a ref conditional, the
        // variable is still what's used; a readonly struct's (a span's) or a class's members can't
        // change the variable itself. A getter passed on the way is checked first: a non-readonly
        // one (an indexer's included) can change the variable it reads.
        var used = reference;
        while (true)
        {
            if (
                used.Parent is IPropertyReferenceOperation property
                && property.Instance == used
                && IsMutableStruct(used.Type)
            )
            {
                // The accessor that runs is a method on the variable: refused when it can change it.
                // Only a plain assignment or a deconstruction runs the setter alone: a compound, ??= or
                // ++ runs the getter first, and a ref property only has its getter.
                var written = IsWritten(property);
                var setterOnly = IsAssignedOrDeconstructed(property) && property.Property.RefKind == RefKind.None;
                if (property.Property.GetMethod is { IsReadOnly: false } && !setterOnly)
                    return "Calling a mutating getter on";
                // Memory assigned or deconstructed into the property is reported above, with what's stored.
                var assignedMemory = IsAssignedOrDeconstructed(property) && HoldsMemory(property.Type);
                if (
                    written
                    && !assignedMemory
                    && property.Property.SetMethod is { IsReadOnly: false }
                    && (
                        HoldsMemory(property.Type)
                        || property.Arguments.Any(argument => HoldsMemory(argument.Value.Type))
                    )
                )
                {
                    return "Calling a mutating setter on";
                }
            }
            if (
                used.Parent is IFieldReferenceOperation or IPropertyReferenceOperation
                && MemberInstance(used.Parent) == used
                && IsMutableStruct(used.Type)
            )
            {
                // A member that can't hold memory (a number, a plain struct) carries none, whatever
                // is done with it; one that can is the variable still.
                if (!HoldsMemory(used.Parent.Type))
                    return null;
                // A property returned by value is a copy, a temporary of the loop: changing it changes
                // nothing outside. Fields and ref properties are the variable still.
                if (used.Parent is IPropertyReferenceOperation { Property.RefKind: RefKind.None })
                    return null;
                used = used.Parent;
            }
            else if (
                used.Parent is IConditionalOperation { IsRef: true } conditional
                && (conditional.WhenTrue == used || conditional.WhenFalse == used)
            )
            {
                used = conditional;
            }
            else
            {
                break;
            }
        }

        return used.Parent switch
        {
            null => null,
            ISimpleAssignmentOperation assignment when assignment.Target == used => null, // checked above
            ISimpleAssignmentOperation { IsRef: true } assignment when assignment.Value == used => "Taking a ref to",
            IDeconstructionAssignmentOperation or ITupleOperation or IDeclarationExpressionOperation => null, // checked above
            IArgumentOperation { Parameter.RefKind: RefKind.Out or RefKind.Ref } => null, // checked above
            // Built-in arithmetic on a number carries no memory: only a user-defined operator, or a
            // target that holds memory, can store some.
            ICompoundAssignmentOperation compound
                when compound.OperatorMethod is not null || HoldsMemory(compound.Target.Type) => "Changing",
            IIncrementOrDecrementOperation step when step.OperatorMethod is not null || HoldsMemory(step.Target.Type) =>
                "Changing",
            ICoalesceAssignmentOperation coalesce when HoldsMemory(coalesce.Target.Type) => "Changing",
            IInvocationOperation call
                when call.Instance == used && !call.TargetMethod.IsReadOnly && IsMutableStruct(used.Type) =>
                "Calling a mutating method on",
            IVariableInitializerOperation { Parent: IVariableDeclaratorOperation { Symbol.RefKind: RefKind.Ref } } =>
                "Taking a ref to",
            IReturnOperation returned when ReturnsByRef(returned) => "Returning a ref to",
            IAddressOfOperation => "Taking the address of",
            { Kind: OperationKind.None or OperationKind.Invalid } => "Using, in a way this analyzer can't check,",
            _ => null,
        };
    }

    // Whether a property is written where it stands: its setter runs, or its ref getter's result
    // is written through.
    private static bool IsWritten(IPropertyReferenceOperation property) =>
        property.Parent switch
        {
            ISimpleAssignmentOperation assignment => assignment.Target == property,
            ICompoundAssignmentOperation compound => compound.Target == property,
            ICoalesceAssignmentOperation coalesce => coalesce.Target == property,
            IIncrementOrDecrementOperation => true,
            ITupleOperation => IsDeconstructionTarget(property), // a tuple literal only reads
            IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out } => true,
            _ => false,
        };

    private static bool IsAssignedOrDeconstructed(IOperation target) =>
        (target.Parent is ISimpleAssignmentOperation assignment && assignment.Target == target)
        || IsDeconstructionTarget(target);

    // Whether the operation is an element (at any depth) of a deconstruction's target tuple.
    private static bool IsDeconstructionTarget(IOperation operation)
    {
        while (operation.Parent is ITupleOperation tuple)
            operation = tuple;
        return operation.Parent is IDeconstructionAssignmentOperation deconstruction
            && deconstruction.Target == operation;
    }

    // A struct whose members can change it: its methods and getters run on the variable itself.
    private static bool IsMutableStruct(ITypeSymbol? type) => type is { IsValueType: true, IsReadOnly: false };

    private static IOperation? MemberInstance(IOperation member) =>
        member switch
        {
            IFieldReferenceOperation field => field.Instance,
            IPropertyReferenceOperation property => property.Instance,
            _ => null,
        };

    private static void CheckByHand(OperationAnalysisContext context, INamedTypeSymbol loopScoped)
    {
        switch (context.Operation)
        {
            case IPropertyReferenceOperation { Property.Name: "Current" } current
                when IsLoopScoped(current.Type, loopScoped):
                context.ReportDiagnostic(Diagnostic.Create(ByHand, current.Syntax.GetLocation(), "Current"));
                break;
            case IInvocationOperation { TargetMethod.Name: "GetEnumerator" } call
                when call
                    .TargetMethod.ReturnType.GetMembers("Current")
                    .OfType<IPropertySymbol>()
                    .Any(p => IsLoopScoped(p.Type, loopScoped)):
                context.ReportDiagnostic(Diagnostic.Create(ByHand, call.Syntax.GetLocation(), "GetEnumerator"));
                break;
        }
    }

    private static void Report(OperationAnalysisContext context, IOperation at, string what, string chunk) =>
        context.ReportDiagnostic(Diagnostic.Create(Escapes, at.Syntax.GetLocation(), what, chunk));

    // The loop body's operations, without those of lambdas and local functions declared in it.
    private static IEnumerable<IOperation> OwnOperations(IOperation root)
    {
        var pending = new Stack<IOperation>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var operation = pending.Pop();
            yield return operation;
            foreach (var child in operation.ChildOperations)
            {
                if (child is not (ILocalFunctionOperation or IAnonymousFunctionOperation))
                    pending.Push(child);
            }
        }
    }

    // Where a write lands, when that's outside the loop body: named for the message. Null when
    // it's a local of the loop (or a discard). Anything that can't be shown to be a local of the
    // loop is outside: a parameter, `this`, a static field, a class's field (the object may be
    // shared), an array element, a pointer's target.
    private static string? Outside(IOperation target, TextSpan scope)
    {
        while (true)
        {
            switch (target)
            {
                case IFieldReferenceOperation { Instance: null } field:
                    return field.Field.Name;
                case IFieldReferenceOperation { Instance: { } instance } field:
                    if (instance.Type is { IsReferenceType: true })
                        return field.Field.Name;
                    target = instance;
                    continue;
                case IPropertyReferenceOperation { Instance: null } property:
                    return property.Property.Name;
                case IPropertyReferenceOperation { Instance: { } instance } property:
                    if (instance.Type is { IsReferenceType: true } || property.Property.RefKind != RefKind.None)
                        return property.Property.Name;
                    target = instance;
                    continue;
                case IDeclarationExpressionOperation declaration:
                    target = declaration.Expression;
                    continue;
                case ILocalReferenceOperation local:
                    // A ref local of the loop can only refer inside it: taking a ref to an outside
                    // variable is refused where it's taken.
                    return local.Local.DeclaringSyntaxReferences.Any(reference => scope.Contains(reference.Span))
                        ? null
                        : local.Local.Name;
                case IDiscardOperation:
                    return null;
                case IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ImplicitReceiver } created:
                    return created.Type is { IsReferenceType: true } ? "a new object" : null; // a struct's: its own destination is checked
                case IInstanceReferenceOperation:
                    return "this";
                case IParameterReferenceOperation parameter:
                    return parameter.Parameter.Name;
                case IArrayElementReferenceOperation:
                    return "an array element";
                default:
                    return "a place outside the loop"; // a pointer's target (*p), or anything not shown to be a loop local
            }
        }
    }

    private static IEnumerable<IOperation> Leaves(IOperation target) =>
        target switch
        {
            ITupleOperation tuple => tuple.Elements.SelectMany(Leaves),
            IDeclarationExpressionOperation declaration => Leaves(declaration.Expression),
            IDiscardOperation => [],
            _ => [target],
        };

    private static bool IsLoopScoped(ITypeSymbol? type, INamedTypeSymbol loopScoped) =>
        type is not null
        && type.GetAttributes()
            .Any(attribute => SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, loopScoped));

    // What can point into a chunk's memory: spans and other ref structs, and pointers.
    private static bool HoldsMemory(ITypeSymbol? type) =>
        type is { IsRefLikeType: true } or IPointerTypeSymbol or IFunctionPointerTypeSymbol;

    private static bool ReturnsByRef(IReturnOperation returned) =>
        returned.SemanticModel?.GetEnclosingSymbol(returned.Syntax.SpanStart)
            is IMethodSymbol { RefKind: not RefKind.None };
}
