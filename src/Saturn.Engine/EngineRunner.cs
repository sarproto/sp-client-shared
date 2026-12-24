using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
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
}

public static class EngineLogParser
{
    private static readonly Regex LineRegex = new(
        @"^(?<date>\d{2}\.\d{2}\.\d{4})\s+(?<time>\d{2}:\d{2}:\d{2}\.\d+)\s+(?<level>TRACE|DEBUG|INFO|WARN|ERROR)\s+\[\d+\]\s+(?<message>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static EngineLogLine Parse(string raw)
    {
        var match = LineRegex.Match(raw);
        if (!match.Success)
        {
            var fallbackLevel = raw.Contains("ERROR", StringComparison.OrdinalIgnoreCase) ? LogLevel.Error
                : raw.Contains("WARN", StringComparison.OrdinalIgnoreCase) ? LogLevel.Warn
                : raw.Contains("DEBUG", StringComparison.OrdinalIgnoreCase) ? LogLevel.Debug
                : LogLevel.Info;
            return new EngineLogLine { Level = fallbackLevel, Message = raw, Raw = raw };
        }

        var levelText = match.Groups["level"].Value;
        var level = levelText switch
        {
            "TRACE" => LogLevel.Trace,
            "DEBUG" => LogLevel.Debug,
            "INFO" => LogLevel.Info,
            "WARN" => LogLevel.Warn,
            "ERROR" => LogLevel.Error,
            _ => LogLevel.Info,
        };
        var message = match.Groups["message"].Value.Trim();
        var module = message.Split(' ', 2)[0];
        return new EngineLogLine { Level = level, Message = message, Raw = raw, Module = module };
    }

    public static EngineSignal Detect(EngineLogLine line)
    {
        var message = line.Message;
        if (message.Contains("VPN_SS_CONNECTED", StringComparison.Ordinal))
            return EngineSignal.Connected;
        if (message.Contains("VPN_SS_CONNECTING", StringComparison.Ordinal))
            return EngineSignal.Connecting;
        if (message.Contains("VPN_SS_WAITING_RECOVERY", StringComparison.Ordinal) ||
            message.Contains("VPN_SS_RECOVERING", StringComparison.Ordinal))
            return EngineSignal.Recovering;
        if (message.Contains("VPN_SS_WAITING_FOR_NETWORK", StringComparison.Ordinal))
            return EngineSignal.WaitingForNetwork;
        if (message.Contains("VPN_SS_DISCONNECTED", StringComparison.Ordinal))
            return EngineSignal.Disconnected;

        if (message.Contains("socks5_listener_start: Listening on", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Client has been successfully prepared to run", StringComparison.Ordinal))
            return EngineSignal.ListenerReady;

        if (message.Contains("Failed to ping location", StringComparison.Ordinal) ||
            message.Contains("Failed to connect", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("AUTH_REQUIRED", StringComparison.Ordinal) ||
            message.Contains("authentication", StringComparison.OrdinalIgnoreCase))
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

/// <summary>Supervises the official Saturn client process.</summary>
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
        CancellationToken cancellationToken = default)
    {
        if (IsRunning) throw new InvalidOperationException("The engine is already running");
        if (!File.Exists(executablePath))
            throw new EngineStartException($"Cannot find {_platform.ExecutableName}: {executablePath}");
        if (!File.Exists(configPath))
            throw new EngineStartException("Configuration file not found: " + configPath);

        ConfigPath = configPath;
        _recentErrors.Clear();
        LastError = null;
        _ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _readCts?.Dispose();
        _readCts = new CancellationTokenSource();

        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add(configPath);
        if (OperatingSystem.IsWindows()) startInfo.WindowStyle = ProcessWindowStyle.Hidden;
        startInfo.Environment["RUST_BACKTRACE"] = "1";

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        process.Exited += OnProcessExited;
        try
        {
            if (!process.Start()) throw new EngineStartException("Failed to start the engine process");
        }
        catch (Exception ex) when (ex is not EngineStartException)
        {
            throw new EngineStartException("Failed to start the engine: " + ex.Message);
        }

        lock (_gate)
        {
            _process = process;
            SetState(EngineState.Starting);
        }
        AppLog.Info("engine", $"Started {_platform.ExecutableName} (PID {process.Id}), configuration: {configPath}");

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
            throw new EngineStartException("The engine did not prepare the tunnel in time. " +
                                           (LastError ?? "Check the server address and credentials."));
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
        AppLog.Info("engine", $"Engine process exited (code {exitCode})");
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
        AppLog.Info("engine", "Stopping the engine…");
        var graceful = false;
        try { graceful = _platform.TrySendInterrupt(process); } catch { /* fall back to termination */ }
        if (graceful)
        {
            var limit = timeout ?? TimeSpan.FromSeconds(5);
            var deadline = DateTime.UtcNow + limit;
            while (DateTime.UtcNow < deadline && IsRunning)
                await Task.Delay(150).ConfigureAwait(false);
        }

        if (IsRunning)
        {
            try
            {
                process.Kill(entireProcessTree: true);
                using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await process.WaitForExitAsync(wait.Token).ConfigureAwait(false);
            }
            catch
            {
                // ignore
            }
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
        AppLog.Info("engine", "The engine has stopped");
    }

    public async ValueTask DisposeAsync()
    {
        try { await StopAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { /* ignore */ }
        _readCts?.Dispose();
    }
}
