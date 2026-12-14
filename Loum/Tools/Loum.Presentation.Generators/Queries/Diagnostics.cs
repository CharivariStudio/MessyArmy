using Microsoft.CodeAnalysis;

namespace Loum.Presentation.Generators.Queries;

/// <summary>
/// The query methods' errors (#382, #390): each says what's wrong and what to do. Ids after the console generator's, listed
/// in AnalyzerReleases.Unshipped.md.
/// </summary>
internal static class Diagnostics
{
    private const string Category = "Loum.Queries";

    public static readonly DiagnosticDescriptor SameName = new(
        "LOUM1513",
        "Each query a presenter asks has a method name of its own",
        "{0} would be asked by session.{1}(...), a name {2} takes already: rename the query, which has no method until then",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor SameNameElsewhere = new(
        "LOUM1514",
        "Each query a presenter asks has a method name no other assembly's query takes",
        "{0} would be asked by session.{1}(...), as {2} is: a file importing both namespaces couldn't tell the two methods apart; rename this one, which has no method until then",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor TwoAnswers = new(
        "LOUM1515",
        "A query a presenter asks has one answer",
        "{0} answers {1}, and its method returns one: split it into a query per answer, each with a name of its own; it has no method until then",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
}
