using Messy.Game;

namespace Messy.Presenter;

/// <summary>
/// The smoke runs' part of the host (decision 506): the sim's own map, which the smoke runs, being tests, compare what
/// the views draw with. A file the presenter profile's ban names apart (<c>.editorconfig</c>), as the smoke runs' are:
/// no view reads the sim's map, only its facts (<see cref="MessySimHost.Map"/>) and what the session's queries answer.
/// </summary>
public sealed partial class MessySimHost
{
    private MessyMap? _simMap;

    /// <summary>The sim's own map, for the smoke runs alone: from <c>_Ready</c> on.</summary>
    internal MessyMap SimMap =>
        _simMap ?? throw new InvalidOperationException("The sim's map comes with the session: read it from _Ready on.");

    partial void Started(MessyGame game) => _simMap = game.Map;
}
