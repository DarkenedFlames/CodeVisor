using CodeVisor.Core.Model;
using System.Text.Json;

namespace CodeVisor.Core.Persistence;

public sealed record ProjectShadowSnapshot(
    string Path,
    ScriptProject? Project,
    DateTime LastWriteTimeUtc,
    string? ProjectFilePath,
    string? Error);

public sealed class ProjectShadowSaveFailedEventArgs(
    Guid projectId,
    Exception exception) : EventArgs
{
    public Guid ProjectId { get; } = projectId;
    public Exception Exception { get; } = exception;
}

public sealed class ProjectShadowSaveService : IAsyncDisposable
{
    public static readonly TimeSpan DefaultQuietPeriod = TimeSpan.FromSeconds(1.75);
    public static readonly TimeSpan DefaultMaximumWait = TimeSpan.FromSeconds(10);

    private readonly object _gate = new();
    private readonly Dictionary<Guid, PendingSave> _pending = [];
    private readonly Dictionary<Guid, Exception> _errors = [];
    private readonly HashSet<Task> _workers = [];
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly TimeSpan _quietPeriod;
    private readonly TimeSpan _maximumWait;
    private bool _disposed;

    public string DirectoryPath { get; }
    public event EventHandler? SnapshotSaved;
    public event EventHandler? SnapshotDeleted;
    public event EventHandler<ProjectShadowSaveFailedEventArgs>? SnapshotSaveFailed;

    public ProjectShadowSaveService(
        string directoryPath,
        TimeSpan? quietPeriod = null,
        TimeSpan? maximumWait = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        DirectoryPath = directoryPath;
        _quietPeriod = quietPeriod ?? DefaultQuietPeriod;
        _maximumWait = maximumWait ?? DefaultMaximumWait;
        if (_quietPeriod <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(quietPeriod));
        if (_maximumWait < _quietPeriod)
            throw new ArgumentOutOfRangeException(nameof(maximumWait));
    }

    public static ProjectShadowSaveService CreateDefault()
    {
        string directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodeVisor",
            "Recovery");
        return new ProjectShadowSaveService(directory);
    }

    public string GetSnapshotPath(Guid projectId)
        => Path.Combine(DirectoryPath, $"{projectId:N}.cvshadow");

    public void Schedule(ScriptProject project, string? projectFilePath = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.Id == Guid.Empty)
            throw new ArgumentException("A project must have an ID before it can be shadow-saved.", nameof(project));

        string json = CodeVisorProjectStore.Serialize(
            project,
            recoverySourcePath: projectFilePath,
            projectFilePath: projectFilePath);
        DateTime now = DateTime.UtcNow;

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_pending.TryGetValue(project.Id, out PendingSave? pending))
            {
                pending = new PendingSave(now);
                _pending.Add(project.Id, pending);
            }

            pending.Json = json;
            pending.LastChangedUtc = now;
            pending.Version++;
            _errors.Remove(project.Id);
            pending.SignalChange();
            if (pending.Worker is null || pending.Worker.IsCompleted)
            {
                Task worker = Task.Run(() => ProcessAsync(project.Id, pending));
                pending.Worker = worker;
                _workers.Add(worker);
                _ = worker.ContinueWith(
                    completed =>
                    {
                        if (!completed.IsCompletedSuccessfully)
                            return;
                        lock (_gate)
                            _workers.Remove(completed);
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
    }

    public async Task FlushAsync()
    {
        while (true)
        {
            Task[] workers;
            lock (_gate)
            {
                foreach (PendingSave pending in _pending.Values)
                {
                    pending.ForceFlush = true;
                    pending.SignalChange();
                }
                workers = [.. _workers];
            }

            if (workers.Length == 0)
                break;

            await Task.WhenAll(workers);
        }

        Exception[] errors;
        lock (_gate)
        {
            errors = [.. _errors.Values];
            _errors.Clear();
        }
        if (errors.Length > 0)
            throw new AggregateException("One or more project shadow saves failed.", errors);
    }

    public IReadOnlyList<ProjectShadowSnapshot> GetSnapshots()
    {
        if (!Directory.Exists(DirectoryPath))
            return [];

        List<ProjectShadowSnapshot> snapshots = [];
        foreach (string path in Directory.EnumerateFiles(DirectoryPath, "*.cvshadow"))
        {
            DateTime lastWrite = File.GetLastWriteTimeUtc(path);
            try
            {
                ScriptProject project = CodeVisorProjectStore.Load(path);
                snapshots.Add(new ProjectShadowSnapshot(
                    path,
                    project,
                    lastWrite,
                    ReadProjectFilePath(path),
                    null));
            }
            catch (ProjectFileException exception)
            {
                snapshots.Add(new ProjectShadowSnapshot(path, null, lastWrite, null, exception.Message));
            }
        }

        return snapshots
            .OrderByDescending(snapshot => snapshot.LastWriteTimeUtc)
            .ToArray();
    }

    public ProjectShadowSnapshot? FindNewerSnapshot(Guid projectId, string projectPath)
    {
        if (!File.Exists(projectPath))
            return null;

        DateTime projectLastWrite = File.GetLastWriteTimeUtc(projectPath);
        return GetSnapshots().FirstOrDefault(snapshot =>
            snapshot.Project?.Id == projectId &&
            snapshot.LastWriteTimeUtc > projectLastWrite);
    }

    public void DeleteSnapshot(Guid projectId)
    {
        string path = GetSnapshotPath(projectId);
        lock (_gate)
        {
            _pending.Remove(projectId);
            _errors.Remove(projectId);
        }

        bool deleted = false;
        _writeLock.Wait();
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
                deleted = true;
            }
        }
        finally
        {
            _writeLock.Release();
        }
        if (deleted)
            SnapshotDeleted?.Invoke(this, EventArgs.Empty);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await FlushAsync();
        }
        finally
        {
            lock (_gate)
                _disposed = true;
            _writeLock.Dispose();
        }
    }

    private async Task ProcessAsync(Guid projectId, PendingSave pending)
    {
        while (true)
        {
            string? json = null;
            long version = 0;
            TimeSpan delay;
            Task? changed = null;
            lock (_gate)
            {
                if (!_pending.TryGetValue(projectId, out PendingSave? current) ||
                    !ReferenceEquals(current, pending))
                    return;

                DateTime now = DateTime.UtcNow;
                DateTime dueAt = pending.ForceFlush
                    ? now
                    : Min(pending.LastChangedUtc + _quietPeriod, pending.FirstScheduledUtc + _maximumWait);
                delay = dueAt - now;
                if (delay <= TimeSpan.Zero)
                {
                    json = pending.Json;
                    version = pending.Version;
                }
                else
                    changed = pending.Changed.Task;
            }

            if (delay > TimeSpan.Zero)
            {
                await Task.WhenAny(Task.Delay(delay), changed!);
                continue;
            }

            bool wroteSnapshot = false;
            try
            {
                await _writeLock.WaitAsync();
                try
                {
                    string snapshotJson = json
                        ?? throw new InvalidOperationException("A due shadow save must have a snapshot.");
                    bool stillCurrent;
                    lock (_gate)
                        stillCurrent = _pending.TryGetValue(projectId, out PendingSave? current) &&
                                       ReferenceEquals(current, pending) &&
                                       current.Version == version;
                    if (stillCurrent)
                    {
                        await Task.Run(() => CodeVisorProjectStore.SaveSerialized(
                            snapshotJson,
                            GetSnapshotPath(projectId)));
                        wroteSnapshot = true;
                        SnapshotSaved?.Invoke(this, EventArgs.Empty);
                    }
                }
                finally
                {
                    _writeLock.Release();
                }
            }
            catch (ProjectFileException exception)
            {
                lock (_gate)
                {
                    _pending.Remove(projectId);
                    _errors[projectId] = exception;
                }
                SnapshotSaveFailed?.Invoke(
                    this,
                    new ProjectShadowSaveFailedEventArgs(projectId, exception));
                return;
            }

            bool complete;
            lock (_gate)
            {
                if (!_pending.TryGetValue(projectId, out PendingSave? current) ||
                    !ReferenceEquals(current, pending))
                    return;

                complete = pending.Version == version;
                if (complete)
                    _pending.Remove(projectId);
                else if (wroteSnapshot)
                    pending.FirstScheduledUtc = DateTime.UtcNow;
            }

            if (complete)
                return;
        }
    }

    private static DateTime Min(DateTime left, DateTime right)
        => left <= right ? left : right;

    private static string? ReadProjectFilePath(string path)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = document.RootElement;
        if (root.TryGetProperty("RecoverySourcePath", out JsonElement sourcePath) ||
            root.TryGetProperty("recoverySourcePath", out sourcePath))
            return sourcePath.ValueKind == JsonValueKind.String ? sourcePath.GetString() : null;
        return null;
    }

    private sealed class PendingSave(DateTime firstScheduledUtc)
    {
        public DateTime FirstScheduledUtc { get; set; } = firstScheduledUtc;
        public DateTime LastChangedUtc { get; set; } = firstScheduledUtc;
        public string Json { get; set; } = string.Empty;
        public long Version { get; set; }
        public bool ForceFlush { get; set; }
        public Task? Worker { get; set; }
        public TaskCompletionSource Changed { get; private set; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void SignalChange()
        {
            TaskCompletionSource previous = Changed;
            Changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            previous.TrySetResult();
        }
    }
}
