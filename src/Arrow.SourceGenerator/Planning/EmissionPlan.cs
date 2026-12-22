using Arrow.SourceGenerator.Emit;
using Arrow.SourceGenerator.Model;

namespace Arrow.SourceGenerator.Planning;

/// <summary>
/// The one immutable plan for a target. Schema, write, read and view emission all consume this
/// same plan, which is what stops them drifting apart (docs/00-DESIGN-GOALS.md section 23).
/// </summary>
internal sealed record EmissionPlan(TargetModel Target, EquatableArray<FieldPlan> Fields)
{
    /// <summary>The model type as written in generated code, <c>global::</c>-qualified.</summary>
    public string ModelType => Target.FullyQualifiedName;

    /// <summary>The companion type, <c>global::</c>-qualified so that no member can shadow it.</summary>
    public string CompanionType => ModelType + "Arrow";

    /// <summary>The model type as a <c>cref</c>.</summary>
    public string ModelCref => $"<see cref=\"{ModelType}\"/>";
}

/// <summary>One Arrow field, fully resolved.</summary>
/// <param name="Ordinal">Position in the schema.</param>
/// <param name="Member">The C# member the field maps.</param>
/// <param name="Leaf">The resolved Arrow type and conversion.</param>
/// <param name="Adapter">
/// The adapter the member is stored through, if any: a direct, statically bound call to
/// <c>ToStorage</c> on write and <c>FromStorage</c> on read.
/// </param>
internal sealed record FieldPlan(
    int Ordinal,
    MemberModel Member,
    ArrowLeafPlan Leaf,
    AdapterModel? Adapter
)
{
    /// <summary>The type the Arrow conversion works on: the adapter's surrogate or the member's own.</summary>
    public TypeRef Storage => Adapter?.Surrogate ?? Member.Type;

    public bool IsNullable => Member.IsNullable;

    /// <summary>The member as written in source (keyword-escaped).</summary>
    public string MemberIdentifier => SourceNames.Identifier(Member.Name);

    /// <summary>The Arrow field name as an escaped C# string literal.</summary>
    public string FieldNameLiteral => SourceNames.StringLiteral(Member.FieldName);
}

/// <summary>What planning produced: the plan when emission can proceed, and diagnostics.</summary>
internal sealed record PlanResult(EmissionPlan? Plan, EquatableArray<DiagnosticInfo> Diagnostics);
