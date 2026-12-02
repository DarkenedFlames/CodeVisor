using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Nodify.Avalonia;
using CodeVisor.Desktop.ViewModels;
using Avalonia.Platform.Storage;
using CodeVisor.Core.Projection;
using CodeVisor.Core.Persistence;
using CodeVisor.Core.Model;
using CommunityToolkit.Mvvm.Input;

namespace CodeVisor.Desktop.Views;

public partial class MainWindow : Window
{
    private bool _allowClose;
    private TextBox? _activeInlineRenameEditor;

    public MainWindow()
    {
        InitializeComponent();
        Deactivated += MainWindow_Deactivated;
        Closing += MainWindow_Closing;
        App.Projects.ShadowSaves.SnapshotSaved += ShadowSaves_SnapshotSaved;
        App.Projects.ShadowSaves.SnapshotDeleted += ShadowSaves_SnapshotSaved;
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
            TypeReferenceMenuItem.Items.Clear();
            foreach (string typeName in ((ProjectViewModel)DataContext).ValueTypeNames)
            {
                CastMenuItem.Items.Add(new MenuItem
                {
                    Header = $"Cast to {typeName}",
                    Command = canvas.AddCastNodeCommand,
                    CommandParameter = typeName
                });
            }
            foreach (string typeName in ((ProjectViewModel)DataContext).TypeReferenceNames)
            {
                TypeReferenceMenuItem.Items.Add(new MenuItem
                {
                    Header = $"Reference {typeName}",
                    Command = canvas.AddTypeReferenceNodeCommand,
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
        if (e.Key == Key.Escape &&
            sender is TextBox { DataContext: NodeViewModel node })
        {
            node.CancelSettingEdit();
            e.Handled = true;
            return;
        }

        if (e.Key != Key.Enter ||
            sender is not TextBox { DataContext: NodeViewModel settingNode } ||
            settingNode.AcceptsReturn)
            return;

        settingNode.CommitSettingCommand.Execute(null);
        e.Handled = true;
    }

    private void NodeSettingLabel_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not TextBlock { DataContext: NodeViewModel node, Parent: Grid grid })
            return;

        node.BeginSettingEditCommand.Execute(null);
        TextBox editor = grid.Children.OfType<TextBox>().Single();
        editor.Focus();
        editor.SelectAll();
        e.Handled = true;
    }

    private void NodeSettingTextBox_LostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: NodeViewModel node })
            node.CommitSettingCommand.Execute(null);
    }

    private void NodeTypeReference_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { DataContext: NodeViewModel node } &&
            e.AddedItems.Count > 0)
            node.CommitSettingCommand.Execute(null);
    }

    private static void NodeSelector_PointerPressed(object? sender, PointerPressedEventArgs e)
        => e.Handled = true;

    private void InlineRenameTextBlock_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not TextBlock { DataContext: { } item, Parent: Grid grid } textBlock ||
            DataContext is not ProjectViewModel project)
            return;

        if (item is MethodGraph { IsConstructor: true })
            return;

        if (_activeInlineRenameEditor is { } activeEditor)
            FinishInlineRename(activeEditor, commit: true);

        SelectInlineRenameItem(project, item);
        TextBox editor = grid.Children.OfType<TextBox>().Single();
        editor.Text = GetInlineRenameName(item);
        editor.Tag = true;
        _activeInlineRenameEditor = editor;
        textBlock.IsVisible = false;
        editor.IsVisible = true;
        editor.Focus();
        editor.SelectAll();
        e.Handled = true;
    }

    private void InlineRenameTextBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TextBox editor)
            return;

        if (e.Key == Key.Escape)
        {
            FinishInlineRename(editor, commit: false);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            FinishInlineRename(editor, commit: true);
            e.Handled = true;
        }
    }

    private void InlineRenameTextBox_LostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox editor)
            FinishInlineRename(editor, commit: true);
    }

    private void FinishInlineRename(TextBox editor, bool commit)
    {
        if (editor.Tag is not true)
            return;

        editor.Tag = false;
        if (ReferenceEquals(_activeInlineRenameEditor, editor))
            _activeInlineRenameEditor = null;

        object? item = editor.DataContext;
        if (editor.Parent is Grid grid)
        {
            TextBlock? textBlock = grid.Children.OfType<TextBlock>().FirstOrDefault();
            if (textBlock is not null)
                textBlock.IsVisible = true;
            editor.IsVisible = false;
        }

        if (commit && item is not null && DataContext is ProjectViewModel project)
            CommitInlineRename(project, item, editor.Text ?? string.Empty);
    }

    private static void SelectInlineRenameItem(ProjectViewModel project, object item)
    {
        switch (item)
        {
            case TypeDefinition type:
                project.SelectedType = type;
                break;
            case MemberDefinition member:
                project.SelectedMember = member;
                break;
            case MethodGraph method:
                project.SelectedMethod = method;
                break;
            case ParameterDefinition parameter:
                project.SelectedParameter = parameter;
                break;
        }
    }

    private static string GetInlineRenameName(object item)
        => item switch
        {
            TypeDefinition type => type.Name,
            MemberDefinition member => member.Name,
            MethodGraph method => method.Name,
            ParameterDefinition parameter => parameter.Name,
            _ => string.Empty
        };

    private static void CommitInlineRename(ProjectViewModel project, object item, string value)
    {
        switch (item)
        {
            case TypeDefinition type:
                project.SelectedType = type;
                project.SelectedTypeName = type.Name;
                project.SelectedTypeNamespace = type.Namespace;
                project.SelectedTypeBaseName = type.BaseType?.Name ?? string.Empty;
                project.SelectedTypeName = value;
                project.SaveTypeCommand.Execute(null);
                if (project.SelectedTypeName != type.Name)
                    project.SelectedTypeName = type.Name;
                break;
            case MemberDefinition member:
                project.SelectedMember = member;
                project.SelectedMemberName = member.Name;
                project.SelectedMemberTypeName = member.Type.Name;
                project.SelectedMemberKind = member.Kind;
                project.SelectedMemberAccess = member.Access;
                project.SelectedMemberIsStatic = member.IsStatic;
                project.SelectedMemberInitializer = member.InitializerExpression ?? string.Empty;
                project.SelectedMemberName = value;
                project.SaveMemberCommand.Execute(null);
                if (project.SelectedMemberName != member.Name)
                    project.SelectedMemberName = member.Name;
                break;
            case MethodGraph method:
                project.SelectedMethod = method;
                project.SelectedMethodName = method.Name;
                project.SelectedMethodReturnTypeName = method.ReturnType.Name;
                project.SelectedMethodAccess = method.Access;
                project.SelectedMethodIsStatic = method.IsStatic;
                project.SelectedMethodIsConstructor = method.IsConstructor;
                project.SelectedMethodName = value;
                project.SaveMethodCommand.Execute(null);
                if (project.SelectedMethodName != method.Name)
                    project.SelectedMethodName = method.Name;
                break;
            case ParameterDefinition parameter:
                project.SelectedParameter = parameter;
                project.SelectedParameterName = parameter.Name;
                project.SelectedParameterTypeName = parameter.Type.Name;
                project.SelectedParameterName = value;
                project.SaveParameterCommand.Execute(null);
                if (project.SelectedParameterName != parameter.Name)
                    project.SelectedParameterName = parameter.Name;
                break;
        }
    }

    private void NewProject_Click(object? sender, RoutedEventArgs e)
    {
        ProjectViewModel project = App.Projects.CreateNew();
        DataContext = project;
        RefreshProjectMenus();
    }

    private async void OpenProject_Click(object? sender, RoutedEventArgs e)
    {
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
            await OpenProjectWithRecoveryAsync(path);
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

    private async void AddAssemblyReference_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ProjectViewModel project)
            return;

        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions
            {
                Title = "Add Assembly Reference",
                AllowMultiple = true,
                FileTypeFilter =
                [
                    new FilePickerFileType("Assemblies") { Patterns = ["*.dll"] }
                ]
            });
        foreach (IStorageFile file in files)
            if (file.TryGetLocalPath() is { } path)
                project.AddAssemblyReference(path);
    }

    private void RemoveAssemblyReference_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ProjectViewModel project)
            project.RemoveSelectedAssemblyReference();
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
                    _ = OpenProjectWithRecoveryAsync(path);
                })
            });
        }

        RecoverProjectsMenu.Items.Clear();
        foreach (ProjectShadowSnapshot snapshot in App.Projects.GetRecoverableSnapshots())
        {
            string title = snapshot.Project?.Name
                ?? $"Invalid recovery snapshot ({Path.GetFileName(snapshot.Path)})";
            RecoverProjectsMenu.Items.Add(new MenuItem
            {
                Header = $"{title} - {snapshot.LastWriteTimeUtc.ToLocalTime():g}",
                IsEnabled = snapshot.Project is not null,
                Command = new RelayCommand(() => RecoverSnapshot(snapshot))
            });
        }
    }

    private async Task OpenProjectWithRecoveryAsync(string path)
    {
        ProjectViewModel? opened = App.Projects.Open(path);
        if (opened is null)
        {
            if (DataContext is ProjectViewModel current)
                current.StatusMessage = App.Projects.LastError ?? "The project could not be opened.";
            return;
        }

        DataContext = opened;
        RefreshProjectMenus();
        ProjectShadowSnapshot? snapshot = App.Projects.FindNewerSnapshot(opened);
        if (snapshot is not null &&
            await ConfirmRecoveryAsync(opened.ProjectName, snapshot.LastWriteTimeUtc))
            RecoverSnapshot(snapshot, opened);
    }

    private async Task<bool> ConfirmRecoveryAsync(string projectName, DateTime lastWriteTimeUtc)
    {
        Window dialog = new()
        {
            Title = "Recover Autosaved Project",
            Width = 430,
            Height = 190,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        Button recoverButton = new() { Content = "Recover Snapshot", IsDefault = true };
        Button keepButton = new() { Content = "Keep Project File", IsCancel = true };
        recoverButton.Click += (_, _) => dialog.Close(true);
        keepButton.Click += (_, _) => dialog.Close(false);
        dialog.Content = new StackPanel
        {
            Margin = new Avalonia.Thickness(18),
            Spacing = 14,
            Children =
            {
                new TextBlock
                {
                    Text = $"A newer autosaved snapshot is available for '{projectName}' " +
                           $"({lastWriteTimeUtc.ToLocalTime():g}). Recover it?",
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap
                },
                new StackPanel
                {
                    Orientation = Avalonia.Layout.Orientation.Horizontal,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { recoverButton, keepButton }
                }
            }
        };
        return await dialog.ShowDialog<bool>(this);
    }

    private void RecoverSnapshot(ProjectShadowSnapshot snapshot, ProjectViewModel? target = null)
    {
        ProjectViewModel? recovered = target is null
            ? App.Projects.OpenSnapshot(snapshot)
            : App.Projects.RecoverSnapshot(target, snapshot) ? target : null;
        if (recovered is null)
            return;

        DataContext = recovered;
        RefreshProjectMenus();
    }

    private void ShadowSaves_SnapshotSaved(object? sender, EventArgs e)
        => Dispatcher.UIThread.Post(RefreshProjectMenus);

    private async void MainWindow_Deactivated(object? sender, EventArgs e)
    {
        await FlushPendingStateAsync();
    }

    private async void MainWindow_Closing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose)
            return;

        e.Cancel = true;
        if (!await FlushPendingStateAsync())
            return;

        _allowClose = true;
        Close();
    }

    private async Task<bool> FlushPendingStateAsync()
    {
        List<Exception> errors = [];
        try
        {
            await App.Projects.FlushShadowSavesAsync();
        }
        catch (AggregateException exception)
        {
            errors.AddRange(exception.Flatten().InnerExceptions);
        }

        try
        {
            await App.Projects.FlushWorkspaceStatesAsync();
        }
        catch (AggregateException exception)
        {
            errors.AddRange(exception.Flatten().InnerExceptions);
        }

        if (errors.Count == 0)
            return true;

        if (DataContext is ProjectViewModel project)
            project.StatusMessage = string.Join(
                Environment.NewLine,
                errors.Select(exception => exception.Message));
        return false;
    }
}
