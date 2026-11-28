using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace CodeVisor.Core.Persistence;

public sealed class ProjectFileException(string message, Exception? inner = null) : Exception(message, inner)
{
}

public sealed class CodeVisorProjectFile
{
    public int SchemaVersion { get; set; } = 1;
    public Guid ProjectId { get; set; }
    public string Name { get; set; } = "NewProject";
    public List<ProjectTypeFileDto> Types { get; set; } = [];
}

public sealed class ProjectTypeFileDto
{
    public Guid Id { get; set; }
    public string Namespace { get; set; } = "Generated";
    public string Name { get; set; } = "NewClass";
    public TypeRef? BaseType { get; set; }
    public List<MemberFileDto> Members { get; set; } = [];
    public List<MethodFileDto> Methods { get; set; } = [];
}

public sealed class MemberFileDto
{
    public Guid Id { get; set; }
    public AccessModifier Access { get; set; }
    public MemberKind Kind { get; set; }
    public TypeRef Type { get; set; }
    public string Name { get; set; } = "NewMember";
    public string? InitializerExpression { get; set; }
}

public sealed class MethodFileDto
{
    public Guid Id { get; set; }
    public AccessModifier Access { get; set; }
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
    public float X { get; set; }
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
        Converters = { new JsonStringEnumConverter() }
    };

    public static void Save(ScriptProject project, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        CodeVisorProjectFile dto = ToDto(project);
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        string tempPath = path + ".tmp";
        try
        {
            File.WriteAllText(tempPath, JsonSerializer.Serialize(dto, JsonOptions));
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
            if (schemaVersion is not (0 or 1))
                throw new ProjectFileException($"Unsupported project schema version {schemaVersion}.");

            CodeVisorProjectFile dto = JsonSerializer.Deserialize<CodeVisorProjectFile>(
                root.GetRawText(),
                JsonOptions) ?? throw new ProjectFileException("The project file is empty.");
            ValidateDto(dto);
            return FromDto(dto);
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

    private static CodeVisorProjectFile ToDto(ScriptProject project) => new()
    {
        ProjectId = project.Id,
        Name = project.Name,
        Types = [.. project.Types.Select(type => new ProjectTypeFileDto
        {
            Id = type.Id,
            Namespace = type.Namespace,
            Name = type.Name,
            BaseType = type.BaseType,
            Members = [.. type.Members.Select(member => new MemberFileDto
            {
                Id = member.Id,
                Access = member.Access,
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
            X = node.X,
            Y = node.Y,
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
        dto.Types ??= [];
        foreach (ProjectTypeFileDto type in dto.Types)
        {
            ArgumentNullException.ThrowIfNull(type);
            type.Members ??= [];
            type.Methods ??= [];
            foreach (MethodFileDto method in type.Methods)
            {
                ArgumentNullException.ThrowIfNull(method);
                method.Parameters ??= [];
                method.Nodes ??= [];
                method.Edges ??= [];
                foreach (NodeFileDto node in method.Nodes)
                {
                    ArgumentNullException.ThrowIfNull(node);
                    node.Ports ??= [];
                }
            }
        }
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

    private static ScriptProject FromDto(CodeVisorProjectFile dto)
    {
        ScriptProject project = new()
        {
            Name = dto.Name,
            Id = dto.ProjectId
        };
        foreach (ProjectTypeFileDto typeDto in dto.Types ?? [])
        {
            TypeDefinition type = new()
            {
                Id = typeDto.Id,
                Namespace = typeDto.Namespace,
                Name = typeDto.Name,
                BaseType = typeDto.BaseType
            };
            foreach (MemberFileDto memberDto in typeDto.Members ?? [])
            {
                type.AddMember(memberDto.Kind, memberDto.Name);
                MemberDefinition member = type.Members[^1];
                member.Id = memberDto.Id;
                member.Access = memberDto.Access;
                member.Type = memberDto.Type;
                member.InitializerExpression = memberDto.InitializerExpression;
            }
            foreach (MethodFileDto methodDto in typeDto.Methods ?? [])
            {
                MethodGraph method = new()
                {
                    Id = methodDto.Id,
                    Access = methodDto.Access,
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
                    node.X = nodeDto.X;
                    node.Y = nodeDto.Y;
                    foreach (PortFileDto portDto in nodeDto.Ports)
                    {
                        NodePort? port = node.Ports.FirstOrDefault(candidate =>
                            candidate.Name == portDto.Name &&
                            candidate.Direction == portDto.Direction &&
                            candidate.Category == portDto.Category);
                        port?.Id = portDto.Id;
                    }
                    method.AddNode(node);
                }
                if (!method.Nodes.Any(node => node.Payload is EntryPayload))
                {
                    GraphNode entry = GraphNode.Entry();
                    entry.X = 80;
                    entry.Y = 120;
                    method.AddNode(entry);
                }
                foreach (EdgeFileDto edgeDto in methodDto.Edges ?? [])
                {
                    method.AddEdge(new GraphEdge
                    {
                        Id = edgeDto.Id,
                        SourcePortId = edgeDto.SourcePortId,
                        TargetPortId = edgeDto.TargetPortId
                    });
                }
                method.PruneBrokenEdges();
                type.AddMethod(method);
            }
            project.AddType(type);
        }
        return project;
    }
}
