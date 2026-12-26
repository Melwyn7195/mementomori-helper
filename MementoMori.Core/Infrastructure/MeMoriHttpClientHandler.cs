using System.Net;
using System.Net.Security;

namespace MementoMori.Api.Infrastructure;

public sealed class SharedRequestThrottle : IDisposable
{
    private readonly SemaphoreSlim _semaphore = new(1, 1);
    private long _lastRequestEndTickMs;

    public int MinDelayMs { get; }
    public int JitterMs { get; }
    public int RequestCount { get; private set; }

    public SharedRequestThrottle(int minDelayMs, int jitterMs = 0)
    {
        MinDelayMs = Math.Max(0, minDelayMs);
        JitterMs = Math.Max(0, jitterMs);
    }

    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
    {
        await _semaphore.WaitAsync(cancellationToken);
        var sent = false;
        try
        {
            if (MinDelayMs > 0 && _lastRequestEndTickMs > 0)
            {
                var jitter = JitterMs > 0 ? Random.Shared.Next(0, JitterMs + 1) : 0;
                var requiredDelayMs = MinDelayMs + jitter;
                var elapsedMs = Environment.TickCount64 - _lastRequestEndTickMs;
                if (elapsedMs < requiredDelayMs)
                {
                    await Task.Delay((int)(requiredDelayMs - elapsedMs), cancellationToken);
                }
            }

            sent = true;
            RequestCount++;
            return await action(cancellationToken);
        }
        finally
        {
            if (sent)
            {
                _lastRequestEndTickMs = Environment.TickCount64;
            }
            _semaphore.Release();
        }
    }

    public void Dispose() => _semaphore.Dispose();
}

/// <summary>
/// Memento Mori HTTP 客户端处理器
/// 管理 Ortega 协议的特殊 Header
/// </summary>
public class MeMoriHttpClientHandler : DelegatingHandler
{
    private readonly SocketsHttpHandler _socketsHandler;
    private readonly Dictionary<string, string> _managedHeaders = new();
    private readonly SemaphoreSlim _semaphoreSlim = new(1, 1);
    private long _lastRequestEndTickMs;

    public IWebProxy? Proxy
    {
        get => _socketsHandler.Proxy;
        set => _socketsHandler.Proxy = value;
    }

    public bool UseProxy
    {
        get => _socketsHandler.UseProxy;
        set => _socketsHandler.UseProxy = value;
    }

    public int MinRequestDelayMs { get; set; }
    public int RequestDelayJitterMs { get; set; }
    public Uri? AuthBaseUri { get; set; }
    public SharedRequestThrottle? AuthBaseThrottle { get; set; }
    public SharedRequestThrottle? GameApiThrottle { get; set; }
    public int RequestCount { get; private set; }
    public int AuthBaseRequestCount { get; private set; }

    public event Action<string>? AccessTokenUpdated;
    public event Action<string>? OrtegaUuidUpdated;

    public string OrtegaAccessToken { get; private set; } = string.Empty;
    public string OrtegaMasterVersion { get; private set; } = string.Empty;
    public string OrtegaAssetVersion { get; private set; } = string.Empty;
    public TimeSpan TimeZoneOffset { get; set; } = TimeSpan.FromHours(8); // 默认北京时间

    public string AppVersion
    {
        get => _managedHeaders.GetValueOrDefault("ortegaappversion", string.Empty);
        set => _managedHeaders["ortegaappversion"] = value;
    }

    public string OrtegaUuid => _managedHeaders.GetValueOrDefault("ortegauuid", string.Empty);

    public MeMoriHttpClientHandler()
        : this(CreateInnerHandler())
    {
    }

    private MeMoriHttpClientHandler(SocketsHttpHandler innerHandler)
        : base(innerHandler)
    {
        _socketsHandler = innerHandler;
        _managedHeaders["ortegaaccesstoken"] = "";
        _managedHeaders["ortegadevicetype"] = "2"; // Android
        SetOrtegaUuid(Guid.NewGuid().ToString("N"), false);
        _managedHeaders["accept-encoding"] = "gzip";
        _managedHeaders["user-agent"] = "BestHTTP/2 v2.3.0";
    }

    private static SocketsHttpHandler CreateInnerHandler() => new()
    {
        UseCookies = false,
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(20),
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        SslOptions = new SslClientAuthenticationOptions { AllowTlsResume = false }
    };

    public void SetAccessToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return;
        }

        _managedHeaders["ortegaaccesstoken"] = token;
        OrtegaAccessToken = token;
    }

    public void SetOrtegaUuid(string uuid, bool raiseUpdated = true)
    {
        if (string.IsNullOrWhiteSpace(uuid))
        {
            return;
        }

        _managedHeaders["ortegauuid"] = uuid;
        if (raiseUpdated)
        {
            OrtegaUuidUpdated?.Invoke(uuid);
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        await _semaphoreSlim.WaitAsync(cancellationToken);
        var sentNonAuth = false;
        try
        {
            var isAuthBaseRequest = IsAuthBaseRequest(request.RequestUri);
            var isAuthBase = AuthBaseThrottle != null && isAuthBaseRequest;
            var useSharedGameThrottle = !isAuthBase && GameApiThrottle != null;
            if (!isAuthBase && !useSharedGameThrottle && MinRequestDelayMs > 0 && _lastRequestEndTickMs > 0)
            {
                var jitter = RequestDelayJitterMs > 0 ? Random.Shared.Next(0, RequestDelayJitterMs + 1) : 0;
                var requiredDelayMs = MinRequestDelayMs + jitter;
                var elapsedMs = Environment.TickCount64 - _lastRequestEndTickMs;
                if (elapsedMs < requiredDelayMs)
                {
                    await Task.Delay((int) (requiredDelayMs - elapsedMs), cancellationToken);
                }
            }

            // 添加自定义 Headers
            foreach (var pair in _managedHeaders)
            {
                request.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
            }

            HttpResponseMessage response;
            if (isAuthBase)
            {
                response = await AuthBaseThrottle!.ExecuteAsync(ct =>
                {
                    RequestCount++;
                    AuthBaseRequestCount++;
                    return base.SendAsync(request, ct);
                }, cancellationToken);
            }
            else if (useSharedGameThrottle)
            {
                response = await GameApiThrottle!.ExecuteAsync(ct =>
                {
                    RequestCount++;
                    if (isAuthBaseRequest)
                    {
                        AuthBaseRequestCount++;
                    }
                    return base.SendAsync(request, ct);
                }, cancellationToken);
            }
            else
            {
                sentNonAuth = true;
                RequestCount++;
                if (isAuthBaseRequest)
                {
                    AuthBaseRequestCount++;
                }
                response = await base.SendAsync(request, cancellationToken);
            }

            // 更新 Access Token
            if (response.Headers.TryGetValues("orteganextaccesstoken", out var accessTokenHeaders))
            {
                var token = accessTokenHeaders.FirstOrDefault();
                if (!string.IsNullOrEmpty(token))
                {
                    SetAccessToken(token);
                    AccessTokenUpdated?.Invoke(token);
                }
            }

            // 更新 Master Version
            if (response.Headers.TryGetValues("ortegamasterversion", out var masterHeaders))
            {
                var version = masterHeaders.FirstOrDefault();
                if (!string.IsNullOrEmpty(version))
                {
                    OrtegaMasterVersion = version;
                }
            }

            // 更新 Asset Version
            if (response.Headers.TryGetValues("ortegaassetversion", out var assetHeaders))
            {
                var version = assetHeaders.FirstOrDefault();
                if (!string.IsNullOrEmpty(version))
                {
                    OrtegaAssetVersion = version;
                }
            }

            // 更新时区偏移 (如果服务器返回了相关 Header，Ortega 协议中有时会携带，
            // 如果没有，则由外部业务逻辑如 LoginAsync 设置)

            return response;
        }
        finally
        {
            if (sentNonAuth)
            {
                _lastRequestEndTickMs = Environment.TickCount64;
            }
            _semaphoreSlim.Release();
        }
    }

    private bool IsAuthBaseRequest(Uri? requestUri)
    {
        if (AuthBaseUri == null || requestUri == null)
        {
            return false;
        }

        if (!string.Equals(AuthBaseUri.Scheme, requestUri.Scheme, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(AuthBaseUri.Host, requestUri.Host, StringComparison.OrdinalIgnoreCase) ||
            AuthBaseUri.Port != requestUri.Port)
        {
            return false;
        }

        var basePath = AuthBaseUri.AbsolutePath.TrimEnd('/');
        var reqPath = requestUri.AbsolutePath;
        return string.IsNullOrEmpty(basePath)
            || string.Equals(reqPath, basePath, StringComparison.OrdinalIgnoreCase)
            || reqPath.StartsWith(basePath + "/", StringComparison.OrdinalIgnoreCase);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _semaphoreSlim?.Dispose();
        }
        base.Dispose(disposing);
    }
}
