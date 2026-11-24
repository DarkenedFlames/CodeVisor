using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using CodeVisor.Core.Model;
using CodeVisor.Core.Queries;

namespace CodeVisor.Core.Mutation;

// UI use only; passed Ids or references must originate from the graph
public static class GraphFactory
{
    public static MethodGraph CreateMethodGraph(
        string name,
        TypeRef returnType,
        AccessModifier access = AccessModifier.Public,
        bool isConstructor = false)
    {
        MethodGraph graph = new()
        {
            Name = name,
            ReturnType = returnType,
            Access = access,
            IsConstructor = isConstructor
        };

        // Guaranteed exactly one entry point
        GraphNode entry = NodeFactory.CreateEntry();
        entry.X = 80;
        entry.Y = 120;
        graph.AddNode(entry);
        return graph;
    }

    // Public mutation extension API
    // No need to check for entries; UI won't list them as an option
    public static void AddNode(this MethodGraph graph, GraphNode node)
        => graph.Nodes.Add(node);

    // No need to check for entries; UI will block deleting the entry node
    public static void DeleteNode(this MethodGraph graph, Guid nodeId)
    {
        GraphNode node = graph.GetNode(nodeId);
        graph.Edges.RemoveAll(e => e.IsConnectedToNode(node));
        graph.Nodes.Remove(node);
    }

    public static bool CanConnect(this MethodGraph graph, Guid portAId, Guid portBId)
        => graph.TryNormalizeConnection(portAId, portBId, out _, out _);

    public static bool TryConnect(
        this MethodGraph graph,
        Guid portAId,
        Guid portBId,
        [NotNullWhen(true)] out GraphEdge? edge)
    {
        edge = null;

        if (!graph.TryNormalizeConnection(portAId, portBId, out var sourcePort, out var targetPort))
            return false;

        RemoveReplacedEdges(graph.Edges, sourcePort, targetPort);

        edge = new GraphEdge
        {
            SourcePortId = sourcePort.Id,
            TargetPortId = targetPort.Id
        };

        graph.Edges.Add(edge);
        return true;
    }

    public static bool DisconnectPort(this MethodGraph graph, Guid portId)
        => graph.Edges.RemoveAll(e => e.IsConnectedToPort(portId)) > 0;

    public static bool DeleteEdge(this MethodGraph graph, Guid edgeId)
        => graph.Edges.RemoveAll(e => e.Id == edgeId) > 0;

    // Deserialization boundary sanitizer only
    public static int PruneBrokenEdges(this MethodGraph graph)
    {
        HashSet<Guid> portIds = graph.GetAllPortIds();
        return graph.Edges.RemoveAll(e =>
            !portIds.Contains(e.SourcePortId) || !portIds.Contains(e.TargetPortId));
    }

    public static void ApplySpineLayout(
        this MethodGraph graph,
        float execStepX = 340f,
        float branchStepY = 200f,
        float dataOffsetX = -260f,
        float dataStepY = 100f)
    {
        GraphNode entry = graph.GetNode<EntryPayload>();

        HashSet<Guid> positioned = [];
        float nextBranchY = 0f;

        void LayoutExecChain(GraphNode node, float x, float y)
        {
            if (!positioned.Add(node.Id))
                return;

            node.X = x;
            node.Y = y;

            // Place upstream data tree to the left and slightly above/below this node
            LayoutDataInputs(node, x + dataOffsetX, y - 40f);

            // Follow all outgoing execution ports in port order
            List<NodePort> execOuts = node.Ports.Where(p => p.IsExec() && p.IsOutput()).ToList();

            for (int i = 0; i < execOuts.Count; i++)
            {
                PortKey outKey = new(execOuts[i].Name, PortDirection.Output, PortCategory.Execution);
                if (!graph.TryGetTargetNode(node, outKey, out var nextNode))
                    continue;

                float branchY = i == 0 ? y : (nextBranchY += branchStepY);
                LayoutExecChain(nextNode, x + execStepX, branchY);
            }
        }

        void LayoutDataInputs(GraphNode consumer, float x, float startY)
        {
            List<NodePort> dataIns = consumer.Ports.Where(p => p.IsData() && p.IsInput()).ToList();
            float currentY = startY;

            foreach (NodePort port in dataIns)
            {
                PortKey inKey = new(port.Name, PortDirection.Input, PortCategory.Data);
                if (!graph.TryGetSourceNode(consumer, inKey, out var sourceNode))
                    continue;

                if (positioned.Add(sourceNode.Id))
                {
                    sourceNode.X = x;
                    sourceNode.Y = currentY;
                    LayoutDataInputs(sourceNode, x + dataOffsetX, currentY);
                    currentY += dataStepY;
                }
            }
        }

        LayoutExecChain(entry, x: 80f, y: 120f);

        // Place any disconnected nodes neatly along the bottom
        float orphanX = 80f;
        float orphanY = nextBranchY + 320f;

        foreach (GraphNode orphan in graph.Nodes.Where(n => !positioned.Contains(n.Id)))
        {
            orphan.X = orphanX;
            orphan.Y = orphanY;
            orphanX += execStepX;
        }
    }

    // ==========================================
    // Internal Helpers
    // ==========================================

    private static void RemoveReplacedEdges(List<GraphEdge> edges, NodePort sourcePort, NodePort targetPort)
    {
        if (targetPort.IsData())
            edges.RemoveAll(e => e.IsConnectedToPort(targetPort));

        if (sourcePort.IsExec())
            edges.RemoveAll(e => e.IsConnectedToPort(sourcePort));
    }

    // True if the ports can share an edge; provides final oriented ports
    private static bool TryNormalizeConnection(
        this MethodGraph graph,
        Guid portAId,
        Guid portBId,
        [NotNullWhen(true)] out NodePort? sourcePort,
        [NotNullWhen(true)] out NodePort? targetPort)
    {
        sourcePort = null;
        targetPort = null;

        if (portAId == portBId)
            return false;

        NodePort portA = graph.GetPort(portAId);
        NodePort portB = graph.GetPort(portBId);

        if (portA.Direction == portB.Direction || portA.Category != portB.Category)
            return false;

        (sourcePort, targetPort) = portA.IsOutput()
            ? (portA, portB)
            : (portB, portA);

        Guid sourceNodeId = graph.GetOwningNode(sourcePort.Id).Id;
        Guid targetNodeId = graph.GetOwningNode(targetPort.Id).Id;

        if (sourceNodeId == targetNodeId || graph.HasEdge(sourcePort.Id, targetPort.Id))
            return false;

        return !WouldCreateCycle(graph, sourceNodeId, targetNodeId, sourcePort, targetPort);
    }

    private static bool WouldCreateCycle(
        MethodGraph graph,
        Guid sourceNodeId,
        Guid targetNodeId,
        NodePort sourcePort,
        NodePort targetPort)
    {
        List<GraphEdge> simulatedEdges = [.. graph.Edges];
        RemoveReplacedEdges(simulatedEdges, sourcePort, targetPort);

        Dictionary<Guid, (Guid NodeId, PortCategory Category)> portLookup = graph.Nodes
            .SelectMany(n => n.Ports.Select(p => (PortId: p.Id, NodeId: n.Id, Category: p.Category)))
            .ToDictionary(x => x.PortId, x => (x.NodeId, x.Category));

        PortCategory category = sourcePort.Category;
        HashSet<Guid> visited = [targetNodeId];
        Queue<Guid> queue = new([targetNodeId]);

        while (queue.Count > 0)
        {
            Guid current = queue.Dequeue();
            if (current == sourceNodeId)
                return true;

            foreach (GraphEdge edge in simulatedEdges)
            {
                if (!portLookup.TryGetValue(edge.SourcePortId, out var src) ||
                    src.Category != category ||
                    src.NodeId != current)
                {
                    continue;
                }

                if (portLookup.TryGetValue(edge.TargetPortId, out var dst) &&
                    visited.Add(dst.NodeId))
                {
                    queue.Enqueue(dst.NodeId);
                }
            }
        }

        return false;
    }
}
