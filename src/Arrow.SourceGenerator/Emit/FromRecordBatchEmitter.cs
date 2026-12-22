using System.Collections.Generic;
using System.Linq;
using Arrow.SourceGenerator.Planning;

namespace Arrow.SourceGenerator.Emit;

/// <summary>
/// Emits <c>FromRecordBatch</c> and <c>FromRecordBatches</c>: strict validation once per batch,
/// then typed access and construction of each row.
/// </summary>
/// <remarks>
/// A batch may come from outside the process (IPC, Flight, files), so nothing about it is trusted
/// (docs/00-DESIGN-GOALS.md section 33). Every assumption the reader makes is checked before any
/// value is read: field presence and uniqueness, the array's actual type and type parameters,
/// agreement between schema and array, column length, nulls in non-nullable fields, and the
/// structural soundness of buffers and offsets. All problems are reported together in one
/// <c>InvalidDataException</c>; nothing is coerced. Values that are individually out of range for
/// their CLR type (a Date32 beyond <c>DateOnly.MaxValue</c>) fail with the row and field named.
/// </remarks>
internal static class FromRecordBatchEmitter
{
    private const string Arrow = ArrowTypes.Arrow;
    private const string Types = ArrowTypes.Types;

    public static void Emit(SourceWriter writer, EmissionPlan plan)
    {
        const string enumerable = "global::System.Collections.Generic.IEnumerable";

        writer.Lines(
            $"""
            /// <summary>
            /// Materialises every row of <paramref name="batch"/> as {plan.ModelCref}.
            /// Fields are matched by name, so extra fields and field order do not matter.
            /// </summary>
            /// <param name="batch">The batch. It is read, never retained or disposed.</param>
            /// <exception cref="global::System.IO.InvalidDataException">The batch does not match
            /// <see cref="Schema"/> (every mismatch is listed), is structurally malformed, or holds a
            /// value outside the range of its CLR type.</exception>
            """
        );
        using (
            writer.Block(
                $"public static {plan.ModelType}[] FromRecordBatch({Arrow}.RecordBatch batch)"
            )
        )
        {
            writer.Line(
                "if (batch is null) throw new global::System.ArgumentNullException(nameof(batch));"
            );
            writer.Line("int[] ordinals = ResolveColumns(batch);");
            foreach (FieldPlan field in plan.Fields)
            {
                writer.Line($"var c{field.Ordinal} = {ArrowTypes.ResolvedColumn(field)};");
                if (HoistsValues(field))
                {
                    writer.Line(
                        $"global::System.ReadOnlySpan<{field.Leaf.StorageType}> v{field.Ordinal} = c{field.Ordinal}.Values;"
                    );
                }
            }

            writer.Lines(
                $$"""
                int length = batch.Length;
                var rows = new {{plan.ModelType}}[length];
                for (int i = 0; i < length; i++)
                {
                    rows[i] = {{Construction(plan)}};
                }
                return rows;
                """
            );
        }

        writer.Lines(
            $$"""

            /// <summary>
            /// Materialises the rows of each batch in turn, lazily. Each batch is validated when it
            /// is reached; batches are read, never retained or disposed.
            /// </summary>
            /// <param name="batches">The batches, enumerated once.</param>
            public static {{enumerable}}<{{plan.ModelType}}> FromRecordBatches({{enumerable}}<{{Arrow}}.RecordBatch> batches)
            {
                if (batches is null) throw new global::System.ArgumentNullException(nameof(batches));
                return FromRecordBatchesIterator(batches);
            }

            private static {{enumerable}}<{{plan.ModelType}}> FromRecordBatchesIterator({{enumerable}}<{{Arrow}}.RecordBatch> batches)
            {
                foreach (var batch in batches)
                {
                    if (batch is null) throw new global::System.ArgumentException("The batch sequence contains a null batch.", nameof(batches));
                    foreach (var row in FromRecordBatch(batch))
                    {
                        yield return row;
                    }
                }
            }

            """
        );
        EmitValidation(writer, plan);
    }

    /// <summary>
    /// Fixed-width columns read through their typed value span, taken once per batch; the span is
    /// already sliced to the array's offset and length and was bounds-validated beforehand.
    /// </summary>
    private static bool HoistsValues(FieldPlan field) =>
        field.Leaf.StorageType.Length > 0 && field.Leaf.Conversion != ConversionStrategy.Boolean;

    private static string Construction(EmissionPlan plan)
    {
        var bound = plan.Target.Construction.ConstructorParameters;
        string arguments = string.Join(
            ", ",
            bound.Select(name => ReadExpression(plan.Fields.Single(f => f.Member.Name == name)))
        );
        string initializers = string.Join(
            ", ",
            plan.Fields.Where(f => !bound.Contains(f.Member.Name, System.StringComparer.Ordinal))
                .Select(f => $"{f.MemberIdentifier} = {ReadExpression(f)}")
        );
        string construct = $"new {plan.ModelType}({arguments})";
        return initializers.Length == 0 ? construct : $"{construct} {{ {initializers} }}";
    }

    /// <summary>The expression reading row <c>i</c> of a field as its CLR member type.</summary>
    private static string ReadExpression(FieldPlan field)
    {
        string c = $"c{field.Ordinal}";
        string v = $"v{field.Ordinal}[i]";
        string name = field.FieldNameLiteral;
        string value = field.Leaf.Conversion switch
        {
            ConversionStrategy.Direct => v,
            ConversionStrategy.EnumUnderlying => $"({field.Storage.FullyQualifiedName}){v}",
            ConversionStrategy.Boolean => $"{c}.GetValue(i).GetValueOrDefault()",
            ConversionStrategy.Utf8 => $"{c}.GetString(i)!",
            ConversionStrategy.Binary => $"{c}.GetBytes(i).ToArray()",
            ConversionStrategy.Decimal128 => $"ReadDecimal({c}, i, {name}, {field.Leaf.Scale})",
            ConversionStrategy.DateOnlyDays => $"ToDateOnly({v}, i, {name})",
            ConversionStrategy.TimeOnlyMicroseconds => $"ToTimeOnly({v}, i, {name})",
            ConversionStrategy.DateTimeWallClockMicroseconds =>
                $"new global::System.DateTime(ToTicks({v}, i, {name}, \"System.DateTime\"), global::System.DateTimeKind.Unspecified)",
            ConversionStrategy.DateTimeOffsetUtcMicroseconds =>
                $"new global::System.DateTimeOffset(ToTicks({v}, i, {name}, \"System.DateTimeOffset\"), global::System.TimeSpan.Zero)",
            ConversionStrategy.TimeSpanMicroseconds => $"ToTimeSpan({v}, i, {name})",
            ConversionStrategy.GuidBigEndian =>
                $"new global::System.Guid({c}.GetBytes(i), bigEndian: true)",
            _ => throw new System.ArgumentOutOfRangeException(nameof(field)),
        };

        if (field.Adapter is { } adapter)
        {
            value = $"{adapter.AdapterType}.FromStorage({value})";
        }

        return !field.IsNullable ? value
            : field.Member.Type.IsValueType
                ? $"{c}.IsNull(i) ? null : ({field.Member.Type.FullyQualifiedName}?){value}"
            : $"{c}.IsNull(i) ? null : {value}";
    }

    private static void EmitValidation(SourceWriter writer, EmissionPlan plan)
    {
        writer.Lines(
            """
            /// <summary>
            /// Checks every assumption the reader makes about <paramref name="batch"/> and returns the
            /// column ordinal of each field. Throws once, listing every problem found.
            /// </summary>
            """
        );
        // Internal, not private: the typed view's constructor validates through it, so no path
        // can build a view over unchecked arrays.
        using (writer.Block($"internal static int[] ResolveColumns({Arrow}.RecordBatch batch)"))
        {
            writer.Line($"var ordinals = new int[{plan.Fields.Count}];");
            writer.Line("global::System.Collections.Generic.List<string>? errors = null;");
            foreach (FieldPlan field in plan.Fields)
            {
                writer.Lines(
                    $$"""

                    // {{SourceNames.CommentText(field.Member.FieldName)}}
                    {
                        int index = FindField(batch, {{field.FieldNameLiteral}}, ref errors);
                        ordinals[{{field.Ordinal}}] = index;
                        if (index >= 0)
                        {
                            {{Arrow}}.IArrowArray column = batch.Column(index);
                            string? problem = {{string.Join(
                        "\n            ?? ",
                        Checks(field)
                    )}};
                            if (problem is not null) AddError(ref errors, {{field.FieldNameLiteral}}, problem);
                        }
                    }
                    """
                );
            }

            writer.Lines(
                $$"""

                if (errors is not null)
                {
                    throw new global::System.IO.InvalidDataException("The RecordBatch does not match the generated Arrow schema of " + {{SourceNames.StringLiteral(
                    plan.Target.Name
                )}} + ": " + string.Join("; ", errors) + ".");
                }
                return ordinals;
                """
            );
        }
    }

    /// <summary>
    /// The checks of one column, in order. Each is an expression that is null when the column
    /// passes, and is evaluated only when every check before it passed.
    /// </summary>
    private static IEnumerable<string> Checks(FieldPlan field)
    {
        string expected = SourceNames.StringLiteral(ArrowTypes.Describe(field.Leaf));
        yield return $"CheckColumnShape(batch, index, column, {Types}.ArrowTypeId.{TypeId(field.Leaf)}, {expected})";
        if (ParameterMismatch(field.Leaf) is { } mismatch)
        {
            yield return $"CheckTypeParameters(batch, index, column, static type => {mismatch})";
        }

        yield return field.Leaf.Conversion switch
        {
            ConversionStrategy.Utf8 or ConversionStrategy.Binary =>
                $"CheckOffsets(({Arrow}.BinaryArray)column)",
            ConversionStrategy.Boolean => "CheckFixedWidth(column, 0)",
            ConversionStrategy.Decimal128 or ConversionStrategy.GuidBigEndian =>
                "CheckFixedWidth(column, 16)",
            _ => $"CheckFixedWidth(column, sizeof({field.Leaf.StorageType}))",
        };
        if (!field.IsNullable)
        {
            yield return "(column.NullCount > 0 ? \"is non-nullable but holds \" + column.NullCount + \" null value(s)\" : null)";
        }
    }

    // Apache.Arrow spells this one member differently from its type and array classes.
    private static string TypeId(ArrowLeafPlan leaf) =>
        leaf.Kind == ArrowLogicalKind.FixedSizeBinary16
            ? "FixedSizedBinary"
            : ArrowTypes.BaseName(leaf);

    /// <summary>
    /// For a parameterised type, an expression over <c>type</c> describing how its parameters
    /// differ from the mapped ones, or null when they agree.
    /// </summary>
    private static string? ParameterMismatch(ArrowLeafPlan leaf)
    {
        string typeClass = $"{Types}.{ArrowTypes.BaseName(leaf)}Type";
        string unit =
            $"type is {typeClass} t && t.Unit != {Types}.TimeUnit.Microsecond ? \"expected unit Microsecond, found \" + t.Unit : ";
        return leaf.Kind switch
        {
            ArrowLogicalKind.Decimal128 =>
                $"type is {typeClass} d && (d.Precision != {leaf.Precision} || d.Scale != {leaf.Scale}) ? \"expected {ArrowTypes.Describe(leaf)}, found Decimal128(\" + d.Precision + \", \" + d.Scale + \")\" : null",
            ArrowLogicalKind.Time64Microsecond or ArrowLogicalKind.DurationMicrosecond =>
                $"{unit}null",
            ArrowLogicalKind.TimestampMicrosecond =>
                $"{unit}type is {typeClass} z && !string.IsNullOrEmpty(z.Timezone) ? \"expected a wall-clock timestamp with no timezone, found timezone '\" + z.Timezone + \"'; map an instant to DateTimeOffset\" : null",
            ArrowLogicalKind.TimestampMicrosecondUtc =>
                $"{unit}type is {typeClass} z && string.IsNullOrEmpty(z.Timezone) ? \"expected an instant (a timestamp with a timezone), found a wall-clock timestamp; map it to DateTime\" : null",
            ArrowLogicalKind.FixedSizeBinary16 =>
                $"type is {typeClass} f && f.ByteWidth != 16 ? \"expected FixedSizeBinary(16), found FixedSizeBinary(\" + f.ByteWidth + \")\" : null",
            _ => null,
        };
    }
}
