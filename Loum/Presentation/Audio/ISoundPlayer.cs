namespace Loum.Presentation.Audio;

/// <summary>
/// Plays the game's sounds by their keys: <see cref="Play"/> for one its caller keeps and stops,
/// <see cref="PlayOneShot"/> for one that plays out on its own, and each channel's volume through
/// <see cref="Channel"/>. The keys are generated from the game's sounds (the editor's Write sounds), so a sound renamed
/// there stops the build. A node takes the game's player by <c>[Inject]</c>. Use it from the engine's main thread.
/// </summary>
/// <typeparam name="TChannel">The game's enum of audio channels, the one its sound keys carry.</typeparam>
/// <remarks>
/// An engine's to implement, on its main thread: Messy's are on FMOD and on Godot's own audio, bound as an interface of
/// the game's naming its channels (<c>ISoundPlayer</c>), so a node writes no channel type.
/// </remarks>
/// <example>
/// A sound kept while its node lives, and one that plays out, each by its generated key:
/// <code source="Docs/Presenter/Snippets/Kit/Audio.cs" region="PlayByKey" lang="csharp"/>
/// </example>
public interface ISoundPlayer<TChannel>
    where TChannel : struct, Enum
{
    /// <summary>The channel's volume, mute and pause: the same object each time it's asked for.</summary>
    /// <param name="channel">The channel, one of the game's enum.</param>
    IAudioChannel Channel(TChannel channel);

    /// <summary>
    /// Starts a sound the caller keeps, to change or stop: its owner stops or disposes it, finished or not.
    /// </summary>
    /// <param name="sound">The sound, by its generated key.</param>
    /// <param name="volume">Its own volume, from 0 to 1, linear; a value outside is clamped.</param>
    /// <returns>The sound playing; null when the key names no sound this player has.</returns>
    ISound? Play(SoundKey<TChannel> sound, float volume = 1f);

    /// <summary>
    /// Plays a sound once, released on its own when it has played out: a click, an impact. When the key names no sound
    /// this player has, nothing plays and a message says so.
    /// </summary>
    /// <param name="sound">The sound, by its generated key.</param>
    /// <param name="volume">Its own volume, from 0 to 1, linear; a value outside is clamped.</param>
    void PlayOneShot(SoundKey<TChannel> sound, float volume = 1f);

    /// <summary>
    /// The keys among <paramref name="keys"/> this player has no sound for: what a game checks once, at startup, with
    /// every key its generated sounds list (their <c>All</c>), to warn of a sound gone from the engine's assets.
    /// </summary>
    /// <param name="keys">The keys to check.</param>
    /// <returns>Those it has no sound for; empty when it has them all.</returns>
    IReadOnlyList<SoundKey<TChannel>> Missing(IEnumerable<SoundKey<TChannel>> keys);

    /// <summary>
    /// Waits until every sound this player preloads is ready, so that none played after waits for its data: what a
    /// loading screen waits on. The load starts when the player is made, and every call waits on that one load; it's
    /// done at once for a player with nothing to preload.
    /// </summary>
    /// <param name="progress">Told how far the load is, from 0 to 1: a loading screen's bar.</param>
    /// <returns>Done once the sounds are loaded, or failed to and been reported.</returns>
    Task Preload(IProgress<float>? progress = null);
}
