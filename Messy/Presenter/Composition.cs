using System.Diagnostics;
using Loum.Presentation;
using Pure.DI;

[assembly: LoumComposition(typeof(Messy.Presenter.Composition))]

namespace Messy.Presenter;

/// <summary>
/// The presenter's client services (decision 477): what a node marks [Inject] comes from here, through the
/// constructor Loum.Godot.Generators writes for it. One for the process, <c>Shared</c>; the kit's global setup adds
/// the injection itself (<c>Loum.GodotKit.Injection</c>). No service yet: each comes with the code that needs it.
/// </summary>
internal sealed partial class Composition
{
    // DIW001, "no composition roots": until a node injects, nothing asks the composition for anything.
#pragma warning disable DIW001
    [Conditional("DI")]
    private static void Setup() => DI.Setup(nameof(Composition));
#pragma warning restore DIW001
}
