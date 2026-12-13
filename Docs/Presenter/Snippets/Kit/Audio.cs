using Godot;
using Loum.Presentation;
using Loum.Presentation.Audio;
using Messy.Presenter.Audio;

namespace Messy.Snippets;

#region PlayByKey
/// <summary>A fire that crackles while it's in the tree, and a click that plays out.</summary>
internal sealed partial class Campfire : Node2D
{
    private ISound? _crackle;

    [Inject]
    internal ISoundPlayer Player { get; set; } = null!; // !: filled by the composition, in the constructor

    // Sounds' keys are generated from the banks (Write sounds): a sound renamed there stops this build.
    public override void _EnterTree() => _crackle = Player.Play(Sounds.Env.Elements.ENVTemplateFire);

    public override void _ExitTree() // every time it leaves: a kept sound is its owner's to stop
    {
        _crackle?.Stop();
        _crackle = null;
    }

    public void Clicked() => Player.PlayOneShot(Sounds.Ui.SFXUIButtonClicked); // plays out on its own
}
#endregion

#region MusicAndChannels
/// <summary>The menu's music, and the settings' volumes.</summary>
internal sealed partial class AudioSettings : Control
{
    [Inject]
    internal IMusicPlayer Music { get; set; } = null!; // !: filled by the composition, in the constructor

    [Inject]
    internal ISoundPlayer Player { get; set; } = null!; // !: filled by the composition, in the constructor

    // One music at a time: the menu's fades out whatever played before; asked again while it plays, it goes on.
    public override void _Ready() => Music.Play(Sounds.Music.MXMainMenu);

    // A channel is a bus, everything playing on it together. Its volume is linear, 0 to 1, and kept while it's muted.
    public void SetMusicVolume(float volume) => Player.Channel(MessyAudioChannel.Music).Volume = volume;

    public void MuteInterface(bool muted) => Player.Channel(MessyAudioChannel.Ui).Muted = muted;
}
#endregion
