# Set up the scene

> [!NOTE]
> **Proposal, not built yet.** Tell us what you think on [#449](https://forgejo.nchomelab.ovh/Charivari/Messy/issues/449).

Each unit and building of the game is a node in your scene, which shows one entity of the sim. Your scripts read the
sim and send it orders through `ISim`.

```text
Main (Node2D)
├── Map
├── SimSpawner2D    instances each sim entity's look Prefab; no setup of its own
├── MoveSystem      each frame, one loop: the units that moved, their Position from the sim
├── SiteSystem      each frame, one loop: the building sites' values from the sim
├── Commander       your script: places buildings
└── Hud (CanvasLayer)
    └── SelectionPanel
```

Scenes are in `MessyArmy/Scenes/`, their scripts in `MessyArmy/Scripts/`, every script in the namespace `MessyArmy`.

Any script gets the sim by injection, like `ISoundPlayer` or `ISceneService`:

```csharp
[Inject] internal ISim Sim { get; set; } = null!;
```

`Sim` is `internal` because injection fills internal and public members.

**Next:** [Give each type its look](looks.md).
