; Rules of Loum.Generators not yet in a release.

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
LOUM1001 | Loum.Components | Error | A component has one mark
LOUM1002 | Loum.Components | Error | A component holds plain data only
LOUM1003 | Loum.Components | Error | A tag has no fields
LOUM1004 | Loum.Components | Error | A component is not generic
LOUM1005 | Loum.Components | Error | A component is visible to its assembly
LOUM1101 | Loum.Queries | Error | A query is a readonly partial struct
LOUM1102 | Loum.Queries | Error | A query's component is marked
LOUM1103 | Loum.Queries | Error | A query writes [State] only
LOUM1104 | Loum.Queries | Error | A tag has no data to read
LOUM1105 | Loum.Queries | Error | A target or name is an identifier
LOUM1106 | Loum.Queries | Error | A variable links two terms
LOUM1107 | Loum.Queries | Error | A query has at most 16 terms and 8 variables
LOUM1108 | Loum.Queries | Error | A query's chunk members have different names
LOUM1109 | Loum.Queries | Error | A query has a term that must match
LOUM1110 | Loum.Queries | Error | A variable is bound by a term that must match
LOUM1201 | Loum.Native | Error | A header constant has the plain form
LOUM1202 | Loum.Native | Error | A header constant is defined once
LOUM1203 | Loum.Native | Error | The headers have one enum, the statuses
