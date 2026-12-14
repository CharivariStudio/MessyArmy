; Rules of Loum.Generators not yet in a release.

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
LOUM1001 | Loum.Components | Error | A component has one mark
LOUM1002 | Loum.Components | Error | A component holds plain data only
LOUM1003 | Loum.Components | Error | A tag has no fields
LOUM1004 | Loum.Components | Error | A component is not generic
LOUM1005 | Loum.Components | Error | A component is visible to its assembly
LOUM1006 | Loum.Components | Error | A [Derived] is the engine's
LOUM1007 | Loum.Components | Error | A save describes what it holds
LOUM1008 | Loum.Components | Error | A save version starts at 1
LOUM1009 | Loum.Components | Error | A table's row holds numbers and Refs, with no gap
LOUM1010 | Loum.Components | Error | Only a tag is stored as bits
LOUM1011 | Loum.Components | Error | A grant names a named trait's component
LOUM1012 | Loum.Components | Error | A granted trait has no stats
LOUM1013 | Loum.Components | Error | A tag or a state grants a trait
LOUM1014 | Loum.Components | Error | A trait's component is a top-level readonly partial struct
LOUM1015 | Loum.Components | Error | A job's component is a [State] implementing IJob
LOUM1016 | Loum.Components | Error | A job's key is a snake_case word
LOUM1017 | Loum.Components | Error | A job layer's bit is a [Tag] held as bits
LOUM1018 | Loum.Components | Error | A job layer's key is a snake_case word
LOUM1101 | Loum.Queries | Error | A query is a readonly partial struct
LOUM1102 | Loum.Queries | Error | A query's component is marked
LOUM1103 | Loum.Queries | Error | A query writes [State] or [Derived] only
LOUM1104 | Loum.Queries | Error | A tag has no data to read
LOUM1105 | Loum.Queries | Error | A target or name is an identifier
LOUM1106 | Loum.Queries | Error | A variable links two terms
LOUM1107 | Loum.Queries | Error | A query has at most 16 terms and 8 variables
LOUM1108 | Loum.Queries | Error | A query's chunk and row members have different names
LOUM1109 | Loum.Queries | Error | A query has a term that must match
LOUM1110 | Loum.Queries | Error | A variable is bound by a term that must match
LOUM1111 | Loum.Queries | Error | A stat is read or written, with its target
LOUM1112 | Loum.Queries | Error | A query never names a sparse component
LOUM1113 | Loum.Queries | Error | A named trait or a tag held as bits is one term with no target
LOUM1114 | Loum.Queries | Error | A trait with no stats has no data to read
LOUM1115 | Loum.Queries | Error | Active<T> names a job's component
LOUM1116 | Loum.Queries | Error | Active<T> takes its job's layer from the handle its [Job] names
LOUM1201 | Loum.Data | Error | A data declaration is a partial struct
LOUM1202 | Loum.Data | Error | A data declaration is a top-level, non-generic, public struct
LOUM1203 | Loum.Data | Error | A data declaration is named after its key
LOUM1204 | Loum.Data | Error | A data key is snake_case
LOUM1205 | Loum.Data | Error | A data key is declared once
LOUM1206 | Loum.Data | Error | A data field has a type the reader knows
LOUM1207 | Loum.Data | Error | A data number says its unit
LOUM1208 | Loum.Data | Error | An id points to a section of entries
LOUM1209 | Loum.Data | Error | Is, Traits and Shared are an entry's chain and blocks
LOUM1210 | Loum.Data | Error | A trait names its sections
LOUM1211 | Loum.Data | Error | A data check has the generator's signature
LOUM1212 | Loum.Data | Error | Data is held in public fields
LOUM1213 | Loum.Data | Error | A data field has a key of its own
LOUM1214 | Loum.Data | Error | Only a section of entries spawns
LOUM1215 | Loum.Data | Error | A trait's Bake has the generator's signature
LOUM1216 | Loum.Data | Error | A section spawns through its attribute
LOUM1217 | Loum.Data | Error | A section leaves the bake its classes' names
LOUM1219 | Loum.Data | Error | A trait isn't named include, look, modifiers or while
LOUM1220 | Loum.Data | Error | A section's scope word is a snake_case word of its own
LOUM1221 | Loum.Data | Error | A section or a trait declares at most 64 fields
LOUM1222 | Loum.Data | Error | A line trait isn't keyed
LOUM1223 | Loum.Data | Error | A line trait's first field takes the short form
LOUM1224 | Loum.Data | Error | Each key of a choice has its unit
LOUM1225 | Loum.Data | Error | A choice has a key at least
LOUM1226 | Loum.Data | Error | A line trait has no Bake
LOUM1227 | Loum.Data | Error | An enum field has a member at least
LOUM1228 | Loum.Data | Error | An effect's fields leave scope and chance to Loum
LOUM1229 | Loum.Data | Error | A hook's event implements IHookEvent
LOUM1230 | Loum.Data | Error | A game's event isn't named as a zone's
LOUM1231 | Loum.Data | Error | A hook's event is unmanaged
LOUM1232 | Loum.Data | Error | A data struct has one mark
LOUM1601 | Loum.Commands | Error | A command or a query in the catalogue is a positional record
LOUM1602 | Loum.Commands | Error | A command's or a query's console name is lowercase words joined by dots
LOUM1603 | Loum.Commands | Error | A command's refusals are an enum of int codes
LOUM1604 | Loum.Commands | Error | Each command and query has a console name of its own
LOUM1605 | Loum.Commands | Error | A command or a query isn't named as one of the console's own
LOUM1606 | Loum.Commands | Error | A query names no refusals
LOUM1607 | Loum.Commands | Error | A command kind is one generated code can name
LOUM1608 | Loum.Commands | Error | A command holds numbers, enums, bools and Refs
LOUM1609 | Loum.Commands | Error | Each command kind has a name of its own in a save
LOUM1610 | Loum.Commands | Error | A struct is a command or a query, not both
LOUM1611 | Loum.Commands | Error | A query has one answer
LOUM1612 | Loum.Commands | Error | Each of Loum's queries has a method name of its own
