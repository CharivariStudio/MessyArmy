using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Loum.Analyzers;

/// <summary>
/// A per-row draw is keyed, by a declared purpose (decisions 409 and 418). Rows drift from <c>SimId</c> order and a load
/// puts them back (decision 402), so a stream's next number, drawn per row, goes to another unit after a load: nest 3
/// gets the roll nest 5 had. So LOUM2004 refuses:
/// <list type="bullet">
/// <item>a plain draw from a <c>Loum.Core.SimRandom</c> (<c>Next</c>, <c>NextUInt</c>, <c>Range</c>, <c>Chance</c>)
/// inside a <c>foreach</c> over a [LoopScoped] type, a query's chunks, nested loops among it, or in a local function, a
/// method or a property's getter of the same file called or read in it;</item>
/// <item>a draw there from a <c>KeyedRandom</c> made outside the row's loop, the outermost loop inside the chunk's
/// around the draw, or a loop over a query's rows itself (decision 510), whose words each row would take in turn; or
/// one passed on there by <c>ref</c>, or ref-aliased or ref-reassigned there, from outside; or one made once a chunk
/// and passed by <c>ref</c> to a same-file function that draws from it in a loop of its own, every row of that loop
/// sharing it. One made in the row's loop may be drawn from in any loop inside it, a rejection loop among them, and by
/// a function given it by <c>ref</c>, its own loops included;</item>
/// <item>anywhere, a stream's draw in a lambda, or a method that draws from a stream taken as a delegate, either of which a
/// loop could call unseen, and a keyed draw whose purpose isn't a declared <c>readonly</c> field, so no loop makes one per
/// row.</item>
/// </list>
/// LOUM2005 refuses copying a <c>KeyedRandom</c>: a parameter not by <c>ref</c>, a <c>ref readonly</c> local, whose
/// draws run on copies, a variable set from another (through a condition, a switch, a <c>with</c> or a cast among it), or
/// one returned by value, since a copy draws the same words again. What LOUM2004 can't see is listed in CSharpRules D3.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class KeyedDrawAnalyzer : DiagnosticAnalyzer
{
    private const string LoopScoped = "Loum.Ecs.LoopScopedAttribute";
    private const string Random = "Loum.Core.SimRandom";
    private const string Keyed = "Loum.Core.KeyedRandom";
    private const string Purpose = "Loum.Core.DrawPurpose";

    /// <summary>LOUM2004: a plain draw inside a query's loop.</summary>
    public static readonly DiagnosticDescriptor Plain = new(
        "LOUM2004",
        "A per-row draw is keyed",
        "{0}: each row would get the number the row before left, and rows come in another order after a load (decisions 402, 409 and 418). Draw with '_random.For(unit, tick, purpose)' in the row's loop, its purpose a declared readonly field.",
        "Loum.Determinism",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>LOUM2005: a copy of keyed draws.</summary>
    public static readonly DiagnosticDescriptor Copied = new(
        "LOUM2005",
        "Keyed draws are never copied",
        "{0}: a copy of a KeyedRandom draws the same words again, so two rolls come out alike (decision 418). Pass it by ref.",
        "Loum.Determinism",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Plain, Copied);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            // Loum's own: another assembly declaring the same names neither turns the rule on nor off.
            var compilation = start.Compilation;
            INamedTypeSymbol? Loum(string name) =>
                compilation.GetTypesByMetadataName(name).FirstOrDefault(type => type.ContainingAssembly.Name == "Loum");
            var loopScoped = Loum(LoopScoped);
            var random = Loum(Random);
            var keyed = Loum(Keyed);
            var purpose = Loum(Purpose);
            if (loopScoped is null || random is null || keyed is null || purpose is null)
                return; // Loum isn't referenced: no draw to check
            var known = new Known(loopScoped, random, keyed, purpose);
            start.RegisterOperationAction(loop => CheckLoop(loop, known), OperationKind.Loop);
            start.RegisterOperationAction(call => CheckFor(call, known), OperationKind.Invocation);
            start.RegisterOperationAction(group => CheckGroup(group, known), OperationKind.MethodReference);
            start.RegisterOperationAction(lambda => CheckLambda(lambda, known), OperationKind.AnonymousFunction);
            start.RegisterOperationAction(returned => CheckReturn(returned, known), OperationKind.Return);
            start.RegisterOperationAction(
                pattern => CheckPattern(pattern, known),
                OperationKind.DeclarationPattern,
                OperationKind.RecursivePattern
            );
            start.RegisterOperationAction(argument => CheckArgument(argument, known), OperationKind.Argument);
            start.RegisterOperationAction(
                copy => CheckCopy(copy, known),
                OperationKind.VariableInitializer,
                OperationKind.SimpleAssignment
            );
            start.RegisterSymbolAction(method => CheckParameters(method, known), SymbolKind.Method);
            start.RegisterOperationAction(
                local => CheckLocalFunction(local, known),
                OperationKind.LocalFunction,
                OperationKind.AnonymousFunction
            );
        });
    }

    private sealed class Known(
        INamedTypeSymbol loopScoped,
        INamedTypeSymbol random,
        INamedTypeSymbol keyed,
        INamedTypeSymbol purpose
    )
    {
        // Whether a method draws from a stream, itself or through what it calls: once per method a compilation, since
        // every call site in every loop asks again.
        private readonly ConcurrentDictionary<(IMethodSymbol Method, SyntaxTree File), bool> _draws = new(
            new MethodInFile()
        );

        public static bool IsDraw(IMethodSymbol method) =>
            !method.IsStatic && method.Name is "Next" or "NextUInt" or "Range" or "Chance";

        public bool IsStream(ITypeSymbol? type) => SymbolEqualityComparer.Default.Equals(type, random);

        public bool IsKeyed(ITypeSymbol? type) => SymbolEqualityComparer.Default.Equals(type, keyed);

        public bool IsPurpose(ITypeSymbol? type) => SymbolEqualityComparer.Default.Equals(type, purpose);

        public bool IsStreamDraw(IMethodSymbol method) => IsDraw(method) && IsStream(method.ContainingType);

        public bool IsChunkLoop(IForEachLoopOperation loop) => Mark(loop) is not null;

        // Decision 510: a loop over a generated query's rows, [LoopScoped(Row = true)], is the row's own loop.
        public bool IsRowLoop(IForEachLoopOperation loop) =>
            Mark(loop) is { } mark && mark.NamedArguments.Any(named => named is { Key: "Row", Value.Value: true });

        // The [LoopScoped] mark on what the loop goes over, or null when it isn't a query's.
        private AttributeData? Mark(IForEachLoopOperation loop) =>
            loop.SemanticModel?.GetForEachStatementInfo((CommonForEachStatementSyntax)loop.Syntax).ElementType
                is { } element
                ? element
                    .GetAttributes()
                    .FirstOrDefault(attribute =>
                        SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, loopScoped)
                    )
                : null;

        // A local function, a method or a getter declared in `model`'s file that draws from a stream, itself or through
        // another such: what's in another file, a partial's other half among it, isn't seen.
        public bool DrawsPlainly(IMethodSymbol function, SemanticModel model)
        {
            // By file too: what's seen from one file isn't from another, whichever the analyzer reaches first.
            var key = (function, model.SyntaxTree);
            if (_draws.TryGetValue(key, out var known))
                return known;
            var draws = Draws(function, model, new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default));
            _draws.TryAdd(key, draws);
            return draws;
        }

        private bool Draws(IMethodSymbol function, SemanticModel model, HashSet<IMethodSymbol> seen)
        {
            if (!seen.Add(function))
                return false;
            foreach (var reference in function.DeclaringSyntaxReferences)
            {
                if (reference.SyntaxTree != model.SyntaxTree)
                    continue;
                foreach (var operation in BodyOf(reference.GetSyntax(), model).SelectMany(Walk))
                {
                    foreach (var reached in Reached(operation))
                    {
                        if (IsStreamDraw(reached) || Draws(reached, model, seen))
                            return true;
                    }
                }
            }
            return false;
        }

        // Whether `function`, of `model`'s file, draws from its parameter `ordinal` inside a loop of its own, or passes it
        // on by ref to one that does: given a key made once a chunk, every row the loop goes over would share it.
        public bool LoopsOver(
            IMethodSymbol function,
            int ordinal,
            SemanticModel model,
            HashSet<(IMethodSymbol Method, int Ordinal)> seen
        )
        {
            function = function.OriginalDefinition; // Fill<int> is Fill<T>'s body, whose parameters the draws name
            if (!seen.Add((function, ordinal)))
                return false;
            foreach (var reference in function.DeclaringSyntaxReferences)
            {
                if (reference.SyntaxTree != model.SyntaxTree)
                    continue;
                var operations = BodyOf(reference.GetSyntax(), model).SelectMany(Walk).ToList();
                foreach (var operation in operations)
                {
                    var (keys, onward) = operation switch
                    {
                        IInvocationOperation { Instance: { } drawn, TargetMethod: var m }
                            when IsDraw(m) && IsKeyed(m.ContainingType) => (drawn, (IArgumentOperation?)null),
                        IArgumentOperation { Value: var given } argument
                            when argument.Parameter?.RefKind == RefKind.Ref && IsKeyed(given.Type) => (given, argument),
                        _ => (null, null),
                    };
                    if (
                        keys is null
                        || !ParametersOf(keys, model, operations, 8)
                            .Any(used =>
                                used.Ordinal == ordinal
                                && SymbolEqualityComparer.Default.Equals(used.ContainingSymbol, function)
                            )
                    )
                    {
                        continue;
                    }
                    if (UnderLoop(operation))
                        return true;
                    if (
                        onward is { Parameter: { } next, Parent: IInvocationOperation { TargetMethod: var callee } }
                        && LoopsOver(callee, next.Ordinal, model, seen)
                    )
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        // The parameters keyed draws may be, directly or through ref aliases of one: `ref var a = ref k;` is `k`, and
        // so is `a` after `a = ref k;` anywhere in the function, so every target a ref local is ever given counts.
        private static IEnumerable<IParameterSymbol> ParametersOf(
            IOperation keys,
            SemanticModel model,
            List<IOperation> operations,
            int depth
        )
        {
            switch (keys)
            {
                case IParameterReferenceOperation parameter:
                    yield return parameter.Parameter;
                    break;
                case ILocalReferenceOperation { Local: { IsRef: true } local } when depth > 0:
                    foreach (var reference in local.DeclaringSyntaxReferences)
                    {
                        if (
                            reference.SyntaxTree == model.SyntaxTree
                            && model.GetOperation(reference.GetSyntax())
                                is IVariableDeclaratorOperation { Initializer.Value: { } first }
                        )
                        {
                            foreach (var parameter in ParametersOf(first, model, operations, depth - 1))
                                yield return parameter;
                        }
                    }
                    foreach (var operation in operations)
                    {
                        if (
                            operation
                                is ISimpleAssignmentOperation
                                {
                                    IsRef: true,
                                    Target: ILocalReferenceOperation target,
                                    Value: var later,
                                }
                            && SymbolEqualityComparer.Default.Equals(target.Local, local)
                        )
                        {
                            foreach (var parameter in ParametersOf(later, model, operations, depth - 1))
                                yield return parameter;
                        }
                    }
                    break;
            }
        }

        // Whether a loop of the declaration it's in surrounds the operation.
        private static bool UnderLoop(IOperation operation)
        {
            for (var up = operation.Parent; up is not null; up = up.Parent)
            {
                if (up is ILoopOperation)
                    return true;
                if (up is ILocalFunctionOperation or IAnonymousFunctionOperation or IMethodBodyOperation)
                    return false;
            }
            return false;
        }

        // The operations of a declaration: its body, or each part when the model gives none for the whole.
        private static IEnumerable<IOperation> BodyOf(SyntaxNode syntax, SemanticModel model)
        {
            if (model.GetOperation(syntax) is { } whole)
                return [whole];
            return syntax.ChildNodes().Select(child => model.GetOperation(child)).OfType<IOperation>();
        }
    }

    // A method and the file it's seen from, the method's symbols compared as Roslyn says.
    private sealed class MethodInFile : IEqualityComparer<(IMethodSymbol Method, SyntaxTree File)>
    {
        public bool Equals((IMethodSymbol Method, SyntaxTree File) x, (IMethodSymbol Method, SyntaxTree File) y) =>
            SymbolEqualityComparer.Default.Equals(x.Method, y.Method) && x.File == y.File;

        public int GetHashCode((IMethodSymbol Method, SyntaxTree File) key) =>
            (SymbolEqualityComparer.Default.GetHashCode(key.Method) * 31) + key.File.GetHashCode();
    }

    // What an operation runs or hands on of a same-file method: a call, a getter read, a setter written, a constructor,
    // an operator, a method taken as a delegate.
    private static IEnumerable<IMethodSymbol> Reached(IOperation operation)
    {
        switch (operation)
        {
            case IInvocationOperation { TargetMethod: var method }:
                yield return method;
                break;
            case IPropertyReferenceOperation { Property: var property } reference:
                var (read, written) = Use(reference);
                if (read && property.GetMethod is { } getter)
                    yield return getter;
                if (written && property.SetMethod is { } setter)
                    yield return setter;
                break;
            case IObjectCreationOperation { Constructor: { } constructor }:
                yield return constructor;
                break;
            case IBinaryOperation { OperatorMethod: { } binary }:
                yield return binary;
                break;
            case IUnaryOperation { OperatorMethod: { } unary }:
                yield return unary;
                break;
            case IConversionOperation { OperatorMethod: { } conversion }:
                yield return conversion;
                break;
            case ICompoundAssignmentOperation { OperatorMethod: { } compound }:
                yield return compound;
                break;
            case IIncrementOrDecrementOperation { OperatorMethod: { } step }:
                yield return step;
                break;
            case IMethodReferenceOperation { Method: var method }:
                yield return method;
                break;
        }
    }

    // Whether a tuple is a deconstruction's target, or one nested in it: `((Rolled, z), _) = ...` writes Rolled.
    private static bool IsDeconstructed(ITupleOperation tuple)
    {
        IOperation at = tuple;
        while (at.Parent is ITupleOperation outer)
            at = outer;
        return at.Parent is IDeconstructionAssignmentOperation deconstruction && deconstruction.Target == at;
    }

    // Which accessors a property's use runs: `Rolled = 3` its setter alone, `Rolled += 3` both, a ref-returning one its
    // getter whatever is done with it.
    private static (bool Read, bool Written) Use(IPropertyReferenceOperation property)
    {
        if (property.Property.ReturnsByRef || property.Property.ReturnsByRefReadonly)
            return (true, false);
        return property.Parent switch
        {
            ISimpleAssignmentOperation assignment when assignment.Target == property => (false, true),
            ICompoundAssignmentOperation compound when compound.Target == property => (true, true),
            ICoalesceAssignmentOperation coalesce when coalesce.Target == property => (true, true),
            ITupleOperation tuple when IsDeconstructed(tuple) => (false, true),
            IIncrementOrDecrementOperation => (true, true),
            _ => (true, false),
        };
    }

    // Every operation under the root, but none under a nameof, which runs nothing.
    private static IEnumerable<IOperation> Walk(IOperation root)
    {
        var pending = new Stack<IOperation>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var operation = pending.Pop();
            yield return operation;
            foreach (var child in operation.ChildOperations)
            {
                if (child is not INameOfOperation)
                    pending.Push(child);
            }
        }
    }

    private static void CheckLoop(OperationAnalysisContext context, Known known)
    {
        if (context.Operation is not IForEachLoopOperation loop || !known.IsChunkLoop(loop))
            return;
        var model = loop.SemanticModel;
        if (model is null)
            return;
        var name = loop.Locals.FirstOrDefault()?.Name ?? "the chunk";
        var rows = known.IsRowLoop(loop);
        foreach (var operation in Descendants(loop.Body, known))
        {
            switch (operation)
            {
                case IInvocationOperation { TargetMethod: var method } call when known.IsStreamDraw(method):
                    if (!InLambda(call, loop.Body)) // a lambda's draw is refused wherever it is (CheckLambda)
                        Report(context, call, $"'{method.Name}' draws from a stream inside the loop over '{name}'");
                    break;
                case IInvocationOperation { TargetMethod: var method } call
                    when Known.IsDraw(method)
                        && known.IsKeyed(method.ContainingType)
                        && !FromItsRow(call.Instance, call, loop, rows):
                    Report(
                        context,
                        call,
                        $"'{method.Name}' draws inside the loop over '{name}' from keyed draws made outside the row's loop"
                    );
                    break;
                case IArgumentOperation { Parameter.RefKind: RefKind.Ref } argument
                    when known.IsKeyed(argument.Value.Type) && !FromItsRow(argument.Value, argument, loop, rows):
                    Report(
                        context,
                        argument,
                        $"Keyed draws made outside the row's loop are passed on inside the loop over '{name}'"
                    );
                    break;
                case ISimpleAssignmentOperation { IsRef: true } assignment
                    when known.IsKeyed(assignment.Target.Type) && !FromItsRow(assignment.Value, assignment, loop, rows):
                    Report(
                        context,
                        assignment,
                        $"A reference is set inside the loop over '{name}' to keyed draws made outside the row's loop"
                    );
                    break;
                case IArgumentOperation
                {
                    Parameter: { RefKind: RefKind.Ref } parameter,
                    Parent: IInvocationOperation call
                } argument
                    when known.IsKeyed(argument.Value.Type)
                        && argument.Value
                            is not IParameterReferenceOperation
                            {
                                Parameter.ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.LocalFunction },
                            } // its own callers are checked where they pass a key
                        && !InANestedLoop(argument.Value, loop, rows)
                        && known.LoopsOver(call.TargetMethod, parameter.Ordinal, model, NewPlaces()):
                    Report(
                        context,
                        argument,
                        $"'{call.TargetMethod.Name}' draws in a loop of its own inside the loop over '{name}' from keyed draws made once for all its rows"
                    );
                    break;
                case var reaching when reaching is not IMethodReferenceOperation: // a delegate is refused where it's taken
                    foreach (var reached in Reached(reaching))
                    {
                        if (
                            !known.IsStreamDraw(reached)
                            && !reached.DeclaringSyntaxReferences.Any(r => loop.Body.Syntax.Span.Contains(r.Span))
                            && known.DrawsPlainly(reached, model)
                        )
                        {
                            Report(
                                context,
                                reaching,
                                $"'{reached.AssociatedSymbol?.Name ?? reached.Name}', used inside the loop over '{name}', draws from a stream"
                            );
                            break;
                        }
                    }
                    break;
            }
        }
    }

    private static HashSet<(IMethodSymbol Method, int Ordinal)> NewPlaces() => new(new MethodAtPlace());

    // A method and one of its parameters' places, the method's symbols compared as Roslyn says.
    private sealed class MethodAtPlace : IEqualityComparer<(IMethodSymbol Method, int Ordinal)>
    {
        public bool Equals((IMethodSymbol Method, int Ordinal) x, (IMethodSymbol Method, int Ordinal) y) =>
            SymbolEqualityComparer.Default.Equals(x.Method, y.Method) && x.Ordinal == y.Ordinal;

        public int GetHashCode((IMethodSymbol Method, int Ordinal) key) =>
            (SymbolEqualityComparer.Default.GetHashCode(key.Method) * 31) + key.Ordinal;
    }

    // Whether keyed draws are a local made inside a loop within the chunk's body, a row's, or anywhere in a row loop's
    // body (`rows`), the row's own: a loop of a function given them then goes over that row's draws alone.
    private static bool InANestedLoop(IOperation keys, IForEachLoopOperation loop, bool rows)
    {
        if (keys is not ILocalReferenceOperation local)
            return false;
        var declared = local.Local.DeclaringSyntaxReferences.Select(reference => reference.Span).ToArray();
        if (rows)
            return declared.Any(span => loop.Body.Syntax.Span.Contains(span));
        return loop
            .Body.DescendantsAndSelf() // with no braces, the body is the row's loop itself
            .OfType<ILoopOperation>()
            .Any(inner => declared.Any(span => inner.Body.Syntax.Span.Contains(span)));
    }

    // Whether `at`, under the loop's body, is inside a lambda there.
    private static bool InLambda(IOperation at, IOperation body)
    {
        for (var up = at.Parent; up is not null && up != body; up = up.Parent)
        {
            if (up is IAnonymousFunctionOperation)
                return true;
        }
        return false;
    }

    // Whether keyed draws come from the row's loop: made there by a call; a local made inside it (the outermost loop
    // around `at` inside the chunk's, or the chunk's body when there's none; a row loop's body, `rows`, whatever loops
    // are inside it), through any ref alias of one; or the ref parameter of a local function or lambda declared inside
    // the chunk's loop, drawn from with no loop of the function's around the draw, its callers passing theirs by ref and
    // checked where they do. Anything else every row would share.
    private static bool FromItsRow(IOperation? keys, IOperation at, IForEachLoopOperation loop, bool rows)
    {
        switch (keys)
        {
            case IInvocationOperation:
                return true;
            case IConditionalOperation { IsRef: true } either:
                return FromItsRow(either.WhenTrue, at, loop, rows)
                    && either.WhenFalse is { } otherwise
                    && FromItsRow(otherwise, at, loop, rows);
            case IParameterReferenceOperation { Parameter.ContainingSymbol: IMethodSymbol owner }:
                if (owner.MethodKind is not (MethodKind.LocalFunction or MethodKind.AnonymousFunction))
                    return false;
                if (!owner.DeclaringSyntaxReferences.Any(r => loop.Body.Syntax.Span.Contains(r.Span)))
                    return false;
                // A local function's callers are checked where they pass a key: made in the row, and not looped over by
                // the function when made once a chunk (LoopsOver). A lambda's are delegate calls, which can't be
                // followed: one looping over a key it's given is refused wherever it's made (CheckLambda).
                return true;
            case ILocalReferenceOperation local:
                if (local.Local.IsRef && AliasOf(local.Local, loop) is { } target)
                    return FromItsRow(target, at, loop, rows);
                var row = loop.Body;
                for (var up = at.Parent; !rows && up is not null && up != loop; up = up.Parent) // its body may be the row's loop
                {
                    if (up is ILoopOperation inner)
                        row = inner.Body; // the last one met is the outermost
                }
                var scope = row.Syntax.Span;
                return local.Local.DeclaringSyntaxReferences.Any(reference => scope.Contains(reference.Span));
            default:
                return false;
        }
    }

    // What a ref local refers to, from its declaration: `ref var mine = ref draws;` is `draws`. A later ref reassignment
    // is checked where it's made.
    private static IOperation? AliasOf(ILocalSymbol local, IForEachLoopOperation loop)
    {
        foreach (var reference in local.DeclaringSyntaxReferences)
        {
            if (loop.SemanticModel?.GetOperation(reference.GetSyntax()) is IVariableDeclaratorOperation declarator)
                return declarator.Initializer?.Value;
        }
        return null;
    }

    // A keyed draw's purpose: a readonly field, declared once, never a value made where it's drawn.
    private static void CheckFor(OperationAnalysisContext context, Known known)
    {
        var call = (IInvocationOperation)context.Operation;
        if (call.TargetMethod.Name != "For" || !known.IsStream(call.TargetMethod.ContainingType))
            return;
        foreach (var argument in call.Arguments)
        {
            if (!known.IsPurpose(argument.Parameter?.Type))
                continue;
            if (argument.Value is not IFieldReferenceOperation { Field.IsReadOnly: true })
            {
                Report(context, argument, "This draw's purpose isn't a declared readonly field");
            }
        }
    }

    // A stream's draw as a delegate, or a same-file method that draws: a loop calling it would draw plainly, unseen.
    private static void CheckGroup(OperationAnalysisContext context, Known known)
    {
        var group = (IMethodReferenceOperation)context.Operation;
        if (known.IsStreamDraw(group.Method))
        {
            Report(context, group, $"'{group.Method.Name}' is taken as a delegate, which a loop could call unseen");
        }
        else if (group.SemanticModel is { } model && known.DrawsPlainly(group.Method, model))
        {
            Report(
                context,
                group,
                $"'{group.Method.Name}', which draws from a stream, is taken as a delegate, which a loop could call unseen"
            );
        }
        else if (
            group.SemanticModel is { } its
            && group.Method.Parameters.Any(parameter =>
                parameter.RefKind == RefKind.Ref
                && known.IsKeyed(parameter.Type)
                && known.LoopsOver(group.Method, parameter.Ordinal, its, NewPlaces())
            )
        )
        {
            // Its callers are delegate calls, which can't be followed to see whose key they pass.
            Report(
                context,
                group,
                $"'{group.Method.Name}', which loops over keyed draws it's given, is taken as a delegate, whose callers can't be checked"
            );
        }
    }

    // A stream's draw in a lambda, which is a delegate too: wherever it's made, a loop could call it unseen.
    private static void CheckLambda(OperationAnalysisContext context, Known known)
    {
        var lambda = (IAnonymousFunctionOperation)context.Operation;
        // As a method taken as a delegate (CheckGroup): its callers are delegate calls, which can't be followed.
        if (
            lambda.SemanticModel is { } model
            && lambda.Symbol.Parameters.Any(parameter =>
                parameter.RefKind == RefKind.Ref
                && known.IsKeyed(parameter.Type)
                && known.LoopsOver(lambda.Symbol, parameter.Ordinal, model, NewPlaces())
            )
        )
        {
            Report(
                context,
                lambda,
                "A lambda that loops over keyed draws it's given, whose callers are delegate calls that can't be checked"
            );
        }
        foreach (var operation in lambda.Body.Descendants())
        {
            if (operation is IInvocationOperation { TargetMethod: var method } call && known.IsStreamDraw(method))
            {
                Report(
                    context,
                    call,
                    $"'{method.Name}' draws from a stream in a lambda, which a loop could call unseen"
                );
            }
        }
    }

    // LOUM2005: a variable set from another's keyed draws, which it copies, or a readonly reference to them, whose
    // draws run on copies.
    private static void CheckCopy(OperationAnalysisContext context, Known known)
    {
        var (value, kind) = context.Operation switch
        {
            IVariableInitializerOperation initializer => (
                initializer.Value,
                initializer.Parent is IVariableDeclaratorOperation { Symbol.RefKind: var refKind }
                    ? refKind
                    : RefKind.None
            ),
            ISimpleAssignmentOperation assignment => (assignment.Value, assignment.IsRef ? RefKind.Ref : RefKind.None),
            _ => (null, RefKind.None),
        };
        if (value is null || !known.IsKeyed(value.Type) || kind == RefKind.Ref)
            return;
        if (kind != RefKind.None)
        {
            context.ReportDiagnostic(
                Diagnostic.Create(
                    Copied,
                    value.Syntax.GetLocation(),
                    "A readonly reference to a KeyedRandom, whose draws each run on a copy"
                )
            );
        }
        else if (IsCopy(value))
        {
            context.ReportDiagnostic(
                Diagnostic.Create(Copied, value.Syntax.GetLocation(), "Setting a variable from another KeyedRandom")
            );
        }
    }

    // LOUM2005: a pattern declaring a variable of keyed draws, `k is var copy`, `case var c`, which copies them.
    private static void CheckPattern(OperationAnalysisContext context, Known known)
    {
        var (declared, input, narrowed) = context.Operation switch
        {
            IDeclarationPatternOperation declaration => (
                declaration.DeclaredSymbol,
                declaration.InputType,
                declaration.NarrowedType
            ),
            IRecursivePatternOperation recursive => (
                recursive.DeclaredSymbol,
                recursive.InputType,
                recursive.NarrowedType
            ),
            _ => (null, null, null),
        };
        if (declared is not null && (known.IsKeyed(input) || known.IsKeyed(narrowed)))
        {
            context.ReportDiagnostic(
                Diagnostic.Create(
                    Copied,
                    context.Operation.Syntax.GetLocation(),
                    "A pattern declaring a copy of a KeyedRandom"
                )
            );
        }
    }

    // LOUM2005: keyed draws given by value to generic code, `Same<T>(T x) where T : allows ref struct`, which copies
    // them. A parameter typed KeyedRandom by value is refused where it's declared (CheckParameters).
    private static void CheckArgument(OperationAnalysisContext context, Known known)
    {
        var argument = (IArgumentOperation)context.Operation;
        if (
            argument.Parameter is { RefKind: RefKind.None } parameter
            && known.IsKeyed(argument.Value.Type)
            && !known.IsKeyed(parameter.OriginalDefinition.Type)
            && IsCopy(argument.Value)
        )
        {
            context.ReportDiagnostic(
                Diagnostic.Create(
                    Copied,
                    argument.Syntax.GetLocation(),
                    $"Giving a KeyedRandom by value to '{parameter.ContainingSymbol.Name}'"
                )
            );
        }
    }

    // LOUM2005: a variable's keyed draws returned by value, a copy the caller draws from again.
    private static void CheckReturn(OperationAnalysisContext context, Known known)
    {
        var returned = (IReturnOperation)context.Operation;
        if (returned.ReturnedValue is not { } value || !known.IsKeyed(value.Type) || !IsCopy(value))
            return;
        if (
            returned.SemanticModel?.GetEnclosingSymbol(returned.Syntax.SpanStart) is IMethodSymbol
            {
                RefKind: not RefKind.Ref
            } method
        )
        {
            context.ReportDiagnostic(
                Diagnostic.Create(
                    Copied,
                    value.Syntax.GetLocation(),
                    method.RefKind == RefKind.None
                        ? "Returning a variable's KeyedRandom by value"
                        : "Returning a KeyedRandom by readonly reference, whose draws each run on a copy"
                )
            );
        }
    }

    // A value read from a variable, through a condition, a switch, a with or a cast: what copies it.
    private static bool IsCopy(IOperation value) =>
        value switch
        {
            ILocalReferenceOperation or IParameterReferenceOperation or IFieldReferenceOperation => true,
            IConditionalOperation { IsRef: false } conditional => IsCopy(conditional.WhenTrue)
                || (conditional.WhenFalse is { } otherwise && IsCopy(otherwise)),
            ISwitchExpressionOperation choice => choice.Arms.Any(arm => IsCopy(arm.Value)),
            IWithOperation with => IsCopy(with.Operand),
            IConversionOperation conversion => IsCopy(conversion.Operand),
            IInvocationOperation { TargetMethod.RefKind: RefKind.Ref or RefKind.RefReadOnly } => true,
            IPropertyReferenceOperation { Property.ReturnsByRef: true } => true,
            IPropertyReferenceOperation { Property.ReturnsByRefReadonly: true } => true,
            _ => false,
        };

    // LOUM2005: a parameter taking keyed draws by value, or by a readonly reference, where a draw works on a copy.
    private static void CheckParameters(SymbolAnalysisContext context, Known known)
    {
        foreach (var parameter in ((IMethodSymbol)context.Symbol).Parameters)
            Parameter(parameter, known, context.ReportDiagnostic);
    }

    // A local function's or a lambda's parameters, which no symbol action visits.
    private static void CheckLocalFunction(OperationAnalysisContext context, Known known)
    {
        var symbol = context.Operation switch
        {
            ILocalFunctionOperation local => local.Symbol,
            IAnonymousFunctionOperation lambda => lambda.Symbol,
            _ => null,
        };
        if (symbol is null)
            return;
        foreach (var parameter in symbol.Parameters)
            Parameter(parameter, known, context.ReportDiagnostic);
    }

    private static void Parameter(IParameterSymbol parameter, Known known, System.Action<Diagnostic> report)
    {
        if (!known.IsKeyed(parameter.Type) || parameter.RefKind == RefKind.Ref)
            return;
        report(
            Diagnostic.Create(
                Copied,
                parameter.Locations.FirstOrDefault(),
                $"Parameter '{parameter.Name}' takes a KeyedRandom {parameter.RefKind switch
                {
                    RefKind.None => "by value",
                    RefKind.Out => "as out, a copy of what its caller made",
                    _ => "by a readonly reference",
                }}"
            )
        );
    }

    private static void Report(OperationAnalysisContext context, IOperation at, string what) =>
        context.ReportDiagnostic(Diagnostic.Create(Plain, at.Syntax.GetLocation(), what));

    // Every operation under the root, lambdas' and local functions' among them, a draw there being still per row;
    // but not inside another chunk's loop, which reports its own, nor under a nameof, which runs nothing.
    private static IEnumerable<IOperation> Descendants(IOperation root, Known known)
    {
        var pending = new Stack<IOperation>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var operation = pending.Pop();
            yield return operation;
            foreach (var child in operation.ChildOperations)
            {
                if (child is INameOfOperation || (child is IForEachLoopOperation inner && known.IsChunkLoop(inner)))
                    continue;
                pending.Push(child);
            }
        }
    }
}
