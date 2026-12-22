# Testing

Part of the [design goals](00-DESIGN-GOALS.md). Section numbers match the hub, which code comments cite.

## 28. Interoperability testing

### C# self-validation
Inspect generated batches using Apache.Arrow typed arrays.

### IPC round trip
Write/read through Apache.Arrow IPC. This catches invalid offsets, validity bitmaps, schema mismatches, and malformed nested structures.

### External validation
Add PyArrow fixtures for a representative subset, especially temporal semantics, decimals, nested shapes, metadata, and later extension types.

Do not require every unit test to invoke Python.

## 29. Golden test strategy

Each representative model should produce:

```text
<Model>.Arrow.g.cs
<Model>.Arrow.api.txt
<Model>.Arrow.api.shape.txt
```

- golden source → implementation regression;
- API baseline → public-contract regression;
- API shape → public-surface budget.

Every golden `.g.cs` should also be semantically compiled. A missing baseline should fail rather than self-heal in release CI.

## 30. Representative golden models

### `ScalarEvent`
All scalar built-ins, nullable forms, decimal, temporal values, enum, string/binary.

### `KeywordAndEscaping`
C# keywords, renamed fields, quotes/newlines/XML chars, nested names.

### `NestedOrder`
Later: struct, list, map.

### `AdapterEvent`
Custom adapter, nullable adapted value, structural surrogate, explicit override.

### `NodaTimeEvent`
Integration/sample coverage for the NodaTime package.

Keep the corpus small enough that API diffs remain readable.
