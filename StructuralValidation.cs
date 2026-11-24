namespace CodeVisor.Core.Validation;

public enum DiagnosticSeverity { Warning, Error }

public record GraphDiagnostic(
    Guid? NodeId,
    Guid? PortId,
    DiagnosticSeverity Severity,
    string Code,
    string Message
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
        new AcyclicGraphRule(),
        new UnreachableNodeRule()
    ];

    public static List<GraphDiagnostic> Validate(MethodGraph graph)
        => Rules.SelectMany(rule => rule.Validate(graph)).ToList();
}

// GRAPH001: Required data inputs must have an incoming wire
public class RequiredInputConnectedRule : IStructuralRule
{
    public IEnumerable<GraphDiagnostic> Validate(MethodGraph graph)
    {
        HashSet<Guid> connectedInputIds = graph.GetConnectedInputPortIds();

        foreach (GraphNode node in graph.Nodes)
            foreach (NodePort port in node.GetRequiredInputPorts())
            {
                if (connectedInputIds.Contains(port.Id))
                    continue;

                yield return new GraphDiagnostic(
                    node.Id,
                    port.Id,
                    DiagnosticSeverity.Error,
                    "GRAPH001",
                    $"Required input '{port.Name}' is not connected.");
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
                    $"{category} cycle detected. Wires cannot loop back into upstream nodes.");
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
        if (!graph.TryGetNode<EntryPayload>(out var entry))
            yield break;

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
                "Node is unreachable from Entry and will not generate C# code.");
        }
    }
}
