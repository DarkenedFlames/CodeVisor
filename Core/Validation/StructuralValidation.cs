using CodeVisor.Core.Semantics;

namespace CodeVisor.Core.Validation;

public enum DiagnosticSeverity { Warning, Error }

public enum GraphDiagnosticCategory
{
    Structural,
    Identity,
    Compilation
}

public enum GraphDiagnosticImpact
{
    NonBlocking,
    BlocksCodeGeneration
}

public record GraphDiagnostic(
    Guid? NodeId,
    Guid? PortId,
    DiagnosticSeverity Severity,
    string Code,
    string Message,
    GraphDiagnosticCategory Category,
    GraphDiagnosticImpact Impact
);

public interface IStructuralRule
{
    IEnumerable<GraphDiagnostic> Validate(MethodGraph graph);
}

public static class StructuralValidator
{
    public static readonly IReadOnlyList<IStructuralRule> Rules =
    [
        new RequiredInputConnectedRule(),
        new TypeReferenceInputRule(),
        new VariableIdentityRule(),
        new AcyclicGraphRule(),
        new UnreachableNodeRule()
    ];

    public static List<GraphDiagnostic> Validate(MethodGraph graph)
        => [.. Rules.SelectMany(rule => rule.Validate(graph))];
}

// GRAPH001: Required data inputs must have an incoming wire
public class RequiredInputConnectedRule : IStructuralRule
{
    public IEnumerable<GraphDiagnostic> Validate(MethodGraph graph)
    {
        HashSet<Guid> connectedInputIds = graph.ConnectedInputPortIds;

        foreach (GraphNode node in graph.Nodes)
            foreach (NodePort port in node.RequiredInputPorts)
            {
                if (connectedInputIds.Contains(port.Id))
                    continue;

                yield return new GraphDiagnostic(
                    node.Id,
                    port.Id,
                    DiagnosticSeverity.Error,
                    "GRAPH001",
                    $"Required input '{port.Name}' is not connected.",
                    GraphDiagnosticCategory.Structural,
                    GraphDiagnosticImpact.NonBlocking);
            }
    }
}

public sealed class TypeReferenceInputRule : IStructuralRule
{
    public IEnumerable<GraphDiagnostic> Validate(MethodGraph graph)
    {
        foreach (GraphNode node in graph.Nodes)
        {
            PortKey? typeInput = node.Payload switch
            {
                DeclareVariablePayload => DeclareVariablePayload.TypeInput,
                ListLiteralPayload => ListLiteralPayload.TypeInput,
                ArrayLiteralPayload => ArrayLiteralPayload.TypeInput,
                CastPayload => CastPayload.TypeInput,
                IsPayload => IsPayload.Type,
                AsPayload => AsPayload.Type,
                _ => null
            };
            if (typeInput is not { } key ||
                graph.FindSourceNode(node, key) is not { } source ||
                source.Payload is TypeReferencePayload)
                continue;

            yield return new GraphDiagnostic(
                node.Id,
                node.GetPort(key).Id,
                DiagnosticSeverity.Error,
                "GRAPH004",
                "The type input must be connected to a Type Reference node.",
                GraphDiagnosticCategory.Structural,
                GraphDiagnosticImpact.NonBlocking);
        }
    }
}

public sealed class VariableIdentityRule : IStructuralRule
{
    public IEnumerable<GraphDiagnostic> Validate(MethodGraph graph)
    {
        Dictionary<Guid, int> identityCounts = [];
        void AddIdentity(Guid id)
            => identityCounts[id] = identityCounts.GetValueOrDefault(id) + 1;

        foreach (ParameterDefinition parameter in graph.Parameters)
            if (parameter.Id != Guid.Empty)
                AddIdentity(parameter.Id);
        foreach (IDeclaredVariablePayload declaration in graph.Nodes
                     .Select(node => node.Payload)
                     .OfType<IDeclaredVariablePayload>())
            if (declaration.VariableId is { } id && id != Guid.Empty)
                AddIdentity(id);

        foreach (GraphNode node in graph.Nodes)
        {
            if (node.Payload is not IDeclaredVariablePayload declaration)
                continue;
            if (declaration.VariableId is { } id &&
                id != Guid.Empty &&
                identityCounts.GetValueOrDefault(id) == 1)
                continue;

            yield return new GraphDiagnostic(
                node.Id,
                null,
                DiagnosticSeverity.Error,
                "GRAPH006",
                $"Variable declaration '{declaration.DeclaredVariableName}' has an invalid identity.",
                GraphDiagnosticCategory.Identity,
                GraphDiagnosticImpact.NonBlocking);
        }

        foreach (GraphNode node in graph.Nodes)
        {
            if (node.Payload is not IReferencedVariablePayload reference)
                continue;
            if (reference.VariableId is { } variableId &&
                variableId != Guid.Empty &&
                identityCounts.GetValueOrDefault(variableId) == 1)
                continue;

            yield return new GraphDiagnostic(
                node.Id,
                null,
                DiagnosticSeverity.Error,
                "GRAPH005",
                $"Variable reference '{reference.VariableName}' has no valid declaration identity.",
                GraphDiagnosticCategory.Identity,
                GraphDiagnosticImpact.NonBlocking);
        }
    }
}

public sealed class ProjectTypeIdentityRule(
    ProjectTypeResolver resolver,
    string preferredNamespace) : IStructuralRule
{
    public IEnumerable<GraphDiagnostic> Validate(MethodGraph graph)
    {
        foreach (GraphNode node in graph.Nodes)
        {
            if (node.Payload is not IReferencedTypePayload referenced)
                continue;

            foreach (TypeRef reference in referenced.ReferencedTypes)
            {
                ProjectTypeResolution resolution = resolver.Resolve(reference, preferredNamespace);
                bool invalid = reference.ProjectTypeId is not null
                    ? resolution.Status != ProjectTypeResolutionStatus.Resolved
                    : resolution.Status == ProjectTypeResolutionStatus.Ambiguous;
                if (!invalid)
                    continue;

                yield return new GraphDiagnostic(
                    node.Id,
                    null,
                    DiagnosticSeverity.Error,
                    "GRAPH007",
                    reference.ProjectTypeId is null
                        ? $"Project type reference '{reference.Name}' is ambiguous."
                        : $"Project type reference '{reference.Name}' has no matching declaration identity.",
                    GraphDiagnosticCategory.Identity,
                    GraphDiagnosticImpact.NonBlocking);
            }
        }
    }
}

public sealed class ClrTypeIdentityRule : IStructuralRule
{
    public IEnumerable<GraphDiagnostic> Validate(MethodGraph graph)
    {
        foreach (GraphNode node in graph.Nodes)
        {
            if (node.Payload is not IReferencedTypePayload referenced)
                continue;

            foreach (TypeRef reference in referenced.ReferencedTypes)
            {
                ClrTypeResolution resolution = ClrTypeResolver.Resolve(reference);
                bool invalid = reference.ClrTypeIdentity is not null
                    ? resolution.Status != ClrTypeResolutionStatus.Resolved
                    : resolution.Status == ClrTypeResolutionStatus.Ambiguous;
                if (!invalid)
                    continue;

                yield return new GraphDiagnostic(
                    node.Id,
                    null,
                    DiagnosticSeverity.Error,
                    "GRAPH009",
                    reference.ClrTypeIdentity is null
                        ? $"CLR type reference '{reference.Name}' is ambiguous."
                        : $"CLR type reference '{reference.Name}' has no matching metadata identity.",
                    GraphDiagnosticCategory.Identity,
                    GraphDiagnosticImpact.NonBlocking);
            }
        }
    }
}

public sealed class TypeDeclarationIdentityRule(
    IEnumerable<TypeDefinition> projectTypes,
    ProjectTypeResolver resolver) : IStructuralRule
{
    public IEnumerable<GraphDiagnostic> Validate(MethodGraph graph)
    {
        foreach (TypeDefinition type in projectTypes)
        {
            IEnumerable<TypeRef> references = new[] { type.BaseType }
                .OfType<TypeRef>()
                .Concat(type.Interfaces)
                .Concat(type.Members.Select(member => member.Type))
                .Concat(type.Methods.SelectMany(method =>
                    new[] { method.ReturnType }.Concat(method.Parameters.Select(parameter => parameter.Type))));

            foreach (TypeRef reference in references)
            {
                if (reference.ClrTypeIdentity is not null)
                {
                    if (ClrTypeResolver.Resolve(reference).Status != ClrTypeResolutionStatus.Resolved)
                    {
                        yield return new GraphDiagnostic(
                            null,
                            null,
                            DiagnosticSeverity.Error,
                            "GRAPH009",
                            $"CLR type reference '{reference.Name}' has no matching metadata identity.",
                            GraphDiagnosticCategory.Identity,
                            GraphDiagnosticImpact.NonBlocking);
                    }
                    continue;
                }

                ProjectTypeResolution resolution = resolver.Resolve(reference, type.Namespace);
                bool invalid = reference.ProjectTypeId is not null
                    ? resolution.Status != ProjectTypeResolutionStatus.Resolved
                    : resolution.Status == ProjectTypeResolutionStatus.Ambiguous;
                if (invalid)
                {
                    yield return new GraphDiagnostic(
                        null,
                        null,
                        DiagnosticSeverity.Error,
                        "GRAPH007",
                        reference.ProjectTypeId is null
                            ? $"Project type reference '{reference.Name}' is ambiguous."
                            : $"Project type reference '{reference.Name}' has no matching declaration identity.",
                        GraphDiagnosticCategory.Identity,
                        GraphDiagnosticImpact.NonBlocking);
                }
            }
        }
    }
}

public sealed class ProjectSymbolIdentityRule(
    IEnumerable<TypeDefinition> projectTypes) : IStructuralRule
{
    private readonly HashSet<Guid> _memberIds = projectTypes
        .SelectMany(type => type.Members)
        .Select(member => member.Id)
        .ToHashSet();
    private readonly HashSet<Guid> _methodIds = projectTypes
        .SelectMany(type => type.Methods)
        .Select(method => method.Id)
        .ToHashSet();

    public IEnumerable<GraphDiagnostic> Validate(MethodGraph graph)
    {
        foreach (GraphNode node in graph.Nodes)
        {
            Guid? symbolId = node.Payload switch
            {
                InvokeMethodPayload invoke => invoke.MethodId,
                MemberAccessPayload member => member.MemberId,
                SetMemberPayload member => member.MemberId,
                _ => null
            };
            if (symbolId is not { } id)
                continue;

            bool exists = node.Payload is InvokeMethodPayload
                ? _methodIds.Contains(id)
                : _memberIds.Contains(id);
            if (exists)
                continue;

            string kind = node.Payload is InvokeMethodPayload ? "method" : "member";
            yield return new GraphDiagnostic(
                node.Id,
                null,
                DiagnosticSeverity.Error,
                "GRAPH008",
                $"The referenced project {kind} is unavailable.",
                GraphDiagnosticCategory.Identity,
                GraphDiagnosticImpact.NonBlocking);
        }
    }
}

// GRAPH002: Tarjan's SCC cycle detection per PortCategory (Execution & Data)
public class AcyclicGraphRule : IStructuralRule
{
    public IEnumerable<GraphDiagnostic> Validate(MethodGraph graph)
    {
        Dictionary<Guid, (Guid NodeId, PortCategory Category)> portLookup = graph.Nodes
            .SelectMany(n => n.Ports.Select(p => (PortId: p.Id, NodeId: n.Id, Category: p.Category)))
            .ToDictionary(x => x.PortId, x => (x.NodeId, x.Category));

        foreach (PortCategory category in new[] { PortCategory.Execution, PortCategory.Data })
            foreach (Guid cycleNodeId in FindCycleNodes(graph, portLookup, category))
            {
                yield return new GraphDiagnostic(
                    cycleNodeId,
                    null,
                    DiagnosticSeverity.Error,
                    "GRAPH002",
                    $"{category} cycle detected. Wires cannot loop back into upstream nodes.",
                    GraphDiagnosticCategory.Structural,
                    GraphDiagnosticImpact.BlocksCodeGeneration);
            }
    }

    private static HashSet<Guid> FindCycleNodes(
        MethodGraph graph,
        Dictionary<Guid, (Guid NodeId, PortCategory Category)> portLookup,
        PortCategory category)
    {
        Dictionary<Guid, List<Guid>> adjacency = graph.Nodes.ToDictionary(
            n => n.Id,
            _ => new List<Guid>());

        foreach (GraphEdge edge in graph.Edges)
        {
            if (!portLookup.TryGetValue(edge.SourcePortId, out var src) ||
                !portLookup.TryGetValue(edge.TargetPortId, out var dst))
            {
                continue;
            }

            if (src.Category != category || dst.Category != category)
                continue;

            adjacency[src.NodeId].Add(dst.NodeId);
        }

        Dictionary<Guid, int> indices = [];
        Dictionary<Guid, int> lowLinks = [];
        Stack<Guid> stack = [];
        HashSet<Guid> onStack = [];
        HashSet<Guid> cycleNodes = [];
        int index = 0;

        void StrongConnect(Guid id)
        {
            indices[id] = index;
            lowLinks[id] = index;
            index++;

            stack.Push(id);
            onStack.Add(id);

            foreach (Guid next in adjacency[id])
            {
                if (!indices.ContainsKey(next))
                {
                    StrongConnect(next);
                    lowLinks[id] = Math.Min(lowLinks[id], lowLinks[next]);
                }
                else if (onStack.Contains(next))
                {
                    lowLinks[id] = Math.Min(lowLinks[id], indices[next]);
                }
            }

            if (lowLinks[id] != indices[id])
                return;

            List<Guid> component = [];
            Guid current;
            do
            {
                current = stack.Pop();
                onStack.Remove(current);
                component.Add(current);
            }
            while (current != id);

            bool hasSelfLoop = component.Count == 1 && adjacency[id].Contains(id);
            if (component.Count > 1 || hasSelfLoop)
                cycleNodes.UnionWith(component);
        }

        foreach (GraphNode node in graph.Nodes)
        {
            if (!indices.ContainsKey(node.Id))
                StrongConnect(node.Id);
        }

        return cycleNodes;
    }
}

// GRAPH003: Flags nodes unreachable from Entry (both Execution and upstream Data)
public class UnreachableNodeRule : IStructuralRule
{
    public IEnumerable<GraphDiagnostic> Validate(MethodGraph graph)
    {
        GraphNode entry = graph.Entry;

        Dictionary<Guid, (Guid NodeId, PortCategory Category)> portLookup = graph.Nodes
            .SelectMany(n => n.Ports.Select(p => (PortId: p.Id, NodeId: n.Id, Category: p.Category)))
            .ToDictionary(x => x.PortId, x => (x.NodeId, x.Category));

        HashSet<Guid> reachable = [entry.Id];
        HashSet<Guid> executionVisited = [];
        HashSet<Guid> dataVisited = [];
        Queue<(Guid NodeId, bool Execution)> queue = [];

        queue.Enqueue((entry.Id, true));

        while (queue.Count > 0)
        {
            var (id, execution) = queue.Dequeue();

            if (execution && executionVisited.Add(id))
            {
                foreach (GraphEdge edge in graph.Edges)
                {
                    if (portLookup.TryGetValue(edge.SourcePortId, out var src) &&
                        src.NodeId == id &&
                        src.Category == PortCategory.Execution &&
                        portLookup.TryGetValue(edge.TargetPortId, out var dst))
                    {
                        reachable.Add(dst.NodeId);
                        queue.Enqueue((dst.NodeId, true));
                    }
                }
            }

            if (dataVisited.Add(id))
            {
                foreach (GraphEdge edge in graph.Edges)
                {
                    if (portLookup.TryGetValue(edge.TargetPortId, out var dst) &&
                        dst.NodeId == id &&
                        portLookup.TryGetValue(edge.SourcePortId, out var src) &&
                        src.Category == PortCategory.Data)
                    {
                        reachable.Add(src.NodeId);
                        queue.Enqueue((src.NodeId, false));
                    }
                }
            }
        }

        foreach (GraphNode node in graph.Nodes.Where(n => !reachable.Contains(n.Id)))
        {
            yield return new GraphDiagnostic(
                node.Id,
                null,
                DiagnosticSeverity.Warning,
                "GRAPH003",
                "Node is unreachable from Entry and will not generate C# code.",
                GraphDiagnosticCategory.Structural,
                GraphDiagnosticImpact.NonBlocking);
        }
    }
}
