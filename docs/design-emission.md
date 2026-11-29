# Emission

Part of the [design goals](00-DESIGN-GOALS.md). Section numbers match the hub, which code comments cite.

## 22. Emitter architecture

Do not create one giant emitter.

Recommended shape:

```text
ArrowEmitter
  ├── SchemaEmitter
  ├── ToRecordBatchEmitter
  ├── FromRecordBatchEmitter
  ├── TypedViewEmitter
  ├── AdapterCallEmitter
  └── HelperEmitter
```

Each consumes an `EmissionContext` containing approximately:

```text
TargetModel
EmissionPlan
GeneratorConfiguration
stable naming helpers
```

The `EmissionPlan` is built once. Emitter components must not independently reconstruct mappings.

## 23. EmissionPlan

`EmissionPlan` should be immutable and value-oriented.

It should contain all resolved decisions necessary to emit:

```text
field order
Arrow field/type plan
array kind
null strategy
conversion strategy
adapter calls
nested child plans
generated safe identifiers
schema metadata
```

A key invariant:

> schema emission, write emission, read emission, and typed-view emission consume the same plan.

That prevents drift.

## 24. Generated identifier/literal safety

The Parquet project found multiple escaping/source-injection defects because raw user strings reached generated source.

Arrow.SourceGenerator should centralise safe forms for:

```text
C# identifier
C# string literal
XML-doc text
comment-safe text
hint-name identity
```

No emitter should interpolate raw model/member metadata directly.

Tests should include quotes, backslashes, newlines, XML characters, C# keywords, Unicode, and nested names.

## 25. Diagnostics-first unsupported behaviour

Unsupported types should not silently cause missing generated API.

Example diagnostic families:

```text
ARROW001 Unsupported member type
ARROW002 Invalid decimal precision/scale
ARROW003 Unsupported adapter surrogate
ARROW004 Nested cycle detected
ARROW005 Ambiguous adapter
ARROW006 Nullability/schema mismatch
ARROW007 Unsupported configured capability
```

A consumer should understand at compile time why generation cannot proceed.
