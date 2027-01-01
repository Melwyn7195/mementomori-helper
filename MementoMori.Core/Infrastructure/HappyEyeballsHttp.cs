using System.Net;
using System.Net.Sockets;

namespace MementoMori.Api.Infrastructure;

/// <summary>
/// RFC 8305 Happy Eyeballs helper for <see cref="SocketsHttpHandler"/>.
/// Interleaves IPv4 (first) and IPv6 addresses with a 250 ms stagger so
/// dual-stack hosts with broken/blackholed IPv6 connect immediately over IPv4,
/// while IPv6-only hosts still start IPv6 with zero delay.
/// </summary>
public static class HappyEyeballsHttp
{
    private const int StaggerDelayMs = 250;

    public static SocketsHttpHandler CreateHandler(Action<SocketsHttpHandler>? configure = null)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectCallback = ConnectAsync,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(15)
        };
        configure?.Invoke(handler);
        return handler;
    }

    public static async ValueTask<Stream> ConnectAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        var host = context.DnsEndPoint.Host;
        var port = context.DnsEndPoint.Port;

        if (IPAddress.TryParse(host, out var literalIp))
        {
            var socket = new Socket(literalIp.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true
            };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(literalIp, port), cancellationToken).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        var addresses = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
        if (addresses.Length == 0)
        {
            throw new SocketException((int)SocketError.HostNotFound);
        }

        var ordered = InterleaveAddresses(addresses);
        var totalCount = ordered.Count;

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = linkedCts.Token;

        object gate = new();
        Socket? winner = null;
        Exception? firstException = null;
        var completedCount = 0;
        var completionTcs = new TaskCompletionSource<Socket?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var attemptFailedSignal = new SemaphoreSlim(0);

        using var callerCancelReg = cancellationToken.Register(
            () => completionTcs.TrySetCanceled(cancellationToken));

        async Task TryConnectAsync(IPAddress address)
        {
            Socket? socket = null;
            try
            {
                socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
                {
                    NoDelay = true
                };
                await socket.ConnectAsync(new IPEndPoint(address, port), token).ConfigureAwait(false);

                var won = false;
                lock (gate)
                {
                    if (winner == null && !cancellationToken.IsCancellationRequested)
                    {
                        winner = socket;
                        won = true;
                    }
                }

                if (won)
                {
                    try { linkedCts.Cancel(); } catch (ObjectDisposedException) { }
                    if (!completionTcs.TrySetResult(socket))
                    {
                        socket.Dispose();
                    }
                }
                else
                {
                    socket.Dispose();
                }
            }
            catch (Exception ex)
            {
                socket?.Dispose();
                lock (gate)
                {
                    firstException ??= ex;
                    completedCount++;
                    if (completedCount == totalCount && winner == null)
                    {
                        completionTcs.TrySetResult(null);
                    }
                }

                if (!token.IsCancellationRequested)
                {
                    attemptFailedSignal.Release();
                }
            }
        }

        async Task StartAttemptsAsync()
        {
            try
            {
                for (var i = 0; i < totalCount; i++)
                {
                    if (token.IsCancellationRequested)
                    {
                        break;
                    }

                    _ = TryConnectAsync(ordered[i]);

                    if (i + 1 < totalCount)
                    {
                        try
                        {
                            await attemptFailedSignal.WaitAsync(StaggerDelayMs, token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                lock (gate)
                {
                    firstException ??= ex;
                }
            }
        }

        _ = StartAttemptsAsync();

        var winningSocket = await completionTcs.Task.ConfigureAwait(false);
        if (winningSocket != null)
        {
            return new NetworkStream(winningSocket, ownsSocket: true);
        }

        cancellationToken.ThrowIfCancellationRequested();
        throw firstException ?? new SocketException((int)SocketError.HostNotFound);
    }

    private static List<IPAddress> InterleaveAddresses(IPAddress[] addresses)
    {
        var v4 = new List<IPAddress>();
        var v6 = new List<IPAddress>();
        var other = new List<IPAddress>();

        foreach (var address in addresses)
        {
            switch (address.AddressFamily)
            {
                case AddressFamily.InterNetwork:
                    v4.Add(address);
                    break;
                case AddressFamily.InterNetworkV6:
                    v6.Add(address);
                    break;
                default:
                    other.Add(address);
                    break;
            }
        }

        var ordered = new List<IPAddress>(addresses.Length);
        var maxPairs = Math.Max(v4.Count, v6.Count);
        for (var i = 0; i < maxPairs; i++)
        {
            if (i < v4.Count) ordered.Add(v4[i]);
            if (i < v6.Count) ordered.Add(v6[i]);
        }

        ordered.AddRange(other);
        return ordered;
    }
}
