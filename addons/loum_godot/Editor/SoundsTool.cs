#if TOOLS
using Godot;
using Loum.Presentation.Audio;

namespace Loum.GodotKit.Editor;

/// <summary>Where a game's sound keys come from and go, for Write sounds (<see cref="EditorGame.Sounds"/>).</summary>
/// <param name="File">The generated file, a <c>res://</c> path: never edited by hand.</param>
/// <param name="Target">Its namespace, the channels' enum, a sound's channel from its first folder.</param>
/// <param name="Paths">The game's sounds' paths (<c>music/MX-main-menu</c>), read when the tool runs.</param>
public sealed record SoundsSource(string File, SoundKeysWriter.Target Target, Func<IReadOnlyList<string>> Paths);

/// <summary>
/// Write sounds: rewrites the game's generated sound keys from its sounds (an FMOD strings bank, a folder: the game
/// says, <see cref="EditorGame.Sounds"/>), a key each, nested by folder, with <c>All</c>. It writes only when the text
/// changes, and says what it settled. The editor runs it when a bank is reimported, the menu or a script whenever.
/// </summary>
public static class SoundsTool
{
    /// <summary>The tool's name, in Project > Tools > Loum and the Loum dock.</summary>
    public const string Name = "Write sounds";

    /// <summary>Writes the game's keys; whether it could, and what it says.</summary>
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
