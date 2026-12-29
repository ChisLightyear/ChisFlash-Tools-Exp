using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using System.Text;

namespace ChisFlash.SourceBridge;

// 兼容仍与 WinForms 放在同一分部类中的事务。只编译清单里的完整成员，
// 禁止以文本替换方式改写命令、分支、超时或事务顺序。
[Generator]
public sealed class WorkflowGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var inputs = context.AdditionalTextsProvider.Collect();
        context.RegisterSourceOutput(inputs, (output, files) =>
        {
            var manifest = files.Single(f => Path.GetFileName(f.Path) == "WorkflowMembers.txt");
            var names = new HashSet<string>();
            string owner = "";
            foreach (var line in manifest.GetText(output.CancellationToken)!.Lines)
            {
                string text = line.ToString().Trim();
                if (text.StartsWith("[") && text.EndsWith("]")) owner = text.Trim('[', ']');
                else if (text.Length > 0 && !text.StartsWith("#")) names.Add(owner + ":" + text);
            }
            var included = new HashSet<string>();
            foreach (var file in files.Where(f => f.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)))
            {
                string name = Path.GetFileName(file.Path);
                var source = file.GetText(output.CancellationToken)!;
                var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview));
                var root = tree.GetCompilationUnitRoot(output.CancellationToken);
                if (name.StartsWith("Form1", StringComparison.Ordinal))
                {
                    var members = root.DescendantNodes().OfType<ClassDeclarationSyntax>()
                        .Where(type => type.Identifier.ValueText == "Form1")
                        .SelectMany(type => type.Members)
                        .Where(member => names.Contains(name + ":" + Name(member))).ToArray();
                    if (members.Length == 0) continue;
                    var body = new StringBuilder("#nullable enable\n");
                    foreach (var directive in root.Usings.Where(PortableUsing))
                        body.AppendLine(directive.ToString());
                    body.AppendLine("namespace ChisFlashWaterClient;\ninternal sealed partial class Form1\n{");
                    foreach (var member in members)
                    {
                        included.Add(name + ":" + Name(member));
                        int line = member.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                        body.AppendLine($"#line {line} \"{name}\"").AppendLine(member.ToString());
                    }
                    body.AppendLine("}");
                    output.AddSource(name, SourceText.From(body.ToString(), Encoding.UTF8));
                }
                else
                {
                    var scope = root.Members.OfType<FileScopedNamespaceDeclarationSyntax>().Single().Name;
                    output.AddSource(scope + "." + name, PortableRenderer(root));
                }
            }
            names.ExceptWith(included);
            if (names.Count != 0)
                output.ReportDiagnostic(Diagnostic.Create(Missing, Location.None, string.Join(", ", names)));
        });
    }

    private static readonly DiagnosticDescriptor Missing = new("CHIS001", "Missing shared member",
        "Shared workflow member was renamed or removed: {0}", "ChisFlash", DiagnosticSeverity.Error, true);

    private static bool PortableUsing(UsingDirectiveSyntax directive)
    {
        string name = directive.Name?.ToString() ?? "";
        return !name.StartsWith("System.Drawing", StringComparison.Ordinal) &&
               !name.StartsWith("System.Windows.Forms", StringComparison.Ordinal);
    }

    private static string Name(MemberDeclarationSyntax member) => member switch
    {
        MethodDeclarationSyntax method => method.Identifier.ValueText,
        BaseTypeDeclarationSyntax type => type.Identifier.ValueText,
        PropertyDeclarationSyntax property => property.Identifier.ValueText,
        FieldDeclarationSyntax field => field.Declaration.Variables.First().Identifier.ValueText,
        _ => "",
    };

    // 保留合卡器的调色板、字模布局、目录生成算法，仅替换依赖 GDI 的绘制入口。
    private static string PortableRenderer(CompilationUnitSyntax root)
    {
        var type = root.DescendantNodes().OfType<ClassDeclarationSyntax>().Single(t =>
            t.Identifier.ValueText is "GbcFontService" or "FcTitleRenderer" or "GbaMenuCoverPackBuilder");
        var members = type.Members.Where(m => Name(m) is not (
            "GetGlyphIndicesW" or "SelectObject" or "DeleteObject" or "CacheOutlineGlyphs" or "Preview" or
            "BuiltInFontsRelativeDirectory" or "ExternalFontBaseDirectory" or "GetBuiltInFontsDirectory" or "EnumerateBuiltInFontDirectories" or
            "RenderTextGlyph" or "RenderTtfGlyph" or "RenderGdiAsciiGlyph" or
            "BuildGlyphCacheDetailed" or "FitCover"));
        var partial = type.AddModifiers(SyntaxFactory.Token(SyntaxKind.PartialKeyword).WithTrailingTrivia(SyntaxFactory.Space))
            .WithMembers(SyntaxFactory.List(members));
        var adapted = root.ReplaceNode(type, partial).WithUsings(SyntaxFactory.List(root.Usings.Where(PortableUsing)));
        return "#nullable enable\n" + adapted.ToFullString();
    }
}
