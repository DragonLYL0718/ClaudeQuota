using QuotaRings.Core;

namespace QuotaRings;

/// <summary>Made-up accounts for trying layouts without that many logins: QUOTARINGS_FAKE=3 (with its own
/// QUOTARINGS_HOME, so the real settings stay untouched) starts with three example accounts whose numbers come
/// from <see cref="Samples"/> instead of the web.</summary>
internal sealed class FakeAccounts : IAccountFetcher, IAccountSessions
{
    /// <summary>How many example accounts QUOTARINGS_FAKE asks for, or null when it is not set.</summary>
    public static int? Requested =>
        Environment.GetEnvironmentVariable("QUOTARINGS_FAKE") is { } value
            ? Math.Clamp(int.TryParse(value, out var count) ? count : 3, 1, 6) : null;

    private static List<AccountSnapshot> Examples() =>
        Samples.Accounts(DateTimeOffset.Now).Where(s => s.Primary is not null).ToList();

    /// <summary>Fills an empty settings file with <paramref name="count"/> example accounts.</summary>
    public static void Seed(SettingsStore store, int count)
    {
        var (settings, _) = store.Load();
        if (settings.Accounts.Count > 0) return;
        var accounts = Examples().Take(count).Select(s => new AccountConfig
        {
            Id = Guid.NewGuid(), Service = s.Service, Name = s.Name, RemoteId = "fake-" + s.Id, Plan = s.Plan,
        }).ToList();
        store.Save(settings with { Accounts = accounts });
    }

    public async Task<AccountFetchResult> FetchAsync(AccountConfig account, CancellationToken cancellationToken)
    {
        await Task.Delay(300, cancellationToken);
        var examples = Examples();
        var sample = examples.FirstOrDefault(s => s.Name == account.Name)
                     ?? examples[(int)((uint)account.Id.GetHashCode() % examples.Count)];
        return new AccountFetchResult(new ServiceAccount(account.RemoteId ?? "fake-" + account.Id, sample.Plan),
            new ServiceUsage
            {
                Plan = sample.Plan, Primary = sample.Primary, Secondary = sample.Secondary,
                Models = sample.Models, Extra = sample.Extra,
            });
    }

    public void Invalidate(Guid id) { }
    public Task ClearAsync(Guid id) => Task.CompletedTask;
    public Task<bool> RemoveAsync(Guid id) => Task.FromResult(true);
    public Task SetCookieAsync(Guid id, string domain, string name, string value, DateTimeOffset expires) => Task.CompletedTask;
}
