using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Nodify.Avalonia;
using CodeVisor.Desktop.ViewModels;
using Avalonia.Platform.Storage;
using CodeVisor.Core.Projection;
using CommunityToolkit.Mvvm.Input;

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
        RefreshProjectMenus();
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

            CreateArrayMenuItem.Items.Clear();
            foreach (string elementTypeName in ((ProjectViewModel)DataContext).CollectionElementTypeNames)
            {
                CreateArrayMenuItem.Items.Add(new MenuItem
                {
                    Header = $"{elementTypeName}[]",
                    Command = canvas.AddArrayNodeCommand,
                    CommandParameter = elementTypeName
                });
            }

            CastMenuItem.Items.Clear();
            foreach (string typeName in ((ProjectViewModel)DataContext).ValueTypeNames)
            {
                CastMenuItem.Items.Add(new MenuItem
                {
                    Header = $"Cast to {typeName}",
                    Command = canvas.AddCastNodeCommand,
                    CommandParameter = typeName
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

    private void NodeSettingTextBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter ||
            sender is not TextBox { DataContext: NodeViewModel node } ||
            node.AcceptsReturn)
            return;

        node.CommitSettingCommand.Execute(null);
        e.Handled = true;
    }

    private void NodeSettingTextBox_LostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: NodeViewModel node })
            node.CommitSettingCommand.Execute(null);
    }

    private void NewProject_Click(object? sender, RoutedEventArgs e)
    {
        ProjectViewModel project = App.Projects.CreateNew();
        DataContext = project;
        RefreshProjectMenus();
    }

    private async void OpenProject_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ProjectViewModel project)
            return;

        IStorageProvider storage = StorageProvider;
        IReadOnlyList<IStorageFile> files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open CodeVisor Project",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("CodeVisor Project") { Patterns = ["*.cvproj"] },
                new FilePickerFileType("JSON Project") { Patterns = ["*.json"] }
            ]
        });
        if (files.Count == 1 && files[0].TryGetLocalPath() is { } path)
        {
            ProjectViewModel? opened = App.Projects.Open(path);
            if (opened is not null)
            {
                DataContext = opened;
                RefreshProjectMenus();
            }
            else if (DataContext is ProjectViewModel current)
                current.StatusMessage = App.Projects.LastError ?? "The project could not be opened.";
        }
    }

    private void SaveProject_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ProjectViewModel project)
        {
            if (project.ProjectFilePath is null)
                _ = SaveProjectAsAsync(project);
            else
                project.SaveProject();
        }
    }

    private async void SaveProjectAs_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ProjectViewModel project)
            return;

        await SaveProjectAsAsync(project);
    }

    private async Task SaveProjectAsAsync(ProjectViewModel project)
    {
        IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save CodeVisor Project",
            SuggestedFileName = $"{project.ProjectName}.cvproj",
            DefaultExtension = "cvproj",
            FileTypeChoices =
            [
                new FilePickerFileType("CodeVisor Project") { Patterns = ["*.cvproj"] }
            ]
        });
        if (file?.TryGetLocalPath() is { } path)
            project.SaveProject(path);
    }

    private async void ExportSource_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ProjectViewModel project)
            return;

        IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Generated C#",
            SuggestedFileName = "Generated.cs",
            DefaultExtension = "cs",
            FileTypeChoices =
            [
                new FilePickerFileType("C# Source") { Patterns = ["*.cs"] }
            ]
        });
        if (file?.TryGetLocalPath() is { } path)
            project.ExportSource(path);
    }

    private async void BuildDll_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ProjectViewModel project)
            return;

        IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Build DLL",
            SuggestedFileName = "Generated.dll",
            DefaultExtension = "dll",
            FileTypeChoices =
            [
                new FilePickerFileType("DLL Assembly") { Patterns = ["*.dll"] }
            ]
        });
        if (file?.TryGetLocalPath() is { } path)
            project.BuildDll(path);
    }

    private async void ImportSource_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Import C# Source",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("C# Source") { Patterns = ["*.cs"] }
                ]
            });
            IStorageFile? file = files.Count == 1 ? files[0] : null;
            if (file?.TryGetLocalPath() is not { } path)
                return;

            string source;
            source = await File.ReadAllTextAsync(path);

            ProjectionResult result = CSharpProjector.ProjectFromSource(
                source,
                Path.GetFileNameWithoutExtension(path));
            if (result.Project is null)
            {
                if (DataContext is ProjectViewModel project)
                    project.StatusMessage = string.Join(
                        Environment.NewLine,
                        result.RoslynErrors.Select(diagnostic => diagnostic.ToString()));
                return;
            }

            ProjectViewModel imported = new(result.Project);
            App.Projects.Add(imported);
            DataContext = imported;
            RefreshProjectMenus();
        }
        catch (Exception exception)
        {
            if (DataContext is ProjectViewModel project)
                project.StatusMessage =
                    $"C# import failed safely: {exception.GetType().Name}: {exception.Message}";
        }
    }

    private void CloseProject_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ProjectViewModel project)
            return;

        if (!App.Projects.Close(project))
            return;

        ProjectViewModel? active = App.Projects.ActiveProject ?? App.Projects.CreateNew();
        DataContext = active;
        RefreshProjectMenus();
    }

    private void RefreshProjectMenus()
    {
        OpenProjectsMenu.Items.Clear();
        foreach (ProjectViewModel project in App.Projects.Projects)
        {
            OpenProjectsMenu.Items.Add(new MenuItem
            {
                Header = project.ProjectName,
                Command = new RelayCommand(() =>
                {
                    App.Projects.Select(project);
                    DataContext = project;
                    RefreshProjectMenus();
                })
            });
        }

        RecentProjectsMenu.Items.Clear();
        foreach (string path in App.Projects.RecentPaths)
        {
            RecentProjectsMenu.Items.Add(new MenuItem
            {
                Header = Path.GetFileName(path),
                Command = new RelayCommand(() =>
                {
                    ProjectViewModel? opened = App.Projects.Open(path);
                    if (opened is not null)
                    {
                        DataContext = opened;
                        RefreshProjectMenus();
                    }
                })
            });
        }
    }
}
