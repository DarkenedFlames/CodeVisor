using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SyntaxFactory = Microsoft.CodeAnalysis.CSharp.SyntaxFactory;
using SyntaxFacts = Microsoft.CodeAnalysis.CSharp.SyntaxFacts;
using SyntaxNode = Microsoft.CodeAnalysis.SyntaxNode;

namespace CodeVisor.Desktop.ViewModels;

public partial class PortViewModel : ObservableObject
{
    public NodePort Model { get; }
    public NodeViewModel Owner { get; }

    [ObservableProperty] private Point _anchor;
    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private string? _errorMessage;

    public string Name => Model.Name;
    public string DisplayName => $"{Owner.Title}.{Name}";
    public bool IsExecution => Model.IsExec();
    public bool IsInput => Model.IsInput();

    public PortViewModel(NodePort model, NodeViewModel owner)
    {
        Model = model;
        Owner = owner;
    }
}

public partial class NodeViewModel : ObservableObject
{
    private readonly Action<NodeViewModel, string> _literalValueChanged;
    private readonly Action<NodeViewModel, string> _settingValueChanged;
    private readonly Action<NodeViewModel> _addCollectionItem;
    private readonly Action<NodeViewModel> _removeCollectionItem;

    public GraphNode Model { get; }
    public IRelayCommand<NodeViewModel?> DeleteCommand { get; }

    [ObservableProperty] private Point _location;
    [ObservableProperty] private string? _diagnosticMessage;
    [ObservableProperty] private bool _hasError;
    [ObservableProperty] private bool _hasWarning;
    [ObservableProperty] private string _literalValue = string.Empty;
    [ObservableProperty] private string _settingValue = string.Empty;

    public ObservableCollection<PortViewModel> Inputs { get; }
    public ObservableCollection<PortViewModel> Outputs { get; }

    public string Title => Model.Payload.Title;
    public bool CanDelete => Model.Payload.CanDelete;
    public bool IsLiteral => Model.Payload.LiteralType is not null;
    public bool HasSettingEditor => Model.Payload.SettingLabel is not null;
    public bool IsCollection => Model.Payload.IsCollection;
    public int CollectionItemCount => Model.Payload.CollectionItemCount;
    public string SettingLabel => Model.Payload.SettingLabel ?? string.Empty;
    public bool HasDiagnostic => HasError || HasWarning;

    public NodeViewModel(
        GraphNode model,
        IRelayCommand<NodeViewModel?> deleteCommand,
        Action<NodeViewModel, string> literalValueChanged,
        Action<NodeViewModel, string> settingValueChanged,
        Action<NodeViewModel> addCollectionItem,
        Action<NodeViewModel> removeCollectionItem)
    {
        Model = model;
        DeleteCommand = deleteCommand;
        _literalValueChanged = literalValueChanged;
        _settingValueChanged = settingValueChanged;
        _addCollectionItem = addCollectionItem;
        _removeCollectionItem = removeCollectionItem;
        _location = new Point(model.X, model.Y);
        _literalValue = model.Payload.LiteralType is not null
            ? GetLiteralEditorValue(model.Payload)
            : string.Empty;
        _settingValue = model.Payload.SettingValue;

        Inputs = new ObservableCollection<PortViewModel>(
            model.Ports.Where(p => p.IsInput()).Select(p => new PortViewModel(p, this)));

        Outputs = new ObservableCollection<PortViewModel>(
            model.Ports.Where(p => p.IsOutput()).Select(p => new PortViewModel(p, this)));
    }

    partial void OnLiteralValueChanged(string value)
        => _literalValueChanged(this, value);

    partial void OnSettingValueChanged(string value)
        => _settingValueChanged(this, value);

    partial void OnHasErrorChanged(bool value)
        => OnPropertyChanged(nameof(HasDiagnostic));

    partial void OnHasWarningChanged(bool value)
        => OnPropertyChanged(nameof(HasDiagnostic));

    [RelayCommand(CanExecute = nameof(CanAddCollectionItem))]
    private void AddCollectionItem()
        => _addCollectionItem(this);

    [RelayCommand(CanExecute = nameof(CanRemoveCollectionItem))]
    private void RemoveCollectionItem()
        => _removeCollectionItem(this);

    private bool CanAddCollectionItem() => IsCollection;
    private bool CanRemoveCollectionItem() => IsCollection && CollectionItemCount > 0;

    public void NotifyPayloadChanged()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(IsLiteral));
        OnPropertyChanged(nameof(HasSettingEditor));
        OnPropertyChanged(nameof(IsCollection));
        OnPropertyChanged(nameof(CollectionItemCount));
        OnPropertyChanged(nameof(SettingLabel));
    }

    private static string GetLiteralEditorValue(INodePayload payload)
    {
        if (payload.LiteralType == TypeRef.String &&
            SyntaxFactory.ParseExpression(payload.LiteralRawValue) is LiteralExpressionSyntax stringLiteral)
        {
            return stringLiteral.Token.ValueText;
        }

        return payload.LiteralType == TypeRef.Float
            ? payload.LiteralRawValue.TrimEnd('f', 'F')
            : payload.LiteralRawValue;
    }

    // Sync canvas drag position back to your serializable model
    partial void OnLocationChanged(Point value)
    {
        Model.X = (float)value.X;
        Model.Y = (float)value.Y;
    }
}

public record EdgeViewModel(Guid EdgeId, PortViewModel Source, PortViewModel Target)
{
    public string DisplayName => $"{Source.DisplayName} -> {Target.DisplayName}";
}

internal static class TypeNameValidation
{
    public static bool IsValidValueTypeName(string typeName)
        => !string.IsNullOrWhiteSpace(typeName) &&
           typeName != "void" &&
           !SyntaxFactory.ParseTypeName(typeName).ContainsDiagnostics;
}

public partial class MethodCanvasViewModel : ObservableObject
{
    private readonly TypeDefinition _ownerType;
    private readonly MethodGraph _graph;
    private readonly IList<TypeDefinition> _projectTypes;
    public ObservableCollection<NodeViewModel> Nodes { get; } = [];
    public ObservableCollection<EdgeViewModel> Edges { get; } = [];
    public ObservableCollection<GraphDiagnostic> Diagnostics { get; } = [];
    public object PendingConnection { get; } = new();
    public Point NodeCreationLocation { get; private set; } = new(400, 200);

    [ObservableProperty] private string _generatedCSharpPreview = string.Empty;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _selectedNodeTypeName = "int";
    [ObservableProperty] private string _diagnosticSummary = "No diagnostics";

    public MethodCanvasViewModel(
        TypeDefinition ownerType,
        MethodGraph graph,
        IList<TypeDefinition> projectTypes)
    {
        _ownerType = ownerType;
        _graph = graph;
        _projectTypes = projectTypes;
        RebuildFromModel();
        RunValidationPipeline();
    }

    public void RebuildFromModel()
    {
        Nodes.Clear();
        Edges.Clear();

        foreach (GraphNode node in _graph.Nodes)
            Nodes.Add(new NodeViewModel(
                node,
                DeleteNodeCommand,
                UpdateLiteralValue,
                UpdateNodeSetting,
                AddCollectionItem,
                RemoveCollectionItem));

        var portLookup = Nodes
            .SelectMany(n => n.Inputs.Concat(n.Outputs))
            .ToDictionary(p => p.Model.Id);

        foreach (GraphEdge edge in _graph.Edges)
        {
            if (portLookup.TryGetValue(edge.SourcePortId, out var src) &&
                portLookup.TryGetValue(edge.TargetPortId, out var dst))
            {
                Edges.Add(new EdgeViewModel(edge.Id, src, dst));
                src.IsConnected = dst.IsConnected = true;
            }
        }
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

        if (_graph.TryConnect(source.Model.Id, target.Model.Id, out _))
        {
            RebuildFromModel();
            RunValidationPipeline();
            StatusMessage = "Connection created.";
        }
        else
        {
            StatusMessage = "Those ports cannot be connected.";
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

        _graph.DeleteNode(nodeVm.Model.Id);
        RebuildFromModel();
        RunValidationPipeline();
        StatusMessage = "Node deleted.";
    }

    [RelayCommand]
    private void DeleteConnection(EdgeViewModel? edge)
    {
        if (edge is null || !_graph.DeleteEdge(edge.EdgeId))
            return;

        RebuildFromModel();
        RunValidationPipeline();
        StatusMessage = "Connection deleted.";
    }

    [RelayCommand]
    private void ArrangeNodes()
    {
        _graph.ApplySpineLayout();
        RebuildFromModel();
        RunValidationPipeline();
        StatusMessage = "Nodes arranged.";
    }

    [RelayCommand]
    private void AddReturnNode()
        => AddNode(NodeFactory.CreateReturn(_graph.ReturnType != TypeRef.Void));

    [RelayCommand]
    private void AddIfNode()
        => AddNode(NodeFactory.CreateIfBranch());

    [RelayCommand]
    private void AddWhileNode()
        => AddNode(NodeFactory.CreateWhileLoop());

    [RelayCommand]
    private void AddForEachNode()
    {
        if (TryGetSelectedNodeType(out TypeRef type))
            AddNode(NodeFactory.CreateForEachLoop(type, GetUniqueVariableName()));
    }

    [RelayCommand]
    private void AddIntLiteralNode()
        => AddNode(NodeFactory.CreateLiteral(TypeRef.Int, "0"));

    [RelayCommand]
    private void AddFloatLiteralNode()
        => AddNode(NodeFactory.CreateLiteral(TypeRef.Float, "0f"));

    [RelayCommand]
    private void AddBoolLiteralNode()
        => AddNode(NodeFactory.CreateLiteral(TypeRef.Bool, "false"));

    [RelayCommand]
    private void AddStringLiteralNode()
        => AddNode(NodeFactory.CreateLiteral(TypeRef.String, "\"\""));

    [RelayCommand]
    private void AddVariableNode(string? typeName)
    {
        if (TryGetSelectedNodeType(out TypeRef type, typeName))
            AddNode(NodeFactory.CreateDeclareVariable(type, GetUniqueVariableName()));
    }

    [RelayCommand]
    private void AddListNode(string? elementTypeName)
    {
        if (TryGetSelectedNodeType(out TypeRef elementType, elementTypeName))
            AddNode(NodeFactory.CreateListLiteral(elementType));
    }

    [RelayCommand]
    private void AddGetVariableNode()
        => AddNode(NodeFactory.CreateGetVariable(GetExistingVariableName()));

    [RelayCommand]
    private void AddSetVariableNode()
        => AddNode(NodeFactory.CreateSetVariable(GetExistingVariableName()));

    [RelayCommand]
    private void AddBinaryOperator(string? operatorName)
    {
        if (!Enum.TryParse(operatorName, out BinaryOperatorKind op))
        {
            StatusMessage = $"Unknown binary operator '{operatorName}'.";
            return;
        }

        AddNode(NodeFactory.CreateBinaryOperator(op));
    }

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
        AddNode(NodeFactory.CreateConstructObject(targetTypeRef, argumentCount));
    }

    [RelayCommand]
    private void AddInvokeMethodNode()
    {
        MethodGraph? method = _graph.IsConstructor
            ? _ownerType.Methods.FirstOrDefault(candidate => !candidate.IsConstructor)
            : _graph;
        string methodName = method?.Name ?? "ToString";
        int argumentCount = method?.Parameters.Count ?? 0;
        AddNode(NodeFactory.CreateInvokeMethod(methodName, argCount: argumentCount));
    }

    [RelayCommand]
    private void AddMemberAccessNode()
    {
        string memberName = _ownerType.Members.FirstOrDefault()?.Name ?? "Member";
        AddNode(NodeFactory.CreateMemberAccess(memberName));
    }

    [RelayCommand]
    private void AddSetMemberNode()
    {
        string memberName = _ownerType.Members.FirstOrDefault()?.Name ?? "Member";
        AddNode(NodeFactory.CreateSetMember(memberName));
    }

    private bool TryGetSelectedNodeType(out TypeRef type, string? requestedTypeName = null)
    {
        string name = (requestedTypeName ?? SelectedNodeTypeName).Trim();
        if (string.IsNullOrWhiteSpace(name) || name == "void" ||
            SyntaxFactory.ParseTypeName(name).ContainsDiagnostics)
        {
            StatusMessage = $"'{name}' is not a valid value type.";
            type = default;
            return false;
        }

        type = new TypeRef(name);
        return true;
    }

    private void AddCollectionItem(NodeViewModel node)
    {
        INodePayload payload = node.Model.Payload;
        if (!payload.IsCollection)
            return;

        node.Model.Ports.Add(NodePort.FromKey(
            payload.CollectionItemPort(payload.CollectionItemCount),
            isRequired: true));
        node.Model.Payload = payload.WithCollectionItemCount(payload.CollectionItemCount + 1);
        RebuildFromModel();
        RunValidationPipeline();
        StatusMessage = "List item input added.";
    }

    private void RemoveCollectionItem(NodeViewModel node)
    {
        INodePayload payload = node.Model.Payload;
        if (!payload.IsCollection || payload.CollectionItemCount == 0)
            return;

        PortKey itemKey = payload.CollectionItemPort(payload.CollectionItemCount - 1);
        if (!node.Model.TryGetPort(itemKey, out NodePort? itemPort))
        {
            StatusMessage = $"List item input '{itemKey.Name}' could not be found.";
            return;
        }

        _graph.DisconnectPort(itemPort.Id);
        node.Model.Ports.Remove(itemPort);

        node.Model.Payload = payload.WithCollectionItemCount(payload.CollectionItemCount - 1);
        RebuildFromModel();
        RunValidationPipeline();
        StatusMessage = "Last list item input removed.";
    }

    [RelayCommand]
    private void AddRawStatementNode()
        => AddNode(NodeFactory.CreateRawFallback("// TODO", isStatement: true));

    [RelayCommand]
    private void AddRawExpressionNode()
        => AddNode(NodeFactory.CreateRawFallback("default", isStatement: false));

    public void SetNodeCreationLocation(Point location)
        => NodeCreationLocation = location;

    public void AddNode(GraphNode newNode)
    {
        newNode.X = (float)NodeCreationLocation.X;
        newNode.Y = (float)NodeCreationLocation.Y;

        GraphNode? previousNode = FindLastNodeOnExecutionChain();
        _graph.AddNode(newNode);

        NodePort? newExecInput = newNode.Ports.FirstOrDefault(port => port.IsExec() && port.IsInput());
        if (previousNode?.Payload.ContinuationExecOut is { } outputKey &&
            previousNode.TryGetPort(outputKey, out var previousExecOutput) &&
            newExecInput is not null)
        {
            _graph.TryConnect(previousExecOutput.Id, newExecInput.Id, out _);
        }

        RebuildFromModel();
        RunValidationPipeline();
        StatusMessage = $"{newNode.Payload.Title} node added.";
    }

    private GraphNode? FindLastNodeOnExecutionChain()
    {
        if (!_graph.TryGetNode<EntryPayload>(out var current) || current is null)
            return null;

        HashSet<Guid> visited = [current.Id];
        while (current.Payload.ContinuationExecOut is { } outputKey &&
               _graph.TryGetTargetNode(current, outputKey, out var next) &&
               visited.Add(next.Id))
        {
            current = next;
        }

        return current;
    }

    private string GetUniqueVariableName()
    {
        HashSet<string> existingNames = Nodes
            .Select(node => node.Model.Payload)
            .Select(payload => payload.DeclaredVariableName)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);

        string name = "value";
        int suffix = 2;
        while (existingNames.Contains(name))
            name = $"value{suffix++}";

        return name;
    }

    private string GetExistingVariableName()
        => Nodes.Select(node => node.Model.Payload)
            .Select(payload => payload.DeclaredVariableName)
            .OfType<string>()
            .FirstOrDefault() ?? "value";

    private void UpdateLiteralValue(NodeViewModel node, string value)
    {
        INodePayload payload = node.Model.Payload;
        if (payload.LiteralType is not TypeRef type)
        {
            StatusMessage = "The selected node is not a literal.";
            return;
        }

        if (!TryFormatLiteral(type, value, out string rawLiteral))
        {
            StatusMessage = $"'{value}' is not a valid {type} literal.";
            return;
        }

        node.Model.Payload = payload.WithLiteralRawValue(rawLiteral);
        node.NotifyPayloadChanged();
        RunValidationPipeline();
        StatusMessage = $"{type} literal set to {rawLiteral}.";
    }

    private void UpdateNodeSetting(NodeViewModel node, string value)
    {
        INodePayload payload = node.Model.Payload;
        string setting = payload.SettingKind == NodeSettingKind.CSharpStatement ||
                         payload.SettingKind == NodeSettingKind.CSharpExpression
            ? value
            : value.Trim();
        bool isValid = payload.SettingKind switch
        {
            NodeSettingKind.Identifier => SyntaxFacts.IsValidIdentifier(setting),
            NodeSettingKind.TypeName => TypeNameValidation.IsValidValueTypeName(setting),
            NodeSettingKind.CSharpStatement => IsValidCode(isStatement: true, setting),
            NodeSettingKind.CSharpExpression => IsValidCode(isStatement: false, setting),
            _ => false
        };

        if (!isValid)
        {
            StatusMessage = $"'{value}' is not valid for this node's {node.SettingLabel.ToLowerInvariant()}.";
            return;
        }

        node.Model.Payload = payload.WithSettingValue(setting);
        node.NotifyPayloadChanged();
        RunValidationPipeline();
        StatusMessage = $"{node.SettingLabel} updated.";
    }

    private static bool IsValidCode(bool isStatement, string code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return false;

        SyntaxNode syntax = isStatement
            ? SyntaxFactory.ParseStatement(code)
            : SyntaxFactory.ParseExpression(code);
        return !syntax.IsMissing && !syntax.ContainsDiagnostics;
    }

    private static bool TryFormatLiteral(TypeRef type, string value, out string rawLiteral)
    {
        rawLiteral = string.Empty;
        if (type == TypeRef.Int)
        {
            if (!int.TryParse(value, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out int intValue))
                return false;

            rawLiteral = intValue.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }

        if (type == TypeRef.Float)
        {
            if (!float.TryParse(value, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float floatValue) ||
                !float.IsFinite(floatValue))
                return false;

            rawLiteral = floatValue.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "f";
            return true;
        }

        if (type == TypeRef.Bool)
        {
            if (!bool.TryParse(value, out bool boolValue))
                return false;

            rawLiteral = boolValue ? "true" : "false";
            return true;
        }

        if (type == TypeRef.String)
        {
            rawLiteral = SymbolDisplay.FormatLiteral(value, quote: true);
            return true;
        }

        ExpressionSyntax expression = SyntaxFactory.ParseExpression(value);
        if (expression.IsMissing || expression.ContainsDiagnostics)
            return false;

        rawLiteral = value;
        return true;
    }

    public void RunValidationPipeline()
    {
        foreach (var node in Nodes)
        {
            node.HasError = false;
            node.HasWarning = false;
            node.DiagnosticMessage = null;
            foreach (var port in node.Inputs.Concat(node.Outputs))
                port.ErrorMessage = null;
        }

        List<GraphDiagnostic> diagnostics = StructuralValidator.Validate(_graph);

        if (diagnostics.All(diagnostic => diagnostic.Code != "GRAPH002"))
        {
            GeneratedCodeResult generated = _ownerType.Generate();
            GeneratedCSharpPreview = generated.SourceCode;
            diagnostics.AddRange(RoslynSemanticValidator.Validate([(generated.SourceCode, generated.NodeSpans)]));
        }
        else
        {
            GeneratedCSharpPreview = string.Empty;
        }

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
    private readonly ScriptProject _project;

    public ObservableCollection<TypeDefinition> Types { get; }
    public ObservableCollection<MemberDefinition> Members { get; } = [];
    public ObservableCollection<MethodGraph> Methods { get; } = [];
    public ObservableCollection<ParameterDefinition> Parameters { get; } = [];
    public ObservableCollection<string> ValueTypeNames { get; } = ["int", "float", "bool", "string"];
    public ObservableCollection<string> CollectionElementTypeNames { get; } = ["int", "float", "bool", "string"];
    public ObservableCollection<string> MethodReturnTypeNames { get; } = ["void", "int", "float", "bool", "string"];
    public IReadOnlyList<string> AccessModifierNames { get; } = Enum.GetNames<AccessModifier>();
    public IReadOnlyList<string> MemberKindNames { get; } = Enum.GetNames<MemberKind>();

    [ObservableProperty] private string _projectName = string.Empty;
    [ObservableProperty] private TypeDefinition? _selectedType;
    [ObservableProperty] private MethodCanvasViewModel? _canvas;
    [ObservableProperty] private MemberDefinition? _selectedMember;
    [ObservableProperty] private MethodGraph? _selectedMethod;
    [ObservableProperty] private ParameterDefinition? _selectedParameter;
    [ObservableProperty] private string _selectedTypeName = string.Empty;
    [ObservableProperty] private string _selectedTypeNamespace = string.Empty;
    [ObservableProperty] private string _selectedTypeBaseName = string.Empty;
    [ObservableProperty] private string _selectedMemberName = string.Empty;
    [ObservableProperty] private string _selectedMemberTypeName = "int";
    [ObservableProperty] private string _selectedMemberKind = nameof(MemberKind.Field);
    [ObservableProperty] private string _selectedMemberAccess = nameof(AccessModifier.Public);
    [ObservableProperty] private string _selectedMemberInitializer = string.Empty;
    [ObservableProperty] private string _selectedMethodName = string.Empty;
    [ObservableProperty] private string _selectedMethodReturnTypeName = "void";
    [ObservableProperty] private string _selectedMethodAccess = nameof(AccessModifier.Public);
    [ObservableProperty] private bool _selectedMethodIsConstructor;
    [ObservableProperty] private string _selectedParameterName = string.Empty;
    [ObservableProperty] private string _selectedParameterTypeName = "int";
    [ObservableProperty] private string _statusMessage = string.Empty;

    public ProjectViewModel(ScriptProject project)
    {
        _project = project;
        _projectName = project.Name;
        Types = new ObservableCollection<TypeDefinition>(project.Types);
        RefreshTypeNames();

        if (Types.Count == 0)
            CreateType();
        else
            SelectedType = Types[0];
    }

    partial void OnProjectNameChanged(string value)
        => _project.Name = value;

    partial void OnSelectedTypeChanged(TypeDefinition? value)
    {
        Members.Clear();
        Methods.Clear();
        SelectedMember = null;
        SelectedMethod = null;

        if (value is null)
        {
            Canvas = null;
            SelectedTypeName = string.Empty;
            SelectedTypeNamespace = string.Empty;
            SelectedTypeBaseName = string.Empty;
            return;
        }

        if (value.Methods.Count == 0)
            value.Methods.Add(GraphFactory.CreateMethodGraph("Execute", TypeRef.Void));

        SelectedTypeName = value.Name;
        SelectedTypeNamespace = value.Namespace;
        SelectedTypeBaseName = value.BaseType?.Name ?? string.Empty;

        foreach (MemberDefinition member in value.Members)
            Members.Add(member);
        foreach (MethodGraph method in value.Methods)
            Methods.Add(method);

        SelectedMember = Members.FirstOrDefault();
        SelectedMethod = Methods.FirstOrDefault();
        RefreshTypeNames();
    }

    partial void OnSelectedMemberChanged(MemberDefinition? value)
    {
        SelectedMemberName = value?.Name ?? string.Empty;
        SelectedMemberTypeName = value?.Type.Name ?? "int";
        SelectedMemberKind = value?.Kind.ToString() ?? nameof(MemberKind.Field);
        SelectedMemberAccess = value?.Access.ToString() ?? nameof(AccessModifier.Public);
        SelectedMemberInitializer = value?.InitializerExpression ?? string.Empty;
    }

    partial void OnSelectedMethodChanged(MethodGraph? value)
    {
        Parameters.Clear();
        SelectedParameter = null;
        SelectedMethodName = value?.Name ?? string.Empty;
        SelectedMethodReturnTypeName = value?.ReturnType.Name ?? "void";
        SelectedMethodAccess = value?.Access.ToString() ?? nameof(AccessModifier.Public);
        SelectedMethodIsConstructor = value?.IsConstructor ?? false;

        if (value is null || SelectedType is null)
        {
            Canvas = null;
            return;
        }

        foreach (ParameterDefinition parameter in value.Parameters)
            Parameters.Add(parameter);

        SelectedParameter = Parameters.FirstOrDefault();
        Canvas = new MethodCanvasViewModel(SelectedType, value, Types);
    }

    partial void OnSelectedParameterChanged(ParameterDefinition? value)
    {
        SelectedParameterName = value?.Name ?? string.Empty;
        SelectedParameterTypeName = value?.Type.Name ?? "int";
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
        type.Methods.Add(GraphFactory.CreateMethodGraph("Execute", TypeRef.Void));
        _project.Types.Add(type);
        Types.Add(type);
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
        MethodGraph? selectedMethod = SelectedMethod;
        ParameterDefinition? selectedParameter = SelectedParameter;
        string name = SelectedTypeName.Trim();
        string namespaceName = SelectedTypeNamespace.Trim();
        string baseName = SelectedTypeBaseName.Trim();
        if (!SyntaxFacts.IsValidIdentifier(name))
        {
            StatusMessage = $"'{name}' is not a valid C# class name.";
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

        string oldName = type.Name;
        type.Name = name;
        type.Namespace = namespaceName;
        type.BaseType = string.IsNullOrEmpty(baseName) ? null : new TypeRef(baseName);
        if (oldName != name)
            RenameTypeReferences(oldName, name);

        int index = Types.IndexOf(type);
        if (index >= 0)
        {
            SelectedType = null;
            Types[index] = type;
            SelectedType = type;
            if (selectedMember is not null && Members.Contains(selectedMember))
                SelectedMember = selectedMember;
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
        StatusMessage = "Class definition updated.";
    }

    [RelayCommand]
    private void AddField()
        => AddMember(MemberKind.Field);

    [RelayCommand]
    private void AddProperty()
        => AddMember(MemberKind.AutoProperty);

    private void AddMember(MemberKind kind)
    {
        if (SelectedType is null)
        {
            StatusMessage = "Select a class before adding a member.";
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

        MemberDefinition member = new() { Name = name, Kind = kind };
        SelectedType.Members.Add(member);
        Members.Add(member);
        SelectedMember = member;
        Canvas?.RunValidationPipeline();
    }

    [RelayCommand]
    private void DeleteMember()
    {
        if (SelectedType is null || SelectedMember is null)
            return;

        SelectedType.Members.Remove(SelectedMember);
        Members.Remove(SelectedMember);
        SelectedMember = Members.FirstOrDefault();
        Canvas?.RunValidationPipeline();
        StatusMessage = "Member removed.";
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
            !Enum.TryParse(SelectedMemberKind, out MemberKind kind) ||
            !Enum.TryParse(SelectedMemberAccess, out AccessModifier access))
        {
            StatusMessage = "Enter a valid member name, type, kind, and access modifier.";
            return;
        }

        MemberDefinition member = SelectedMember;
        member.Name = SelectedMemberName.Trim();
        member.Type = new TypeRef(SelectedMemberTypeName);
        member.Kind = kind;
        member.Access = access;
        member.InitializerExpression = string.IsNullOrWhiteSpace(SelectedMemberInitializer)
            ? null
            : SelectedMemberInitializer.Trim();
        SelectedMember = null;
        RefreshCollectionItem(Members, member);
        SelectedMember = member;
        Canvas?.RunValidationPipeline();
        StatusMessage = "Member definition updated.";
    }

    [RelayCommand]
    private void AddMethod()
    {
        if (SelectedType is null)
        {
            StatusMessage = "Select a class before adding a method.";
            return;
        }

        string baseName = "NewMethod";
        string name = baseName;
        int suffix = 2;
        while (SelectedType.Methods.Any(method => !method.IsConstructor && method.Name == name))
            name = $"{baseName}{suffix++}";

        MethodGraph method = GraphFactory.CreateMethodGraph(name, TypeRef.Void);
        SelectedType.Methods.Add(method);
        Methods.Add(method);
        SelectedMethod = method;
        StatusMessage = "Method added.";
    }

    [RelayCommand]
    private void AddConstructor()
    {
        if (SelectedType is null)
        {
            StatusMessage = "Select a class before adding a constructor.";
            return;
        }

        MethodGraph constructor = GraphFactory.CreateMethodGraph(
            SelectedType.Name,
            TypeRef.Void,
            isConstructor: true);
        SelectedType.Methods.Add(constructor);
        Methods.Add(constructor);
        SelectedMethod = constructor;
        StatusMessage = "Constructor added.";
    }

    [RelayCommand]
    private void DeleteMethod()
    {
        if (SelectedType is null || SelectedMethod is null)
            return;
        if (SelectedType.Methods.Count <= 1)
        {
            StatusMessage = "A class must retain at least one method or constructor.";
            return;
        }

        SelectedType.Methods.Remove(SelectedMethod);
        Methods.Remove(SelectedMethod);
        SelectedMethod = Methods.FirstOrDefault();
        StatusMessage = "Method removed.";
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
            !Enum.TryParse(SelectedMethodAccess, out AccessModifier access) ||
            (SelectedMethodIsConstructor && SelectedMethodReturnTypeName != "void"))
        {
            StatusMessage = "Enter a valid method name, return type, and access modifier. Constructors must return void.";
            return;
        }

        TypeRef previousReturnType = method.ReturnType;
        method.Name = SelectedMethodIsConstructor ? SelectedType.Name : name;
        method.ReturnType = new TypeRef(SelectedMethodReturnTypeName);
        method.Access = access;
        method.IsConstructor = SelectedMethodIsConstructor;
        if (previousReturnType != method.ReturnType)
            SynchronizeReturnNodes(method);
        SelectedMethod = null;
        RefreshCollectionItem(Methods, method);
        SelectedMethod = method;
        if (selectedParameter is not null && Parameters.Contains(selectedParameter))
            SelectedParameter = selectedParameter;
        Canvas?.RunValidationPipeline();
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
        SelectedMethod.Parameters.Add(parameter);
        Parameters.Add(parameter);
        SelectedParameter = parameter;
        Canvas?.RunValidationPipeline();
    }

    [RelayCommand]
    private void DeleteParameter()
    {
        if (SelectedMethod is null || SelectedParameter is null)
            return;

        SelectedMethod.Parameters.Remove(SelectedParameter);
        Parameters.Remove(SelectedParameter);
        SelectedParameter = Parameters.FirstOrDefault();
        Canvas?.RunValidationPipeline();
        StatusMessage = "Parameter removed.";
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
        parameter.Name = SelectedParameterName.Trim();
        parameter.Type = new TypeRef(SelectedParameterTypeName);
        SelectedParameter = null;
        RefreshCollectionItem(Parameters, parameter);
        SelectedParameter = parameter;
        Canvas?.RunValidationPipeline();
        StatusMessage = "Parameter updated.";
    }

    private void RefreshTypeNames()
    {
        string selectedNodeType = Canvas?.SelectedNodeTypeName ?? "int";
        HashSet<string> elementTypes = new(StringComparer.Ordinal)
        {
            "bool", "byte", "char", "decimal", "double", "float", "int", "long",
            "object", "sbyte", "short", "string", "uint", "ulong", "ushort"
        };
        foreach (string importedType in RoslynSemanticValidator.GetImportedTypeNames())
            elementTypes.Add(importedType);

        string currentNamespace = SelectedType?.Namespace ?? "Generated";
        foreach (TypeDefinition type in Types)
        {
            string typeName = type.Namespace == currentNamespace
                ? type.Name
                : $"{type.Namespace}.{type.Name}";
            elementTypes.Add(typeName);
            foreach (MemberDefinition member in type.Members)
                elementTypes.Add(member.Type.Name);
            if (type.BaseType is { } baseType)
                elementTypes.Add(baseType.Name);

            foreach (MethodGraph method in type.Methods)
            {
                if (method.ReturnType != TypeRef.Void)
                    elementTypes.Add(method.ReturnType.Name);
                foreach (ParameterDefinition parameter in method.Parameters)
                    elementTypes.Add(parameter.Type.Name);
                foreach (GraphNode node in method.Nodes)
                    foreach (TypeRef referencedType in node.Payload.ReferencedTypes)
                        elementTypes.Add(referencedType.Name);
            }
        }

        string[] elementTypeNames = elementTypes
            .Where(TypeNameValidation.IsValidValueTypeName)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        CollectionElementTypeNames.Clear();
        foreach (string typeName in elementTypeNames)
            CollectionElementTypeNames.Add(typeName);

        HashSet<string> availableTypes = new(elementTypeNames, StringComparer.Ordinal);
        foreach (string genericTypeName in RoslynSemanticValidator.GetGenericTypeNames(elementTypeNames))
            availableTypes.Add(genericTypeName);

        ValueTypeNames.Clear();
        foreach (string typeName in availableTypes.OrderBy(name => name, StringComparer.Ordinal))
            ValueTypeNames.Add(typeName);

        MethodReturnTypeNames.Clear();
        MethodReturnTypeNames.Add("void");
        foreach (string typeName in ValueTypeNames)
            MethodReturnTypeNames.Add(typeName);

        if (!ValueTypeNames.Contains(selectedNodeType, StringComparer.Ordinal))
            selectedNodeType = "int";
        if (Canvas is not null)
            Canvas.SelectedNodeTypeName = selectedNodeType;
    }

    private void RenameTypeReferences(string oldName, string newName)
    {
        TypeRef oldType = new(oldName);
        TypeRef newType = new(newName);
        foreach (TypeDefinition type in _project.Types)
        {
            if (type.BaseType == oldType)
                type.BaseType = newType;
            foreach (MemberDefinition member in type.Members)
                if (member.Type == oldType)
                    member.Type = newType;

            foreach (MethodGraph method in type.Methods)
            {
                if (method.IsConstructor)
                    method.Name = newName;
                if (method.ReturnType == oldType)
                    method.ReturnType = newType;
                foreach (ParameterDefinition parameter in method.Parameters)
                    if (parameter.Type == oldType)
                        parameter.Type = newType;

                foreach (GraphNode node in method.Nodes)
                    node.Payload = node.Payload.ReplaceTypeReference(oldType, newType);
            }
        }
    }

    private static void SynchronizeReturnNodes(MethodGraph method)
    {
        bool hasReturnValue = method.ReturnType != TypeRef.Void;
        foreach (GraphNode node in method.Nodes.Where(node => node.Payload is ReturnPayload))
        {
            if (hasReturnValue)
            {
                if (!node.Ports.Any(port => port.Matches(ReturnPayload.Value)))
                    node.Ports.Add(NodePort.FromKey(ReturnPayload.Value, isRequired: true));
            }
            else if (node.TryGetPort(ReturnPayload.Value, out NodePort? valuePort))
            {
                method.DisconnectPort(valuePort.Id);
                node.Ports.Remove(valuePort);
            }

            node.Payload = new ReturnPayload(hasReturnValue);
        }
    }

    private void RefreshCollectionItem<T>(ObservableCollection<T> collection, T item)
    {
        int index = collection.IndexOf(item);
        if (index >= 0)
            collection[index] = item;
    }

}
