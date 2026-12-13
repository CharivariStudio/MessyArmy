namespace Loum.Presentation.Audio;

/// <summary>
/// One of the game's audio channels, such as its music or the interface's sounds: a volume, a mute and a pause that act
/// on every sound playing on it at once. Get it from <see cref="ISoundPlayer{TChannel}.Channel"/>, as a settings menu
/// would to set the music's volume. Use it from the engine's main thread, as the whole audio side.
/// </summary>
/// <remarks>
/// A bus of the engine's audio, the engine's to implement: Messy's FMOD player sets a VCA's volume and a bus's pause.
/// </remarks>
public interface IAudioChannel
{
    /// <summary>
    /// The channel's volume, from 0 (silent) to 1 (full), linear; a value outside is clamped. Kept while
    /// <see cref="Muted"/>, so unmuting gives it back.
    /// </summary>
    float Volume { get; set; }

    /// <summary>Whether the channel is silent. Its <see cref="Volume"/> is kept for when it's unmuted.</summary>
    bool Muted { get; set; }

    /// <summary>Whether every sound on the channel is paused: unpaused, each resumes where it was.</summary>
    bool Paused { get; set; }
}
