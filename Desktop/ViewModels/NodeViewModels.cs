using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeVisor.Desktop.ViewModels;

public enum PortShape
{
    Triangle,
    Circle,
    CollectionGrid
}

public static class NodeVisualPalette
{
    private static readonly HashSet<string> NumericTypeNames = new(StringComparer.Ordinal)
    {
        "byte", "sbyte", "short", "ushort", "int", "uint", "long", "ulong",
        "nint", "nuint", "float", "double", "decimal", "char"
    };
    private static readonly Lazy<Geometry> ExecutionGeometryValue =
        new(() => Geometry.Parse("M 0,0 L 12,6 L 0,12 Z"));
    private static readonly Lazy<Geometry> DataGeometryValue =
        new(() => Geometry.Parse("M 6,0 C 2.686,0 0,2.686 0,6 C 0,9.314 2.686,12 6,12 C 9.314,12 12,9.314 12,6 C 12,2.686 9.314,0 6,0 Z"));
    private static readonly Lazy<Geometry> CollectionGeometryValue =
        new(() => Geometry.Parse("M 0,0 H 3 V 3 H 0 Z M 4.5,0 H 7.5 V 3 H 4.5 Z M 9,0 H 12 V 3 H 9 Z M 0,4.5 H 3 V 7.5 H 0 Z M 4.5,4.5 H 7.5 V 7.5 H 4.5 Z M 9,4.5 H 12 V 7.5 H 9 Z M 0,9 H 3 V 12 H 0 Z M 4.5,9 H 7.5 V 12 H 4.5 Z M 9,9 H 12 V 12 H 9 Z"));

    public static IBrush ExecutionPort { get; } = CreateBrush("#1683D8");
    public static IBrush BooleanPort { get; } = CreateBrush("#E05252");
    public static IBrush StringPort { get; } = CreateBrush("#35A86B");
    public static IBrush NumericPort { get; } = CreateBrush("#E58A2B");
    public static IBrush ObjectPort { get; } = CreateBrush("#D34FB2");
    public static IBrush UnknownPort { get; } = CreateBrush("#AAB4C0");

    public static IBrush ControlFlowHeader { get; } = CreateBrush("#0C5A83");
    public static IBrush DataHeader { get; } = CreateBrush("#735018");
    public static IBrush OperatorHeader { get; } = CreateBrush("#59417F");
    public static IBrush MemberHeader { get; } = CreateBrush("#80334E");
    public static IBrush AdvancedHeader { get; } = CreateBrush("#414B59");

    public static Geometry ExecutionGeometry => ExecutionGeometryValue.Value;
    public static Geometry DataGeometry => DataGeometryValue.Value;
    public static Geometry CollectionGeometry => CollectionGeometryValue.Value;

    public static IBrush GetPortBrush(bool isExecution, TypeRef? type)
    {
        if (isExecution)
            return ExecutionPort;
        if (type is not { } resolvedType)
            return UnknownPort;

        string name = resolvedType.Name.TrimEnd('?');
        return name switch
        {
            "bool" or "System.Boolean" => BooleanPort,
            "string" or "System.String" => StringPort,
            _ when NumericTypeNames.Contains(name) => NumericPort,
            _ => ObjectPort
        };
    }

    public static IBrush GetHeaderBrush(INodePayload payload)
        => payload switch
        {
            EntryPayload or ReturnPayload or IfBranchPayload or WhileLoopPayload or
                ForEachLoopPayload or ForLoopPayload or DoWhileLoopPayload or
                BreakPayload or ContinuePayload or ThrowPayload => ControlFlowHeader,
            DeclareVariablePayload or GetVariablePayload or SetVariablePayload or
                NullLiteralPayload or LiteralPayload or ListLiteralPayload or ArrayLiteralPayload or
                ArrayAccessPayload or CollectionAddPayload or CollectionRemovePayload => DataHeader,
            BinaryOperatorPayload or UnaryOperatorPayload or TernaryPayload or
                NullCoalescingPayload or CastPayload or IsPayload or AsPayload => OperatorHeader,
            ConstructObjectPayload or InvokeMethodPayload or MemberAccessPayload or
                SetMemberPayload or TypeReferencePayload => MemberHeader,
            _ => AdvancedHeader
        };

    public static bool IsCollectionType(TypeRef? type)
    {
        if (type is not { } resolvedType)
            return false;

        string name = resolvedType.Name.TrimEnd('?');
        if (name.EndsWith("[]", StringComparison.Ordinal))
            return true;

        int genericStart = name.IndexOf('<');
        if (genericStart < 0 || !name.EndsWith('>'))
            return false;

        string typeName = name[..genericStart];
        int lastDot = typeName.LastIndexOf('.');
        if (lastDot >= 0)
            typeName = typeName[(lastDot + 1)..];
        return typeName is "List" or "IList" or "IReadOnlyList" or
            "Collection" or "ICollection" or "IReadOnlyCollection" or
            "IEnumerable" or "Dictionary" or "IDictionary" or
            "IReadOnlyDictionary" or "HashSet" or "Queue" or "Stack";
    }

    private static IBrush CreateBrush(string color) => new SolidColorBrush(Color.Parse(color));
}

public partial class PortViewModel : ObservableObject
{
    public NodePort Model { get; }
    public NodeViewModel Owner { get; }

    [ObservableProperty]
    public partial Point Anchor { get; set; }

    [ObservableProperty]
    public partial bool IsConnected { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    public string Name => Model.Name;
    public string DisplayName => $"{Owner.Title}.{Name}";
    public bool IsExecution => Model.IsExecution;
    public bool IsInput => Model.IsInputPort;
    public TypeRef? ResolvedType => Owner.ResolveOutputType();
    public bool IsCollection =>
        !IsExecution &&
        (Owner.Model.Payload switch
        {
            ForEachLoopPayload => Name == ForEachLoopPayload.Collection.Name,
            ArrayAccessPayload => Name == ArrayAccessPayload.Array.Name,
            CollectionAddPayload or CollectionRemovePayload =>
                Name == CollectionAddPayload.Collection.Name,
            ICollectionPayload => Model.IsOutputPort,
            _ => NodeVisualPalette.IsCollectionType(ResolvedType)
        });
    public PortShape Shape => IsExecution
        ? PortShape.Triangle
        : IsCollection
            ? PortShape.CollectionGrid
            : PortShape.Circle;
    public Geometry ConnectorGeometry => Shape switch
    {
        PortShape.Triangle => NodeVisualPalette.ExecutionGeometry,
        PortShape.CollectionGrid => NodeVisualPalette.CollectionGeometry,
        _ => NodeVisualPalette.DataGeometry
    };
    public IBrush PortBrush => NodeVisualPalette.GetPortBrush(IsExecution, ResolvedType);

    public PortViewModel(NodePort model, NodeViewModel owner)
    {
        Model = model;
        Owner = owner;
    }

    public void NotifyVisualStateChanged()
    {
        OnPropertyChanged(nameof(ResolvedType));
        OnPropertyChanged(nameof(IsCollection));
        OnPropertyChanged(nameof(Shape));
        OnPropertyChanged(nameof(ConnectorGeometry));
        OnPropertyChanged(nameof(PortBrush));
    }
}

public partial class NodeViewModel : ObservableObject
{
    private bool _isInitializing;
    private readonly Action<NodeViewModel, string> _literalValueChanged;
    private readonly Func<NodeViewModel, string, bool> _settingValueChanged;
    private readonly Action<NodeViewModel> _addCollectionItem;
    private readonly Action<NodeViewModel> _removeCollectionItem;
    private readonly Action<NodeViewModel, NodeSymbolOption> _symbolSelectionChanged;
    private readonly Func<GraphNode, TypeRef?> _inferOutputType;

    public GraphNode Model { get; }
    public IRelayCommand<NodeViewModel?> DeleteCommand { get; }

    [ObservableProperty]
    public partial Point Location { get; set; }

    [ObservableProperty]
    public partial string? DiagnosticMessage { get; set; }

    [ObservableProperty]
    public partial string GeneratedCode { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasError { get; set; }

    [ObservableProperty]
    public partial bool HasWarning { get; set; }

    [ObservableProperty]
    public partial string LiteralValue { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SettingValue { get; set; } = string.Empty;
    [ObservableProperty]
    public partial bool IsEditingSetting { get; set; }
    [ObservableProperty]
    public partial NodeSymbolOption? SelectedSymbol { get; set; }
    public ObservableCollection<PortViewModel> Inputs { get; }
    public ObservableCollection<PortViewModel> Outputs { get; }
    public ObservableCollection<NodeSymbolOption> SymbolOptions { get; } = [];
    public ObservableCollection<string> TypeOptions { get; } = [];

    public string Title => Model.Payload switch
    {
        DeclareVariablePayload declaration =>
            $"Declare {_inferOutputType(Model) ?? declaration.Type} {declaration.VariableName}",
        ListLiteralPayload list when _inferOutputType(Model) is { } listType =>
            $"{listType} ({list.ItemCount})",
        ArrayLiteralPayload array =>
            _inferOutputType(Model)?.ToString() ?? array.Title,
        CastPayload cast =>
            $"Cast({_inferOutputType(Model) ?? cast.TargetType})",
        _ => Model.Payload.Title
    };
    public IBrush HeaderBrush => NodeVisualPalette.GetHeaderBrush(Model.Payload);
    public bool CanDelete => Model.Payload.CanDelete;
    public bool HasGeneratedCode => !string.IsNullOrEmpty(GeneratedCode);
    public bool IsLiteral => Model.Payload is ILiteralValuePayload;
    public bool HasSettingEditor =>
        Model.Payload is IEditableSettingPayload &&
        Model.Payload is not (InvokeMethodPayload or MemberAccessPayload or SetMemberPayload or TypeReferencePayload);
    public bool HasInlineRenameSetting =>
        Model.Payload is IDeclaredVariablePayload or IReferencedVariablePayload;
    public bool IsSettingEditorVisible =>
        HasSettingEditor && (!HasInlineRenameSetting || IsEditingSetting);
    public bool IsInlineSettingLabelVisible =>
        HasInlineRenameSetting && !IsEditingSetting;
    public bool HasTypeReferenceSelector => Model.Payload is TypeReferencePayload;
    public bool HasSymbolSelector =>
        Model.Payload is InvokeMethodPayload or MemberAccessPayload or SetMemberPayload;
    public bool AcceptsReturn =>
        (Model.Payload as IEditableSettingPayload)?.SettingKind is
            NodeSettingKind.CSharpStatement or NodeSettingKind.CSharpExpression;
    public bool IsCollection => Model.Payload is ICollectionPayload;
    public int CollectionItemCount =>
        (Model.Payload as ICollectionPayload)?.CollectionItemCount ?? 0;
    public string SettingLabel =>
        (Model.Payload as IEditableSettingPayload)?.SettingLabel ?? string.Empty;
    public bool HasDiagnostic => HasError || HasWarning;

    public NodeViewModel(
        GraphNode model,
        IRelayCommand<NodeViewModel?> deleteCommand,
        Action<NodeViewModel, string> literalValueChanged,
        Func<NodeViewModel, string, bool> settingValueChanged,
        Action<NodeViewModel> addCollectionItem,
        Action<NodeViewModel> removeCollectionItem,
        Action<NodeViewModel, NodeSymbolOption> symbolSelectionChanged,
        Func<GraphNode, TypeRef?> inferOutputType,
        Point initialLocation)
    {
        _isInitializing = true;
        Model = model;
        DeleteCommand = deleteCommand;
        _literalValueChanged = literalValueChanged;
        _settingValueChanged = settingValueChanged;
        _addCollectionItem = addCollectionItem;
        _removeCollectionItem = removeCollectionItem;
        _symbolSelectionChanged = symbolSelectionChanged;
        _inferOutputType = inferOutputType;
        Location = initialLocation;
        LiteralValue = model.Payload is ILiteralValuePayload literal
            ? GetLiteralEditorValue(literal)
            : string.Empty;
        SettingValue = (model.Payload as IEditableSettingPayload)?.SettingValue ?? string.Empty;

        Inputs = new ObservableCollection<PortViewModel>(
            model.Ports.Where(p => p.IsInputPort).Select(p => new PortViewModel(p, this)));
        Outputs = new ObservableCollection<PortViewModel>(
            model.Ports.Where(p => p.IsOutputPort).Select(p => new PortViewModel(p, this)));
        _isInitializing = false;
    }

    partial void OnLiteralValueChanged(string value)
    {
        if (!_isInitializing)
            _literalValueChanged(this, value);
    }

    partial void OnSelectedSymbolChanged(NodeSymbolOption? value)
    {
        if (!_isInitializing && value is not null && !value.IsUnavailable)
            _symbolSelectionChanged(this, value);
    }

    partial void OnGeneratedCodeChanged(string value)
        => OnPropertyChanged(nameof(HasGeneratedCode));

    public void SetSymbolOptions(IEnumerable<NodeSymbolOption> options)
    {
        _isInitializing = true;
        SymbolOptions.Clear();
        foreach (NodeSymbolOption option in options)
            SymbolOptions.Add(option);

        string? symbolKey = Model.Payload switch
        {
            InvokeMethodPayload invoke => invoke.MethodSymbolKey,
            MemberAccessPayload member => member.MemberSymbolKey,
            SetMemberPayload member => member.MemberSymbolKey,
            _ => null
        };
        Guid? symbolId = Model.Payload switch
        {
            InvokeMethodPayload invoke => invoke.MethodId,
            MemberAccessPayload member => member.MemberId,
            SetMemberPayload member => member.MemberId,
            _ => null
        };
        int argumentCount = (Model.Payload as InvokeMethodPayload)?.ArgumentCount ?? -1;
        string name = Model.Payload switch
        {
            InvokeMethodPayload invoke => invoke.MethodName,
            MemberAccessPayload member => member.MemberName,
            SetMemberPayload member => member.MemberName,
            _ => string.Empty
        };

        SelectedSymbol = SymbolOptions.FirstOrDefault(option =>
            symbolKey is not null && option.SymbolKey == symbolKey ||
            symbolId is not null && option.SymbolId == symbolId ||
            symbolKey is null && symbolId is null && option.Name == name &&
            (argumentCount < 0 || option.ArgumentCount == argumentCount));
        if (SelectedSymbol is null && (!string.IsNullOrEmpty(symbolKey) || !string.IsNullOrEmpty(name)))
        {
            NodeSymbolOption missing = new(
                name,
                $"{name} (unavailable)",
                symbolKey ?? $"missing:{name}",
                symbolId,
                IsUnavailable: true);
            SymbolOptions.Add(missing);
            SelectedSymbol = missing;
        }
        else if (SelectedSymbol is null && SymbolOptions.Count > 0)
        {
            SelectedSymbol = SymbolOptions[0];
        }
        _isInitializing = false;
    }

    public void SetTypeOptions(IEnumerable<string> options)
    {
        TypeOptions.Clear();
        foreach (string option in options)
            TypeOptions.Add(option);
        if (Model.Payload is TypeReferencePayload typeReference &&
            !TypeOptions.Contains(typeReference.Type.ToString()))
            TypeOptions.Add(typeReference.Type.ToString());
    }

    [RelayCommand]
    private void BeginSettingEdit()
    {
        SettingValue = (Model.Payload as IEditableSettingPayload)?.SettingValue ?? string.Empty;
        IsEditingSetting = true;
    }

    [RelayCommand]
    private void CommitSetting()
    {
        if (HasInlineRenameSetting && !IsEditingSetting)
            return;

        if (!_settingValueChanged(this, SettingValue))
        {
            SettingValue = (Model.Payload as IEditableSettingPayload)?.SettingValue ?? string.Empty;
            IsEditingSetting = false;
            return;
        }

        SettingValue = (Model.Payload as IEditableSettingPayload)?.SettingValue ?? string.Empty;
        IsEditingSetting = false;
    }

    public void CancelSettingEdit()
    {
        SettingValue = (Model.Payload as IEditableSettingPayload)?.SettingValue ?? string.Empty;
        IsEditingSetting = false;
    }

    partial void OnIsEditingSettingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsSettingEditorVisible));
        OnPropertyChanged(nameof(IsInlineSettingLabelVisible));
    }

    partial void OnHasErrorChanged(bool value) => OnPropertyChanged(nameof(HasDiagnostic));
    partial void OnHasWarningChanged(bool value) => OnPropertyChanged(nameof(HasDiagnostic));

    [RelayCommand(CanExecute = nameof(CanAddCollectionItem))]
    private void AddCollectionItem() => _addCollectionItem(this);

    [RelayCommand(CanExecute = nameof(CanRemoveCollectionItem))]
    private void RemoveCollectionItem() => _removeCollectionItem(this);

    private bool CanAddCollectionItem() => IsCollection;
    private bool CanRemoveCollectionItem() => IsCollection && CollectionItemCount > 0;

    public void NotifyPayloadChanged()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(HeaderBrush));
        OnPropertyChanged(nameof(IsLiteral));
        OnPropertyChanged(nameof(HasSettingEditor));
        OnPropertyChanged(nameof(HasSymbolSelector));
        OnPropertyChanged(nameof(HasTypeReferenceSelector));
        OnPropertyChanged(nameof(AcceptsReturn));
        OnPropertyChanged(nameof(IsCollection));
        OnPropertyChanged(nameof(CollectionItemCount));
        OnPropertyChanged(nameof(SettingLabel));
        RefreshPortVisuals();
    }

    internal void NotifyTitleChanged()
        => OnPropertyChanged(nameof(Title));

    internal TypeRef? ResolveOutputType() => _inferOutputType(Model);

    internal void RefreshPortVisuals()
    {
        foreach (PortViewModel port in Inputs.Concat(Outputs))
            port.NotifyVisualStateChanged();
    }

    private static string GetLiteralEditorValue(ILiteralValuePayload payload)
    {
        if (payload.LiteralType == TypeRef.String &&
            Microsoft.CodeAnalysis.CSharp.SyntaxFactory.ParseExpression(payload.LiteralRawValue)
                is LiteralExpressionSyntax stringLiteral)
            return stringLiteral.Token.ValueText;

        return payload.LiteralType == TypeRef.Float
            ? payload.LiteralRawValue.TrimEnd('f', 'F')
            : payload.LiteralRawValue;
    }

}

public record EdgeViewModel(Guid EdgeId, PortViewModel Source, PortViewModel Target)
{
    public string DisplayName => $"{Source.DisplayName} -> {Target.DisplayName}";
}

public record GeneratedPreviewLine(
    string Text,
    IReadOnlyList<GeneratedPreviewSegment> Segments);

public record GeneratedPreviewSegment(string Text, string Color);

public sealed record NodeSymbolOption(
    string Name,
    string DisplayName,
    string SymbolKey,
    Guid? SymbolId = null,
    int ArgumentCount = 0,
    TypeRef? ReturnType = null,
    bool IsMethod = false,
    bool IsUnavailable = false);

internal static class TypeNameValidation
{
    public static bool IsValidValueTypeName(string typeName)
        => TypeNameValidationModel.IsValid(typeName);
}
