using System.Globalization;
using Loum.Authoring;
using Loum.Presentation.Looks;

namespace Loum.TestSupport;

/// <summary>
/// Loum's <c>looks</c> command for a game's tests (decision 504): the looks its data writes, into a project folder the
/// test gives rather than the working directory, so a test checks what it commits is what its data writes.
/// </summary>
public static class LookKit
{
    /// <summary>
    /// Writes <paramref name="folder"/>'s looks with <paramref name="game"/>'s declarations into the project folder
    /// <paramref name="project"/> as <paramref name="target"/> says, as <c>looks</c> does from there, never saying the
    /// program is stale: the exit code and every line it printed.
    /// </summary>
    /// <param name="assets">The data's assets root, from <paramref name="project"/>.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static (int Code, string Output) Write(
        string folder,
        GameDefinition game,
        string assets,
        LookTarget target,
        string project
    )
    {
        ArgumentNullException.ThrowIfNull(folder);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        var code = LookCommand.Run([folder], game, assets, target, project, output, stale: false, replace: null);
        return (code, output.ToString());
    }
}
