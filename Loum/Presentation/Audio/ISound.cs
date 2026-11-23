namespace Loum.Presentation.Audio;

/// <summary>
/// A sound started by <see cref="ISoundPlayer{TChannel}.Play"/>. <see cref="Stop"/> releases it once it has faded
/// out, <see cref="IDisposable.Dispose"/> at once; after either, <see cref="IsPlaying"/> is false and setting does
/// nothing. Its owner stops or disposes it, finished or not: until then the engine keeps it. A sound nobody keeps is
/// <see cref="ISoundPlayer{TChannel}.PlayOneShot"/>'s.
/// </summary>
public interface ISound : IDisposable
{
    /// <summary>Until it's finished or stopped; true while paused.</summary>
    bool IsPlaying { get; }

    /// <summary>Paused while true, resumed where it was.</summary>
    bool Paused { get; set; }

    /// <summary>0 to 1, linear, clamped.</summary>
    float Volume { get; set; }

    /// <summary>Stops it, fading out unless <paramref name="immediate"/>, and releases it.</summary>
    void Stop(bool immediate = false);
}
