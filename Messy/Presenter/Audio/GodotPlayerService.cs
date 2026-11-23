using Godot;
using Loum.Presentation.Audio;

namespace Messy.Presenter.Audio;

/// <summary>
/// Messy's sounds on Godot's own audio, the keys FMOD's: a key is the file
/// <c>res://Messy/Presenter/Art/Audio/{name}</c> (<c>.ogg</c>, <c>.wav</c> or <c>.mp3</c>), a
/// channel a bus of Godot's (<c>Music</c>, <c>SFX</c>, <c>UI</c>), added at run time when the project's bus layout has
/// none. The players live under a node of the service's own, added to the tree's root on Godot's next frame (a sound
/// asked for before that starts then), which always processes: pausing the game doesn't pause the audio, a channel's
/// <see cref="IAudioChannel.Paused"/> does. A sound it doesn't have is said in Godot's output and does nothing: audio
/// never stops the game. A looping stream played with <see cref="PlayOneShot"/> never ends, so never frees: loop
/// with <see cref="Play"/>. Every sound under its folder is preloaded in the background (<see cref="Preload"/>), a
/// sound asked for before loaded the moment it plays. Godot's main thread only.
/// </summary>
internal sealed class GodotPlayerService : ISoundPlayer, IDisposable
{
    private const string Root = "res://Messy/Presenter/Art/Audio";
    private static readonly string[] Extensions = [".ogg", ".wav", ".mp3"];

    // Always processing: Godot's pause would otherwise pause every player, and rewrite their StreamPaused.
    private readonly Node _players = new() { Name = "Audio", ProcessMode = Node.ProcessModeEnum.Always };
    private readonly Dictionary<MessyAudioChannel, GodotAudioChannel> _channels = [];
    private readonly Dictionary<string, AudioStream?> _streams = [];

    // The missing sounds said already: each said once.
    private static readonly HashSet<string> Said = [];
    private readonly bool _hasTree;

    // Every sound under Root loading, started when the service is made, and how far: 0 to 1.
    private readonly Task _loading;
    private float _done;

    /// <summary>The channels on their buses, and the players' node added to the tree on the next frame.</summary>
    public GodotPlayerService()
    {
        foreach (var channel in Enum.GetValues<MessyAudioChannel>())
        {
            if (Bus(channel) is { } bus)
                _channels.Add(channel, new GodotAudioChannel(bus));
        }

        // Deferred: a node may be constructing in the middle of the tree's own work, which refuses a child then.
        if (Engine.GetMainLoop() is SceneTree tree)
        {
            tree.Root.CallDeferred(Node.MethodName.AddChild, _players);
            _hasTree = true;
        }
        else
        {
            GD.PrintErr("[Audio] no scene tree: every sound is silent.");
        }

        _loading = _hasTree ? LoadAll() : Task.CompletedTask;
    }

    /// <inheritdoc/>
    public async Task Preload(IProgress<float>? progress = null)
    {
        var reported = -1f;
        while (!_loading.IsCompleted && Engine.GetMainLoop() is SceneTree tree)
        {
            if (_done > reported)
            {
                progress?.Report(_done);
                reported = _done;
            }

            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }

        await _loading;
        progress?.Report(1f);
    }

    /// <inheritdoc/>
    public IAudioChannel Channel(MessyAudioChannel channel) =>
        _channels.TryGetValue(channel, out var found) ? found : GodotAudioChannel.None;

    /// <inheritdoc/>
    public ISound? Play(SoundKey<MessyAudioChannel> sound, float volume = 1f)
    {
        var clamped = Mathf.Clamp(volume, 0f, 1f);
        return Start(sound, clamped) is { } voice ? new GodotSound(voice, clamped) : null;
    }

    /// <inheritdoc/>
    public void PlayOneShot(SoundKey<MessyAudioChannel> sound, float volume = 1f)
    {
        if (Start(sound, Mathf.Clamp(volume, 0f, 1f)) is { } voice)
            voice.Player.Finished += voice.Player.QueueFree; // freed once played out
    }

    /// <inheritdoc/>
    public IReadOnlyList<SoundKey<MessyAudioChannel>> Missing(IEnumerable<SoundKey<MessyAudioChannel>> keys)
    {
        var missing = new List<SoundKey<MessyAudioChannel>>();
        foreach (var key in keys)
        {
            if (Stream(key) is null)
                missing.Add(key);
        }

        return missing;
    }

    /// <summary>Frees the players' node, every sound with it; nothing plays after.</summary>
    public void Dispose()
    {
        if (GodotObject.IsInstanceValid(_players))
            _players.QueueFree();
    }

    // Each channel's bus; null for a value that isn't one.
    private static string? Bus(MessyAudioChannel channel) =>
        channel switch
        {
            MessyAudioChannel.Music => "Music",
            MessyAudioChannel.Sfx => "SFX",
            MessyAudioChannel.Ui => "UI",
            _ => null,
        };

    // A player for the sound, under the players' node, playing (or about to, once the node is in the tree).
    private Voice? Start(SoundKey<MessyAudioChannel> sound, float volume)
    {
        if (!_hasTree)
            return null;
        if (!GodotObject.IsInstanceValid(_players) || _players.IsQueuedForDeletion())
        {
            GD.PrintErr($"[Audio] the player is disposed: {sound.Channel}/{sound.Name} isn't played");
            return null;
        }

        if (Stream(sound) is not { } stream || !_channels.TryGetValue(sound.Channel, out var channel))
        {
            if (Said.Add(sound.Name)) // once a key: a footstep's every step would flood the output
                GD.PrintErr($"[Audio] no sound for {sound.Channel}/{sound.Name} under {Root}");
            return null;
        }

        var player = new AudioStreamPlayer
        {
            Stream = stream,
            Bus = channel.Bus,
            VolumeDb = GodotSound.Decibels(volume),
        };
        var voice = channel.Add(player);
        _players.AddChild(player);
        if (_players.IsInsideTree())
        {
            player.Play();
            channel.Apply(voice);
        }
        else
        {
            // After the deferred AddChild of the players' node, deferred calls running in order; not if it was stopped
            // meanwhile. Its pause set again after: entering the tree resets it.
            Callable
                .From(() =>
                {
                    if (!voice.Alive)
                        return;
                    player.Play();
                    channel.Apply(voice);
                })
                .CallDeferred();
        }

        return voice;
    }

    // Every sound under Root loaded on Godot's loader threads, checked once a frame on the main one; each kept in
    // _streams under its path without extension, as Stream looks it up. A file that fails is said and left out.
    private async Task LoadAll()
    {
        var files = new List<string>();
        Collect(Root, files);
        foreach (var file in files)
            ResourceLoader.LoadThreadedRequest(file, nameof(AudioStream));

        var tree = (SceneTree)Engine.GetMainLoop();
        var total = files.Count;
        while (files.Count > 0)
        {
            files.RemoveAll(file =>
            {
                switch (ResourceLoader.LoadThreadedGetStatus(file))
                {
                    case ResourceLoader.ThreadLoadStatus.Loaded:
                        _streams[Path.ChangeExtension(file, null)] =
                            ResourceLoader.LoadThreadedGet(file) as AudioStream;
                        return true;
                    case ResourceLoader.ThreadLoadStatus.InProgress:
                        return false;
                    default:
                        GD.PrintErr($"[Audio] couldn't load {file}");
                        return true;
                }
            });
            _done = (float)(total - files.Count) / total;
            if (files.Count > 0)
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }
    }

    // The sound files under a folder, its subfolders' too. ResourceLoader.ListDirectory, not DirAccess: in an exported
    // game the files are in the .pck, remapped, and it lists them as the editor does.
    private static void Collect(string folder, List<string> files)
    {
        if (!DirAccess.DirExistsAbsolute(folder))
            return;
        foreach (var entry in ResourceLoader.ListDirectory(folder))
        {
            var path = $"{folder}/{entry.TrimEnd('/')}";
            if (entry.EndsWith('/', StringComparison.Ordinal))
                Collect(path, files);
            else if (Array.IndexOf(Extensions, Path.GetExtension(entry)) >= 0)
                files.Add(path);
        }
    }

    // The stream for the key, loaded once; null when the key has no file.
    private AudioStream? Stream(SoundKey<MessyAudioChannel> sound)
    {
        if (!sound.IsValid || Bus(sound.Channel) is null)
            return null;
        var path = $"{Root}/{sound.Name}"; // a key's name is a path: music/MX-main-menu, as Write sounds generates it
        if (_streams.TryGetValue(path, out var cached))
            return cached;

        AudioStream? stream = null;
        foreach (var extension in Extensions)
        {
            if (ResourceLoader.Exists(path + extension))
            {
                stream = GD.Load<AudioStream>(path + extension);
                break;
            }
        }

        _streams[path] = stream;
        return stream;
    }
}

/// <summary>
/// A player and its own pause, apart from its channel's: it plays paused while either is, as FMOD keeps an instance's
/// pause apart from its bus's.
/// </summary>
internal sealed class Voice(AudioStreamPlayer player, GodotAudioChannel channel)
{
    /// <summary>The player.</summary>
    public AudioStreamPlayer Player { get; } = player;

    /// <summary>The channel it plays on, whose pause it follows too.</summary>
    public GodotAudioChannel Channel { get; } = channel;

    /// <summary>Paused by its owner, whatever its channel.</summary>
    public bool Paused { get; set; }

    /// <summary>Whether its player is still there, not freed nor about to be.</summary>
    public bool Alive => GodotObject.IsInstanceValid(Player) && !Player.IsQueuedForDeletion();
}

/// <summary>
/// A sound Godot plays: a player of its own, freed by <see cref="Stop"/> (after its fade-out), after which it does
/// nothing. Finished, it's no longer playing, and its player waits for its owner's stop.
/// </summary>
internal sealed class GodotSound : ISound
{
    /// <summary>How long a stop that isn't immediate fades out over.</summary>
    public const double FadeSeconds = 1.0;

    // A volume of 0 as Godot's quietest: -80 dB is silent.
    private const float Silent = -80f;

    private readonly Voice _voice;
    private bool _finished;
    private bool _stopped;
    private float _volume;

    /// <summary>The sound <paramref name="voice"/> plays, at <paramref name="volume"/>, already clamped.</summary>
    public GodotSound(Voice voice, float volume)
    {
        _voice = voice;
        _volume = volume;
        voice.Player.Finished += () => _finished = true;
    }

    /// <inheritdoc/>
    public bool IsPlaying => !_stopped && !_finished && _voice.Alive;

    /// <inheritdoc/>
    public bool Paused
    {
        get => IsPlaying && _voice.Paused;
        set
        {
            if (!IsPlaying)
                return;
            _voice.Paused = value;
            _voice.Channel.Apply(_voice);
        }
    }

    /// <inheritdoc/>
    public float Volume
    {
        get => IsPlaying ? _volume : 0f;
        set
        {
            if (!IsPlaying)
                return;
            _volume = Mathf.Clamp(value, 0f, 1f);
            _voice.Player.VolumeDb = Decibels(_volume);
        }
    }

    /// <summary>A linear volume, 0 to 1, as Godot's decibels.</summary>
    public static float Decibels(float volume)
    {
        var clamped = Mathf.Clamp(volume, 0f, 1f);
        return clamped <= 0f ? Silent : Mathf.Max(Mathf.LinearToDb(clamped), Silent);
    }

    /// <inheritdoc/>
    public void Stop(bool immediate = false)
    {
        if (_stopped)
            return;
        _stopped = true;
        if (!_voice.Alive)
            return;
        var player = _voice.Player;
        if (immediate || _finished || !player.IsInsideTree() || player.StreamPaused)
        {
            player.Stop();
            player.QueueFree();
            return;
        }

        var fade = player.CreateTween();
        fade.TweenProperty(player, new NodePath(AudioStreamPlayer.PropertyName.VolumeDb), Silent, FadeSeconds);
        fade.TweenCallback(Callable.From(player.QueueFree));
    }

    /// <inheritdoc/>
    public void Dispose() => Stop(immediate: true);
}

/// <summary>
/// A channel on a bus of Godot's: its volume and mute the bus's own, its pause each of its players' (a bus doesn't
/// pause), kept apart from their own. A bus the project's layout lacks is added, sending to Master; commit a
/// <c>default_bus_layout.tres</c> with the three to tune them in the editor.
/// </summary>
internal sealed class GodotAudioChannel : IAudioChannel
{
    /// <summary>The channel for a value that isn't one: it does nothing.</summary>
    public static readonly GodotAudioChannel None = new(null);

    private readonly List<Voice> _voices = [];
    private float _volume = 1f;
    private bool _paused;

    /// <summary>A channel on the bus named <paramref name="bus"/>; none for <see cref="None"/>.</summary>
    public GodotAudioChannel(string? bus)
    {
        Bus = bus ?? "Master";
        if (bus is null || AudioServer.GetBusIndex(bus) >= 0)
            return;
        AudioServer.AddBus();
        var index = AudioServer.BusCount - 1;
        AudioServer.SetBusName(index, bus);
        AudioServer.SetBusSend(index, "Master");
        GD.Print($"[Audio] no bus \"{bus}\" in the project's layout: added, sending to Master");
    }

    /// <summary>The bus its players play on.</summary>
    public string Bus { get; }

    /// <inheritdoc/>
    public float Volume
    {
        get => _volume;
        set
        {
            _volume = Mathf.Clamp(value, 0f, 1f);
            if (Index() is { } index)
                AudioServer.SetBusVolumeDb(index, GodotSound.Decibels(_volume));
        }
    }

    /// <inheritdoc/>
    public bool Muted
    {
        get => Index() is { } index && AudioServer.IsBusMute(index);
        set
        {
            if (Index() is { } index)
                AudioServer.SetBusMute(index, value);
        }
    }

    /// <inheritdoc/>
    public bool Paused
    {
        get => _paused;
        set
        {
            _paused = value;
            _voices.RemoveAll(voice => !voice.Alive);
            foreach (var voice in _voices)
                Apply(voice);
        }
    }

    /// <summary>A player of this channel's, kept sound or one-shot: paused with it.</summary>
    public Voice Add(AudioStreamPlayer player)
    {
        _voices.RemoveAll(voice => !voice.Alive);
        var added = new Voice(player, this);
        _voices.Add(added);
        return added;
    }

    /// <summary>Sets the player's pause: paused while its owner or this channel pauses it.</summary>
    public void Apply(Voice voice)
    {
        if (voice.Alive)
            voice.Player.StreamPaused = voice.Paused || _paused;
    }

    private int? Index() => Bus != "Master" && AudioServer.GetBusIndex(Bus) is >= 0 and var index ? index : null;
}
