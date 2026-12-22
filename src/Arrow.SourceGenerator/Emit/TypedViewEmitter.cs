using Arrow.SourceGenerator.Model;
using Arrow.SourceGenerator.Planning;

namespace Arrow.SourceGenerator.Emit;

/// <summary>
/// Emits <c>{Type}Arrow.View(batch)</c> and the <c>{Type}ArrowView</c> it returns: a strongly
/// typed, validated window onto an existing <c>RecordBatch</c>.
/// </summary>
/// <remarks>
/// View-only zero-copy (docs/03-OWNERSHIP.md): creating a view runs the same validation as the
/// reader, once, then exposes each field's Apache.Arrow array under the member's name. Nothing is
/// copied and nothing is owned; the arrays are the batch's own. The constructor is internal, so a
/// view can only be obtained through validation.
/// </remarks>
internal static class TypedViewEmitter
{
    private const string Arrow = ArrowTypes.Arrow;

    /// <summary>
    /// Whether a model member cannot be exposed on the view under its own name: the view has a
    /// member of that name that is not a field, or is itself called that.
    /// </summary>
    public static bool IsReserved(string memberName, TargetModel target) =>
        memberName is "Batch" or "Length" || memberName == target.ViewName;

    /// <summary>The factory on the companion.</summary>
    public static void EmitFactory(SourceWriter writer, EmissionPlan plan)
    {
        string view = SourceNames.Identifier(plan.Target.ViewName);
        writer.Lines(
            $$"""
            /// <summary>
            /// Validates <paramref name="batch"/> against {{plan.ModelCref}}'s <see cref="Schema"/>,
            /// exactly as <see cref="FromRecordBatch"/> does, and returns a typed view over it without
            /// copying. The view is valid for as long as the batch is.
            /// </summary>
            /// <param name="batch">The batch. It is not retained beyond the view, nor disposed.</param>
            /// <exception cref="global::System.IO.InvalidDataException">The batch does not match.</exception>
            public static {{view}} View({{Arrow}}.RecordBatch batch)
            {
                return new {{view}}(batch);
            }
            """
        );
    }

    /// <summary>The view type, a sibling of the companion.</summary>
    public static void EmitViewType(SourceWriter writer, EmissionPlan plan)
    {
        string view = SourceNames.Identifier(plan.Target.ViewName);
        writer.Lines(
            $"""
            /// <summary>
            /// A validated, strongly typed view over a <c>RecordBatch</c> of {plan.ModelCref}:
            /// one Apache.Arrow array per field, resolved once, with no copy. Obtain one from
            /// <see cref="{plan.CompanionType}.View"/>. It does not own the batch.
            /// </summary>
            """
        );
        using (writer.Block($"{plan.Target.Accessibility} sealed partial class {view}"))
        {
            // The only constructor validates: generated code is compiled into the consumer's
            // assembly, so an internal constructor taking arrays would let any code there build a
            // "validated" view over arrays from another batch, or null.
            using (writer.Block($"internal {view}({Arrow}.RecordBatch batch)"))
            {
                writer.Lines(
                    $"""
                    if (batch is null) throw new global::System.ArgumentNullException(nameof(batch));
                    int[] ordinals = {plan.CompanionType}.ResolveColumns(batch);
                    Batch = batch;
                    """
                );
                foreach (FieldPlan field in plan.Fields)
                {
                    // Qualified: a member may be named like one of this constructor's locals.
                    writer.Line(
                        $"this.{field.MemberIdentifier} = {ArrowTypes.ResolvedColumn(field)};"
                    );
                }
            }

            writer.Lines(
                $$"""

                /// <summary>The batch this view reads.</summary>
                public {{Arrow}}.RecordBatch Batch { get; }

                /// <summary>The number of rows.</summary>
                public int Length => Batch.Length;
                """
            );
            foreach (FieldPlan field in plan.Fields)
            {
                string fieldName = SourceNames.XmlText(field.Member.FieldName);
                string type = ArrowTypes.Describe(field.Leaf);
                string nullable = field.IsNullable ? ", nullable" : "";
                writer.Lines(
                    $$"""

                    /// <summary>Arrow field <c>{{fieldName}}</c> ({{type}}{{nullable}}).</summary>
                    public {{ArrowTypes.ArrayClass(field.Leaf)}} {{field.MemberIdentifier}} { get; }
                    """
                );
            }
        }
    }
}
