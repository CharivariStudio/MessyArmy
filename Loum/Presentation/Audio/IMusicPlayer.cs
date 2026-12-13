namespace Loum.Presentation.Audio;

/// <summary>
/// Plays the game's music, one piece at a time: a new piece fades the one playing out, and the one playing, asked for
/// again, goes on. A node takes the game's player by <c>[Inject]</c>. Use it from the engine's main thread.
/// </summary>
/// <typeparam name="TChannel">The game's enum of audio channels, the one its sound keys carry.</typeparam>
/// <remarks>
/// Messy's player plays its music through its <see cref="ISoundPlayer{TChannel}"/>, and binds it as an interface of its
/// own naming its channels (<c>IMusicPlayer</c>), so a node writes no channel type.
/// </remarks>
public interface IMusicPlayer<TChannel>
    where TChannel : struct, Enum
{
    /// <summary>The music playing now; <c>default</c> when none is, stopped or played out.</summary>
    SoundKey<TChannel> Current { get; }

    /// <summary>
    /// Plays <paramref name="music"/>, the piece playing fading out; does nothing when it's the one playing already.
    /// </summary>
    /// <param name="music">The music, by its generated key.</param>
    void Play(SoundKey<TChannel> music);

    /// <summary>Stops the music playing, if any.</summary>
    /// <param name="immediate">True to cut it at once; false, the default, to fade it out.</param>
    void Stop(bool immediate = false);
}
