using System.IO;

namespace QuotaRings;

public static class Paths
{
    /// <summary>Set QUOTARINGS_HOME to keep all data in one folder instead, e.g. for testing.</summary>
    private static readonly string? Home = Environment.GetEnvironmentVariable("QUOTARINGS_HOME") is { Length: > 0 } home ? home : null;

    /// <summary>%APPDATA%\QuotaRings: settings and the latest numbers.</summary>
    public static string AppData { get; } = Home ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "QuotaRings");

    /// <summary>%LOCALAPPDATA%\QuotaRings\WebView2: one browser profile per account.</summary>
    public static string WebData { get; } = Home is not null ? Path.Combine(Home, "WebView2") :
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuotaRings", "WebView2");

    public static string Settings => Path.Combine(AppData, "settings.json");
    public static string Snapshot => Path.Combine(AppData, "snapshot.json");
}
