using Microsoft.CodeAnalysis.CSharp;

namespace CodeVisor.Core.Model;

using System.Diagnostics.CodeAnalysis;

public partial class MethodGraph
{
    public GraphNode Entry => Nodes.First(node => node.Payload is EntryPayload);
    public GraphNode GetNode(Guid nodeId) => Nodes.First(node => node.Id == nodeId);
    public NodePort GetPort(Guid portId) =>
        Nodes.SelectMany(node => node.Ports).First(port => port.Id == portId);
    public HashSet<Guid> ConnectedInputPortIds =>
        [.. Edges.Select(edge => edge.TargetPortId)];
    public bool HasIncomingEdge(GraphNode node, PortKey key)
    {
        NodePort port = node.GetPort(key);
        return Edges.Any(edge => edge.TargetPortId == port.Id);
    }
    public int PruneBrokenEdges()
    {
        HashSet<Guid> portIds = [.. Nodes.SelectMany(node => node.Ports).Select(port => port.Id)];
        GraphEdge[] broken = [.. Edges.Where(edge =>
            !portIds.Contains(edge.SourcePortId) || !portIds.Contains(edge.TargetPortId))];
        foreach (GraphEdge edge in broken)
            RemoveEdge(edge);
        return broken.Length;
    }
    public GraphNode GetOwningNode(Guid portId) =>
        Nodes.First(node => node.Ports.Any(port => port.Id == portId));

    public GraphNode? FindTargetNode(GraphNode source, PortKey outputKey)
    {
        NodePort port = source.GetPort(outputKey);
        GraphEdge? edge = Edges.FirstOrDefault(candidate => candidate.SourcePortId == port.Id);
        return edge is null ? null : GetOwningNode(edge.TargetPortId);
    }

    public GraphNode? FindSourceNode(GraphNode target, PortKey inputKey)
    {
        NodePort port = target.GetPort(inputKey);
        GraphEdge? edge = Edges.FirstOrDefault(candidate => candidate.TargetPortId == port.Id);
        return edge is null ? null : GetOwningNode(edge.SourcePortId);
    }

    public bool CanConnect(Guid portAId, Guid portBId)
        => TryNormalizeConnection(portAId, portBId, out _, out _);

    public bool TryConnect(
        Guid portAId,
        Guid portBId,
        [NotNullWhen(true)] out GraphEdge? edge)
    {
        edge = null;
        if (!TryNormalizeConnection(portAId, portBId, out NodePort? source, out NodePort? target))
            return false;

        if (target.Category == PortCategory.Data)
            RemoveEdges(candidate => candidate.TargetPortId == target.Id);
        if (source.Category == PortCategory.Execution)
            RemoveEdges(candidate => candidate.SourcePortId == source.Id);

        edge = new GraphEdge
        {
            SourcePortId = source.Id,
            TargetPortId = target.Id
        };
        AddEdge(edge);
        return true;
    }

    private bool TryNormalizeConnection(
        Guid portAId,
        Guid portBId,
        [NotNullWhen(true)] out NodePort? sourcePort,
        [NotNullWhen(true)] out NodePort? targetPort)
    {
        sourcePort = null;
        targetPort = null;
        if (portAId == portBId)
            return false;

        NodePort? portA = Nodes.SelectMany(node => node.Ports).FirstOrDefault(port => port.Id == portAId);
        NodePort? portB = Nodes.SelectMany(node => node.Ports).FirstOrDefault(port => port.Id == portBId);
        if (portA is null || portB is null ||
            portA.Direction == portB.Direction ||
            portA.Category != portB.Category)
            return false;

        (sourcePort, targetPort) = portA.Direction == PortDirection.Output
            ? (portA, portB)
            : (portB, portA);
        Guid sourceNodePortId = sourcePort.Id;
        Guid targetNodePortId = targetPort.Id;

        GraphNode sourceNode = GetOwningNode(sourcePort.Id);
        GraphNode targetNode = GetOwningNode(targetPort.Id);
        if (sourceNode.Id == targetNode.Id ||
            Edges.Any(edge => edge.SourcePortId == sourceNodePortId && edge.TargetPortId == targetNodePortId))
            return false;

        return !WouldCreateCycle(sourceNode.Id, targetNode.Id, sourcePort, targetPort);
    }

    private bool WouldCreateCycle(
        Guid sourceNodeId,
        Guid targetNodeId,
        NodePort sourcePort,
        NodePort targetPort)
    {
        HashSet<Guid> visited = [targetNodeId];
        Queue<Guid> queue = new([targetNodeId]);
        while (queue.Count > 0)
        {
            Guid current = queue.Dequeue();
            if (current == sourceNodeId)
                return true;

            foreach (GraphEdge edge in Edges)
            {
                NodePort source = GetPort(edge.SourcePortId);
                NodePort target = GetPort(edge.TargetPortId);
                if (
                    source.Category != sourcePort.Category ||
                    target.Category != targetPort.Category)
                    continue;

                GraphNode sourceNode = GetOwningNode(source.Id);
                GraphNode targetNode = GetOwningNode(target.Id);
                if (sourceNode.Id == current && visited.Add(targetNode.Id))
                    queue.Enqueue(targetNode.Id);
            }
        }
        return false;
    }
    public bool DeleteNode(Guid nodeId)
    {
        GraphNode? node = Nodes.FirstOrDefault(candidate => candidate.Id == nodeId);
        if (node is null || node.Payload is EntryPayload)
            return false;

        RemoveEdges(edge => edge.IsConnectedToNode(node));
        return RemoveNode(node);
    }

    public bool DeleteEdge(Guid edgeId) => RemoveEdges(edge => edge.Id == edgeId);

    public bool DisconnectPort(Guid portId) => RemoveEdges(edge => edge.IsConnectedToPort(portId));

    public void ApplySpineLayout(
        float execStepX = 340f,
        float branchStepY = 200f,
        float dataOffsetX = -260f,
        float dataStepY = 100f)
    {
        GraphNode entry = Entry;
        HashSet<Guid> positioned = [];
        float nextBranchY = 0f;

        void LayoutExecChain(GraphNode node, float x, float y)
        {
            if (!positioned.Add(node.Id))
                return;
            node.X = x;
            node.Y = y;
            LayoutDataInputs(node, x + dataOffsetX, y - 40f);

            List<NodePort> execOuts = [.. node.Ports.Where(port =>
                port.Category == PortCategory.Execution &&
                port.Direction == PortDirection.Output)];
            for (int i = 0; i < execOuts.Count; i++)
            {
                PortKey outKey = new(execOuts[i].Name, PortDirection.Output, PortCategory.Execution);
                if (FindTargetNode(node, outKey) is not { } next)
                    continue;
                float branchY = i == 0 ? y : (nextBranchY += branchStepY);
                LayoutExecChain(next, x + execStepX, branchY);
            }
        }

        void LayoutDataInputs(GraphNode consumer, float x, float startY)
        {
            float currentY = startY;
            foreach (NodePort port in consumer.Ports.Where(port =>
                         port.Category == PortCategory.Data &&
                         port.Direction == PortDirection.Input))
            {
                PortKey key = new(port.Name, PortDirection.Input, PortCategory.Data);
                if (FindSourceNode(consumer, key) is not { } source ||
                    !positioned.Add(source.Id))
                    continue;

                source.X = x;
                source.Y = currentY;
                LayoutDataInputs(source, x + dataOffsetX, currentY);
                currentY += dataStepY;
            }
        }

        LayoutExecChain(entry, 80f, 120f);
        float orphanX = 80f;
        float orphanY = nextBranchY + 320f;
        foreach (GraphNode orphan in Nodes.Where(node => !positioned.Contains(node.Id)))
        {
            orphan.X = orphanX;
            orphan.Y = orphanY;
            orphanX += execStepX;
        }
    }

    public bool ReplaceNodePayload(Guid nodeId, INodePayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        GraphNode? node = Nodes.FirstOrDefault(candidate => candidate.Id == nodeId);
        if (node is null)
            return false;

        HashSet<Guid> previousPortIds = [.. node.Ports.Select(port => port.Id)];
        node.ReplacePayload(payload);
        foreach (Guid removedPortId in previousPortIds.Except(node.Ports.Select(port => port.Id)))
            DisconnectPort(removedPortId);
        return true;
    }

    public bool SetCollectionItemCount(Guid nodeId, int itemCount)
    {
        if (itemCount < 0)
            return false;
        GraphNode? node = Nodes.FirstOrDefault(candidate => candidate.Id == nodeId);
        if (node is null || node.Payload is not ICollectionPayload collection)
            return false;
        return ReplaceNodePayload(nodeId, collection.WithCollectionItemCount(itemCount));
    }

    public void SynchronizeReturnNodes()
    {
        bool hasReturnValue = ReturnType != TypeRef.Void;
        foreach (GraphNode node in Nodes.Where(candidate => candidate.Payload is ReturnPayload))
            ReplaceNodePayload(node.Id, new ReturnPayload(hasReturnValue));
    }

    public bool TrySetNodeSetting(
        Guid nodeId,
        string value,
        out string normalizedValue,
        out string errorMessage)
    {
        normalizedValue = string.Empty;
        errorMessage = string.Empty;
        GraphNode? node = Nodes.FirstOrDefault(candidate => candidate.Id == nodeId);
        if (node?.Payload is not IEditableSettingPayload setting)
        {
            errorMessage = "The selected node does not have an editable setting.";
            return false;
        }

        normalizedValue = setting.SettingKind is NodeSettingKind.CSharpStatement or NodeSettingKind.CSharpExpression
            ? value
            : value.Trim();

        bool valid = setting.SettingKind switch
        {
            NodeSettingKind.Identifier => SyntaxFacts.IsValidIdentifier(normalizedValue),
            NodeSettingKind.TypeName => TypeNameValidationModel.IsValid(normalizedValue),
            NodeSettingKind.CSharpStatement => IsValidCode(normalizedValue, true),
            NodeSettingKind.CSharpExpression => IsValidCode(normalizedValue, false),
            _ => false
        };
        if (!valid)
        {
            errorMessage = $"'{value}' is not valid for this node's setting.";
            return false;
        }

        return ReplaceNodePayload(nodeId, setting.WithSettingValue(normalizedValue));
    }

    public bool TrySetLiteralValue(
        Guid nodeId,
        string editorValue,
        out string rawLiteral,
        out string errorMessage)
    {
        rawLiteral = string.Empty;
        errorMessage = string.Empty;
        GraphNode? node = Nodes.FirstOrDefault(candidate => candidate.Id == nodeId);
        if (node?.Payload is not ILiteralValuePayload literal || literal.LiteralType is not TypeRef type)
        {
            errorMessage = "The selected node is not a literal.";
            return false;
        }
        if (!LiteralValue.TryFormat(type, editorValue, out rawLiteral))
        {
            errorMessage = $"'{editorValue}' is not a valid {type} literal.";
            return false;
        }
        return ReplaceNodePayload(nodeId, literal.WithLiteralRawValue(rawLiteral));
    }

    private static bool IsValidCode(string code, bool isStatement)
    {
        if (string.IsNullOrWhiteSpace(code))
            return false;
        Microsoft.CodeAnalysis.SyntaxNode syntax = isStatement
            ? SyntaxFactory.ParseStatement(code)
            : SyntaxFactory.ParseExpression(code);
        return !syntax.IsMissing && !syntax.ContainsDiagnostics;
    }
}

internal static class TypeNameValidationModel
{
    public static bool IsValid(string typeName)
        => !string.IsNullOrWhiteSpace(typeName) &&
           typeName != "void" &&
           !SyntaxFactory.ParseTypeName(typeName).ContainsDiagnostics;
}
