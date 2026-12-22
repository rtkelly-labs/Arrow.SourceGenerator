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
    public static PlanResult Plan(ParseResult parse, bool arrowReferenced, AdapterRegistry registry)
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
                continue;
            }

            List<AdapterRegistration> registered = RegisteredAdapters(member, registry);
            if (registered.Count > 1)
            {
                diagnostics.Report(
                    DiagnosticDescriptors.AmbiguousAdapter,
                    site,
                    member.Name,
                    model.Name,
                    Display(member.Type.FullyQualifiedName),
                    string.Join(
                        ", ",
                        registered.Select(r => $"'{Display(r.Adapter.AdapterType)}' ({r.Source})")
                    )
                );
                continue;
            }

            AdapterModel? adapter =
                member.Annotations.ExplicitAdapter ?? registered.FirstOrDefault()?.Adapter;
            TypeRef storage = adapter?.Surrogate ?? member.Type;
            if (DecimalProblem(member, storage, out int precision, out int scale) is { } problem)
            {
                diagnostics.Report(
                    DiagnosticDescriptors.InvalidDecimal,
                    site,
                    member.Name,
                    model.Name,
                    problem
                );
            }
            else if (ArrowMappingTable.TryMap(storage, precision, scale) is { } leaf)
            {
                fields.Add(new FieldPlan(fields.Count, member, leaf, adapter));
            }
            else if (adapter is not null)
            {
                diagnostics.Report(
                    DiagnosticDescriptors.UnsupportedSurrogate,
                    site,
                    Display(adapter.AdapterType),
                    member.Name,
                    Display(storage.FullyQualifiedName)
                );
            }
            else
            {
                diagnostics.Report(
                    DiagnosticDescriptors.UnsupportedMemberType,
                    site,
                    member.Name,
                    model.Name,
                    Display(member.Type.FullyQualifiedName)
                );
            }
        }

        EmissionPlan? plan = diagnostics.Any(d => d.IsError)
            ? null
            : new EmissionPlan(model, fields.ToEquatableArray());
        return new PlanResult(plan, diagnostics.ToEquatableArray());
    }

    /// <summary>
    /// The registrations that decide a member with no <c>[ArrowAdapter]</c> and no built-in mapping
    /// (docs/04-ADAPTERS.md): those in the compiling assembly, else those in referenced assemblies.
    /// More than one at the deciding tier is ambiguous, never resolved by order.
    /// </summary>
    private static List<AdapterRegistration> RegisteredAdapters(
        MemberModel member,
        AdapterRegistry registry
    )
    {
        if (
            member.Annotations.ExplicitAdapter is not null
            || ArrowMappingTable.HasBuiltIn(member.Type)
        )
        {
            return [];
        }

        var matches = registry
            .Registrations.Where(r =>
                r.Adapter.Domain.FullyQualifiedName == member.Type.FullyQualifiedName
            )
            .ToList();
        return matches.FindAll(r => r.Tier == matches.Min(m => m.Tier));
    }

    private static string Display(string fullyQualified) => fullyQualified.Replace("global::", "");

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
