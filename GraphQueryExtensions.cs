using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using CodeVisor.Core.Model;

namespace CodeVisor.Core.Queries;

public static class GraphQueryExtensions
{
    // ==========================================
    // 1. Predicates
    // ==========================================

    public static bool IsData(this NodePort port) => port.Category is PortCategory.Data;
    public static bool IsExec(this NodePort port) => port.Category is PortCategory.Execution;
    public static bool IsInput(this NodePort port) => port.Direction is PortDirection.Input;
    public static bool IsOutput(this NodePort port) => port.Direction is PortDirection.Output;

    public static bool Matches(this NodePort port, PortKey key)
        => port.Name == key.Name &&
           port.Direction == key.Direction &&
           (key.Category is null || port.Category == key.Category);

    public static bool HasPayload<T>(this GraphNode node) where T : INodePayload
        => node.Payload is T;

    public static bool HasNode<T>(this MethodGraph graph) where T : INodePayload
        => graph.Nodes.Any(n => n.HasPayload<T>());

    public static bool HasEdge(this MethodGraph graph, Guid sourcePortId, Guid targetPortId)
        => graph.Edges.Any(e => e.SourcePortId == sourcePortId && e.TargetPortId == targetPortId);

    public static bool IsConnectedToPort(this GraphEdge edge, Guid portId)
        => edge.SourcePortId == portId || edge.TargetPortId == portId;

    public static bool IsConnectedToPort(this GraphEdge edge, NodePort port)
        => edge.IsConnectedToPort(port.Id);

    public static bool IsConnectedToNode(this GraphEdge edge, GraphNode node)
        => node.Ports.Any(p => edge.IsConnectedToPort(p.Id));

    public static bool IsConnected(this MethodGraph graph, NodePort port)
        => graph.Edges.Any(e => e.IsConnectedToPort(port));

    public static bool IsIncomingEdge(this NodePort targetPort, GraphEdge edge)
        => targetPort.Id == edge.TargetPortId;

    public static bool IsOutgoingEdge(this NodePort sourcePort, GraphEdge edge)
        => sourcePort.Id == edge.SourcePortId;

    public static bool HasIncomingEdge(this MethodGraph graph, GraphNode node, PortKey key)
        => node.TryGetPort(key, out var port) && graph.TryGetIncomingEdge(port, out _);

    public static bool HasOutgoingEdge(this MethodGraph graph, GraphNode node, PortKey key)
        => node.TryGetPort(key, out var port) && graph.TryGetOutgoingEdge(port, out _);

    // ==========================================
    // 2. Optional Queries (TryGet / OrDefault)
    // ==========================================

    public static List<GraphNode> GetAllNodes<T>(this MethodGraph graph) where T : INodePayload
        => graph.Nodes.Where(n => n.HasPayload<T>()).ToList();

    public static List<NodePort> GetAllPorts(this MethodGraph graph)
        => graph.Nodes.SelectMany(n => n.Ports).ToList();

    public static HashSet<Guid> GetAllPortIds(this MethodGraph graph)
        => graph.GetAllPorts().Select(p => p.Id).ToHashSet();

    public static bool TryGetNode<T>(
        this MethodGraph graph,
        [NotNullWhen(true)] out GraphNode? node) where T : INodePayload
    {
        node = graph.Nodes.FirstOrDefault(n => n.HasPayload<T>());
        return node is not null;
    }

    public static GraphNode GetNode<T>(this MethodGraph graph) where T : INodePayload
        => graph.Nodes.First(n => n.HasPayload<T>());

    public static NodePort? GetPortOrDefault(this GraphNode node, PortKey key)
        => node.Ports.FirstOrDefault(p => p.Matches(key));

    public static bool TryGetPort(
        this GraphNode node,
        PortKey key,
        [NotNullWhen(true)] out NodePort? port)
    {
        port = node.GetPortOrDefault(key);
        return port is not null;
    }

    public static bool TryGetIncomingEdge(
        this MethodGraph graph,
        NodePort targetPort,
        [NotNullWhen(true)] out GraphEdge? edge)
    {
        edge = graph.Edges.FirstOrDefault(targetPort.IsIncomingEdge);
        return edge is not null;
    }

    public static bool TryGetOutgoingEdge(
        this MethodGraph graph,
        NodePort sourcePort,
        [NotNullWhen(true)] out GraphEdge? edge)
    {
        edge = graph.Edges.FirstOrDefault(sourcePort.IsOutgoingEdge);
        return edge is not null;
    }

    public static GraphNode? GetTargetNodeOrDefault(
        this MethodGraph graph,
        GraphNode sourceNode,
        PortKey outputKey)
    {
        if (!sourceNode.TryGetPort(outputKey, out var port) ||
            !graph.TryGetOutgoingEdge(port, out var edge))
        {
            return null;
        }

        return graph.GetOwningNode(edge.TargetPortId);
    }

    public static bool TryGetTargetNode(
        this MethodGraph graph,
        GraphNode sourceNode,
        PortKey outputKey,
        [NotNullWhen(true)] out GraphNode? targetNode)
    {
        targetNode = graph.GetTargetNodeOrDefault(sourceNode, outputKey);
        return targetNode is not null;
    }

    public static GraphNode? GetSourceNodeOrDefault(
        this MethodGraph graph,
        GraphNode targetNode,
        PortKey inputKey)
    {
        if (!targetNode.TryGetPort(inputKey, out var port) ||
            !graph.TryGetIncomingEdge(port, out var edge))
        {
            return null;
        }

        return graph.GetOwningNode(edge.SourcePortId);
    }

    public static bool TryGetSourceNode(
        this MethodGraph graph,
        GraphNode targetNode,
        PortKey inputKey,
        [NotNullWhen(true)] out GraphNode? sourceNode)
    {
        sourceNode = graph.GetSourceNodeOrDefault(targetNode, inputKey);
        return sourceNode is not null;
    }

    // ==========================================
    // 3. Invariant Queries (Direct Get — Throws on Bug)
    // ==========================================

    public static GraphNode GetNode(this MethodGraph graph, Guid id)
        => graph.Nodes.First(n => n.Id == id);

    public static NodePort GetPort(this MethodGraph graph, Guid portId)
        => graph.Nodes.SelectMany(n => n.Ports).First(p => p.Id == portId);

    public static NodePort GetPort(this GraphNode node, PortKey key)
        => node.Ports.First(p => p.Matches(key));

    public static GraphNode GetOwningNode(this MethodGraph graph, Guid portId)
        => graph.Nodes.First(n => n.Ports.Any(p => p.Id == portId));

    public static HashSet<Guid> GetConnectedInputPortIds(this MethodGraph graph)
        => graph.Edges.Select(e => e.TargetPortId).ToHashSet();

    public static IEnumerable<NodePort> GetRequiredInputPorts(this GraphNode node)
        => node.Ports.Where(p => p.IsInput() && p.IsRequired);
}
