using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace CodeVisor.Core.Build;

public sealed record BuildResult(
    bool Success,
    string? ArtifactPath,
    IReadOnlyList<Diagnostic> Diagnostics);

public static class BuildExportService
{
    public static bool ExportGeneratedSource(TypeDefinition type, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        GeneratedCodeResult generated = type.Generate();
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
        File.WriteAllText(path, generated.SourceCode);
        return true;
    }

    public static BuildResult BuildDll(TypeDefinition type, string outputPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath) ?? ".");

        GeneratedCodeResult generated = type.Generate();
        SyntaxTree tree = CSharpSyntaxTree.ParseText(generated.SourceCode);
        string assemblyName = Path.GetFileNameWithoutExtension(outputPath);

        CSharpCompilation compilation = CSharpCompilation.Create(
            assemblyName,
            [tree],
            LoadReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        EmitResult emit = compilation.Emit(outputPath);
        return new BuildResult(
            emit.Success,
            emit.Success ? outputPath : null,
            [.. emit.Diagnostics.Where(diagnostic =>
            diagnostic.Severity is Microsoft.CodeAnalysis.DiagnosticSeverity.Error or Microsoft.CodeAnalysis.DiagnosticSeverity.Warning)]);
    }

    private static ImmutableArray<MetadataReference> LoadReferences()
    {
        string[] trusted = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))?
            .Split(Path.PathSeparator) ?? [];
        return [.. trusted.Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))];
    }
}
