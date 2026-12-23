namespace MementoMori.Api.Reroll;

public readonly record struct CircuitBreakerPermit(bool CanProceed, bool IsProbe);

/// <summary>
/// Thread-safe circuit breaker shared across all concurrent reroll workers.
/// Coordinates rate-limit (HTTP 403/429) cooldowns, single-worker half-open probing,
/// short general-error backoff, and hard-abort thresholds.
/// </summary>
public sealed class RerollCircuitBreaker
{
    private const long MaxRetryAfterCapMs = 1_800_000L;
    private const int MaxCooldownJitterMs = 15_001;

    private readonly object _lock = new();
    private readonly int _maxConsecutive403;
    private readonly int _maxConsecutiveErrors;
    private readonly CancellationTokenSource _stopCts;
    private readonly ILogger _logger;
    private readonly Random _rng = new();

    private long _pausedUntilTickMs;
    private long _lastLoggedPauseUntilTickMs;
    private int _consecutiveRateLimitWaves;
    private int _consecutiveErrors;
    private bool _isTripped;
    private string? _tripReason;
    private bool _probeInFlight;
    private TaskCompletionSource<bool>? _probeGateTcs;

    public RerollCircuitBreaker(
        int maxConsecutive403,
        int maxConsecutiveErrors,
        CancellationTokenSource stopCts,
        ILogger logger)
    {
        _maxConsecutive403 = maxConsecutive403;
        _maxConsecutiveErrors = maxConsecutiveErrors;
        _stopCts = stopCts;
        _logger = logger;
    }

    public bool IsTripped
    {
        get
        {
            lock (_lock)
            {
                return _isTripped;
            }
        }
    }

    public string? TripReason
    {
        get
        {
            lock (_lock)
            {
                return _tripReason;
            }
        }
    }

    public async Task<CircuitBreakerPermit> WaitBeforeAttemptAsync(int workerNumber, CancellationToken ct)
    {
        var loggedPauseThisWait = false;
        var waitedOnProbeGate = false;

        while (!ct.IsCancellationRequested)
        {
            long sleepMs = 0;
            Task<bool>? probeGateTask = null;

            lock (_lock)
            {
                if (_isTripped || _stopCts.IsCancellationRequested)
                {
                    return new CircuitBreakerPermit(false, false);
                }

                var now = Environment.TickCount64;
                if (now < _pausedUntilTickMs)
                {
                    sleepMs = _pausedUntilTickMs - now;
                    if (!loggedPauseThisWait && _lastLoggedPauseUntilTickMs != _pausedUntilTickMs)
                    {
                        _lastLoggedPauseUntilTickMs = _pausedUntilTickMs;
                        _logger.LogInformation(
                            "Circuit breaker cooling down for {Seconds:F1}s (rate-limit waves={Waves}, consecutive errors={Errors}).",
                            sleepMs / 1000.0,
                            _consecutiveRateLimitWaves,
                            _consecutiveErrors);
                    }
                    loggedPauseThisWait = true;
                }
                else if (_consecutiveRateLimitWaves > 0)
                {
                    if (!_probeInFlight)
                    {
                        _probeInFlight = true;
                        _probeGateTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        _logger.LogInformation(
                            "Circuit breaker HALF-OPEN (wave {Waves}): worker #{Worker} running single probe attempt.",
                            _consecutiveRateLimitWaves,
                            workerNumber);
                        return new CircuitBreakerPermit(true, true);
                    }

                    _probeGateTcs ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    probeGateTask = _probeGateTcs.Task;
                }
                else if (!waitedOnProbeGate)
                {
                    return new CircuitBreakerPermit(true, false);
                }
            }

            if (sleepMs > 0)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(sleepMs), ct);
                }
                catch (OperationCanceledException)
                {
                    return new CircuitBreakerPermit(false, false);
                }
                continue;
            }

            if (probeGateTask != null)
            {
                waitedOnProbeGate = true;
                try
                {
                    var shouldContinue = await probeGateTask.WaitAsync(ct);
                    if (!shouldContinue)
                    {
                        return new CircuitBreakerPermit(false, false);
                    }
                }
                catch (OperationCanceledException)
                {
                    return new CircuitBreakerPermit(false, false);
                }
                continue;
            }

            if (waitedOnProbeGate)
            {
                var staggerMs = Math.Max(0, (workerNumber - 1) * 500 + Random.Shared.Next(100, 450));
                if (staggerMs > 0)
                {
                    try
                    {
                        await Task.Delay(staggerMs, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        return new CircuitBreakerPermit(false, false);
                    }
                }
                waitedOnProbeGate = false;
            }
        }

        return new CircuitBreakerPermit(false, false);
    }

    public void RecordResult(RerollAttemptResult result, bool isProbe)
    {
        TaskCompletionSource<bool>? gateToRelease = null;
        var gateContinue = true;

        lock (_lock)
        {
            if (_isTripped)
            {
                gateToRelease = DetachProbeGateLocked(isProbe);
                gateContinue = false;
            }
            else if (result.Success)
            {
                var wasHalfOpen = isProbe || _consecutiveRateLimitWaves > 0;
                _consecutiveRateLimitWaves = 0;
                _consecutiveErrors = 0;
                _pausedUntilTickMs = 0;

                if (wasHalfOpen)
                {
                    _logger.LogInformation(
                        "Circuit breaker CLOSED: attempt #{Attempt} succeeded; releasing workers.",
                        result.AttemptNumber);
                }

                gateToRelease = DetachProbeGateLocked(isProbe);
                gateContinue = true;
            }
            else if (result.IsRateLimited)
            {
                var now = Environment.TickCount64;
                if (!isProbe && now < _pausedUntilTickMs)
                {
                    if (result.RetryAfter is { TotalMilliseconds: > 0 } extraRetry)
                    {
                        var retryMs = Math.Min((long)Math.Ceiling(extraRetry.TotalMilliseconds), MaxRetryAfterCapMs);
                        var candidateUntil = now + retryMs;
                        if (candidateUntil > _pausedUntilTickMs)
                        {
                            _pausedUntilTickMs = candidateUntil;
                            _logger.LogWarning(
                                "Attempt #{Attempt} returned {StatusCode} with larger Retry-After; extending shared cooldown to {Seconds:F1}s.",
                                result.AttemptNumber,
                                result.HttpStatusCode,
                                retryMs / 1000.0);
                        }
                    }
                    return;
                }

                _consecutiveRateLimitWaves++;
                _consecutiveErrors++;

                if (_maxConsecutive403 > 0 && _consecutiveRateLimitWaves >= _maxConsecutive403)
                {
                    _isTripped = true;
                    _tripReason = $"Consecutive HTTP 403/429 rate-limit waves reached {_consecutiveRateLimitWaves}/{_maxConsecutive403} (last: {(int)result.HttpStatusCode!.Value} {result.HttpStatusCode} on attempt #{result.AttemptNumber}).";
                    _logger.LogError("Circuit breaker TRIPPED: {Reason}", _tripReason);
                    gateToRelease = DetachProbeGateLocked(isProbe);
                    gateContinue = false;
                    _stopCts.Cancel();
                }
                else
                {
                    var cooldownMs = ComputeRateLimitCooldownMs(result.RetryAfter);
                    _pausedUntilTickMs = now + cooldownMs;
                    _logger.LogWarning(
                        "Circuit breaker OPEN (wave {Waves}/{MaxWaves}): attempt #{Attempt} got {StatusCodeInt} {StatusCode}. Pausing all workers for {Seconds:F1}s before single-worker probe.",
                        _consecutiveRateLimitWaves,
                        _maxConsecutive403 == 0 ? "unlimited" : _maxConsecutive403.ToString(),
                        result.AttemptNumber,
                        (int)result.HttpStatusCode!.Value,
                        result.HttpStatusCode,
                        cooldownMs / 1000.0);
                    gateToRelease = DetachProbeGateLocked(isProbe);
                    gateContinue = true;
                }
            }
            else if (string.Equals(result.Error, "Cancelled", StringComparison.Ordinal))
            {
                gateToRelease = DetachProbeGateLocked(isProbe);
                gateContinue = !_isTripped && !_stopCts.IsCancellationRequested;
            }
            else
            {
                _consecutiveErrors++;
                if (_maxConsecutiveErrors > 0 && _consecutiveErrors >= _maxConsecutiveErrors)
                {
                    _isTripped = true;
                    _tripReason = $"Consecutive failed attempts reached {_consecutiveErrors}/{_maxConsecutiveErrors} (last error on attempt #{result.AttemptNumber}: {result.Error}).";
                    _logger.LogError("Circuit breaker TRIPPED: {Reason}", _tripReason);
                    gateToRelease = DetachProbeGateLocked(isProbe);
                    gateContinue = false;
                    _stopCts.Cancel();
                }
                else
                {
                    var backoffMs = _consecutiveErrors switch
                    {
                        1 => 5_000L,
                        2 => 15_000L,
                        _ => 60_000L
                    };
                    var pauseUntil = Environment.TickCount64 + backoffMs;
                    if (pauseUntil > _pausedUntilTickMs)
                    {
                        _pausedUntilTickMs = pauseUntil;
                    }

                    _logger.LogWarning(
                        "Attempt #{Attempt} failed ({Errors}/{MaxErrors}): {Error}. Shared backoff {Seconds:F0}s.",
                        result.AttemptNumber,
                        _consecutiveErrors,
                        _maxConsecutiveErrors == 0 ? "unlimited" : _maxConsecutiveErrors.ToString(),
                        result.Error,
                        backoffMs / 1000.0);
                    gateToRelease = DetachProbeGateLocked(isProbe);
                    gateContinue = true;
                }
            }
        }

        gateToRelease?.TrySetResult(gateContinue);
    }

    public void ReleaseProbeIfHeld()
    {
        TaskCompletionSource<bool>? gateToRelease;
        bool shouldContinue;

        lock (_lock)
        {
            if (!_probeInFlight)
            {
                return;
            }

            _probeInFlight = false;
            gateToRelease = _probeGateTcs;
            _probeGateTcs = null;
            shouldContinue = !_isTripped && !_stopCts.IsCancellationRequested;
        }

        gateToRelease?.TrySetResult(shouldContinue);
    }

    private TaskCompletionSource<bool>? DetachProbeGateLocked(bool isProbe)
    {
        if (!isProbe && !_probeInFlight)
        {
            return null;
        }

        _probeInFlight = false;
        var tcs = _probeGateTcs;
        _probeGateTcs = null;
        return tcs;
    }

    private long ComputeRateLimitCooldownMs(TimeSpan? retryAfter)
    {
        var baseDelayMs = _consecutiveRateLimitWaves switch
        {
            1 => 120_000L,
            2 => 300_000L,
            3 => 600_000L,
            _ => 900_000L
        };

        var jitterMs = _rng.Next(0, MaxCooldownJitterMs);
        var cooldownMs = baseDelayMs + jitterMs;

        if (retryAfter is { TotalMilliseconds: > 0 } ra)
        {
            var retryMs = Math.Min((long)Math.Ceiling(ra.TotalMilliseconds) + jitterMs, MaxRetryAfterCapMs);
            cooldownMs = Math.Max(cooldownMs, retryMs);
        }

        return Math.Min(cooldownMs, MaxRetryAfterCapMs);
    }
}
