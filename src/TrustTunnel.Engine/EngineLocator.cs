using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using TrustTunnel.Core.Platform;

namespace TrustTunnel.Engine;

/// <summary>
/// Finds, validates and downloads the official TrustTunnel client for the current
/// <see cref="IEnginePlatform"/>. File-system locations come from <see cref="IAppPaths"/>,
/// so the same code runs on every desktop host.
/// </summary>
public sealed class EngineLocator(IAppPaths paths, IEnginePlatform platform)
{
    public string ExecutableName => platform.ExecutableName;
    public string BundledExecutablePath => Path.Combine(paths.BundledEngineDirectory, ExecutableName);

    public EngineInfo? Find(string? configuredPath = null)
    {
        var candidates = new List<(string Exe, string Dir, bool Bundled)>();
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            var path = ExpandPath(configuredPath.Trim().Trim('"'));
            if (Directory.Exists(path))
                candidates.Add((Path.Combine(path, ExecutableName), path, false));
            else
                candidates.Add((path, Path.GetDirectoryName(path) ?? AppContext.BaseDirectory, false));
        }
        candidates.Add((Path.Combine(paths.Engine, ExecutableName), paths.Engine, false));
        candidates.Add((BundledExecutablePath, paths.BundledEngineDirectory, true));

        foreach (var (exe, dir, bundled) in candidates)
        {
            if (!File.Exists(exe)) continue;
            CopyMissingRuntimeFiles(dir);
            return new EngineInfo(exe, dir, GetVersion(exe), bundled);
        }
        return null;
    }

    private void CopyMissingRuntimeFiles(string targetDirectory)
    {
        foreach (var file in platform.RuntimeFiles)
        {
            var target = Path.Combine(targetDirectory, file);
            if (File.Exists(target)) continue;
            var bundled = Path.Combine(paths.BundledEngineDirectory, file);
            if (!File.Exists(bundled)) continue;
            try { File.Copy(bundled, target, overwrite: true); } catch { /* ignore */ }
        }
    }

    private static string ExpandPath(string path)
    {
        path = Environment.ExpandEnvironmentVariables(path);
        if (path.StartsWith("~/", StringComparison.Ordinal) || path == "~")
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home)) path = Path.Combine(home, path.Length == 1 ? "" : path[2..]);
        }
        return path;
    }

    public static string GetVersion(string executablePath)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executablePath,
                Arguments = "--version",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            if (OperatingSystem.IsWindows()) startInfo.WindowStyle = ProcessWindowStyle.Hidden;
            using var process = Process.Start(startInfo);
            if (process == null) return "";
            var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit(5000);
            var line = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
            return line.Length > 80 ? line[..80] : line;
        }
        catch
        {
            return "";
        }
    }

    public async Task<EngineDownloadResult> DownloadLatestAsync(
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        paths.EnsureRoot();
        progress?.Report((2, "Fetching latest version info…"));
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("TrustTunnelUI/1.0");

        var json = await http.GetStringAsync(
            "https://api.github.com/repos/TrustTunnel/TrustTunnelClient/releases/latest", cancellationToken)
            .ConfigureAwait(false);
        using var document = JsonDocument.Parse(json);
        var tag = document.RootElement.GetProperty("tag_name").GetString() ?? "latest";
        var asset = document.RootElement.GetProperty("assets").EnumerateArray()
            .FirstOrDefault(a => (a.GetProperty("name").GetString() ?? "")
                .Contains(platform.DownloadAssetMarker, StringComparison.OrdinalIgnoreCase)
                && a.GetProperty("name").GetString()!.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
        if (asset.ValueKind == JsonValueKind.Undefined)
            throw new InvalidOperationException(
                $"The latest release has no build for {platform.DownloadAssetMarker}");
        var assetName = asset.GetProperty("name").GetString()!;
        var url = asset.GetProperty("browser_download_url").GetString()!;
        var size = asset.GetProperty("size").GetInt64();

        var tempZip = Path.Combine(Path.GetTempPath(), "ttui-engine-" + Guid.NewGuid().ToString("N") + ".zip");
        progress?.Report((5, "Downloading the engine…"));
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var output = File.Create(tempZip))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    total += read;
                    if (size > 0)
                        progress?.Report((5 + 85.0 * total / size, $"Downloading… {total * 100 / size}%"));
                }
            }

            progress?.Report((92, "Extracting…"));
            var extractDir = Path.Combine(Path.GetTempPath(), "ttui-engine-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(extractDir);
            try
            {
                ZipFile.ExtractToDirectory(tempZip, extractDir);
                var exe = Directory.EnumerateFiles(extractDir, ExecutableName, SearchOption.AllDirectories).FirstOrDefault()
                          ?? throw new InvalidOperationException($"The archive does not contain {ExecutableName}");
                var sourceDir = Path.GetDirectoryName(exe)!;
                foreach (var file in new[] { ExecutableName, "LICENSE.txt", "WINTUN_LICENSE.txt" }
                             .Concat(platform.RuntimeFiles).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var source = Path.Combine(sourceDir, file);
                    if (File.Exists(source))
                        File.Copy(source, Path.Combine(paths.Engine, file), overwrite: true);
                }
                if (!File.Exists(Path.Combine(paths.Engine, ExecutableName)))
                    throw new InvalidOperationException("Failed to install the engine");
            }
            finally
            {
                try { Directory.Delete(extractDir, recursive: true); } catch { /* ignore */ }
            }
            progress?.Report((100, "Done"));
            return new EngineDownloadResult(tag, assetName);
        }
        finally
        {
            try { File.Delete(tempZip); } catch { /* ignore */ }
        }
    }
}
