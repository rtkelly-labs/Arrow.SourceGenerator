using Arrow.SourceGenerator.Model;
using Arrow.SourceGenerator.Planning;

namespace Arrow.SourceGenerator.Emit;

/// <summary>
/// Emits <c>ToRecordBatch</c> and <c>ToRecordBatches</c>: model rows to Arrow columns.
/// </summary>
/// <remarks>
/// <para>Row-oriented input must be transposed, so this is a conversion copy, never zero-copy
/// (docs/03-OWNERSHIP.md). The goal is the minimum necessary copying and allocation:</para>
/// <list type="bullet">
///   <item><description>one pass over the rows per column, into buffers reserved to the exact row
///     count, so builders never grow;</description></item>
///   <item><description>each column is finished before the next starts, so peak temporary memory is
///     one column's builder, not the sum of all columns (the lesson of Parquet PR #326);</description></item>
///   <item><description>validity bitmaps are built directly from nullability, and omitted when a
///     column has no nulls;</description></item>
///   <item><description>no per-row allocation and no reflection. The finished buffers are owned by
///     the returned <c>RecordBatch</c>.</description></item>
/// </list>
/// </remarks>
internal static class ToRecordBatchEmitter
{
    private const string Arrow = ArrowTypes.Arrow;

    public static void Emit(SourceWriter writer, EmissionPlan plan)
    {
        string rowsType =
            $"global::System.Collections.Generic.IReadOnlyCollection<{plan.ModelType}>";
        string sequenceType = $"global::System.Collections.Generic.IEnumerable<{plan.ModelType}>";
        string batchesType = $"global::System.Collections.Generic.IEnumerable<{Arrow}.RecordBatch>";

        writer.Lines(
            $$"""
            /// <summary>
            /// Converts <paramref name="rows"/> into one <c>RecordBatch</c> with {{plan.ModelCref}}'s
            /// <see cref="Schema"/>. An empty collection produces a valid zero-length batch.
            /// </summary>
            /// <param name="rows">The rows. Enumerated once per field; must not change meanwhile.</param>
            /// <returns>A new batch that owns its buffers; the caller disposes it.</returns>
            /// <exception cref="global::System.ArgumentException">A row is null, a non-nullable
            /// reference member is null, or a value does not fit its Arrow type.</exception>
            /// <exception cref="global::System.InvalidOperationException">The collection changed while
            /// it was being converted.</exception>
            """
        );
        using (writer.Block($"public static {Arrow}.RecordBatch ToRecordBatch({rowsType} rows)"))
        {
            writer.Lines(
                $"""
                if (rows is null) throw new global::System.ArgumentNullException(nameof(rows));
                int count = rows.Count;
                var columns = new {Arrow}.IArrowArray[{plan.Fields.Count}];
                """
            );
            // A later column can throw (a null in a non-nullable member, a value out of range);
            // the columns already built are then owned by nobody, so release them here.
            using (writer.Block("try"))
            {
                foreach (FieldPlan field in plan.Fields)
                {
                    writer.Line($"columns[{field.Ordinal}] = {ColumnMethod(field)}(rows, count);");
                }

                writer.Line($"return new {Arrow}.RecordBatch(Schema, columns, count);");
            }

            writer.Lines(
                """
                catch
                {
                    foreach (var column in columns)
                    {
                        column?.Dispose();
                    }
                    throw;
                }
                """
            );
        }

        // The chunk grows to the batch size rather than pre-allocating it, so a generous batchSize
        // over a short sequence costs nothing. It only ever holds references (or copies of a struct
        // model) and is cleared once its batch is built and before that batch is yielded: the
        // iterator is suspended at a yield for as long as the caller likes, and the batch has
        // already copied everything it needs from the rows.
        writer.Lines(
            $$"""

            /// <summary>
            /// Converts a sequence of {{plan.ModelCref}} into consecutive batches of at most
            /// <paramref name="batchSize"/> rows. Lazy: each batch is built as it is requested, and
            /// an empty sequence yields no batches.
            /// </summary>
            /// <param name="rows">The rows, enumerated once.</param>
            /// <param name="batchSize">The maximum rows per batch; at least 1.</param>
            /// <returns>Batches the caller owns and disposes.</returns>
            public static {{batchesType}} ToRecordBatches({{sequenceType}} rows, int batchSize)
            {
                if (rows is null) throw new global::System.ArgumentNullException(nameof(rows));
                if (batchSize < 1) throw new global::System.ArgumentOutOfRangeException(nameof(batchSize), batchSize, "batchSize must be at least 1.");
                return ToRecordBatchesIterator(rows, batchSize);
            }

            private static {{batchesType}} ToRecordBatchesIterator({{sequenceType}} rows, int batchSize)
            {
                var chunk = new global::System.Collections.Generic.List<{{plan.ModelType}}>(global::System.Math.Min(batchSize, 1024));
                {{Arrow}}.RecordBatch batch;
                foreach (var row in rows)
                {
                    chunk.Add(row);
                    if (chunk.Count == batchSize)
                    {
                        batch = ToRecordBatch(chunk);
                        chunk.Clear();
                        yield return batch;
                    }
                }
                if (chunk.Count > 0)
                {
                    batch = ToRecordBatch(chunk);
                    chunk.Clear();
                    yield return batch;
                }
            }
            """
        );

        foreach (FieldPlan field in plan.Fields)
        {
            writer.Line();
            writer.Line(
                $"// {SourceNames.CommentText(field.Member.FieldName)}: {ArrowTypes.Describe(field.Leaf)}"
            );
            using (
                writer.Block(
                    $"private static {Arrow}.IArrowArray {ColumnMethod(field)}({rowsType} rows, int count)"
                )
            )
            {
                EmitColumn(writer, plan, field);
            }

            if (field.Adapter is { } adapter)
            {
                EmitStoreAccessor(writer, plan, field, adapter);
            }
        }
    }

    private static string ColumnMethod(FieldPlan field) => "BuildColumn_" + field.Member.Name;

    private static void EmitColumn(SourceWriter writer, EmissionPlan plan, FieldPlan field)
    {
        ColumnTemplate column = BuilderExpression(field) is { } builder
            ? BuilderColumn(field, builder)
            : BufferColumn(field);

        // An adapted member is read through its Store_ accessor, which keeps nulls from the adapter.
        string access = field.Adapter is null
            ? $"row.{field.MemberIdentifier}"
            : $"{StoreMethod(field)}(row, index)";

        writer.Lines(column.Start);
        writer.Line("int index = 0;");
        using (writer.Block("foreach (var row in rows)"))
        {
            writer.Line("if (index >= count) ThrowCollectionChanged();");
            if (!plan.Target.IsValueType)
            {
                writer.Line("if (row is null) ThrowNullRow(index);");
            }

            if (field.IsNullable || !field.Storage.IsValueType)
            {
                using (writer.Block($"if ({access} is {{ }} value)"))
                {
                    writer.Lines(column.AppendValue);
                }

                using (writer.Block("else"))
                {
                    writer.Lines(
                        field.IsNullable
                            ? column.AppendNull
                            : $"ThrowRequiredNull(index, {field.FieldNameLiteral});"
                    );
                }
            }
            else
            {
                writer.Line($"var value = {access};");
                writer.Lines(column.AppendValue);
            }

            writer.Line("index++;");
        }

        writer.Line("if (index != count) ThrowCollectionChanged();");
        writer.Lines(column.Finish);
    }

    private static string StoreMethod(FieldPlan field) => "Store_" + field.Member.Name;

    private static void EmitStoreAccessor(
        SourceWriter writer,
        EmissionPlan plan,
        FieldPlan field,
        AdapterModel adapter
    )
    {
        string storage = field.Storage.FullyQualifiedName;
        string member = $"row.{field.MemberIdentifier}";
        string toStorage = $"{adapter.AdapterType}.ToStorage";
        string body =
            field.IsNullable
                ? $"return {member} is {{ }} domain ? ({storage}?){toStorage}(domain) : null;"
            : field.Member.Type.IsValueType ? $"return {toStorage}({member});"
            : $$"""
                if ({{member}} is { } domain) return {{toStorage}}(domain);
                ThrowRequiredNull(index, {{field.FieldNameLiteral}});
                return default!;
                """;

        writer.Line();
        writer.Line(
            $"// {SourceNames.CommentText(field.Member.FieldName)}: stored through {adapter.AdapterType}"
        );
        using (
            writer.Block(
                $"private static {storage}{(field.IsNullable ? "?" : "")} {StoreMethod(field)}({plan.ModelType} row, int index)"
            )
        )
        {
            writer.Lines(body);
        }
    }

    /// <summary>The statements of a column method that depend on how the column is stored.</summary>
    private sealed record ColumnTemplate(
        string Start,
        string AppendValue,
        string AppendNull,
        string Finish
    );

    /// <summary>
    /// The Apache.Arrow builder for variable-width and decimal columns, which own their offset and
    /// encoding rules; null for the fixed-width columns written straight into buffers.
    /// </summary>
    private static string? BuilderExpression(FieldPlan field) =>
        field.Leaf.Conversion switch
        {
            ConversionStrategy.Utf8 or ConversionStrategy.Binary =>
                $"new {ArrowTypes.ArrayClass(field.Leaf)}.Builder()",
            ConversionStrategy.Decimal128 =>
                $"new {ArrowTypes.ArrayClass(field.Leaf)}.Builder(({ArrowTypes.Types}.Decimal128Type)Schema.FieldsList[{field.Ordinal}].DataType)",
            _ => null,
        };

    /// <summary>Reserving the row count keeps the builder from growing its offsets.</summary>
    private static ColumnTemplate BuilderColumn(FieldPlan field, string builder)
    {
        string expected = SourceNames.StringLiteral(ArrowTypes.Describe(field.Leaf));
        return new(
            Start: $"var builder = {builder};\nbuilder.Reserve(count);",
            AppendValue: field.Leaf.Conversion switch
            {
                ConversionStrategy.Binary =>
                    "builder.Append((global::System.ReadOnlySpan<byte>)value);",
                // Apache.Arrow refuses a decimal that does not fit rather than rounding it; this
                // adds the row and field to that refusal instead of letting a bare
                // OverflowException escape.
                ConversionStrategy.Decimal128 => $$"""
                try
                {
                    builder.Append(value);
                }
                catch (global::System.OverflowException exception)
                {
                    ThrowDoesNotFit(index, {{field.FieldNameLiteral}}, {{expected}}, exception);
                }
                """,
                _ => "builder.Append(value);",
            },
            AppendNull: "builder.AppendNull();",
            Finish: "return builder.Build();"
        );
    }

    /// <summary>
    /// Fixed-width columns (numbers, temporal values, booleans, GUIDs): values and validity go
    /// straight into Arrow buffers, and the array is assembled from them.
    /// </summary>
    private static ColumnTemplate BufferColumn(FieldPlan field)
    {
        string storage = field.Leaf.StorageType;
        const string empty = $"{Arrow}.ArrowBuffer.Empty";
        (string values, string appendValue, string appendDefault) = field.Leaf.Conversion switch
        {
            ConversionStrategy.Boolean => (
                "BitmapBuilder(count)",
                "values.Append(value);",
                "values.Append(false);"
            ),
            ConversionStrategy.GuidBigEndian => (
                "Builder<byte>(checked(count * 16))",
                "AppendGuidBigEndian(values, value);",
                "values.Append(GuidZeroBytes);"
            ),
            _ => (
                $"Builder<{storage}>(count)",
                $"values.Append({StorageExpression(field)});",
                $"values.Append(default({storage}));"
            ),
        };

        string start = $"var values = new {Arrow}.ArrowBuffer.{values};";
        return field.IsNullable
            ? new(
                Start: $"""
                {start}
                var validity = new {Arrow}.ArrowBuffer.BitmapBuilder(count);
                int nulls = 0;
                """,
                AppendValue: $"{appendValue}\nvalidity.Append(true);",
                AppendNull: $"{appendDefault}\nvalidity.Append(false);\nnulls++;",
                Finish(field, "nulls", $"nulls == 0 ? {empty} : validity.Build()")
            )
            : new(start, appendValue, AppendNull: "", Finish(field, "0", empty));
    }

    private static string Finish(FieldPlan field, string nullCount, string validity) =>
        $$"""
            var data = new {{Arrow}}.ArrayData(Schema.FieldsList[{{field.Ordinal}}].DataType, count, {{nullCount}}, 0, new[] { {{validity}}, values.Build() });
            return {{Arrow}}.ArrowArrayFactory.BuildArray(data);
            """;

    /// <summary>The CLR <c>value</c> as the primitive its Arrow buffer stores.</summary>
    private static string StorageExpression(FieldPlan field) =>
        field.Leaf.Conversion switch
        {
            ConversionStrategy.Direct => "value",
            ConversionStrategy.EnumUnderlying => $"({field.Leaf.StorageType})value",
            ConversionStrategy.DateOnlyDays => "value.DayNumber - UnixEpochDayNumber",
            ConversionStrategy.TimeOnlyMicroseconds or ConversionStrategy.TimeSpanMicroseconds =>
                "value.Ticks / 10L",
            ConversionStrategy.DateTimeWallClockMicroseconds =>
                "value.Ticks / 10L - UnixEpochMicroseconds",
            ConversionStrategy.DateTimeOffsetUtcMicroseconds =>
                "value.UtcTicks / 10L - UnixEpochMicroseconds",
            _ => throw new System.ArgumentOutOfRangeException(nameof(field)),
        };
}
