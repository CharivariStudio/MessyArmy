using Microsoft.CodeAnalysis;

namespace Loum.Presentation.Generators.Queries;

/// <summary>
/// The query methods' errors (#382): each says what's wrong and what to do. Ids after the console generator's, listed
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
}
