namespace QuotaRings.Core;

/// <summary>Example numbers for previews.</summary>
public static class Samples
{
    /// <summary>Six mixed accounts, for rendering every layout.</summary>
    public static IReadOnlyList<AccountSnapshot> Accounts(DateTimeOffset now)
    {
        UsageWindow Window(double percent, double seconds, double remaining) => new("", percent, now.AddSeconds(remaining), seconds);
        return
        [
            new AccountSnapshot
            {
                Id = "sample-1", Service = Service.Claude, Name = "Personal", Plan = "Max", Status = AccountStatus.Ok,
                Primary = Window(37, UsageWindow.FiveHours, 2 * 3600 + 13 * 60),
                Secondary = Window(62, UsageWindow.Week, 3.5 * 86400),
                Models = [new("Fable", 81, null, UsageWindow.Week), new("Sonnet", 22, null, UsageWindow.Week)],
                UpdatedAt = now,
            },
            new AccountSnapshot
            {
                Id = "sample-2", Service = Service.Claude, Name = "Work", Plan = "Pro", Status = AccountStatus.Ok,
                Primary = Window(92, UsageWindow.FiveHours, 41 * 60),
                Secondary = Window(45, UsageWindow.Week, 5.7 * 86400),
                Models = [new("Sonnet", 30, null, UsageWindow.Week)],
                Extra = new ExtraUsage(4.2, 20, "USD"),
                UpdatedAt = now,
            },
            new AccountSnapshot
            {
                Id = "sample-3", Service = Service.ChatGpt, Name = "ChatGPT", Plan = "Plus", Status = AccountStatus.Ok,
                Primary = Window(12, UsageWindow.FiveHours, 4 * 3600 + 2 * 60),
                Secondary = Window(30, UsageWindow.Week, 2.1 * 86400),
                UpdatedAt = now,
            },
            new AccountSnapshot
            {
                Id = "sample-4", Service = Service.ChatGpt, Name = "Side", Plan = "Pro", Status = AccountStatus.Ok,
                Primary = Window(5, UsageWindow.FiveHours, 70 * 60),
                Secondary = Window(74, UsageWindow.Week, 6 * 86400),
                UpdatedAt = now,
            },
            new AccountSnapshot
            {
                Id = "sample-5", Service = Service.Claude, Name = "Team", Plan = "Team", Status = AccountStatus.NeedsLogin,
                UpdatedAt = now,
            },
            new AccountSnapshot
            {
                Id = "sample-6", Service = Service.ChatGpt, Name = "Lab", Plan = "Free", Status = AccountStatus.Ok,
                Primary = Window(48, 30 * 86400, 12 * 86400),
                UpdatedAt = now,
            },
        ];
    }
}
