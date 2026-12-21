using TrustTunnel.AppLogic;
using TrustTunnel.Core.Models;
using TrustTunnel.Core.Persistence;
using TrustTunnel.Core.Platform;

namespace TrustTunnel.Tests;

public class ConnectionControllerTests
{
    [Fact]
    public async Task Connect_PublishesConnectedStatus_TrafficAndRestoresProxyOnDisconnect()
    {
        var session = new FakeVpnSession { Warnings = ["rule skipped"] };
        await using var env = new TestHarness(session: session);
        var profile = env.AddProfile("Main");
        var statuses = new List<ConnectionState>();
        env.Connection.StatusChanged += status => statuses.Add(status.State);

        await env.Connection.ConnectAsync(profile, ConnectionMode.Proxy);

        Assert.Equal(ConnectionState.Connected, env.Connection.State);
        Assert.Equal("Main", env.Connection.GetStatus().ProfileName);
        Assert.True(env.Connection.GetStatus().IsElevated);
        Assert.Equal(["rule skipped"], env.Connection.LastWarnings);
        Assert.Equal(ConnectionMode.Proxy, env.Backend.LastRequest!.Mode);
        Assert.Equal(profile.Id, env.Backend.LastRequest.Profile.Id);
        Assert.True(env.SystemProxy.Active);
        Assert.Equal($"127.0.0.1:{env.State.Settings.ProxyPort}", env.SystemProxy.LastHostPort);
        Assert.Equal(1, env.SystemProxy.CaptureCount);

        var runtime = new RuntimeStateStore(env.Paths).Load();
        Assert.True(runtime.IsConnected);
        Assert.Equal("fake-config.toml", runtime.ConfigPath);
        Assert.NotNull(runtime.ProxySnapshot);
        Assert.Contains(ConnectionState.Connected, statuses);

        session.Traffic = new VpnTrafficCounters
        {
            BytesUp = 1000,
            BytesDown = 2000,
            ActiveConnections = 3,
            RuleHitsProxy = 4,
            RuleHitsDirect = 5,
            RuleHitsBlocked = 6,
        };
        await WaitUntilAsync(() => env.Connection.Traffic.BytesDown == 2000);
        Assert.Equal(1000, env.Connection.Traffic.BytesUp);
        Assert.Equal(3, env.Connection.Traffic.ActiveConnections);
        Assert.Equal(4, env.Connection.Traffic.RuleHitsProxy);
        Assert.Equal(5, env.Connection.Traffic.RuleHitsDirect);
        Assert.Equal(6, env.Connection.Traffic.RuleHitsBlocked);

        await env.Connection.DisconnectAsync();

        Assert.Equal(ConnectionState.Disconnected, env.Connection.State);
        Assert.False(env.SystemProxy.Active);
        Assert.NotNull(env.SystemProxy.Restored);
        Assert.Equal("previous:8080", env.SystemProxy.Restored!.ProxyServer);
        Assert.True(session.StopCount >= 1);
        Assert.False(new RuntimeStateStore(env.Paths).Load().IsConnected);
    }

    [Fact]
    public async Task Connect_TunWithoutPrivileges_ThrowsElevationRequired_AndCleansUp()
    {
        var session = new FakeVpnSession
        {
            StartException = new ElevationRequiredException("--connect-profile \"id\" --mode tun"),
        };
        await using var env = new TestHarness(elevated: false, session: session);
        var profile = env.AddProfile();

        await Assert.ThrowsAsync<ElevationRequiredException>(() =>
            env.Connection.ConnectAsync(profile, ConnectionMode.Tun));

        Assert.Equal(ConnectionState.Disconnected, env.Connection.State);
        Assert.Equal(0, env.SystemProxy.EnableCount);
        Assert.True(session.StopCount >= 1);
        Assert.False(new RuntimeStateStore(env.Paths).Load().IsConnected);
    }

    [Fact]
    public async Task Connect_WhenBackendUnavailable_SurfacesDedicatedException()
    {
        var session = new FakeVpnSession { StartException = new BackendUnavailableException("engine missing") };
        await using var env = new TestHarness(session: session);
        var profile = env.AddProfile();

        var error = await Assert.ThrowsAsync<BackendUnavailableException>(() =>
            env.Connection.ConnectAsync(profile, ConnectionMode.Proxy));

        Assert.Equal("engine missing", error.Message);
        Assert.Equal(ConnectionState.Error, env.Connection.State);
        Assert.Equal("engine missing", env.Connection.GetStatus().Error);
        Assert.Equal(0, env.SystemProxy.EnableCount);
    }

    [Fact]
    public async Task UnexpectedSessionFailure_TransitionsToError_AndStopsSession()
    {
        var session = new FakeVpnSession();
        await using var env = new TestHarness(session: session);
        env.State.Settings.AutoReconnect = false;
        var profile = env.AddProfile();
        await env.Connection.ConnectAsync(profile, ConnectionMode.Proxy);

        session.SimulateRecovering();
        Assert.Equal(ConnectionState.Reconnecting, env.Connection.State);

        session.SimulateFailure("engine exploded");
        await WaitUntilAsync(() => env.Connection.State == ConnectionState.Error);

        Assert.Equal("engine exploded", env.Connection.GetStatus().Error);
        Assert.True(session.StopCount >= 1);
        Assert.False(env.SystemProxy.Active);
    }

    [Fact]
    public async Task RecoverStaleSession_RestoresProxy_CleansProcesses_AndClearsRuntime()
    {
        await using var env = new TestHarness();
        var snapshot = new SystemProxySnapshot
        {
            Existed = true, ProxyEnable = 1, ProxyServer = "http=127.0.0.1:9999", ProxyOverride = "<local>",
        };
        new RuntimeStateStore(env.Paths).Save(new RuntimeState
        {
            IsConnected = true, Mode = ConnectionMode.Proxy, ProxySnapshot = snapshot,
        });

        env.Connection.RecoverStaleSession();

        Assert.NotNull(env.SystemProxy.Restored);
        Assert.Equal("http=127.0.0.1:9999", env.SystemProxy.Restored!.ProxyServer);
        Assert.Equal(1, env.Backend.StaleCleanupCount);
        Assert.False(new RuntimeStateStore(env.Paths).Load().IsConnected);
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
