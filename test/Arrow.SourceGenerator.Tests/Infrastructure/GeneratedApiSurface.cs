using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Arrow.SourceGenerator.Tests.Infrastructure;

/// <summary>
/// Renders the externally reachable API of one generated source file as a signature-only
/// baseline (<c>.api.txt</c>) and a compact shape summary (<c>.api.shape.txt</c>).
/// </summary>
/// <remarks>
/// <para>The golden <c>.g.cs</c> holds the full emitted body, so a new public overload and a
/// retuned loop produce diffs of the same visual shape. The generated surface also lives in no
/// shipped assembly, so no API-diff tool can see it. The baseline makes it reviewable on its own
/// (docs/00-DESIGN-GOALS.md section 29).</para>
/// <para>The grammar follows <c>PublicAPI.Shipped.txt</c>: one member per line, each line carrying
/// its fully qualified container; <c>-&gt;</c> introduces the type; property accessors get one line
/// each; API-relevant modifiers are rendered in a fixed order. <c>global::</c> is stripped. Lines
/// are ordinal-sorted and de-duplicated, so the output is byte-identical across machines.</para>
/// <para>Derived from syntax, not symbols: the output is produced before it is compiled against a
/// consumer, and a syntax walk cannot disagree with the text the reviewer reads.</para>
/// </remarks>
internal static class GeneratedApiSurface
{
    public const string NullableHeader = "#nullable enable";
    public const string ShapeHeader = "# generated API shape summary";

    private static readonly string[] ApiModifiers =
    [
        "const",
        "static",
        "readonly",
        "required",
        "abstract",
        "virtual",
        "override",
        "sealed",
    ];

    /// <summary>Renders the signature-only baseline.</summary>
    public static string CreateBaseline(string emittedSource)
    {
        Surface surface = Walk(emittedSource);
        var builder = new StringBuilder();
        builder.Append(NullableHeader).Append('\n');
        foreach (string line in surface.Lines)
        {
            builder.Append(line).Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>
    /// Renders the shape summary: externally visible types, members (every baseline line that is
    /// not a type) and parameter slots across callable members. These are the API budget numbers.
    /// </summary>
    public static string CreateShapeSummary(string emittedSource)
    {
        Surface surface = Walk(emittedSource);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{ShapeHeader}\nTYPES={surface.Types} MEMBERS={surface.Lines.Count - surface.Types} PARAMETERS={surface.Parameters}\n"
        );
    }

    /// <summary>The rendered baseline lines, without the header, for budget assertions.</summary>
    public static IReadOnlyList<string> Lines(string emittedSource) => Walk(emittedSource).Lines;

    private static Surface Walk(string emittedSource)
    {
        CompilationUnitSyntax root = CSharpSyntaxTree
            .ParseText(emittedSource)
            .GetCompilationUnitRoot();
        var walker = new Walker();
        walker.Visit(root.Members, container: "");

        var lines = walker.Lines.Distinct(StringComparer.Ordinal).ToList();
        lines.Sort(StringComparer.Ordinal);
        return new Surface(lines, walker.TypeNames.Count, walker.Parameters);
    }

    private sealed record Surface(IReadOnlyList<string> Lines, int Types, int Parameters);

    private sealed class Walker
    {
        public List<string> Lines { get; } = [];
        public HashSet<string> TypeNames { get; } = new(StringComparer.Ordinal);
        public int Parameters { get; private set; }

        /// <param name="members">The members of a file, namespace or type.</param>
        /// <param name="container">Their qualified container with a trailing dot, or empty.</param>
        public void Visit(SyntaxList<MemberDeclarationSyntax> members, string container)
        {
            foreach (MemberDeclarationSyntax member in members)
            {
                if (member is BaseNamespaceDeclarationSyntax ns)
                {
                    Visit(ns.Members, $"{container}{ns.Name}.");
                }
                else if (member is TypeDeclarationSyntax type && IsReopenedContainer(type))
                {
                    Visit(type.Members, $"{container}{type.Identifier.Text}.");
                }
                else if (IsVisible(member.Modifiers))
                {
                    VisitVisible(member, Modifiers(member.Modifiers), container);
                }
            }
        }

        private void VisitVisible(
            MemberDeclarationSyntax member,
            string modifiers,
            string container
        )
        {
            switch (member)
            {
                // Interface members and positional parameters are public without saying so.
                case TypeDeclarationSyntax { ParameterList: null } type
                    when type is not InterfaceDeclarationSyntax:
                    string typeName = container + type.Identifier.Text + type.TypeParameterList;
                    TypeNames.Add(typeName);
                    Lines.Add(modifiers + typeName);
                    Visit(type.Members, typeName + ".");
                    break;

                case MethodDeclarationSyntax method:
                    Lines.Add(
                        $"{modifiers}{container}{method.Identifier.Text}{method.TypeParameterList}({Parameters_(method.ParameterList)}) -> {Type(method.ReturnType)}"
                    );
                    break;

                case ConstructorDeclarationSyntax ctor:
                    Lines.Add(
                        $"{container}{ctor.Identifier.Text}({Parameters_(ctor.ParameterList)}) -> void"
                    );
                    break;

                case PropertyDeclarationSyntax property:
                    string name = modifiers + container + property.Identifier.Text;
                    if (property.AccessorList is null)
                    {
                        Lines.Add($"{name}.get -> {Type(property.Type)}");
                        break;
                    }

                    foreach (AccessorDeclarationSyntax accessor in property.AccessorList.Accessors)
                    {
                        if (!IsHidden(accessor.Modifiers))
                        {
                            string keyword = accessor.Keyword.Text;
                            string result = keyword == "get" ? Type(property.Type) : "void";
                            Lines.Add($"{name}.{keyword} -> {result}");
                        }
                    }

                    break;

                default:
                    // The generator emits none of the other kinds. One that appears must fail here
                    // rather than go unrecorded.
                    throw new NotSupportedException(
                        $"No baseline form for {member.Kind()}: {member}"
                    );
            }
        }

        private string Parameters_(ParameterListSyntax parameters)
        {
            Parameters += parameters.Parameters.Count;
            return string.Join(", ", parameters.Parameters.Select(Parameter));
        }
    }

    private static string Parameter(ParameterSyntax parameter)
    {
        var builder = new StringBuilder();
        foreach (SyntaxToken modifier in parameter.Modifiers)
        {
            builder.Append(modifier.Text).Append(' ');
        }

        if (parameter.Type is not null)
        {
            builder.Append(Type(parameter.Type)).Append(' ');
        }

        builder.Append(parameter.Identifier.Text);
        if (parameter.Default is not null)
        {
            builder.Append(" = ").Append(parameter.Default.Value);
        }

        return builder.ToString();
    }

    private static string Type(TypeSyntax type) =>
        type.WithoutTrivia().ToString().Replace("global::", "", StringComparison.Ordinal);

    private static string Modifiers(SyntaxTokenList modifiers)
    {
        var builder = new StringBuilder();
        foreach (string modifier in ApiModifiers)
        {
            if (modifiers.Any(token => token.Text == modifier))
            {
                builder.Append(modifier).Append(' ');
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// Whether a declaration is reachable from outside its assembly: it needs <c>public</c> or
    /// <c>protected</c> (a type with no modifier is internal, a member private).
    /// </summary>
    private static bool IsVisible(SyntaxTokenList modifiers) =>
        modifiers.Any(SyntaxKind.PublicKeyword)
        || (
            modifiers.Any(SyntaxKind.ProtectedKeyword) && !modifiers.Any(SyntaxKind.PrivateKeyword)
        );

    /// <summary>
    /// A <c>partial</c> declaration with no accessibility: a containing type the generator
    /// re-opened. The user's own part declares it, so only its members are generated API.
    /// </summary>
    private static bool IsReopenedContainer(TypeDeclarationSyntax type) =>
        type.Modifiers is [{ RawKind: (int)SyntaxKind.PartialKeyword }];

    private static bool IsHidden(SyntaxTokenList modifiers) =>
        modifiers.Any(SyntaxKind.PrivateKeyword)
        || (
            modifiers.Any(SyntaxKind.InternalKeyword) && !modifiers.Any(SyntaxKind.ProtectedKeyword)
        );
}
