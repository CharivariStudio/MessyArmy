# Services by `[Inject]`

The presenter's client services, the audio, the scenes, the looks, the console, reach a node by marking its members
[`[Inject]`](xref:Loum.Presentation.InjectAttribute): nothing else, no lookup, no singleton. A service only some
scenes have, the game's speed say, a node of the scene provides, and the nodes below it find.

## Give a node a service

[!code-csharp[](../Snippets/Kit/Injection.cs#Inject)]

- **What can be injected**: a property or a field, `internal` or `public`, with a `set` as visible; or a method, its
  parameters filled. `[Inject("ui")]` takes a tagged binding. A member that isn't visible enough is a build error,
  LOUM1409: to keep a service private, assign it from an injected method, `[Inject] internal void Inject(IAudio audio)
  => _audio = audio;`.
- **When it's filled**: in the node's constructor, which Godot calls, before `_EnterTree` and `_Ready`. The class is
  `partial`, as Godot already asks, and Loum.Godot.Generators writes the constructor. If the node needs its own
  parameterless constructor, it declares it, `public partial Door();`, which the generator writes, or writes it and
  calls `InjectDependencies()`.
- **Not with `[Export]`** on the same member, since Godot sets exports after the constructor, and **not in a `[Tool]`
  node**, which the editor would construct: both are build errors.
- **A subclass** of an injected node needs nothing of its own: its base's constructor fills it, its own members too.
- **A service that needs nodes**, players, scene containers, is never a node itself: it makes its own, under a node of
  its own added to the tree's root on the next frame (`CallDeferred`: the service is made while Godot may be making a
  scene), as the kit's scene service and Messy's Godot audio do.

## Where the services are bound

```mermaid
flowchart LR
    composition["<b>The game's composition</b><br/>ISoundPlayer → FmodPlayerService<br/>IMusicPlayer → MusicPlayerService<br/>ILooks → MessyLooks"]
    kit["<b>The kit's global setup</b><br/>ISceneService → SceneService<br/>IConsole → CommandConsole"]
    scene["<b>A scene</b><br/>a [ProvideToScene] node"]
    node["A node"]

    composition -->|"[Inject]"| node
    kit -->|"[Inject]"| node
    scene -->|"[InjectFromScene]"| node
```

The game's services are bound in its composition, `MessyArmy/Scripts/Main/Composition.cs`, a Pure.DI setup:
`.Bind<ISoundPlayer>().As(Lifetime.Singleton).To<FmodPlayerService>()`, and so on, one for the process. The kit adds
the rest, the scenes and the console, in its global setup, `MessyArmy/addons/loum_godot/Injection.cs`, with the injection
itself. A new service comes with the code that needs it: its binding beside the others.

## A scene's services

Some services belong to a scene, and only some scenes have one: a game speed for the game's scene, none for the
menu's. The composition can't hold those, since `[Inject]` fills a node in its constructor, before it's in a tree. A
node in the scene provides the service instead, marked
[`[ProvideToScene]`](xref:Loum.Presentation.ProvideToSceneAttribute), and the nodes below find it through an
[`[InjectFromScene]`](xref:Loum.Presentation.InjectFromSceneAttribute) property.

[!code-csharp[](../Snippets/Kit/Injection.cs#SceneServices)]

- **The provider** goes in the scenes that have the service, anywhere in their tree. It implements each service it
  names, LOUM1410 otherwise, several attributes for several, and may `[Inject]` too. The generator hooks its own
  `TreeEntered` and `TreeExiting`, so its `_EnterTree` stays free: it's offered to its scene's root, the `.tscn`'s root
  it was saved in, while it's in the tree. One provider of a type per scene: a second replaces the first, with a
  warning.
- **The property** is `partial` and get-only, LOUM1411 otherwise; its type an interface or a plain class, never a
  Godot class, which Godot would show as the script's variable and read itself. Its getter walks up from the node to
  the nearest provider, once the node is in the tree, and keeps it. A node spawned in play under a scene finds that
  scene's.
- **Read it from `_Ready` on**: every node of a scene has entered the tree, its providers offered, before any
  `_Ready`. Before the tree, or in a scene without one, a nullable property is null, and a non-nullable one throws,
  saying which provider its scene lacks. A provider that leaves is looked for again. A found one is kept, a miss isn't:
  in a scene that may have none, read it once in `_Ready` into a field, rather than every frame.
- **Without the attribute**, `this.TryGetInScene(out IGameSpeed? speed)`, the kit's `SceneServices`, does the same
  walk.

The build checks the provider, not whether a scene has one: that's the price of a scene opting in.

## When a node is filled

```mermaid
sequenceDiagram
    participant Godot
    participant Node as A node
    participant Provider
    participant Root as Scene root

    Godot->>Node: constructor
    Node->>Node: [Inject] filled
    Godot->>Node: [Export]s set
    Godot->>Provider: enters the tree
    Provider->>Root: offered
    Godot->>Node: _EnterTree
    Godot->>Node: _Ready
    Node->>Root: [InjectFromScene] found
    Godot->>Provider: leaves the tree
    Provider->>Root: withdrawn
```

- **The constructor**, the one the generator writes, fills the `[Inject]` members from the composition; Godot sets
  the `[Export]` values after it.
- **The provider**, as it enters the tree with its scene, top down, is offered to its scene's root by its
  `TreeEntered` hook, and withdrawn by its `TreeExiting` hook as it leaves.
- **Every node of the scene** is in the tree, its providers offered, before any `_Ready`: an `[InjectFromScene]`
  property read from `_Ready` on walks up to the provider, and keeps it.

## Design notes

- Client services injected by Pure.DI and a generated node constructor: decision 477,
  [#188](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/188).
- A scene's services, provided and found through the tree: decision 486,
  [#252](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/252).
- Pure.DI is a fork until upstream ships `Builders<T, TAttribute>`: `Packages/`, and `CLAUDE.md` for its rebuild.
