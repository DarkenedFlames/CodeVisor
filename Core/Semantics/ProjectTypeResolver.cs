using CodeVisor.Core.Model;

namespace CodeVisor.Core.Semantics;

public enum ProjectTypeResolutionStatus
{
    Resolved,
    NotFound,
    Ambiguous
}

public sealed record ProjectTypeResolution(
    ProjectTypeResolutionStatus Status,
    TypeDefinition? Type = null);

public sealed class ProjectTypeResolver(IEnumerable<TypeDefinition> projectTypes)
{
    private readonly IEnumerable<TypeDefinition> _projectTypes =
        projectTypes ?? throw new ArgumentNullException(nameof(projectTypes));

    public ProjectTypeResolution Resolve(TypeRef reference, string? preferredNamespace = null)
    {
        if (reference.ProjectTypeId is { } projectTypeId)
            return Match(type => type.Id == projectTypeId);
        if (reference.ClrTypeIdentity is not null)
            return new(ProjectTypeResolutionStatus.NotFound);

        string name = reference.Name.Trim();
        if (name.Length == 0)
            return new(ProjectTypeResolutionStatus.NotFound);

        if (name.Contains('.', StringComparison.Ordinal))
            return Match(type => GetFullName(type) == name);

        if (!string.IsNullOrWhiteSpace(preferredNamespace))
        {
            ProjectTypeResolution preferred = Match(type =>
                type.Namespace == preferredNamespace && type.Name == name);
            if (preferred.Status != ProjectTypeResolutionStatus.NotFound)
                return preferred;
        }

        return Match(type => type.Name == name);
    }

    public TypeRef BindIdentity(TypeRef reference, string? preferredNamespace = null)
    {
        if (reference.ProjectTypeId is not null || reference.ClrTypeIdentity is not null)
            return reference;

        ProjectTypeResolution resolution = Resolve(reference, preferredNamespace);
        if (resolution.Type is not { } type)
            return resolution.Status == ProjectTypeResolutionStatus.NotFound
                ? ClrTypeResolver.BindIdentity(reference)
                : reference;
        if (!reference.Name.Contains('.', StringComparison.Ordinal) &&
            !string.Equals(type.Namespace, preferredNamespace, StringComparison.Ordinal))
            return reference;
        return reference with { ProjectTypeId = type.Id };
    }

    public void BindKnownReferences()
    {
        foreach (TypeDefinition type in _projectTypes)
        {
            if (type.BaseType is { } baseType)
                type.BaseType = BindIdentity(baseType, type.Namespace);
            foreach (MemberDefinition member in type.Members)
                member.Type = BindIdentity(member.Type, type.Namespace);

            foreach (MethodGraph method in type.Methods)
            {
                method.ReturnType = BindIdentity(method.ReturnType, type.Namespace);
                foreach (ParameterDefinition parameter in method.Parameters)
                    parameter.Type = BindIdentity(parameter.Type, type.Namespace);

                foreach (GraphNode node in method.Nodes)
                {
                    if (node.Payload is not IReferencedTypePayload referenced)
                        continue;

                    INodePayload updated = node.Payload;
                    foreach (TypeRef reference in referenced.ReferencedTypes)
                    {
                        TypeRef bound = BindIdentity(reference, type.Namespace);
                        if (bound != reference)
                            updated = updated.ReplaceTypeReference(reference, bound);
                    }
                    if (updated != node.Payload)
                        method.ReplaceNodePayload(node.Id, updated);
                }
            }
        }
    }

    private ProjectTypeResolution Match(Func<TypeDefinition, bool> predicate)
    {
        TypeDefinition[] matches = [.. _projectTypes.Where(predicate)];
        return matches.Length switch
        {
            0 => new(ProjectTypeResolutionStatus.NotFound),
            1 => new(ProjectTypeResolutionStatus.Resolved, matches[0]),
            _ => new(ProjectTypeResolutionStatus.Ambiguous)
        };
    }

    private static string GetFullName(TypeDefinition type)
        => string.IsNullOrWhiteSpace(type.Namespace)
            ? type.Name
            : $"{type.Namespace}.{type.Name}";
}
