# Row Mapper Source Generator — Design

Date: 2026-12-20

## Goal

Learn Roslyn incremental source generators by building one with a measurable payoff: generate, at
compile time, the code that turns a `DbDataReader` row into a typed object.

Concept 03 returns rows as `IReadOnlyDictionary<string, object?>` (schema-less, every value boxed).
The usual way to get typed rows is a reflection-based mapper. This concept generates the mapper
instead and compares the three.

## Decisions

- **Opt-in by attribute** on a `partial` type: `[GenerateRowMapper]`. The generator adds an
  implementation of `IRowMappable<TSelf>` in another part of the type.
- **`static abstract` interface members** (`ResolveOrdinals`, `FromRow`) so generic code
  (`reader.ReadAll<T>()`) calls the generated code directly, with no delegate or registry.
- **Ordinals resolved once per reader**, into an `int[]`, so the per-row path is only typed getters.
- **Incremental pipeline with an equatable model**: `ForAttributeWithMetadataName` → `Parser`
  (symbols → `ParseResult` records, `EquatableArray<T>`) → `Emitter` (model → text). The model
  holds strings only, never symbols, syntax or `Location`.
- **Diagnostics are data too** (`DiagnosticInfo` / `LocationInfo`), converted back when reported,
  so they do not break caching.
- **Attributes live in the runtime library**, not injected by the generator, because the library
  is needed anyway for `IRowMappable<T>` and `RowReader`.
- **Mapping conventions**: widest public constructor (the primary one for positional records),
  then remaining public `set`/`init` properties; `[Column]` renames, `[IgnoreColumn]` excludes.
- **`ReflectionRowMapper<T>`** follows the same conventions, as the baseline for the comparison.

### Non-goals (YAGNI)

- Generic types (reported as `ROWMAP003`), inheritance-aware mapping, custom type converters.
- Wiring typed rows into concept 03's executor: this concept works on any `DbDataReader`.
- A benchmark harness: the demo uses `Stopwatch` and allocated bytes, which is enough to see the gap.

## Components

| Project | Role |
|---------|------|
| `Sandbox.RowMapping` (net10.0) | `GenerateRowMapperAttribute`, `ColumnAttribute`, `IgnoreColumnAttribute`, `IRowMappable<TSelf>`, `RowReader` (`ReadAll`, `ReadAllAsync`, `StreamAsync`), `ReflectionRowMapper<T>` |
| `Sandbox.RowMapping.Generator` (netstandard2.0) | `RowMapperGenerator`, `Parser`, `Emitter`, `Model`, `Diagnostics`, `EquatableArray<T>` |

Consumers reference the generator with `OutputItemType="Analyzer" ReferenceOutputAssembly="false"`.

## Generated code (positional record)

```csharp
partial record Product : global::Sandbox.RowMapping.IRowMappable<Product>
{
    public static int[] ResolveOrdinals(DbDataReader reader) => new int[]
    {
        reader.GetOrdinal("Id"),
        reader.GetOrdinal("Name"),
        reader.GetOrdinal("Price"),
    };

    public static Product FromRow(DbDataReader reader, int[] ordinals)
    {
        return new Product(
            @Id: reader.GetInt32(ordinals[0]),
            @Name: reader.GetString(ordinals[1]),
            @Price: reader.IsDBNull(ordinals[2]) ? null : (decimal?)reader.GetDecimal(ordinals[2]));
    }
}
```

## Testing

- **Behaviour**: the test project references the generator as an analyzer; its own row types are
  mapped from `DataTable` readers (records, classes, structs, nested types, nullables, enums,
  renamed and ignored columns), and compared with the reflection mapper.
- **Generator**: `CSharpGeneratorDriver` over source snippets, checking the emitted text, that it
  compiles, and each diagnostic.
- **Incrementality**: with step tracking on, an unrelated file or a comment leaves the parse step
  `Unchanged` and the output step `Cached`; a new column makes both `Modified`.
