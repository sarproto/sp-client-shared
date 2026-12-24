using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Saturn.Core.Models;
using Saturn.Core.Platform;
using Saturn.Core.Utils;

namespace Saturn.Engine;

public sealed class EngineLogLine
{
    public LogLevel Level { get; init; }
    public string Message { get; init; } = "";
    public string Raw { get; init; } = "";
    public string? Module { get; init; }
    public string? EventType { get; init; }
    public string? StateName { get; init; }
    public string? Transport { get; init; }
    public long BytesUp { get; init; }
    public long BytesDown { get; init; }
    public int ActiveStreams { get; init; }
    public int RttMs { get; init; }
}

public static class EngineLogParser
{
    public static EngineLogLine Parse(string raw)
    {
        var trimmed = (raw ?? "").Trim();
        raw ??= "";
        if (trimmed.StartsWith('{') && trimmed.EndsWith('}'))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                var root = doc.RootElement;
                if (root.TryGetProperty("event", out var evProp))
                {
                    var ev = evProp.GetString() ?? "";
                    switch (ev)
                    {
                        case "state":
                            var st = root.TryGetProperty("state", out var sp) ? sp.GetString() ?? "" : "";
                            var tr = root.TryGetProperty("transport", out var tp) ? tp.GetString() : null;
                            var dt = root.TryGetProperty("detail", out var dp) ? dp.GetString() : null;
                            var msg = tr != null ? $"state={st} transport={tr}" : $"state={st}";
                            if (!string.IsNullOrWhiteSpace(dt)) msg += $" ({dt})";
                            return new EngineLogLine
                            {
                                Level = LogLevel.Info,
                                Message = msg,
                                Raw = raw,
                                Module = "saturn",
                                EventType = "state",
                                StateName = st,
                                Transport = tr,
                            };
                        case "listener":
                            var kind = root.TryGetProperty("kind", out var kp) ? kp.GetString() ?? "" : "";
                            var addr = root.TryGetProperty("addr", out var ap) ? ap.GetString() ?? "" : "";
                            return new EngineLogLine
                            {
                                Level = LogLevel.Info,
                                Message = $"{kind} listening on {addr}",
                                Raw = raw,
                                Module = kind.ToLowerInvariant(),
                                EventType = "listener",
                            };
                        case "stats":
                            return new EngineLogLine
                            {
                                Level = LogLevel.Trace,
                                Message = "stats",
                                Raw = raw,
                                Module = "stats",
                                EventType = "stats",
                                BytesUp = root.TryGetProperty("bytes_up", out var bup) ? bup.GetInt64() : 0,
                                BytesDown = root.TryGetProperty("bytes_down", out var bdn) ? bdn.GetInt64() : 0,
                                ActiveStreams = root.TryGetProperty("active_streams", out var act) ? act.GetInt32() : 0,
                                RttMs = root.TryGetProperty("rtt_ms", out var rtt) ? rtt.GetInt32() : 0,
                                Transport = root.TryGetProperty("transport", out var str) ? str.GetString() : null,
                            };
                        case "auth_error":
                            var reason = root.TryGetProperty("reason", out var rp) ? rp.GetString() ?? "" : "";
                            var detail = root.TryGetProperty("detail", out var ed) ? ed.GetString() ?? "" : "";
                            return new EngineLogLine
                            {
                                Level = LogLevel.Error,
                                Message = $"Authentication rejected ({reason}): {detail}",
                                Raw = raw,
                                Module = "auth",
                                EventType = "auth_error",
                            };
                        case "log":
                            var lvlText = root.TryGetProperty("level", out var lp) ? lp.GetString() ?? "info" : "info";
                            var lmsg = root.TryGetProperty("message", out var mp) ? mp.GetString() ?? "" : "";
                            return new EngineLogLine
                            {
                                Level = lvlText.ToLowerInvariant() switch
                                {
                                    "error" => LogLevel.Error,
                                    "warn" => LogLevel.Warn,
                                    "debug" => LogLevel.Debug,
                                    "trace" => LogLevel.Trace,
                                    _ => LogLevel.Info,
                                },
                                Message = lmsg,
                                Raw = raw,
                                Module = "saturn",
                                EventType = "log",
                            };
                    }
                }
            }
            catch
            {
                // Fall through to plain text parser.
            }
        }

        var fallbackLevel = raw!.Contains("error", StringComparison.OrdinalIgnoreCase) ? LogLevel.Error
            : raw.Contains("warn", StringComparison.OrdinalIgnoreCase) ? LogLevel.Warn
            : raw.Contains("debug", StringComparison.OrdinalIgnoreCase) ? LogLevel.Debug
            : LogLevel.Info;
        return new EngineLogLine { Level = fallbackLevel, Message = raw, Raw = raw };
    }

    public static EngineSignal Detect(EngineLogLine line)
    {
        if (line.EventType == "state")
        {
            return line.StateName?.ToLowerInvariant() switch
            {
                "connecting" => EngineSignal.Connecting,
                "connected" => EngineSignal.Connected,
                "reconnecting" or "recovering" => EngineSignal.Recovering,
                "waiting_for_network" => EngineSignal.WaitingForNetwork,
                "disconnected" => EngineSignal.Disconnected,
                "failed" => EngineSignal.Error,
                _ => EngineSignal.None,
            };
        }
        if (line.EventType == "listener")
            return EngineSignal.ListenerReady;
        if (line.EventType == "auth_error")
            return EngineSignal.Error;

        var message = line.Message;
        if (message.Contains("state=connected", StringComparison.OrdinalIgnoreCase))
            return EngineSignal.Connected;
        if (message.Contains("state=connecting", StringComparison.OrdinalIgnoreCase))
            return EngineSignal.Connecting;
        if (message.Contains("state=reconnecting", StringComparison.OrdinalIgnoreCase))
            return EngineSignal.Recovering;
        if (message.Contains("state=disconnected", StringComparison.OrdinalIgnoreCase))
            return EngineSignal.Disconnected;
        if (message.Contains("listening on", StringComparison.OrdinalIgnoreCase))
            return EngineSignal.ListenerReady;
        if (message.Contains("auth_error", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("auth rejected", StringComparison.OrdinalIgnoreCase))
            return EngineSignal.Error;

        return EngineSignal.None;
    }
}

public enum EngineSignal
{
    None,
    Connecting,
    Connected,
    Recovering,
    WaitingForNetwork,
    Disconnected,
    ListenerReady,
    Error,
}

public enum EngineState
{
    Stopped,
    Starting,
    Ready,
    Connecting,
    Connected,
    Recovering,
    WaitingForNetwork,
    Stopping,
    Failed,
}

public sealed class EngineStartException(string message) : Exception(message);

/// <summary>Supervises the native SATURN v1.0 <c>saturn-client</c> process via structured JSON events.</summary>
public sealed class EngineRunner : IAsyncDisposable
{
    private readonly IEnginePlatform _platform;
    private Process? _process;
    private CancellationTokenSource? _readCts;
    private Task? _stderrTask;
    private Task? _stdoutTask;
    private TaskCompletionSource<bool>? _ready;
    private readonly StringBuilder _recentErrors = new();
    private readonly object _gate = new();

    public EngineState State { get; private set; } = EngineState.Stopped;
    public int ProcessId => _process?.Id ?? 0;
    public string? LastError { get; private set; }
    public string ConfigPath { get; private set; } = "";
    public string ActiveTransport { get; private set; } = "";
    public long BytesUp { get; private set; }
    public long BytesDown { get; private set; }
    public int ActiveStreams { get; private set; }
    public int RttMs { get; private set; }

    public event Action<EngineState>? StateChanged;
    public event Action<int>? ProcessExited;
    public event Action<EngineLogLine>? LogLine;

    public EngineRunner(IEnginePlatform platform) => _platform = platform;

    public bool IsRunning
    {
        get
        {
            try { return _process is { HasExited: false }; }
            catch { return false; }
        }
    }

    public async Task StartAsync(string executablePath, string configPath, string workingDirectory,
        string? deviceKeyHex = null, CancellationToken cancellationToken = default)
    {
        if (IsRunning) throw new InvalidOperationException("The engine is already running");
        if (!File.Exists(executablePath))
            throw new EngineStartException($"Cannot find {_platform.ExecutableName}: {executablePath}");
        if (!File.Exists(configPath))
            throw new EngineStartException("Configuration file not found: " + configPath);

        ConfigPath = configPath;
        _recentErrors.Clear();
        LastError = null;
        ActiveTransport = "";
        BytesUp = 0;
        BytesDown = 0;
        ActiveStreams = 0;
        RttMs = 0;
        _ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _readCts?.Dispose();
        _readCts = new CancellationTokenSource();

        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        startInfo.ArgumentList.Add("--config");
        startInfo.ArgumentList.Add(configPath);
        startInfo.ArgumentList.Add("--events");
        startInfo.ArgumentList.Add("json");
        startInfo.ArgumentList.Add("--stdin-shutdown");
        if (OperatingSystem.IsWindows()) startInfo.WindowStyle = ProcessWindowStyle.Hidden;
        if (!string.IsNullOrWhiteSpace(deviceKeyHex))
            startInfo.Environment["SATURN_DEVICE_KEY"] = deviceKeyHex.Trim().ToLowerInvariant();

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        process.Exited += OnProcessExited;
        try
        {
            if (!process.Start()) throw new EngineStartException("Failed to start saturn-client process");
        }
        catch (Exception ex) when (ex is not EngineStartException)
        {
            throw new EngineStartException("Failed to start saturn-client: " + ex.Message);
        }

        lock (_gate)
        {
            _process = process;
            SetState(EngineState.Starting);
        }
        AppLog.Info("engine", $"Started {_platform.ExecutableName} (PID {process.Id})");

        _stderrTask = ReadStreamAsync(process.StandardError, "stderr", _readCts.Token);
        _stdoutTask = ReadStreamAsync(process.StandardOutput, "stdout", _readCts.Token);
    }

    public async Task WaitForReadyAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (_ready == null) throw new InvalidOperationException("The engine is not running");
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        try
        {
            await _ready.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new EngineStartException("saturn-client did not become ready in time. " +
                                           (LastError ?? "Check the server address, SNI, pin and device key."));
        }
    }

    private async Task ReadStreamAsync(StreamReader reader, string streamName, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line == null) break;
                if (line.Length == 0) continue;
                var parsed = EngineLogParser.Parse(line);

                if (parsed.EventType == "stats")
                {
                    BytesUp = parsed.BytesUp;
                    BytesDown = parsed.BytesDown;
                    ActiveStreams = parsed.ActiveStreams;
                    if (parsed.RttMs > 0) RttMs = parsed.RttMs;
                    if (!string.IsNullOrWhiteSpace(parsed.Transport)) ActiveTransport = parsed.Transport;
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(parsed.Transport))
                    ActiveTransport = parsed.Transport;

                if (parsed.Level == LogLevel.Error)
                {
                    LastError = parsed.Message;
                    lock (_recentErrors)
                    {
                        _recentErrors.AppendLine(parsed.Message);
                        if (_recentErrors.Length > 4000) _recentErrors.Remove(0, _recentErrors.Length - 3000);
                    }
                }
                AppLog.Write(parsed.Level, "engine", parsed.Message, parsed.Raw);
                LogLine?.Invoke(parsed);

                switch (EngineLogParser.Detect(parsed))
                {
                    case EngineSignal.ListenerReady:
                        _ready?.TrySetResult(true);
                        if (State is EngineState.Starting or EngineState.Connecting)
                            SetState(EngineState.Ready);
                        break;
                    case EngineSignal.Connecting:
                        if (State is EngineState.Starting or EngineState.Ready)
                        {
                            _ready?.TrySetResult(true);
                            SetState(EngineState.Connecting);
                        }
                        break;
                    case EngineSignal.Connected:
                        _ready?.TrySetResult(true);
                        SetState(EngineState.Connected);
                        break;
                    case EngineSignal.Recovering:
                        SetState(EngineState.Recovering);
                        break;
                    case EngineSignal.WaitingForNetwork:
                        SetState(EngineState.WaitingForNetwork);
                        break;
                    case EngineSignal.Disconnected:
                        if (State is not (EngineState.Stopping or EngineState.Stopped))
                            SetState(EngineState.Failed);
                        break;
                    case EngineSignal.Error:
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // normal shutdown
        }
        catch (Exception ex)
        {
            AppLog.Debug("engine", $"Stream {streamName} ended: {ex.Message}");
        }
    }

    private void OnProcessExited(object? sender, EventArgs e)
    {
        int exitCode = -1;
        try { exitCode = _process?.ExitCode ?? -1; } catch { /* ignore */ }
        if (State is not (EngineState.Stopping or EngineState.Stopped))
        {
            LastError ??= exitCode == 0 ? "The engine exited" : $"The engine exited with code {exitCode}";
            SetState(EngineState.Failed);
            _ready?.TrySetException(new EngineStartException(LastError));
        }
        AppLog.Info("engine", $"saturn-client exited (code {exitCode})");
        ProcessExited?.Invoke(exitCode);
    }

    private void SetState(EngineState state)
    {
        if (State == state) return;
        State = state;
        try { StateChanged?.Invoke(state); } catch { /* ignore */ }
    }

    public async Task StopAsync(TimeSpan? timeout = null)
    {
        var process = _process;
        if (process == null) return;
        if (!IsRunning)
        {
            try { process.Dispose(); } catch { /* ignore */ }
            _process = null;
            SetState(EngineState.Stopped);
            return;
        }

        SetState(EngineState.Stopping);
        AppLog.Info("engine", "Stopping saturn-client…");
        var graceful = false;
        try
        {
            await process.StandardInput.WriteLineAsync("{\"cmd\":\"stop\"}").ConfigureAwait(false);
            await process.StandardInput.FlushAsync().ConfigureAwait(false);
            process.StandardInput.Close();
            graceful = true;
        }
        catch
        {
            try { graceful = _platform.TrySendInterrupt(process); } catch { /* fall back */ }
        }

        if (graceful)
        {
            var limit = timeout ?? TimeSpan.FromSeconds(3);
            var deadline = DateTime.UtcNow + limit;
            while (DateTime.UtcNow < deadline && IsRunning)
                await Task.Delay(100).ConfigureAwait(false);
        }

        if (IsRunning)
        {
            try
            {
                process.Kill(entireProcessTree: true);
                using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await process.WaitForExitAsync(wait.Token).ConfigureAwait(false);
            }
            catch { /* ignore */ }
        }

        try { _readCts?.Cancel(); } catch { /* ignore */ }
        if (_stderrTask != null || _stdoutTask != null)
        {
            var tasks = new[] { _stderrTask, _stdoutTask }.Where(t => t != null).Cast<Task>().ToArray();
            try { await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { /* ignore */ }
            _stderrTask = null;
            _stdoutTask = null;
        }
        try { _readCts?.Dispose(); } catch { /* ignore */ }
        _readCts = null;
        try { process.Dispose(); } catch { /* ignore */ }
        _process = null;
        SetState(EngineState.Stopped);
        AppLog.Info("engine", "saturn-client has stopped");
    }

    public async ValueTask DisposeAsync()
    {
        try { await StopAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { /* ignore */ }
        _readCts?.Dispose();
    }
}
