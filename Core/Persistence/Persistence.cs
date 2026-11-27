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
    public required INodePayload Payload { get; set; }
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
            CodeVisorProjectFile? dto = JsonSerializer.Deserialize<CodeVisorProjectFile>(json, JsonOptions) ?? throw new ProjectFileException("The project file is empty.");
            if (dto.SchemaVersion != 1)
                throw new ProjectFileException($"Unsupported project schema version {dto.SchemaVersion}.");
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
            Payload = node.Payload,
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

    private static ScriptProject FromDto(CodeVisorProjectFile dto)
    {
        ScriptProject project = new()
        {
            Name = dto.Name,
            Id = dto.ProjectId
        };
        foreach (ProjectTypeFileDto typeDto in dto.Types)
        {
            TypeDefinition type = new()
            {
                Id = typeDto.Id,
                Namespace = typeDto.Namespace,
                Name = typeDto.Name,
                BaseType = typeDto.BaseType
            };
            foreach (MemberFileDto memberDto in typeDto.Members)
            {
                type.AddMember(memberDto.Kind, memberDto.Name);
                MemberDefinition member = type.Members[^1];
                member.Id = memberDto.Id;
                member.Access = memberDto.Access;
                member.Type = memberDto.Type;
                member.InitializerExpression = memberDto.InitializerExpression;
            }
            foreach (MethodFileDto methodDto in typeDto.Methods)
            {
                MethodGraph method = new()
                {
                    Id = methodDto.Id,
                    Access = methodDto.Access,
                    IsConstructor = methodDto.IsConstructor,
                    ReturnType = methodDto.ReturnType,
                    Name = methodDto.Name
                };
                foreach (ParameterFileDto parameterDto in methodDto.Parameters)
                {
                    method.AddParameter(new ParameterDefinition
                    {
                        Id = parameterDto.Id,
                        Type = parameterDto.Type,
                        Name = parameterDto.Name
                    });
                }
                foreach (NodeFileDto nodeDto in methodDto.Nodes)
                {
                    GraphNode node = GraphNode.Create(nodeDto.Payload);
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
                foreach (EdgeFileDto edgeDto in methodDto.Edges)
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
