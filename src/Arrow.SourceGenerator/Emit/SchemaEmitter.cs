using Arrow.SourceGenerator.Planning;

namespace Arrow.SourceGenerator.Emit;

/// <summary>
/// Emits <c>{Type}Arrow.Schema</c>: the generated schema, built once from the same plan every
/// other emitter consumes, usable with zero rows and for schema negotiation.
/// </summary>
internal static class SchemaEmitter
{
    private const string Arrow = ArrowTypes.Arrow;

    public static void Emit(SourceWriter writer, EmissionPlan plan)
    {
        writer.Lines(
            $$"""
            /// <summary>
            /// The Apache Arrow schema of {{plan.ModelCref}}: one field per mapped member,
            /// in field order. Built once and shared; Apache.Arrow schemas are immutable.
            /// </summary>
            public static {{Arrow}}.Schema Schema { get; } = CreateSchema();

            """
        );
        using (writer.Block($"private static {Arrow}.Schema CreateSchema()"))
        {
            using (writer.Block($"var fields = new {Arrow}.Field[]", "};"))
            {
                foreach (FieldPlan field in plan.Fields)
                {
                    string nullable = field.IsNullable ? "true" : "false";
                    writer.Line(
                        $"new {Arrow}.Field({field.FieldNameLiteral}, {ArrowTypes.TypeExpression(field.Leaf)}, nullable: {nullable}),"
                    );
                }
            }

            writer.Line($"return new {Arrow}.Schema(fields, null);");
        }
    }
}
