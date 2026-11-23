using Loum.Presentation.Audio;

namespace Messy.Presenter.Audio;

/// <summary>Messy's music player: what a node injects, no channel type to write.</summary>
internal interface IMusicPlayer : IMusicPlayer<MessyAudioChannel>;

/// <summary>Messy's sound player: what a node injects, no channel type to write.</summary>
internal interface ISoundPlayer : ISoundPlayer<MessyAudioChannel>;
