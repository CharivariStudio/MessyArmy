using FMOD;
using FMOD.Studio;
using FmodGodot;
using Godot;
using Loum.Presentation.Audio;

namespace MessyArmy;

/// <summary>
/// Messy's sounds on FMOD: a key is the event <c>event:/{name}</c>, its name a path, a channel a VCA for its volume
/// and a bus for its pause. A sound, a VCA or a bus FMOD doesn't have is said in Godot's output and does nothing: audio
/// never stops the game. The banks are loaded here, when the composition makes the service, their sounds in the
/// background (<see cref="Preload"/>); a channel looks its VCA and bus up on first use.
/// </summary>
internal sealed class FmodPlayerService : ISoundPlayer
{
    private static readonly string[] Banks = ["Master", "Master.strings", "sfx", "ui"];
    private readonly Dictionary<MessyAudioChannel, FmodAudioChannel> _channels = [];

    // The missing events said already: each said once.
    private static readonly HashSet<string> Said = [];

    // The banks' sounds loading, started when the service is made, and how far: 0 to 1.
    private readonly Task _loading;
    private float _done;

    /// <summary>One channel for each of <see cref="MessyAudioChannel"/>'s values, on its VCA and bus.</summary>
    public FmodPlayerService()
    {
        if (Available)
        {
            foreach (var bank in Banks)
                FmodAudioServer.LoadBank(BankFile(bank), loadSamples: true);
            // Checked through the studio system (getBank("bank:/…")): HasBankLoaded crashes.
        }
        foreach (var channel in Enum.GetValues<MessyAudioChannel>())
        {
            if (Paths(channel) is { } paths)
                _channels.Add(channel, new FmodAudioChannel(paths.Vca, paths.Bus));
        }
        _loading = Available ? WaitForBanks() : Task.CompletedTask;
    }

    // A bank's file: its source in the project, fresh even before the editor reimports it; in an export, which holds
    // only the copy Godot imported it to (the FmodGodot importer) and the .import file naming it, that copy, found as
    // Godot finds it: the remap's path, or its variant for a feature this platform has. The source when there's none.
    private static string BankFile(string bank)
    {
        var source = $"res://Audio/Banks/Desktop/{bank}.bank";
        if (Godot.FileAccess.FileExists(source)) // false in an export: FileExists doesn't follow the remap
            return source;
        using var import = new ConfigFile();
        if (import.Load($"{source}.import") != Godot.Error.Ok)
            return source;
        foreach (var key in import.GetSectionKeys("remap"))
        {
            var variant = key.StartsWith("path.", StringComparison.Ordinal) && OS.HasFeature(key["path.".Length..]);
            if (key != "path" && !variant)
                continue;
            var imported = import.GetValue("remap", key, "").AsString();
            if (imported.Length > 0 && Godot.FileAccess.FileExists(imported))
                return imported;
        }

        return source;
    }

    /// <summary>
    /// Whether FMOD runs: its native library loaded (Godot loads it as a GDExtension once its editor has scanned the
    /// project, <c>.godot/extension_list.cfg</c>) and its studio system up. Without it, every sound is silent, said
    /// once, and the composition still builds.
    /// </summary>
    internal static bool Available { get; } = Start();

    /// <inheritdoc/>
    public IAudioChannel Channel(MessyAudioChannel channel) =>
        _channels.TryGetValue(channel, out var found) ? found : FmodAudioChannel.None;

    /// <inheritdoc/>
    public ISound? Play(SoundKey<MessyAudioChannel> sound, float volume = 1f)
    {
        if (!TryCreate(sound, out var instance, out var path))
            return null;
        Fmod.Ok(instance.setVolume(Mathf.Clamp(volume, 0f, 1f)), "set a sound's volume");
        if (!Fmod.Ok(instance.start(), "start", path))
        {
            Fmod.Ok(instance.release(), "release", path);
            return null;
        }

        return new FmodSound(instance);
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

    // Each bank found (getBank, never HasBankLoaded, which crashes), then its samples loaded, once a frame on Godot's
    // thread, _done following the share of banks done. A bank missing or failing is said, and the wait goes on
    // without it.
    private async Task WaitForBanks()
    {
        if (Engine.GetMainLoop() is not SceneTree tree)
            return;
        var pending = new List<(string Name, Bank Bank)>();
        foreach (var name in Banks)
        {
            if (FmodAudioServer.Studio.getBank($"bank:/{name}", out var bank) == RESULT.OK && bank.isValid())
                pending.Add((name, bank));
            else
                GD.PrintErr($"[Audio] bank \"{name}\" isn't loaded: its sounds are silent");
        }

        var total = pending.Count;
        while (pending.Count > 0)
        {
            pending.RemoveAll(entry =>
            {
                if (entry.Bank.getSampleLoadingState(out var state) != RESULT.OK || state == LOADING_STATE.ERROR)
                {
                    GD.PrintErr($"[Audio] bank \"{entry.Name}\" couldn't load its sounds");
                    return true; // never a wait that doesn't end: the bank's sounds load on their first play
                }

                return state == LOADING_STATE.LOADED;
            });
            _done = (float)(total - pending.Count) / total;
            if (pending.Count > 0)
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }
    }

    /// <inheritdoc/>
    public void PlayOneShot(SoundKey<MessyAudioChannel> sound, float volume = 1f)
    {
        if (!TryCreate(sound, out var instance, out var path))
            return;
        Fmod.Ok(instance.setVolume(Mathf.Clamp(volume, 0f, 1f)), "set a sound's volume");
        Fmod.Ok(instance.start(), "start", path);
        Fmod.Ok(instance.release(), "release", path); // released now, FMOD frees it once it has played out
    }

    /// <inheritdoc/>
    public IReadOnlyList<SoundKey<MessyAudioChannel>> Missing(IEnumerable<SoundKey<MessyAudioChannel>> keys)
    {
        var missing = new List<SoundKey<MessyAudioChannel>>();
        foreach (var key in keys)
        {
            if (!Available || EventPath(key) is not { } path || !Exists(path, out _))
                missing.Add(key);
        }

        return missing;
    }

    // Each channel's VCA (its volume, its mute) and bus (its pause), as named in the FMOD Studio project; null for a
    // value that isn't one. Sfx is gameplay_sfx, not sfx, which holds the UI's bus too.
    private static (string Vca, string Bus)? Paths(MessyAudioChannel channel) =>
        channel switch
        {
            MessyAudioChannel.Music => ("vca:/Music", "bus:/music"),
            MessyAudioChannel.Sfx => ("vca:/SFX", "bus:/sfx/gameplay_sfx"),
            MessyAudioChannel.Ui => ("vca:/UI", "bus:/sfx/ui_sfx"),
            _ => null,
        };

    // A key's name is its event's path below event:/ (music/MX-main-menu), as Write sounds generates it.
    private static string? EventPath(SoundKey<MessyAudioChannel> sound) =>
        sound.IsValid && Paths(sound.Channel) is not null ? $"event:/{sound.Name}" : null;

    private static bool Start()
    {
        try
        {
            if (FmodAudioServer.Studio.isValid())
                return true;
            GD.PrintErr("[Audio] FMOD's studio system isn't initialised: every sound is silent.");
            return false;
        }
        // The one boundary with FMOD's native side: a library or an entry point missing, wrapped by its type
        // initializer or not.
        catch (Exception exception)
            when (exception is TypeInitializationException or DllNotFoundException or EntryPointNotFoundException)
        {
            GD.PrintErr(
                "[Audio] FMOD isn't loaded: open the project in Godot's editor once (or ./godot --headless --path MessyArmy "
                    + "--import), so Godot registers its GDExtension. Until then, every sound is silent. "
                    + exception.GetBaseException().Message
            );
            return false;
        }
    }

    private static bool Exists(string path, out EventDescription description) =>
        FmodAudioServer.Studio.getEvent(path, out description) == RESULT.OK && description.isValid();

    private static bool TryCreate(SoundKey<MessyAudioChannel> sound, out EventInstance instance, out string path)
    {
        instance = default;
        path = "";
        if (!Available)
            return false;
        if (EventPath(sound) is not { } found)
        {
            GD.PrintErr($"[Audio] a sound played with no key, or on no channel: {sound}");
            return false;
        }

        path = found;
        if (!Exists(path, out var description))
        {
            if (Said.Add(path)) // once a key: a footstep's every step would flood the output
                GD.PrintErr($"[Audio] no FMOD event \"{path}\"");
            return false;
        }

        return Fmod.Ok(description.createInstance(out instance), "create", path);
    }
}

/// <summary>
/// A sound FMOD plays: an event instance, released by <see cref="Stop"/>, after which it does nothing.
/// </summary>
internal sealed class FmodSound(EventInstance instance) : ISound
{
    private EventInstance _instance = instance;

    /// <inheritdoc/>
    public bool IsPlaying =>
        _instance.isValid()
        && _instance.getPlaybackState(out var state) == RESULT.OK
        && state != PLAYBACK_STATE.STOPPED;

    /// <inheritdoc/>
    public bool Paused
    {
        get => _instance.isValid() && _instance.getPaused(out var paused) == RESULT.OK && paused;
        set
        {
            if (_instance.isValid())
                Fmod.Ok(_instance.setPaused(value), "pause a sound");
        }
    }

    /// <inheritdoc/>
    public float Volume
    {
        get => _instance.isValid() && _instance.getVolume(out var volume) == RESULT.OK ? volume : 0f;
        set
        {
            if (_instance.isValid())
                Fmod.Ok(_instance.setVolume(Mathf.Clamp(value, 0f, 1f)), "set a sound's volume");
        }
    }

    /// <inheritdoc/>
    public void Stop(bool immediate = false)
    {
        if (!_instance.isValid())
            return;
        Fmod.Ok(_instance.stop(immediate ? STOP_MODE.IMMEDIATE : STOP_MODE.ALLOWFADEOUT), "stop a sound");
        // Released whether the stop worked or not: FMOD frees it once the fade is done.
        Fmod.Ok(_instance.release(), "release a sound");
        _instance = default;
    }

    /// <inheritdoc/>
    public void Dispose() => Stop(immediate: true);
}

/// <summary>
/// A channel on FMOD: its volume and mute on a VCA, its pause on a bus (FMOD's VCAs don't pause). Each is looked up
/// until found, so banks loaded after the channel was made still work; until then, its part does nothing, said once.
/// </summary>
internal sealed class FmodAudioChannel : IAudioChannel
{
    /// <summary>The channel for a value that isn't one: it does nothing.</summary>
    public static readonly FmodAudioChannel None = new("", "");

    private readonly string _vcaPath;
    private readonly string _busPath;

    // Not readonly: FMOD's handles are structs, called and assigned here (no defensive copy).
    private VCA _vca;
    private Bus _bus;
    private bool _vcaSaid;
    private bool _busSaid;
    private float _volume = 1f;
    private bool _muted;

    /// <summary>A channel on the VCA and the bus at those paths (<c>vca:/Music</c>, <c>bus:/Music</c>).</summary>
    public FmodAudioChannel(string vca, string bus)
    {
        _vcaPath = vca;
        _busPath = bus;
    }

    /// <inheritdoc/>
    public float Volume
    {
        get => _volume;
        set
        {
            _volume = Mathf.Clamp(value, 0f, 1f);
            Apply();
        }
    }

    /// <inheritdoc/>
    public bool Muted
    {
        get => _muted;
        set
        {
            _muted = value;
            Apply();
        }
    }

    /// <inheritdoc/>
    public bool Paused
    {
        get => FindBus() && _bus.getPaused(out var paused) == RESULT.OK && paused;
        set
        {
            if (FindBus())
                Fmod.Ok(_bus.setPaused(value), "pause", _busPath);
        }
    }

    private void Apply()
    {
        if (FindVca())
            Fmod.Ok(_vca.setVolume(_muted ? 0f : _volume), "set the volume of", _vcaPath);
    }

    private bool FindVca()
    {
        if (_vca.isValid())
            return true;
        if (!FmodPlayerService.Available || _vcaPath.Length == 0)
            return false;
        if (FmodAudioServer.Studio.getVCA(_vcaPath, out _vca) == RESULT.OK && _vca.isValid())
            return true;
        if (!_vcaSaid)
            GD.PrintErr($"[Audio] no FMOD VCA \"{_vcaPath}\" (its bank not loaded yet?): its volume does nothing");
        _vcaSaid = true;
        return false;
    }

    private bool FindBus()
    {
        if (_bus.isValid())
            return true;
        if (!FmodPlayerService.Available || _busPath.Length == 0)
            return false;
        if (FmodAudioServer.Studio.getBus(_busPath, out _bus) == RESULT.OK && _bus.isValid())
            return true;
        if (!_busSaid)
            GD.PrintErr($"[Audio] no FMOD bus \"{_busPath}\" (its bank not loaded yet?): its pause does nothing");
        _busSaid = true;
        return false;
    }
}

/// <summary>FMOD's results, said in Godot's output when they aren't OK.</summary>
internal static class Fmod
{
    /// <summary>
    /// Whether <paramref name="result"/> is OK; otherwise said, what failed named by <paramref name="what"/>.
    /// </summary>
    public static bool Ok(RESULT result, string what, string? path = null)
    {
        if (result == RESULT.OK)
            return true;
        GD.PrintErr(
            path is null ? $"[Audio] FMOD couldn't {what}: {result}" : $"[Audio] FMOD couldn't {what} {path}: {result}"
        );
        return false;
    }
}
