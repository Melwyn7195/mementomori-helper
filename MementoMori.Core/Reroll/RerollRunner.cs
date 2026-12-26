using System.Collections.Concurrent;
using System.Diagnostics;
using MementoMori.Api.Infrastructure;
using MementoMori.Api.Services;
using MementoMori.Ortega.Share.Data.ApiInterface.Auth;
using MementoMori.Ortega.Share.Master.Data;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MementoMori.Api.Reroll;

[RegisterSingleton]
[AutoConstructor]
public partial class RerollRunner
{
    private readonly IServiceProvider _serviceProvider;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly VersionService _versionService;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<RerollRunner> _logger;

    private readonly SemaphoreSlim _outputLock = new(1, 1);

    public async Task<int> RunAsync(RerollOptions options, CancellationToken cancellationToken, Action<RerollAttemptResult>? onAttemptCompleted = null)
    {
        if (CharacterTable.Count() == 0 || QuestTable.Count() == 0 || TimeServerTable.Count() == 0)
        {
            _logger.LogError("Master data tables are not loaded. Cannot start reroller.");
            return 1;
        }

        var enTexts = RerollOptions.LoadEnglishTextMap();
        var targetRule = RerollOptions.ParseTargetRule(options.TargetSpec, enTexts);
        var nearMissRule = string.IsNullOrWhiteSpace(options.NearMissSpec)
            ? null
            : RerollOptions.ParseTargetRule(options.NearMissSpec, enTexts);

        var timeServerId = options.WorldId / 1000;
        var timeServer = TimeServerTable.GetById(timeServerId);
        if (timeServer == null)
        {
            _logger.LogError("Unknown world {WorldId}: TimeServerId {TimeServerId} not found in TimeServerTable.", options.WorldId, timeServerId);
            return 1;
        }

        var authToken = await FetchAuthTokenAsync(cancellationToken);
        if (authToken == 0)
        {
            _logger.LogError("Failed to fetch AuthToken from AuthTokenData.json.");
            return 1;
        }

        _logger.LogInformation("=== MementoMori Headless Reroller ===");
        _logger.LogInformation("WorldId={WorldId} (TimeServer={TimeServerName}, Countries=[{Countries}]), AppVersion={AppVersion}",
            options.WorldId, timeServer.Name, string.Join(",", timeServer.CountryCodeList ?? Array.Empty<string>()), _versionService.AppVersion);
        _logger.LogInformation("AuthBaseMinDelayMs=0ms (unrestricted), GameApiDelayMs={DelayMs}ms (per-worker, +0..{JitterMs}ms jitter), MaxAttempts={MaxAttempts}, Concurrency={Concurrency}, TestLink={TestLink}, Output={Output}",
            options.DelayMs, options.JitterMs, options.MaxAttempts == 0 ? "Unlimited" : options.MaxAttempts.ToString(), options.Concurrency, options.TestLink, options.OutputPath ?? "(none)");
        _logger.LogInformation("CircuitBreaker: MaxConsecutive403={Max403}, MaxConsecutiveErrors={MaxErrors}",
            options.MaxConsecutive403 == 0 ? "Disabled" : options.MaxConsecutive403.ToString(),
            options.MaxConsecutiveErrors == 0 ? "Disabled" : options.MaxConsecutiveErrors.ToString());
        _logger.LogInformation("Target rule: {TargetRule}", targetRule.Describe());
        if (nearMissRule != null)
            _logger.LogInformation("Near-miss rule: {NearMissRule}", nearMissRule.Describe());

        var totalSw = Stopwatch.StartNew();
        using var stopOnHitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var circuitBreaker = new RerollCircuitBreaker(options.MaxConsecutive403, options.MaxConsecutiveErrors, stopOnHitCts, _logger);
        var results = new ConcurrentBag<RerollAttemptResult>();
        var nextAttempt = 0;
        var totalAuthBaseRequests = 0;

        var workerCount = options.MaxAttempts > 0
            ? Math.Min(options.Concurrency, options.MaxAttempts)
            : options.Concurrency;

        var workers = Enumerable.Range(0, workerCount).Select(workerIdx => Task.Run(async () =>
        {
            if (workerIdx > 0 && options.DelayMs > 0)
            {
                try
                {
                    await Task.Delay(workerIdx * 800, stopOnHitCts.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }

            while (!stopOnHitCts.Token.IsCancellationRequested)
            {
                var permit = await circuitBreaker.WaitBeforeAttemptAsync(workerIdx + 1, stopOnHitCts.Token);
                if (!permit.CanProceed)
                {
                    break;
                }

                try
                {
                    var attempt = Interlocked.Increment(ref nextAttempt);
                    if (options.MaxAttempts > 0 && attempt > options.MaxAttempts)
                    {
                        break;
                    }

                    await using var scope = _serviceProvider.CreateAsyncScope();
                    var nm = scope.ServiceProvider.GetRequiredService<NetworkManager>();
                    var session = new RerollSession(
                        nm,
                        _versionService,
                        _loggerFactory.CreateLogger<RerollSession>(),
                        enTexts);

                    var queryRates = attempt == 1;
                    var result = await session.RunAsync(attempt, authToken, options, targetRule, nearMissRule, queryRates, null, null, stopOnHitCts.Token);
                    Interlocked.Add(ref totalAuthBaseRequests, nm.MoriHttpClientHandler.AuthBaseRequestCount);

                    if (result.Linked && !string.IsNullOrEmpty(result.LinkPassword))
                    {
                        if (!result.LinkVerified)
                        {
                            var (comebackVerified, comebackAuthBaseRequests) = await VerifyComebackReadOnlyAsync(result.WorldId, result.UserId, result.LinkPassword, authToken, options.DelayMs, options.JitterMs, null, null);
                            Interlocked.Add(ref totalAuthBaseRequests, comebackAuthBaseRequests);
                            if (comebackVerified)
                            {
                                result = new RerollAttemptResult
                                {
                                    AttemptNumber = result.AttemptNumber,
                                    Success = result.Success,
                                    Error = result.Error,
                                    HttpStatusCode = result.HttpStatusCode,
                                    RetryAfter = result.RetryAfter,
                                    MatchType = result.MatchType,
                                    WorldId = result.WorldId,
                                    UserId = result.UserId,
                                    PlayerId = result.PlayerId,
                                    ClientKey = result.ClientKey,
                                    LinkPassword = result.LinkPassword,
                                    Linked = result.Linked,
                                    LinkVerified = true,
                                    Elapsed = result.Elapsed,
                                    HttpRequestCount = result.HttpRequestCount,
                                    TutorialGachaPulls = result.TutorialGachaPulls,
                                    PlatinumGachaPulls = result.PlatinumGachaPulls,
                                    CharacterCounts = result.CharacterCounts,
                                    TargetSummaries = result.TargetSummaries,
                                    PulledSrs = result.PulledSrs,
                                    PlatinumRates = result.PlatinumRates,
                                    ResourcesBeforePlatinum = result.ResourcesBeforePlatinum,
                                    ResourcesAfterPlatinum = result.ResourcesAfterPlatinum
                                };
                            }
                        }

                        if (!string.IsNullOrWhiteSpace(options.OutputPath))
                        {
                            await AppendOutputJsonLineAsync(options.OutputPath, result);
                        }
                    }

                    results.Add(result);
                    onAttemptCompleted?.Invoke(result);
                    circuitBreaker.RecordResult(result, permit.IsProbe);

                    if (result.MatchType == RerollMatchType.Target)
                    {
                        _logger.LogInformation("TARGET HIT on attempt #{Attempt} (worker #{Worker})! Stopping remaining workers.", attempt, workerIdx + 1);
                        stopOnHitCts.Cancel();
                        break;
                    }

                    if (circuitBreaker.IsTripped)
                    {
                        break;
                    }
                }
                finally
                {
                    if (permit.IsProbe)
                    {
                        circuitBreaker.ReleaseProbeIfHeld();
                    }
                }
            }
        }, CancellationToken.None)).ToList();

        try
        {
            await Task.WhenAll(workers);
        }
        catch (OperationCanceledException)
        {
            // Expected on Ctrl+C, TargetHit, or CircuitBreaker cancellation
        }

        totalSw.Stop();
        var ordered = results.OrderBy(r => r.AttemptNumber).ToList();
        PrintSummary(ordered, totalSw.Elapsed, totalAuthBaseRequests, circuitBreaker.TripReason);

        if (circuitBreaker.IsTripped) return 2;
        if (ordered.Count == 0) return 1;
        if (options.MaxAttempts == 1 && ordered.Any(r => !r.Success)) return 1;
        if (ordered.All(r => !r.Success)) return 1;
        return 0;
    }

    private async Task<int> FetchAuthTokenAsync(CancellationToken ct)
    {
        var client = _httpClientFactory.CreateClient();
        var url = $"https://list.moonheart.dev/d/public/mmtm/AddressableLocalAssets/ScriptableObjects/AuthToken/AuthTokenData.json?v={DateTimeOffset.Now.ToUnixTimeSeconds()}";
        var json = await client.GetStringAsync(url, ct);
        return JObject.Parse(json)["_authToken"]?.Value<int>() ?? 0;
    }

    private async Task<(bool Verified, int AuthBaseRequests)> VerifyComebackReadOnlyAsync(long worldId, long userId, string password, int authToken, int delayMs, int jitterMs, SharedRequestThrottle? authBaseThrottle, SharedRequestThrottle? gameApiThrottle)
    {
        await using var scope = _serviceProvider.CreateAsyncScope();
        var nm = scope.ServiceProvider.GetRequiredService<NetworkManager>();
        try
        {
            nm.ConfigureRequestDelay(delayMs, jitterMs, authBaseThrottle, gameApiThrottle);

            var timeServerMb = TimeServerTable.GetById(worldId / 1000);
            var countryCode = timeServerMb != null
                ? RerollSession.BuildCountryCandidates(timeServerMb)[0]
                : "SG";

            var tempUser = await nm.SendRequest<CreateUserRequest, CreateUserResponse>(new CreateUserRequest
            {
                AdverisementId = Guid.NewGuid().ToString("D"),
                AppVersion = _versionService.AppVersion,
                CountryCode = countryCode,
                DeviceToken = string.Empty,
                ModelName = "API",
                DisplayLanguage = LanguageType.enUS,
                OSVersion = "Windows 10",
                SteamTicket = string.Empty,
                AuthToken = authToken
            });

            var comebackData = await nm.SendRequest<GetComebackUserDataRequest, GetComebackUserDataResponse>(new GetComebackUserDataRequest
            {
                FromUserId = tempUser.UserId,
                Password = password,
                SnsType = SnsType.OrtegaId,
                UserId = userId,
                AuthToken = authToken
            });

            var verified = !string.IsNullOrEmpty(comebackData.OneTimeToken);
            _logger.LogInformation("Read-only auth/getComebackUserData verification for UserId={UserId}: Verified={Verified}", userId, verified);
            return (verified, nm.MoriHttpClientHandler.AuthBaseRequestCount);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Read-only auth/getComebackUserData verification failed for UserId={UserId}", userId);
            return (false, nm.MoriHttpClientHandler.AuthBaseRequestCount);
        }
    }

    private async Task AppendOutputJsonLineAsync(string outputPath, RerollAttemptResult result)
    {
        var record = new LinkedAccountOutputRecord
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            MatchType = result.MatchType.ToString(),
            WorldId = result.WorldId,
            UserId = result.UserId,
            PlayerId = result.PlayerId,
            ClientKey = result.ClientKey,
            LinkPassword = result.LinkPassword ?? string.Empty,
            LinkVerified = result.LinkVerified,
            AttemptNumber = result.AttemptNumber,
            ElapsedSeconds = Math.Round(result.Elapsed.TotalSeconds, 2),
            HttpRequestCount = result.HttpRequestCount,
            PlatinumPulls = result.PlatinumGachaPulls,
            TargetCounts = result.TargetSummaries.ToDictionary(s => s.Name, s => s.TotalCopies),
            PulledSrs = result.PulledSrs.Select(s => $"{s.Name} x{s.TotalCopies}").ToList()
        };

        var line = JsonConvert.SerializeObject(record) + Environment.NewLine;
        var fullPath = Path.GetFullPath(outputPath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        await _outputLock.WaitAsync();
        try
        {
            await File.AppendAllTextAsync(fullPath, line);
            _logger.LogInformation("Appended linked account to {Path}", fullPath);
        }
        finally
        {
            _outputLock.Release();
        }
    }

    private void PrintSummary(List<RerollAttemptResult> results, TimeSpan totalElapsed, int authBaseRequestCount, string? tripReason)
    {
        var succeeded = results.Count(r => r.Success);
        var failed = results.Count - succeeded;
        var avgSec = results.Count > 0 ? results.Average(r => r.Elapsed.TotalSeconds) : 0;

        Console.WriteLine();
        Console.WriteLine("=== Reroll Run Summary ===");
        Console.WriteLine($"Attempts: {results.Count} (Succeeded: {succeeded}, Failed: {failed})");
        Console.WriteLine($"Total Wall-Clock Time: {totalElapsed.TotalSeconds:F2}s ({totalElapsed:mm\\:ss\\.ff}), Avg/Attempt: {avgSec:F2}s, AuthBaseRequests: {authBaseRequestCount}");
        if (!string.IsNullOrWhiteSpace(tripReason))
        {
            Console.WriteLine($"Circuit Breaker Tripped: {tripReason}");
        }

        foreach (var r in results)
        {
            var avgSpacingMs = r.HttpRequestCount > 1 ? r.Elapsed.TotalMilliseconds / (r.HttpRequestCount - 1) : 0;
            Console.WriteLine(
                $"Attempt #{r.AttemptNumber}: Success={r.Success}, Match={r.MatchType}, Elapsed={r.Elapsed.TotalSeconds:F2}s, " +
                $"HttpRequests={r.HttpRequestCount} (avg {avgSpacingMs:F0}ms/req), TutorialPulls={r.TutorialGachaPulls}, PlatinumPulls={r.PlatinumGachaPulls}");
            if (!r.Success)
            {
                Console.WriteLine($"  Error: {r.Error}");
            }
            if (r.ResourcesBeforePlatinum != null)
            {
                Console.WriteLine($"  Resources BEFORE Platinum: {r.ResourcesBeforePlatinum.Format()}");
            }
            if (r.ResourcesAfterPlatinum != null)
            {
                Console.WriteLine($"  Resources AFTER Platinum:  {r.ResourcesAfterPlatinum.Format()}");
            }
            if (r.Linked)
            {
                Console.WriteLine($"  Linked Account -> Link ID (UserId): {r.UserId} | Link Password: {r.LinkPassword} | PlayerId: {r.PlayerId} | ClientKey: {r.ClientKey} | Verified: {r.LinkVerified}");
            }
            if (r.TargetSummaries.Count > 0)
            {
                Console.WriteLine($"  Targets: {string.Join(", ", r.TargetSummaries.Select(t => $"{t.Name}={t.TotalCopies}"))}");
            }
            if (r.PulledSrs.Count > 0)
            {
                Console.WriteLine($"  SRs: {string.Join(", ", r.PulledSrs.Select(s => $"{s.Name} x{s.TotalCopies}"))}");
            }
        }

        var rateInfo = results.Select(r => r.PlatinumRates).FirstOrDefault(p => p != null);
        if (rateInfo != null)
        {
            Console.WriteLine($"Platinum Gacha Rates ({rateInfo.BannerName}, Case={rateInfo.GachaCaseId}, Button={rateInfo.ButtonId}):");
            Console.WriteLine($"  Total Pool Entries: {rateInfo.TotalPoolSize}, SR Characters: {rateInfo.SrCharacterCount}, SR Rate Sum: {rateInfo.SrNormalRateSum:0.######} (Special/10th: {rateInfo.SrSpecialRateSum:0.######})");
            foreach (var tr in rateInfo.TargetRates)
            {
                Console.WriteLine($"  {tr.Name} (id={tr.CharacterId}): Normal={tr.NormalRate:0.######}, Special={tr.SpecialRate:0.######}");
            }
        }
    }
}
