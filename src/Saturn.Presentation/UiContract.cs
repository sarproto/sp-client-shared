namespace Saturn.Presentation;

/// <summary>
/// Single source of truth for navigation, user-facing copy and the palette used by every
/// platform head (Windows WPF, macOS Avalonia, Android, iOS). Platform heads must render
/// these values instead of duplicating literals so the app stays consistent across platforms.
/// </summary>
public static class UiContract
{
    public sealed record Section(
        string Key,
        string Title,
        string IconKey,
        string Glyph,
        string Group,
        string Subtitle,
        string FriendlySubtitle);

    public static readonly IReadOnlyList<Section> Sections =
    [
        new("dashboard", "Home", "dashboard", "\uE80F", "main", "Connection and statistics", "Turn safety on or off with one tap"),
        new("servers", "Servers", "servers", "\uE968", "main", "Your servers and subscriptions", "Pick a location to connect to"),
        new("routing", "Routing", "routing", "\uE9D5", "more", "Which sites go through the VPN", "Choose which websites go through VPN"),
        new("logs", "Logs", "logs", "\uE8A5", "more", "Application and engine events", "Helpful details if something goes wrong"),
        new("settings", "Settings", "settings", "\uE713", "more", "Application, network and engine", "Appearance, startup, and extra tools"),
    ];

    /// <summary>Keys shown in the mobile tab bar; mirrors the desktop navigation.</summary>
    public static readonly IReadOnlyList<string> MobileTabKeys = Sections.Select(section => section.Key).ToArray();

    public static Section GetSection(string key) =>
        Sections.FirstOrDefault(section => string.Equals(section.Key, key, StringComparison.Ordinal))
        ?? throw new ArgumentOutOfRangeException(nameof(key), key, "Unknown UI section key.");

    public static class Texts
    {
        public const string AddServer = "Add a server";
        public const string AddServerHint = "Paste a saturn:// link to get started";
        public const string PasteLink = "Paste link";
        public const string EmptyServers = "No servers yet";
        public const string EmptyServersHint = "Paste a saturn:// link to add your first server.";
        public const string TurnOn = "Turn On";
        public const string TurnOff = "Turn Off";
        public const string Protected = "Protected";
        public const string NotProtected = "Not protected";
        public const string Welcome = "Welcome!";
        public const string ConnectedTitle = "You're protected!";
        public const string AppsAndWeb = "Apps & Web";
        public const string WholeDevice = "Whole Device";
    }

    /// <summary>Dark/light palette shared by all heads (hex with leading '#').</summary>
    public static class Palette
    {
        public const string Background = "#080C15";
        public const string BackgroundLight = "#EEF3FB";
        public const string Surface = "#141E33";
        public const string SurfaceLight = "#FFFFFF";
        public const string Accent = "#5B8DEF";
        public const string AccentAlt = "#8B5CF6";
        public const string Success = "#10D99B";
        public const string Warning = "#FBBF24";
        public const string Danger = "#FB7185";
        public const string TextPrimary = "#F4F7FC";
        public const string TextPrimaryLight = "#0E192D";
        public const string TextSecondary = "#94A3B8";
        public const string TextMuted = "#7688A6";
    }
}
