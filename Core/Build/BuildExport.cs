using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using CodeVisor.Core.Semantics;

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

    public static bool ExportGeneratedSource(ScriptProject project, string path)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        GeneratedCodeResult generated = project.Generate();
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
            ClrTypeResolver.MetadataReferences,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        EmitResult emit = compilation.Emit(outputPath);
        return new BuildResult(
            emit.Success,
            emit.Success ? outputPath : null,
            [.. emit.Diagnostics.Where(diagnostic =>
            diagnostic.Severity is Microsoft.CodeAnalysis.DiagnosticSeverity.Error or Microsoft.CodeAnalysis.DiagnosticSeverity.Warning)]);
    }

    public static BuildResult BuildDll(ScriptProject project, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath) ?? ".");

        SyntaxTree[] trees = [.. project.Types.Select(type =>
            CSharpSyntaxTree.ParseText(type.Generate().SourceCode))];
        string assemblyName = Path.GetFileNameWithoutExtension(outputPath);
        CSharpCompilation compilation = CSharpCompilation.Create(
            assemblyName,
            trees,
            ClrTypeResolver.MetadataReferences,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        EmitResult emit = compilation.Emit(outputPath);
        return new BuildResult(
            emit.Success,
            emit.Success ? outputPath : null,
            [.. emit.Diagnostics.Where(diagnostic =>
                diagnostic.Severity is Microsoft.CodeAnalysis.DiagnosticSeverity.Error or
                    Microsoft.CodeAnalysis.DiagnosticSeverity.Warning)]);
    }

}
