using System.Globalization;
using System.Text.Json.Serialization;

namespace QuotaRings.Core;

/// <summary>Interface language. <c>System</c> follows the Windows display language.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AppLanguage>))]
public enum AppLanguage
{
    [JsonStringEnumMemberName("system")] System,
    [JsonStringEnumMemberName("zh")] Zh,
    [JsonStringEnumMemberName("en")] En,
}

public static class Lang
{
    /// <summary>The language chosen in settings; used for messages created outside a render.</summary>
    public static AppLanguage Current { get; set; } = AppLanguage.System;

    /// <summary>Overridable for tests.</summary>
    public static Func<string> SystemLanguage { get; set; } = () => CultureInfo.CurrentUICulture.Name;

    public static AppLanguage Resolved(this AppLanguage language)
    {
        if (language != AppLanguage.System) return language;
        return SystemLanguage().StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? AppLanguage.Zh : AppLanguage.En;
    }

    public static bool IsEnglish(this AppLanguage language) => language.Resolved() == AppLanguage.En;

    /// <summary>Returns the Chinese or the English string.</summary>
    public static string Pick(this AppLanguage language, string zh, string en) => language.IsEnglish() ? en : zh;

    /// <summary>Picks a string in the language set in the app's settings.</summary>
    public static string Tr(string zh, string en) => Current.Pick(zh, en);
}
