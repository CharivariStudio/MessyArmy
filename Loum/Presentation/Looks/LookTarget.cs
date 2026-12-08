namespace Loum.Presentation.Looks;

/// <summary>
/// Where a game's looks go in its Godot project, and the names its code gives them (decision 504): what the game's
/// program hands Loum's <c>looks</c> command (<see cref="LookCommand"/>). Every path is from the project's folder, the
/// one the program runs from, Godot's <c>res://</c>.
/// </summary>
/// <param name="Folder">
/// The looks' folder: a <c>.tres</c> per entry in a folder per section (<c>buildings/warehouse.tres</c>), the classes and
/// the service in <c>Generated/</c> (<c>Messy/Presenter/Looks</c>).
/// </param>
/// <param name="Namespace">The generated classes' namespace (<c>Messy.Presenter.Looks</c>).</param>
/// <param name="Service">The service's class (<c>MessyLooks</c>): what the game's composition binds as the kit's <c>ILooks</c>.</param>
/// <param name="Sounds">The game's sound keys, what a <c>sound</c> slot is; null for a game without.</param>
public sealed record LookTarget(string Folder, string Namespace, string Service, LookSounds? Sounds = null);

/// <summary>A game's sound keys, as its generated code names them (decision 479): what a look's <c>sound</c> slot gives.</summary>
/// <param name="KeyType">The key's type, fully qualified (<c>global::Loum.Presentation.Audio.SoundKey&lt;global::Messy.Presenter.Audio.MessyAudioChannel&gt;</c>).</param>
/// <param name="Keys">Every key, an array of them (<c>global::Messy.Presenter.Audio.Sounds.All</c>): a slot's key is found there by its name.</param>
public sealed record LookSounds(string KeyType, string Keys);
