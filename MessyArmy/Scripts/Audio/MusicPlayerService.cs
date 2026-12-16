using Loum.Presentation.Audio;

namespace Messy.Presenter.Audio;

/// <summary>
/// One music at a time, on whatever <see cref="ISoundPlayer{TChannel}"/> plays sounds: a new one fades the previous
/// out, the one playing asked again goes on.
/// </summary>
internal sealed class MusicPlayerService(ISoundPlayer player) : IMusicPlayer
{
    private ISound? _music;
    private SoundKey<MessyAudioChannel> _current;

    /// <inheritdoc/>
    public SoundKey<MessyAudioChannel> Current => _music is { IsPlaying: true } ? _current : default;

    /// <inheritdoc/>
    public void Play(SoundKey<MessyAudioChannel> music)
    {
        if (music == Current)
            return; // still playing: it goes on
        Stop();
        _music = player.Play(music);
        _current = _music is null ? default : music;
    }

    /// <inheritdoc/>
    public void Stop(bool immediate = false)
    {
        _music?.Stop(immediate); // Stop releases it, once faded out
        _music = null;
        _current = default;
    }
}
