# Performance

Part of the [design goals](00-DESIGN-GOALS.md). Section numbers match the hub, which code comments cite.

## 31. Performance philosophy

Use benchmarks to answer design questions, not to justify cleverness.

Compare:

```text
hand-written Apache.Arrow
generated Arrow
reflection/general mapper where available
```

for both directions:

```text
POCO → RecordBatch
RecordBatch → POCO
```

Track throughput, allocations, peak temporary memory, batch-size sensitivity, wide-schema sensitivity, null density, and string size.

Parquet PR #326 provides an important warning: consolidating all converted columns into one intermediate batch increased peak temporary memory from roughly the largest temporary column to the sum of all temporary columns. Arrow planning must therefore optimise **lifetime and peak memory**, not only allocation count.

## 32. Optimisations that should wait

Do not begin with:

- custom SIMD libraries;
- unsafe pointer arithmetic;
- writable memory managers over external buffers;
- borrowed pool-backed public APIs;
- vectorised special cases without baseline measurement.

First implement the correct ordinary version. Benchmark it. Then optimise one measured bottleneck at a time.

Optimisation helpers remain internal.
