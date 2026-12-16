using Loum.Presentation.Audio;

namespace Messy.Presenter.Audio;

/// <summary>Messy's music player: what a node injects, no channel type to write.</summary>
internal interface IMusicPlayer : IMusicPlayer<MessyAudioChannel>;

/// <summary>Messy's sound player: what a node injects, no channel type to write.</summary>
/// <example>
/// A sound kept while its node lives, and one that plays out, each by its generated key:
/// <code source="Docs/Presenter/Snippets/Kit/Audio.cs" region="PlayByKey" lang="csharp"/>
/// </example>
internal interface ISoundPlayer : ISoundPlayer<MessyAudioChannel>;
