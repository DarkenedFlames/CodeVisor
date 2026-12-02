using CodeVisor.Desktop.ViewModels;
using CodeVisor.Core.Persistence;
using CodeVisor.Core.Model;
using Avalonia.Threading;

namespace CodeVisor.Core.Projects;

public sealed class ProjectManager
{
    private readonly List<ProjectViewModel> _projects = [];
    private readonly HashSet<string> _recentPaths = new(StringComparer.OrdinalIgnoreCase);
    public ProjectShadowSaveService ShadowSaves { get; }
    public WorkspaceStateStore WorkspaceStates { get; }

    public IReadOnlyList<ProjectViewModel> Projects => _projects;
    public IReadOnlyList<string> RecentPaths => [.. _recentPaths];
    public ProjectViewModel? ActiveProject { get; private set; }
    public string? LastError { get; private set; }

    public ProjectManager(
        ProjectShadowSaveService? shadowSaves = null,
        WorkspaceStateStore? workspaceStates = null)
    {
        ShadowSaves = shadowSaves ?? ProjectShadowSaveService.CreateDefault();
        ShadowSaves.SnapshotSaveFailed += ShadowSaves_SnapshotSaveFailed;
        WorkspaceStates = workspaceStates ?? WorkspaceStateStore.CreateDefault();
        WorkspaceStates.SaveFailed += WorkspaceStates_SaveFailed;
    }

    public ProjectViewModel Add(ProjectViewModel project)
    {
        _projects.Add(project);
        ActiveProject = project;
        Track(project);
        return project;
    }

    public ProjectViewModel CreateNew()
    {
        ScriptProject model = new();
        ProjectViewModel project = new(model);
        return Add(project);
    }

    public ProjectViewModel? Open(string path)
    {
        LastError = null;
        ProjectViewModel? existing = _projects.FirstOrDefault(project =>
            string.Equals(project.ProjectFilePath, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            ActiveProject = existing;
            return existing;
        }

        ProjectViewModel project = new(new ScriptProject());
        try
        {
            if (!project.OpenProject(path))
            {
                LastError = project.StatusMessage;
                return null;
            }
        }
        catch (Exception exception)
        {
            project.StatusMessage = $"Could not open project: {exception.Message}";
            LastError = project.StatusMessage;
            return null;
        }

        Add(project);
        _recentPaths.Remove(path);
        _recentPaths.Add(path);
        return project;
    }

    public bool Close(ProjectViewModel project)
    {
        if (!_projects.Remove(project))
            return false;
        project.ModelChanged -= Project_ModelChanged;
        project.ProjectSaved -= Project_ProjectSaved;
        project.WorkspaceStateChanged -= Project_WorkspaceStateChanged;
        if (ReferenceEquals(ActiveProject, project))
            ActiveProject = _projects.FirstOrDefault();
        return true;
    }

    public bool Select(ProjectViewModel project)
    {
        if (!_projects.Contains(project))
            return false;
        ActiveProject = project;
        return true;
    }

    public IReadOnlyList<ProjectShadowSnapshot> GetRecoverableSnapshots()
        => ShadowSaves.GetSnapshots();

    public ProjectShadowSnapshot? FindNewerSnapshot(ProjectViewModel project)
        => project.ProjectFilePath is { } path
            ? ShadowSaves.FindNewerSnapshot(project.Model.Id, path)
            : null;

    public bool RecoverSnapshot(ProjectViewModel target, ProjectShadowSnapshot snapshot)
    {
        if (snapshot.Project is not { } recovered ||
            recovered.Id != target.Model.Id)
            return false;

        string? projectPath = target.ProjectFilePath;
        target.LoadProject(recovered);
        target.ProjectFilePath = projectPath;
        target.IsDirty = true;
        target.StatusMessage = "Recovered the latest autosaved project snapshot.";
        return true;
    }

    public ProjectViewModel? OpenSnapshot(ProjectShadowSnapshot snapshot)
    {
        if (snapshot.Project is not { } recovered)
            return null;

        ProjectViewModel? existing = _projects.FirstOrDefault(
            project => project.Model.Id == recovered.Id);
        if (existing is not null)
        {
            RecoverSnapshot(existing, snapshot);
            ActiveProject = existing;
            return existing;
        }

        ProjectViewModel project = Add(new ProjectViewModel(recovered));
        project.ProjectFilePath = snapshot.ProjectFilePath;
        project.IsDirty = true;
        project.StatusMessage = "Recovered an autosaved project snapshot.";
        return project;
    }

    public Task FlushShadowSavesAsync()
        => ShadowSaves.FlushAsync();

    public Task FlushWorkspaceStatesAsync()
        => WorkspaceStates.FlushAsync();

    private void Track(ProjectViewModel project)
    {
        WorkspaceProjectState workspaceState;
        bool shouldScheduleWorkspaceState = true;
        try
        {
            workspaceState = WorkspaceStates.Load(project.Model.Id);
        }
        catch (WorkspaceStateException exception)
        {
            project.StatusMessage = exception.Message;
            workspaceState = WorkspaceProjectState.Create(project.Model.Id);
            shouldScheduleWorkspaceState = false;
        }
        MergeLegacyPositions(project.WorkspaceState, workspaceState);
        project.AttachWorkspaceState(workspaceState);
        project.ModelChanged += Project_ModelChanged;
        project.ProjectSaved += Project_ProjectSaved;
        project.WorkspaceStateChanged += Project_WorkspaceStateChanged;
        if (shouldScheduleWorkspaceState)
            WorkspaceStates.Schedule(workspaceState);
        if (project.IsDirty)
            ShadowSaves.Schedule(project.Model, project.ProjectFilePath);
    }

    private static void MergeLegacyPositions(
        WorkspaceProjectState legacyState,
        WorkspaceProjectState workspaceState)
    {
        foreach ((Guid methodId, MethodWorkspaceState legacyMethod) in legacyState.Methods)
        {
            MethodWorkspaceState currentMethod = workspaceState.GetMethod(methodId);
            foreach ((Guid nodeId, WorkspacePoint position) in legacyMethod.NodePositions)
                currentMethod.NodePositions.TryAdd(nodeId, position);
        }
    }

    private void Project_WorkspaceStateChanged(object? sender, EventArgs e)
    {
        if (sender is ProjectViewModel project)
            WorkspaceStates.Schedule(project.WorkspaceState);
    }

    private void Project_ModelChanged(object? sender, EventArgs e)
    {
        if (sender is ProjectViewModel project)
            ShadowSaves.Schedule(project.Model, project.ProjectFilePath);
    }

    private void Project_ProjectSaved(object? sender, EventArgs e)
    {
        if (sender is not ProjectViewModel project)
            return;

        try
        {
            ShadowSaves.DeleteSnapshot(project.Model.Id);
        }
        catch (IOException exception)
        {
            project.StatusMessage = $"The project was saved, but its recovery snapshot could not be removed: {exception.Message}";
        }
        catch (UnauthorizedAccessException exception)
        {
            project.StatusMessage = $"The project was saved, but its recovery snapshot could not be removed: {exception.Message}";
        }
    }

    private void ShadowSaves_SnapshotSaveFailed(object? sender, ProjectShadowSaveFailedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            ProjectViewModel? project = _projects.FirstOrDefault(
                candidate => candidate.Model.Id == e.ProjectId);
            if (project is not null)
                project.StatusMessage = $"Autosave failed: {e.Exception.Message}";
        });
    }

    private void WorkspaceStates_SaveFailed(object? sender, WorkspaceStateSaveFailedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            ProjectViewModel? project = _projects.FirstOrDefault(
                candidate => candidate.Model.Id == e.ProjectId);
            if (project is not null)
                project.StatusMessage = $"Workspace cache save failed: {e.Exception.Message}";
        });
    }
}
