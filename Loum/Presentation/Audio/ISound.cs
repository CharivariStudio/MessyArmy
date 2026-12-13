namespace Loum.Presentation.Audio;

/// <summary>
/// A sound playing that its owner keeps, to change or stop it: what <see cref="ISoundPlayer{TChannel}.Play"/> gives,
/// a fire's crackle kept while the fire is there, say. Its owner stops it or disposes it, finished or not: until then
/// the engine keeps it. A sound that plays once and needs no owner is
/// <see cref="ISoundPlayer{TChannel}.PlayOneShot"/>'s. <see cref="Stop"/> releases it once it has faded out,
/// <see cref="IDisposable.Dispose"/> at once; after either, <see cref="IsPlaying"/> is false and setting its
/// properties does nothing.
/// </summary>
public interface ISound : IDisposable
{
    /// <summary>Whether it's playing: true while paused, false once it's finished, stopped or disposed.</summary>
    bool IsPlaying { get; }

    /// <summary>Whether it's paused: unpaused, it resumes where it was.</summary>
    bool Paused { get; set; }

    /// <summary>Its own volume, from 0 (silent) to 1 (full), linear; a value outside is clamped.</summary>
    float Volume { get; set; }

    /// <summary>Stops the sound and releases it.</summary>
    /// <param name="immediate">True to cut it at once; false, the default, to fade it out first.</param>
    void Stop(bool immediate = false);
}
