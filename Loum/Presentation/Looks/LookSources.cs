using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Loum.Presentation.Looks;

/// <summary>
/// Which slots of a look's resource the game's data sets, and where: the line of the data that sets each, kept in the
/// resource as metadata. The <c>looks</c> command writes them; an engine's inspector reads them to show those slots
/// read-only, with their source and a way to the line, since a value the data sets is changed in the data.
/// </summary>
/// <remarks>
/// Decision 100: the data owns those slots. The metadata <see cref="Metadata"/> is a dictionary from each such
/// property's name to its source, <c>buildings.yaml:24</c>, a file of the data folder and its line. Written by
/// <see cref="LookCommand"/>; read by the kit's inspector plugin.
/// </remarks>
public static class LookSources
{
    /// <summary>
    /// The name of the metadata that holds a look's sources: an underscore first, so Godot's inspector doesn't list it
    /// among the resource's own (the kit's inspector plugin shows each source under its slot instead).
    /// </summary>
    public const string Metadata = "_loum_data";

    /// <summary>A source as the metadata holds it: <c>buildings.yaml:24</c>.</summary>
    /// <param name="file">The data file, from the data folder.</param>
    /// <param name="line">The line, from 1.</param>
    /// <exception cref="ArgumentNullException"><paramref name="file"/> is null.</exception>
    public static string Of(string file, int line)
    {
        ArgumentNullException.ThrowIfNull(file);
        return string.Create(CultureInfo.InvariantCulture, $"{file}:{line}");
    }

    /// <summary>Reads back a source <see cref="Of"/> wrote.</summary>
    /// <param name="source">The source, as the metadata holds it: <c>buildings.yaml:24</c>.</param>
    /// <param name="file">The data file, from the data folder, when this returns true.</param>
    /// <param name="line">Its line, from 1, when this returns true; 0 otherwise.</param>
    /// <returns>False when <paramref name="source"/> isn't one: no colon, or no line from 1 after the last.</returns>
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
