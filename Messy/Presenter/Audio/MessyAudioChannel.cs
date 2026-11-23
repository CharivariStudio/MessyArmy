namespace Messy.Presenter.Audio;

/// <summary>Messy's audio channels: each a bus the settings set the volume of.</summary>
internal enum MessyAudioChannel
{
    /// <summary>The music, one at a time (<see cref="MusicPlayerService"/>).</summary>
    Music,

    /// <summary>The game's sounds.</summary>
    Sfx,

    /// <summary>The interface's sounds.</summary>
    Ui,
}
