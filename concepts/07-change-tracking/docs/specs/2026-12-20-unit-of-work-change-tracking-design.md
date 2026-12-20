# Unit of Work + Change Tracking — Design

Date: 2026-12-20

## Goal

Add the write side that concept 03 (read-only query builder) lacks, and learn how an ORM knows
what to write: load entities, mutate them as plain objects, and have one `SaveChangesAsync` issue
the minimal INSERT / UPDATE / DELETE commands in a single transaction.

## Decisions

- **Snapshot change tracking.** On load (or `Attach`) the tracker copies the entity's column
  values; `DetectChanges` compares current values to that copy. Entities stay POCOs: no base
  class, no proxies, no `INotifyPropertyChanged`.
- **Identity map** inside the tracker, keyed by `(Type, key)`: one instance per row per unit of
  work. `FindAsync` and `QueryAsync` resolve rows to already-tracked instances, so pending
  changes are never overwritten by a re-read.
- **States**: `Detached`, `Unchanged`, `Added`, `Modified`, `Deleted`. Removing an `Added` entity
  just forgets it.
- **UPDATE sets changed columns only**, and is keyed by the snapshot's key.
- **All or nothing, including in memory.** Commands run in one transaction. Generated keys are
  collected during the transaction and applied to entities only after commit, together with
  snapshot refresh and state reset. On failure the transaction rolls back and the tracker is
  exactly as before, so the save can be retried.
- **Minimal optimistic concurrency**: UPDATE / DELETE must affect exactly one row, otherwise
  `ConcurrencyException`.
- **Plain ADO.NET** (`DbConnection`) rather than concept 03's `SqlServerExecutor`, which opens a
  connection per call and cannot hold a transaction. `CompiledSql` and `RowMaterializer` are reused.
- **`SqlDialect`** covers the only two differences that matter here: identifier quoting and how
  an INSERT returns the generated key (`OUTPUT INSERTED.[Id]` vs `RETURNING "Id"`). Having SQLite
  lets tests and the demo run against a real engine, in memory, on any machine.
- **Explicit model** (`ModelBuilder.Entity<T>(table, key, generatedKey, configure)`): columns are
  the public read/write properties, with `Column(...)` and `Ignore(...)` overrides.

### Non-goals (YAGNI)

- Relationships, navigation properties, foreign-key ordering of commands.
- Composite keys, key changes on tracked entities (rejected), row-version columns.
- Batching several commands into one round trip.
- Detecting in-place mutation of mutable reference-typed properties.

## Components — `Sandbox.ChangeTracking`

| Type | Role |
|------|------|
| `ModelBuilder` / `Model` / `EntityMap` / `ColumnMap` | Entity → table mapping, value conversion from the provider's types |
| `EntityEntry` | One tracked instance: state, snapshot, `GetChanges()` |
| `ChangeTracker` | `Attach`, `Add`, `Remove`, `DetectChanges`, `Find<T>(key)`, `Entries` |
| `CommandBuilder` | `EntityEntry` → `CompiledSql` (INSERT / UPDATE / DELETE), `SelectByKey` |
| `SqlDialect` | `SqlServer`, `Sqlite` |
| `UnitOfWork` | `FindAsync`, `QueryAsync`, `Add`, `Attach`, `Remove`, `PreviewCommands`, `SaveChangesAsync` |
| `ConcurrencyException` | Raised when a write does not hit exactly one row |

## Save flow

```
DetectChanges
pending = Added, then Modified, then Deleted (tracking order within each)
BEGIN
  for each entry: build command, execute
     Added + generated key -> ExecuteScalar, remember key
     Modified / Deleted    -> rows affected must be 1
COMMIT            (any failure: ROLLBACK, rethrow, tracker untouched)
AcceptChanges: assign generated keys, refresh snapshots, Added/Modified -> Unchanged, Deleted -> Detached
```

## Testing

- `ChangeTrackerTests`: states, change detection, identity map; no database.
- `CommandBuilderTests`: generated SQL as text, for both dialects.
- `UnitOfWorkTests`: in-memory SQLite: load and conversions, update / insert / delete, generated
  keys, rollback on a failing command and retry, concurrency exception, identity resolution in
  queries built with concept 03.
