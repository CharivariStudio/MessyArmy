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
