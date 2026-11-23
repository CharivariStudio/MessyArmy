namespace Loum.Presentation.Audio;

/// <summary>A sound, neutral between engines: its channel, and a name each player maps to its own asset.</summary>
public readonly record struct SoundKey<TChannel>(TChannel Channel, string Name)
    where TChannel : struct, Enum
{
    /// <summary>False for <c>default</c>: no sound named.</summary>
    public bool IsValid => !string.IsNullOrEmpty(Name);
}
