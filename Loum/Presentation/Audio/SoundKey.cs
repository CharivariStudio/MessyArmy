namespace Loum.Presentation.Audio;

/// <summary>
/// A sound, by its name and the channel it plays on, neutral between engines: each player maps the name to its own
/// asset. A game doesn't write them: they're generated from its sounds (the editor's Write sounds), a key each, and
/// handed to <see cref="ISoundPlayer{TChannel}"/> and <see cref="IMusicPlayer{TChannel}"/>.
/// </summary>
/// <typeparam name="TChannel">The game's enum of audio channels.</typeparam>
/// <param name="Channel">The channel the sound plays on, whose volume, mute and pause it follows.</param>
/// <param name="Name">
/// The sound's name, its path among the game's sounds (<c>music/MX-main-menu</c>): what the player finds its asset by.
/// </param>
public readonly record struct SoundKey<TChannel>(TChannel Channel, string Name)
    where TChannel : struct, Enum
{
    /// <summary>Whether the key names a sound: false for <c>default</c>.</summary>
    public bool IsValid => !string.IsNullOrEmpty(Name);
}
