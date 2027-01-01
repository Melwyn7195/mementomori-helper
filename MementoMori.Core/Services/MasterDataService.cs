using System.Security.Cryptography;
using MementoMori.Api.Infrastructure;
using MementoMori.Ortega.Share;
using MementoMori.Ortega.Share.Master;
using MessagePack;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MementoMori.Api.Services;

/// <summary>
/// Master 数据同步服务 - 负责定时下载和同步游戏 Master 数据文件 (二进制)
/// </summary>
[RegisterSingleton]
[AutoConstructor]
public partial class MasterDataService : BackgroundService
{
    private readonly ILogger<MasterDataService> _logger;
    private readonly VersionService _versionService;
    private readonly string _masterPath = "Master";
    private HttpClient _unityHttpClient;
    [AutoConstructorIgnore] private readonly SemaphoreSlim _syncLock = new(1, 1);
    private DateTimeOffset _lastSuccessfulSyncUtc = DateTimeOffset.MinValue;

    public string? LastSyncError { get; private set; }
    public static event Action? MastersUpdated;

    [AutoConstructorInitializer]
    private void Initialize()
    {
        _unityHttpClient = new HttpClient(HappyEyeballsHttp.CreateHandler())
        {
            Timeout = TimeSpan.FromSeconds(60)
        };
        _unityHttpClient.DefaultRequestHeaders.Add("User-Agent", "UnityPlayer/2021.3.10f1 (UnityWebRequest/1.0, libcurl/7.80.0-DEV)");
        _unityHttpClient.DefaultRequestHeaders.Add("X-Unity-Version", "2021.3.10f1");

        if (!Directory.Exists(_masterPath))
        {
            Directory.CreateDirectory(_masterPath);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("MasterDataService is starting.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (HasLoadedCoreMasters() && DateTimeOffset.UtcNow - _lastSuccessfulSyncUtc < TimeSpan.FromMinutes(5))
                {
                    _logger.LogInformation("Skipping initial background Master sync because a fresh sync already completed.");
                }
                else
                {
                    // 同步 Master 数据 (内部会自动刷新版本)
                    await SyncMasterDataAsync(stoppingToken);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred while syncing master data");
            }

            // 3. 等待 1 小时
            _logger.LogInformation("Next sync in 1 hour...");
            await Task.Delay(TimeSpan.FromHours(1), stoppingToken);
        }
    }

    /// <summary>
    /// 同步 Master 数据文件
    /// </summary>
    public async Task SyncMasterDataAsync(CancellationToken ct = default, bool throwOnError = false)
    {
        await _syncLock.WaitAsync(ct);
        try
        {
            if (!throwOnError && HasLoadedCoreMasters() && DateTimeOffset.UtcNow - _lastSuccessfulSyncUtc < TimeSpan.FromMinutes(5))
            {
                _logger.LogInformation("Skipping Master sync because a fresh sync already completed.");
                return;
            }

            LastSyncError = null;

            try
            {
                // 确保版本信息是最新的
                await _versionService.RefreshVersionAsync(throwOnError: throwOnError);

                if (string.IsNullOrEmpty(_versionService.MasterVersion) || string.IsNullOrEmpty(_versionService.MasterUriFormat))
                {
                    var err = "Cannot sync master data: MasterVersion or MasterUriFormat is missing" +
                              (!string.IsNullOrEmpty(_versionService.LastError) ? $" ({_versionService.LastError})" : ".");
                    LastSyncError = err;
                    _logger.LogWarning("{Error}", err);

                    if (HasLoadedCoreMasters() || TryLoadCachedMasters())
                    {
                        _logger.LogWarning("Using cached local Master data because version info could not be refreshed.");
                        return;
                    }

                    if (throwOnError)
                    {
                        throw new InvalidOperationException(err);
                    }

                    return;
                }

                _logger.LogInformation("Starting Master data sync for version {Version}...", _versionService.MasterVersion);

                // 下载 master-catalog
                var catalogUrl = string.Format(_versionService.MasterUriFormat!, _versionService.MasterVersion, "master-catalog");
                var catalogBytes = await DownloadBytesWithRetryAsync(catalogUrl, ct);
                var catalog = MessagePackSerializer.Deserialize<MasterBookCatalog>(catalogBytes);

                int updatedCount = 0;
                int skippedCount = 0;

                // 允许下载的语言包后缀（可选，如果想精简可以加过滤）
                HashSet<string> allowedLangMb = new()
                {
                    "TextResourceJaJpMB",
                    "TextResourceZhTwMB",
                    "TextResourceZhCnMB",
                    "TextResourceEnUsMB",
                    "TextResourceKoKrMB"
                };

                foreach (var (name, info) in catalog.MasterBookInfoMap)
                {
                    // 过滤不需要的语言包
                    if (name.StartsWith("TextResource") && !allowedLangMb.Contains(name))
                        continue;

                    var localFile = Path.Combine(_masterPath, name);

                    // 校验 MD5
                    if (File.Exists(localFile))
                    {
                        var localHash = await CalculateMd5Async(localFile);
                        if (localHash.Equals(info.Hash, StringComparison.OrdinalIgnoreCase))
                        {
                            skippedCount++;
                            continue;
                        }
                    }

                    // 下载更新
                    _logger.LogDebug("Downloading {Name}...", name);
                    var mbUrl = string.Format(_versionService.MasterUriFormat!, _versionService.MasterVersion, name);
                    var mbBytes = await DownloadBytesWithRetryAsync(mbUrl, ct);

                    var tmpFile = $"{localFile}.{Guid.NewGuid():N}.tmp";
                    try
                    {
                        await File.WriteAllBytesAsync(tmpFile, mbBytes, ct);
                        File.Move(tmpFile, localFile, overwrite: true);
                    }
                    catch
                    {
                        try { if (File.Exists(tmpFile)) File.Delete(tmpFile); } catch { }
                        throw;
                    }

                    updatedCount++;
                }

                _logger.LogInformation("Master sync completed. Updated: {Updated}, Skipped: {Skipped}", updatedCount, skippedCount);

                Masters.LoadAllMasters();
                if (!HasLoadedCoreMasters())
                {
                    throw new InvalidOperationException("Master data loaded empty (CharacterTable or TimeServerTable has 0 entries).");
                }

                _lastSuccessfulSyncUtc = DateTimeOffset.UtcNow;
                LastSyncError = null;

                // 语言包可能刚被覆盖, 让本地化缓存下次请求重新读文件
                if (updatedCount > 0) MastersUpdated?.Invoke();
            }
            catch (Exception ex)
            {
                var formattedError = FormatExceptionMessage(ex);
                LastSyncError = formattedError;
                _logger.LogError(ex, "Failed to sync master data from {Url}: {Error}", _versionService.MasterUriFormat, formattedError);

                if (HasLoadedCoreMasters() || TryLoadCachedMasters())
                {
                    _logger.LogWarning("Loaded cached local Master data as fallback after sync failure.");
                    return;
                }

                if (throwOnError)
                {
                    throw;
                }
            }
        }
        finally
        {
            _syncLock.Release();
        }
    }

    private async Task<byte[]> DownloadBytesWithRetryAsync(string url, CancellationToken ct, int maxAttempts = 3)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await _unityHttpClient.GetByteArrayAsync(url, ct);
            }
            catch (Exception ex) when (attempt < maxAttempts && IsTransientDownloadException(ex, ct))
            {
                var delay = TimeSpan.FromSeconds(Math.Pow(2, attempt - 1));
                _logger.LogWarning(ex,
                    "Transient error downloading {Url} (attempt {Attempt}/{MaxAttempts}), retrying in {DelaySeconds}s...",
                    url, attempt, maxAttempts, delay.TotalSeconds);
                await Task.Delay(delay, ct);
            }
        }
    }

    private static bool IsTransientDownloadException(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested);

    private static bool HasLoadedCoreMasters() =>
        (Masters.CharacterTable.GetArray()?.Length ?? 0) > 0 &&
        (Masters.TimeServerTable.GetArray()?.Length ?? 0) > 0;

    private bool TryLoadCachedMasters()
    {
        try
        {
            if (!File.Exists(Path.Combine(_masterPath, "CharacterMB")))
            {
                return false;
            }

            Masters.LoadAllMasters();
            return HasLoadedCoreMasters();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load cached local Master data from {MasterPath}", _masterPath);
            return false;
        }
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

    private async Task<string> CalculateMd5Async(string path)
    {
        using var md5 = MD5.Create();
        using var stream = File.OpenRead(path);
        var hash = await md5.ComputeHashAsync(stream);
        return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
    }
}
