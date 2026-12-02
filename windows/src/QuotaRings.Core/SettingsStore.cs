using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace QuotaRings.Core;

[JsonConverter(typeof(JsonStringEnumConverter<WidgetSize>))]
public enum WidgetSize
{
    [JsonStringEnumMemberName("small")] Small,
    [JsonStringEnumMemberName("medium")] Medium,
    [JsonStringEnumMemberName("large")] Large,
}

/// <summary>One floating desktop widget.</summary>
public sealed record WidgetConfig
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public WidgetSize Size { get; init; } = WidgetSize.Medium;
    public double? Left { get; init; }
    public double? Top { get; init; }
    /// <summary>Account ids to show; empty shows all of them.</summary>
    public IReadOnlyList<string> Accounts { get; init; } = [];
    public bool Topmost { get; init; }
    public double Scale { get; init; } = 1;
    /// <summary>How the widget attaches to screen edges when dragged near them.</summary>
    public SnapMode Snap { get; init; } = SnapMode.Ball;
    /// <summary>Shrunk to a half-hidden ball on a screen edge; hovering it opens the widget.</summary>
    public bool Docked { get; init; }
    public DockEdge? DockEdge { get; init; }
    /// <summary>The docked ball's centre, in physical pixels; it also identifies the monitor.</summary>
    public int? DockX { get; init; }
    public int? DockY { get; init; }
}

[JsonConverter(typeof(JsonStringEnumConverter<SnapMode>))]
public enum SnapMode
{
    /// <summary>Dragging shrinks the widget to a ball, which docks half-hidden on a nearby edge.</summary>
    [JsonStringEnumMemberName("ball")] Ball,
    /// <summary>The widget stays a window and aligns with an edge it is dropped near.</summary>
    [JsonStringEnumMemberName("window")] Window,
    [JsonStringEnumMemberName("none")] None,
}

[JsonConverter(typeof(JsonStringEnumConverter<DockEdge>))]
public enum DockEdge
{
    [JsonStringEnumMemberName("left")] Left,
    [JsonStringEnumMemberName("top")] Top,
    [JsonStringEnumMemberName("right")] Right,
    [JsonStringEnumMemberName("bottom")] Bottom,
}

public sealed record AppSettings
{
    public IReadOnlyList<AccountConfig> Accounts { get; init; } = [];
    public AppLanguage Language { get; init; } = AppLanguage.System;
    public int RefreshMinutes { get; init; } = 5;
    public bool ShowSeconds { get; init; } = true;
    public IReadOnlyList<WidgetConfig>? Widgets { get; init; }
    /// <summary>Accounts whose widget was closed: shown in no widget until shown again.</summary>
    public IReadOnlyList<string> HiddenAccounts { get; init; } = [];
    /// <summary>Login stores of removed accounts that still have to be deleted.</summary>
    public IReadOnlyList<Guid> PendingRemovals { get; init; } = [];

    public static readonly int[] RefreshChoices = [2, 5, 10, 15];
}

public static class JsonOptions
{
    public static readonly JsonSerializerOptions Default = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

/// <summary>Never replaces an unreadable configuration merely because the app was opened. A recovery
/// copy preserves every original byte; independent account records are recovered one by one.</summary>
public sealed class SettingsStore(string path)
{
    public string Path { get; } = path;
    private string BackupPath => Path + ".bak";

    public (AppSettings Settings, bool NeedsRecovery) Load()
    {
        if (!File.Exists(Path)) return (new AppSettings(), false);
        var bytes = File.ReadAllBytes(Path);
        var text = WithoutBom(bytes);
        if (Decode(text) is { } settings) return (Normalize(settings), false);

        PreserveUnreadable(bytes);
        if (Recover(text) is { } recovered) return (Normalize(recovered), true);
        var backup = File.Exists(BackupPath) ? Decode(WithoutBom(File.ReadAllBytes(BackupPath))) : null;
        return (Normalize(backup ?? new AppSettings()), true);
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var data = JsonSerializer.SerializeToUtf8Bytes(settings, JsonOptions.Default);
        if (File.Exists(Path))
        {
            var old = File.ReadAllBytes(Path);
            if (Decode(WithoutBom(old)) is not null) File.WriteAllBytes(BackupPath, old);
            else PreserveUnreadable(old);
        }
        var temp = Path + ".tmp";
        File.WriteAllBytes(temp, data);
        File.Move(temp, Path, overwrite: true);
        if (!File.Exists(BackupPath)) File.WriteAllBytes(BackupPath, data);
    }

    /// <summary>Notepad and PowerShell may save UTF-8 with a byte order mark, which the JSON reader rejects.</summary>
    private static byte[] WithoutBom(byte[] bytes) =>
        bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? bytes[3..] : bytes;

    private void PreserveUnreadable(byte[] bytes)
    {
        var directory = System.IO.Path.GetDirectoryName(Path)!;
        var name = System.IO.Path.GetFileNameWithoutExtension(Path);
        foreach (var existing in Directory.EnumerateFiles(directory, name + ".recovery-*.json"))
            if (File.ReadAllBytes(existing).AsSpan().SequenceEqual(bytes)) return;
        File.WriteAllBytes(System.IO.Path.Combine(directory, $"{name}.recovery-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json"), bytes);
    }

    private static AppSettings? Decode(byte[] bytes)
    {
        try
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(bytes, JsonOptions.Default);
            if (settings is null || settings.Accounts.Select(a => a.Id).Distinct().Count() != settings.Accounts.Count) return null;
            return settings;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Recover independent records instead of dropping everything for one malformed row.</summary>
    private static AppSettings? Recover(byte[] bytes)
    {
        JsonObject? root;
        try { root = JsonNode.Parse(bytes) as JsonObject; }
        catch (JsonException) { return null; }
        if (root is null) return null;
        T? Field<T>(string key)
        {
            try { return root[key] is { } node ? node.Deserialize<T>(JsonOptions.Default) : default; }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { return default; }
        }
        var seen = new HashSet<Guid>();
        var accounts = new List<AccountConfig>();
        foreach (var row in root["accounts"] as JsonArray ?? [])
        {
            AccountConfig? account;
            try { account = row?.Deserialize<AccountConfig>(JsonOptions.Default); }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { continue; }
            if (account is not null && seen.Add(account.Id)) accounts.Add(account);
        }
        if (accounts.Count == 0) return null;
        var defaults = new AppSettings();
        return new AppSettings
        {
            Accounts = accounts,
            Language = Field<AppLanguage?>("language") ?? defaults.Language,
            RefreshMinutes = Field<int?>("refreshMinutes") ?? defaults.RefreshMinutes,
            ShowSeconds = Field<bool?>("showSeconds") ?? defaults.ShowSeconds,
            Widgets = Field<List<WidgetConfig>>("widgets"),
            HiddenAccounts = Field<List<string>>("hiddenAccounts") ?? [],
            PendingRemovals = Field<List<Guid>>("pendingRemovals") ?? [],
        };
    }

    private static AppSettings Normalize(AppSettings settings) => settings with
    {
        RefreshMinutes = AppSettings.RefreshChoices.Contains(settings.RefreshMinutes) ? settings.RefreshMinutes : 5,
    };
}

public static class SnapshotStore
{
    public static QuotaSnapshot? Load(string path)
    {
        try { return JsonSerializer.Deserialize<QuotaSnapshot>(File.ReadAllBytes(path), JsonOptions.Default); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    public static void Save(string path, QuotaSnapshot snapshot)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(snapshot, JsonOptions.Default));
        File.Move(temp, path, overwrite: true);
    }
}
