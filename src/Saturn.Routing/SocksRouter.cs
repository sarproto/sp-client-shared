using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Saturn.Core.Models;
using Saturn.Core.Platform;
using Saturn.Core.Routing;
using Saturn.Core.Utils;

namespace Saturn.Routing;

/// <summary>
/// Local SOCKS5 server that applies V2RayN-style routing rules and forwards
/// proxied flows to the official Saturn engine's SOCKS listener.
/// </summary>
public sealed partial class SocksRouter : IAsyncDisposable
{
    private readonly SocksRouterOptions _options;
    private readonly RouterStats _stats = new();
    private readonly ConcurrentDictionary<long, TcpClient> _clients = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private long _nextId;

    public SocksRouter(SocksRouterOptions options) => _options = options;

    public RouterStats Stats => _stats;
    public IPEndPoint? LocalEndpoint { get; private set; }
    public event Action<RoutedConnection>? ConnectionRouted;
    public event Action<string>? Trace;

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_listener != null) return Task.CompletedTask;
        var address = IPAddress.Parse(_options.ListenAddress);
        _listener = new TcpListener(address, _options.ListenPort);
        _listener.Start(256);
        LocalEndpoint = (IPEndPoint)_listener.LocalEndpoint;
        _cts = new CancellationTokenSource();
        _acceptTask = AcceptLoopAsync(_cts.Token);
        AppLog.Info("router", $"SOCKS router listening on {LocalEndpoint.Address}:{LocalEndpoint.Port}");
        Trace?.Invoke($"Router started on {LocalEndpoint.Address}:{LocalEndpoint.Port}");
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        var cts = _cts;
        if (cts == null) return;
        try { cts.Cancel(); } catch { /* ignore */ }
        try { _listener?.Stop(); } catch { /* ignore */ }
        foreach (var client in _clients.Values)
        {
            try { client.Close(); } catch { /* ignore */ }
        }
        _clients.Clear();
        if (_acceptTask != null)
        {
            try { await _acceptTask.ConfigureAwait(false); } catch { /* ignore */ }
        }
        _listener = null;
        _acceptTask = null;
        cts.Dispose();
        _cts = null;
        AppLog.Info("router", "SOCKS router stopped");
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener!.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                AppLog.Debug("router", "Accept error: " + ex.Message);
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
                continue;
            }

            var id = Interlocked.Increment(ref _nextId);
            _clients[id] = client;
            _ = Task.Run(() => HandleClientAsync(id, client, cancellationToken), CancellationToken.None);
        }
    }

    private async Task HandleClientAsync(long id, TcpClient client, CancellationToken cancellationToken)
    {
        bool counted = false;
        try
        {
            client.NoDelay = true;
            var remote = (IPEndPoint?)client.Client.RemoteEndPoint;
            var needsProcessLookup = remote != null && _options.ProcessResolver != null &&
                                     (_options.NeedsProcessLookup?.Invoke() ?? true);
            var process = !needsProcessLookup
                ? null
                : _options.ProcessResolver!.GetProcessName(remote!, LocalEndpoint!.Port);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var stream = client.GetStream();

            var first = await ReadFirstByteAsync(stream, timeout.Token).ConfigureAwait(false);
            var isLocal = remote?.Address.Equals(IPAddress.Loopback) == true ||
                          remote?.Address.Equals(IPAddress.IPv6Loopback) == true;
            var requireAuth = !isLocal &&
                              (!string.IsNullOrWhiteSpace(_options.Username) ||
                               !string.IsNullOrWhiteSpace(_options.Password));
            if (first == Socks5.Version)
            {
                await Socks5.NegotiateAsync(stream, _options.Username, _options.Password, requireAuth,
                    timeout.Token, first).ConfigureAwait(false);
                var (command, target) = await Socks5.ReadRequestAsync(stream, timeout.Token).ConfigureAwait(false);
                timeout.CancelAfter(Timeout.InfiniteTimeSpan);

                if (command == Socks5.CmdConnect)
                {
                    _stats.ConnectionStarted();
                    counted = true;
                    await HandleConnectAsync(id, client, target, process, cancellationToken).ConfigureAwait(false);
                }
                else if (command == Socks5.CmdUdpAssociate)
                {
                    if (!_options.EnableUdp)
                    {
                        await Socks5.WriteReplyAsync(stream, Socks5.ReplyCommandNotSupported, IPAddress.Any, 0,
                            cancellationToken).ConfigureAwait(false);
                        return;
                    }
                    _stats.ConnectionStarted();
                    counted = true;
                    await HandleUdpAssociateAsync(client, target, process, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await Socks5.WriteReplyAsync(stream, Socks5.ReplyCommandNotSupported, IPAddress.Any, 0,
                        cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                _stats.ConnectionStarted();
                counted = true;
                timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                await HandleHttpProxyAsync(client, first, process, requireAuth, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Socks5Exception ex)
        {
            AppLog.Debug("router", "SOCKS client: " + ex.Message);
        }
        catch (OperationCanceledException)
        {
            // shutdown / timeout
        }
        catch (IOException)
        {
            // client closed
        }
        catch (SocketException ex)
        {
            AppLog.Debug("router", "SOCKS client network error: " + ex.Message);
        }
        catch (Exception ex)
        {
            AppLog.Debug("router", "SOCKS client handling error: " + ex);
        }
        finally
        {
            if (counted) _stats.ConnectionEnded();
            _clients.TryRemove(id, out _);
            try { client.Close(); } catch { /* ignore */ }
        }
    }

    private async Task HandleConnectAsync(long id, TcpClient client, Socks5Address target, string? process,
        CancellationToken cancellationToken)
    {
        var stream = client.GetStream();
        var context = new RoutingContext
        {
            Host = target.Host,
            Address = target.Address,
            Port = target.Port,
            ProcessName = process,
            Protocol = RuleProtocol.Tcp,
        };
        var decision = Decide(context);
        var ruleName = decision.Rule == null ? decision.Reason : decision.Rule.Name;
        long up = 0, down = 0;
        TcpClient? remote = null;
        try
        {
            if (decision.IsBlocked)
            {
                _stats.CountBlocked();
                await Socks5.WriteReplyAsync(stream, Socks5.ReplyNotAllowed, IPAddress.Any, 0, cancellationToken)
                    .ConfigureAwait(false);
                Report(target.Authority, "block", ruleName, process, false, 0, 0);
                return;
            }

            if (decision.Action == RuleAction.Proxy)
            {
                remote = await UpstreamSocksClient.ConnectAsync(_options.UpstreamHost, _options.UpstreamPort,
                    target, cancellationToken).ConfigureAwait(false);
                _stats.CountProxy();
            }
            else
            {
                remote = new TcpClient { NoDelay = true };
                using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                connectTimeout.CancelAfter(TimeSpan.FromSeconds(20));
                await remote.ConnectAsync(target.Host, target.Port, connectTimeout.Token).ConfigureAwait(false);
                _stats.CountDirect();
            }

            remote.NoDelay = true;
            await Socks5.WriteReplyAsync(stream, Socks5.ReplySucceeded, IPAddress.Any, 0, cancellationToken)
                .ConfigureAwait(false);
            Report(target.Authority, decision.Action == RuleAction.Proxy ? "proxy" : "direct", ruleName, process,
                false, 0, 0);

            (up, down) = await RelayAsync(client, remote, cancellationToken,
                bytes => _stats.AddUp(bytes), bytes => _stats.AddDown(bytes)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or IOException or Socks5Exception or OperationCanceledException)
        {
            if (ex is not OperationCanceledException)
            {
                _stats.CountFailed();
                AppLog.Debug("router", $"Failed to open {target.Authority}: {ex.Message}");
                try
                {
                    var reply = ex is SocketException socket ? MapSocketError(socket) : Socks5.ReplyGeneralFailure;
                    await Socks5.WriteReplyAsync(stream, reply, IPAddress.Any, 0, CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch { /* ignore */ }
                Report(target.Authority, "error", ruleName, process, false, up, down, ex.Message);
            }
        }
        finally
        {
            try { remote?.Close(); } catch { /* ignore */ }
        }
    }

    private RoutingDecision Decide(RoutingContext context)
    {
        try
        {
            return _options.MatcherFactory?.Invoke().Match(context)
                   ?? new RoutingDecision(RuleAction.Proxy, null, "default router");
        }
        catch (Exception ex)
        {
            AppLog.Debug("router", "Rule error: " + ex.Message);
            return new RoutingDecision(RuleAction.Proxy, null, "rule error");
        }
    }

    private static async Task<(long Up, long Down)> RelayAsync(TcpClient client, TcpClient remote,
        CancellationToken cancellationToken, Action<long>? onUp = null, Action<long>? onDown = null)
    {
        var clientStream = client.GetStream();
        var remoteStream = remote.GetStream();
        long up = 0, down = 0;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var upTask = CopyAsync(clientStream, remoteStream, remote, bytes =>
        {
            Interlocked.Add(ref up, bytes);
            onUp?.Invoke(bytes);
        }, linked.Token);
        var downTask = CopyAsync(remoteStream, clientStream, client, bytes =>
        {
            Interlocked.Add(ref down, bytes);
            onDown?.Invoke(bytes);
        }, linked.Token);
        try
        {
            await Task.WhenAll(upTask, downTask).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // connection closed
        }
        finally
        {
            try { linked.Cancel(); } catch { /* ignore */ }
        }
        return (up, down);
    }

    private static async Task CopyAsync(NetworkStream from, NetworkStream to, TcpClient toClient,
        Action<long> count, CancellationToken cancellationToken)
    {
        var buffer = new byte[32768];
        try
        {
            while (true)
            {
                var read = await from.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                await to.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                count(read);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // normal close
        }
        finally
        {
            try { toClient.Client.Shutdown(SocketShutdown.Send); } catch { /* ignore */ }
        }
    }

    private static byte MapSocketError(SocketException ex) => ex.SocketErrorCode switch
    {
        SocketError.ConnectionRefused => Socks5.ReplyConnectionRefused,
        SocketError.HostUnreachable => Socks5.ReplyHostUnreachable,
        SocketError.NetworkUnreachable => Socks5.ReplyNetworkUnreachable,
        SocketError.TimedOut => Socks5.ReplyHostUnreachable,
        _ => Socks5.ReplyGeneralFailure,
    };

    private void Report(string target, string action, string rule, string? process, bool udp, long up, long down,
        string? error = null)
    {
        try
        {
            ConnectionRouted?.Invoke(new RoutedConnection(target, action, rule, process, udp, up, down, error));
        }
        catch { /* ignore */ }
        if (action is "proxy" or "direct" or "block")
            AppLog.Debug("router",
                $"{target} → {ActionText(action)}" + (rule.Length > 0 ? $" ({rule})" : "") +
                (string.IsNullOrEmpty(process) ? "" : $", process {process}"));
    }

    private static string ActionText(string action) => action switch
    {
        "proxy" => "VPN",
        "direct" => "direct",
        "block" => "blocked",
        "error" => "error",
        _ => action,
    };

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _cts?.Dispose();
    }
}
