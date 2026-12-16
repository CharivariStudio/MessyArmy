using System.Diagnostics;
using Loum.GodotKit;
using Loum.Presentation;
using Messy.Presenter.Audio;
using Messy.Presenter.Looks;
using Pure.DI;

[assembly: LoumComposition(typeof(Messy.Presenter.Composition))]

namespace Messy.Presenter;

/// <summary>
/// The presenter's client services (decision 477): what a node marks [Inject] comes from here, through the
/// constructor Loum.Godot.Generators writes for it. One for the process, <c>Shared</c>; the kit's global setup adds
/// the injection itself (<c>Loum.GodotKit.Injection</c>). Each service comes with the code that needs it.
/// </summary>
internal sealed partial class Composition
{
    [Conditional("DI")]
    private static void Setup() =>
        DI.Setup(nameof(Composition))
            // The sounds on FMOD; GodotPlayerService plays the same keys on Godot's own audio (decision 479).
            .Bind<ISoundPlayer>()
            .As(Lifetime.Singleton)
            .To<FmodPlayerService>()
            // The music, one at a time, on whatever plays the sounds. The scenes come from the kit's global setup.
            .Bind<IMusicPlayer>()
            .As(Lifetime.Singleton)
            .To<MusicPlayerService>()
            // The looks (decision 504): each entry's resource Write looks writes, loaded when first asked for and kept.
            .Bind<ILooks>()
            .As(Lifetime.Singleton)
            .To<MessyLooks>();
}
