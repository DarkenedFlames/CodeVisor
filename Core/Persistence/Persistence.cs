using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using CodeVisor.Core.Semantics;

namespace CodeVisor.Core.Persistence;

public sealed class ProjectFileException(string message, Exception? inner = null) : Exception(message, inner)
{
}

public sealed class CodeVisorProjectFile
{
    public int SchemaVersion { get; set; } = 7;
    public Guid ProjectId { get; set; }
    public string Name { get; set; } = "NewProject";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RecoverySourcePath { get; set; }
    public List<string> AssemblyReferences { get; set; } = [];
    public List<ProjectTypeFileDto> Types { get; set; } = [];
}

public sealed record ProjectLoadResult(
    ScriptProject Project,
    WorkspaceProjectState LegacyWorkspaceState);

public sealed class ProjectTypeFileDto
{
    public Guid Id { get; set; }
    public string Namespace { get; set; } = "Generated";
    public string Name { get; set; } = "NewClass";
    public TypeDeclarationKind DeclarationKind { get; set; } = TypeDeclarationKind.Class;
    public TypeRef? BaseType { get; set; }
    public List<TypeRef> Interfaces { get; set; } = [];
    public List<EnumValueFileDto> EnumValues { get; set; } = [];
    public List<MemberFileDto> Members { get; set; } = [];
    public List<MethodFileDto> Methods { get; set; } = [];
}

public sealed class EnumValueFileDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "Value";
}

public sealed class MemberFileDto
{
    public Guid Id { get; set; }
    public AccessModifier Access { get; set; }
    public bool IsStatic { get; set; }
    public MemberKind Kind { get; set; }
    public TypeRef Type { get; set; }
    public string Name { get; set; } = "NewMember";
    public string? InitializerExpression { get; set; }
}

public sealed class MethodFileDto
{
    public Guid Id { get; set; }
    public AccessModifier Access { get; set; }
    public bool IsStatic { get; set; }
    public bool IsConstructor { get; set; }
    public TypeRef ReturnType { get; set; }
    public string Name { get; set; } = "Execute";
    public List<ParameterFileDto> Parameters { get; set; } = [];
    public List<NodeFileDto> Nodes { get; set; } = [];
    public List<EdgeFileDto> Edges { get; set; } = [];
}

public sealed class ParameterFileDto
{
    public Guid Id { get; set; }
    public TypeRef Type { get; set; }
    public string Name { get; set; } = "param";
}

public sealed class NodeFileDto
{
    public Guid Id { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public float X { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public float Y { get; set; }
    public JsonElement Payload { get; set; }
    public List<PortFileDto> Ports { get; set; } = [];
}

public sealed class PortFileDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public PortDirection Direction { get; set; }
    public PortCategory Category { get; set; }
    public bool IsRequired { get; set; }
}

public sealed class EdgeFileDto
{
    public Guid Id { get; set; }
    public Guid SourcePortId { get; set; }
    public Guid TargetPortId { get; set; }
}

public static class CodeVisorProjectStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static void Save(ScriptProject project, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        SaveSerialized(Serialize(project, projectFilePath: path), path);
    }

    internal static string Serialize(
        ScriptProject project,
        string? recoverySourcePath = null,
        string? projectFilePath = null)
    {
        new ProjectTypeResolver(project.Types).BindKnownReferences();
        CodeVisorProjectFile dto = ToDto(project, projectFilePath);
        dto.RecoverySourcePath = recoverySourcePath;
        ValidateDto(dto);
        return JsonSerializer.Serialize(dto, JsonOptions);
    }

    internal static void SaveSerialized(string json, string path)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        string tempPath = path + ".tmp";
        try
        {
            File.WriteAllText(tempPath, json);
            if (File.Exists(path))
                File.Replace(tempPath, path, null);
            else
                File.Move(tempPath, path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ProjectFileException($"Could not save project '{path}'.", exception);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    public static ScriptProject Load(string path)
        => LoadWithWorkspaceState(path).Project;

    public static ProjectLoadResult LoadWithWorkspaceState(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
            throw new ProjectFileException($"Project file '{path}' does not exist.");

        try
        {
            string json = File.ReadAllText(path);
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new ProjectFileException("The project file root must be a JSON object.");

            int schemaVersion = 0;
            if (root.TryGetProperty("SchemaVersion", out JsonElement versionElement) ||
                root.TryGetProperty("schemaVersion", out versionElement))
            {
                if (!versionElement.TryGetInt32(out schemaVersion))
                    throw new ProjectFileException("The project file schema version is invalid.");
            }
            if (schemaVersion is not (0 or 1 or 2 or 3 or 4 or 5 or 6 or 7))
                throw new ProjectFileException($"Unsupported project schema version {schemaVersion}.");

            CodeVisorProjectFile dto = JsonSerializer.Deserialize<CodeVisorProjectFile>(
                root.GetRawText(),
                JsonOptions) ?? throw new ProjectFileException("The project file is empty.");
            ValidateDto(dto);
            string referenceBasePath = dto.RecoverySourcePath ?? path;
            return new ProjectLoadResult(
                FromDto(dto, referenceBasePath),
                GetLegacyWorkspaceState(dto, schemaVersion));
        }
        catch (ProjectFileException)
        {
            throw;
        }
        catch (JsonException exception)
        {
            throw new ProjectFileException("The project file contains invalid JSON or payload data.", exception);
        }
        catch (IOException exception)
        {
            throw new ProjectFileException($"Could not read project '{path}'.", exception);
        }
        catch (NotSupportedException exception)
        {
            throw new ProjectFileException("The project contains an unsupported payload or model format.", exception);
        }
        catch (InvalidOperationException exception)
        {
            throw new ProjectFileException("The project contains invalid graph or payload state.", exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new ProjectFileException($"Could not access project '{path}'.", exception);
        }
    }

    private static CodeVisorProjectFile ToDto(ScriptProject project, string? projectFilePath) => new()
    {
        ProjectId = project.Id,
        Name = project.Name,
        AssemblyReferences = [.. project.AssemblyReferences.Select(reference =>
            GetSerializedAssemblyReference(reference, projectFilePath))],
        Types = [.. project.Types.Select(type => new ProjectTypeFileDto
        {
            Id = type.Id,
            Namespace = type.Namespace,
            Name = type.Name,
            DeclarationKind = type.DeclarationKind,
            BaseType = type.BaseType,
            Interfaces = [.. type.Interfaces],
            EnumValues = [.. type.EnumValues.Select(value => new EnumValueFileDto
            {
                Id = value.Id,
                Name = value.Name
            })],
            Members = [.. type.Members.Select(member => new MemberFileDto
            {
                Id = member.Id,
                Access = member.Access,
                IsStatic = member.IsStatic,
                Kind = member.Kind,
                Type = member.Type,
                Name = member.Name,
                InitializerExpression = member.InitializerExpression
            })],
            Methods = [.. type.Methods.Select(ToMethodDto)]
        })]
    };

    private static MethodFileDto ToMethodDto(MethodGraph method) => new()
    {
        Id = method.Id,
        Access = method.Access,
        IsStatic = method.IsStatic,
        IsConstructor = method.IsConstructor,
        ReturnType = method.ReturnType,
        Name = method.Name,
        Parameters = [.. method.Parameters.Select(parameter => new ParameterFileDto
        {
            Id = parameter.Id,
            Type = parameter.Type,
            Name = parameter.Name
        })],
        Nodes = [.. method.Nodes.Select(node => new NodeFileDto
        {
            Id = node.Id,
            Payload = JsonSerializer.SerializeToElement(node.Payload, JsonOptions),
            Ports = [.. node.Ports.Select(port => new PortFileDto
            {
                Id = port.Id,
                Name = port.Name,
                Direction = port.Direction,
                Category = port.Category,
                IsRequired = port.IsRequired
            })]
        })],
        Edges = [.. method.Edges.Select(edge => new EdgeFileDto
        {
            Id = edge.Id,
            SourcePortId = edge.SourcePortId,
            TargetPortId = edge.TargetPortId
        })]
    };

    private static void ValidateDto(CodeVisorProjectFile dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Name))
            dto.Name = "ImportedProject";
        dto.AssemblyReferences ??= [];
        HashSet<string> assemblyReferences = new(StringComparer.OrdinalIgnoreCase);
        foreach (string? reference in dto.AssemblyReferences)
            if (string.IsNullOrWhiteSpace(reference) || !assemblyReferences.Add(reference))
                throw new ProjectFileException(
                    "The project contains an empty or duplicated assembly reference.");
        dto.Types ??= [];
        HashSet<Guid> identifiers = [];
        ValidateIdentifier(dto.ProjectId, "project", identifiers);
        foreach (ProjectTypeFileDto type in dto.Types)
        {
            if (type is null)
                throw new ProjectFileException("The project contains a missing type.");
            ValidateIdentifier(type.Id, "type", identifiers);
            if (!Enum.IsDefined(type.DeclarationKind))
                throw new ProjectFileException($"Type '{type.Id}' has an invalid declaration kind.");
            type.Members ??= [];
            type.Methods ??= [];
            type.Interfaces ??= [];
            type.EnumValues ??= [];
            foreach (EnumValueFileDto enumValue in type.EnumValues)
            {
                if (enumValue is null)
                    throw new ProjectFileException("A type contains a missing enum value.");
                ValidateIdentifier(enumValue.Id, "enum value", identifiers);
            }
            foreach (MemberFileDto member in type.Members)
            {
                if (member is null)
                    throw new ProjectFileException("A type contains a missing member.");
                ValidateIdentifier(member.Id, "member", identifiers);
            }
            foreach (MethodFileDto method in type.Methods)
            {
                if (method is null)
                    throw new ProjectFileException("A type contains a missing method.");
                ValidateIdentifier(method.Id, "method", identifiers);
                method.Parameters ??= [];
                method.Nodes ??= [];
                method.Edges ??= [];
                HashSet<Guid> methodPortIds = [];
                foreach (ParameterFileDto parameter in method.Parameters)
                {
                    if (parameter is null)
                        throw new ProjectFileException("A method contains a missing parameter.");
                    ValidateIdentifier(parameter.Id, "parameter", identifiers);
                }
                foreach (NodeFileDto node in method.Nodes)
                {
                    if (node is null)
                        throw new ProjectFileException("A method contains a missing node.");
                    ValidateIdentifier(node.Id, "node", identifiers);
                    node.Ports ??= [];
                    foreach (PortFileDto port in node.Ports)
                    {
                        if (port is null)
                            throw new ProjectFileException("A node contains a missing port.");
                        ValidateIdentifier(port.Id, "port", identifiers);
                        methodPortIds.Add(port.Id);
                    }
                }
                foreach (EdgeFileDto edge in method.Edges)
                {
                    if (edge is null)
                        throw new ProjectFileException("A method contains a missing edge.");
                    ValidateIdentifier(edge.Id, "edge", identifiers);
                    if (!methodPortIds.Contains(edge.SourcePortId) ||
                        !methodPortIds.Contains(edge.TargetPortId))
                        throw new ProjectFileException(
                            $"Method '{method.Id}' contains an edge connected to a missing port.");
                }
            }
        }
    }

    private static void ValidateIdentifier(Guid id, string kind, HashSet<Guid> identifiers)
    {
        if (id == Guid.Empty || !identifiers.Add(id))
            throw new ProjectFileException($"The project contains a missing or duplicated {kind} ID.");
    }

    private static INodePayload DeserializePayload(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object)
            throw new ProjectFileException("A node payload is missing or malformed.");

        string discriminator = payload.TryGetProperty("$type", out JsonElement typeElement)
            ? typeElement.GetString() ?? string.Empty
            : payload.TryGetProperty("$discriminator", out typeElement)
                ? typeElement.GetString() ?? string.Empty
                : string.Empty;

        return discriminator switch
        {
            "entry" => payload.Deserialize<EntryPayload>(JsonOptions)
                ?? throw new ProjectFileException("The entry payload is malformed."),
            "return" => payload.Deserialize<ReturnPayload>(JsonOptions)
                ?? throw new ProjectFileException("The return payload is malformed."),
            "if" => payload.Deserialize<IfBranchPayload>(JsonOptions)
                ?? throw new ProjectFileException("The if payload is malformed."),
            "while" => payload.Deserialize<WhileLoopPayload>(JsonOptions)
                ?? throw new ProjectFileException("The while payload is malformed."),
            "foreach" => payload.Deserialize<ForEachLoopPayload>(JsonOptions)
                ?? throw new ProjectFileException("The foreach payload is malformed."),
            "declareVar" => payload.Deserialize<DeclareVariablePayload>(JsonOptions)
                ?? throw new ProjectFileException("The variable payload is malformed."),
            "getVar" => payload.Deserialize<GetVariablePayload>(JsonOptions)
                ?? throw new ProjectFileException("The variable payload is malformed."),
            "setVar" => payload.Deserialize<SetVariablePayload>(JsonOptions)
                ?? throw new ProjectFileException("The variable payload is malformed."),
            "nullLiteral" => payload.Deserialize<NullLiteralPayload>(JsonOptions)
                ?? throw new ProjectFileException("The null-literal payload is malformed."),
            "literal" => payload.Deserialize<LiteralPayload>(JsonOptions)
                ?? throw new ProjectFileException("The literal payload is malformed."),
            "list" => payload.Deserialize<ListLiteralPayload>(JsonOptions)
                ?? throw new ProjectFileException("The list payload is malformed."),
            "binaryOp" => payload.Deserialize<BinaryOperatorPayload>(JsonOptions)
                ?? throw new ProjectFileException("The operator payload is malformed."),
            "construct" => payload.Deserialize<ConstructObjectPayload>(JsonOptions)
                ?? throw new ProjectFileException("The construct payload is malformed."),
            "invoke" => payload.Deserialize<InvokeMethodPayload>(JsonOptions)
                ?? throw new ProjectFileException("The invoke payload is malformed."),
            "memberAccess" => payload.Deserialize<MemberAccessPayload>(JsonOptions)
                ?? throw new ProjectFileException("The member payload is malformed."),
            "setMember" => payload.Deserialize<SetMemberPayload>(JsonOptions)
                ?? throw new ProjectFileException("The member payload is malformed."),
            "unaryOp" => payload.Deserialize<UnaryOperatorPayload>(JsonOptions)
                ?? throw new ProjectFileException("The unary operator payload is malformed."),
            "ternary" => payload.Deserialize<TernaryPayload>(JsonOptions)
                ?? throw new ProjectFileException("The ternary payload is malformed."),
            "nullCoalesce" => payload.Deserialize<NullCoalescingPayload>(JsonOptions)
                ?? throw new ProjectFileException("The null-coalescing payload is malformed."),
            "cast" => payload.Deserialize<CastPayload>(JsonOptions)
                ?? throw new ProjectFileException("The cast payload is malformed."),
            "typeReference" => payload.Deserialize<TypeReferencePayload>(JsonOptions)
                ?? throw new ProjectFileException("The type-reference payload is malformed."),
            "is" => payload.Deserialize<IsPayload>(JsonOptions)
                ?? throw new ProjectFileException("The is payload is malformed."),
            "as" => payload.Deserialize<AsPayload>(JsonOptions)
                ?? throw new ProjectFileException("The as payload is malformed."),
            "arrayLiteral" => payload.Deserialize<ArrayLiteralPayload>(JsonOptions)
                ?? throw new ProjectFileException("The array payload is malformed."),
            "arrayAccess" => payload.Deserialize<ArrayAccessPayload>(JsonOptions)
                ?? throw new ProjectFileException("The array payload is malformed."),
            "collectionAdd" => payload.Deserialize<CollectionAddPayload>(JsonOptions)
                ?? throw new ProjectFileException("The collection payload is malformed."),
            "collectionRemove" => payload.Deserialize<CollectionRemovePayload>(JsonOptions)
                ?? throw new ProjectFileException("The collection payload is malformed."),
            "for" => payload.Deserialize<ForLoopPayload>(JsonOptions)
                ?? throw new ProjectFileException("The for-loop payload is malformed."),
            "doWhile" => payload.Deserialize<DoWhileLoopPayload>(JsonOptions)
                ?? throw new ProjectFileException("The do-while payload is malformed."),
            "break" => payload.Deserialize<BreakPayload>(JsonOptions)
                ?? throw new ProjectFileException("The break payload is malformed."),
            "continue" => payload.Deserialize<ContinuePayload>(JsonOptions)
                ?? throw new ProjectFileException("The continue payload is malformed."),
            "throw" => payload.Deserialize<ThrowPayload>(JsonOptions)
                ?? throw new ProjectFileException("The throw payload is malformed."),
            "rawCode" => payload.Deserialize<RawCodeFallbackPayload>(JsonOptions)
                ?? throw new ProjectFileException("The raw-code payload is malformed."),
            "" => throw new ProjectFileException("A node payload has no type discriminator."),
            _ => throw new ProjectFileException($"Unsupported payload discriminator '{discriminator}'.")
        };
    }

    private static WorkspaceProjectState GetLegacyWorkspaceState(
        CodeVisorProjectFile dto,
        int schemaVersion)
    {
        WorkspaceProjectState workspace = WorkspaceProjectState.Create(dto.ProjectId);
        if (schemaVersion >= 2)
            return workspace;

        foreach (MethodFileDto method in dto.Types
                     .SelectMany(type => type.Methods ?? []))
        {
            NodeFileDto[] nodes = [.. method.Nodes ?? []];
            if (!nodes.Any(node => node.X != 0 || node.Y != 0))
                continue;

            MethodWorkspaceState methodState = workspace.GetMethod(method.Id);
            foreach (NodeFileDto node in nodes)
                methodState.NodePositions[node.Id] = new WorkspacePoint(node.X, node.Y);
        }
        return workspace;
    }

    private static ScriptProject FromDto(CodeVisorProjectFile dto, string referenceBasePath)
    {
        string[] assemblyReferences = LoadAssemblyReferences(dto.AssemblyReferences, referenceBasePath);
        ScriptProject project = new()
        {
            Name = dto.Name,
            Id = dto.ProjectId
        };
        foreach (string reference in assemblyReferences)
            project.AddAssemblyReference(reference);
        foreach (ProjectTypeFileDto typeDto in dto.Types ?? [])
        {
            TypeDefinition type = new()
            {
                Id = typeDto.Id,
                Namespace = typeDto.Namespace,
                Name = typeDto.Name,
                DeclarationKind = typeDto.DeclarationKind,
                BaseType = typeDto.BaseType
            };
            type.ReplaceInterfaces(typeDto.Interfaces ?? []);
            foreach (EnumValueFileDto enumValueDto in typeDto.EnumValues ?? [])
            {
                EnumValueDefinition enumValue = type.AddEnumValue(enumValueDto.Name);
                enumValue.Id = enumValueDto.Id;
            }
            foreach (MemberFileDto memberDto in typeDto.Members ?? [])
            {
                type.AddMember(memberDto.Kind, memberDto.Name);
                MemberDefinition member = type.Members[^1];
                member.Id = memberDto.Id;
                member.Access = memberDto.Access;
                member.IsStatic = memberDto.IsStatic;
                member.Type = memberDto.Type;
                member.InitializerExpression = memberDto.InitializerExpression;
            }
            foreach (MethodFileDto methodDto in typeDto.Methods ?? [])
            {
                MethodGraph method = new()
                {
                    Id = methodDto.Id,
                    Access = methodDto.Access,
                    IsStatic = methodDto.IsStatic,
                    IsConstructor = methodDto.IsConstructor,
                    ReturnType = methodDto.ReturnType,
                    Name = methodDto.Name
                };
                foreach (ParameterFileDto parameterDto in methodDto.Parameters ?? [])
                {
                    method.AddParameter(new ParameterDefinition
                    {
                        Id = parameterDto.Id,
                        Type = parameterDto.Type,
                        Name = parameterDto.Name
                    });
                }
                foreach (NodeFileDto nodeDto in methodDto.Nodes ?? [])
                {
                    GraphNode node = GraphNode.Create(DeserializePayload(nodeDto.Payload));
                    node.Id = nodeDto.Id;
                    HashSet<(string Name, PortDirection Direction, PortCategory Category)> restoredKeys = [];
                    foreach (PortFileDto portDto in nodeDto.Ports)
                    {
                        var key = (portDto.Name, portDto.Direction, portDto.Category);
                        if (!restoredKeys.Add(key))
                            throw new ProjectFileException(
                                $"Node '{nodeDto.Id}' contains a duplicate port key.");
                        NodePort? port = node.Ports.FirstOrDefault(candidate =>
                            candidate.Name == key.Name &&
                            candidate.Direction == key.Direction &&
                            candidate.Category == key.Category);
                        if (port is null)
                            throw new ProjectFileException(
                                $"Node '{nodeDto.Id}' contains a port key not defined by its payload.");
                        port.Id = portDto.Id;
                    }
                    if (!method.AddNode(node))
                        throw new ProjectFileException(
                            $"Method '{methodDto.Id}' contains more than one entry node.");
                }
                if (!method.Nodes.Any(node => node.Payload is EntryPayload))
                {
                    GraphNode entry = GraphNode.Entry();
                    method.AddNode(entry);
                }
                HashSet<Guid> portIds = [.. method.Nodes.SelectMany(node => node.Ports)
                    .Select(port => port.Id)];
                foreach (EdgeFileDto edgeDto in methodDto.Edges ?? [])
                {
                    if (!portIds.Contains(edgeDto.SourcePortId) ||
                        !portIds.Contains(edgeDto.TargetPortId))
                        throw new ProjectFileException(
                            $"Method '{methodDto.Id}' contains an edge connected to a missing port.");
                    method.AddEdge(new GraphEdge
                    {
                        Id = edgeDto.Id,
                        SourcePortId = edgeDto.SourcePortId,
                        TargetPortId = edgeDto.TargetPortId
                    });
                }
                HashSet<Guid> variableIds = [.. method.Parameters.Select(parameter => parameter.Id)];
                foreach (IDeclaredVariablePayload declaration in method.Nodes
                             .Select(node => node.Payload)
                             .OfType<IDeclaredVariablePayload>())
                {
                    if (declaration.VariableId is not { } variableId ||
                        variableId == Guid.Empty ||
                        !variableIds.Add(variableId))
                        throw new ProjectFileException(
                            $"Method '{methodDto.Id}' contains a missing or duplicated variable identity.");
                }
                VariableIdentityResolver.BindUnambiguousReferences(method);
                type.AddMethod(method);
            }
            project.AddType(type);
        }
        new ProjectTypeResolver(project.Types).BindKnownReferences();
        return project;
    }

    private static string GetSerializedAssemblyReference(string reference, string? projectFilePath)
    {
        string fullPath = Path.GetFullPath(reference);
        if (string.IsNullOrWhiteSpace(projectFilePath))
            return fullPath;

        string projectDirectory = Path.GetDirectoryName(Path.GetFullPath(projectFilePath))
            ?? throw new ProjectFileException("The project file path has no parent directory.");
        return Path.GetRelativePath(projectDirectory, fullPath).Replace('\\', '/');
    }

    private static string[] LoadAssemblyReferences(
        IEnumerable<string> references,
        string referenceBasePath)
    {
        string referenceDirectory = Path.GetDirectoryName(Path.GetFullPath(referenceBasePath))
            ?? throw new ProjectFileException("The project reference base path has no parent directory.");
        string[] fullPaths = references.Select(reference =>
        {
            try
            {
                string path = Path.IsPathRooted(reference)
                    ? reference
                    : Path.Combine(
                        referenceDirectory,
                        reference.Replace('\\', Path.DirectorySeparatorChar)
                            .Replace('/', Path.DirectorySeparatorChar));
                return Path.GetFullPath(path);
            }
            catch (Exception exception) when (
                exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                throw new ProjectFileException(
                    $"Assembly reference path '{reference}' is invalid.",
                    exception);
            }
        }).ToArray();

        foreach (string path in fullPaths)
        {
            if (!File.Exists(path))
                throw new ProjectFileException($"Referenced assembly '{path}' does not exist.");

            try
            {
                ClrTypeResolver.LoadAssemblyReference(path);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or
                    BadImageFormatException or ArgumentException or NotSupportedException)
            {
                throw new ProjectFileException(
                    $"Could not load referenced assembly '{path}'.",
                    exception);
            }
        }

        return fullPaths;
    }
}
