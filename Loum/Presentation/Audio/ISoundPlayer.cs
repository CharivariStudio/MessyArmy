namespace Loum.Presentation.Audio;

/// <summary>
/// Plays sounds by their key, on the channels <typeparamref name="TChannel"/> names: an engine's to implement, on its
/// main thread.
/// </summary>
/// <example>
/// A sound kept while its node lives, and one that plays out, each by its generated key:
/// <code source="Docs/Presenter/Snippets/Kit/Audio.cs" region="PlayByKey" lang="csharp"/>
/// </example>
public interface ISoundPlayer<TChannel>
    where TChannel : struct, Enum
{
    /// <summary>The channel, the same object each time.</summary>
    IAudioChannel Channel(TChannel channel);

    /// <summary>
    /// A sound to keep, change and stop (its owner stops it); null when the key names no sound this player has.
    /// </summary>
    ISound? Play(SoundKey<TChannel> sound, float volume = 1f);

    /// <summary>
    /// A sound that plays out and releases itself; nothing but a message when the key names no sound.
    /// </summary>
    void PlayOneShot(SoundKey<TChannel> sound, float volume = 1f);

    /// <summary>The keys this player has no sound for: checked once, at startup.</summary>
    IReadOnlyList<SoundKey<TChannel>> Missing(IEnumerable<SoundKey<TChannel>> keys);

    /// <summary>
    /// Every sound this player preloads, ready: played after it, none waits for its data. One load for every call,
    /// started when the player is made; done at once for a player with nothing to preload.
    /// </summary>
    /// <param name="progress">Told from 0 to 1 as it loads.</param>
    Task Preload(IProgress<float>? progress = null);
}
