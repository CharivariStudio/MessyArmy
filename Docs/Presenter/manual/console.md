# The console

The in-game console runs commands typed by their name: the game's own, a camera moved, a scene played, and the sim's,
sent through the session like any order. Adding one is a method marked
[`[ConsoleCommand]`](xref:Loum.Presentation.Console.ConsoleCommandAttribute): no registration, no reflection.

## The console in the game

The kit's `Console/ConsoleView.tscn`, its [ConsoleView](xref:Loum.GodotKit.Console.ConsoleView), is the console's
view: the log, the line typed, its hint and its completions, over everything. The game loads it once, as an overlay,
at its start ([KitScenes.Console](xref:Loum.GodotKit.KitScenes.Console), by the Bootstrap), so it lives as long as the
game.

- **Open and close it** with the key under Esc, by its place (` on QWERTY, ² on AZERTY): the `loum_console` action,
  rebindable in Project Settings > Input Map. Enter runs the line, Tab completes, Up and Down browse what was typed,
  Esc closes.
- **While it's open**, its line has the keyboard, and the keys it doesn't take stop at it, so the game's
  `_UnhandledInput` gets none. A node that polls the keyboard (`Input.GetVector`, `Input.IsActionPressed`) skips its
  keys while [ConsoleView.Typing(this)](xref:Loum.GodotKit.Console.ConsoleView.Typing*), as Messy's camera does.
- **It sits** on a canvas layer of its own, above the other overlays. A dev build shows Godot's warnings and errors in
  it too. Its look is the scene's: restyle it in the editor.

The console itself, [IConsole](xref:Loum.Presentation.Console.IConsole), Loum's
[CommandConsole](xref:Loum.Presentation.Console.CommandConsole), is bound in the kit's global setup: a node takes it
by [`[Inject]`](services.md).

## A line, from typing to its answer

```mermaid
sequenceDiagram
    participant View as ConsoleView
    participant Console as IConsole
    participant Sim as SimCommands
    participant Host as SimHost

    Note over View: a line typed, Enter
    View->>Console: Submit(line)
    Console->>Console: name and arguments read
    alt a word it can't read
        Console-->>View: the problem
    else a command of the game's
        Console->>Console: its method called
        Console-->>View: its answer
    else one of the sim's
        Console->>Sim: Run: sent, pending
        Host->>Sim: Answer(), after the step
        Sim-->>View: ran, or rejected: reason
    end
```

- **While it's typed**, the view asks the console to complete the word (Tab) and for the command's hint.
- **The console** finds the command by its name and reads each argument with its parser; a word it can't read fails
  the line, saying why.
- **A command of the game's** is its method, called at once: it says done, a text or a failure, or answers later.
- **One of the sim's commands** goes to [SimCommands](xref:Loum.Presentation.Console.SimCommands), which sends it
  through the session. The line stays pending until its tick has run: after the frame's step, the host has it answer,
  `ran`, or `rejected:` and the reason's name.

## Add a command

A method of a node, or of any class, marked `[ConsoleCommand]` is a command; its class is `partial`. Whoever holds the
object adds it to the console, `Console.Add(this)`, and removes it when it goes, so a command lives as long as its
owner:

[!code-csharp[](../Snippets/Kit/Injection.cs#Inject)]

The same outside a node, over the session's map facts:

[!code-csharp[](../Snippets/ConsoleCommands.cs#Command)]

- **Its help** is its doc comment: the `<summary>` is `help`'s text, each `<param>` the parameter's.
- **Its name** is lowercase words of letters, digits and `_`, joined by dots (`camera.goto`); `help`, `commands` and
  `clear` are the console's own. `DevOnly = true` leaves it out of a release build, for a cheat.
- **Its parameters** are read from what's typed: `int`, `long`, `float`, `double`, `bool` (`true`, `on`...), `string`
  (quotes keep spaces), a unit's `SimId` (its number), an enum's member by name, a data entry's `Ref<T>` by its key,
  completed from the data. A default value makes one optional.
- **Its answer**: `void` says "done", a `string` is said, a
  [ConsoleResult](xref:Loum.Presentation.Console.ConsoleResult) says either, `ConsoleResult.Failed("why")` for a
  refusal, and a `ValueTask` or a `Task` of one answers later. What it throws is its failure, said in the log.
- **A mistake** is a build error with its place, LOUM1501 to LOUM1512: a class not partial, a parameter no parser
  reads, a return the console can't read.

## A parameter of the game's own type

Another type needs a parser of the game's: a class implementing
[IConsoleParser&lt;T&gt;](xref:Loum.Presentation.Console.IConsoleParser`1), marked
[`[ConsoleParser(typeof(T))]`](xref:Loum.Presentation.Console.ConsoleParserAttribute), added to the console's
[Context](xref:Loum.Presentation.Console.IConsole.Context) before the commands that use it:
`Console.Context.Parsers.Add(new TilesParser())`. Messy's is `PositionParser`, a point typed in tiles, `40,30.5`.

[!code-csharp[](../Snippets/ConsoleCommands.cs#Parser)]

## The sim's commands

The sim's commands come without code. Loum.Generators writes each assembly's command catalogue from its command
handlers, `Messy.Game.LoumCommands.Catalogue`: each command by its type's name in snake_case (`move_unit`, or the
name its `[ConsoleName]` gives), its fields in order, its rejections' reasons by the enum its `[Refusals]` names
(`[Refusals(typeof(MoveRefusal))]`). `[DevOnly]` on the command leaves it out of a release build, `[ConsoleHidden]`
out of the console. Its mistakes are build errors, LOUM1601 to LOUM1612. Loum's own commands and queries are
`Loum.LoumCommands.Catalogue` (`unassign`, `crew_of`, `entry_of`, `tiles_of`, `placed_of`); Messy's queries are `at` and
`can_place`.

[SimCommands](xref:Loum.Presentation.Console.SimCommands) puts catalogues in the console, sent through the session as
its player: Loum's and the game's together, `new SimCommands([Loum.LoumCommands.Catalogue, LoumCommands.Catalogue],
session, Console)`, as Messy's does. Make it once the session has started, add it to the console, call
[Answer](xref:Loum.Presentation.Console.SimCommands.Answer) after every step of the session, 0 ticks included, and
[Abandon](xref:Loum.Presentation.Console.SimCommands.Abandon*) it when the session ends. A line stays pending until its
tick has run, then says `ran`, or `rejected:` and the reason's name in the command's refusal enum
(`rejected: Unreachable`). `Answer` reads the rejections of the snapshot the last step built, as any reader of
[Snapshot.Rejections](xref:Loum.Presentation.Snapshot.Rejections) does ([Commands and
rejections](commands-and-rejections.md)), keeping those of the commands it sent: a step it didn't follow leaves its
rejections unread, and their lines said to have run. Messy refuses its commands on their own tick; a rejection a game
gives after the tick is a line of its own, naming the line typed. A command sent another way, by a click, is no line's:
nothing is said of it.

[!code-csharp[](../Snippets/Commands.cs#Console)]

In Godot, the game's host makes them in its [Start](xref:Loum.GodotKit.SimHost.Start*), after adding the parsers of
its own types: `Commands = new SimCommands(LoumCommands.Catalogue, session, Console)`. The host adds them, answers
them after every step and abandons them when the game ends. A command of the game's worked out over the session
rather than sent to the sim, a tool reading the game's views say, goes in `GameCommands`, one object made in `Start`
beside them, which the host adds after them and removes when the game ends or the sim fails, so it never
outlives its session.

The host's own commands are `pause [on|off]`, `step [ticks]`, which runs ticks while paused, and `restart [seed]`. A
`step` is run by the next frame, before the game's nodes, so the views read its changes, its rejections among them,
as they read a clock's tick; it answers `tick N`, the snapshot's tick, once its own ticks have run: the host keeps the
number the session's [Step](xref:Loum.Presentation.SimSession.Step*) returned for them and answers when
[HasRun](xref:Loum.Presentation.SimSession.HasRun*) says so. Several typed in one frame run together, each answered
with the same tick; one still waiting when the sim stops, the game ends or a new game starts fails, saying why.
Messy's menu adds `play`, while it's shown.

With the sim on a worker ([The sim on a worker thread](session-and-snapshot.md#the-sim-on-a-worker-thread)), `pause`
is an order to the worker, taken at once or as the tick it's running ends, and `step` asks the worker for its ticks
from the next frame: the worker runs them on its own, and the line is answered by the frame whose snapshot shows them
run, a frame or so later. A `step` typed in the same frame as the `pause` may find the worker finishing one more tick
of its own clock first: the step still waits for all its own ticks, whatever the clock ran meanwhile, so `step 3`
answers 3 ticks after the clock's last, never 2.

```mermaid
sequenceDiagram
    participant Console
    participant Host as SimHost
    participant Session as SimSession
    participant Worker as Sim worker
    Note over Worker: running tick 2, on its clock
    Console->>Host: pause, then step 3 (one frame's input)
    Host->>Session: Paused = true
    Host->>Session: Step(3) returns 3, kept with the line
    Worker->>Worker: ends tick 2, its clock's: no step counted
    Worker->>Worker: takes the pause and the 3 ticks asked
    Worker->>Worker: ticks 3, 4, 5, each snapshot counting 1, 2, 3 asked ticks run
    loop each frame
        Host->>Session: HasRun(3)?
    end
    Session-->>Host: true once the snapshot of tick 5 is taken
    Host-->>Console: tick 5
```

`restart [seed]` starts a new game in the running one's place, from that seed or the one the game started from
([A restart](session-and-snapshot.md#a-restart)): the host's [Restart](xref:Loum.GodotKit.SimHost.Restart*), which
the game overrides to make its sim, orders it of the session, and the next frame carries it out before its ticks. It
answers `restarted, seed 11`, or why the session refused it, or `this game has no restart` for a game whose host
doesn't override it. The session stays the same, so the sim's commands stay in the console; those still waiting fail,
saying `the game restarted`.

## Design notes

- The console's core: [#225](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/225); the sim's commands in it:
  [#226](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/226); the console in the game:
  [#227](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/227); the epic,
  [#224](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/224).
- `can_place`, answered on the client in [#280](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/280), the sim's
  `CanPlace` query since [#383](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/383).
- The rejections read from the snapshot, the console one reader among others: decision 515,
  [#349](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/349).
- `step` run by the next frame rather than as it's typed, whose changes that frame's own step emptied before the
  views read them: [#351](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/351).
- `restart`, a restart of the session's, which keeps the session:
  [#403](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/403).
- `pause` and `step` with the sim on a worker, orders to it: decision 517 amended, mode B,
  [#404](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/404).
- `step` answered by its step's number, `Step` returning it and `HasRun` answering it as a command's number is
  answered, rather than by a tick counted on from the snapshot's, which a worker paused in the same frame could reach
  a tick early: [#415](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/415).
