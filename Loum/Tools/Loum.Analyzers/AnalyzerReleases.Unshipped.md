; Rules of Loum.Analyzers not yet in a release.

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
LOUM2001 | Loum.Binding | Error | Nothing that points into memory leaves a chunk's loop
LOUM2002 | Loum.Binding | Error | A query is iterated with foreach
LOUM2003 | Loum.State | Error | A system holds no state of its own
LOUM2004 | Loum.Determinism | Error | A per-row draw is keyed
LOUM2005 | Loum.Determinism | Error | Keyed draws are never copied
LOUM2006 | Loum.Binding | Error | A door for generated code is used only by generated code
LOUM2007 | Loum.Determinism | Error | A query's handler uses no query that writes
LOUM2008 | Loum.Determinism | Error | A query's handler makes no call that changes the sim
LOUM2009 | Loum.Determinism | Error | A query's handler draws no random number
