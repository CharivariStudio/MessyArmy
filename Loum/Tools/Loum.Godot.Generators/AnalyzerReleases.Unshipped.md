; Rules of Loum.Godot.Generators not yet in a release.

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
LOUM1401 | Loum.Injection | Error | An injected node is partial
LOUM1402 | Loum.Injection | Error | An injected member isn't exported
LOUM1403 | Loum.Injection | Error | An injected node isn't a tool
LOUM1404 | Loum.Injection | Error | A node's own constructor calls InjectDependencies
LOUM1405 | Loum.Injection | Error | An assembly with injected nodes names its composition
LOUM1406 | Loum.Injection | Error | The composition is a partial class of the assembly
LOUM1407 | Loum.Injection | Error | An injected node isn't file-local
LOUM1408 | Loum.Injection | Error | An injected node has no primary constructor
LOUM1409 | Loum.Injection | Error | An injected member is one Pure.DI fills
LOUM1410 | Loum.Injection | Error | A node provides to its scene what it is
LOUM1411 | Loum.Injection | Error | A member injected from its scene is a partial get-only property of a partial node
