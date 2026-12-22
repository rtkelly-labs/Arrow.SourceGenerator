# Lessons from Parquet.SourceGenerator

Part of the [design goals](00-DESIGN-GOALS.md). Section numbers match the hub, which code comments cite.

## 3. What should be learned directly from Parquet.SourceGenerator

### Preserve successful patterns

1. **Roslyn incremental source generation** — compile-time discovery, no runtime reflection, ordinary generated C# calling the backend's public API.
2. **Golden generated-source tests** — generated code is itself a product artifact, and semantic compilation matters as much as string comparison.
3. **Signature-only generated API baselines** — generated public API must be reviewable separately from implementation diffs.
4. **Native AOT consumer tests** — publish and execute a native binary; do not infer AOT support from ordinary unit tests.
5. **Conditional integration** — the Parquet Arrow bridge showed optional capabilities can be strongly typed without forcing dependencies on unrelated users.
6. **Strict schema validation** — reject mismatched physical/logical types, aggregate useful field-level errors, and do not silently coerce external data.
7. **Columnar-first paths** — Parquet PR #212 demonstrated the value of separating generic columnar handoff from format-specific adapters.
8. **Independent interoperability validation** — Arrow data should be round-tripped through Apache.Arrow IPC and, where useful, PyArrow.

### Avoid repeating accumulated problems

1. **Public API growth by accretion.** Parquet reached dozens of generated public members per model. Arrow should begin with an explicit API budget.
2. **Cross-products encoded as method/type families.** Source × execution × result shape should not multiply public types.
3. **Generator internals made public for tests.** Parser/model/emitter types should be `internal` from day one; use `InternalsVisibleTo`.
4. **Large procedural emitter hubs.** Do not let a single `CodeEmitter` become the architecture.
5. **Plans recomputed repeatedly.** Compute one immutable emission plan and thread it through an emission context.
6. **Bool/string primitive obsession.** Model backend/capability/ownership concepts explicitly rather than threading booleans and raw generated-variable names.
7. **Roslyn objects retained in incremental state.** Do not cache `GeneratorSyntaxContext`, `Compilation`, symbols, or `Location`; convert to small value-equatable models early.
8. **Syntax-node identity used where symbol identity is required.** Duplicate partial declarations must not generate duplicate outputs.
9. **Unsafe ownership tricks before lifetime contracts were settled.** Arrow buffers are ownership-sensitive; borrowed memory must have mechanically safe lifetime rules.
10. **Performance helpers becoming accidental public API.** SIMD/conversion helpers remain internal unless consumers genuinely need them.

## 37. Relationship to Parquet.SourceGenerator

The two products should interoperate through Apache.Arrow, not generator internals.

```text
domain model
     ↓
Arrow.SourceGenerator
     ↓
RecordBatch
     ↓
Parquet.SourceGenerator Arrow bridge
     ↓
Parquet
```

Parquet can keep its Arrow bridge because `RecordBatch → Parquet` is a Parquet interoperability feature.

Arrow.SourceGenerator owns `domain model ↔ RecordBatch`.

Neither generator should reference the other's generator assembly.

## 38. What not to copy from Parquet

Do not transplant implementation code merely because it exists.

Do not wholesale copy:

- `TargetClassModel`;
- `PropertyModel`;
- `CodeEmitter`;
- buffer-pool components;
- feature-profile machinery;
- public helper APIs;
- decompression/security infrastructure;
- legacy backend abstractions;
- Parquet-oriented Arrow conversion expressions.

Copy instead:

- tests as ideas;
- bug repros;
- architectural lessons;
- validation rules;
- benchmark methodology;
- API governance techniques.

The new project should be smaller because those lessons are already learned.

## 42. The core lesson from Parquet.SourceGenerator

The most valuable inheritance from Parquet.SourceGenerator is not code. It is evidence.

The Parquet project has already shown that:

- source-generated columnar mapping is practical;
- Apache.Arrow can work through generated strongly typed code;
- Native AOT is achievable;
- strict schema validation is valuable;
- generated code can avoid reflection entirely;
- columnar interoperability is useful even when it is not faster than row materialisation;
- public API growth becomes expensive very quickly;
- ownership shortcuts are more dangerous than ordinary copies;
- incremental-generator architecture matters as much as runtime performance;
- good testing infrastructure is easier to build before features multiply.

`Arrow.SourceGenerator` should therefore start smaller, stricter, and more intentionally layered than Parquet.SourceGenerator did.

Its foundational advantage is that the expensive lessons have already been paid for.
