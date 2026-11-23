namespace Loum.Presentation.Audio;

/// <summary>A bus: what plays on it, together. Godot's main thread only, as the whole audio side.</summary>
public interface IAudioChannel
{
    /// <summary>0 to 1, linear, clamped; kept while muted.</summary>
    float Volume { get; set; }

    /// <summary>Silent while true, its <see cref="Volume"/> kept for when it's unmuted.</summary>
    bool Muted { get; set; }

    /// <summary>Everything on it paused while true, and resumed where it was.</summary>
    bool Paused { get; set; }
}
