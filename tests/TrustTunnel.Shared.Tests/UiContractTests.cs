using System.Globalization;
using TrustTunnel.Presentation;
using TrustTunnel.Presentation.ViewModels;

namespace TrustTunnel.Tests;

public class UiContractTests
{
    [Fact]
    public async Task MainViewModel_Navigation_IsDerivedFromUiContract()
    {
        await using var env = new TestHarness();
        using var main = new MainViewModel(env.Services);

        Assert.Equal(UiContract.Sections.Count, main.NavItems.Count);
        for (var i = 0; i < UiContract.Sections.Count; i++)
        {
            var expected = UiContract.Sections[i];
            var actual = main.NavItems[i];
            Assert.Equal(expected.Key, actual.Key);
            Assert.Equal(expected.Title, actual.Title);
            Assert.Equal(expected.IconKey, actual.IconKey);
            Assert.Equal(expected.Glyph, actual.Glyph);
            Assert.Equal(expected.Group, actual.Group);
            Assert.Equal(expected.Subtitle, UiContract.GetSection(actual.Key).Subtitle);
        }

        foreach (var key in UiContract.MobileTabKeys)
            Assert.Contains(main.NavItems, item => item.Key == key);

        foreach (var item in main.NavItems)
        {
            main.Navigate(item.Key);
            var section = UiContract.GetSection(item.Key);
            Assert.Same(item.Page, main.CurrentPage);
            Assert.Equal(section.Title, main.CurrentTitle);
            Assert.Equal(section.Subtitle, main.CurrentSubtitle);
            Assert.Equal(section.FriendlySubtitle, main.CurrentFriendlySubtitle);
        }
    }

    [Fact]
    public async Task Dashboard_HeroTexts_AreConsistentWithSharedContract()
    {
        await using var env = new TestHarness();
        using var main = new MainViewModel(env.Services);

        Assert.Equal(UiContract.Texts.AddServer, main.Dashboard.HeroTitle);
        Assert.Equal(UiContract.Texts.AddServerHint, main.Dashboard.HeroHint);

        env.AddProfile("Home");
        main.Dashboard.NotifyProfileChanged();
        Assert.Equal(UiContract.Texts.NotProtected, main.Dashboard.HeroTitle);
        Assert.Equal(main.Dashboard.FriendlyStatusHint, main.Dashboard.HeroHint);
    }

    [Fact]
    public void Palette_ContainsValidOpaqueHexColors()
    {
        var fields = typeof(UiContract.Palette)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string));
        var colors = fields.Select(field => (string)field.GetRawConstantValue()!).ToList();
        Assert.NotEmpty(colors);
        foreach (var color in colors)
        {
            Assert.Matches("^#[0-9A-Fa-f]{6}$", color);
            Assert.True(int.TryParse(color.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _));
        }
    }
}
