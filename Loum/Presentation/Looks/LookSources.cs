using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Loum.Presentation.Looks;

/// <summary>
/// The slots of a look's resource that the data owns (decision 100), and where it sets each: the resource's metadata
/// <see cref="Metadata"/>, a dictionary from each such property's name to its source, <c>buildings.yaml:24</c>, a file of
/// the data folder and its line. Written by the <c>looks</c> command (<see cref="LookCommand"/>); read by an engine's
/// inspector, which shows those slots read-only with their source and a way to the line.
/// </summary>
public static class LookSources
{
    /// <summary>
    /// The metadata's name: an underscore first, so Godot's inspector doesn't list it among the resource's own (the
    /// kit's inspector plugin shows each source under its slot instead).
    /// </summary>
    public const string Metadata = "_loum_data";

    /// <summary>A source as the metadata holds it: <c>buildings.yaml:24</c>.</summary>
    public static string Of(string file, int line)
    {
        ArgumentNullException.ThrowIfNull(file);
        return string.Create(CultureInfo.InvariantCulture, $"{file}:{line}");
    }

    /// <summary>
    /// A source read back: the file, from the data folder, and its line, from 1; false when <paramref name="source"/>
    /// isn't one (no colon, or no line after the last).
    /// </summary>
    public static bool TryParse(string? source, [NotNullWhen(true)] out string? file, out int line)
    {
        file = null;
        line = 0;
        var colon = source?.LastIndexOf(':', StringComparison.Ordinal) ?? -1;
        if (
            colon <= 0
            || !int.TryParse(source.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out line)
            || line < 1
        )
        {
            line = 0;
            return false;
        }
        file = source![..colon]; // !: a colon was found in it
        return true;
    }
}
