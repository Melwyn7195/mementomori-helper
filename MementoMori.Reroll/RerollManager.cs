using System.Collections.Concurrent;
using System.Text;
using MementoMori.Api.Reroll;
using MementoMori.Ortega.Share.Enums;
using MementoMori.Ortega.Share.Master.Data;
using Newtonsoft.Json;
using static MementoMori.Ortega.Share.Masters;

namespace MementoMori.Reroll;

public sealed record StartRerollRequest(
    long WorldId = RerollOptions.DefaultWorldId,
    string TargetSpec = RerollOptions.DefaultTargetSpec,
    string? NearMissSpec = null,
    int Concurrency = 1,
    int MaxAttempts = 0,
    int DelayMs = RerollOptions.DefaultDelayMs,
    int JitterMs = RerollOptions.DefaultJitterMs,
    int MaxConsecutive403 = RerollOptions.DefaultMaxConsecutive403,
    int MaxConsecutiveErrors = RerollOptions.DefaultMaxConsecutiveErrors,
    bool TestLink = false,
    string? OutputPath = "reroll-hits.jsonl");

public sealed record RerollLogEntry(DateTimeOffset Timestamp, string Level, string Category, string Message);

public sealed record RerollAttemptSummaryDto(
    int AttemptNumber,
    bool Success,
    string MatchType,
    long WorldId,
    long UserId,
    long PlayerId,
    bool Linked,
    bool LinkVerified,
    double ElapsedSeconds,
    int HttpRequestCount,
    int PlatinumGachaPulls,
    string? Error,
    List<string> PulledSrs);

public sealed class RerollManager
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<RerollManager> _logger;
    private readonly object _stateLock = new();
    private readonly ConcurrentQueue<RerollLogEntry> _logs = new();
    private readonly List<RerollAttemptSummaryDto> _recentAttempts = new();
    private readonly List<LinkedAccountOutputRecord> _matchedAccounts = new();

    private CancellationTokenSource? _runCts;
    private Task? _runTask;

    public bool MasterReady { get; private set; }
    public bool MasterSyncing { get; private set; }
    public string? MasterError { get; private set; }

    public bool IsRunning => _runTask is { IsCompleted: false };
    public DateTimeOffset? StartedAtUtc { get; private set; }
    public DateTimeOffset? FinishedAtUtc { get; private set; }
    public int? LastExitCode { get; private set; }
    public string? LastError { get; private set; }
    public StartRerollRequest? ActiveConfig { get; private set; }

    private int _totalAttempts;
    private int _successAttempts;
    private int _errorAttempts;
    private int _targetHits;
    private int _nearMissHits;
    private int _testLinkHits;
    private double _totalElapsedSeconds;

    public RerollManager(IServiceProvider serviceProvider, ILogger<RerollManager> logger)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    public bool TryBeginMasterSync()
    {
        lock (_stateLock)
        {
            if (MasterSyncing || IsRunning)
            {
                return false;
            }

            MasterSyncing = true;
            MasterReady = false;
            MasterError = null;
            return true;
        }
    }

    public void SetMasterSyncState(bool syncing, bool ready, string? error = null)
    {
        lock (_stateLock)
        {
            MasterSyncing = syncing;
            MasterReady = ready;
            MasterError = error;
        }
    }

    public void AddLog(string level, string category, string message)
    {
        _logs.Enqueue(new RerollLogEntry(DateTimeOffset.UtcNow, level, category, message));
        while (_logs.Count > 300)
        {
            _logs.TryDequeue(out _);
        }
    }

    public (bool Started, string? Error) Start(StartRerollRequest request)
    {
        lock (_stateLock)
        {
            if (!MasterReady)
            {
                return (false, MasterSyncing ? "Master data is still syncing. Please wait a moment." : $"Master data failed to load: {MasterError}");
            }

            if (IsRunning)
            {
                return (false, "A reroll run is already in progress.");
            }

            RerollOptions options;
            try
            {
                options = RerollOptions.Create(
                    worldId: request.WorldId,
                    delayMs: request.DelayMs,
                    jitterMs: request.JitterMs,
                    targetSpec: request.TargetSpec,
                    nearMissSpec: request.NearMissSpec,
                    maxAttempts: request.MaxAttempts,
                    concurrency: request.Concurrency,
                    maxConsecutive403: request.MaxConsecutive403,
                    maxConsecutiveErrors: request.MaxConsecutiveErrors,
                    testLink: request.TestLink,
                    outputPath: request.OutputPath);

                var enTexts = RerollOptions.LoadEnglishTextMap();
                RerollOptions.ParseTargetRule(options.TargetSpec, enTexts);
                if (!string.IsNullOrWhiteSpace(options.NearMissSpec))
                {
                    RerollOptions.ParseTargetRule(options.NearMissSpec, enTexts);
                }

                var timeServerId = options.WorldId / 1000;
                if (TimeServerTable.GetById(timeServerId) == null)
                {
                    return (false, $"Unknown world {options.WorldId}: TimeServerId {timeServerId} not found.");
                }
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }

            _totalAttempts = 0;
            _successAttempts = 0;
            _errorAttempts = 0;
            _targetHits = 0;
            _nearMissHits = 0;
            _testLinkHits = 0;
            _totalElapsedSeconds = 0;
            _recentAttempts.Clear();
            LastError = null;
            LastExitCode = null;
            FinishedAtUtc = null;
            StartedAtUtc = DateTimeOffset.UtcNow;
            ActiveConfig = request;

            _runCts = new CancellationTokenSource();
            var ct = _runCts.Token;

            _runTask = Task.Run(async () =>
            {
                try
                {
                    var runner = _serviceProvider.GetRequiredService<RerollRunner>();
                    var exitCode = await runner.RunAsync(options, ct, OnAttemptCompleted);
                    lock (_stateLock)
                    {
                        LastExitCode = exitCode;
                        FinishedAtUtc = DateTimeOffset.UtcNow;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Reroll run failed");
                    lock (_stateLock)
                    {
                        LastExitCode = 1;
                        LastError = ex.Message;
                        FinishedAtUtc = DateTimeOffset.UtcNow;
                    }
                }
            }, CancellationToken.None);

            return (true, null);
        }
    }

    public bool Stop()
    {
        lock (_stateLock)
        {
            if (!IsRunning || _runCts == null) return false;
            _runCts.Cancel();
            return true;
        }
    }

    public void ClearMatchedAccounts()
    {
        lock (_stateLock)
        {
            _matchedAccounts.Clear();
        }
    }

    public string ExportMatchedAccountsJsonl()
    {
        List<LinkedAccountOutputRecord> snapshot;
        lock (_stateLock)
        {
            snapshot = _matchedAccounts.ToList();
        }

        var sb = new StringBuilder();
        foreach (var record in snapshot)
        {
            sb.AppendLine(JsonConvert.SerializeObject(record));
        }
        return sb.ToString();
    }

    public object GetStatusSnapshot()
    {
        lock (_stateLock)
        {
            var avgElapsed = _totalAttempts > 0 ? Math.Round(_totalElapsedSeconds / _totalAttempts, 2) : 0;
            return new
            {
                masterSyncing = MasterSyncing,
                masterReady = MasterReady,
                masterError = MasterError,
                isRunning = IsRunning,
                startedAtUtc = StartedAtUtc,
                finishedAtUtc = FinishedAtUtc,
                lastExitCode = LastExitCode,
                lastError = LastError,
                activeConfig = ActiveConfig,
                stats = new
                {
                    totalAttempts = _totalAttempts,
                    successAttempts = _successAttempts,
                    errorAttempts = _errorAttempts,
                    targetHits = _targetHits,
                    nearMissHits = _nearMissHits,
                    testLinkHits = _testLinkHits,
                    averageElapsedSeconds = avgElapsed
                },
                recentAttempts = _recentAttempts.ToList(),
                matchedAccounts = _matchedAccounts.ToList(),
                logs = _logs.ToArray().Reverse().Take(150).Reverse().ToList()
            };
        }
    }

    public object GetMetadata()
    {
        if (!MasterReady)
        {
            return new { ready = false, characters = Array.Empty<object>(), timeServers = Array.Empty<object>() };
        }

        var enTexts = RerollOptions.LoadEnglishTextMap();
        var eligible = (CharacterTable.GetArray() ?? Array.Empty<CharacterMB>())
            .Where(c => c.IsIgnore != true
                && !c.IsCollaborationCharacter
                && c.RarityFlags >= CharacterRarityFlags.SR)
            .Select(c => new
            {
                Character = c,
                DisplayName = RerollOptions.GetEnglishName(c, enTexts)
            })
            .Where(x => !string.IsNullOrWhiteSpace(x.DisplayName))
            .ToList();

        var nameCounts = eligible
            .GroupBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        var characters = eligible
            .Select(x =>
            {
                var isDuplicate = nameCounts[x.DisplayName] > 1;
                return new
                {
                    id = x.Character.Id,
                    name = isDuplicate
                        ? $"{x.DisplayName} [{x.Character.ElementType}] #{x.Character.Id}"
                        : x.DisplayName,
                    value = isDuplicate
                        ? x.Character.Id.ToString()
                        : x.DisplayName,
                    rarity = x.Character.RarityFlags.ToString(),
                    element = x.Character.ElementType.ToString()
                };
            })
            .OrderBy(c => c.name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var timeServers = (TimeServerTable.GetArray() ?? Array.Empty<TimeServerMB>())
            .Select(ts => new
            {
                id = ts.Id,
                name = ts.Name,
                defaultWorldId = ts.Id * 1000 + 1,
                countries = ts.CountryCodeList ?? Array.Empty<string>()
            })
            .OrderBy(ts => ts.id)
            .ToList();

        return new { ready = true, characters, timeServers };
    }

    private void OnAttemptCompleted(RerollAttemptResult result)
    {
        lock (_stateLock)
        {
            _totalAttempts++;
            _totalElapsedSeconds += result.Elapsed.TotalSeconds;

            if (result.Success) _successAttempts++;
            else _errorAttempts++;

            switch (result.MatchType)
            {
                case RerollMatchType.Target:
                    _targetHits++;
                    break;
                case RerollMatchType.NearMiss:
                    _nearMissHits++;
                    break;
                case RerollMatchType.TestLink:
                    _testLinkHits++;
                    break;
            }

            var pulledSrs = result.PulledSrs
                .Select(s => $"{s.Name} x{s.TotalCopies}")
                .ToList();

            _recentAttempts.Insert(0, new RerollAttemptSummaryDto(
                result.AttemptNumber,
                result.Success,
                result.MatchType.ToString(),
                result.WorldId,
                result.UserId,
                result.PlayerId,
                result.Linked,
                result.LinkVerified,
                Math.Round(result.Elapsed.TotalSeconds, 2),
                result.HttpRequestCount,
                result.PlatinumGachaPulls,
                result.Error,
                pulledSrs));

            if (_recentAttempts.Count > 100)
            {
                _recentAttempts.RemoveRange(100, _recentAttempts.Count - 100);
            }

            if (result.Linked && !string.IsNullOrEmpty(result.LinkPassword))
            {
                _matchedAccounts.Insert(0, new LinkedAccountOutputRecord
                {
                    TimestampUtc = DateTimeOffset.UtcNow,
                    MatchType = result.MatchType.ToString(),
                    WorldId = result.WorldId,
                    UserId = result.UserId,
                    PlayerId = result.PlayerId,
                    ClientKey = result.ClientKey,
                    LinkPassword = result.LinkPassword,
                    LinkVerified = result.LinkVerified,
                    AttemptNumber = result.AttemptNumber,
                    ElapsedSeconds = Math.Round(result.Elapsed.TotalSeconds, 2),
                    HttpRequestCount = result.HttpRequestCount,
                    PlatinumPulls = result.PlatinumGachaPulls,
                    TargetCounts = result.TargetSummaries.ToDictionary(t => t.Name, t => t.TotalCopies),
                    PulledSrs = pulledSrs
                });
            }
        }
    }
}

public sealed class RerollUiLoggerProvider : ILoggerProvider
{
    private readonly RerollManager _manager;

    public RerollUiLoggerProvider(RerollManager manager)
    {
        _manager = manager;
    }

    public ILogger CreateLogger(string categoryName) => new RerollUiLogger(categoryName, _manager);

    public void Dispose() { }

    private sealed class RerollUiLogger : ILogger
    {
        private readonly string _shortCategory;
        private readonly bool _isAspNetCore;
        private readonly RerollManager _manager;

        public RerollUiLogger(string categoryName, RerollManager manager)
        {
            var lastDot = categoryName.LastIndexOf('.');
            _shortCategory = lastDot >= 0 ? categoryName[(lastDot + 1)..] : categoryName;
            _isAspNetCore = categoryName.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal);
            _manager = manager;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) =>
            _isAspNetCore ? logLevel >= LogLevel.Warning : logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var msg = formatter(state, exception);
            if (exception != null)
            {
                msg = $"{msg} ({FormatExceptionMessage(exception)})";
            }
            _manager.AddLog(logLevel.ToString(), _shortCategory, msg);
        }

        private static string FormatExceptionMessage(Exception ex)
        {
            var messages = new List<string>();
            for (var current = ex; current != null; current = current.InnerException)
            {
                if (!string.IsNullOrWhiteSpace(current.Message) &&
                    !messages.Contains(current.Message, StringComparer.Ordinal))
                {
                    messages.Add(current.Message);
                }
            }

            return messages.Count > 0 ? string.Join(" -> ", messages) : ex.GetType().Name;
        }
    }
}
