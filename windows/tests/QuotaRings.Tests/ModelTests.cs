using System.Collections.Concurrent;
using QuotaRings.Core;
using QuotaRings.Core.Services;

namespace QuotaRings.Tests;

/// <summary>A temporary folder per test; nothing touches the real settings.</summary>
public sealed class TempFolder : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "QuotaRingsTests", Guid.NewGuid().ToString("N"));
    public TempFolder() => Directory.CreateDirectory(Path);
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
}

public class SettingsStoreTests
{
    [Fact]
    public void RoundTripsAndKeepsABackup()
    {
        using var temp = new TempFolder();
        var store = new SettingsStore(temp.File("settings.json"));
        Assert.Empty(store.Load().Settings.Accounts);
        var account = new AccountConfig { Id = Guid.NewGuid(), Service = Service.ChatGpt, Name = "Work", RemoteId = "r" };
        store.Save(new AppSettings { Accounts = [account], Language = AppLanguage.En, RefreshMinutes = 10 });
        var (loaded, recovery) = store.Load();
        Assert.False(recovery);
        Assert.Equal(account, Assert.Single(loaded.Accounts));
        Assert.Equal(AppLanguage.En, loaded.Language);
        Assert.Equal(10, loaded.RefreshMinutes);
        Assert.True(System.IO.File.Exists(temp.File("settings.json.bak")));
        Assert.Contains("\"chatgpt\"", System.IO.File.ReadAllText(temp.File("settings.json")));
    }

    [Fact]
    public void RecoversReadableAccountsAndPreservesTheOriginal()
    {
        using var temp = new TempFolder();
        var good = Guid.NewGuid();
        var broken = $$"""{ "accounts": [ { "id": "{{good}}", "service": "claude", "name": "Good" }, { "id": "not-a-guid", "name": 3 } ], "refreshMinutes": 7 }""";
        System.IO.File.WriteAllText(temp.File("settings.json"), broken);
        var (loaded, recovery) = new SettingsStore(temp.File("settings.json")).Load();
        Assert.True(recovery);
        Assert.Equal(good, Assert.Single(loaded.Accounts).Id);
        Assert.Equal(5, loaded.RefreshMinutes);
        var copy = Assert.Single(Directory.GetFiles(temp.Path, "settings.recovery-*.json"));
        Assert.Equal(broken, System.IO.File.ReadAllText(copy));
        // Loading again does not pile up identical copies.
        new SettingsStore(temp.File("settings.json")).Load();
        Assert.Single(Directory.GetFiles(temp.Path, "settings.recovery-*.json"));
    }

    [Fact]
    public void ReadsFilesSavedWithAByteOrderMark()
    {
        using var temp = new TempFolder();
        var id = Guid.NewGuid();
        System.IO.File.WriteAllText(temp.File("settings.json"), $$"""{ "accounts": [ { "id": "{{id}}", "name": "Bom" } ] }""",
                                    new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        var (loaded, recovery) = new SettingsStore(temp.File("settings.json")).Load();
        Assert.False(recovery);
        Assert.Equal(id, Assert.Single(loaded.Accounts).Id);
    }

    [Fact]
    public void FallsBackToTheLastGoodCopy()
    {
        using var temp = new TempFolder();
        var store = new SettingsStore(temp.File("settings.json"));
        var account = new AccountConfig { Id = Guid.NewGuid(), Name = "Kept" };
        store.Save(new AppSettings { Accounts = [account] });
        store.Save(new AppSettings { Accounts = [account] });
        System.IO.File.WriteAllText(temp.File("settings.json"), "{ not json");
        var (loaded, recovery) = store.Load();
        Assert.True(recovery);
        Assert.Equal("Kept", Assert.Single(loaded.Accounts).Name);
    }
}

public class AppModelTests
{
    private sealed class FakeFetcher : IAccountFetcher, IAccountSessions
    {
        public Func<AccountConfig, CancellationToken, Task<AccountFetchResult>> Fetch { get; set; } =
            (_, _) => Task.FromResult(Result(10));
        public int Calls;
        public List<Guid> Invalidated { get; } = [];
        public List<Guid> Removed { get; } = [];
        public List<Guid> Cleared { get; } = [];
        public bool RemoveSucceeds { get; set; } = true;

        public Task<AccountFetchResult> FetchAsync(AccountConfig account, CancellationToken cancellationToken)
        {
            Calls++;
            return Fetch(account, cancellationToken);
        }

        public void Invalidate(Guid id) => Invalidated.Add(id);
        public Task ClearAsync(Guid id) { Cleared.Add(id); return Task.CompletedTask; }
        public Task<bool> RemoveAsync(Guid id) { Removed.Add(id); return Task.FromResult(RemoveSucceeds); }
        public Task SetCookieAsync(Guid id, string domain, string name, string value, DateTimeOffset expires) => Task.CompletedTask;
    }

    private static AccountFetchResult Result(double percent, string id = "org", string? plan = "Pro") =>
        new(new ServiceAccount(id, plan), new ServiceUsage { Primary = new UsageWindow("five_hour", percent, null, UsageWindow.FiveHours) });

    private static (AppModel Model, FakeFetcher Fetcher) Make(TempFolder temp, TimeSpan? timeout = null)
    {
        var fetcher = new FakeFetcher();
        var model = new AppModel(new SettingsStore(temp.File("settings.json")), temp.File("snapshot.json"), fetcher, fetcher,
                                 roundTimeout: timeout);
        return (model, fetcher);
    }

    [Fact]
    public Task RefreshStoresNumbersAndAccountDetails() => SingleThread.Run(async () =>
    {
        using var temp = new TempFolder();
        var (model, _) = Make(temp);
        var account = model.AddAccount(Service.Claude)!;
        await model.RefreshAllAsync();
        var snapshot = model.Snapshot(account.Id)!;
        Assert.Equal(AccountStatus.Ok, snapshot.Status);
        Assert.Equal(10, snapshot.Primary!.Percent);
        Assert.Equal("org", model.Accounts[0].RemoteId);
        Assert.Equal("Pro", model.Accounts[0].Plan);
        Assert.False(model.IsRefreshing);
        Assert.NotNull(model.LastRefresh);

        // A new model reads the cached numbers back.
        var (reloaded, _) = Make(temp);
        Assert.Equal(10, reloaded.Snapshot(account.Id)!.Primary!.Percent);
    });

    [Fact]
    public Task FailuresKeepTheLastGoodNumbers() => SingleThread.Run(async () =>
    {
        using var temp = new TempFolder();
        var (model, fetcher) = Make(temp);
        var account = model.AddAccount(Service.ChatGpt)!;
        await model.RefreshAllAsync();
        fetcher.Fetch = (_, _) => Task.FromException<AccountFetchResult>(new ServiceException(ServiceErrorKind.Http, "chatgpt.com", 500));
        await model.RefreshAllAsync();
        var snapshot = model.Snapshot(account.Id)!;
        Assert.Equal(AccountStatus.Error, snapshot.Status);
        Assert.Equal(10, snapshot.Primary!.Percent);

        fetcher.Fetch = (_, _) => Task.FromException<AccountFetchResult>(ServiceException.LoggedOut());
        await model.RefreshAllAsync();
        Assert.Equal(AccountStatus.NeedsLogin, model.Snapshot(account.Id)!.Status);
        Assert.Null(model.Snapshot(account.Id)!.Primary);
    });

    [Fact]
    public Task RefreshRequestsDuringARefreshAreMerged() => SingleThread.Run(async () =>
    {
        using var temp = new TempFolder();
        var (model, fetcher) = Make(temp);
        model.AddAccount(Service.Claude);
        var gate = new TaskCompletionSource<AccountFetchResult>();
        fetcher.Fetch = (_, _) => gate.Task;
        var first = model.RefreshAllAsync();
        var second = model.RefreshAllAsync();
        Assert.True(model.IsRefreshing);
        gate.SetResult(Result(20));
        await Task.WhenAll(first, second);
        Assert.Equal(1, fetcher.Calls);
    });

    [Fact]
    public Task SlowAccountsTimeOutWithoutWaiting() => SingleThread.Run(async () =>
    {
        using var temp = new TempFolder();
        var (model, fetcher) = Make(temp, TimeSpan.FromMilliseconds(200));
        var slow = model.AddAccount(Service.Claude)!;
        var fast = model.AddAccount(Service.ChatGpt)!;
        // The slow fetch ignores cancellation entirely.
        fetcher.Fetch = (account, _) => account.Id == slow.Id ? new TaskCompletionSource<AccountFetchResult>().Task : Task.FromResult(Result(30));
        await model.RefreshAllAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(AccountStatus.Error, model.Snapshot(slow.Id)!.Status);
        Assert.Contains("Claude", model.Snapshot(slow.Id)!.Message);
        Assert.Contains(slow.Id, fetcher.Invalidated);
        Assert.Equal(30, model.Snapshot(fast.Id)!.Primary!.Percent);
    });

    [Fact]
    public Task ResultsForRemovedAccountsAreDiscarded() => SingleThread.Run(async () =>
    {
        using var temp = new TempFolder();
        var (model, fetcher) = Make(temp);
        var account = model.AddAccount(Service.Claude)!;
        var gate = new TaskCompletionSource<AccountFetchResult>();
        fetcher.Fetch = (_, _) => gate.Task;
        var refresh = model.RefreshAllAsync();
        await model.RemoveAsync(account.Id);
        gate.SetResult(Result(50));
        await refresh;
        Assert.Empty(model.Accounts);
        Assert.Null(model.Snapshot(account.Id));
        Assert.Contains(account.Id, fetcher.Removed);
    });

    [Fact]
    public Task FailedStoreRemovalsAreRetried() => SingleThread.Run(async () =>
    {
        using var temp = new TempFolder();
        var (model, fetcher) = Make(temp);
        var account = model.AddAccount(Service.Claude)!;
        fetcher.RemoveSucceeds = false;
        await model.RemoveAsync(account.Id);
        var (reloaded, retry) = Make(temp);
        await reloaded.RetryRemovalsAsync();
        Assert.Contains(account.Id, retry.Removed);
        // Once it succeeds, it is no longer pending.
        await reloaded.RetryRemovalsAsync();
        Assert.Single(retry.Removed);
    });

    [Fact]
    public Task SignOutClearsTheLogin() => SingleThread.Run(async () =>
    {
        using var temp = new TempFolder();
        var (model, fetcher) = Make(temp);
        var account = model.AddAccount(Service.Claude)!;
        await model.RefreshAllAsync();
        Guid? closed = null;
        model.LoginInvalidated += id => closed = id;
        await model.SignOutAsync(account.Id);
        Assert.Null(model.Accounts[0].RemoteId);
        Assert.Null(model.Snapshot(account.Id));
        Assert.Contains(account.Id, fetcher.Cleared);
        Assert.Equal(account.Id, closed);
        Assert.True(model.NeedsSetup);
    });

    [Fact]
    public Task StaleLoginResultsAreIgnored() => SingleThread.Run(async () =>
    {
        using var temp = new TempFolder();
        var (model, _) = Make(temp);
        var account = model.AddAccount(Service.Claude)!;
        var generation = model.LoginGeneration(account.Id);
        await model.SignOutAsync(account.Id);
        await model.CompleteLoginAsync(new ServiceAccount("late", null), account.Id, generation);
        Assert.Null(model.Accounts[0].RemoteId);
        await model.CompleteLoginAsync(new ServiceAccount("fresh", null), account.Id, model.LoginGeneration(account.Id));
        Assert.Equal("org", model.Accounts[0].RemoteId);
    });

    [Fact]
    public void NamesOrdersAndLimitsAccounts()
    {
        using var temp = new TempFolder();
        var (model, _) = Make(temp);
        var first = model.AddAccount(Service.ChatGpt)!;
        var second = model.AddAccount(Service.ChatGpt)!;
        Assert.Equal(["ChatGPT", "ChatGPT 2"], model.Accounts.Select(a => a.Name));
        model.MoveAccount(second.Id, first.Id);
        Assert.Equal([second.Id, first.Id], model.Accounts.Select(a => a.Id));
        model.MoveAccount(second.Id, 1);
        Assert.Equal([first.Id, second.Id], model.Accounts.Select(a => a.Id));
        model.Rename(first.Id, "Home");
        Assert.Equal("Home", model.DisplaySnapshots()[0].Name);
        while (model.Accounts.Count < AppModel.MaxAccounts) model.AddAccount(Service.Claude);
        Assert.Null(model.AddAccount(Service.Claude));
    }
}

/// <summary>Runs async code on one thread, like the UI thread the model lives on.</summary>
internal static class SingleThread
{
    private sealed class Context : SynchronizationContext
    {
        public readonly BlockingCollection<(SendOrPostCallback, object?)> Queue = new();
        public override void Post(SendOrPostCallback d, object? state) => Queue.Add((d, state));
        public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();
    }

    public static Task Run(Func<Task> action)
    {
        var previous = SynchronizationContext.Current;
        var context = new Context();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            var task = action();
            task.ContinueWith(_ => context.Queue.CompleteAdding(), TaskScheduler.Default);
            foreach (var (callback, state) in context.Queue.GetConsumingEnumerable()) callback(state);
            task.GetAwaiter().GetResult();
            return Task.CompletedTask;
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }
}
