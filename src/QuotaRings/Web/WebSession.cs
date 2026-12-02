using System.IO;
using Microsoft.Web.WebView2.Core;
using QuotaRings.Core;
using QuotaRings.Core.Services;

namespace QuotaRings.Web;

/// <summary>A hidden, reusable origin document in one account's isolated profile.</summary>
public sealed class WebSession(WebHost host, Guid accountId) : IWebPage, IDisposable
{
    private CoreWebView2Controller? controller;
    private string? preparedHost;
    private bool disposed;

    public async Task PrepareAsync(Uri origin, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        controller ??= await host.CreateHiddenControllerAsync(accountId);
        ObjectDisposedException.ThrowIf(disposed, this);
        var core = controller.CoreWebView2;
        if (preparedHost == origin.Host && Uri.TryCreate(core.Source, UriKind.Absolute, out var current)
            && current.Host == origin.Host && current.Scheme == "https") return;
        preparedHost = null;
        await NavigateAsync(core, origin, cancellationToken);
        // A challenge can finish navigation before its JavaScript has redirected back.
        for (var attempt = 0; attempt < 12; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!core.DocumentTitle.Contains("just a moment", StringComparison.OrdinalIgnoreCase))
            {
                if (!Uri.TryCreate(core.Source, UriKind.Absolute, out var url) || url.Host != origin.Host || url.Scheme != origin.Scheme)
                    throw ServiceException.Bad(origin.Host);
                preparedHost = origin.Host;
                return;
            }
            await Task.Delay(1500, cancellationToken);
        }
        throw ServiceException.TimedOut(origin.Host);
    }

    private static async Task NavigateAsync(CoreWebView2 core, Uri url, CancellationToken cancellationToken)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Completed(object? sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            // HTTP errors (a 401 from a logged-out API) still loaded the origin; network errors did not.
            if (e.IsSuccess || e.HttpStatusCode > 0) done.TrySetResult();
            else done.TrySetException(e.WebErrorStatus == CoreWebView2WebErrorStatus.Timeout
                ? ServiceException.TimedOut(url.Host) : ServiceException.Bad(url.Host));
        }
        core.NavigationCompleted += Completed;
        try
        {
            core.Navigate(url.AbsoluteUri);
            await done.Task.WaitAsync(TimeSpan.FromSeconds(25), cancellationToken);
        }
        catch (TimeoutException)
        {
            core.Stop();
            throw ServiceException.TimedOut(url.Host);
        }
        catch (OperationCanceledException)
        {
            core.Stop();
            throw;
        }
        finally { core.NavigationCompleted -= Completed; }
    }

    public Task<WebResponse> GetAsync(string path, IReadOnlyDictionary<string, string>? headers = null,
                                      CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed || controller is null, this);
        return WebFetch.GetAsync(controller.CoreWebView2, path, headers, cancellationToken);
    }

    public CoreWebView2Profile? Profile => controller?.CoreWebView2.Profile;

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { controller?.Close(); }
        catch (Exception) { /* already gone */ }
        controller = null;
    }
}

/// <summary>Reuses the origin document and browser process for successful refreshes of one account.</summary>
public sealed class WebAccountFetcher(WebHost host) : IAccountFetcher, IAccountSessions
{
    private readonly Dictionary<Guid, WebSession> sessions = [];

    public async Task<AccountFetchResult> FetchAsync(AccountConfig account, CancellationToken cancellationToken)
    {
        if (!sessions.TryGetValue(account.Id, out var session))
            sessions[account.Id] = session = new WebSession(host, account.Id);
        var client = ServiceClients.For(account.Service);
        try
        {
            await session.PrepareAsync(client.OriginUrl, cancellationToken);
            var result = await client.FetchAsync(session, account.RemoteId, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        catch (Exception)
        {
            // An invalidated older request must not discard a replacement session.
            if (sessions.TryGetValue(account.Id, out var current) && current == session) Invalidate(account.Id);
            throw;
        }
    }

    public void Invalidate(Guid id)
    {
        if (sessions.Remove(id, out var session)) session.Dispose();
    }

    private async Task<T> WithProfileAsync<T>(Guid id, Func<CoreWebView2, Task<T>> action)
    {
        Invalidate(id);
        var controller = await host.CreateHiddenControllerAsync(id);
        try { return await action(controller.CoreWebView2); }
        finally { controller.Close(); }
    }

    public Task ClearAsync(Guid id) => WithProfileAsync(id, async core =>
    {
        await core.Profile.ClearBrowsingDataAsync();
        return true;
    });

    public async Task<bool> RemoveAsync(Guid id)
    {
        Invalidate(id);
        // Before the browser has started, the profile's folder can simply be deleted.
        if (!host.Started)
        {
            try
            {
                var directory = WebHost.ProfileDirectory(id);
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
        try
        {
            return await WithProfileAsync(id, core =>
            {
                core.Profile.Delete();
                return Task.FromResult(true);
            });
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return false;
        }
    }

    public Task SetCookieAsync(Guid id, string domain, string name, string value, DateTimeOffset expires) =>
        WithProfileAsync(id, core =>
        {
            var cookie = core.CookieManager.CreateCookie(name, value, domain, "/");
            cookie.IsSecure = true;
            cookie.IsHttpOnly = true;
            cookie.Expires = expires.UtcDateTime;
            core.CookieManager.AddOrUpdateCookie(cookie);
            return Task.FromResult(true);
        });
}
