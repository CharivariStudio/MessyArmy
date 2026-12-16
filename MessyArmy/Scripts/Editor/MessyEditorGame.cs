#if TOOLS
using Godot;
using Loum.GodotKit.Editor;
using Loum.Presentation;
using Loum.Presentation.Audio;
using Messy.Content;
using Messy.Game;

namespace MessyArmy;

/// <summary>
/// What Loum's editor tools need of Messy (#143), named in <c>project.godot</c> under <c>loum/editor/game</c>: the
/// data folder, Messy's program as the build publishes it, the map's projection from <c>Terrain.tres</c>, the sub-tiles
/// its content was baked with, and the map objects whose footprint their scene's collision shapes draw
/// (<see cref="ObjectScenes"/>).
/// </summary>
[Tool]
public sealed partial class MessyEditorGame : EditorGame
{
    // The FMOD strings bank: every path of the FMOD project, its events' among them.
    private const string StringsBank = "res://Audio/Banks/Desktop/Master.strings.bank";

    // The map's TileSet, the one place the tile size is set (MapView).
    private const string Tiles = "res://Art/Tiles/Terrain.tres";

    /// <summary>
    /// Messy's data, outside Godot's project (decision 519): <c>Messy/Data</c> beside <c>MessyArmy/</c>, reached from
    /// <c>res://</c>.
    /// </summary>
    public override string DataFolder => "res://../Messy/Data";

    /// <summary>Messy's looks (decision 504), where its program writes them: the folder Messy.Cli.LooksTarget names.</summary>
    public override string LooksFolder => "res://Looks";

    /// <summary>
    /// Messy's program as every build of it publishes it, self-contained, for the language server too (decision 232):
    /// a Godot build of the project builds it first, its content's bake running it. Its folder is the platform the build
    /// published for, which the build writes in the repo's <c>artifacts/server/platform.txt</c>, beside Godot's project;
    /// empty when it never ran.
    /// </summary>
    public override string Program
    {
        get
        {
            var server = ProjectSettings.GlobalizePath("res://../artifacts/server/");
            var named = Path.Combine(server, "platform.txt");
            if (!File.Exists(named))
                return "";
            var platform = File.ReadAllText(named).Trim();
            return Path.Combine(server, platform, OperatingSystem.IsWindows() ? "Messy.Cli.exe" : "Messy.Cli");
        }
    }

    /// <inheritdoc/>
    public override Isometric Projection =>
        new(
            (
                ResourceLoader.Load<TileSet>(Tiles)
                ?? throw new InvalidOperationException($"`{Tiles}` isn't the map's TileSet: it sets the tile size.")
            )
                .TileSize
                .X
        );

    /// <summary>The data's <c>map: { sub_tiles }</c> as this build baked it (decision 445).</summary>
    public override int SubTiles => MapRules.SubTilesOf(BakedContent.Data);

    /// <inheritdoc/>
    public override bool Placed(string element) => MapRules.Placed(element);

    /// <summary>
    /// Messy's sounds: every event of its FMOD strings bank (<c>Audio/Banks/Desktop/Master.strings.bank</c>), a key
    /// each in <c>Audio/Generated/Sounds.g.cs</c>, its channel from its first folder: <c>music</c> Music, <c>ui</c> Ui,
    /// the rest Sfx.
    /// </summary>
    public override SoundsSource Sounds =>
        new(
            "res://Audio/Generated/Sounds.g.cs",
            new SoundKeysWriter.Target(
                "MessyArmy",
                "global::MessyArmy.MessyAudioChannel",
                folder =>
                    folder switch
                    {
                        "music" => nameof(MessyAudioChannel.Music),
                        "ui" => nameof(MessyAudioChannel.Ui),
                        _ => nameof(MessyAudioChannel.Sfx),
                    },
                StringsBank
            ),
            FmodEvents
        );

    /// <inheritdoc/>
    public override IReadOnlyList<(string Element, string Scene)> Footprinted
    {
        get
        {
            var elements = new List<(string, string)>();
            foreach (var (entry, scene) in ObjectScenes.All)
                elements.Add((MapRules.Element(entry), scene));
            return elements;
        }
    }

    // Every event's path below event:/, read from the strings bank by an FMOD Studio system of its own, released after:
    // the editor's own (FmodAudioServer's) may hold the banks already.
    private static List<string> FmodEvents()
    {
        Fmod("create an FMOD Studio system", FMOD.Studio.System.create(out var studio));
        try
        {
            // No audio device: it only reads the bank, on machines and runs with no sound too.
            Fmod("reach its core", studio.getCoreSystem(out var core));
            Fmod("set it silent", core.setOutput(FMOD.OUTPUTTYPE.NOSOUND_NRT));
            Fmod("start it", studio.initialize(1, FMOD.Studio.INITFLAGS.NORMAL, FMOD.INITFLAGS.NORMAL, IntPtr.Zero));
            Fmod(
                $"load {StringsBank}",
                studio.loadBankFile(
                    ProjectSettings.GlobalizePath(StringsBank),
                    FMOD.Studio.LOAD_BANK_FLAGS.NORMAL,
                    out var strings
                )
            );
            Fmod("count its paths", strings.getStringCount(out var count));
            var events = new List<string>();
            for (var i = 0; i < count; i++)
            {
                Fmod("read a path", strings.getStringInfo(i, out _, out var path));
                if (path.StartsWith("event:/", StringComparison.Ordinal))
                    events.Add(path["event:/".Length..]);
            }

            return events;
        }
        finally
        {
            studio.release(); // B1: a system that won't release leaves nothing to do but go on
        }
    }

    private static void Fmod(string what, FMOD.RESULT result)
    {
        if (result != FMOD.RESULT.OK)
            throw new InvalidOperationException($"FMOD couldn't {what}: {result}");
    }
}
#endif
