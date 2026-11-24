using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace CodeVisor.Core.Semantics;

public static class RoslynSemanticValidator
{
    private static readonly Lazy<ImmutableArray<MetadataReference>> DefaultReferences =
        new(LoadTrustedPlatformAssemblies);
    private static readonly Lazy<CSharpCompilation> TypeCatalogCompilation =
        new(() => CSharpCompilation.Create(
            assemblyName: "CodeVisorTypeCatalog",
            references: DefaultReferences.Value));

    public static IEnumerable<string> GetImportedTypeNames()
    {
        HashSet<string> accessibleNames = new[] { "System", "System.Collections.Generic", "System.Linq" }
            .SelectMany(GetNamespaceTypes)
            .ToHashSet(StringComparer.Ordinal);
        string[] commonTypes =
        [
            "DateOnly", "DateTime", "DateTimeOffset", "Exception", "Guid",
            "Random", "TimeSpan", "Uri"
        ];

        return commonTypes
            .Where(accessibleNames.Contains)
            .OrderBy(name => name, StringComparer.Ordinal);
    }

    public static IEnumerable<string> GetGenericTypeNames(IEnumerable<string> elementTypeNames)
    {
        INamespaceSymbol? genericNamespace = FindNamespace("System.Collections.Generic");
        if (genericNamespace is null)
            return [];

        string[] genericNames = ["List"];
        string[] availableGenericNames = genericNamespace.GetTypeMembers()
            .Where(type => type.DeclaredAccessibility == Microsoft.CodeAnalysis.Accessibility.Public &&
                           type.Arity == 1 &&
                           genericNames.Contains(type.Name, StringComparer.Ordinal))
            .Select(type => type.Name)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return elementTypeNames
            .Where(name => !string.IsNullOrWhiteSpace(name) && !name.Contains('<'))
            .SelectMany(elementType => availableGenericNames.Select(name => $"{name}<{elementType}>"));
    }

    private static IEnumerable<string> GetNamespaceTypes(string namespaceName)
    {
        INamespaceSymbol? targetNamespace = FindNamespace(namespaceName);
        if (targetNamespace is null)
            return [];

        return targetNamespace.GetTypeMembers()
            .Where(type => type.DeclaredAccessibility == Microsoft.CodeAnalysis.Accessibility.Public &&
                           type.Arity == 0 &&
                           !type.IsStatic &&
                           type.TypeKind is TypeKind.Class or TypeKind.Struct or TypeKind.Interface or TypeKind.Enum)
            .Select(type => type.Name);
    }

    private static INamespaceSymbol? FindNamespace(string namespaceName)
    {
        INamespaceSymbol? current = TypeCatalogCompilation.Value.GlobalNamespace;
        foreach (string segment in namespaceName.Split('.'))
            current = current?.GetNamespaceMembers().FirstOrDefault(candidate => candidate.Name == segment);
        return current;
    }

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
            ? DefaultReferences.Value
            : DefaultReferences.Value.Concat(additionalReferences);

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

            results.Add(new GraphDiagnostic(nodeId, null, severity, diag.Id, diag.GetMessage()));
        }

        return results;
    }

    private static ImmutableArray<MetadataReference> LoadTrustedPlatformAssemblies()
    {
        var trustedAssemblies = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))?
            .Split(Path.PathSeparator) ?? Array.Empty<string>();

        return trustedAssemblies
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToImmutableArray();
    }
}
