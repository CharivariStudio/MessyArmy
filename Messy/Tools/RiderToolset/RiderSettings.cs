// The merge RiderToolset.cs writes Rider's .NET CLI path with (#442), apart so that Messy.Tests compiles it too.

using System.Security;
using System.Text;

namespace Messy.Tools;

/// <summary>
/// Rider's personal settings for a solution, <c>Messy.sln.DotSettings.user</c>: a <c>wpf:ResourceDictionary</c> of
/// entries, one a line, each keyed by its setting's path. One entry is set as text, the rest of the file kept as it is,
/// byte for byte: it holds the user's own settings (unit-test sessions, recent paths), and Rider writes it in this
/// layout itself, UTF-8 with a byte order mark.
/// </summary>
internal static class RiderSettings
{
    /// <summary>Rider's Settings → Build, Execution, Deployment → Toolset and Build → .NET CLI executable path.</summary>
    public const string DotNetCliKey = "/Default/Environment/Hierarchy/Build/BuildTool/DotNetCliExePath/@EntryValue";

    private const string Header =
        "<wpf:ResourceDictionary xml:space=\"preserve\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" "
        + "xmlns:s=\"clr-namespace:System;assembly=mscorlib\" "
        + "xmlns:ss=\"urn:shemas-jetbrains-com:settings-storage-xaml\" "
        + "xmlns:wpf=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">";

    private const string Footer = "</wpf:ResourceDictionary>";

    // Strict: a file that isn't UTF-8 is left alone rather than written back with its bad bytes replaced.
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// The file's bytes with its .NET CLI path set to <paramref name="cliPath"/>, its byte order mark kept or not as it
    /// was; a new file, with one, when <paramref name="existing"/> is null. Null when the file isn't one this knows how
    /// to edit, so that it's left alone.
    /// </summary>
    public static byte[]? WithDotNetCli(byte[]? existing, string cliPath)
    {
        var preamble = Encoding.UTF8.Preamble;
        var bom = existing is null || existing.AsSpan().StartsWith(preamble);
        string? text = null;
        if (existing is not null)
        {
            try
            {
                text = Utf8.GetString(existing.AsSpan(bom ? preamble.Length : 0));
            }
            catch (DecoderFallbackException)
            {
                return null;
            }
        }

        var merged = WithDotNetCli(text, cliPath);
        if (merged is null)
            return null;
        var body = Utf8.GetBytes(merged);
        return bom ? [.. preamble, .. body] : body;
    }

    /// <summary>
    /// The file's text with its .NET CLI path set to <paramref name="cliPath"/>: the entry's value replaced where there
    /// is one, else the entry added last; a new file, in Rider's layout, when <paramref name="existing"/> is null. Null
    /// when the file isn't in that layout (no closing tag, or the entry written some other way than
    /// <c>&lt;s:String x:Key="..."&gt;value&lt;/s:String&gt;</c>).
    /// </summary>
    public static string? WithDotNetCli(string? existing, string cliPath)
    {
        var entry = $"<s:String x:Key=\"{DotNetCliKey}\">{SecurityElement.Escape(cliPath)}</s:String>";
        if (existing is null)
            return $"{Header}\n\t{entry}{Footer}";

        var key = $"x:Key=\"{DotNetCliKey}\"";
        var at = existing.IndexOf(key, StringComparison.Ordinal);
        if (at >= 0)
        {
            const string Open = "<s:String ";
            const string Close = "</s:String>";
            var start = existing.LastIndexOf(Open, at, StringComparison.Ordinal);
            if (start < 0 || existing.AsSpan(start, at - start).Trim().Length != Open.Trim().Length)
                return null;
            // The value runs from the key's '>' to the first '<', its own being escaped: that '<' has to close it.
            var value = at + key.Length;
            if (value >= existing.Length || existing[value] != '>')
                return null;
            var end = existing.IndexOf('<', value + 1, StringComparison.Ordinal);
            if (end < 0 || !existing.AsSpan(end).StartsWith(Close, StringComparison.Ordinal))
                return null;
            return string.Concat(existing.AsSpan(0, start), entry, existing.AsSpan(end + Close.Length));
        }

        var footer = existing.LastIndexOf(Footer, StringComparison.Ordinal);
        if (footer < 0)
            return null;
        // The file's own line ending, from the one after its opening tag: a value can hold either.
        var opened = existing.IndexOf('>', StringComparison.Ordinal) + 1;
        var newline = existing.AsSpan(opened).StartsWith("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        return string.Concat(existing.AsSpan(0, footer), $"{newline}\t{entry}", existing.AsSpan(footer));
    }
}
