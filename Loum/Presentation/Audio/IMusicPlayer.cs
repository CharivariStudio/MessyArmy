namespace Loum.Presentation.Audio;

/// <summary>One music at a time: a new one fades the previous out; the one playing, asked again, goes on.</summary>
public interface IMusicPlayer<TChannel>
    where TChannel : struct, Enum
{
    /// <summary>The music playing, <c>default</c> when none.</summary>
    SoundKey<TChannel> Current { get; }

    /// <summary>Plays <paramref name="music"/>, the previous fading out; nothing when it's the one playing.</summary>
    void Play(SoundKey<TChannel> music);

    /// <summary>Stops the music, fading out unless <paramref name="immediate"/>.</summary>
    void Stop(bool immediate = false);
}
