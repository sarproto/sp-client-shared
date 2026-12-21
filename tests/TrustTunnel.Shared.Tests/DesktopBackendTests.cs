using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using TrustTunnel.Core.Models;
using TrustTunnel.Core.Platform;
using TrustTunnel.Desktop;

namespace TrustTunnel.Tests;

public class DesktopBackendTests
{
    [Fact]
    public async Task DesktopBackend_StartsFakeEngine_Router_AndStopsCleanly()
    {
        var root = Path.Combine(Path.GetTempPath(), "ttui-desktop-" + Guid.NewGuid().ToString("N"));
        var paths = new AppPaths(root, Path.Combine(AppContext.BaseDirectory, "engine"));
        paths.EnsureRoot();
        var fakeEngine = Path.Combine(AppContext.BaseDirectory, "fakeengine", "FakeTrustTunnelEngine.exe");
        if (!OperatingSystem.IsWindows() || !File.Exists(fakeEngine))
        {
            // The fake engine is a Windows apphost; the portable layers are covered by other tests.
            try { Directory.Delete(root, true); } catch { /* ignore */ }
            return;
        }

        var proxyPort = TestUtil.FreeTcpPort();
        var enginePort = TestUtil.FreeTcpPort();
        var settings = new AppSettings
        {
            Mode = ConnectionMode.Proxy,
            ProxyPort = proxyPort,
            EngineSocksPort = enginePort,
            EnginePath = fakeEngine,
            LogLevel = "info",
            AllowLanConnections = false,
        };
        var profile = new Profile
        {
            Name = "Desktop backend test",
            Endpoint = new EndpointConfig
            {
                Hostname = "localhost",
                Addresses = ["127.0.0.1:9"],
                Username = "user",
                Password = "pass",
                SkipVerification = true,
                HasIpv6 = false,
            },
        };
        var platform = new TestEnginePlatform();
        var privileges = new FakePrivileges { IsElevated = true };
        var backend = new DesktopVpnBackend(
            paths,
            new ProcessEngineManager(paths, platform),
            platform,
            new NullProcessResolver(),
            new NullTrafficMeter(),
            privileges);
        var request = new VpnSessionRequest
        {
            Profile = profile,
            Settings = settings,
            Mode = ConnectionMode.Proxy,
            Rules = [],
            Routing = new RoutingSettings { FinalAction = RuleAction.Proxy, BypassPrivateNetworks = false },
        };

        var session = backend.CreateSession(request);
        try
        {
            await session.StartAsync();

            Assert.Equal(VpnSessionState.Connected, session.State);
            Assert.True(session.ProcessId > 0);
            Assert.NotNull(session.ConfigPath);
            Assert.True(File.Exists(session.ConfigPath));
            var configPath = session.ConfigPath!;

            using (var probe = new TcpClient())
            {
                await probe.ConnectAsync(IPAddress.Loopback, proxyPort);
                Assert.True(probe.Connected);
            }

            await session.StopAsync(TimeSpan.FromSeconds(3));

            Assert.Equal(VpnSessionState.Stopped, session.State);
            Assert.False(File.Exists(configPath));
            await WaitUntilAsync(() => !IsProcessAlive(session.ProcessId));
        }
        finally
        {
            await session.DisposeAsync();
            try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public async Task DesktopBackend_TunWithoutElevation_ThrowsBeforeWritingConfig()
    {
        var root = Path.Combine(Path.GetTempPath(), "ttui-desktop-tun-" + Guid.NewGuid().ToString("N"));
        var paths = new AppPaths(root, Path.Combine(AppContext.BaseDirectory, "engine"));
        paths.EnsureRoot();
        try
        {
            var platform = new TestEnginePlatform();
            var backend = new DesktopVpnBackend(paths, new ProcessEngineManager(paths, platform), platform,
                new NullProcessResolver(), new NullTrafficMeter(), new FakePrivileges { IsElevated = false });
            var profile = new Profile
            {
                Endpoint = new EndpointConfig { Hostname = "localhost", Addresses = ["127.0.0.1:9"] },
            };
            var request = new VpnSessionRequest
            {
                Profile = profile,
                Settings = new AppSettings { Mode = ConnectionMode.Tun },
                Mode = ConnectionMode.Tun,
                Rules = [],
                Routing = new RoutingSettings(),
            };

            await using var session = backend.CreateSession(request);
            var error = await Assert.ThrowsAsync<ElevationRequiredException>(() => session.StartAsync());
            Assert.Contains("--mode tun", error.Arguments);
            Assert.Empty(Directory.GetFiles(paths.Runtime));
            Assert.Equal(VpnSessionState.Stopped, session.State);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
        }
    }

    private static bool IsProcessAlive(int pid)
    {
        if (pid <= 0) return false;
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 4000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Condition was not met in time");
            await Task.Delay(25);
        }
    }
}
