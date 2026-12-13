#if TOOLS
using Godot;
using Loum.Presentation.Audio;

namespace Loum.GodotKit.Editor;

/// <summary>
/// Where a game's sound keys come from and where they're written, for Write sounds: what the game gives in
/// <see cref="EditorGame.Sounds"/>. Only the editor's builds have it.
/// </summary>
/// <param name="File">The generated file, a <c>res://</c> path: never edited by hand.</param>
/// <param name="Target">Its namespace and its channels' enum: a sound's channel is its first folder.</param>
/// <param name="Paths">The game's sounds' paths (<c>music/MX-main-menu</c>), read when the tool runs.</param>
public sealed record SoundsSource(string File, SoundKeysWriter.Target Target, Func<IReadOnlyList<string>> Paths);

/// <summary>
/// Write sounds, the editor tool that writes the game's sound keys from its sounds (an FMOD strings bank, a folder:
/// <see cref="EditorGame.Sounds"/> says), a key each, nested by folder, with <c>All</c>. It writes only when the text
/// changes, and says what it did. The editor runs it when a bank is reimported, unless unticked in the Loum dock; the
/// menu, the dock or a headless run (<see cref="EditorToolRunner"/>) runs it whenever. Only the editor's builds have
/// it.
/// </summary>
public static class SoundsTool
{
    /// <summary>The tool's name, in Project > Tools > Loum and the Loum dock.</summary>
    public const string Name = "Write sounds";

    /// <summary>Writes the game's sound keys now, as the menu does.</summary>
    /// <param name="game">The game, as <see cref="EditorGame.Load"/> finds it.</param>
    /// <returns>
    /// Whether it could, and the lines it says: where it wrote, that the file is up to date, or why it couldn't; first,
    /// as a warning, each sound or folder whose name was taken already (by another, its folder's own class, or
    /// <c>All</c>), with the name it took.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="game"/> is null.</exception>
    public static (bool Done, IReadOnlyList<string> Lines) Run(EditorGame game)
    {
        ArgumentNullException.ThrowIfNull(game);
        if (game.Sounds is not { } sounds)
            return (false, ["the game names no sounds: override EditorGame.Sounds"]);
        var paths = sounds.Paths();
        if (paths.Count == 0)
            return (false, [$"no sound found in {sounds.Target.Source}"]);

        var (text, notes) = SoundKeysWriter.Write(paths, sounds.Target);
        var lines = new List<string>();
        foreach (var note in notes)
            lines.Add($"warning: {note}");
        var file = ProjectSettings.GlobalizePath(sounds.File);
        if (File.Exists(file) && File.ReadAllText(file) == text)
        {
            lines.Add($"{paths.Count} sounds: {sounds.File} is up to date");
            return (true, lines);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(file)!); // !: a res:// file's path has a folder
        File.WriteAllText(file, text);
        lines.Add($"{paths.Count} sounds written to {sounds.File}: build to use them");
        return (true, lines);
    }
}
#endif
