using Microsoft.CodeAnalysis.CSharp;

namespace CodeVisor.Core.Model;

using System.Diagnostics.CodeAnalysis;

public partial class MethodGraph
{
    public GraphNode Entry => Nodes.First(node => node.Payload is EntryPayload);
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
        NodePort? port = source.Ports.FirstOrDefault(candidate => candidate.Matches(outputKey));
        if (port is null)
            return null;
        GraphEdge? edge = Edges.FirstOrDefault(candidate => candidate.SourcePortId == port.Id);
        return edge is null ? null : GetOwningNode(edge.TargetPortId);
    }

    public GraphNode? FindSourceNode(GraphNode target, PortKey inputKey)
    {
        NodePort? port = target.Ports.FirstOrDefault(candidate => candidate.Matches(inputKey));
        if (port is null)
            return null;
        GraphEdge? edge = Edges.FirstOrDefault(candidate => candidate.TargetPortId == port.Id);
        return edge is null ? null : GetOwningNode(edge.SourcePortId);
    }

    public bool TryConnect(
        Guid portAId,
        Guid portBId,
        [NotNullWhen(true)] out GraphEdge? edge)
        => TryConnect(portAId, portBId, out edge, out _);

    public bool TryConnect(
        Guid portAId,
        Guid portBId,
        [NotNullWhen(true)] out GraphEdge? edge,
        out ConnectionFailureReason failureReason)
    {
        edge = null;
        if (!TryNormalizeConnection(
                portAId,
                portBId,
                out NodePort? source,
                out NodePort? target,
                out failureReason))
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
        failureReason = ConnectionFailureReason.None;
        return true;
    }

    private bool TryNormalizeConnection(
        Guid portAId,
        Guid portBId,
        [NotNullWhen(true)] out NodePort? sourcePort,
        [NotNullWhen(true)] out NodePort? targetPort,
        out ConnectionFailureReason failureReason)
    {
        sourcePort = null;
        targetPort = null;
        if (portAId == portBId)
        {
            failureReason = ConnectionFailureReason.SamePort;
            return false;
        }

        NodePort? portA = Nodes.SelectMany(node => node.Ports).FirstOrDefault(port => port.Id == portAId);
        NodePort? portB = Nodes.SelectMany(node => node.Ports).FirstOrDefault(port => port.Id == portBId);
        if (portA is null || portB is null)
        {
            failureReason = ConnectionFailureReason.MissingPort;
            return false;
        }
        if (portA.Direction == portB.Direction)
        {
            failureReason = ConnectionFailureReason.DirectionMismatch;
            return false;
        }
        if (portA.Category != portB.Category)
        {
            failureReason = ConnectionFailureReason.CategoryMismatch;
            return false;
        }

        (sourcePort, targetPort) = portA.Direction == PortDirection.Output
            ? (portA, portB)
            : (portB, portA);
        Guid sourceNodePortId = sourcePort.Id;
        Guid targetNodePortId = targetPort.Id;

        GraphNode sourceNode = GetOwningNode(sourcePort.Id);
        GraphNode targetNode = GetOwningNode(targetPort.Id);
        if (sourceNode.Id == targetNode.Id)
        {
            failureReason = ConnectionFailureReason.SameNode;
            return false;
        }
        if (Edges.Any(edge => edge.SourcePortId == sourceNodePortId && edge.TargetPortId == targetNodePortId))
        {
            failureReason = ConnectionFailureReason.DuplicateConnection;
            return false;
        }

        if (WouldCreateCycle(sourceNode.Id, targetNode.Id, sourcePort, targetPort))
        {
            failureReason = ConnectionFailureReason.WouldCreateCycle;
            return false;
        }

        failureReason = ConnectionFailureReason.None;
        return true;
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

    public IReadOnlyDictionary<Guid, (float X, float Y)> CalculateSpineLayout(
        float execStepX = 340f,
        float branchStepY = 200f,
        float dataOffsetX = -260f,
        float dataStepY = 100f)
    {
        GraphNode entry = Entry;
        Dictionary<Guid, int> executionDepth = [];
        Dictionary<Guid, int> discoveryOrder = [];
        int order = 0;

        int GetDepth(GraphNode node)
        {
            if (executionDepth.TryGetValue(node.Id, out int known))
                return known;

            int deepestChild = -1;
            foreach (NodePort output in node.Ports.Where(port =>
                         port.Category == PortCategory.Execution &&
                         port.Direction == PortDirection.Output))
            {
                if (FindTargetNode(node, new PortKey(
                        output.Name,
                        PortDirection.Output,
                        PortCategory.Execution)) is { } child)
                    deepestChild = Math.Max(deepestChild, GetDepth(child));
            }

            int depth = deepestChild + 1;
            executionDepth[node.Id] = depth;
            discoveryOrder.TryAdd(node.Id, order++);
            return depth;
        }

        _ = GetDepth(entry);

        Dictionary<Guid, int> forwardDepth = new() { [entry.Id] = 0 };
        Queue<GraphNode> queue = new();
        queue.Enqueue(entry);
        while (queue.Count > 0)
        {
            GraphNode current = queue.Dequeue();
            int nextDepth = forwardDepth[current.Id] + 1;
            foreach (NodePort output in current.Ports.Where(port =>
                         port.Category == PortCategory.Execution &&
                         port.Direction == PortDirection.Output))
            {
                if (FindTargetNode(current, new PortKey(
                        output.Name,
                        PortDirection.Output,
                        PortCategory.Execution)) is not { } next)
                    continue;

                if (!forwardDepth.TryGetValue(next.Id, out int knownDepth) ||
                    nextDepth > knownDepth)
                {
                    forwardDepth[next.Id] = nextDepth;
                    queue.Enqueue(next);
                }
            }
        }

        HashSet<Guid> reachableExecution = [.. forwardDepth.Keys];
        foreach (GraphNode node in Nodes)
        {
            if (reachableExecution.Contains(node.Id))
                continue;
            forwardDepth[node.Id] = forwardDepth.Values.DefaultIfEmpty(0).Max() + 1;
        }

        IOrderedEnumerable<IGrouping<int, GraphNode>> depthGroups = Nodes
            .Where(node => reachableExecution.Contains(node.Id))
            .GroupBy(node => forwardDepth[node.Id])
            .OrderBy(group => group.Key);

        Dictionary<Guid, (float X, float Y)> occupied = [];
        foreach (IGrouping<int, GraphNode> group in depthGroups)
        {
            GraphNode[] nodes = [.. group
                .OrderBy(node => discoveryOrder.GetValueOrDefault(node.Id))
                .ThenBy(node => node.Id)];
            float startY = 120f - ((nodes.Length - 1) * branchStepY * 0.5f);
            for (int i = 0; i < nodes.Length; i++)
            {
                GraphNode node = nodes[i];
                occupied[node.Id] = (
                    80f + group.Key * execStepX,
                    startY + i * branchStepY);
            }
        }

        HashSet<Guid> positionedData = [];
        foreach (GraphNode consumer in Nodes
                     .Where(node => reachableExecution.Contains(node.Id))
                     .OrderBy(node => forwardDepth[node.Id])
                     .ThenBy(node => discoveryOrder.GetValueOrDefault(node.Id)))
        {
            NodePort[] dataInputs = [.. consumer.Ports.Where(port =>
                port.Category == PortCategory.Data &&
                port.Direction == PortDirection.Input)];
            for (int i = 0; i < dataInputs.Length; i++)
            {
                PortKey key = new(dataInputs[i].Name, PortDirection.Input, PortCategory.Data);
                if (FindSourceNode(consumer, key) is not { } source)
                    continue;

                (float consumerX, float consumerY) = occupied[consumer.Id];
                float targetX = consumerX + dataOffsetX;
                float targetY = consumerY + (i - (dataInputs.Length - 1) * 0.5f) * dataStepY;
                if (positionedData.Contains(source.Id))
                    continue;

                targetY = FindOpenPosition(targetX, targetY, occupied);
                occupied[source.Id] = (targetX, targetY);
                positionedData.Add(source.Id);

                LayoutDataDependencies(source, occupied, positionedData, dataOffsetX, dataStepY);
            }
        }

        float orphanX = 80f;
        float orphanY = 120f + reachableExecution.Count * branchStepY;
        foreach (GraphNode orphan in Nodes
                     .Where(node => !occupied.ContainsKey(node.Id))
                     .OrderBy(node => node.Id))
        {
            occupied[orphan.Id] = (orphanX, orphanY);
            orphanX += execStepX;
        }

        void LayoutDataDependencies(
            GraphNode producer,
            Dictionary<Guid, (float X, float Y)> positions,
            HashSet<Guid> placed,
            float horizontalOffset,
            float verticalStep)
        {
            NodePort[] inputs = [.. producer.Ports.Where(port =>
                port.Category == PortCategory.Data &&
                port.Direction == PortDirection.Input)];
            for (int i = 0; i < inputs.Length; i++)
            {
                PortKey key = new(inputs[i].Name, PortDirection.Input, PortCategory.Data);
                if (FindSourceNode(producer, key) is not { } source ||
                    !placed.Add(source.Id))
                    continue;

                (float producerX, float producerY) = positions[producer.Id];
                float x = producerX + horizontalOffset;
                float y = producerY + (i - (inputs.Length - 1) * 0.5f) * verticalStep;
                y = FindOpenPosition(x, y, positions);
                positions[source.Id] = (x, y);
                LayoutDataDependencies(source, positions, placed, horizontalOffset, verticalStep);
            }
        }

        static float FindOpenPosition(
            float x,
            float y,
            IReadOnlyDictionary<Guid, (float X, float Y)> positions)
        {
            int attempt = 0;
            while (positions.Values.Any(position =>
                       Math.Abs(position.X - x) < 300f &&
                       Math.Abs(position.Y - y) < 160f))
            {
                attempt++;
                y += attempt % 2 == 0 ? -160f * attempt : 160f * attempt;
            }
            return y;
        }

        return occupied;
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

    public bool TrySetInvokeMethodSignature(
        Guid nodeId,
        string methodName,
        int argumentCount,
        out string normalizedName,
        out string errorMessage)
    {
        normalizedName = methodName.Trim();
        errorMessage = string.Empty;

        if (!SyntaxFacts.IsValidIdentifier(normalizedName))
        {
            errorMessage = $"'{methodName}' is not a valid method name.";
            return false;
        }
        if (argumentCount < 0)
        {
            errorMessage = "Method argument count cannot be negative.";
            return false;
        }

        GraphNode? node = Nodes.FirstOrDefault(candidate => candidate.Id == nodeId);
        if (node?.Payload is not InvokeMethodPayload invoke)
        {
            errorMessage = "The selected node is not an invoke-method node.";
            return false;
        }

        return ReplaceNodePayload(
            nodeId,
            new InvokeMethodPayload(
                normalizedName,
                invoke.StaticTargetType,
                argumentCount,
                invoke.MethodId,
                invoke.MethodSymbolKey,
                invoke.ReturnType));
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
