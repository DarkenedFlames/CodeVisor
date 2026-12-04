using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace CodeVisor.Core.Semantics;

public static class RoslynSemanticValidator
{
    private static ImmutableArray<MetadataReference> DefaultReferences =>
        ClrTypeResolver.MetadataReferences;

    public static IEnumerable<string> GetImportedTypeNames(bool includeStaticTypes = false)
        => ClrTypeResolver.GetImportedTypeNames(includeStaticTypes);

    public static IEnumerable<string> GetGenericTypeNames(IEnumerable<string> elementTypeNames)
        => ClrTypeResolver.GetGenericTypeNames(elementTypeNames);

    public static List<GraphDiagnostic> Validate(
        IEnumerable<(string SourceCode, List<(TextSpan Span, Guid NodeId)> Spans)> files,
        IEnumerable<MetadataReference>? additionalReferences = null)
    {
        var trees = new List<SyntaxTree>();
        var spanLookup = new Dictionary<SyntaxTree, List<(TextSpan Span, Guid NodeId)>>();

        foreach (var (source, spans) in files)
        {
            var tree = CSharpSyntaxTree.ParseText(source);
            trees.Add(tree);
            spanLookup[tree] = spans;
        }

        var references = additionalReferences is null
            ? DefaultReferences
            : DefaultReferences.Concat(additionalReferences);

        var compilation = CSharpCompilation.Create(
            assemblyName: "CodeVisorValidation",
            syntaxTrees: trees,
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );

        var results = new List<GraphDiagnostic>();

        foreach (var diag in compilation.GetDiagnostics())
        {
            if (diag.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Hidden)
                continue;

            Guid? nodeId = null;

            if (diag.Location.SourceTree != null && spanLookup.TryGetValue(diag.Location.SourceTree, out var spans))
            {
                nodeId = spans
                    .Where(s => s.Span.Contains(diag.Location.SourceSpan))
                    .OrderBy(s => s.Span.Length)
                    .Select(s => (Guid?)s.NodeId)
                    .FirstOrDefault();
            }

            var severity = diag.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error
                ? Validation.DiagnosticSeverity.Error
                : Validation.DiagnosticSeverity.Warning;

            results.Add(new GraphDiagnostic(
                nodeId,
                null,
                severity,
                diag.Id,
                diag.GetMessage(),
                Validation.GraphDiagnosticCategory.Compilation,
                Validation.GraphDiagnosticImpact.NonBlocking));
        }

        return results;
    }
}
