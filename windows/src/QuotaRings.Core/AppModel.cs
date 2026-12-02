using QuotaRings.Core.Services;

namespace QuotaRings.Core;

public interface IAccountFetcher
{
    Task<AccountFetchResult> FetchAsync(AccountConfig account, CancellationToken cancellationToken);
    /// <summary>Drops the account's reusable session, cancelling whatever it is doing.</summary>
    void Invalidate(Guid id);
}

/// <summary>Each account's isolated login store.</summary>
public interface IAccountSessions
{
    Task ClearAsync(Guid id);
    /// <summary>False when the store could not be deleted yet; it is retried at the next start.</summary>
    Task<bool> RemoveAsync(Guid id);
    Task SetCookieAsync(Guid id, string domain, string name, string value, DateTimeOffset expires);
}

/// <summary>Accounts, their latest numbers and the refresh loop. Not thread-safe: every call is made on
/// the UI thread, and awaits resume there.</summary>
public sealed class AppModel
{
    public const int MaxAccounts = 8;

    private readonly SettingsStore store;
    private readonly string snapshotPath;
    private readonly IAccountFetcher fetcher;
    private readonly IAccountSessions sessions;
    private readonly Func<DateTimeOffset> now;
    private readonly int concurrency;
    private readonly TimeSpan roundTimeout;
    private AppSettings settings;
    private readonly Dictionary<Guid, AccountSnapshot> snapshots = [];
    private readonly HashSet<Guid> changing = [];
    private readonly Dictionary<Guid, int> generations = [];
    private readonly Dictionary<Guid, int> scheduled = [];
    private readonly HashSet<Guid> pending = [];
    private readonly Dictionary<Guid, CancellationTokenSource> active = [];
    private Task? refreshTask;

    /// <summary>Anything shown changed: accounts, numbers, settings or the refresh state.</summary>
    public event Action? Changed;
    /// <summary>The account was removed, signed out or got a new login; close its login window.</summary>
    public event Action<Guid>? LoginInvalidated;

    public AppModel(SettingsStore store, string snapshotPath, IAccountFetcher fetcher, IAccountSessions sessions,
                    Func<DateTimeOffset>? now = null, int concurrency = 3, TimeSpan? roundTimeout = null)
    {
        this.store = store;
        this.snapshotPath = snapshotPath;
        this.fetcher = fetcher;
        this.sessions = sessions;
        this.now = now ?? (() => DateTimeOffset.Now);
        this.concurrency = Math.Clamp(concurrency, 1, 3);
        this.roundTimeout = roundTimeout ?? TimeSpan.FromSeconds(90);
        (settings, NeedsRecovery) = store.Load();
        Lang.Current = settings.Language;

        if (SnapshotStore.Load(snapshotPath) is { } saved)
        {
            var ids = settings.Accounts.Select(a => a.Id).ToHashSet();
            foreach (var snapshot in saved.Accounts)
                if (Guid.TryParse(snapshot.Id, out var id) && ids.Contains(id)) snapshots[id] = snapshot;
            LastAttempt = saved.GeneratedAt;
        }
    }

    public IReadOnlyList<AccountConfig> Accounts => settings.Accounts;
    public bool IsRefreshing { get; private set; }
    public DateTimeOffset? LastAttempt { get; private set; }
    public bool NeedsRecovery { get; }
    public bool IsChanging(Guid id) => changing.Contains(id);
    public bool NeedsSetup => Accounts.All(a => a.RemoteId is null);
    public AccountSnapshot? Snapshot(Guid id) => snapshots.GetValueOrDefault(id);

    public AppLanguage Language
    {
        get => settings.Language;
        set { Lang.Current = value; Update(settings with { Language = value }); }
    }

    public int RefreshMinutes
    {
        get => settings.RefreshMinutes;
        set { if (AppSettings.RefreshChoices.Contains(value)) Update(settings with { RefreshMinutes = value }); }
    }

    public bool ShowSeconds
    {
        get => settings.ShowSeconds;
        set => Update(settings with { ShowSeconds = value });
    }

    public IReadOnlyList<string> HiddenAccounts => settings.HiddenAccounts;

    /// <summary>Replaces every widget and the hidden accounts at once, so the layout stays consistent.</summary>
    public void SetLayout(IReadOnlyList<WidgetConfig> widgets, IReadOnlyList<string> hidden) =>
        Update(settings with { Widgets = widgets.ToList(), HiddenAccounts = hidden.ToList() }, notify: false);

    /// <summary>Null until the first start has placed a widget.</summary>
    public IReadOnlyList<WidgetConfig>? Widgets => settings.Widgets;

    public void SaveWidget(WidgetConfig widget)
    {
        var list = (settings.Widgets ?? []).ToList();
        var index = list.FindIndex(w => w.Id == widget.Id);
        if (index >= 0) list[index] = widget; else list.Add(widget);
        Update(settings with { Widgets = list }, notify: false);
    }

    public void RemoveWidget(Guid id) =>
        Update(settings with { Widgets = (settings.Widgets ?? []).Where(w => w.Id != id).ToList() }, notify: false);

    /// <summary>The oldest last-success time among signed-in accounts, never the last failed attempt.</summary>
    public DateTimeOffset? LastRefresh
    {
        get
        {
            var signedIn = Accounts.Where(a => a.RemoteId is not null).ToList();
            if (signedIn.Count == 0) return null;
            var dates = signedIn.Select(a => snapshots.GetValueOrDefault(a.Id)?.UpdatedAt).OfType<DateTimeOffset>().ToList();
            return dates.Count == signedIn.Count ? dates.Min() : null;
        }
    }

    /// <summary>Every account in order, with its current name and plan.</summary>
    public IReadOnlyList<AccountSnapshot> DisplaySnapshots() => Accounts.Select(account =>
        (snapshots.GetValueOrDefault(account.Id) ?? Blank(account, AccountStatus.NeedsLogin)) with
        {
            Name = account.Name,
            Plan = account.Plan ?? snapshots.GetValueOrDefault(account.Id)?.Plan,
        }).ToList();

    private void Update(AppSettings next, bool notify = true)
    {
        settings = next;
        try { store.Save(settings); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"QuotaRings: could not save settings: {e.Message}");
        }
        if (notify) Changed?.Invoke();
    }

    private void SetAccounts(IEnumerable<AccountConfig> accounts) => Update(settings with { Accounts = accounts.ToList() });

    private void Notify() => Changed?.Invoke();

    // Refreshing

    public Task RefreshAllAsync() => RefreshAsync(Accounts.Select(a => a.Id).ToHashSet());

    private int Generation(Guid id) => generations.GetValueOrDefault(id);

    private async Task RefreshAsync(IReadOnlySet<Guid> ids)
    {
        foreach (var account in Accounts)
        {
            if (!ids.Contains(account.Id) || changing.Contains(account.Id)) continue;
            var generation = Generation(account.Id);
            if (!scheduled.TryGetValue(account.Id, out var known) || known != generation)
            {
                pending.Add(account.Id);
                scheduled[account.Id] = generation;
            }
        }
        // Requests made during a refresh are merged into it.
        if (refreshTask is not null)
        {
            await refreshTask;
            return;
        }
        var done = new TaskCompletionSource();
        refreshTask = done.Task;
        IsRefreshing = true;
        Notify();
        try { await DrainAsync(); }
        finally
        {
            scheduled.Clear();
            IsRefreshing = false;
            refreshTask = null;
            done.SetResult();
            Notify();
        }
    }

    private async Task DrainAsync()
    {
        do
        {
            var requests = Accounts.Where(a => pending.Contains(a.Id) && !changing.Contains(a.Id))
                .Select(a => (Account: a, Generation: Generation(a.Id))).ToList();
            pending.Clear();
            using var deadline = new CancellationTokenSource(roundTimeout);
            using var gate = new SemaphoreSlim(concurrency);
            await Task.WhenAll(requests.Select(r => FetchOneAsync(r.Account, r.Generation, gate, deadline.Token)));
            LastAttempt = now();
            SaveSnapshot();
        } while (pending.Count > 0);
    }

    /// <summary>The deadline never waits for an uncooperative web view: late results are ignored.</summary>
    private async Task FetchOneAsync(AccountConfig account, int generation, SemaphoreSlim gate, CancellationToken deadline)
    {
        var id = account.Id;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(deadline);
        active[id] = cancel;
        try
        {
            AccountFetchResult? fetched = null;
            Exception? error = null;
            try
            {
                await gate.WaitAsync(cancel.Token);
                try { fetched = await fetcher.FetchAsync(account, cancel.Token).WaitAsync(cancel.Token); }
                finally { gate.Release(); }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                fetcher.Invalidate(id);
                error = ServiceException.TimedOut(account.Service.DisplayName());
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { error = e; }
            Receive(id, generation, fetched, error);
        }
        finally
        {
            if (active.TryGetValue(id, out var current) && current == cancel) active.Remove(id);
        }
    }

    private void Receive(Guid id, int generation, AccountFetchResult? fetched, Exception? error)
    {
        if (Generation(id) != generation || changing.Contains(id)) return;
        var index = Accounts.ToList().FindIndex(a => a.Id == id);
        if (index < 0) return;
        var current = Accounts[index];
        var snapshot = Blank(current, AccountStatus.Ok);
        if (fetched is not null)
        {
            // Merge only remote fields. The name/order may have changed while awaiting the service.
            var config = current;
            if (fetched.Account is { } found) config = config with { RemoteId = found.Id, Plan = found.Plan };
            if (fetched.Usage.Plan is { } plan) config = config with { Plan = plan };
            if (config != current) SetAccounts(Accounts.Select(a => a.Id == id ? config : a));
            snapshot = snapshot with
            {
                Plan = config.Plan,
                Primary = fetched.Usage.Primary,
                Secondary = fetched.Usage.Secondary,
                Models = fetched.Usage.Models,
                Extra = fetched.Usage.Extra,
                UpdatedAt = now(),
            };
        }
        else if (error is ServiceException { Kind: ServiceErrorKind.LoggedOut })
        {
            snapshot = snapshot with { Status = AccountStatus.NeedsLogin, Message = error.Message };
        }
        else
        {
            snapshot = (snapshots.GetValueOrDefault(id) ?? snapshot) with
            {
                Name = current.Name,
                Status = AccountStatus.Error,
                Message = error?.Message,
            };
        }
        snapshots[id] = snapshot;
        // Publish successful accounts promptly even when another service is slow.
        SaveSnapshot();
        Notify();
    }

    private static AccountSnapshot Blank(AccountConfig account, AccountStatus status) => new()
    {
        Id = account.Id.ToString(),
        Service = account.Service,
        Name = account.Name,
        Plan = account.Plan,
        Status = status,
        Message = status == AccountStatus.NeedsLogin ? Lang.Tr("未登录", "Not logged in") : null,
    };

    private void SaveSnapshot()
    {
        try
        {
            SnapshotStore.Save(snapshotPath, new QuotaSnapshot
            {
                Accounts = DisplaySnapshots(),
                GeneratedAt = LastAttempt ?? now(),
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"QuotaRings: could not write snapshot: {e.Message}");
        }
    }

    // Accounts

    public void Rename(Guid id, string name)
    {
        if (Accounts.All(a => a.Id != id)) return;
        SetAccounts(Accounts.Select(a => a.Id == id ? a with { Name = name } : a));
    }

    /// <summary>Puts an account where another one is (drag and drop). Widgets show accounts in this order.</summary>
    public void MoveAccount(Guid id, Guid targetId)
    {
        var list = Accounts.ToList();
        int from = list.FindIndex(a => a.Id == id), to = list.FindIndex(a => a.Id == targetId);
        if (from < 0 || to < 0 || from == to) return;
        var item = list[from];
        list.RemoveAt(from);
        list.Insert(to, item);
        SetAccounts(list);
    }

    public void MoveAccount(Guid id, int offset)
    {
        var list = Accounts.ToList();
        var from = list.FindIndex(a => a.Id == id);
        if (from < 0 || from + offset < 0 || from + offset >= list.Count) return;
        (list[from], list[from + offset]) = (list[from + offset], list[from]);
        SetAccounts(list);
    }

    /// <summary>New accounts are named after their service ("ChatGPT", "ChatGPT 2").</summary>
    public AccountConfig? AddAccount(Service service)
    {
        if (Accounts.Count >= MaxAccounts) return null;
        var count = Accounts.Count(a => a.Service == service);
        var account = new AccountConfig
        {
            Id = Guid.NewGuid(),
            Service = service,
            Name = count == 0 ? service.DisplayName() : $"{service.DisplayName()} {count + 1}",
        };
        SetAccounts(Accounts.Append(account));
        return account;
    }

    private void Invalidate(Guid id)
    {
        generations[id] = Generation(id) + 1;
        pending.Remove(id);
        fetcher.Invalidate(id);
        if (active.Remove(id, out var cancel)) cancel.Cancel();
        LoginInvalidated?.Invoke(id);
    }

    public async Task RemoveAsync(Guid id)
    {
        Invalidate(id);
        snapshots.Remove(id);
        Update(settings with
        {
            Accounts = Accounts.Where(a => a.Id != id).ToList(),
            PendingRemovals = settings.PendingRemovals.Append(id).Distinct().ToList(),
        });
        SaveSnapshot();
        await RetryRemovalsAsync();
    }

    /// <summary>Deletes the login stores of removed accounts; failures survive a restart.</summary>
    public async Task RetryRemovalsAsync()
    {
        var activeIds = Accounts.Select(a => a.Id).ToHashSet();
        foreach (var id in settings.PendingRemovals.ToList())
        {
            if (!activeIds.Contains(id) && !await sessions.RemoveAsync(id)) continue;
            Update(settings with { PendingRemovals = settings.PendingRemovals.Where(x => x != id).ToList() }, notify: false);
        }
    }

    public async Task SignOutAsync(Guid id)
    {
        if (changing.Contains(id) || Accounts.All(a => a.Id != id)) return;
        changing.Add(id);
        try
        {
            Invalidate(id);
            snapshots.Remove(id);
            SetAccounts(Accounts.Select(a => a.Id == id ? a with { RemoteId = null, Plan = null } : a));
            SaveSnapshot();
            await sessions.ClearAsync(id);
        }
        finally
        {
            changing.Remove(id);
            Notify();
        }
    }

    /// <summary>The generation a login window started in; a later change makes its result obsolete.</summary>
    public int LoginGeneration(Guid id) => Generation(id);

    public async Task CompleteLoginAsync(ServiceAccount found, Guid id, int? expectedGeneration = null)
    {
        if ((expectedGeneration is { } expected && expected != Generation(id)) || changing.Contains(id)
            || Accounts.All(a => a.Id != id)) return;
        generations[id] = Generation(id) + 1;
        pending.Remove(id);
        fetcher.Invalidate(id);
        if (active.Remove(id, out var cancel)) cancel.Cancel();
        snapshots.Remove(id);
        SetAccounts(Accounts.Select(a => a.Id == id ? a with { RemoteId = found.Id, Plan = found.Plan } : a));
        SaveSnapshot();
        await RefreshAsync(new HashSet<Guid> { id });
    }

    public async Task UseSessionKeyAsync(string rawKey, Guid id)
    {
        var key = rawKey.Trim();
        var account = Accounts.FirstOrDefault(a => a.Id == id);
        if (account is null || account.Service != Service.Claude || key.Length == 0 || changing.Contains(id)) return;
        changing.Add(id);
        Invalidate(id);
        var generation = Generation(id);
        try { await sessions.SetCookieAsync(id, ".claude.ai", "sessionKey", key, now().AddDays(30)); }
        finally { changing.Remove(id); }
        if (Generation(id) != generation || Accounts.All(a => a.Id != id)) return;
        snapshots.Remove(id);
        SetAccounts(Accounts.Select(a => a.Id == id ? a with { RemoteId = null, Plan = null } : a));
        SaveSnapshot();
        await RefreshAsync(new HashSet<Guid> { id });
    }
}
