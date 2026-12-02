using System.Text.Json;

namespace CodeVisor.Core.Persistence;

public sealed class WorkspaceStateException(string message, Exception? inner = null)
    : Exception(message, inner);

public sealed class WorkspaceProjectState
{
    public int SchemaVersion { get; set; } = 1;
    public Guid ProjectId { get; set; }
    public Dictionary<Guid, MethodWorkspaceState> Methods { get; set; } = [];

    public static WorkspaceProjectState Create(Guid projectId)
        => new() { ProjectId = projectId };

    public MethodWorkspaceState GetMethod(Guid methodId)
    {
        if (methodId == Guid.Empty)
            throw new ArgumentException("A method must have an ID.", nameof(methodId));
        if (!Methods.TryGetValue(methodId, out MethodWorkspaceState? state))
        {
            state = new MethodWorkspaceState();
            Methods.Add(methodId, state);
        }
        return state;
    }
}

public sealed class MethodWorkspaceState
{
    public WorkspacePoint ViewportLocation { get; set; }
    public double ViewportZoom { get; set; } = 1;
    public Dictionary<Guid, WorkspacePoint> NodePositions { get; set; } = [];
}

public readonly record struct WorkspacePoint(double X, double Y);

public sealed class WorkspaceStateSaveFailedEventArgs(
    Guid projectId,
    Exception exception) : EventArgs
{
    public Guid ProjectId { get; } = projectId;
    public Exception Exception { get; } = exception;
}

public sealed class WorkspaceStateStore : IAsyncDisposable
{
    public static readonly TimeSpan DefaultQuietPeriod = TimeSpan.FromSeconds(1.75);
    public static readonly TimeSpan DefaultMaximumWait = TimeSpan.FromSeconds(10);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _gate = new();
    private readonly Dictionary<Guid, PendingWrite> _pending = [];
    private readonly Dictionary<Guid, Exception> _errors = [];
    private readonly TimeSpan _quietPeriod;
    private readonly TimeSpan _maximumWait;
    private TaskCompletionSource _changed = NewSignal();
    private Task? _worker;
    private bool _disposed;

    public string DirectoryPath { get; }
    public event EventHandler<WorkspaceStateSaveFailedEventArgs>? SaveFailed;

    public WorkspaceStateStore(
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

    public static WorkspaceStateStore CreateDefault()
    {
        string directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodeVisor",
            "Workspace");
        return new WorkspaceStateStore(directory);
    }

    public string GetPath(Guid projectId)
        => Path.Combine(DirectoryPath, $"{projectId:N}.workspace.json");

    public WorkspaceProjectState Load(Guid projectId)
    {
        string path = GetPath(projectId);
        if (!File.Exists(path))
            return WorkspaceProjectState.Create(projectId);

        try
        {
            WorkspaceProjectState state = JsonSerializer.Deserialize<WorkspaceProjectState>(
                File.ReadAllText(path),
                JsonOptions) ?? throw new WorkspaceStateException("The workspace cache is empty.");
            Validate(state, projectId);
            return state;
        }
        catch (WorkspaceStateException)
        {
            throw;
        }
        catch (JsonException exception)
        {
            throw new WorkspaceStateException("The workspace cache contains invalid JSON.", exception);
        }
        catch (IOException exception)
        {
            throw new WorkspaceStateException("The workspace cache could not be read.", exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new WorkspaceStateException("The workspace cache could not be read.", exception);
        }
    }

    public void Schedule(WorkspaceProjectState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Validate(state, state.ProjectId);
        string json = JsonSerializer.Serialize(state, JsonOptions);
        DateTime now = DateTime.UtcNow;

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_pending.TryGetValue(state.ProjectId, out PendingWrite? pending))
            {
                pending = new PendingWrite(now);
                _pending.Add(state.ProjectId, pending);
            }

            pending.Json = json;
            pending.LastChangedUtc = now;
            pending.Version++;
            _errors.Remove(state.ProjectId);
            SignalLocked();
            if (_worker is null || _worker.IsCompleted)
                _worker = Task.Run(ProcessAsync);
        }
    }

    public async Task FlushAsync()
    {
        while (true)
        {
            Task? worker;
            lock (_gate)
            {
                foreach (PendingWrite pending in _pending.Values)
                    pending.ForceFlush = true;
                SignalLocked();
                worker = _worker;
                if (worker is null && _pending.Count > 0)
                    _worker = worker = Task.Run(ProcessAsync);
            }

            if (worker is null)
                break;

            await worker;
        }

        Exception[] errors;
        lock (_gate)
        {
            errors = [.. _errors.Values];
            _errors.Clear();
        }
        if (errors.Length > 0)
            throw new AggregateException("One or more workspace-state saves failed.", errors);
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
        }
    }

    private async Task ProcessAsync()
    {
        while (true)
        {
            Guid projectId = Guid.Empty;
            string? json = null;
            long version = 0;
            TimeSpan delay;
            Task? changed = null;

            lock (_gate)
            {
                if (_pending.Count == 0)
                {
                    _worker = null;
                    return;
                }

                DateTime now = DateTime.UtcNow;
                KeyValuePair<Guid, PendingWrite> due = _pending
                    .OrderBy(pair => pair.Value.FirstScheduledUtc)
                    .FirstOrDefault(pair => pair.Value.ForceFlush ||
                        Min(pair.Value.LastChangedUtc + _quietPeriod,
                            pair.Value.FirstScheduledUtc + _maximumWait) <= now);

                if (due.Value is not null)
                {
                    projectId = due.Key;
                    json = due.Value.Json;
                    version = due.Value.Version;
                    delay = TimeSpan.Zero;
                }
                else
                {
                    DateTime nextDue = _pending.Values
                        .Select(pending => pending.ForceFlush
                            ? now
                            : Min(pending.LastChangedUtc + _quietPeriod,
                                pending.FirstScheduledUtc + _maximumWait))
                        .Min();
                    delay = nextDue - now;
                    changed = _changed.Task;
                }
            }

            if (delay > TimeSpan.Zero)
            {
                await Task.WhenAny(Task.Delay(delay), changed!);
                continue;
            }

            try
            {
                string snapshotJson = json
                    ?? throw new InvalidOperationException("A due workspace save must have a snapshot.");
                await Task.Run(() => SaveAtomically(snapshotJson, GetPath(projectId)));
            }
            catch (WorkspaceStateException exception)
            {
                lock (_gate)
                {
                    _pending.Remove(projectId);
                    _errors[projectId] = exception;
                }
                SaveFailed?.Invoke(this, new WorkspaceStateSaveFailedEventArgs(projectId, exception));
                continue;
            }

            lock (_gate)
            {
                if (!_pending.TryGetValue(projectId, out PendingWrite? pending))
                    continue;

                if (pending.Version == version)
                    _pending.Remove(projectId);
                else
                    pending.FirstScheduledUtc = DateTime.UtcNow;
            }
        }
    }

    private void SaveAtomically(string json, string path)
    {
        string? directory = Path.GetDirectoryName(path);
        string tempPath = path + ".tmp";
        try
        {
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);
            File.WriteAllText(tempPath, json);
            if (File.Exists(path))
                File.Replace(tempPath, path, null);
            else
                File.Move(tempPath, path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Exception reportedException = exception;
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch (Exception cleanupException) when (
                cleanupException is IOException or UnauthorizedAccessException)
            {
                reportedException = new AggregateException(exception, cleanupException);
            }
            throw new WorkspaceStateException(
                "The workspace cache could not be saved.",
                reportedException);
        }
    }

    private static void Validate(WorkspaceProjectState state, Guid projectId)
    {
        if (state.SchemaVersion != 1 ||
            state.ProjectId != projectId ||
            state.Methods is null)
            throw new WorkspaceStateException("The workspace cache does not match this project.");

        foreach (MethodWorkspaceState? method in state.Methods.Values)
        {
            if (method is null ||
                method.NodePositions is null ||
                !IsValid(method.ViewportLocation) ||
                !double.IsFinite(method.ViewportZoom) ||
                method.ViewportZoom <= 0 ||
                method.NodePositions.Values.Any(position => !IsValid(position)))
                throw new WorkspaceStateException("The workspace cache contains invalid layout values.");
        }
    }

    private static bool IsValid(WorkspacePoint point)
        => double.IsFinite(point.X) && double.IsFinite(point.Y);

    private static DateTime Min(DateTime left, DateTime right)
        => left <= right ? left : right;

    private static TaskCompletionSource NewSignal()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void SignalLocked()
    {
        TaskCompletionSource previous = _changed;
        _changed = NewSignal();
        previous.TrySetResult();
    }

    private sealed class PendingWrite(DateTime firstScheduledUtc)
    {
        public DateTime FirstScheduledUtc { get; set; } = firstScheduledUtc;
        public DateTime LastChangedUtc { get; set; } = firstScheduledUtc;
        public string Json { get; set; } = string.Empty;
        public long Version { get; set; }
        public bool ForceFlush { get; set; }
    }
}
