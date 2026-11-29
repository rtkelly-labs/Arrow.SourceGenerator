# Ownership and adapters

Part of the [design goals](00-DESIGN-GOALS.md). Section numbers match the hub, which code comments cite.

## 18. Ownership must be a documented design axis

Before emitting any buffer trick, answer:

```text
Who owns this memory?
How long is it valid?
Can it be mutated?
Can another component obtain a writable alias?
When is it disposed?
```

The Parquet Arrow bridge exposed an important failure mode: a `MemoryManager<T>` over Arrow-owned read-only memory can accidentally produce a writable alias.

Founding invariant:

> **Read-only source memory must never be laundered into writable memory.**

A dedicated `docs/03-OWNERSHIP.md` should exist before zero-copy optimisations land.

## 19. Zero-copy classification

Use precise terminology.

### True zero-copy
Final Arrow arrays directly own or safely reference compatible source buffers with compatible lifetime.

### View-only zero-copy
Generated code exposes a read-only typed view over an existing Arrow buffer without payload copy.

### Structural copy
Offsets/validity/array object are created while payload is reused.

### Conversion copy
Values are transformed into new Arrow-owned buffers.

Tests and benchmarks should report which category each mapping uses.

## 20. Adapter system is a founding feature

The type-adapter extension model should be planned early, even if implemented after the first built-ins.

```text
CLR member type
     ↓
built-in mapping?
     ├─ yes
     └─ no
         ↓
registered Arrow adapter?
         ↓
surrogate type
         ↓
ordinary Arrow planning
```

Use the independently designed `TDomain ↔ TSurrogate` model with statically resolved `ToStorage` / `FromStorage` extension methods.

The Arrow generator should own its adapter discovery, precedence, ambiguity diagnostics, nullability, surrogate recursion, and AOT-safe direct calls. It should not depend on the Parquet adapter implementation.

## 21. NodaTime as the first adapter stress test

NodaTime should be the first serious external adapter package:

```text
Arrow.SourceGenerator.NodaTime
```

It forces correct handling of:

- temporal semantics;
- precision/range;
- local vs global time;
- structural surrogates;
- native representation vs lossless representation.

Default NodaTime adapters should be lossless. Narrower native Arrow temporal mappings can be explicit interoperability adapters.
