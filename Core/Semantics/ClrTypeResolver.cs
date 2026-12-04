using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CodeVisor.Core.Semantics;

public enum ClrTypeResolutionStatus
{
    Resolved,
    NotFound,
    Ambiguous,
    StaleIdentity
}

public sealed record ClrTypeResolution(
    ClrTypeResolutionStatus Status,
    ITypeSymbol? Symbol = null,
    Type? RuntimeType = null,
    string? Identity = null);

public static class ClrTypeResolver
{
    private static readonly object ReferenceGate = new();
    private static readonly HashSet<string> ReferencePaths =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ReferenceAssemblyNames =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, ClrTypeResolution> Resolutions =
        new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, string[]> PublicTypeNames =
        new(StringComparer.Ordinal);
    private static ImmutableArray<MetadataReference> _metadataReferences;
    private static CSharpCompilation _typeCatalogCompilation = null!;

    static ClrTypeResolver()
    {
        List<string> referencePaths = GetMetadataReferencePaths();
        foreach (string path in referencePaths)
        {
            ReferencePaths.Add(path);
            ReferenceAssemblyNames.Add(Path.GetFileNameWithoutExtension(path));
        }

        _metadataReferences = [.. referencePaths.Select(path =>
            (MetadataReference)MetadataReference.CreateFromFile(path))];
        _typeCatalogCompilation = CSharpCompilation.Create(
            assemblyName: "CodeVisorTypeCatalog",
            references: _metadataReferences,
            options: new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));
        AppDomain.CurrentDomain.AssemblyLoad += CurrentDomain_AssemblyLoad;
    }

    public static ImmutableArray<MetadataReference> MetadataReferences
    {
        get
        {
            lock (ReferenceGate)
                return _metadataReferences;
        }
    }

    public static ClrTypeResolution Resolve(string typeName)
    {
        if (string.IsNullOrWhiteSpace(typeName))
            return new(ClrTypeResolutionStatus.NotFound);

        return Resolutions.GetOrAdd(typeName, ResolveCore);
    }

    public static ClrTypeResolution Resolve(TypeRef reference)
    {
        if (reference.ProjectTypeId is not null)
            return new(ClrTypeResolutionStatus.NotFound);

        ClrTypeResolution resolution = Resolve(reference.ToString());
        if (reference.ClrTypeIdentity is null)
            return resolution;

        if (resolution.Status != ClrTypeResolutionStatus.Resolved ||
            !string.Equals(resolution.Identity, reference.ClrTypeIdentity, StringComparison.Ordinal) ||
            reference.Nullability != TypeNullability.Unspecified &&
            resolution.Symbol is { } symbol &&
            ApplySyntaxNullability(
                ToTypeRef(symbol),
                SyntaxFactory.ParseTypeName(reference.ToString())).Nullability != reference.Nullability)
            return new(ClrTypeResolutionStatus.StaleIdentity);

        return resolution;
    }

    public static TypeRef BindIdentity(TypeRef reference)
    {
        if (reference.ProjectTypeId is not null)
            return reference;

        ClrTypeResolution resolution = Resolve(reference.ToString());
        if (resolution.Status != ClrTypeResolutionStatus.Resolved ||
            resolution.Identity is not { } identity ||
            resolution.Symbol is null ||
            reference.ClrTypeIdentity is { } existingIdentity &&
            !string.Equals(existingIdentity, identity, StringComparison.Ordinal))
            return reference;

        TypeRef resolvedType = ApplySyntaxNullability(
            ToTypeRef(resolution.Symbol),
            SyntaxFactory.ParseTypeName(reference.ToString()));
        return reference with
        {
            Name = resolvedType.Nullability == TypeNullability.NullableValue
                ? resolvedType.Name
                : reference.Name,
            ClrTypeIdentity = identity,
            GenericArguments = resolvedType.GenericArguments,
            Nullability = resolvedType.Nullability
        };
    }

    public static string GetSymbolIdentity(MemberInfo member)
    {
        ArgumentNullException.ThrowIfNull(member);
        return $"clr:{member.Module.ModuleVersionId:N}:{member.MetadataToken:X8}";
    }

    public static IEnumerable<string> GetImportedTypeNames(bool includeStaticTypes = false)
    {
        HashSet<string> accessibleNames = new[]
                { "System", "System.Collections.Generic", "System.Linq" }
            .SelectMany(namespaceName => GetNamespaceTypes(namespaceName, includeStaticTypes))
            .ToHashSet(StringComparer.Ordinal);
        string[] commonTypes =
        [
            "DateOnly", "DateTime", "DateTimeOffset", "Exception", "Guid",
            "Random", "TimeSpan", "Uri"
        ];

        IEnumerable<string> common = commonTypes
            .Where(accessibleNames.Contains)
            .OrderBy(name => name, StringComparer.Ordinal);
        return includeStaticTypes
            ? common.Concat(accessibleNames).Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal)
            : common;
    }

    public static Assembly LoadAssemblyReference(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Assembly.LoadFrom(Path.GetFullPath(path));
    }

    public static IEnumerable<string> GetPublicTypeNames(
        AssemblyName assemblyName,
        bool includeStaticTypes = false)
    {
        ArgumentNullException.ThrowIfNull(assemblyName);
        string cacheKey = $"{assemblyName.FullName}|{includeStaticTypes}";
        return PublicTypeNames.GetOrAdd(cacheKey, _ => FindPublicTypeNames(
            assemblyName,
            includeStaticTypes));
    }

    private static string[] FindPublicTypeNames(
        AssemblyName assemblyName,
        bool includeStaticTypes)
    {
        CSharpCompilation compilation = GetTypeCatalogCompilation();
        foreach (MetadataReference reference in MetadataReferences)
        {
            if (compilation.GetAssemblyOrModuleSymbol(reference) is not IAssemblySymbol assembly ||
                !string.Equals(
                    assembly.Identity.ToString(),
                    assemblyName.FullName,
                    StringComparison.OrdinalIgnoreCase))
                continue;

            return [.. GetPublicTypes(assembly.GlobalNamespace)
                .Where(type => type.Arity == 0 &&
                               (includeStaticTypes || !type.IsStatic) &&
                               type.TypeKind is TypeKind.Class or TypeKind.Struct or
                                   TypeKind.Interface or TypeKind.Enum or TypeKind.Delegate)
                .Select(type => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
                    .Replace("global::", string.Empty, StringComparison.Ordinal))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal)];
        }

        return [];
    }

    public static IEnumerable<string> GetPublicTypeNamesForPath(
        string path,
        bool includeStaticTypes = false)
    {
        string fullPath = Path.GetFullPath(path);
        Assembly? assembly = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(candidate =>
                !candidate.IsDynamic &&
                string.Equals(candidate.Location, fullPath, StringComparison.OrdinalIgnoreCase));
        return assembly is null
            ? []
            : GetPublicTypeNames(assembly.GetName(), includeStaticTypes);
    }

    public static IEnumerable<string> GetGenericTypeNames(IEnumerable<string> elementTypeNames)
    {
        INamespaceSymbol? genericNamespace = FindNamespace("System.Collections.Generic");
        if (genericNamespace is null)
            return [];

        string[] genericNames = ["List"];
        string[] availableGenericNames = [.. genericNamespace.GetTypeMembers()
            .Where(type => type.DeclaredAccessibility == Accessibility.Public &&
                           type.Arity == 1 &&
                           genericNames.Contains(type.Name, StringComparer.Ordinal))
            .Select(type => type.Name)
            .Distinct(StringComparer.Ordinal)];

        return elementTypeNames
            .Where(name => !string.IsNullOrWhiteSpace(name) && !name.Contains('<'))
            .SelectMany(elementType => availableGenericNames.Select(name => $"{name}<{elementType}>"));
    }

    private static ClrTypeResolution ResolveCore(string typeName)
    {
        TypeSyntax typeSyntax = SyntaxFactory.ParseTypeName(typeName);
        if (typeSyntax.ContainsDiagnostics)
            return new(ClrTypeResolutionStatus.NotFound);

        FieldDeclarationSyntax field = SyntaxFactory.FieldDeclaration(
            SyntaxFactory.VariableDeclaration(typeSyntax)
                .WithVariables(SyntaxFactory.SingletonSeparatedList(
                    SyntaxFactory.VariableDeclarator("__value"))));
        ClassDeclarationSyntax holder = SyntaxFactory.ClassDeclaration("__CodeVisorTypeProbe")
            .AddModifiers(SyntaxFactory.Token(SyntaxKind.InternalKeyword))
            .AddMembers(field);
        CompilationUnitSyntax root = SyntaxFactory.CompilationUnit()
            .AddUsings(
                SyntaxFactory.UsingDirective(SyntaxFactory.ParseName("System")),
                SyntaxFactory.UsingDirective(SyntaxFactory.ParseName("System.Collections.Generic")),
                SyntaxFactory.UsingDirective(SyntaxFactory.ParseName("System.Linq")))
            .AddMembers(holder);
        SyntaxTree tree = CSharpSyntaxTree.Create(root);
        CSharpCompilation compilation = GetTypeCatalogCompilation().AddSyntaxTrees(tree);
        SemanticModel semanticModel = compilation.GetSemanticModel(tree);
        TypeSyntax resolvedSyntax = tree.GetCompilationUnitRoot()
            .DescendantNodes()
            .OfType<FieldDeclarationSyntax>()
            .Single()
            .Declaration.Type;
        ITypeSymbol? symbol = semanticModel.GetTypeInfo(resolvedSyntax).Type;
        if (symbol is null || symbol.TypeKind == TypeKind.Error)
        {
            SymbolInfo symbolInfo = semanticModel.GetSymbolInfo(resolvedSyntax);
            bool ambiguous = symbolInfo.CandidateSymbols.Length > 1 ||
                             semanticModel.GetDiagnostics(resolvedSyntax.Span).Any(diagnostic =>
                                 diagnostic.Id is "CS0104" or "CS0433");
            return new(ambiguous
                ? ClrTypeResolutionStatus.Ambiguous
                : ClrTypeResolutionStatus.NotFound);
        }

        return new(
            ClrTypeResolutionStatus.Resolved,
            symbol,
            GetRuntimeType(symbol),
            GetIdentity(symbol));
    }

    private static IEnumerable<string> GetNamespaceTypes(
        string namespaceName,
        bool includeStaticTypes)
    {
        INamespaceSymbol? targetNamespace = FindNamespace(namespaceName);
        if (targetNamespace is null)
            return [];

        return targetNamespace.GetTypeMembers()
            .Where(type => type.DeclaredAccessibility == Accessibility.Public &&
                           type.Arity == 0 &&
                           (includeStaticTypes || !type.IsStatic) &&
                           type.TypeKind is TypeKind.Class or TypeKind.Struct or
                               TypeKind.Interface or TypeKind.Enum)
            .Select(type => type.Name);
    }

    private static IEnumerable<INamedTypeSymbol> GetPublicTypes(INamespaceSymbol namespaceSymbol)
    {
        foreach (INamedTypeSymbol type in namespaceSymbol.GetTypeMembers())
        {
            if (type.DeclaredAccessibility == Accessibility.Public &&
                HasPublicContainingTypes(type))
            {
                yield return type;
                foreach (INamedTypeSymbol nestedType in GetPublicNestedTypes(type))
                    yield return nestedType;
            }
        }

        foreach (INamespaceSymbol childNamespace in namespaceSymbol.GetNamespaceMembers())
            foreach (INamedTypeSymbol type in GetPublicTypes(childNamespace))
                yield return type;
    }

    private static IEnumerable<INamedTypeSymbol> GetPublicNestedTypes(INamedTypeSymbol containingType)
    {
        foreach (INamedTypeSymbol nestedType in containingType.GetTypeMembers())
        {
            if (nestedType.DeclaredAccessibility != Accessibility.Public ||
                !HasPublicContainingTypes(nestedType))
                continue;

            yield return nestedType;
            foreach (INamedTypeSymbol descendant in GetPublicNestedTypes(nestedType))
                yield return descendant;
        }
    }

    private static bool HasPublicContainingTypes(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? containingType = type.ContainingType;
             containingType is not null;
             containingType = containingType.ContainingType)
            if (containingType.DeclaredAccessibility != Accessibility.Public ||
                containingType.Arity != 0)
                return false;

        return true;
    }

    private static INamespaceSymbol? FindNamespace(string namespaceName)
    {
        INamespaceSymbol? current = GetTypeCatalogCompilation().GlobalNamespace;
        foreach (string segment in namespaceName.Split('.'))
            current = current?.GetNamespaceMembers()
                .FirstOrDefault(candidate => candidate.Name == segment);
        return current;
    }

    private static Type? GetRuntimeType(ITypeSymbol symbol)
    {
        if (symbol is IArrayTypeSymbol arrayType)
        {
            Type? elementType = GetRuntimeType(arrayType.ElementType);
            return elementType is null
                ? null
                : arrayType.Rank == 1
                    ? elementType.MakeArrayType()
                    : elementType.MakeArrayType(arrayType.Rank);
        }

        if (symbol is not INamedTypeSymbol namedType)
            return null;

        INamedTypeSymbol definition = namedType.OriginalDefinition;
        string assemblyName = definition.ContainingAssembly.Identity.Name;
        string metadataName = GetMetadataTypeName(definition);
        Type? runtimeDefinition = Type.GetType(
            $"{metadataName}, {assemblyName}",
            throwOnError: false,
            ignoreCase: false);
        if (runtimeDefinition is null)
            return null;

        if (namedType.IsUnboundGenericType || !namedType.IsGenericType)
            return runtimeDefinition;

        Type?[] argumentTypes = [.. namedType.TypeArguments.Select(GetRuntimeType)];
        if (argumentTypes.Length != runtimeDefinition.GetGenericArguments().Length ||
            argumentTypes.Any(argument => argument is null))
            return null;

        return runtimeDefinition.MakeGenericType(argumentTypes.OfType<Type>().ToArray());
    }

    private static string GetIdentity(ITypeSymbol symbol)
    {
        if (symbol is IArrayTypeSymbol arrayType)
            return $"{GetIdentity(arrayType.ElementType)}[{new string(',', arrayType.Rank - 1)}]";

        if (symbol is INamedTypeSymbol namedType)
        {
            string identity =
                $"{namedType.ContainingAssembly.Identity}|{GetMetadataTypeName(namedType.OriginalDefinition)}";
            if (namedType.IsGenericType && !namedType.IsUnboundGenericType)
                identity += $"<{string.Join(",", namedType.TypeArguments.Select(GetIdentity))}>";
            return identity;
        }

        return $"{symbol.ContainingAssembly.Identity}|{symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}";
    }

    private static TypeRef ToTypeRef(ITypeSymbol symbol)
    {
        TypeNullability nullability = GetNullability(symbol);
        if (nullability == TypeNullability.NullableValue &&
            symbol is INamedTypeSymbol nullableType &&
            nullableType.TypeArguments.Length == 1)
        {
            TypeRef underlyingType = ToTypeRef(nullableType.TypeArguments[0]);
            return new TypeRef($"{underlyingType.Name.TrimEnd('?')}?", ClrTypeIdentity: GetIdentity(symbol))
            {
                GenericArguments = GetGenericArguments(symbol),
                Nullability = nullability
            };
        }

        string name = symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
            .Replace("global::", string.Empty, StringComparison.Ordinal);
        if (nullability == TypeNullability.NullableReference && name.EndsWith('?'))
            name = name[..^1];

        return new TypeRef(name, ClrTypeIdentity: GetIdentity(symbol))
        {
            GenericArguments = GetGenericArguments(symbol),
            Nullability = nullability
        };
    }

    private static ImmutableArray<TypeRef> GetGenericArguments(ITypeSymbol symbol)
        => symbol is INamedTypeSymbol { IsGenericType: true, IsUnboundGenericType: false } namedType
            ? [.. namedType.TypeArguments.Select(ToTypeRef)]
            : [];

    private static TypeNullability GetNullability(ITypeSymbol symbol)
    {
        if (symbol is INamedTypeSymbol nullableType &&
            nullableType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            return TypeNullability.NullableValue;
        if (!symbol.IsReferenceType)
            return TypeNullability.NonNullable;
        return symbol.NullableAnnotation switch
        {
            NullableAnnotation.Annotated => TypeNullability.NullableReference,
            NullableAnnotation.NotAnnotated => TypeNullability.NonNullable,
            _ => TypeNullability.NonNullable
        };
    }

    private static TypeRef ApplySyntaxNullability(TypeRef reference, TypeSyntax syntax)
    {
        bool explicitlyNullable = syntax is NullableTypeSyntax;
        TypeNullability nullability = reference.Nullability;
        if (reference.Nullability != TypeNullability.NullableValue)
            nullability = explicitlyNullable
                ? TypeNullability.NullableReference
                : TypeNullability.NonNullable;

        TypeSyntax unwrappedSyntax = syntax is NullableTypeSyntax nullableSyntax
            ? nullableSyntax.ElementType
            : syntax;
        TypeSyntax[] argumentSyntaxes = GetTypeArgumentSyntaxes(unwrappedSyntax).ToArray();
        ImmutableArray<TypeRef> arguments = reference.GenericArguments.IsDefault
            ? []
            : reference.GenericArguments;
        if (argumentSyntaxes.Length == arguments.Length)
        {
            arguments =
            [
                .. arguments.Select((argument, index) =>
                    ApplySyntaxNullability(argument, argumentSyntaxes[index]))
            ];
        }

        return reference with { Nullability = nullability, GenericArguments = arguments };
    }

    private static IEnumerable<TypeSyntax> GetTypeArgumentSyntaxes(TypeSyntax syntax)
        => syntax switch
        {
            GenericNameSyntax genericName => genericName.TypeArgumentList.Arguments,
            QualifiedNameSyntax qualifiedName => GetTypeArgumentSyntaxes(qualifiedName.Right),
            AliasQualifiedNameSyntax aliasQualifiedName =>
                GetTypeArgumentSyntaxes(aliasQualifiedName.Name),
            _ => []
        };

    private static string GetMetadataTypeName(INamedTypeSymbol type)
    {
        List<string> nestedNames = [];
        for (INamedTypeSymbol? current = type; current is not null; current = current.ContainingType)
            nestedNames.Insert(0, current.MetadataName);

        string namespaceName = type.ContainingNamespace.IsGlobalNamespace
            ? string.Empty
            : $"{type.ContainingNamespace.ToDisplayString()}.";
        return namespaceName + string.Join("+", nestedNames);
    }

    private static CSharpCompilation GetTypeCatalogCompilation()
    {
        lock (ReferenceGate)
            return _typeCatalogCompilation;
    }

    private static void CurrentDomain_AssemblyLoad(object? sender, AssemblyLoadEventArgs args)
        => AddLoadedAssemblyReference(args.LoadedAssembly);

    private static void AddLoadedAssemblyReference(Assembly assembly)
    {
        if (assembly.IsDynamic)
            return;

        string path = assembly.Location;
        if (string.IsNullOrWhiteSpace(path))
            return;

        lock (ReferenceGate)
        {
            if (ReferencePaths.Contains(path))
                return;

            string? assemblyName = assembly.GetName().Name;
            if (assemblyName is null || ReferenceAssemblyNames.Contains(assemblyName))
            {
                ReferencePaths.Add(path);
                return;
            }

            MetadataReference reference = MetadataReference.CreateFromFile(path);
            ReferencePaths.Add(path);
            ReferenceAssemblyNames.Add(assemblyName);
            _metadataReferences = _metadataReferences.Add(reference);
            _typeCatalogCompilation = _typeCatalogCompilation.AddReferences(reference);
            Resolutions.Clear();
            PublicTypeNames.Clear();
        }
    }

    private static List<string> GetMetadataReferencePaths()
    {
        string[] trustedAssemblies =
            ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))?
                .Split(Path.PathSeparator) ?? [];
        HashSet<string> paths = new(trustedAssemblies, StringComparer.OrdinalIgnoreCase);
        HashSet<string> assemblyNames = trustedAssemblies
            .Select(Path.GetFileNameWithoutExtension)
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.IsDynamic)
                continue;

            string path = assembly.Location;
            string? assemblyName = assembly.GetName().Name;
            if (!string.IsNullOrWhiteSpace(path) &&
                assemblyName is not null &&
                assemblyNames.Add(assemblyName))
                paths.Add(path);
        }

        return [.. paths];
    }
}
