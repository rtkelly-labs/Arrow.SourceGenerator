using Arrow.SourceGenerator.Planning;

namespace Arrow.SourceGenerator.Emit;

/// <summary>
/// The C# spelling of Apache.Arrow API for each planned kind. Emitters ask this table; none spells
/// an Arrow type name itself, so one row changes every emitter consistently.
/// </summary>
internal static class ArrowTypes
{
    public const string Arrow = "global::Apache.Arrow";
    public const string Types = "global::Apache.Arrow.Types";

    /// <summary>
    /// The name Apache.Arrow builds its type and array class names from: <c>Int64</c> for
    /// <c>Int64Type</c> and <c>Int64Array</c>. The logical kinds use the same names except here.
    /// </summary>
    public static string BaseName(ArrowLeafPlan leaf) =>
        leaf.Kind switch
        {
            ArrowLogicalKind.Utf8 => "String",
            ArrowLogicalKind.Time64Microsecond => "Time64",
            ArrowLogicalKind.TimestampMicrosecond or ArrowLogicalKind.TimestampMicrosecondUtc =>
                "Timestamp",
            ArrowLogicalKind.DurationMicrosecond => "Duration",
            ArrowLogicalKind.FixedSizeBinary16 => "FixedSizeBinary",
            _ => leaf.Kind.ToString(),
        };

    /// <summary>An expression producing the field's <c>IArrowType</c>.</summary>
    public static string TypeExpression(ArrowLeafPlan leaf) =>
        leaf.Kind switch
        {
            ArrowLogicalKind.Decimal128 =>
                $"new {Types}.Decimal128Type({leaf.Precision}, {leaf.Scale})",
            ArrowLogicalKind.Time64Microsecond =>
                $"new {Types}.Time64Type({Types}.TimeUnit.Microsecond)",
            ArrowLogicalKind.TimestampMicrosecond =>
                $"new {Types}.TimestampType({Types}.TimeUnit.Microsecond, (string?)null)",
            ArrowLogicalKind.TimestampMicrosecondUtc =>
                $"new {Types}.TimestampType({Types}.TimeUnit.Microsecond, \"UTC\")",
            ArrowLogicalKind.DurationMicrosecond => $"{Types}.DurationType.Microsecond",
            ArrowLogicalKind.FixedSizeBinary16 => $"new {Types}.FixedSizeBinaryType(16)",
            _ => $"{Types}.{BaseName(leaf)}Type.Default",
        };

    /// <summary>The concrete Apache.Arrow array class holding the field's values.</summary>
    public static string ArrayClass(ArrowLeafPlan leaf) =>
        leaf.Kind == ArrowLogicalKind.FixedSizeBinary16
            ? $"{Arrow}.Arrays.FixedSizeBinaryArray"
            : $"{Arrow}.{BaseName(leaf)}Array";

    /// <summary>
    /// The field's validated column, given <c>batch</c> and the <c>ordinals</c> that the generated
    /// <c>ResolveColumns</c> returned for it.
    /// </summary>
    public static string ResolvedColumn(FieldPlan field) =>
        $"({ArrayClass(field.Leaf)})batch.Column(ordinals[{field.Ordinal}])";

    /// <summary>Human-readable Arrow type for messages, e.g. <c>Decimal128(38, 18)</c>.</summary>
    public static string Describe(ArrowLeafPlan leaf) =>
        leaf.Kind switch
        {
            ArrowLogicalKind.Decimal128 => $"Decimal128({leaf.Precision}, {leaf.Scale})",
            ArrowLogicalKind.Time64Microsecond => "Time64(Microsecond)",
            ArrowLogicalKind.TimestampMicrosecond => "Timestamp(Microsecond, no timezone)",
            ArrowLogicalKind.TimestampMicrosecondUtc => "Timestamp(Microsecond, with timezone)",
            ArrowLogicalKind.DurationMicrosecond => "Duration(Microsecond)",
            ArrowLogicalKind.FixedSizeBinary16 => "FixedSizeBinary(16)",
            _ => leaf.Kind.ToString(),
        };
}
