using CodeVisor.Desktop.ViewModels;

namespace CodeVisor.Core.Projects;

public sealed class ProjectManager
{
    private readonly List<ProjectViewModel> _projects = [];
    private readonly HashSet<string> _recentPaths = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<ProjectViewModel> Projects => _projects;
    public IReadOnlyList<string> RecentPaths => [.. _recentPaths];
    public ProjectViewModel? ActiveProject { get; private set; }
    public string? LastError { get; private set; }

    public ProjectViewModel Add(ProjectViewModel project)
    {
        _projects.Add(project);
        ActiveProject = project;
        return project;
    }

    public ProjectViewModel CreateNew()
    {
        ScriptProject model = new();
        ProjectViewModel project = new(model);
        _projects.Add(project);
        ActiveProject = project;
        return project;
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

        _projects.Add(project);
        _recentPaths.Remove(path);
        _recentPaths.Add(path);
        ActiveProject = project;
        return project;
    }

    public bool Close(ProjectViewModel project)
    {
        if (!_projects.Remove(project))
            return false;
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
}
