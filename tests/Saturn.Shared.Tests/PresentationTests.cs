using Saturn.Core.DeepLink;
using Saturn.Core.Models;
using Saturn.Presentation.ViewModels;

namespace Saturn.Tests;

public class PresentationTests
{
    [Fact]
    public async Task MainViewModel_Navigates_Connects_And_UpdatesSidebar()
    {
        await using var env = new TestHarness();
        var profile = env.AddProfile("Main");
        using var main = new MainViewModel(env.Services);

        Assert.Equal("Main", main.SidebarServer);
        Assert.Equal("Not connected", main.SidebarStatus);
        Assert.Equal(5, main.NavItems.Count);
        Assert.Equal("dashboard", main.CurrentNav.Key);

        main.Navigate("routing");
        Assert.Same(main.Routing, main.CurrentPage);
        Assert.Equal("Routing", main.CurrentTitle);
        Assert.Contains("VPN", main.CurrentSubtitle);

        await main.Dashboard.ConnectProfileAsync(profile);
        Assert.Equal(ConnectionState.Connected, env.Connection.State);
        Assert.Equal("Proxy connected", main.SidebarStatus);
        Assert.True(main.Dashboard.IsConnected);
        Assert.Equal("Disconnect", main.Dashboard.ConnectLabel);

        await env.Connection.DisconnectAsync();
        Assert.Equal(ConnectionState.Disconnected, env.Connection.State);
        Assert.Equal("Not connected", main.SidebarStatus);
        Assert.True(main.Dashboard.IsDisconnected);
    }

    [Fact]
    public async Task ServersViewModel_Filters_And_Selects_WithoutWpfCollectionView()
    {
        await using var env = new TestHarness();
        env.AddProfile("Alpha");
        env.AddProfile("Beta");
        using var main = new MainViewModel(env.Services);

        Assert.Equal(2, main.Servers.Items.Count);
        main.Servers.SearchText = "bet";
        var visible = Assert.Single(main.Servers.Items);
        Assert.Equal("Beta", visible.Name);
        Assert.Equal(2, main.Servers.Count);

        main.Servers.SearchText = "";
        Assert.Equal(2, main.Servers.Items.Count);

        main.Navigate("settings");
        main.Servers.Select(main.Servers.Items[0]);
        Assert.Equal("dashboard", main.CurrentNav.Key);
        Assert.Equal(main.Servers.Items[0].Id, env.State.Settings.LastProfileId);
        Assert.True(main.Servers.Items[0].IsActive);
    }

    [Fact]
    public async Task ImportViewModel_Paste_UsesClipboardPort()
    {
        await using var env = new TestHarness();
        var endpoint = new EndpointConfig
        {
            Hostname = "vpn.example.com",
            Addresses = ["203.0.113.10:443"],
            DevicePrivateKey = Saturn.Core.Crypto.Ed25519.GenerateKeyPair().PrivateKeyHex,
        };
        var link = DeepLinkCodec.Encode(endpoint, "Pasted server");
        env.Clipboard.Text = link;
        var vm = new ImportViewModel("", env.Clipboard);

        vm.PasteCommand.Execute(null);
        for (var i = 0; i < 50 && vm.Text != link; i++) await Task.Delay(10);

        Assert.Equal(link, vm.Text);
        Assert.True(vm.IsValid);
        Assert.Equal("saturn://v1 link", vm.Kind);
        Assert.Equal("Pasted server", vm.Result!.Profile.Name);
        Assert.Contains("vpn.example.com", vm.Preview);
    }

    [Fact]
    public async Task SettingsViewModel_DelegatesPlatformSpecificActions()
    {
        await using var env = new TestHarness();
        using var main = new MainViewModel(env.Services);
        var settings = main.Settings;
        settings.CheckEngineCommand.Execute(null);

        Assert.True(settings.EngineFound);
        Assert.Equal("Bundled engine is ready", settings.EngineStatus);
        Assert.Equal("1.2.3", settings.EngineVersion);
        Assert.Equal("", env.State.Settings.EnginePath);
        Assert.Equal("1.0.0 · TestOS", settings.Version);

        settings.ThemeIndex = (int)AppTheme.Light;
        Assert.Equal(AppTheme.Light, env.State.Settings.Theme);
        Assert.Contains(AppTheme.Light, env.Theme.Applied);

        settings.LaunchAtStartup = true;
        Assert.True(env.Startup.Enabled);
        Assert.True(env.State.Settings.StartWithWindows);

        settings.RegisterProtocol = true;
        Assert.True(env.Protocol.Registered);
        settings.RegisterProtocol = false;
        Assert.False(env.Protocol.Registered);

        settings.OpenLinkCommand.Execute("https://example.com/help");
        Assert.Contains("https://example.com/help", env.Shell.Urls);
        settings.OpenLogsFolderCommand.Execute(null);
        Assert.Contains(env.Paths.Logs, env.Shell.Folders);

        settings.RestartElevatedCommand.Execute(null);
        Assert.Equal(1, env.Privileges.RelaunchCount);
        Assert.True(env.Lifecycle.ShutDown);
    }

    [Fact]
    public async Task RoutingViewModel_ImportsAndExports_ThroughPortableDialogs()
    {
        await using var env = new TestHarness();
        using var main = new MainViewModel(env.Services);
        var exportPath = Path.Combine(env.Root, "routing-export.json");
        env.Dialogs.FileToSave = exportPath;

        main.Routing.ExportRulesCommand.Execute(null);

        Assert.True(File.Exists(exportPath));
        Assert.Contains("Exported", env.Dialogs.Infos);
        var before = main.Routing.Rules.Count;
        env.Dialogs.FileToOpen = exportPath;
        env.Dialogs.ConfirmResult = true;
        main.Routing.ImportRulesCommand.Execute(null);
        Assert.Equal(before * 2, main.Routing.Rules.Count);
    }

    [Fact]
    public async Task LogsViewModel_CopiesAndExports_ThroughPorts()
    {
        await using var env = new TestHarness();
        using var main = new MainViewModel(env.Services);
        var exportPath = Path.Combine(env.Root, "app-export.log");
        env.Dialogs.FileToSave = exportPath;

        main.Logs.ExportCommand.Execute(null);
        Assert.True(File.Exists(exportPath));

        main.Logs.CopyVisibleCommand.Execute(null);
        for (var i = 0; i < 50 && env.Clipboard.Text == null; i++) await Task.Delay(10);
        Assert.NotNull(env.Clipboard.Text);

        main.Logs.OpenFolderCommand.Execute(null);
        Assert.Contains(env.Paths.Logs, env.Shell.Folders);
    }
}
