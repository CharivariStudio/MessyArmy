# Audio

A node plays a sound by its key, a constant generated from the game's sounds, so a sound renamed or removed stops the
build instead of going silent. Messy plays them on FMOD, through two services a node takes by
[`[Inject]`](services.md): `ISoundPlayer` for sounds, `IMusicPlayer` for the music.

## Where a sound's key comes from

```mermaid
flowchart TD
    studio["FMOD Studio<br/>the sound designer's project"]
    banks["The banks<br/>MessyArmy/Audio/Banks/Desktop/*.bank, in Git LFS"]
    tool["Write sounds<br/>run by the editor when a bank is reimported"]
    keys["Sounds.g.cs<br/>a key per sound, nested by folder"]
    player["ISoundPlayer<br/>FMOD's, bound in the composition"]
    node["A node<br/>Player.Play(Sounds.Env.Elements.ENVTemplateFire)"]

    studio -->|"builds"| banks
    banks -->|"Master.strings.bank: every event's path"| tool
    tool --> keys
    keys --> node
    node --> player
    banks -->|"loaded at the start"| player
```

**Write sounds** reads every event's path from the strings bank, `MessyArmy/Audio/Banks/Desktop/Master.strings.bank`, and writes
`MessyArmy/Audio/Generated/Sounds.g.cs`: a key per sound, in a class per folder, named in PascalCase
(`music/MX-main-menu` is `Sounds.Music.MXMainMenu`), and `Sounds.All`, every key. A sound's channel is its first
folder's: `music` Music, `ui` Ui, every other Sfx. The editor runs it when a bank is reimported, unless unticked in the
Loum dock; Project > Tools > Loum > Write sounds runs it whenever. Never edit the file by hand.

## Play a sound

[!code-csharp[](../Snippets/Kit/Audio.cs#PlayByKey)]

`ISoundPlayer` (Messy's, `MessyArmy/Scripts/Audio/Interfaces.cs`) is the kit's
[ISoundPlayer&lt;TChannel&gt;](xref:Loum.Presentation.Audio.ISoundPlayer`1) on Messy's channels, so a node writes no
channel type:

- `Play(key, volume)` starts a sound to keep, change and stop: an [ISound](xref:Loum.Presentation.Audio.ISound), whose
  [IsPlaying](xref:Loum.Presentation.Audio.ISound.IsPlaying), [Paused](xref:Loum.Presentation.Audio.ISound.Paused)
  and [Volume](xref:Loum.Presentation.Audio.ISound.Volume) it sets, and which its owner stops
  ([Stop](xref:Loum.Presentation.Audio.ISound.Stop*), fading out unless immediate) or disposes of, finished or not.
  Null when the key names no sound the player has.
- `PlayOneShot(key, volume)` plays a sound out, which releases itself: a click, a footstep. A looping sound never
  ends: loop with `Play`.
- `Channel(channel)` gives a channel, a bus: everything playing on it together, its
  [Volume](xref:Loum.Presentation.Audio.IAudioChannel.Volume), linear from 0 to 1,
  [Muted](xref:Loum.Presentation.Audio.IAudioChannel.Muted) and
  [Paused](xref:Loum.Presentation.Audio.IAudioChannel.Paused).
- `Missing(keys)` lists the keys the player has no sound for: the Bootstrap checks `Sounds.All` once, at the start,
  each missing one a warning.
- `Preload(progress)` waits for every sound the player preloads: the Bootstrap waits on it behind the loading screen,
  so none waits for its data when it's first played.

A sound the player doesn't have is said in Godot's output and does nothing: audio never stops the game.

Messy's channels, `MessyAudioChannel`, are `Music`, `Sfx` (the game's sounds) and `Ui` (the interface's).

## The music, and the volumes

`IMusicPlayer` is the kit's [IMusicPlayer&lt;TChannel&gt;](xref:Loum.Presentation.Audio.IMusicPlayer`1) on Messy's
channels: one music at a time. `Play(music)` fades the previous out; the one playing, asked again, goes on.
`Stop(immediate)` stops it, fading out unless immediate; `Current` is the music playing, `default` when none. It plays
on whatever plays the sounds.

[!code-csharp[](../Snippets/Kit/Audio.cs#MusicAndChannels)]

## The players

Both are bound in the composition, `MessyArmy/Scripts/Main/Composition.cs`:

- **`FmodPlayerService`**, the one bound: a key is the FMOD event `event:/` and its path, a channel a VCA for its
  volume and a bus for its pause. The banks are loaded when the composition makes it, their sounds in the background.
- **`GodotPlayerService`**, beside it: the same keys on Godot's own audio, a key the file
  `res://Art/Audio/` and its path (`.ogg`, `.wav` or `.mp3`), a channel one of Godot's buses (`Music`,
  `SFX`, `UI`). Pausing the game doesn't pause its sounds; a channel's `Paused` does.
- **`MusicPlayerService`**, the music, on the bound sound player.

## Building the banks

FMOD Studio 2.03.x builds the banks, from the project at
[github.com/Algost/FMODMessyArmy](https://github.com/Algost/FMODMessyArmy); the engine the game ships is 2.03.13.
FMOD's native libraries and the banks are in Git LFS: `git lfs install` once. Each machine that builds banks from
Godot sets its paths in `override.cfg`, which isn't committed: under `[Fmod]`, `Banks/Import/fmod_studio_path` and
`fmod_project_path`.

An export holds the banks' imported copies, not their sources: the player loads them by their `.import` remap.

## Design notes

- The audio services, FMOD's and Godot's on the same keys: decision 479.
- The sounds preloaded behind the loading screen: decision 480.
- The services injected: decision 477, [#188](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/188).
