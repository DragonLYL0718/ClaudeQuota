using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using QuotaRings.Core;
using QuotaRings.Core.Services;

namespace QuotaRings.Web;

/// <summary>One WebView2 environment for the app; every account logs in in its own profile, so
/// cookies never mix. Hidden controllers are parented to an invisible window.</summary>
public sealed class WebHost : IDisposable
{
    private Task<CoreWebView2Environment>? environment;
    private HwndSource? parent;

    public bool Started => environment is not null;

    public Task<CoreWebView2Environment> EnvironmentAsync() =>
        environment ??= CoreWebView2Environment.CreateAsync(null, Paths.WebData, new CoreWebView2EnvironmentOptions());

    public static string ProfileName(Guid id) => "account-" + id.ToString("N");

    public static string ProfileDirectory(Guid id) => Path.Combine(Paths.WebData, "EBWebView", "WV2Profile_" + ProfileName(id));

    public async Task<CoreWebView2ControllerOptions> ControllerOptionsAsync(Guid id)
    {
        var env = await EnvironmentAsync();
        var options = env.CreateCoreWebView2ControllerOptions();
        options.ProfileName = ProfileName(id);
        options.IsInPrivateModeEnabled = false;
        return options;
    }

    public async Task<CoreWebView2Controller> CreateHiddenControllerAsync(Guid id)
    {
        var env = await EnvironmentAsync();
        parent ??= new HwndSource(new HwndSourceParameters("QuotaRingsWebHost") { Width = 1, Height = 1, WindowStyle = unchecked((int)0x80000000) });
        var controller = await env.CreateCoreWebView2ControllerAsync(parent.Handle, await ControllerOptionsAsync(id));
        controller.IsVisible = false;
        controller.Bounds = new System.Drawing.Rectangle(0, 0, 1024, 768);
        Configure(controller.CoreWebView2);
        return controller;
    }

    public static void Configure(CoreWebView2 core)
    {
        core.Settings.AreDefaultContextMenusEnabled = true;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
    }

    public void Dispose() => parent?.Dispose();
}

/// <summary>Runs same-origin requests from inside a page, so they look like the logged-in website.</summary>
public static class WebFetch
{
    /// <summary>Both fetch and the body read share one JavaScript abort deadline. The native deadline
    /// also returns promptly if the page cannot run its JavaScript timer.</summary>
    public static async Task<WebResponse> GetAsync(CoreWebView2 core, string path, IReadOnlyDictionary<string, string>? headers,
                                                   CancellationToken cancellationToken, double timeoutSeconds = 20)
    {
        var host = TryHost(core);
        var requestId = Guid.NewGuid().ToString("N");
        var script = $$"""
            (async () => {
                const requestID = {{JsonSerializer.Serialize(requestId)}};
                const controllers = globalThis.__quotaRequests ??= new Map();
                const controller = new AbortController();
                controllers.set(requestID, controller);
                const timer = setTimeout(() => controller.abort(), {{(int)(timeoutSeconds * 1000)}});
                try {
                    const response = await fetch({{JsonSerializer.Serialize(path)}}, {
                        credentials: 'include', signal: controller.signal,
                        headers: Object.assign({ 'accept': 'application/json' }, {{JsonSerializer.Serialize(headers ?? new Dictionary<string, string>())}})
                    });
                    const body = await response.text();
                    return JSON.stringify({ status: response.status, body });
                } catch (error) {
                    if (controller.signal.aborted) return JSON.stringify({ timedOut: true });
                    return JSON.stringify({ failed: String(error) });
                } finally {
                    clearTimeout(timer);
                    controllers.delete(requestID);
                }
            })()
            """;
        var parameters = new JsonObject { ["expression"] = script, ["awaitPromise"] = true, ["returnByValue"] = true };
        string raw;
        try
        {
            raw = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", parameters.ToJsonString())
                .WaitAsync(TimeSpan.FromSeconds(timeoutSeconds + 1), cancellationToken);
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException)
        {
            try { _ = core.ExecuteScriptAsync($"globalThis.__quotaRequests?.get({JsonSerializer.Serialize(requestId)})?.abort()"); }
            catch (Exception) { /* the page may be gone */ }
            if (e is OperationCanceledException) throw;
            throw ServiceException.TimedOut(host);
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            throw ServiceException.Bad(host);
        }

        var value = (JsonNode.Parse(raw) as JsonObject)?["result"]?["value"];
        if (value is null || Json.String(value) is not { } text || Json.TryObject(text) is not { } result)
            throw ServiceException.Bad(host);
        if (Json.Bool(result["timedOut"]) == true) throw ServiceException.TimedOut(host);
        if (result["failed"] is not null) throw ServiceException.Bad(host);
        if (Json.Number(result["status"]) is not { } status || Json.String(result["body"]) is not { } body)
            throw ServiceException.Bad(host);
        return new WebResponse((int)status, body);
    }

    private static string TryHost(CoreWebView2 core)
    {
        try { return Uri.TryCreate(core.Source, UriKind.Absolute, out var url) ? url.Host : ""; }
        catch (Exception) { return ""; }
    }
}

/// <summary>An <see cref="IWebPage"/> over any WebView2 page.</summary>
public sealed class CorePage(CoreWebView2 core) : IWebPage
{
    public Task<WebResponse> GetAsync(string path, IReadOnlyDictionary<string, string>? headers = null,
                                      CancellationToken cancellationToken = default) =>
        WebFetch.GetAsync(core, path, headers, cancellationToken);
}
