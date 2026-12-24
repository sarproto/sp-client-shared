using Saturn.Core.Models;
using Saturn.Core.Persistence;
using Saturn.Core.Platform;
using Saturn.Core.State;

namespace Saturn.Tests;

public class PersistenceTests
{
    [Fact]
    public void AppState_EncryptsSecretsAtRest_AndReloadsThroughInjectedPorts()
    {
        var root = Path.Combine(Path.GetTempPath(), "st-persist-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new AppPaths(root, Path.Combine(root, "bundled"));
            var protector = new Base64SecretProtector();
            var state = new AppState(paths, protector);
            state.Settings.RouterUsername = "router-user";
            state.Settings.RouterPassword = "router-password";
            state.SaveSettings();
                var (devPriv, _) = Saturn.Core.Crypto.Ed25519.GenerateKeyPair();
                state.AddProfile(new Profile
                {
                    Name = "Encrypted",
                    Endpoint = new EndpointConfig
                    {
                        Hostname = "vpn.example.com",
                        Addresses = ["203.0.113.10:443"],
                        DevicePrivateKey = devPriv,
                        SubscriptionUrl = "https://user:pass@vpn.example.com/sub",
                    },
                });

                var settingsJson = File.ReadAllText(paths.SettingsFile);
                var profilesJson = File.ReadAllText(paths.ProfilesFile);
                Assert.DoesNotContain("router-password", settingsJson);
                Assert.DoesNotContain(devPriv, profilesJson);
                Assert.DoesNotContain("user:pass", profilesJson);
                Assert.Contains("plain1:", profilesJson);

                var reloaded = new AppState(paths, protector);
                Assert.Equal("router-password", reloaded.Settings.RouterPassword);
                var profile = Assert.Single(reloaded.Profiles);
                Assert.Equal(devPriv, profile.DevicePrivateKey);
                Assert.Equal("https://user:pass@vpn.example.com/sub", profile.SubscriptionUrl);
                Assert.Equal(profile.Id, reloaded.Settings.LastProfileId);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void RuntimeStateStore_RoundTrips_GenericProxySnapshot()
    {
        var root = Path.Combine(Path.GetTempPath(), "st-runtime-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new AppPaths(root, Path.Combine(root, "bundled"));
            var store = new RuntimeStateStore(paths);
            store.Save(new RuntimeState
            {
                IsConnected = true,
                Mode = ConnectionMode.Proxy,
                ConfigPath = "runtime/client.toml",
                ProxySnapshot = new SystemProxySnapshot
                {
                    Existed = true,
                    ProxyEnable = 1,
                    ProxyServer = "http=127.0.0.1:10808",
                    ProxyOverride = "<local>",
                    AutoConfigUrl = "http://wpad/wpad.dat",
                    NativeState = "{\"networksetup\":\"snapshot\"}",
                },
            });

            var loaded = store.Load();
            Assert.True(loaded.IsConnected);
            Assert.Equal(ConnectionMode.Proxy, loaded.Mode);
            Assert.Equal("runtime/client.toml", loaded.ConfigPath);
            Assert.NotNull(loaded.ProxySnapshot);
            Assert.Equal("http=127.0.0.1:10808", loaded.ProxySnapshot!.ProxyServer);
            Assert.Equal("http://wpad/wpad.dat", loaded.ProxySnapshot.AutoConfigUrl);
            Assert.Contains("networksetup", loaded.ProxySnapshot.NativeState);

            store.Clear();
            Assert.False(store.Load().IsConnected);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
        }
    }
}
