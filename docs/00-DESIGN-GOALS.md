# Arrow.SourceGenerator — design goals

The architecture and product boundary the generator is built to. Code comments cite these sections by number.
Arrow.SourceGenerator is a separate product from Parquet.SourceGenerator: it reuses lessons, not code.

## 1. Product thesis

`Arrow.SourceGenerator` should make ordinary strongly typed .NET models first-class producers and consumers of Apache Arrow data without reflection.

```text
C# domain model
      ↕
compile-time generated mapping
      ↕
Apache Arrow Schema / Arrays / RecordBatch
```

The product should provide:

- generated Arrow `Schema`;
- model collection → `RecordBatch`;
- `RecordBatch` → model collection/stream;
- strongly typed batch access where useful;
- compile-time type validation and diagnostics;
- reflection-free conversion;
- Native AOT support;
- trimming friendliness;
- explicit ownership/lifetime semantics;
- extension adapters for non-native CLR/domain types.

It should **not** begin life as:

- a Parquet companion package;
- a generic source-generator framework;
- an Arrow IPC wrapper;
- a Flight client library;
- a LINQ/query engine;
- a shared-code extraction from `Parquet.SourceGenerator`.

Those can become integration points later.

## 2. Why a distinct repository

The Arrow generator and Parquet generator share ideas but own different domains.

```text
Parquet.SourceGenerator
C# model
  ↓
Parquet schema / row groups / levels / encoding
  ↓
Parquet.Net
```

```text
Arrow.SourceGenerator
C# model
  ↓
Arrow schema / arrays / buffers / validity / offsets
  ↓
Apache.Arrow
```

A distinct repository gives Arrow its own dependency graph, release cadence, public API, test matrix, benchmark suite, Native AOT contract, type-support roadmap, issue backlog, and integration priorities.

The repositories should converge through **documented concepts**, not forced shared binaries.

## 3. What should be learned directly from Parquet.SourceGenerator

Moved to [Lessons from Parquet.SourceGenerator](design-lessons-from-parquet.md#3-what-should-be-learned-directly-from-parquetsourcegenerator).

## 4. Founding architectural rule

The architecture should be:

```text
Roslyn discovery
      ↓
compile-time domain model
      ↓
logical/adaptation resolution
      ↓
Arrow mapping plan
      ↓
immutable EmissionPlan
      ↓
small emitters
      ↓
generated code
```

Recommended source structure:

```text
Generator
├── Discovery
├── Parsing
├── Adapters
├── Model
├── Planning
├── Emit
│   ├── SchemaEmitter
│   ├── ToArrowEmitter
│   ├── FromArrowEmitter
│   ├── TypedViewEmitter
│   └── SharedHelperEmitter
├── Diagnostics
└── Configuration
```

Dependency direction should be obvious:

```text
Discovery/Parsing
      ↓
Model
      ↓
Adapters / Mapping
      ↓
Planning
      ↓
Emit
```

Emitters must not call back into parsing.

## 5. Repository shape

```text
src/
  Arrow.SourceGenerator/
  Arrow.SourceGenerator.Attributes/

test/
  Arrow.SourceGenerator.Tests/
  Arrow.SourceGenerator.AotTest/
  Arrow.SourceGenerator.PackageConsumption/
  Arrow.SourceGenerator.InteropTests/

benchmarks/
  Arrow.SourceGenerator.Benchmarks/

docs/
  00-DESIGN-GOALS.md
  01-PUBLIC-API.md
  02-TYPE-MAPPING.md
  03-OWNERSHIP.md
  04-ADAPTERS.md
  05-COMPATIBILITY.md
  06-AOT-AND-TRIMMING.md

samples/
  Basic/
  NodaTime/
```

Do not create a legacy backend unless there is a concrete Apache.Arrow compatibility need. Do not create a shared `Core` package at inception.

## 6. Package topology

### `Arrow.SourceGenerator.Attributes`

Consumer-referenceable contract only. Likely contains:

```text
ArrowSerializableAttribute
ArrowColumnAttribute
ArrowIgnoreAttribute
ArrowAdapterAttribute
ArrowTypeAdapterAttribute
```

This assembly should remain tiny.

### `Arrow.SourceGenerator`

Analyzer/source-generator assembly. All implementation types should be internal:

```text
ArrowIncrementalGenerator
TargetParser
TargetModel
MemberModel
ArrowTypePlan
EmissionPlan
SchemaEmitter
...
```

The generator assembly should not maintain a consumer-facing public API contract. Tests use `InternalsVisibleTo`.

## 7. Public API philosophy

Generated API should express user intent, not emitter strategy.

A normal model should expose approximately:

```csharp
OrderArrow.Schema

OrderArrow.ToRecordBatch(rows)
OrderArrow.ToRecordBatches(rows, batchSize)

OrderArrow.FromRecordBatch(batch)
OrderArrow.FromRecordBatches(batches)
```

Potentially:

```csharp
OrderArrow.View(batch)
```

for a validated strongly typed array view.

Avoid exposing state/helper types that exist only because of emission strategy.

## 8. Public API budget from day one

Parquet's generated API-size problem should become a founding Arrow test.

For representative models, CI should enforce:

- public generated type count;
- public member count;
- public parameter count;
- no emitter slot names in signatures;
- no helper method leakage.

A flat model should not emit public methods in proportion to `number_of_fields × operations`.

Field count can naturally affect schema fields and typed-view properties; it should not multiply top-level operation names.

## 9. Model discovery

Use Roslyn's attribute-aware incremental APIs where supported by the chosen Roslyn floor. Prefer `ForAttributeWithMetadataName` over broad “any attributed declaration” syntax providers.

The target is a **type symbol**, not an arbitrary syntax node.

Requirements:

- multiple partial declarations → one target;
- unrelated attributes on another partial part → no duplicate output;
- nested types use collision-safe identities;
- unsupported file-local shapes receive diagnostics rather than colliding hint names;
- generated hint names derive from stable unique type identity.

A regression test should reproduce the Parquet #368 partial-declaration failure and prove Arrow never regresses into it.

## 10. Incremental-state discipline

Collapse Roslyn objects into immutable value data as early as possible.

Good cached model:

```csharp
record TargetModel(
    string Namespace,
    string MetadataName,
    EquatableArray<MemberModel> Members);
```

Do not retain these in cached model state:

```text
Compilation
GeneratorSyntaxContext
ITypeSymbol
IPropertySymbol
Location
List<T>
```

Requirements:

- value equality;
- immutable arrays/wrappers;
- deterministic ordering;
- diagnostic data represented safely;
- named tracking steps so incremental behaviour can be tested.

Incrementality itself should be a tested product property.

## 11. Compile-time domain model

Do not begin with an Arrow-physical parser model.

The parsed model should represent C# meaning:

```text
member name
serialized/logical name
CLR type
nullability
collection shape
nested children
enum underlying type
explicit adapter
metadata annotations
```

Arrow planning then decides:

```text
Arrow type
array implementation
validity handling
offset handling
conversion strategy
buffer ownership strategy
```

This keeps Apache.Arrow implementation details out of parsing.

## 12. Type mapping architecture

Use a central mapping table/strategy similar in spirit to Parquet's `ArrowMappingComponent`, but Arrow-native and structured.

Examples:

```text
int     → Int32       → Int32Array      → fixed-width
string  → Utf8        → StringArray     → offsets + values
bool    → Boolean     → BooleanArray    → bit-packed
DateOnly→ Date32      → Date32Array
decimal → Decimal128  → Decimal128Array
```

Prefer a structured plan:

```csharp
record ArrowLeafPlan(
    ArrowLogicalKind Kind,
    ArrowArrayKind ArrayKind,
    ConversionStrategy Conversion,
    NullStrategy Nulls,
    ...);
```

rather than many loose strings and booleans.

## 13. Supported type scope for the first milestone

### P0 built-ins

- signed/unsigned integer widths;
- `float`;
- `double`;
- `bool`;
- `string`;
- binary input (`byte[]` and carefully chosen equivalents);
- `decimal` → Decimal128;
- `DateOnly`;
- `TimeOnly`;
- `DateTime` under an explicitly documented semantic contract;
- `TimeSpan` if duration semantics are defined;
- `Guid`;
- enums;
- nullable forms of supported scalar types.

### P1 structural types

- nested records/classes/structs → `StructArray`;
- arrays/lists → `ListArray`;
- dictionaries/maps → `MapArray`.

### Later

- dictionary arrays;
- large string/binary/list variants;
- unions;
- fixed-size lists;
- Decimal256;
- custom Arrow extension types.

`0.1` should not depend on supporting the entire Arrow type system.

## 14. Schema as first-class generated output

One of Arrow.SourceGenerator's strongest independent benefits is:

```csharp
Schema schema = OrderArrow.Schema;
```

The generated schema should be:

- deterministic;
- cached/static where safe;
- derived from the exact same plan used for conversion;
- usable when there are zero rows;
- suitable for IPC/Flight/schema negotiation;
- inspectable in tests.

There must not be a separate schema-mapping implementation that can drift from array conversion.

## 15. POCO → RecordBatch path

```text
IReadOnlyCollection<T>
       ↓
generated per-column extraction
       ↓
Arrow buffers/arrays
       ↓
RecordBatch
```

Design principles:

- one pass per required column where reasonable;
- bounded allocation;
- no reflection;
- validity built directly from nullability;
- strings/binary use Arrow offset/value-buffer conventions;
- avoid per-row temporary object allocations;
- Arrow owns the final buffers.

Do not claim zero-copy for row-oriented POCO input. AoS → SoA requires transposition.

The optimisation goal is **minimal necessary copying and allocation**.

## 16. RecordBatch → POCO path

```text
RecordBatch
    ↓
validate once
    ↓
typed generated array access
    ↓
construct T values
```

Requirements:

- strict field/type validation;
- resolve name-based indices once;
- nullability mismatch is an error;
- no silent numeric coercion;
- decimal precision/scale checked;
- temporal unit/timezone semantics checked;
- array length equals batch length;
- dictionary/extension types either deliberately supported or clearly rejected.

The strict validation in Parquet's Arrow bridge is a useful prototype.

## 17. Strongly typed batch view

A useful ergonomic feature:

```csharp
var view = OrderArrow.View(batch);

Int64Array ids = view.Id;
StringArray names = view.Name;
Decimal128Array totals = view.Total;
```

Creation validates the schema once. After that there are no repeated name lookups, casts, or ordinal constants in user code.

The view should wrap the `RecordBatch`; it should not copy it.

## 18. Ownership must be a documented design axis

Moved to [Ownership and adapters](design-ownership-and-adapters.md#18-ownership-must-be-a-documented-design-axis).

## 19. Zero-copy classification

Moved to [Ownership and adapters](design-ownership-and-adapters.md#19-zero-copy-classification).

## 20. Adapter system is a founding feature

Moved to [Ownership and adapters](design-ownership-and-adapters.md#20-adapter-system-is-a-founding-feature).

## 21. NodaTime as the first adapter stress test

Moved to [Ownership and adapters](design-ownership-and-adapters.md#21-nodatime-as-the-first-adapter-stress-test).

## 22. Emitter architecture

Moved to [Emission](design-emission.md#22-emitter-architecture).

## 23. EmissionPlan

Moved to [Emission](design-emission.md#23-emissionplan).

## 24. Generated identifier/literal safety

Moved to [Emission](design-emission.md#24-generated-identifierliteral-safety).

## 25. Diagnostics-first unsupported behaviour

Moved to [Emission](design-emission.md#25-diagnostics-first-unsupported-behaviour).

## 26. Configuration model

Start with very little configuration. Every option multiplies state and tests.

Likely early configuration:

- batch-size default;
- strict schema-name policy;
- possibly `DateTime` semantic policy.

Prefer attributes for schema semantics and options/parameters for execution choices.

Do not introduce feature-profile levels until real compatibility pressure exists. If profiles eventually exist, encode the capability matrix as data rather than scattered `if` statements.

## 27. Native AOT from the first meaningful feature

Add an AOT test app before first release.

It should exercise:

```text
generated schema
POCO → RecordBatch
RecordBatch → POCO
nullable values
string/binary
decimal
temporal type
adapter call
```

Then:

```text
dotnet publish NativeAOT
run native executable
assert all checks
```

A normal unit test is not an AOT test.

## 28. Interoperability testing

Moved to [Testing](design-testing.md#28-interoperability-testing).

## 29. Golden test strategy

Moved to [Testing](design-testing.md#29-golden-test-strategy).

## 30. Representative golden models

Moved to [Testing](design-testing.md#30-representative-golden-models).

## 31. Performance philosophy

Moved to [Performance](design-performance.md#31-performance-philosophy).

## 32. Optimisations that should wait

Moved to [Performance](design-performance.md#32-optimisations-that-should-wait).

## 33. Security/correctness stance

Generated reads may process externally-originating `RecordBatch`/IPC data. Validate assumptions before unsafe reinterpretation.

At minimum:

- field exists;
- Arrow type matches;
- type parameters match;
- lengths match;
- required fields contain no nulls;
- nested child lengths/offsets are structurally valid;
- adapter/extension metadata is treated as untrusted;
- integer size calculations are checked.

Generated code should fail with clear managed exceptions, not memory corruption or process-terminating access violations.

## 34. Dependency/version policy

Pin Apache.Arrow in repository tests and define a supported version floor explicitly.

Before widening compatibility, run package-consumption tests against:

```text
minimum supported
current pinned
newest intended
```

Generated code should call Apache.Arrow's public API directly. Do not hide version incompatibility behind reflection.

## 35. First public API sketch

Illustrative only:

```csharp
[ArrowSerializable]
public partial record Order(
    long Id,
    string? Customer,
    decimal Total);
```

Generated:

```csharp
public static class OrderArrow
{
    public static Apache.Arrow.Schema Schema { get; }

    public static Apache.Arrow.RecordBatch ToRecordBatch(
        IReadOnlyCollection<Order> rows);

    public static IEnumerable<Apache.Arrow.RecordBatch> ToRecordBatches(
        IEnumerable<Order> rows,
        int batchSize);

    public static Order[] FromRecordBatch(
        Apache.Arrow.RecordBatch batch);

    public static OrderArrowView View(
        Apache.Arrow.RecordBatch batch);
}
```

Do not add many variants until real usage proves they are needed.

## 36. Streaming should follow core batch conversion

Do not begin by multiplying synchronous/asynchronous variants.

First prove:

```text
collection ↔ one RecordBatch
```

Then:

```text
sequence ↔ multiple RecordBatches
```

Then add async sequence support only if it provides real value:

```text
IAsyncEnumerable<T>
      ↓
IAsyncEnumerable<RecordBatch>
```

This keeps ownership and batching semantics tractable.

## 37. Relationship to Parquet.SourceGenerator

Moved to [Lessons from Parquet.SourceGenerator](design-lessons-from-parquet.md#37-relationship-to-parquetsourcegenerator).

## 38. What not to copy from Parquet

Moved to [Lessons from Parquet.SourceGenerator](design-lessons-from-parquet.md#38-what-not-to-copy-from-parquet).

## 39. Initial milestone sequence

The build order (Foundations 0–8) and the scope of 0.1 are kept in the maintainer's working notes. The README's status line says which foundations are in place.

## 40. 0.1 definition

See section 39.

## 41. Architectural invariants for CONTRIBUTING.md

1. **Generated public API is a product contract.**
2. **Generator implementation types are internal.**
3. **One model → one immutable plan per emission.**
4. **Roslyn symbols do not survive into cached model state.**
5. **User strings never reach generated source unescaped.**
6. **Arrow ownership/lifetime is explicit for every zero-copy/view path.**
7. **No unsupported type silently disappears; emit a diagnostic.**
8. **AOT claims require a natively published and executed test.**
9. **Performance claims require benchmarks against a meaningful baseline.**
10. **Optimisation helpers remain internal until a consumer use case proves otherwise.**
11. **Adapter defaults are deterministic and ambiguity is an error.**
12. **Parquet and Arrow share concepts before they share code.**

## 42. The core lesson from Parquet.SourceGenerator

Moved to [Lessons from Parquet.SourceGenerator](design-lessons-from-parquet.md#42-the-core-lesson-from-parquetsourcegenerator).

