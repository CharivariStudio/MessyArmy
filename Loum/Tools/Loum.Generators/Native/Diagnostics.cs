using Microsoft.CodeAnalysis;

namespace Loum.Generators.Native;

/// <summary>
/// The header generator's errors (LOUM1201 and up), each at its header line: a line that looks
/// like a constant but isn't in the plain form it reads (CppRules H1). Listed in
/// AnalyzerReleases.Unshipped.md.
/// </summary>
internal static class Diagnostics
{
    private const string Category = "Loum.Native";

    public static readonly DiagnosticDescriptor NotPlain = new(
        "LOUM1201", "A header constant has the plain form",
        "\"{0}\" isn't in the form the generator reads: {1} (CppRules H1, decision 58)",
        Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor Twice = new(
        "LOUM1202", "A header constant is defined once",
        "{0} becomes C# {1}, already made from {2}: give each constant one name (decision 58)",
        Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor SecondEnum = new(
        "LOUM1203", "The headers have one enum, the statuses",
        "an enum besides the statuses' (at {0}): the only enum is loum_status's values, other constants are #defines; this one's values aren't generated (CppRules H1, decision 58)",
        Category, DiagnosticSeverity.Error, isEnabledByDefault: true);
}
