using System.Text;

namespace Loum.Presentation;

/// <summary>
/// A file a tool writes whole (decisions 441 and 504): only when its text changes, UTF-8 with no byte order mark, the
/// new text first written to a file of a name of its own beside it (a symbolic link's target, so the link stays), with
/// its mode, which then replaces it, so a failure, or another run at once, leaves the old file whole.
/// </summary>
internal static class ToolFiles
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// <paramref name="text"/> written at <paramref name="path"/> when it isn't the file's already: why it wasn't (null
    /// when it was, or needn't be), and whether it was. A read-only file is refused.
    /// </summary>
    /// <param name="shown">How a message names the file: <c>Generated/footprints.yaml</c>.</param>
    /// <param name="replace">How the file written beside replaces it: <see cref="Replace"/>, or a test's.</param>
    public static (string? Refused, bool Wrote) Write(
        string path,
        string text,
        string shown,
        Action<string, string> replace
    )
    {
        string? beside = null;
        try
        {
            // A symbolic link's target written, the link kept; a new file, its folder made first.
            // Whole, so the file beside is too, as .NET's messages name it (a relative folder included).
            var target = Path.GetFullPath(
                new FileInfo(path).LinkTarget is null
                    ? path
                    : new FileInfo(path).ResolveLinkTarget(returnFinalTarget: true)!.FullName // !: a link's
            );
            if (File.Exists(target))
            {
                if (File.ReadAllText(target) == text)
                    return (null, false);
                if ((File.GetAttributes(target) & FileAttributes.ReadOnly) != 0)
                    return ($"`{shown}` is read-only: make it writable, then write again.", false);
            }
            else
            {
                _ = Directory.CreateDirectory(Path.GetDirectoryName(target)!); // !: a file's folder
            }
            // Not a file any reader takes for its own (`.yaml`, `.tres`, `.cs`); a name of its own, so two runs at once
            // never share one.
            beside = Path.Combine(
                Path.GetDirectoryName(target)!, // !: a file's folder
                $".{Path.GetFileName(target)}.{Guid.NewGuid():N}.writing"
            );
            try
            {
                File.WriteAllBytes(beside, Utf8.GetBytes(text));
                if (!OperatingSystem.IsWindows() && File.Exists(target))
                    File.SetUnixFileMode(beside, File.GetUnixFileMode(target));
                replace(beside, target);
            }
            finally
            {
                File.Delete(beside); // gone once moved; left by a failure, removed
            }
            return (null, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Said of the file, never of the file beside it, nor in .NET's words.
            var why =
                e is UnauthorizedAccessException ? "this user may not write it or its folder"
                : beside is null ? Said(e)
                : Said(e).Replace(beside, shown, StringComparison.Ordinal);
            return ($"`{shown}` couldn't be written ({why}), so it's as it was.", false);
        }
    }

    // How much coarser a file system's times may be than the clock: a file written as a run began counts as since.
    private static readonly TimeSpan ClockMargin = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The files <see cref="Write"/> writes beside its targets before it replaces them, deleted from
    /// <paramref name="folder"/> (and the folders below it when <paramref name="deep"/>) when written since
    /// <paramref name="since"/> (UTC, less a second for the file system's coarser clock), a stopped run's start: what a
    /// run stopped at its time limit left (decision 448), its own cleanup never run; how many there were. Those beside
    /// a file named <paramref name="file"/> only, or beside any when it's null. A run in another process at once (a
    /// headless one, one by hand) isn't guarded against: its file deleted under it, it says it couldn't write.
    /// </summary>
    public static int DeleteLeftovers(string folder, string? file, DateTime since, bool deep)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (!Directory.Exists(folder))
            return 0;
        var deleted = 0;
        foreach (
            var left in Directory.GetFiles(
                folder,
                $".{file ?? "*"}.*.writing",
                deep ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly
            )
        )
        {
            if (File.GetLastWriteTimeUtc(left) + ClockMargin < since)
                continue;
            File.Delete(left);
            deleted++;
        }
        return deleted;
    }

    /// <summary>The file written beside moved over the target: how <see cref="Write"/> replaces a file.</summary>
    public static void Replace(string from, string to) => File.Move(from, to, overwrite: true);

    /// <summary>
    /// An exception's message for a designer: its first line, without .NET's own wording (a parameter's name, its
    /// value) and its last full stop.
    /// </summary>
    public static string Said(Exception e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var first = e.Message.Split('\n')[0].TrimEnd('\r');
        var parameter = first.IndexOf(" (Parameter '", StringComparison.Ordinal);
        return (parameter < 0 ? first : first[..parameter]).TrimEnd('.', ' ');
    }
}
