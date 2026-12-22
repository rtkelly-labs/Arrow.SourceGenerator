using System.Collections.Generic;
using System.Linq;
using Arrow.SourceGenerator.Diagnostics;
using Arrow.SourceGenerator.Emit;
using Arrow.SourceGenerator.Model;
using Arrow.SourceGenerator.Parsing;

namespace Arrow.SourceGenerator.Planning;

/// <summary>
/// Resolves a parsed model into its one <see cref="EmissionPlan"/>. Every member either gets a
/// complete Arrow plan or a diagnostic; a model with any unplannable member emits nothing, because
/// a partial mapping would only surface its gap at runtime.
/// </summary>
internal static class EmissionPlanner
{
    public static PlanResult Plan(ParseResult parse, bool arrowReferenced)
    {
        TargetModel model = parse.Model!;
        var diagnostics = new List<DiagnosticInfo>();

        if (!arrowReferenced)
        {
            diagnostics.Report(
                DiagnosticDescriptors.ApacheArrowNotReferenced,
                parse.TargetLocation,
                model.Name
            );
            return new PlanResult(null, diagnostics.ToEquatableArray());
        }

        var fields = new List<FieldPlan>(model.Members.Count);
        foreach (MemberModel member in model.Members)
        {
            LocationInfo? site = parse.Sites.First(s => s.MemberName == member.Name).Location;
            if (TypedViewEmitter.IsReserved(member.Name, model))
            {
                diagnostics.Report(
                    DiagnosticDescriptors.ReservedMemberName,
                    site,
                    member.Name,
                    model.Name,
                    model.ViewName
                );
            }
            else if (
                DecimalProblem(member, member.Type, out int precision, out int scale) is { } problem
            )
            {
                diagnostics.Report(
                    DiagnosticDescriptors.InvalidDecimal,
                    site,
                    member.Name,
                    model.Name,
                    problem
                );
            }
            else if (ArrowMappingTable.TryMap(member.Type, precision, scale) is { } leaf)
            {
                fields.Add(new FieldPlan(fields.Count, member, leaf));
            }
            else
            {
                diagnostics.Report(
                    DiagnosticDescriptors.UnsupportedMemberType,
                    site,
                    member.Name,
                    model.Name,
                    member.Type.FullyQualifiedName.Replace("global::", "")
                );
            }
        }

        EmissionPlan? plan = diagnostics.Any(d => d.IsError)
            ? null
            : new EmissionPlan(model, fields.ToEquatableArray());
        return new PlanResult(plan, diagnostics.ToEquatableArray());
    }

    /// <summary>
    /// Resolves a decimal's precision and scale, or returns what is wrong with the member's
    /// <c>[ArrowDecimal]</c>.
    /// </summary>
    private static string? DecimalProblem(
        MemberModel member,
        TypeRef storage,
        out int precision,
        out int scale
    )
    {
        MemberAnnotations annotations = member.Annotations;
        precision = annotations.DecimalPrecision ?? ArrowMappingTable.DefaultDecimalPrecision;
        scale = annotations.DecimalScale ?? ArrowMappingTable.DefaultDecimalScale;
        return !annotations.HasDecimal ? null
            : storage.Kind != ClrTypeKind.Decimal ? "[ArrowDecimal] applies only to decimal members"
            : precision is < 1 or > ArrowMappingTable.MaxDecimal128Precision
                ? $"precision {precision} is outside 1..{ArrowMappingTable.MaxDecimal128Precision}"
            : scale < 0 || scale > precision
                ? $"scale {scale} is outside 0..{precision} (the precision)"
            : scale > ArrowMappingTable.MaxClrDecimalScale
                ? $"scale {scale} exceeds {ArrowMappingTable.MaxClrDecimalScale}, the largest scale System.Decimal can represent"
            : null;
    }
}
