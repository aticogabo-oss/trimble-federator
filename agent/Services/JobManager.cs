using System.Collections.Concurrent;
using System.Diagnostics;
using TrimbleFederatorAgent.Models;

namespace TrimbleFederatorAgent.Services;

public class JobState
{
    private readonly object _lock = new();
    public string JobId { get; } = Guid.NewGuid().ToString("N")[..10];
    public CancellationTokenSource Cts { get; } = new();

    private string _state = "running"; // running | completed | cancelled | failed
    private string _stage = "Iniciando...";
    private int _percent;
    private int _downloaded;
    private int _skipped;
    private int _omittedDuplicates;
    private int _totalFiles;
    private string? _federatedPath;
    private string? _error;
    private Process? _activeProcess;
    private readonly List<string> _logs = [];
    private readonly List<string> _outputs = [];

    public void AddOutput(string path)
    {
        lock (_lock)
        {
            if (!_outputs.Contains(path, StringComparer.OrdinalIgnoreCase))
                _outputs.Add(path);
        }
    }

    public bool IsCancellationRequested => Cts.IsCancellationRequested;

    public void AddLog(string message)
    {
        lock (_lock)
        {
            _logs.Add($"[{DateTime.Now:HH:mm:ss}] {message}");
        }
    }

    public void SetProgress(string stage, int percent)
    {
        lock (_lock)
        {
            _stage = stage;
            _percent = Math.Clamp(percent, 0, 100);
        }
    }

    public void SetCounts(int downloaded, int skipped, int omittedDuplicates, int total)
    {
        lock (_lock)
        {
            _downloaded = downloaded;
            _skipped = skipped;
            _omittedDuplicates = omittedDuplicates;
            _totalFiles = total;
        }
    }

    public void SetActiveProcess(Process? process)
    {
        lock (_lock)
        {
            _activeProcess = process;
        }
    }

    public void Complete(string? federatedPath)
    {
        lock (_lock)
        {
            _state = "completed";
            _stage = "Completado";
            _percent = 100;
            _federatedPath = federatedPath;
        }
    }

    public void Fail(string error)
    {
        lock (_lock)
        {
            _state = "failed";
            _stage = "Error";
            _error = error;
            _logs.Add($"[{DateTime.Now:HH:mm:ss}] ERROR: {error}");
        }
    }

    public void Cancel()
    {
        Process? procToKill;
        lock (_lock)
        {
            if (_state != "running")
                return;

            _state = "cancelled";
            _stage = "Cancelado por el usuario";
            _logs.Add($"[{DateTime.Now:HH:mm:ss}] Cancelando proceso...");
            procToKill = _activeProcess;
        }

        try { Cts.Cancel(); } catch { }
        try
        {
            if (procToKill != null && !procToKill.HasExited)
                procToKill.Kill(entireProcessTree: true);
        }
        catch { }
    }

    public JobStatusDto ToDto(int sinceLogIndex = 0)
    {
        lock (_lock)
        {
            var slice = sinceLogIndex > 0 && sinceLogIndex < _logs.Count
                ? _logs.Skip(sinceLogIndex).ToList()
                : (sinceLogIndex >= _logs.Count ? [] : _logs.ToList());

            return new JobStatusDto(
                JobId,
                _state,
                _stage,
                _percent,
                _downloaded,
                _skipped,
                _omittedDuplicates,
                _totalFiles,
                _federatedPath,
                _error,
                slice,
                _outputs.ToList());
        }
    }
}

public class JobManager
{
    private readonly ConcurrentDictionary<string, JobState> _jobs = new();

    public JobState CreateJob()
    {
        var job = new JobState();
        _jobs[job.JobId] = job;
        return job;
    }

    public JobState? GetJob(string jobId) =>
        _jobs.TryGetValue(jobId, out var job) ? job : null;
}
