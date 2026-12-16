# Firebird Trace Analyzer

Desktop tool for parsing and analyzing Firebird trace logs: a trace file is parsed into typed
events, which are then filtered, searched, sorted and exported to reports. This glossary fixes
the language used in the UI, code and docs.

## Language

**Trace event**:
A typed record (statement start, fetch, commit, error, …) produced by parsing one block of a
trace log. All events derive from `EventBase`.
_Avoid_: log line, record

**Trace block**:
A contiguous group of log lines between two block headers — the unit the parser consumes as a
whole. A block normally yields one event.
_Avoid_: chunk, section

**ParsingWarning**:
The parser's per-problem record for content it could not fully process, carrying `Severity`
(Error / Warning / Info), message and line number. Lives in `ParsingResult.Warnings` and
`ParsedFile.Warnings`; per-line details go to parser.log.
_Avoid_: parse error, log warning

**Skipped block** («пропущенный блок»):
A trace block the parser failed to turn into an event; its events are missing from the app.
Counted as a `ParsingWarning` with Severity ≥ Warning — this single number is what the UI
surfaces. The count is persisted in the store (`files.skipped_blocks`), so files re-opened
from the cache or restored after a crash keep it. In the parser statistics table a
store-cache row still shows «—» (the parse itself did not run); `null` remains only for
store entries written by older builds. It is never shown as zero when unknown.
_Avoid_: parse error, failed block, bad line

**Statement kind** («класс statement»):
Origin of a SQL statement — `User` (application work), `Catalog` (reads of RDB$/SEC$/PLG$
catalog tables), `Monitoring` (MON$ tables) or `Session` (SET/COMMIT/ROLLBACK/SAVEPOINT
commands). Derived from the SQL text by the parser; surfaces as the "Statement Kind" filter.
_Avoid_: system query (ambiguous between Catalog and Monitoring)

**Produce** (phase):
Obtaining the working set of events for a file — by parsing it fresh or by reading it from
the store cache (`FileParseMetric.FromCache` distinguishes the two).
_Avoid_: loading (ambiguous between download/parse/read)

**Store cache**:
The SQLite event store that lets a previously parsed file reopen without re-parsing, keyed
by file hash.
_Avoid_: session, snapshot
