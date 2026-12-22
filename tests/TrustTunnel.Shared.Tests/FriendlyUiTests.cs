using TrustTunnel.Core.Models;
using TrustTunnel.Core.Utils;
using TrustTunnel.Presentation.ViewModels;

namespace TrustTunnel.Tests;

public class FriendlyUiTests
{
    [Theory]
    [InlineData(-1, "unknown", "—")]
    [InlineData(0, "unknown", "—")]
    [InlineData(42, "good", "Fast")]
    [InlineData(90, "good", "Fast")]
    [InlineData(140, "ok", "OK")]
    [InlineData(220, "ok", "OK")]
    [InlineData(350, "slow", "Slow")]
    public void Humanize_PingQualityAndLabel_ClassifiesLatency(int ms, string expectedQuality, string expectedLabel)
    {
        Assert.Equal(expectedQuality, Humanize.PingQuality(ms));
        Assert.Equal(expectedLabel, Humanize.PingLabel(ms));
    }

    [Fact]
    public void Humanize_FriendlyError_SimplifiesTechnicalMessages()
    {
        Assert.Contains("answer in time", Humanize.FriendlyError("Request timed out after 50s"));
        Assert.Contains("reach this server", Humanize.FriendlyError("Connection refused"));
        Assert.Contains("login key", Humanize.FriendlyError("HTTP 401 Unauthorized"));
        Assert.Contains("safety lock", Humanize.FriendlyError("TLS handshake failed"));
        Assert.Contains("Try Again", Humanize.FriendlyError(null));
    }

    [Fact]
    public async Task DashboardViewModel_ExposesFriendlyKidReadableState()
    {
        await using var env = new TestHarness();
        using var main = new MainViewModel(env.Services);

        Assert.Equal("Welcome!", main.Dashboard.FriendlyStatusTitle);
        Assert.Equal("Off", main.SidebarFriendlyStatus);

        var profile = env.AddProfile("Netherlands");
        main.Dashboard.NotifyProfileChanged();

        Assert.Equal("Not protected", main.Dashboard.FriendlyStatusTitle);
        Assert.Equal("Turn On", main.Dashboard.FriendlyConnectLabel);
        Assert.Equal("Apps & Web", main.Dashboard.FriendlyModeTitle);
        Assert.True(main.Dashboard.IsIdle);
        Assert.False(main.Dashboard.IsProtected);

        await main.Dashboard.ConnectProfileAsync(profile);
        Assert.Equal("You're protected!", main.Dashboard.FriendlyStatusTitle);
        Assert.Equal("Turn Off", main.Dashboard.FriendlyConnectLabel);
        Assert.Equal("Protected", main.SidebarFriendlyStatus);
        Assert.True(main.Dashboard.IsProtected);

        await env.Connection.DisconnectAsync();
        Assert.Equal("Not protected", main.Dashboard.FriendlyStatusTitle);
        Assert.True(main.Dashboard.IsIdle);
    }

    [Fact]
    public async Task MainViewModel_GroupsNavItemsAndProvidesFriendlySubtitles()
    {
        await using var env = new TestHarness();
        using var main = new MainViewModel(env.Services);

        Assert.Equal(2, main.NavItems.Count(n => n.Group == "main"));
        Assert.Equal(3, main.NavItems.Count(n => n.Group == "more"));
        Assert.Equal("Turn safety on or off with one tap", main.CurrentFriendlySubtitle);

        main.Navigate("servers");
        Assert.Equal("Pick a location to connect to", main.CurrentFriendlySubtitle);
    }

    [Fact]
    public void ProfileItem_ReportsPingQuality()
    {
        var profile = new Profile { Name = "Finland" };
        var item = new ProfileItem(profile);
        Assert.False(item.HasPing);
        Assert.Equal("unknown", item.PingQuality);

        item.SetPing(48);
        Assert.True(item.HasPing);
        Assert.Equal("good", item.PingQuality);
        Assert.Equal("Fast", item.PingQualityText);
        Assert.Equal("48 ms", item.PingText);
    }
}
