using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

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
    public bool IsExecution => Model.IsExecution;
    public bool IsInput => Model.IsInputPort;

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
    public bool IsLiteral => Model.Payload is ILiteralValuePayload;
    public bool HasSettingEditor => Model.Payload is IEditableSettingPayload;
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
        _literalValue = model.Payload is ILiteralValuePayload literal
            ? GetLiteralEditorValue(literal)
            : string.Empty;
        _settingValue = (model.Payload as IEditableSettingPayload)?.SettingValue ?? string.Empty;

        Inputs = new ObservableCollection<PortViewModel>(
            model.Ports.Where(p => p.IsInputPort).Select(p => new PortViewModel(p, this)));
        Outputs = new ObservableCollection<PortViewModel>(
            model.Ports.Where(p => p.IsOutputPort).Select(p => new PortViewModel(p, this)));
    }

    partial void OnLiteralValueChanged(string value) => _literalValueChanged(this, value);
    partial void OnSettingValueChanged(string value) => _settingValueChanged(this, value);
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
        OnPropertyChanged(nameof(IsLiteral));
        OnPropertyChanged(nameof(HasSettingEditor));
        OnPropertyChanged(nameof(IsCollection));
        OnPropertyChanged(nameof(CollectionItemCount));
        OnPropertyChanged(nameof(SettingLabel));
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

public record GeneratedPreviewLine(string Text, string Color);

internal static class TypeNameValidation
{
    public static bool IsValidValueTypeName(string typeName)
        => TypeNameValidationModel.IsValid(typeName);
}
