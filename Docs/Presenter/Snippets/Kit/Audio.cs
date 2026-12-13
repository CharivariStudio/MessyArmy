using Godot;
using Loum.Presentation;
using Loum.Presentation.Audio;
using Messy.Presenter.Audio;

namespace Messy.Snippets;

#region PlayByKey
/// <summary>A fire that crackles while it's in the tree, and a click that plays out.</summary>
public sealed partial class Campfire : Node2D
{
    private ISound? _crackle;

    [Inject]
    internal ISoundPlayer Player { get; set; } = null!; // !: filled by the composition, in the constructor

    // Sounds' keys are generated from the banks (Write sounds): a sound renamed there stops this build.
    public override void _Ready() => _crackle = Player.Play(Sounds.Env.Elements.ENVTemplateFire);

    public override void _ExitTree() => _crackle?.Stop(); // a kept sound is its owner's to stop

    public void Clicked() => Player.PlayOneShot(Sounds.Ui.SFXUIButtonClicked); // plays out on its own
}
#endregion
