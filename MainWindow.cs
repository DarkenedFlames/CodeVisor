using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Nodify.Avalonia;
using CodeVisor.Desktop.ViewModels;

namespace CodeVisor.Desktop.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    public MainWindow(ProjectViewModel projectVm) : this()
    {
        DataContext = projectVm;
    }

    private void Editor_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        OpenEditorContextMenu();
        e.Handled = true;
    }

    private void Editor_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Right ||
            Editor.ContextMenu is not { IsOpen: false })
            return;

        OpenEditorContextMenu();
        e.Handled = true;
    }

    private void OpenEditorContextMenu()
    {
        if (DataContext is ProjectViewModel { Canvas: { } canvas })
        {
            DeclareVariableMenuItem.Items.Clear();
            foreach (string typeName in ((ProjectViewModel)DataContext).ValueTypeNames)
            {
                DeclareVariableMenuItem.Items.Add(new MenuItem
                {
                    Header = $"Declare {typeName}",
                    Command = canvas.AddVariableNodeCommand,
                    CommandParameter = typeName
                });
            }

            CreateListMenuItem.Items.Clear();
            foreach (string elementTypeName in ((ProjectViewModel)DataContext).CollectionElementTypeNames)
            {
                CreateListMenuItem.Items.Add(new MenuItem
                {
                    Header = $"List<{elementTypeName}>",
                    Command = canvas.AddListNodeCommand,
                    CommandParameter = elementTypeName
                });
            }

            canvas.SetNodeCreationLocation(Editor.MouseLocation);
            NodeViewModel? node = Editor.ItemContainers
                .Where(container => new Rect(container.Location, container.ActualSize)
                    .Contains(Editor.MouseLocation))
                .Select(container => container.DataContext as NodeViewModel)
                .FirstOrDefault(candidate => candidate is not null);

            AddNodeMenuItem.IsVisible = node is null;
            DeleteNodeMenuItem.IsVisible = node is not null;
            DeleteNodeMenuItem.IsEnabled = node?.CanDelete == true;
            DeleteNodeMenuItem.CommandParameter = node;

            Editor.ContextMenu?.Open(Editor);
        }
    }

    private void ZoomIn_Click(object? sender, RoutedEventArgs e)
        => Editor.ViewportZoom = Math.Min(Editor.MaxViewportZoom, Editor.ViewportZoom * 1.2);

    private void ZoomOut_Click(object? sender, RoutedEventArgs e)
        => Editor.ViewportZoom = Math.Max(Editor.MinViewportZoom, Editor.ViewportZoom / 1.2);

    private void FitGraph_Click(object? sender, RoutedEventArgs e)
        => Editor.FitToScreen();
}
