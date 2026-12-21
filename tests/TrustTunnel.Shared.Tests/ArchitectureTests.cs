using System.Reflection;
using TrustTunnel.AppLogic;
using TrustTunnel.Core.State;
using TrustTunnel.Desktop;
using TrustTunnel.Engine;
using TrustTunnel.Presentation.ViewModels;
using TrustTunnel.Routing;

namespace TrustTunnel.Tests;

/// <summary>
/// Guards the portability boundary: shared projects must stay plain net10.0 libraries without
/// WPF, WinForms or Windows-specific adapter references.
/// </summary>
public class ArchitectureTests
{
    private static readonly string[] ForbiddenAssemblies =
    [
        "PresentationFramework", "PresentationCore", "WindowsBase", "System.Windows.Forms",
        "System.Drawing", "TrustTunnel.Platform.Windows", "TrustTunnel.App",
    ];

    public static IEnumerable<object[]> PortableAssemblies()
    {
        yield return [typeof(AppState).Assembly];
        yield return [typeof(EngineLocator).Assembly];
        yield return [typeof(SocksRouter).Assembly];
        yield return [typeof(DesktopVpnBackend).Assembly];
        yield return [typeof(ConnectionController).Assembly];
        yield return [typeof(MainViewModel).Assembly];
    }

    [Theory]
    [MemberData(nameof(PortableAssemblies))]
    public void PortableAssembly_DoesNotReferenceDesktopUiOrWindowsAdapters(Assembly assembly)
    {
        var references = assembly.GetReferencedAssemblies().Select(reference => reference.Name ?? "").ToList();
        foreach (var forbidden in ForbiddenAssemblies)
            Assert.DoesNotContain(forbidden, references, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void AppLogic_DoesNotReferenceConcreteDesktopBackend()
    {
        var references = typeof(ConnectionController).Assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name ?? "").ToList();
        Assert.DoesNotContain("TrustTunnel.Desktop", references);
        Assert.DoesNotContain("TrustTunnel.Engine", references);
        Assert.DoesNotContain("TrustTunnel.Routing", references);
    }

    [Fact]
    public void PortableAssemblies_AreNotMarkedAsWindowsOnly()
    {
        var portable = PortableAssemblies().Select(row => (Assembly)row[0]).ToList();
        foreach (var assembly in portable)
        {
            var platformAttributes = assembly.GetCustomAttributes()
                .Where(attribute => attribute.GetType().Name == "TargetPlatformAttribute")
                .Select(attribute => attribute.ToString() ?? "")
                .ToList();
            Assert.DoesNotContain(platformAttributes, value =>
                value.Contains("Windows", StringComparison.OrdinalIgnoreCase));
        }
    }
}
