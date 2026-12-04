using System.Collections.ObjectModel;
using System.Reflection;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CodeVisor.Core.Build;
using CodeVisor.Core.Persistence;
using CodeVisor.Core.Semantics;
using SyntaxFactory = Microsoft.CodeAnalysis.CSharp.SyntaxFactory;
using SyntaxFacts = Microsoft.CodeAnalysis.CSharp.SyntaxFacts;

namespace CodeVisor.Desktop.ViewModels;

public partial class MethodCanvasViewModel : ObservableObject
{
    private readonly TypeDefinition _ownerType;
    private readonly MethodGraph _graph;
    private readonly IList<TypeDefinition> _projectTypes;
    private readonly ProjectTypeResolver _projectTypeResolver;
    private readonly MethodWorkspaceState _workspaceState;
    private bool _isUpdatingNodePositions;
    public ObservableCollection<NodeViewModel> Nodes { get; } = [];
    public ObservableCollection<EdgeViewModel> Edges { get; } = [];
    public ObservableCollection<GraphDiagnostic> Diagnostics { get; } = [];
    public ObservableCollection<GeneratedPreviewLine> PreviewLines { get; } = [];
    public Point NodeCreationLocation { get; private set; } = new(400, 200);
    public event Action? ModelChanged;
    public event Action? WorkspaceChanged;

    [ObservableProperty]
    public partial string GeneratedCSharpPreview { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DiagnosticSummary { get; set; } = "No diagnostics";

    [ObservableProperty]
    public partial Point ViewportLocation { get; set; }

    [ObservableProperty]
    public partial double ViewportZoom { get; set; } = 1;

    public MethodCanvasViewModel(
        TypeDefinition ownerType,
        MethodGraph graph,
        IList<TypeDefinition> projectTypes,
        MethodWorkspaceState? workspaceState = null)
    {
        _ownerType = ownerType;
        _graph = graph;
        _projectTypes = projectTypes;
        _projectTypeResolver = new ProjectTypeResolver(projectTypes);
        _workspaceState = workspaceState ?? new MethodWorkspaceState();
        VariableIdentityResolver.BindUnambiguousReferences(_graph);
        IReadOnlyDictionary<Guid, (float X, float Y)> initialLayout =
            _graph.CalculateSpineLayout();
        foreach (GraphNode node in _graph.Nodes)
        {
            if (_workspaceState.NodePositions.ContainsKey(node.Id))
                continue;
            (float x, float y) = initialLayout[node.Id];
            _workspaceState.NodePositions[node.Id] = new(x, y);
        }

        ViewportLocation = new Point(
            _workspaceState.ViewportLocation.X,
            _workspaceState.ViewportLocation.Y);
        ViewportZoom = _workspaceState.ViewportZoom;
        RefreshAndValidate(rebuildNodes: true);
    }

    private void OnNodePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(NodeViewModel.Location) ||
            sender is not NodeViewModel node)
            return;

        if (_isUpdatingNodePositions)
            return;

        _workspaceState.NodePositions[node.Model.Id] = new(
            node.Location.X,
            node.Location.Y);
        NotifyWorkspaceChanged();
    }

    private void NotifyModelChanged() => ModelChanged?.Invoke();
    private void NotifyWorkspaceChanged() => WorkspaceChanged?.Invoke();

    partial void OnViewportLocationChanged(Point value)
    {
        _workspaceState.ViewportLocation = new(value.X, value.Y);
        NotifyWorkspaceChanged();
    }

    partial void OnViewportZoomChanged(double value)
    {
        _workspaceState.ViewportZoom = value;
        NotifyWorkspaceChanged();
    }

    public void RebuildFromModel()
    {
        foreach (NodeViewModel node in Nodes)
            node.PropertyChanged -= OnNodePropertyChanged;
        Nodes.Clear();
        Edges.Clear();

        foreach (GraphNode node in _graph.Nodes)
            Nodes.Add(CreateNodeViewModel(node));

        RefreshNodeOptions(includeTypeOptions: true);
        RebuildEdgesFromModel();
    }

    private NodeViewModel CreateNodeViewModel(GraphNode node)
    {
        NodeViewModel nodeViewModel = new(
            node,
            DeleteNodeCommand,
            UpdateLiteralValue,
            UpdateNodeSetting,
            AddCollectionItem,
            RemoveCollectionItem,
            SelectNodeSymbol,
            InferOutputType,
            GetNodeLocation(node));
        nodeViewModel.PropertyChanged += OnNodePropertyChanged;
        return nodeViewModel;
    }

    private void RefreshNodeOptions(bool includeTypeOptions)
    {
        bool adoptedSymbol = false;
        foreach (NodeViewModel node in Nodes)
        {
            node.SetSymbolOptions(GetNodeSymbolOptions(node.Model));
            if (includeTypeOptions)
                node.SetTypeOptions(GetSelectableTypeNames());
            adoptedSymbol |= AdoptResolvedSymbolIdentity(node);
        }
        if (adoptedSymbol)
            foreach (NodeViewModel node in Nodes)
                node.SetSymbolOptions(GetNodeSymbolOptions(node.Model));
    }

    private void InitializeNodeOptions(NodeViewModel node)
    {
        node.SetSymbolOptions(GetNodeSymbolOptions(node.Model));
        node.SetTypeOptions(GetSelectableTypeNames());
        if (AdoptResolvedSymbolIdentity(node))
            RefreshSymbolOptions();
    }

    private void ReplaceNodeViewModel(NodeViewModel node)
    {
        int index = Nodes.IndexOf(node);
        if (index < 0)
            throw new InvalidOperationException(
                $"Node ViewModel for graph node '{node.Model.Id}' is not on the canvas.");

        node.PropertyChanged -= OnNodePropertyChanged;
        NodeViewModel replacement = CreateNodeViewModel(node.Model);
        Nodes[index] = replacement;
        InitializeNodeOptions(replacement);
        RebuildEdgesFromModel();
    }

    private void RebuildEdgesFromModel()
    {
        IEnumerable<PortViewModel> ports = Nodes.SelectMany(node => node.Inputs.Concat(node.Outputs));
        foreach (PortViewModel port in ports)
            port.IsConnected = false;
        Edges.Clear();

        Dictionary<Guid, PortViewModel> portLookup = ports.ToDictionary(port => port.Model.Id);
        foreach (GraphEdge edge in _graph.Edges)
        {
            if (portLookup.TryGetValue(edge.SourcePortId, out PortViewModel? source) &&
                portLookup.TryGetValue(edge.TargetPortId, out PortViewModel? target))
            {
                Edges.Add(new EdgeViewModel(edge.Id, source, target));
                source.IsConnected = target.IsConnected = true;
            }
        }
    }

    private void RefreshAndValidate(bool rebuildNodes, bool rebuildEdges = false)
    {
        if (rebuildNodes)
            RebuildFromModel();
        else if (rebuildEdges)
            RebuildEdgesFromModel();
        foreach (NodeViewModel node in Nodes)
            node.NotifyTitleChanged();
        RunValidationPipeline();
    }

    public void RefreshSymbolOptions()
        => RefreshNodeOptions(includeTypeOptions: false);

    private bool AdoptResolvedSymbolIdentity(NodeViewModel node)
    {
        if (node.SelectedSymbol is not { IsUnavailable: false } option)
            return false;

        INodePayload? updated = node.Model.Payload switch
        {
            InvokeMethodPayload invoke when invoke.MethodId is null && invoke.MethodSymbolKey is null =>
                invoke with
                {
                    MethodId = option.SymbolId,
                    MethodSymbolKey = option.SymbolKey,
                    ReturnType = option.ReturnType
                },
            MemberAccessPayload member when member.MemberId is null && member.MemberSymbolKey is null =>
                member with
                {
                    MemberId = option.SymbolId,
                    MemberSymbolKey = option.SymbolKey,
                    MemberType = option.ReturnType
                },
            SetMemberPayload member when member.MemberId is null && member.MemberSymbolKey is null =>
                member with
                {
                    MemberId = option.SymbolId,
                    MemberSymbolKey = option.SymbolKey
                },
            _ => null
        };
        if (updated is not null)
            return _graph.ReplaceNodePayload(node.Model.Id, updated);
        return false;
    }

    [RelayCommand]
    private void ConnectPorts((object? Source, object? Target) connection)
    {
        if (connection.Source is not PortViewModel source ||
            connection.Target is not PortViewModel target)
        {
            StatusMessage = "Connection requires a source and target port.";
            return;
        }

        if (_graph.TryConnect(
                source.Model.Id,
                target.Model.Id,
                out _,
                out ConnectionFailureReason failureReason))
        {
            NotifyModelChanged();
            RefreshAndValidate(rebuildNodes: false, rebuildEdges: true);
            StatusMessage = "Connection created.";
        }
        else
        {
            StatusMessage = failureReason switch
            {
                ConnectionFailureReason.SamePort => "A port cannot connect to itself.",
                ConnectionFailureReason.MissingPort => "A connection port no longer exists.",
                ConnectionFailureReason.DirectionMismatch => "Connect an output port to an input port.",
                ConnectionFailureReason.CategoryMismatch =>
                    "Connect ports of the same kind: data or execution.",
                ConnectionFailureReason.SameNode => "Ports on the same node cannot be connected.",
                ConnectionFailureReason.DuplicateConnection => "Those ports are already connected.",
                ConnectionFailureReason.WouldCreateCycle =>
                    "That connection would create a cycle in the graph.",
                _ => "Those ports cannot be connected."
            };
        }
    }

    [RelayCommand]
    private void DeleteNode(NodeViewModel? nodeVm)
    {
        if (nodeVm is null || !nodeVm.CanDelete)
        {
            StatusMessage = "The Entry node cannot be deleted.";
            return;
        }

        if (!_graph.DeleteNode(nodeVm.Model.Id))
            return;

        NodeViewModel? currentNode = Nodes.FirstOrDefault(node => node.Model.Id == nodeVm.Model.Id);
        if (currentNode is not null)
        {
            currentNode.PropertyChanged -= OnNodePropertyChanged;
            Nodes.Remove(currentNode);
        }
        _workspaceState.NodePositions.Remove(nodeVm.Model.Id);
        NotifyModelChanged();
        RefreshAndValidate(rebuildNodes: false, rebuildEdges: true);
        NotifyWorkspaceChanged();
        StatusMessage = "Node deleted.";
    }

    [RelayCommand]
    private void DeleteConnection(EdgeViewModel? edge)
    {
        if (edge is null || !_graph.DeleteEdge(edge.EdgeId))
            return;

        NotifyModelChanged();
        RefreshAndValidate(rebuildNodes: false, rebuildEdges: true);
        StatusMessage = "Connection deleted.";
    }

    [RelayCommand]
    private void ArrangeNodes()
    {
        IReadOnlyDictionary<Guid, (float X, float Y)> layout =
            _graph.CalculateSpineLayout();

        _isUpdatingNodePositions = true;
        try
        {
            _workspaceState.NodePositions.Clear();
            foreach ((Guid nodeId, (float x, float y)) in layout)
            {
                _workspaceState.NodePositions[nodeId] = new(x, y);
                NodeViewModel? node = Nodes.FirstOrDefault(candidate => candidate.Model.Id == nodeId);
                if (node is not null)
                    node.Location = new Point(x, y);
            }
        }
        finally
        {
            _isUpdatingNodePositions = false;
        }

        NotifyWorkspaceChanged();
        StatusMessage = "Nodes arranged.";
    }

    [RelayCommand]
    private void AddReturnNode()
        => AddNode(GraphNode.Return(_graph.ReturnType != TypeRef.Void));

    [RelayCommand]
    private void AddIfNode()
        => AddNode(GraphNode.IfBranch());

    [RelayCommand]
    private void AddWhileNode()
        => AddNode(GraphNode.WhileLoop());

    [RelayCommand]
    private void AddForEachNode()
        => AddNodeForSelectedType(
            null,
            type => GraphNode.ForEachLoop(type, GetUniqueVariableName()));

    [RelayCommand]
    private void AddLiteralNode(string? typeName)
    {
        if (typeName is null)
        {
            StatusMessage = "A literal type must be selected.";
            return;
        }

        string? defaultValue = typeName switch
        {
            "int" => "0",
            "float" => "0f",
            "bool" => "false",
            "string" => "\"\"",
            _ => null
        };
        if (defaultValue is null)
        {
            StatusMessage = $"'{typeName}' does not have a supported literal default.";
            return;
        }

        AddNode(GraphNode.Literal(
            _projectTypeResolver.BindIdentity(new TypeRef(typeName), _ownerType.Namespace),
            defaultValue));
    }

    [RelayCommand]
    private void AddNullLiteralNode()
        => AddNode(GraphNode.NullLiteral());

    [RelayCommand]
    private void AddVariableNode(string? typeName)
        => AddNodeForSelectedType(
            typeName,
            type => GraphNode.DeclareVariable(type, GetUniqueVariableName()));

    [RelayCommand]
    private void AddListNode(string? elementTypeName)
        => AddNodeForSelectedType(elementTypeName, GraphNode.ListLiteral);

    [RelayCommand]
    private void AddGetVariableNode()
    {
        if (GetExistingVariable() is not { } variable)
        {
            StatusMessage = "No variables are available at the current execution point.";
            return;
        }

        AddNode(GraphNode.GetVariable(variable.Name, variable.Id));
    }

    [RelayCommand]
    private void AddSetVariableNode()
    {
        if (GetExistingVariable() is not { } variable)
        {
            StatusMessage = "No variables are available at the current execution point.";
            return;
        }

        AddNode(GraphNode.SetVariable(variable.Name, variable.Id));
    }

    [RelayCommand]
    private void AddBinaryOperator(BinaryOperatorKind op)
        => AddNode(GraphNode.BinaryOperator(op));

    [RelayCommand]
    private void AddConstructObjectNode(string? typeName)
    {
        if (!TryGetSelectedNodeType(out TypeRef targetTypeRef, typeName))
            return;

        TypeDefinition? targetType = _projectTypes.FirstOrDefault(type =>
            type.Name == targetTypeRef.Name ||
            $"{type.Namespace}.{type.Name}" == targetTypeRef.Name);
        int argumentCount = targetType?.Methods
            .FirstOrDefault(method => method.IsConstructor)?.Parameters.Count ?? 0;
        AddNode(GraphNode.ConstructObject(targetTypeRef, argumentCount));
    }

    [RelayCommand]
    private void AddInvokeMethodNode()
    {
        MethodGraph? method = _graph.IsConstructor
            ? _ownerType.Methods.FirstOrDefault(candidate => !candidate.IsConstructor)
            : _graph;
        string methodName = method?.Name ?? "ToString";
        int argumentCount = method?.Parameters.Count ?? 0;
        TypeRef? staticTargetType = method?.IsStatic == true
            ? new TypeRef($"{_ownerType.Namespace}.{_ownerType.Name}")
            : null;
        GraphNode node = GraphNode.InvokeMethod(methodName, staticTargetType, argumentCount);
        if (method is not null)
            node.ReplacePayload(new InvokeMethodPayload(
                methodName,
                staticTargetType,
                ArgumentCount: argumentCount,
                MethodId: method.Id,
                MethodSymbolKey: $"method:{method.Id:N}",
                ReturnType: method.ReturnType));
        AddNode(node);
    }

    [RelayCommand]
    private void AddMemberAccessNode()
    {
        string memberName = _ownerType.Members.FirstOrDefault()?.Name ?? "Member";
        MemberDefinition? member = _ownerType.Members.FirstOrDefault();
        TypeRef? staticTargetType = member?.IsStatic == true
            ? new TypeRef($"{_ownerType.Namespace}.{_ownerType.Name}")
            : null;
        GraphNode node = GraphNode.MemberAccess(memberName, staticTargetType);
        if (member is not null)
            node.ReplacePayload(new MemberAccessPayload(
                memberName,
                staticTargetType,
                MemberId: member.Id,
                MemberSymbolKey: $"member:{member.Id:N}",
                MemberType: member.Type));
        AddNode(node);
    }

    [RelayCommand]
    private void AddSetMemberNode()
    {
        string memberName = _ownerType.Members.FirstOrDefault()?.Name ?? "Member";
        MemberDefinition? member = _ownerType.Members.FirstOrDefault();
        TypeRef? staticTargetType = member?.IsStatic == true
            ? new TypeRef($"{_ownerType.Namespace}.{_ownerType.Name}")
            : null;
        GraphNode node = GraphNode.SetMember(memberName, staticTargetType);
        if (member is not null)
            node.ReplacePayload(new SetMemberPayload(
                memberName,
                staticTargetType,
                MemberId: member.Id,
                MemberSymbolKey: $"member:{member.Id:N}"));
        AddNode(node);
    }

    [RelayCommand]
    private void AddDoWhileNode()
        => AddNode(GraphNode.DoWhileLoop());

    [RelayCommand]
    private void AddForLoopNode()
        => AddNode(GraphNode.ForLoop(GetUniqueVariableName()));

    [RelayCommand]
    private void AddBreakNode()
        => AddNode(GraphNode.Break());

    [RelayCommand]
    private void AddContinueNode()
        => AddNode(GraphNode.Continue());

    [RelayCommand]
    private void AddThrowNode()
        => AddNode(GraphNode.Throw());

    [RelayCommand]
    private void AddUnaryOperator(UnaryOperatorKind op)
        => AddNode(GraphNode.UnaryOperator(op));

    [RelayCommand]
    private void AddTernaryNode()
        => AddNode(GraphNode.Ternary());

    [RelayCommand]
    private void AddNullCoalescingNode()
        => AddNode(GraphNode.NullCoalescing());

    [RelayCommand]
    private void AddCastNode(string? typeName)
        => AddNodeForSelectedType(typeName, GraphNode.Cast);

    [RelayCommand]
    private void AddTypeReferenceNode(string? typeName)
        => AddNodeForSelectedType(typeName, GraphNode.TypeReference);

    [RelayCommand]
    private void AddIsNode()
        => AddNode(GraphNode.Is());

    [RelayCommand]
    private void AddAsNode()
        => AddNode(GraphNode.As());

    [RelayCommand]
    private void AddArrayNode(string? elementTypeName)
        => AddNodeForSelectedType(elementTypeName, GraphNode.ArrayLiteral);

    [RelayCommand]
    private void AddArrayAccessNode()
        => AddNode(GraphNode.ArrayAccess());

    [RelayCommand]
    private void AddCollectionAddNode()
        => AddNode(GraphNode.CollectionAdd());

    [RelayCommand]
    private void AddCollectionRemoveNode()
        => AddNode(GraphNode.CollectionRemove());

    private bool TryGetSelectedNodeType(out TypeRef type, string? requestedTypeName = null)
    {
        string name = (requestedTypeName ?? "int").Trim();
        if (string.IsNullOrWhiteSpace(name) || name == "void" ||
            SyntaxFactory.ParseTypeName(name).ContainsDiagnostics)
        {
            StatusMessage = $"'{name}' is not a valid value type.";
            type = default;
            return false;
        }

        type = _projectTypeResolver.BindIdentity(new TypeRef(name), _ownerType.Namespace);
        return true;
    }

    private void AddNodeForSelectedType(
        string? requestedTypeName,
        Func<TypeRef, GraphNode> createNode)
    {
        if (TryGetSelectedNodeType(out TypeRef type, requestedTypeName))
            AddNode(createNode(type));
    }

    private void AddCollectionItem(NodeViewModel node)
    {
        if (node.Model.Payload is not ICollectionPayload collection)
            return;

        if (!_graph.SetCollectionItemCount(
                node.Model.Id,
                collection.CollectionItemCount + 1))
            return;
        ReplaceNodeViewModel(node);
        NotifyModelChanged();
        RefreshAndValidate(rebuildNodes: false);
        StatusMessage = "List item input added.";
    }

    private void RemoveCollectionItem(NodeViewModel node)
    {
        if (node.Model.Payload is not ICollectionPayload collection ||
            collection.CollectionItemCount == 0)
            return;

        if (!_graph.SetCollectionItemCount(
                node.Model.Id,
                collection.CollectionItemCount - 1))
            return;
        ReplaceNodeViewModel(node);
        NotifyModelChanged();
        RefreshAndValidate(rebuildNodes: false);
        StatusMessage = "Last list item input removed.";
    }

    [RelayCommand]
    private void AddRawStatementNode()
        => AddNode(GraphNode.RawFallback("// Unsupported C# statement", isStatement: true));

    [RelayCommand]
    private void AddRawExpressionNode()
        => AddNode(GraphNode.RawFallback("default", isStatement: false));

    public void SetNodeCreationLocation(Point location)
        => NodeCreationLocation = location;

    public void AddNode(GraphNode newNode)
    {
        try
        {
            INodePayload boundPayload = BindPayloadTypeReferences(newNode.Payload);
            if (boundPayload is IReferencedVariablePayload variableReference &&
                variableReference.VariableId is null &&
                VariableIdentityResolver.Resolve(_graph, variableReference.VariableName) is { } variableId)
                boundPayload = variableReference.WithVariableId(variableId);
            if (boundPayload != newNode.Payload)
                newNode.ReplacePayload(boundPayload);

            GraphNode? previousNode = FindLastNodeOnExecutionChain();
            if (!_graph.AddNode(newNode))
            {
                StatusMessage = "The node could not be added.";
                return;
            }

            _workspaceState.NodePositions[newNode.Id] = new(
                NodeCreationLocation.X,
                NodeCreationLocation.Y);

            NodePort? newExecInput = newNode.Ports.FirstOrDefault(port =>
                port.IsExecution && port.IsInputPort);
            bool edgesChanged = false;
            if (previousNode?.Payload is IExecutionContinuationPayload { ContinuationExecOut: { } outputKey } &&
                newExecInput is not null)
            {
                NodePort previousExecOutput = previousNode.GetPort(outputKey);
                edgesChanged = _graph.TryConnect(previousExecOutput.Id, newExecInput.Id, out _);
            }

            NodeViewModel newNodeViewModel = CreateNodeViewModel(newNode);
            Nodes.Add(newNodeViewModel);
            InitializeNodeOptions(newNodeViewModel);
            RefreshAndValidate(rebuildNodes: false, rebuildEdges: edgesChanged);
            NotifyModelChanged();
            NotifyWorkspaceChanged();
            StatusMessage = $"{newNode.Payload.Title} node added.";
        }
        catch (Exception exception)
        {
            StatusMessage =
                $"Node creation failed safely: {exception.GetType().Name}: {exception.Message}";
        }
    }

    private INodePayload BindPayloadTypeReferences(INodePayload payload)
    {
        if (payload is not IReferencedTypePayload referenced)
            return payload;

        INodePayload updated = payload;
        foreach (TypeRef reference in referenced.ReferencedTypes)
        {
            TypeRef bound = _projectTypeResolver.BindIdentity(reference, _ownerType.Namespace);
            if (bound != reference)
                updated = updated.ReplaceTypeReference(reference, bound);
        }
        return updated;
    }

    private Point GetNodeLocation(GraphNode node)
    {
        if (_workspaceState.NodePositions.TryGetValue(node.Id, out WorkspacePoint position))
            return new Point(position.X, position.Y);

        (float x, float y) = _graph.CalculateSpineLayout()[node.Id];
        WorkspacePoint fallback = new(x, y);
        _workspaceState.NodePositions[node.Id] = fallback;
        return new Point(fallback.X, fallback.Y);
    }

    private GraphNode? FindLastNodeOnExecutionChain()
        => GetExecutionContinuationChain().LastOrDefault();

    private IEnumerable<GraphNode> GetExecutionContinuationChain()
    {
        GraphNode current = _graph.Entry;
        HashSet<Guid> visited = [];
        while (visited.Add(current.Id))
        {
            yield return current;
            if (current.Payload is not IExecutionContinuationPayload
                    { ContinuationExecOut: { } outputKey } ||
                _graph.FindTargetNode(current, outputKey) is not { } next)
                yield break;

            current = next;
        }
    }

    private void RenameVariableReferences(Guid variableId, string name)
    {
        foreach (GraphNode candidate in _graph.Nodes)
        {
            if (candidate.Payload is not IReferencedVariablePayload reference ||
                reference.VariableId != variableId ||
                reference.VariableName == name)
                continue;
            _graph.ReplaceNodePayload(
                candidate.Id,
                reference.WithVariableName(name));
            Nodes.FirstOrDefault(node => node.Model.Id == candidate.Id)?.NotifyPayloadChanged();
        }
    }

    private string GetUniqueVariableName()
    {
        HashSet<string> existingNames = Nodes
            .Select(node => node.Model.Payload)
            .OfType<IDeclaredVariablePayload>()
            .Select(payload => payload.DeclaredVariableName)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        foreach (ParameterDefinition parameter in _graph.Parameters)
            existingNames.Add(parameter.Name);

        string name = "value";
        int suffix = 2;
        while (existingNames.Contains(name))
            name = $"value{suffix++}";

        return name;
    }

    private (string Name, Guid? Id)? GetExistingVariable()
    {
        IDeclaredVariablePayload? declaration = GetExecutionContinuationChain()
            .Select(node => node.Payload)
            .OfType<IDeclaredVariablePayload>()
            .Where(payload => payload is not (ForLoopPayload or ForEachLoopPayload))
            .LastOrDefault(payload => !string.IsNullOrEmpty(payload.DeclaredVariableName));
        if (declaration is not null)
            return (declaration.DeclaredVariableName!, declaration.VariableId);
        if (_graph.Parameters.FirstOrDefault() is { } parameter)
            return (parameter.Name, parameter.Id);
        return null;
    }

    private void UpdateLiteralValue(NodeViewModel node, string value)
    {
        if (!_graph.TrySetLiteralValue(
                node.Model.Id,
                value,
                out string rawLiteral,
                out string errorMessage))
        {
            StatusMessage = errorMessage;
            return;
        }

        node.NotifyPayloadChanged();
        RefreshAndValidate(rebuildNodes: false);
        NotifyModelChanged();
        StatusMessage = $"Literal set to {rawLiteral}.";
    }

    private bool UpdateNodeSetting(NodeViewModel node, string value)
    {
        IDeclaredVariablePayload? previousDeclaration =
            node.Model.Payload as IDeclaredVariablePayload;
        IReferencedVariablePayload? previousReference =
            node.Model.Payload as IReferencedVariablePayload;

        if (node.Model.Payload is InvokeMethodPayload previousPayload)
        {
            string methodName = value.Trim();
            MethodGraph? signature = _ownerType.Methods.FirstOrDefault(method =>
                !method.IsConstructor &&
                string.Equals(method.Name, methodName, StringComparison.Ordinal));
            int argumentCount = signature?.Parameters.Count ?? 0;

            if (!_graph.TrySetInvokeMethodSignature(
                    node.Model.Id,
                    methodName,
                    argumentCount,
                    out string normalizedName,
                    out string invokeError))
            {
                StatusMessage = invokeError;
                return false;
            }

            if (previousPayload.ArgumentCount != argumentCount)
            {
                ReplaceNodeViewModel(node);
                RefreshAndValidate(rebuildNodes: false);
            }
            else
            {
                node.NotifyPayloadChanged();
                RefreshAndValidate(rebuildNodes: false);
            }
            NotifyModelChanged();
            StatusMessage = $"{argumentCount}-argument method '{normalizedName}' selected.";
            return true;
        }

        if (!_graph.TrySetNodeSetting(
                node.Model.Id,
                value,
                out string normalizedValue,
                out string errorMessage))
        {
            StatusMessage = errorMessage;
            return false;
        }

        if (node.Model.Payload is IDeclaredVariablePayload declaration &&
            previousDeclaration?.VariableId is { } declaredId &&
            previousDeclaration.DeclaredVariableName != declaration.DeclaredVariableName &&
            declaration.DeclaredVariableName is { } declaredName)
            RenameVariableReferences(declaredId, declaredName);

        if (node.Model.Payload is IReferencedVariablePayload reference &&
            (previousReference?.VariableName != reference.VariableName || reference.VariableId is null))
        {
            Guid? variableId = VariableIdentityResolver.Resolve(_graph, reference.VariableName);
            _graph.ReplaceNodePayload(node.Model.Id, reference.WithVariableId(variableId));
        }

        INodePayload boundPayload = BindPayloadTypeReferences(node.Model.Payload);
        if (boundPayload != node.Model.Payload)
            _graph.ReplaceNodePayload(node.Model.Id, boundPayload);

        node.NotifyPayloadChanged();
        RefreshSymbolOptions();
        RefreshAndValidate(rebuildNodes: false);
        NotifyModelChanged();
        StatusMessage = $"{node.SettingLabel} updated to {normalizedValue}.";
        return true;
    }

    private void SelectNodeSymbol(NodeViewModel node, NodeSymbolOption option)
    {
        switch (node.Model.Payload)
        {
            case InvokeMethodPayload invoke:
                bool changesArgumentPorts = invoke.ArgumentCount != option.ArgumentCount;
                _graph.TrySetInvokeMethodSignature(
                    node.Model.Id,
                    option.Name,
                    option.ArgumentCount,
                    out _,
                    out string error);
                if (!string.IsNullOrEmpty(error))
                {
                    StatusMessage = error;
                    return;
                }
                _graph.ReplaceNodePayload(node.Model.Id, invoke with
                {
                    MethodName = option.Name,
                    ArgumentCount = option.ArgumentCount,
                    MethodId = option.SymbolId,
                    MethodSymbolKey = option.SymbolKey,
                    ReturnType = option.ReturnType
                });
                if (changesArgumentPorts)
                    ReplaceNodeViewModel(node);
                else
                    node.NotifyPayloadChanged();
                RefreshAndValidate(rebuildNodes: false);
                NotifyModelChanged();
                StatusMessage = $"Method '{option.DisplayName}' selected.";
                break;
            case MemberAccessPayload member:
                _graph.ReplaceNodePayload(node.Model.Id, member with
                {
                    MemberName = option.Name,
                    MemberId = option.SymbolId,
                    MemberSymbolKey = option.SymbolKey,
                    MemberType = option.ReturnType
                });
                node.NotifyPayloadChanged();
                RefreshAndValidate(rebuildNodes: false);
                NotifyModelChanged();
                StatusMessage = $"Member '{option.DisplayName}' selected.";
                break;
            case SetMemberPayload member:
                _graph.ReplaceNodePayload(node.Model.Id, member with
                {
                    MemberName = option.Name,
                    MemberId = option.SymbolId,
                    MemberSymbolKey = option.SymbolKey
                });
                node.NotifyPayloadChanged();
                RefreshAndValidate(rebuildNodes: false);
                NotifyModelChanged();
                StatusMessage = $"Member '{option.DisplayName}' selected.";
                break;
        }
    }

    private IReadOnlyList<NodeSymbolOption> GetNodeSymbolOptions(GraphNode node)
    {
        bool methods = node.Payload is InvokeMethodPayload;
        bool isStatic = node.Payload switch
        {
            InvokeMethodPayload invoke => invoke.StaticTargetType is not null,
            MemberAccessPayload member => member.StaticTargetType is not null,
            SetMemberPayload member => member.StaticTargetType is not null,
            _ => false
        };
        TypeRef? targetType = node.Payload switch
        {
            InvokeMethodPayload invoke => invoke.StaticTargetType,
            MemberAccessPayload member => member.StaticTargetType,
            SetMemberPayload member => member.StaticTargetType,
            _ => null
        };
        PortKey targetKey = methods
            ? InvokeMethodPayload.Target
            : node.Payload is SetMemberPayload
                ? SetMemberPayload.Target
                : MemberAccessPayload.Target;

        GraphNode? targetSource = node.Ports.Any(port => port.Matches(targetKey))
            ? _graph.FindSourceNode(node, targetKey)
            : null;
        if (targetSource?.Payload is TypeReferencePayload typeReference)
        {
            targetType = typeReference.Type;
            isStatic = true;
        }
        else if (targetType is null)
            targetType = InferOutputType(targetSource);

        if (targetType is null)
            targetType = new TypeRef($"{_ownerType.Namespace}.{_ownerType.Name}");

        List<NodeSymbolOption> options = [];
        ProjectTypeResolution projectTypeResolution = ResolveProjectType(targetType.Value);
        if (projectTypeResolution.Status == ProjectTypeResolutionStatus.Ambiguous)
        {
            return
            [
                new NodeSymbolOption(
                    string.Empty,
                    $"Ambiguous project type '{targetType.Value.Name}'",
                    "empty",
                    IsUnavailable: true)
            ];
        }
        if (targetType.Value.ProjectTypeId is not null &&
            projectTypeResolution.Status == ProjectTypeResolutionStatus.NotFound)
        {
            return
            [
                new NodeSymbolOption(
                    string.Empty,
                    $"Project type '{targetType.Value.Name}' is unavailable",
                    "empty",
                    IsUnavailable: true)
            ];
        }

        TypeDefinition? projectType = projectTypeResolution.Type;
        if (projectType is not null)
        {
            HashSet<Guid> visited = [];
            TypeDefinition? current = projectType;
            while (current is not null && visited.Add(current.Id))
            {
                foreach (MemberDefinition member in current.Members)
                {
                    if (methods || member.IsStatic != isStatic ||
                        !IsAccessible(member.Access, current, projectType))
                        continue;
                    options.Add(new NodeSymbolOption(
                        member.Name,
                        $"{member.Name} : {member.Type}",
                        $"member:{member.Id:N}",
                        member.Id,
                        ReturnType: member.Type));
                }
                foreach (MethodGraph method in current.Methods.Where(candidate => !candidate.IsConstructor))
                {
                    if (!methods || method.IsStatic != isStatic ||
                        !IsAccessible(method.Access, current, projectType))
                        continue;
                    string parameters = string.Join(", ", method.Parameters.Select(parameter => parameter.Type.ToString()));
                    options.Add(new NodeSymbolOption(
                        method.Name,
                        $"{method.Name}({parameters}) : {method.ReturnType}",
                        $"method:{method.Id:N}",
                        method.Id,
                        method.Parameters.Count,
                        method.ReturnType,
                        IsMethod: true));
                }
                current = current.BaseType is { } baseType ? FindProjectType(baseType) : null;
            }
        }

        ClrTypeResolution runtimeResolution = projectType is null
            ? ClrTypeResolver.Resolve(targetType.Value)
            : new ClrTypeResolution(
                ClrTypeResolutionStatus.Resolved,
                RuntimeType: ResolveProjectBaseRuntimeType(projectType));
        if (projectType is null &&
            runtimeResolution.Status is ClrTypeResolutionStatus.Ambiguous or
                ClrTypeResolutionStatus.StaleIdentity)
        {
            string description = runtimeResolution.Status == ClrTypeResolutionStatus.Ambiguous
                ? $"Ambiguous CLR type '{targetType.Value.Name}'"
                : $"CLR type '{targetType.Value.Name}' is unavailable";
            return [new NodeSymbolOption(string.Empty, description, "empty", IsUnavailable: true)];
        }

        Type? runtimeType = runtimeResolution.RuntimeType;
        if (runtimeType is not null)
        {
            BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic |
                                 BindingFlags.Instance | BindingFlags.Static;
            if (!methods)
            {
                foreach (FieldInfo field in runtimeType.GetFields(flags))
                {
                    if (field.IsStatic != isStatic)
                        continue;
                    if (!IsAccessibleRuntimeMember(field, projectType))
                        continue;
                    if (node.Payload is SetMemberPayload && (field.IsInitOnly || field.IsLiteral))
                        continue;
                    TypeRef fieldType = _projectTypeResolver.BindIdentity(
                        new TypeRef(GetDisplayTypeName(field.FieldType)),
                        _ownerType.Namespace);
                    options.Add(new NodeSymbolOption(
                        field.Name,
                        $"{field.Name} : {GetDisplayTypeName(field.FieldType)}",
                        ClrTypeResolver.GetSymbolIdentity(field),
                        ReturnType: fieldType));
                }
                foreach (PropertyInfo property in runtimeType.GetProperties(flags))
                {
                    MethodInfo? accessor = node.Payload is SetMemberPayload
                        ? property.SetMethod
                        : property.GetMethod;
                    if (accessor is null || accessor.IsStatic != isStatic ||
                        !IsAccessibleRuntimeMember(accessor, projectType))
                        continue;
                    TypeRef propertyType = _projectTypeResolver.BindIdentity(
                        new TypeRef(GetDisplayTypeName(property.PropertyType)),
                        _ownerType.Namespace);
                    options.Add(new NodeSymbolOption(
                        property.Name,
                        $"{property.Name} : {GetDisplayTypeName(property.PropertyType)}",
                        ClrTypeResolver.GetSymbolIdentity(property),
                        ReturnType: propertyType));
                }
            }
            else
            {
                foreach (MethodInfo method in runtimeType.GetMethods(flags))
                {
                    if (method.IsStatic != isStatic || method.IsSpecialName ||
                        method.ContainsGenericParameters ||
                        !IsAccessibleRuntimeMember(method, projectType))
                        continue;
                    ParameterInfo[] parameters = method.GetParameters();
                    string signature = string.Join(", ", parameters.Select(parameter =>
                        GetDisplayTypeName(parameter.ParameterType)));
                    TypeRef returnType = _projectTypeResolver.BindIdentity(
                        new TypeRef(GetDisplayTypeName(method.ReturnType)),
                        _ownerType.Namespace);
                    options.Add(new NodeSymbolOption(
                        method.Name,
                        $"{method.Name}({signature}) : {GetDisplayTypeName(method.ReturnType)}",
                        ClrTypeResolver.GetSymbolIdentity(method),
                        ArgumentCount: parameters.Length,
                        ReturnType: returnType,
                        IsMethod: true));
                }
            }
        }

        if (options.Count == 0)
            return [new NodeSymbolOption(string.Empty, "No compatible members or methods", "empty", IsUnavailable: true)];

        return options
            .GroupBy(option => option.SymbolKey, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(option => option.DisplayName, StringComparer.Ordinal)
            .ToArray();
    }

    private TypeRef? InferOutputType(GraphNode? node)
        => InferOutputType(node, []);

    private TypeRef? InferOutputType(GraphNode? node, HashSet<Guid> visiting)
    {
        if (node is null || !visiting.Add(node.Id))
            return null;
        try
        {
            TypeRef? InferInputType(PortKey key)
                => InferOutputType(_graph.FindSourceNode(node, key), visiting);

            if (node.Payload is GetVariablePayload getVariable)
            {
                Guid? variableId = getVariable.VariableId ??
                    VariableIdentityResolver.Resolve(_graph, getVariable.VariableName);
                if (variableId is not { } resolvedId)
                    return null;

                ParameterDefinition? parameter = _graph.Parameters
                    .FirstOrDefault(candidate => candidate.Id == resolvedId);
                if (parameter is not null)
                    return parameter.Type;

                GraphNode? declarationNode = _graph.Nodes.FirstOrDefault(candidate =>
                    candidate.Payload is IDeclaredVariablePayload declaration &&
                    declaration.VariableId == resolvedId);
                return declarationNode?.Payload switch
                {
                    DeclareVariablePayload variable =>
                        ResolveTypeReferenceInput(declarationNode, DeclareVariablePayload.TypeInput, variable.Type),
                    ForEachLoopPayload loop => loop.ElementType,
                    ForLoopPayload => TypeRef.Int,
                    _ => null
                };
            }

            if (node.Payload is AsPayload &&
                _graph.FindSourceNode(node, AsPayload.Type)?.Payload is TypeReferencePayload asType)
                return asType.Type;
            if (node.Payload is BinaryOperatorPayload binary)
            {
                if (binary.Operator is BinaryOperatorKind.Equal or BinaryOperatorKind.NotEqual or
                    BinaryOperatorKind.LessThan or BinaryOperatorKind.GreaterThan or
                    BinaryOperatorKind.LessOrEqual or BinaryOperatorKind.GreaterOrEqual or
                    BinaryOperatorKind.And or BinaryOperatorKind.Or)
                    return TypeRef.Bool;
                return InferInputType(BinaryOperatorPayload.A) ??
                       InferInputType(BinaryOperatorPayload.B);
            }
            if (node.Payload is UnaryOperatorPayload unary)
                return unary.Operator == UnaryOperatorKind.Not
                    ? TypeRef.Bool
                    : InferInputType(UnaryOperatorPayload.Input);
            if (node.Payload is TernaryPayload)
                return InferInputType(TernaryPayload.TrueValue) ??
                       InferInputType(TernaryPayload.FalseValue);
            if (node.Payload is NullCoalescingPayload)
                return InferInputType(NullCoalescingPayload.Value) ??
                       InferInputType(NullCoalescingPayload.Fallback);
            if (node.Payload is ArrayAccessPayload)
                return GetCollectionElementType(InferInputType(ArrayAccessPayload.Array));

            if (node.Payload is InvokeMethodPayload { ReturnType: { } returnType })
                return returnType;
            if (node.Payload is MemberAccessPayload { MemberType: { } memberType })
                return memberType;
            return node.Payload switch
            {
                TypeReferencePayload typeReference => typeReference.Type,
                LiteralPayload literal => literal.Type,
                ConstructObjectPayload construct => construct.TargetType,
                DeclareVariablePayload declaration =>
                    ResolveTypeReferenceInput(node, DeclareVariablePayload.TypeInput, declaration.Type),
                ForEachLoopPayload loop => loop.ElementType,
                CastPayload cast => ResolveTypeReferenceInput(node, CastPayload.TypeInput, cast.TargetType),
                IsPayload => TypeRef.Bool,
                ListLiteralPayload list => GetListType(
                    ResolveTypeReferenceInput(node, ListLiteralPayload.TypeInput, list.ElementType)),
                ArrayLiteralPayload array => GetArrayType(
                    ResolveTypeReferenceInput(node, ArrayLiteralPayload.TypeInput, array.ElementType)),
                _ => null
            };
        }
        finally
        {
            visiting.Remove(node.Id);
        }
    }

    private TypeRef ResolveTypeReferenceInput(GraphNode node, PortKey key, TypeRef fallback)
        => _graph.FindSourceNode(node, key)?.Payload is TypeReferencePayload typeReference
            ? typeReference.Type
            : fallback;

    private static TypeRef GetListType(TypeRef elementType)
        => TypeRef.Constructed($"List<{elementType}>", elementType);

    private static TypeRef GetArrayType(TypeRef elementType)
        => new($"{elementType}[]");

    private TypeRef? GetCollectionElementType(TypeRef? collectionType)
    {
        if (collectionType is not { } type)
            return null;
        if (type.Name.EndsWith("[]", StringComparison.Ordinal))
            return new TypeRef(type.Name[..^2]);

        int genericStart = type.Name.IndexOf('<');
        if (genericStart < 0 || !type.Name.EndsWith('>'))
            return null;

        string genericName = type.Name[..genericStart];
        int lastDot = genericName.LastIndexOf('.');
        if (lastDot >= 0)
            genericName = genericName[(lastDot + 1)..];
        string[] arguments = SplitGenericArguments(type.Name[(genericStart + 1)..^1]);
        int elementIndex = genericName is "Dictionary" or "IDictionary" or
            "IReadOnlyDictionary" ? 1 : 0;
        if (!type.GenericArguments.IsDefaultOrEmpty &&
            type.GenericArguments.Length > elementIndex)
            return type.GenericArguments[elementIndex];

        return arguments.Length > elementIndex
            ? new TypeRef(arguments[elementIndex].Trim())
            : null;
    }

    private TypeDefinition? FindProjectType(TypeRef type)
        => ResolveProjectType(type).Type;

    private ProjectTypeResolution ResolveProjectType(TypeRef type)
        => _projectTypeResolver.Resolve(type, _ownerType.Namespace);

    private Type ResolveProjectBaseRuntimeType(TypeDefinition projectType)
    {
        HashSet<Guid> visited = [];
        TypeDefinition? current = projectType;
        while (current is not null && visited.Add(current.Id) &&
               current.BaseType is { } baseType)
        {
            ProjectTypeResolution resolution = ResolveProjectType(baseType);
            if (resolution.Status == ProjectTypeResolutionStatus.Ambiguous)
                return typeof(object);
            if (resolution.Type is null)
            {
                if (baseType.ProjectTypeId is not null)
                    return typeof(object);
                return ResolveRuntimeType(baseType) ?? typeof(object);
            }
            current = resolution.Type;
        }
        return typeof(object);
    }

    private bool IsAccessible(
        AccessModifier access,
        TypeDefinition declaringType,
        TypeDefinition targetType)
        => access switch
        {
            AccessModifier.Public or AccessModifier.Internal => true,
            AccessModifier.Private => declaringType == _ownerType,
            AccessModifier.Protected =>
                IsDerivedFrom(_ownerType, declaringType) &&
                (_ownerType == targetType || IsDerivedFrom(targetType, _ownerType)),
            _ => false
        };

    private bool IsDerivedFrom(TypeDefinition candidate, TypeDefinition baseType)
    {
        HashSet<Guid> visited = [];
        TypeDefinition? current = candidate;
        while (current?.BaseType is { } parent && visited.Add(current.Id))
        {
            TypeDefinition? resolved = FindProjectType(parent);
            if (resolved == baseType)
                return true;
            current = resolved;
        }
        return candidate == baseType;
    }

    private bool IsAccessibleRuntimeMember(FieldInfo field, TypeDefinition? targetType)
        => field.IsPublic ||
           targetType is not null &&
           (field.IsFamily || field.IsFamilyOrAssembly) &&
           IsRuntimeProtectedReceiverAllowed(field.DeclaringType, targetType);

    private bool IsAccessibleRuntimeMember(MethodInfo method, TypeDefinition? targetType)
        => method.IsPublic ||
           targetType is not null &&
           (method.IsFamily || method.IsFamilyOrAssembly) &&
           IsRuntimeProtectedReceiverAllowed(method.DeclaringType, targetType);

    private bool IsRuntimeProtectedReceiverAllowed(Type? declaringType, TypeDefinition targetType)
        => declaringType is not null &&
           IsProjectDerivedFromRuntime(_ownerType, declaringType) &&
           (_ownerType == targetType || IsDerivedFrom(targetType, _ownerType));

    private bool IsProjectDerivedFromRuntime(TypeDefinition candidate, Type runtimeBaseType)
    {
        HashSet<Guid> visited = [];
        TypeDefinition? current = candidate;
        while (current is not null && visited.Add(current.Id) &&
               current.BaseType is { } baseType)
        {
            TypeDefinition? projectBase = FindProjectType(baseType);
            if (projectBase is not null)
            {
                current = projectBase;
                continue;
            }
            if (ResolveProjectType(baseType).Status == ProjectTypeResolutionStatus.Ambiguous)
                return false;
            if (baseType.ProjectTypeId is not null)
                return false;
            Type? resolvedBase = ResolveRuntimeType(baseType);
            return resolvedBase is not null && runtimeBaseType.IsAssignableFrom(resolvedBase);
        }
        return false;
    }

    private static Type? ResolveRuntimeType(TypeRef type)
        => ClrTypeResolver.Resolve(type).RuntimeType;

    private static string[] SplitGenericArguments(string arguments)
    {
        List<string> parts = [];
        int depth = 0;
        int start = 0;
        for (int i = 0; i < arguments.Length; i++)
        {
            if (arguments[i] == '<')
                depth++;
            else if (arguments[i] == '>')
                depth--;
            else if (arguments[i] == ',' && depth == 0)
            {
                parts.Add(arguments[start..i].Trim());
                start = i + 1;
            }
        }
        parts.Add(arguments[start..].Trim());
        return [.. parts];
    }

    private static string GetDisplayTypeName(Type type)
    {
        if (type == typeof(void)) return "void";
        if (type == typeof(bool)) return "bool";
        if (type == typeof(int)) return "int";
        if (type == typeof(string)) return "string";
        if (type == typeof(float)) return "float";
        if (type.IsArray)
        {
            Type elementType = type.GetElementType()
                ?? throw new InvalidOperationException($"Array type '{type}' has no element type.");
            return $"{GetDisplayTypeName(elementType)}[{new string(',', type.GetArrayRank() - 1)}]";
        }

        if (!type.IsGenericType)
            return type.FullName?.Replace('+', '.') ?? type.Name;

        string genericName = type.GetGenericTypeDefinition().FullName
            ?.Replace('+', '.') ?? type.Name;
        StringBuilder displayName = new(genericName.Length);
        for (int index = 0; index < genericName.Length; index++)
        {
            if (genericName[index] != '`')
            {
                displayName.Append(genericName[index]);
                continue;
            }

            while (index + 1 < genericName.Length && char.IsDigit(genericName[index + 1]))
                index++;
        }

        string arguments = string.Join(
            ", ",
            type.GetGenericArguments().Select(GetDisplayTypeName));
        return $"{displayName}<{arguments}>";
    }

    private IEnumerable<string> GetSelectableTypeNames()
    {
        HashSet<string> elementTypes = new(StringComparer.Ordinal)
            {
                "bool", "byte", "char", "decimal", "double", "float", "int", "long",
                "object", "sbyte", "short", "string", "uint", "ulong", "ushort"
            };
        HashSet<string> names = new(elementTypes, StringComparer.Ordinal);
        foreach (string imported in RoslynSemanticValidator.GetImportedTypeNames(includeStaticTypes: true))
            names.Add(imported);
        foreach (string imported in RoslynSemanticValidator.GetImportedTypeNames())
            elementTypes.Add(imported);
        foreach (TypeDefinition type in _projectTypes)
        {
            string typeName = type.Namespace == _ownerType.Namespace
            ? type.Name
                : $"{type.Namespace}.{type.Name}";
            names.Add(typeName);
            elementTypes.Add(typeName);
        }
        foreach (string genericType in RoslynSemanticValidator.GetGenericTypeNames(elementTypes))
            names.Add(genericType);
        HashSet<string> staticTypeNames = RoslynSemanticValidator
            .GetImportedTypeNames(includeStaticTypes: true)
            .Except(RoslynSemanticValidator.GetImportedTypeNames(), StringComparer.Ordinal)
            .ToHashSet(StringComparer.Ordinal);
        foreach (string typeName in names
                     .Where(name => !staticTypeNames.Contains(name) && !name.EndsWith('?'))
                     .ToArray())
            names.Add($"{typeName}?");
        return names.OrderBy(name => name, StringComparer.Ordinal);
    }

    public void RunValidationPipeline()
    {
        foreach (var node in Nodes)
        {
            node.RefreshPortVisuals();
            node.GeneratedCode = string.Empty;
            node.HasError = false;
            node.HasWarning = false;
            node.DiagnosticMessage = null;
            foreach (var port in node.Inputs.Concat(node.Outputs))
                port.ErrorMessage = null;
        }

        List<GraphDiagnostic> diagnostics = StructuralValidator.Validate(_graph);
        diagnostics.AddRange(
            new ProjectTypeIdentityRule(_projectTypeResolver, _ownerType.Namespace)
                .Validate(_graph));
        diagnostics.AddRange(new ClrTypeIdentityRule().Validate(_graph));
        diagnostics.AddRange(
            new TypeDeclarationIdentityRule(_projectTypes, _projectTypeResolver)
                .Validate(_graph));
        diagnostics.AddRange(new ProjectSymbolIdentityRule(_projectTypes).Validate(_graph));

        if (diagnostics.All(diagnostic =>
                diagnostic.Impact != GraphDiagnosticImpact.BlocksCodeGeneration))
        {
            GeneratedCodeResult generated = _ownerType.Generate();
            GeneratedCSharpPreview = generated.SourceCode;
            Dictionary<Guid, Microsoft.CodeAnalysis.Text.TextSpan> nodeSpans = generated.NodeSpans
                .GroupBy(span => span.NodeId)
                .ToDictionary(
                    group => group.Key,
                    group => group.OrderBy(span => span.Span.Length).First().Span);
            foreach (NodeViewModel node in Nodes)
            {
                if (nodeSpans.TryGetValue(node.Model.Id, out var span))
                    node.GeneratedCode = generated.SourceCode
                        .Substring(span.Start, span.Length)
                        .Trim();
            }
            IEnumerable<(string SourceCode, List<(Microsoft.CodeAnalysis.Text.TextSpan Span, Guid NodeId)> Spans)>
                projectSources = _projectTypes.Select(type =>
                {
                    if (type.Id == _ownerType.Id)
                        return (generated.SourceCode, generated.NodeSpans);
                    GeneratedCodeResult projectType = type.Generate();
                    return (projectType.SourceCode, projectType.NodeSpans);
                });
            diagnostics.AddRange(RoslynSemanticValidator.Validate(projectSources));
        }
        else
        {
            GeneratedCSharpPreview = string.Empty;
        }

        PreviewLines.Clear();
        foreach (GeneratedPreviewLine line in GeneratedPreviewSyntaxClassifier.Classify(GeneratedCSharpPreview))
            PreviewLines.Add(line);

        Diagnostics.Clear();
        foreach (GraphDiagnostic diagnostic in diagnostics)
            Diagnostics.Add(diagnostic);
        DiagnosticSummary = diagnostics.Count switch
        {
            0 => "No diagnostics",
            1 => "1 diagnostic",
            _ => $"{diagnostics.Count} diagnostics"
        };

        var nodeMap = Nodes.ToDictionary(n => n.Model.Id);
        foreach (IGrouping<Guid?, GraphDiagnostic> group in diagnostics
                     .Where(diagnostic => diagnostic.NodeId is not null)
                     .GroupBy(diagnostic => diagnostic.NodeId))
        {
            if (group.Key is Guid nodeId && nodeMap.TryGetValue(nodeId, out NodeViewModel? nodeVm))
            {
                nodeVm.HasError = group.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
                nodeVm.HasWarning = group.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Warning);
                nodeVm.DiagnosticMessage = string.Join(
                    Environment.NewLine,
                    group.Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}"));
            }
        }

        foreach (IGrouping<Guid?, GraphDiagnostic> group in diagnostics
                     .Where(diagnostic => diagnostic.NodeId is not null && diagnostic.PortId is not null)
                     .GroupBy(diagnostic => diagnostic.PortId))
        {
            if (group.Key is Guid portId)
            {
                PortViewModel? portVm = Nodes
                    .SelectMany(node => node.Inputs.Concat(node.Outputs))
                    .FirstOrDefault(port => port.Model.Id == portId);
                if (portVm is not null)
                    portVm.ErrorMessage = string.Join(
                        Environment.NewLine,
                        group.Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}"));
            }
        }
    }
}

public partial class ProjectViewModel : ObservableObject
{
    private ScriptProject _project;
    private WorkspaceProjectState _workspaceState;
    private readonly ProjectTypeResolver _projectTypeResolver;
    private bool _isLoading;

    public ObservableCollection<TypeDefinition> Types { get; }
    public ObservableCollection<string> AssemblyReferences { get; } = [];
    public ObservableCollection<MemberDefinition> Members { get; } = [];
    public ObservableCollection<EnumValueDefinition> EnumValues { get; } = [];
    public ObservableCollection<MethodGraph> Methods { get; } = [];
    public ObservableCollection<ParameterDefinition> Parameters { get; } = [];
    public ObservableCollection<string> ValueTypeNames { get; } = ["int", "float", "bool", "string"];
    public ObservableCollection<string> TypeReferenceNames { get; } = ["int", "float", "bool", "string"];
    public ObservableCollection<string> MethodReturnTypeNames { get; } = ["void", "int", "float", "bool", "string"];
    public IReadOnlyList<AccessModifier> AccessModifierNames { get; } =
        [AccessModifier.Public, AccessModifier.Private, AccessModifier.Protected, AccessModifier.Internal];
    public IReadOnlyList<MemberKind> MemberKindNames { get; } =
        [MemberKind.Field, MemberKind.AutoProperty];
    public IReadOnlyList<TypeDeclarationKind> TypeDeclarationKindNames { get; } =
        [TypeDeclarationKind.Class, TypeDeclarationKind.Struct,
            TypeDeclarationKind.Interface, TypeDeclarationKind.Enum];

    [ObservableProperty]
    public partial string ProjectName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial TypeDefinition? SelectedType { get; set; }

    [ObservableProperty]
    public partial MethodCanvasViewModel? Canvas { get; set; }

    [ObservableProperty]
    public partial MemberDefinition? SelectedMember { get; set; }

    [ObservableProperty]
    public partial EnumValueDefinition? SelectedEnumValue { get; set; }

    [ObservableProperty]
    public partial MethodGraph? SelectedMethod { get; set; }

    [ObservableProperty]
    public partial ParameterDefinition? SelectedParameter { get; set; }

    [ObservableProperty]
    public partial string SelectedTypeName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SelectedTypeNamespace { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SelectedTypeBaseName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial TypeDeclarationKind SelectedTypeDeclarationKind { get; set; } =
        TypeDeclarationKind.Class;

    [ObservableProperty]
    public partial string SelectedTypeInterfaces { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SelectedEnumValueName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SelectedMemberName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SelectedMemberTypeName { get; set; } = "int";

    [ObservableProperty]
    public partial MemberKind SelectedMemberKind { get; set; } = MemberKind.Field;

    [ObservableProperty]
    public partial AccessModifier SelectedMemberAccess { get; set; } = AccessModifier.Public;

    [ObservableProperty]
    public partial bool SelectedMemberIsStatic { get; set; }

    [ObservableProperty]
    public partial string SelectedMemberInitializer { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SelectedMethodName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SelectedMethodReturnTypeName { get; set; } = "void";

    [ObservableProperty]
    public partial AccessModifier SelectedMethodAccess { get; set; } = AccessModifier.Public;

    [ObservableProperty]
    public partial bool SelectedMethodIsStatic { get; set; }

    [ObservableProperty]
    public partial bool SelectedMethodIsConstructor { get; set; }

    [ObservableProperty] private string _selectedParameterName = string.Empty;
    [ObservableProperty]
    public partial string SelectedParameterTypeName { get; set; } = "int";

    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? ProjectFilePath { get; set; }

    [ObservableProperty]
    public partial string? SelectedAssemblyReferencePath { get; set; }

    [ObservableProperty]
    public partial bool IsDirty { get; set; }

    public ScriptProject Model => _project;
    public event EventHandler? ModelChanged;
    public event EventHandler? ProjectSaved;
    public event EventHandler? WorkspaceStateChanged;

    public ProjectViewModel(ScriptProject project)
    {
        _project = project;
        _workspaceState = WorkspaceProjectState.Create(project.Id);
        ProjectName = project.Name;
        Types = new ObservableCollection<TypeDefinition>(project.Types);
        foreach (string reference in project.AssemblyReferences)
            AssemblyReferences.Add(reference);
        _projectTypeResolver = new ProjectTypeResolver(Types);
        _projectTypeResolver.BindKnownReferences();
        foreach (MethodGraph method in Types.SelectMany(type => type.Methods))
            VariableIdentityResolver.BindUnambiguousReferences(method);
        RefreshTypeNames();

        if (Types.Count == 0)
            CreateType();
        else
            SelectedType = Types[0];
    }

    partial void OnProjectNameChanged(string value)
    {
        if (string.Equals(_project.Name, value, StringComparison.Ordinal))
            return;
        _project.Name = value;
        MarkDirty();
    }

    partial void OnCanvasChanged(MethodCanvasViewModel? oldValue, MethodCanvasViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.ModelChanged -= MarkDirty;
            oldValue.WorkspaceChanged -= Canvas_WorkspaceChanged;
        }
        if (newValue is not null)
        {
            newValue.ModelChanged += MarkDirty;
            newValue.WorkspaceChanged += Canvas_WorkspaceChanged;
        }
    }

    public WorkspaceProjectState WorkspaceState => _workspaceState;

    public void AttachWorkspaceState(WorkspaceProjectState workspaceState)
    {
        ArgumentNullException.ThrowIfNull(workspaceState);
        if (workspaceState.ProjectId != _project.Id)
            throw new ArgumentException("Workspace state belongs to another project.", nameof(workspaceState));

        _workspaceState = workspaceState;
        if (SelectedType is not null && SelectedMethod is not null)
            Canvas = new MethodCanvasViewModel(
                SelectedType,
                SelectedMethod,
                Types,
                _workspaceState.GetMethod(SelectedMethod.Id));
    }

    private void Canvas_WorkspaceChanged()
        => WorkspaceStateChanged?.Invoke(this, EventArgs.Empty);

    partial void OnSelectedTypeChanged(TypeDefinition? value)
    {
        Members.Clear();
        EnumValues.Clear();
        Methods.Clear();
        SelectedMember = null;
        SelectedEnumValue = null;
        SelectedMethod = null;

        if (value is null)
        {
            Canvas = null;
            SelectedTypeName = string.Empty;
            SelectedTypeNamespace = string.Empty;
            SelectedTypeBaseName = string.Empty;
            SelectedTypeInterfaces = string.Empty;
            SelectedTypeDeclarationKind = TypeDeclarationKind.Class;
            return;
        }

        if (value.DeclarationKind == TypeDeclarationKind.Class && value.Methods.Count == 0)
        {
            value.AddMethod(MethodGraph.Create("Execute", TypeRef.Void));
            MarkDirty();
        }

        SelectedTypeName = value.Name;
        SelectedTypeNamespace = value.Namespace;
        SelectedTypeBaseName = value.BaseType?.ToString() ?? string.Empty;
        SelectedTypeDeclarationKind = value.DeclarationKind;
        SelectedTypeInterfaces = string.Join(
            Environment.NewLine,
            value.Interfaces.Select(@interface => @interface.ToString()));

        foreach (MemberDefinition member in value.Members)
            Members.Add(member);
        foreach (EnumValueDefinition enumValue in value.EnumValues)
            EnumValues.Add(enumValue);
        foreach (MethodGraph method in value.Methods)
            Methods.Add(method);

        SelectedMember = Members.FirstOrDefault();
        SelectedEnumValue = EnumValues.FirstOrDefault();
        SelectedMethod = Methods.FirstOrDefault();
        RefreshTypeNames();
    }

    partial void OnSelectedEnumValueChanged(EnumValueDefinition? value)
        => SelectedEnumValueName = value?.Name ?? string.Empty;

    partial void OnSelectedMemberChanged(MemberDefinition? value)
    {
        SelectedMemberName = value?.Name ?? string.Empty;
        SelectedMemberTypeName = value?.Type.ToString() ?? "int";
        SelectedMemberKind = value?.Kind ?? MemberKind.Field;
        SelectedMemberAccess = value?.Access ?? AccessModifier.Public;
        SelectedMemberIsStatic = value?.IsStatic ?? false;
        SelectedMemberInitializer = value?.InitializerExpression ?? string.Empty;
        NotifyMemberOrderCommands();
    }

    partial void OnSelectedMethodChanged(MethodGraph? value)
    {
        Parameters.Clear();
        SelectedParameter = null;
        SelectedMethodName = value?.Name ?? string.Empty;
        SelectedMethodReturnTypeName = value?.ReturnType.ToString() ?? "void";
        SelectedMethodAccess = value?.Access ?? AccessModifier.Public;
        SelectedMethodIsStatic = value?.IsStatic ?? false;
        SelectedMethodIsConstructor = value?.IsConstructor ?? false;

        if (value is null || SelectedType is null)
        {
            Canvas = null;
            MoveMethodUpCommand.NotifyCanExecuteChanged();
            MoveMethodDownCommand.NotifyCanExecuteChanged();
            return;
        }

        foreach (ParameterDefinition parameter in value.Parameters)
            Parameters.Add(parameter);

        SelectedParameter = Parameters.FirstOrDefault();
        Canvas = new MethodCanvasViewModel(
            SelectedType,
            value,
            Types,
            _workspaceState.GetMethod(value.Id));
        MoveMethodUpCommand.NotifyCanExecuteChanged();
        MoveMethodDownCommand.NotifyCanExecuteChanged();
        if (!_isLoading)
            WorkspaceStateChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnSelectedParameterChanged(ParameterDefinition? value)
    {
        SelectedParameterName = value?.Name ?? string.Empty;
        SelectedParameterTypeName = value?.Type.ToString() ?? "int";
        NotifyParameterOrderCommands();
    }

    [RelayCommand]
    private void CreateType()
    {
        string baseName = "NewClass";
        string name = baseName;
        int suffix = 2;
        while (Types.Any(type => type.Name == name))
            name = $"{baseName}{suffix++}";

        TypeDefinition type = new() { Name = name };
        type.AddMethod(MethodGraph.Create("Execute", TypeRef.Void));
        _project.AddType(type);
        Types.Add(type);
        MarkDirty();
        RefreshTypeNames();
        SelectedType = type;
    }

    [RelayCommand]
    private void SaveType()
    {
        if (SelectedType is null)
        {
            StatusMessage = "Select a class before editing its definition.";
            return;
        }

        TypeDefinition type = SelectedType;
        MemberDefinition? selectedMember = SelectedMember;
        EnumValueDefinition? selectedEnumValue = SelectedEnumValue;
        MethodGraph? selectedMethod = SelectedMethod;
        ParameterDefinition? selectedParameter = SelectedParameter;
        string name = SelectedTypeName.Trim();
        string namespaceName = SelectedTypeNamespace.Trim();
        string baseName = SelectedTypeBaseName.Trim();
        string[] interfaceNames = SelectedTypeInterfaces
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (!SyntaxFacts.IsValidIdentifier(name))
        {
            StatusMessage = $"'{name}' is not a valid C# type name.";
            return;
        }

        if (string.IsNullOrWhiteSpace(namespaceName) ||
            SyntaxFactory.ParseName(namespaceName).ContainsDiagnostics)
        {
            StatusMessage = $"'{namespaceName}' is not a valid C# namespace.";
            return;
        }

        if (!string.IsNullOrEmpty(baseName) &&
            SyntaxFactory.ParseTypeName(baseName).ContainsDiagnostics)
        {
            StatusMessage = $"'{baseName}' is not a valid base type.";
            return;
        }
        if (interfaceNames.Any(interfaceName =>
                SyntaxFactory.ParseTypeName(interfaceName).ContainsDiagnostics) ||
            interfaceNames.Distinct(StringComparer.Ordinal).Count() != interfaceNames.Length)
        {
            StatusMessage = "Enter valid, unique interface types, one per line.";
            return;
        }

        if ((SelectedTypeDeclarationKind is TypeDeclarationKind.Struct or TypeDeclarationKind.Interface or
                TypeDeclarationKind.Enum) && !string.IsNullOrEmpty(baseName))
        {
            StatusMessage = $"{SelectedTypeDeclarationKind} declarations cannot have a base class.";
            return;
        }
        if (SelectedTypeDeclarationKind == TypeDeclarationKind.Enum &&
            (interfaceNames.Length > 0 || type.Members.Count > 0 ||
             type.Methods.Count > 0 || type.EnumValues.Count > 0))
        {
            StatusMessage =
                "Remove members, methods, base types, interfaces, and enum values before changing to an enum.";
            return;
        }
        if (SelectedTypeDeclarationKind != TypeDeclarationKind.Enum && type.EnumValues.Count > 0)
        {
            StatusMessage = "Remove enum values before changing to a non-enum type.";
            return;
        }
        if (SelectedTypeDeclarationKind == TypeDeclarationKind.Interface &&
            (type.Members.Any(member => member.Kind == MemberKind.Field) ||
             type.Methods.Any(method => method.IsConstructor)))
        {
            StatusMessage = "Interfaces cannot contain fields or constructors.";
            return;
        }

        string oldName = type.Name;
        string oldNamespace = type.Namespace;
        TypeRef? previousBaseType = type.BaseType;
        TypeDeclarationKind previousDeclarationKind = type.DeclarationKind;
        TypeRef[] updatedInterfaces = [.. interfaceNames.Select(interfaceName =>
            _projectTypeResolver.BindIdentity(new TypeRef(interfaceName), namespaceName))];
        TypeRef? updatedBaseType = string.IsNullOrEmpty(baseName)
            ? null
            : _projectTypeResolver.BindIdentity(new TypeRef(baseName), namespaceName);
        bool changed = oldName != name ||
                       oldNamespace != namespaceName ||
                       previousBaseType != updatedBaseType ||
                       previousDeclarationKind != SelectedTypeDeclarationKind ||
                       !type.Interfaces.SequenceEqual(updatedInterfaces);
        type.Name = name;
        type.Namespace = namespaceName;
        if (updatedBaseType is null)
            type.BaseType = null;
        if (SelectedTypeDeclarationKind == TypeDeclarationKind.Enum)
            type.ReplaceInterfaces([]);
        type.DeclarationKind = SelectedTypeDeclarationKind;
        type.BaseType = updatedBaseType;
        type.ReplaceInterfaces(updatedInterfaces);
        if (oldName != name || oldNamespace != namespaceName)
            RenameTypeReferences(type.Id, oldName, oldNamespace, name, namespaceName);

        int index = Types.IndexOf(type);
        if (index >= 0)
        {
            SelectedType = null;
            Types[index] = type;
            SelectedType = type;
            if (selectedMember is not null && Members.Contains(selectedMember))
                SelectedMember = selectedMember;
            if (selectedEnumValue is not null && EnumValues.Contains(selectedEnumValue))
                SelectedEnumValue = selectedEnumValue;
            if (selectedMethod is not null && Methods.Contains(selectedMethod))
            {
                SelectedMethod = selectedMethod;
                if (selectedParameter is not null && Parameters.Contains(selectedParameter))
                    SelectedParameter = selectedParameter;
            }
        }

        RefreshTypeNames();
        Canvas?.RebuildFromModel();
        Canvas?.RunValidationPipeline();
        if (changed)
            MarkDirty();
        StatusMessage = "Type definition updated.";
    }

    [RelayCommand]
    private void AddField()
        => AddMember(MemberKind.Field);

    [RelayCommand]
    private void AddProperty()
        => AddMember(MemberKind.AutoProperty);

    [RelayCommand]
    private void AddEnumValue()
    {
        if (SelectedType?.DeclarationKind != TypeDeclarationKind.Enum)
        {
            StatusMessage = "Select an enum declaration before adding a value.";
            return;
        }

        string baseName = "Value";
        string name = baseName;
        int suffix = 2;
        while (SelectedType.EnumValues.Any(value => value.Name == name))
            name = $"{baseName}{suffix++}";

        EnumValueDefinition enumValue = SelectedType.AddEnumValue(name);
        EnumValues.Add(enumValue);
        SelectedEnumValue = enumValue;
        MarkDirty();
    }

    [RelayCommand]
    private void DeleteEnumValue()
    {
        if (SelectedType is null || SelectedEnumValue is null)
            return;

        SelectedType.RemoveEnumValue(SelectedEnumValue);
        EnumValues.Remove(SelectedEnumValue);
        SelectedEnumValue = EnumValues.FirstOrDefault();
        MarkDirty();
    }

    [RelayCommand]
    private void SaveEnumValue()
    {
        if (SelectedType?.DeclarationKind != TypeDeclarationKind.Enum ||
            SelectedEnumValue is null)
        {
            StatusMessage = "Select an enum value before editing it.";
            return;
        }

        string name = SelectedEnumValueName.Trim();
        if (!SyntaxFacts.IsValidIdentifier(name) ||
            SelectedType.EnumValues.Any(value =>
                value.Id != SelectedEnumValue.Id && value.Name == name))
        {
            StatusMessage = "Enter a valid, unique enum value name.";
            return;
        }

        if (SelectedEnumValue.Name == name)
            return;
        SelectedEnumValue.Name = name;
        RefreshCollectionItem(EnumValues, SelectedEnumValue);
        MarkDirty();
        StatusMessage = "Enum value updated.";
    }

    private void AddMember(MemberKind kind)
    {
        if (SelectedType is null)
        {
            StatusMessage = "Select a type before adding a member.";
            return;
        }
        if (SelectedType.DeclarationKind == TypeDeclarationKind.Enum ||
            SelectedType.DeclarationKind == TypeDeclarationKind.Interface && kind == MemberKind.Field)
        {
            StatusMessage = $"{SelectedType.DeclarationKind} declarations cannot contain {kind} members.";
            return;
        }

        string baseName = kind == MemberKind.Field ? "field" : "property";
        HashSet<string> existingNames = SelectedType.Members
            .Select(member => member.Name)
            .ToHashSet(StringComparer.Ordinal);
        string name = baseName;
        int suffix = 2;
        while (existingNames.Contains(name))
            name = $"{baseName}{suffix++}";

        MemberDefinition member = SelectedType.AddMember(kind, name);
        Members.Add(member);
        SelectedMember = member;
        MarkDirty();
        Canvas?.RefreshSymbolOptions();
        Canvas?.RunValidationPipeline();
    }

    [RelayCommand]
    private void DeleteMember()
    {
        if (SelectedType is null || SelectedMember is null)
            return;

        SelectedType.RemoveMember(SelectedMember);
        Members.Remove(SelectedMember);
        SelectedMember = Members.FirstOrDefault();
        MarkDirty();
        Canvas?.RefreshSymbolOptions();
        Canvas?.RunValidationPipeline();
        StatusMessage = "Member removed.";
    }

    [RelayCommand(CanExecute = nameof(CanMoveMemberUp))]
    private void MoveMemberUp()
        => MoveSelectedMember(-1);

    [RelayCommand(CanExecute = nameof(CanMoveMemberDown))]
    private void MoveMemberDown()
        => MoveSelectedMember(1);

    private bool CanMoveMemberUp()
        => SelectedMember is not null && Members.IndexOf(SelectedMember) > 0;

    private bool CanMoveMemberDown()
        => SelectedMember is not null &&
           Members.IndexOf(SelectedMember) < Members.Count - 1;

    private void MoveSelectedMember(int offset)
    {
        if (SelectedType is null || SelectedMember is null)
            return;

        int currentIndex = Members.IndexOf(SelectedMember);
        int targetIndex = currentIndex + offset;
        if (!SelectedType.MoveMember(SelectedMember, targetIndex))
            return;

        Members.Move(currentIndex, targetIndex);
        NotifyMemberOrderCommands();
        Canvas?.RunValidationPipeline();
        MarkDirty();
        StatusMessage = "Member order updated.";
    }

    private void NotifyMemberOrderCommands()
    {
        MoveMemberUpCommand.NotifyCanExecuteChanged();
        MoveMemberDownCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void SaveMember()
    {
        if (SelectedType is null || SelectedMember is null)
        {
            StatusMessage = "Select a member before editing its definition.";
            return;
        }

        if (!SyntaxFacts.IsValidIdentifier(SelectedMemberName.Trim()) ||
            !TypeNameValidation.IsValidValueTypeName(SelectedMemberTypeName) ||
            SelectedType.DeclarationKind == TypeDeclarationKind.Enum ||
            SelectedType.DeclarationKind == TypeDeclarationKind.Interface &&
            (SelectedMemberKind == MemberKind.Field ||
             SelectedMemberIsStatic ||
             !string.IsNullOrWhiteSpace(SelectedMemberInitializer)))
        {
            StatusMessage = "Enter a valid member name, type, kind, and access modifier.";
            return;
        }

        MemberDefinition member = SelectedMember;
        string previousName = member.Name;
        TypeRef previousType = member.Type;
        TypeRef updatedMemberType = _projectTypeResolver.BindIdentity(
            new TypeRef(SelectedMemberTypeName),
            SelectedType.Namespace);
        bool changed = previousName != SelectedMemberName.Trim() ||
                       previousType != updatedMemberType ||
                       member.Kind != SelectedMemberKind ||
                       member.Access != SelectedMemberAccess ||
                       member.IsStatic != SelectedMemberIsStatic ||
                       member.InitializerExpression !=
                       (string.IsNullOrWhiteSpace(SelectedMemberInitializer)
                           ? null
                           : SelectedMemberInitializer.Trim());
        member.Name = SelectedMemberName.Trim();
        member.Type = updatedMemberType;
        member.Kind = SelectedMemberKind;
        member.Access = SelectedMemberAccess;
        member.IsStatic = SelectedMemberIsStatic;
        member.InitializerExpression = string.IsNullOrWhiteSpace(SelectedMemberInitializer)
            ? null
            : SelectedMemberInitializer.Trim();
        if (!string.Equals(previousName, member.Name, StringComparison.Ordinal) ||
            previousType != member.Type)
            RenameMemberReferences(member);
        SelectedMember = null;
        RefreshCollectionItem(Members, member);
        SelectedMember = member;
        Canvas?.RefreshSymbolOptions();
        Canvas?.RunValidationPipeline();
        if (changed)
            MarkDirty();
        StatusMessage = "Member definition updated.";
    }

    [RelayCommand]
    private void AddMethod()
    {
        if (SelectedType is null)
        {
            StatusMessage = "Select a type before adding a method.";
            return;
        }
        if (SelectedType.DeclarationKind == TypeDeclarationKind.Enum)
        {
            StatusMessage = "Enum declarations cannot contain methods.";
            return;
        }

        string baseName = "NewMethod";
        string name = baseName;
        int suffix = 2;
        while (SelectedType.Methods.Any(method => !method.IsConstructor && method.Name == name))
            name = $"{baseName}{suffix++}";

        MethodGraph method = MethodGraph.Create(name, TypeRef.Void);
        SelectedType.AddMethod(method);
        Methods.Add(method);
        SelectedMethod = method;
        MarkDirty();
        Canvas?.RefreshSymbolOptions();
        StatusMessage = "Method added.";
    }

    [RelayCommand]
    private void AddConstructor()
    {
        if (SelectedType is null ||
            SelectedType.DeclarationKind is not (TypeDeclarationKind.Class or TypeDeclarationKind.Struct))
        {
            StatusMessage = "Only classes and structs can have constructors.";
            return;
        }

        MethodGraph constructor = MethodGraph.Create(
            SelectedType.Name,
            TypeRef.Void,
            isConstructor: true);
        SelectedType.AddMethod(constructor);
        Methods.Add(constructor);
        SelectedMethod = constructor;
        MarkDirty();
        Canvas?.RefreshSymbolOptions();
        StatusMessage = "Constructor added.";
    }

    [RelayCommand]
    private void DeleteMethod()
    {
        if (SelectedType is null || SelectedMethod is null)
            return;
        if (SelectedTypeDeclarationKind == TypeDeclarationKind.Class &&
            SelectedType.Methods.Count <= 1)
        {
            StatusMessage = "A class must retain at least one method or constructor.";
            return;
        }

        SelectedType.RemoveMethod(SelectedMethod);
        Methods.Remove(SelectedMethod);
        SelectedMethod = Methods.FirstOrDefault();
        MarkDirty();
        Canvas?.RefreshSymbolOptions();
        Canvas?.RunValidationPipeline();
        StatusMessage = "Method removed.";
    }

    [RelayCommand(CanExecute = nameof(CanMoveMethodUp))]
    private void MoveMethodUp()
        => MoveSelectedMethod(-1);

    [RelayCommand(CanExecute = nameof(CanMoveMethodDown))]
    private void MoveMethodDown()
        => MoveSelectedMethod(1);

    private bool CanMoveMethodUp()
        => SelectedMethod is not null && Methods.IndexOf(SelectedMethod) > 0;

    private bool CanMoveMethodDown()
        => SelectedMethod is not null &&
           Methods.IndexOf(SelectedMethod) < Methods.Count - 1;

    private void MoveSelectedMethod(int offset)
    {
        if (SelectedType is null || SelectedMethod is null)
            return;

        int currentIndex = Methods.IndexOf(SelectedMethod);
        int targetIndex = currentIndex + offset;
        if (!SelectedType.MoveMethod(SelectedMethod, targetIndex))
            return;

        Methods.Move(currentIndex, targetIndex);
        MoveMethodUpCommand.NotifyCanExecuteChanged();
        MoveMethodDownCommand.NotifyCanExecuteChanged();
        Canvas?.RunValidationPipeline();
        MarkDirty();
        StatusMessage = "Method order updated.";
    }

    [RelayCommand]
    private void SaveMethod()
    {
        if (SelectedType is null || SelectedMethod is null)
        {
            StatusMessage = "Select a method before editing its definition.";
            return;
        }

        MethodGraph method = SelectedMethod;
        ParameterDefinition? selectedParameter = SelectedParameter;
        string name = SelectedMethodName.Trim();
        if ((!SelectedMethodIsConstructor && !SyntaxFacts.IsValidIdentifier(name)) ||
            (SelectedMethodReturnTypeName != "void" &&
             !TypeNameValidation.IsValidValueTypeName(SelectedMethodReturnTypeName)) ||
            (SelectedMethodIsConstructor && SelectedMethodReturnTypeName != "void") ||
            SelectedType.DeclarationKind == TypeDeclarationKind.Enum ||
            SelectedType.DeclarationKind == TypeDeclarationKind.Interface &&
            SelectedMethodIsConstructor)
        {
            StatusMessage = "Enter a valid method name, return type, and access modifier. Constructors must return void.";
            return;
        }

        TypeRef previousReturnType = method.ReturnType;
        string previousName = method.Name;
        int previousParameterCount = method.Parameters.Count;
        TypeRef updatedReturnType = _projectTypeResolver.BindIdentity(
            new TypeRef(SelectedMethodReturnTypeName),
            SelectedType.Namespace);
        bool changed = previousName != (SelectedMethodIsConstructor ? SelectedType.Name : name) ||
                       previousReturnType != updatedReturnType ||
                       method.Access != SelectedMethodAccess ||
                       method.IsStatic != (!SelectedMethodIsConstructor && SelectedMethodIsStatic) ||
                       method.IsConstructor != SelectedMethodIsConstructor;
        method.Name = SelectedMethodIsConstructor ? SelectedType.Name : name;
        method.ReturnType = updatedReturnType;
        method.Access = SelectedMethodAccess;
        method.IsStatic = !SelectedMethodIsConstructor && SelectedMethodIsStatic;
        method.IsConstructor = SelectedMethodIsConstructor;
        if (previousName != method.Name ||
            previousParameterCount != method.Parameters.Count ||
            previousReturnType != method.ReturnType)
            RenameMethodReferences(method);
        if (previousReturnType != method.ReturnType)
            method.SynchronizeReturnNodes();
        SelectedMethod = null;
        RefreshCollectionItem(Methods, method);
        SelectedMethod = method;
        if (selectedParameter is not null && Parameters.Contains(selectedParameter))
            SelectedParameter = selectedParameter;
        Canvas?.RunValidationPipeline();
        Canvas?.RefreshSymbolOptions();
        if (changed)
            MarkDirty();
        StatusMessage = "Method definition updated.";
    }

    [RelayCommand]
    private void AddParameter()
    {
        if (SelectedMethod is null)
        {
            StatusMessage = "Select a method before adding a parameter.";
            return;
        }

        string baseName = "param";
        string name = baseName;
        int suffix = 2;
        while (SelectedMethod.Parameters.Any(parameter => parameter.Name == name))
            name = $"{baseName}{suffix++}";

        ParameterDefinition parameter = new() { Name = name };
        SelectedMethod.AddParameter(parameter);
        Parameters.Add(parameter);
        SelectedParameter = parameter;
        MarkDirty();
        RenameMethodReferences(SelectedMethod);
        Canvas?.RefreshSymbolOptions();
        Canvas?.RunValidationPipeline();
    }

    [RelayCommand]
    private void DeleteParameter()
    {
        if (SelectedMethod is null || SelectedParameter is null)
            return;

        SelectedMethod.RemoveParameter(SelectedParameter);
        Parameters.Remove(SelectedParameter);
        MarkDirty();
        RenameMethodReferences(SelectedMethod);
        SelectedParameter = Parameters.FirstOrDefault();
        Canvas?.RefreshSymbolOptions();
        Canvas?.RunValidationPipeline();
        StatusMessage = "Parameter removed.";
    }

    [RelayCommand(CanExecute = nameof(CanMoveParameterUp))]
    private void MoveParameterUp()
        => MoveSelectedParameter(-1);

    [RelayCommand(CanExecute = nameof(CanMoveParameterDown))]
    private void MoveParameterDown()
        => MoveSelectedParameter(1);

    private bool CanMoveParameterUp()
        => SelectedParameter is not null && Parameters.IndexOf(SelectedParameter) > 0;

    private bool CanMoveParameterDown()
        => SelectedParameter is not null &&
           Parameters.IndexOf(SelectedParameter) < Parameters.Count - 1;

    private void MoveSelectedParameter(int offset)
    {
        if (SelectedMethod is null || SelectedParameter is null)
            return;

        int currentIndex = Parameters.IndexOf(SelectedParameter);
        int targetIndex = currentIndex + offset;
        if (!SelectedMethod.MoveParameter(SelectedParameter, targetIndex))
            return;

        Parameters.Move(currentIndex, targetIndex);
        NotifyParameterOrderCommands();
        Canvas?.RefreshSymbolOptions();
        Canvas?.RunValidationPipeline();
        MarkDirty();
        StatusMessage = "Parameter order updated.";
    }

    private void NotifyParameterOrderCommands()
    {
        MoveParameterUpCommand.NotifyCanExecuteChanged();
        MoveParameterDownCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void SaveParameter()
    {
        if (SelectedMethod is null || SelectedParameter is null)
        {
            StatusMessage = "Select a parameter before editing it.";
            return;
        }

        if (!SyntaxFacts.IsValidIdentifier(SelectedParameterName.Trim()) ||
            !TypeNameValidation.IsValidValueTypeName(SelectedParameterTypeName))
        {
            StatusMessage = "Enter a valid parameter name and type.";
            return;
        }

        ParameterDefinition parameter = SelectedParameter;
        string previousName = parameter.Name;
        TypeRef updatedParameterType = _projectTypeResolver.BindIdentity(
            new TypeRef(SelectedParameterTypeName),
            SelectedType?.Namespace);
        bool changed = previousName != SelectedParameterName.Trim() ||
                       parameter.Type != updatedParameterType;
        parameter.Name = SelectedParameterName.Trim();
        parameter.Type = updatedParameterType;
        if (previousName != parameter.Name)
            RenameVariableReferences(SelectedMethod, parameter.Id, parameter.Name);
        SelectedParameter = null;
        RefreshCollectionItem(Parameters, parameter);
        SelectedParameter = parameter;
        Canvas?.RefreshSymbolOptions();
        Canvas?.RunValidationPipeline();
        if (changed)
            MarkDirty();
        StatusMessage = "Parameter updated.";
    }

    private void RefreshTypeNames()
    {
        HashSet<string> externalTypeNames = new(StringComparer.Ordinal);
        HashSet<string> externalValueTypeNames = new(StringComparer.Ordinal);
        foreach (string assemblyPath in _project.AssemblyReferences)
        {
            externalTypeNames.UnionWith(
                ClrTypeResolver.GetPublicTypeNamesForPath(assemblyPath, includeStaticTypes: true));
            externalValueTypeNames.UnionWith(
                ClrTypeResolver.GetPublicTypeNamesForPath(assemblyPath));
        }

        HashSet<string> importedStaticTypeNames = RoslynSemanticValidator
            .GetImportedTypeNames(includeStaticTypes: true)
            .Except(RoslynSemanticValidator.GetImportedTypeNames(), StringComparer.Ordinal)
            .ToHashSet(StringComparer.Ordinal);
        HashSet<string> elementTypes = new(StringComparer.Ordinal)
        {
            "bool", "byte", "char", "decimal", "double", "float", "int", "long",
            "object", "sbyte", "short", "string", "uint", "ulong", "ushort"
        };
        foreach (string importedType in RoslynSemanticValidator.GetImportedTypeNames())
            elementTypes.Add(importedType);
        elementTypes.UnionWith(externalValueTypeNames);

        string currentNamespace = SelectedType?.Namespace ?? "Generated";
        foreach (TypeDefinition type in Types)
        {
            string typeName = type.Namespace == currentNamespace
                ? type.Name
                : $"{type.Namespace}.{type.Name}";
            elementTypes.Add(typeName);
            foreach (MemberDefinition member in type.Members)
                elementTypes.Add(member.Type.ToString());
            if (type.BaseType is { } baseType)
                elementTypes.Add(baseType.Name);
            foreach (TypeRef implementedInterface in type.Interfaces)
                elementTypes.Add(implementedInterface.ToString());

            foreach (MethodGraph method in type.Methods)
            {
                if (method.ReturnType != TypeRef.Void)
                    elementTypes.Add(method.ReturnType.ToString());
                foreach (ParameterDefinition parameter in method.Parameters)
                    elementTypes.Add(parameter.Type.ToString());
                foreach (GraphNode node in method.Nodes)
                    if (node.Payload is IReferencedTypePayload referenced)
                        foreach (TypeRef referencedType in referenced.ReferencedTypes)
                        {
                            string simpleName = referencedType.Name.Split('.').Last();
                            bool isProjectType = Types.Any(candidate =>
                                candidate.Name == referencedType.Name ||
                                $"{candidate.Namespace}.{candidate.Name}" == referencedType.Name);
                            if (isProjectType ||
                                !importedStaticTypeNames.Contains(referencedType.Name) &&
                                !importedStaticTypeNames.Contains(simpleName))
                                elementTypes.Add(referencedType.Name);
                        }
            }
        }

        string[] elementTypeNames = [.. elementTypes
            .Where(TypeNameValidation.IsValidValueTypeName)
            .OrderBy(name => name, StringComparer.Ordinal)];

        HashSet<string> availableTypes = new(elementTypeNames, StringComparer.Ordinal);
        foreach (string genericTypeName in RoslynSemanticValidator.GetGenericTypeNames(elementTypeNames))
            availableTypes.Add(genericTypeName);
        foreach (string typeName in availableTypes
                     .Where(name => !name.EndsWith('?'))
                     .ToArray())
            availableTypes.Add($"{typeName}?");

        ValueTypeNames.Clear();
        foreach (string typeName in availableTypes.OrderBy(name => name, StringComparer.Ordinal))
            ValueTypeNames.Add(typeName);

        TypeReferenceNames.Clear();
        foreach (string typeName in availableTypes
                     .Concat(RoslynSemanticValidator.GetImportedTypeNames(includeStaticTypes: true))
                     .Concat(externalTypeNames)
                     .Distinct(StringComparer.Ordinal)
                     .OrderBy(name => name, StringComparer.Ordinal))
            TypeReferenceNames.Add(typeName);

        MethodReturnTypeNames.Clear();
        MethodReturnTypeNames.Add("void");
        foreach (string typeName in ValueTypeNames)
            MethodReturnTypeNames.Add(typeName);

    }

    private void RenameTypeReferences(
        Guid renamedTypeId,
        string oldName,
        string oldNamespace,
        string newName,
        string newNamespace)
    {
        string oldQualifiedName = $"{oldNamespace}.{oldName}";
        string newQualifiedName = $"{newNamespace}.{newName}";

        TypeRef? RenameForContext(
            TypeRef? reference,
            string sourceNamespace,
            string currentNamespace)
        {
            if (reference is not { } type)
                return null;

            if (type.ProjectTypeId == renamedTypeId)
                return type with
                {
                    Name = string.Equals(currentNamespace, newNamespace, StringComparison.Ordinal)
                        ? newName
                        : newQualifiedName,
                    ProjectTypeId = renamedTypeId
                };
            if (type.ProjectTypeId is not null)
                return type;
            if (string.Equals(type.Name.TrimEnd('?'), oldQualifiedName, StringComparison.Ordinal))
                return type with { Name = newQualifiedName, ProjectTypeId = renamedTypeId };
            if (string.Equals(type.Name.TrimEnd('?'), oldName, StringComparison.Ordinal) &&
                string.Equals(sourceNamespace, oldNamespace, StringComparison.Ordinal))
            {
                return type with
                {
                    Name = string.Equals(currentNamespace, newNamespace, StringComparison.Ordinal)
                        ? newName
                        : newQualifiedName,
                    ProjectTypeId = renamedTypeId
                };
            }
            return type;
        }

        foreach (TypeDefinition type in _project.Types)
        {
            string sourceNamespace = type.Id == renamedTypeId ? oldNamespace : type.Namespace;
            type.BaseType = RenameForContext(type.BaseType, sourceNamespace, type.Namespace);
            type.ReplaceInterfaces(type.Interfaces.Select(reference =>
                RenameForContext(reference, sourceNamespace, type.Namespace) ?? reference));
            foreach (MemberDefinition member in type.Members)
                member.Type = RenameForContext(member.Type, sourceNamespace, type.Namespace) ?? member.Type;

            foreach (MethodGraph method in type.Methods)
            {
                if (type.Id == renamedTypeId && method.IsConstructor)
                    method.Name = newName;
                method.ReturnType = RenameForContext(
                    method.ReturnType,
                    sourceNamespace,
                    type.Namespace) ?? method.ReturnType;
                foreach (ParameterDefinition parameter in method.Parameters)
                    parameter.Type = RenameForContext(
                        parameter.Type,
                        sourceNamespace,
                        type.Namespace) ?? parameter.Type;

                foreach (GraphNode node in method.Nodes)
                {
                    if (node.Payload is not IReferencedTypePayload referenced)
                        continue;

                    INodePayload renamed = node.Payload;
                    foreach (TypeRef referencedType in referenced.ReferencedTypes)
                    {
                        TypeRef? replacement = RenameForContext(
                            referencedType,
                            sourceNamespace,
                            type.Namespace);
                        if (replacement is { } renamedType && renamedType != referencedType)
                            renamed = renamed.ReplaceTypeReference(referencedType, renamedType);
                    }
                    if (renamed != node.Payload)
                        method.ReplaceNodePayload(node.Id, renamed);
                }
            }
        }
    }

    private void RenameMemberReferences(MemberDefinition member)
    {
        foreach (MethodGraph method in _project.Types.SelectMany(type => type.Methods))
        {
            foreach (GraphNode node in method.Nodes)
            {
                INodePayload renamed = node.Payload switch
                {
                    MemberAccessPayload access when access.MemberId == member.Id =>
                        access with { MemberName = member.Name, MemberType = member.Type },
                    SetMemberPayload set when set.MemberId == member.Id =>
                        set with { MemberName = member.Name },
                    _ => node.Payload
                };
                if (renamed != node.Payload)
                    method.ReplaceNodePayload(node.Id, renamed);
            }
        }
    }

    private void RenameMethodReferences(MethodGraph method)
    {
        foreach (MethodGraph graph in _project.Types.SelectMany(type => type.Methods))
        {
            foreach (GraphNode node in graph.Nodes)
            {
                if (node.Payload is not InvokeMethodPayload invoke || invoke.MethodId != method.Id)
                    continue;
                graph.ReplaceNodePayload(node.Id, invoke with
                {
                    MethodName = method.Name,
                    ArgumentCount = method.Parameters.Count,
                    ReturnType = method.ReturnType
                });
            }
        }
    }

    private void RenameVariableReferences(MethodGraph method, Guid variableId, string name)
    {
        foreach (GraphNode node in method.Nodes)
        {
            if (node.Payload is not IReferencedVariablePayload reference ||
                reference.VariableId != variableId ||
                reference.VariableName == name)
                continue;
            method.ReplaceNodePayload(
                node.Id,
                reference.WithVariableName(name));
            Canvas?.Nodes.FirstOrDefault(viewModel => viewModel.Model.Id == node.Id)
                ?.NotifyPayloadChanged();
        }
    }

    private void RefreshCollectionItem<T>(ObservableCollection<T> collection, T item)
    {
        int index = collection.IndexOf(item);
        if (index >= 0)
            collection[index] = item;
    }

    public void NewProject()
    {
        ScriptProject project = new();
        LoadProject(project);
        ProjectFilePath = null;
        MarkDirty();
        StatusMessage = "New project created.";
    }

    public void LoadProject(ScriptProject project)
    {
        _isLoading = true;
        try
        {
            if (_workspaceState.ProjectId != project.Id)
                _workspaceState = WorkspaceProjectState.Create(project.Id);
            _project = project;
            ProjectName = project.Name;
            AssemblyReferences.Clear();
            foreach (string reference in project.AssemblyReferences)
                AssemblyReferences.Add(reference);
            Types.Clear();
            foreach (TypeDefinition type in project.Types)
                Types.Add(type);
            RefreshTypeNames();

            if (Types.Count == 0)
                CreateType();
            else
                SelectedType = Types[0];
        }
        finally
        {
            _isLoading = false;
            IsDirty = false;
        }
        WorkspaceStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void AddAssemblyReference(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            StatusMessage = "Choose an assembly file to add.";
            return;
        }

        try
        {
            string fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath))
            {
                StatusMessage = $"Assembly '{fullPath}' does not exist.";
                return;
            }

            ClrTypeResolver.LoadAssemblyReference(fullPath);
            if (!_project.AddAssemblyReference(fullPath))
            {
                StatusMessage = "That assembly is already referenced by this project.";
                return;
            }

            AssemblyReferences.Add(fullPath);
            RefreshTypeNames();
            Canvas?.RefreshSymbolOptions();
            Canvas?.RunValidationPipeline();
            MarkDirty();
            StatusMessage = $"Added assembly reference '{Path.GetFileName(fullPath)}'.";
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
                BadImageFormatException or ArgumentException or NotSupportedException)
        {
            StatusMessage = $"Could not load assembly reference '{path}': {exception.Message}";
        }
    }

    public void RemoveSelectedAssemblyReference()
    {
        if (SelectedAssemblyReferencePath is not { } path ||
            !_project.RemoveAssemblyReference(path))
        {
            StatusMessage = "Select an assembly reference to remove.";
            return;
        }

        AssemblyReferences.Remove(path);
        SelectedAssemblyReferencePath = null;
        RefreshTypeNames();
        Canvas?.RefreshSymbolOptions();
        Canvas?.RunValidationPipeline();
        MarkDirty();
        StatusMessage = "Removed the project reference. The assembly remains loaded until CodeVisor restarts.";
    }

    private void MarkDirty()
    {
        if (!_isLoading)
        {
            IsDirty = true;
            ModelChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool OpenProject(string path)
    {
        try
        {
            ProjectLoadResult loaded = CodeVisorProjectStore.LoadWithWorkspaceState(path);
            LoadProject(loaded.Project);
            AttachWorkspaceState(loaded.LegacyWorkspaceState);
            ProjectFilePath = path;
            StatusMessage = $"Opened '{path}'.";
            return true;
        }
        catch (ProjectFileException exception)
        {
            StatusMessage = exception.Message;
            return false;
        }
    }

    public bool SaveProject(string? path = null)
    {
        string? targetPath = path ?? ProjectFilePath;
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            StatusMessage = "Choose a project file path with Save As.";
            return false;
        }

        try
        {
            _project.Name = ProjectName;
            CodeVisorProjectStore.Save(_project, targetPath);
            ProjectFilePath = targetPath;
            IsDirty = false;
            StatusMessage = $"Saved '{targetPath}'.";
            ProjectSaved?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (ProjectFileException exception)
        {
            StatusMessage = exception.Message;
            return false;
        }
    }

    public bool ExportSource(string path)
    {
        try
        {
            BuildExportService.ExportGeneratedSource(_project, path);
            StatusMessage = $"Exported generated source to '{path}'.";
            return true;
        }
        catch (IOException exception)
        {
            StatusMessage = exception.Message;
            return false;
        }
    }

    public bool BuildDll(string path)
    {
        BuildResult result = BuildExportService.BuildDll(_project, path);
        if (result.Success)
        {
            StatusMessage = $"Built DLL '{result.ArtifactPath}'.";
            return true;
        }

        StatusMessage = string.Join(
            Environment.NewLine,
            result.Diagnostics.Select(diagnostic => diagnostic.ToString()));
        return false;
    }

}
