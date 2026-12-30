using System.Collections.Concurrent;
using Injectio.Attributes;
using MementoMori.Api.Infrastructure;
using MementoMori.Api.Models;
using Microsoft.AspNetCore.SignalR;

namespace MementoMori.Api.Services;

/// <summary>
/// Tracks currently running automations per account and provides cooperative cancellation.
/// </summary>
[RegisterSingleton]
[AutoConstructor]
public partial class AutomationExecutionTracker
{
    private readonly IHubContext<JobHub> _hubContext;
    private readonly ILogger<AutomationExecutionTracker> _logger;
    private readonly IHostApplicationLifetime _hostLifetime;

    private readonly ConcurrentDictionary<long, ConcurrentDictionary<string, TrackedExecution>> _byUser = new();
    private readonly AsyncLocal<TrackedExecution?> _current = new();

    public TrackedExecution? CurrentExecution => _current.Value;

    public TrackedExecution BeginExecution(
        long userId,
        string jobType,
        string displayName,
        string source,
        CancellationToken externalToken = default,
        bool attachToAsyncLocal = true)
    {
        var userMap = _byUser.GetOrAdd(userId, _ => new ConcurrentDictionary<string, TrackedExecution>());
        var cts = CancellationTokenSource.CreateLinkedTokenSource(externalToken, _hostLifetime.ApplicationStopping);
        var previous = attachToAsyncLocal ? _current.Value : null;

        var execution = new TrackedExecution(
            this,
            userId,
            Guid.NewGuid().ToString("N"),
            jobType,
            displayName,
            source,
            cts,
            attachToAsyncLocal,
            previous);

        userMap[execution.ExecutionId] = execution;
        if (attachToAsyncLocal)
        {
            _current.Value = execution;
        }

        Broadcast(userId);
        return execution;
    }

    public void UpdateStep(
        string? executionId,
        long userId,
        string? actionKey,
        string? actionName,
        int? stepIndex = null,
        int? totalSteps = null)
    {
        if (string.IsNullOrEmpty(executionId)) return;
        if (!_byUser.TryGetValue(userId, out var userMap)) return;
        if (!userMap.TryGetValue(executionId, out var execution)) return;

        if (execution.UpdateStep(actionKey, actionName, stepIndex, totalSteps))
        {
            Broadcast(userId);
        }
    }

    public List<RunningAutomationDto> GetRunning(long userId)
    {
        if (!_byUser.TryGetValue(userId, out var userMap))
        {
            return new List<RunningAutomationDto>();
        }

        return userMap.Values
            .Select(e => e.ToDto())
            .OrderBy(d => d.StartedAtUtc)
            .ToList();
    }

    public bool RequestStop(long userId, string executionId)
    {
        if (!_byUser.TryGetValue(userId, out var userMap)) return false;
        if (!userMap.TryGetValue(executionId, out var execution)) return false;

        execution.RequestStop();
        Broadcast(userId);
        return true;
    }

    public int RequestStopAll(long userId)
    {
        if (!_byUser.TryGetValue(userId, out var userMap)) return 0;

        var count = 0;
        foreach (var execution in userMap.Values)
        {
            if (execution.RequestStop())
            {
                count++;
            }
        }

        if (count > 0)
        {
            Broadcast(userId);
        }

        return count;
    }

    internal void RemoveExecution(long userId, string executionId)
    {
        if (_byUser.TryGetValue(userId, out var userMap))
        {
            userMap.TryRemove(executionId, out _);
        }

        Broadcast(userId);
    }

    private void Broadcast(long userId)
    {
        var snapshot = GetRunning(userId);
        _ = BroadcastAsync(userId, snapshot);
    }

    private async Task BroadcastAsync(long userId, List<RunningAutomationDto> snapshot)
    {
        try
        {
            await _hubContext.Clients.Group(userId.ToString()).SendAsync("ReceiveRunningAutomations", snapshot);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to broadcast running automations for user {UserId}", userId);
        }
    }

    public sealed class TrackedExecution : IDisposable
    {
        private readonly AutomationExecutionTracker _tracker;
        private readonly CancellationTokenSource _cts;
        private readonly bool _attachToAsyncLocal;
        private readonly TrackedExecution? _previousAsyncLocal;
        private readonly object _lock = new();

        private string? _currentActionKey;
        private string? _currentActionName;
        private int? _stepIndex;
        private int? _totalSteps;
        private bool _stopRequested;
        private bool _disposed;

        internal TrackedExecution(
            AutomationExecutionTracker tracker,
            long userId,
            string executionId,
            string jobType,
            string displayName,
            string source,
            CancellationTokenSource cts,
            bool attachToAsyncLocal,
            TrackedExecution? previousAsyncLocal)
        {
            _tracker = tracker;
            UserId = userId;
            ExecutionId = executionId;
            JobType = jobType;
            DisplayName = displayName;
            Source = source;
            StartedAtUtc = DateTime.UtcNow;
            _cts = cts;
            _attachToAsyncLocal = attachToAsyncLocal;
            _previousAsyncLocal = previousAsyncLocal;
        }

        public long UserId { get; }
        public string ExecutionId { get; }
        public string JobType { get; }
        public string DisplayName { get; }
        public string Source { get; }
        public DateTime StartedAtUtc { get; }
        public CancellationToken Token => _cts.Token;

        public bool StopRequested
        {
            get
            {
                lock (_lock)
                {
                    return _stopRequested;
                }
            }
        }

        internal bool UpdateStep(string? actionKey, string? actionName, int? stepIndex, int? totalSteps)
        {
            lock (_lock)
            {
                if (_disposed) return false;
                _currentActionKey = actionKey;
                _currentActionName = actionName;
                _stepIndex = stepIndex;
                _totalSteps = totalSteps;
                return true;
            }
        }

        internal bool RequestStop()
        {
            lock (_lock)
            {
                if (_disposed) return false;
                _stopRequested = true;
            }

            try
            {
                _cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            return true;
        }

        public RunningAutomationDto ToDto()
        {
            lock (_lock)
            {
                return new RunningAutomationDto
                {
                    ExecutionId = ExecutionId,
                    JobType = JobType,
                    DisplayName = DisplayName,
                    Source = Source,
                    CurrentActionKey = _currentActionKey,
                    CurrentActionName = _currentActionName,
                    StepIndex = _stepIndex,
                    TotalSteps = _totalSteps,
                    StartedAtUtc = StartedAtUtc,
                    StopRequested = _stopRequested
                };
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
            }

            if (_attachToAsyncLocal)
            {
                _tracker._current.Value = _previousAsyncLocal;
            }

            _tracker.RemoveExecution(UserId, ExecutionId);

            try
            {
                _cts.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }
}
