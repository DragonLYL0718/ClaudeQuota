using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using QuotaRings.Core;
using QuotaRings.Core.Services;
using QuotaRings.Web;

namespace QuotaRings.UI;

/// <summary>A window showing a service's own login page for one account, in that account's own
/// browser profile, so two different logins can live side by side. It closes once logged in.</summary>
public sealed class LoginWindow : Window
{
    private readonly WebHost host;
    private readonly AccountConfig account;
    private readonly IServiceClient client;
    private readonly Action<ServiceAccount?> onFinish;
    private readonly WebView2 webView = new();
    private readonly TextBox linkField = new();
    private readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly List<Window> popups = [];
    private bool checking;
    private bool finished;

    public LoginWindow(WebHost host, AccountConfig account, Action<ServiceAccount?> onFinish)
    {
        this.host = host;
        this.account = account;
        this.onFinish = onFinish;
        client = ServiceClients.For(account.Service);
        Title = Lang.Tr($"登录 {client.Host} · {account.Name}", $"Log in to {client.Host} · {account.Name}");
        Width = 520;
        Height = 780;
        MinWidth = 480;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = Theme.Font;
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Assets/app.ico"));

        // Email login sends a link that opens in the default browser. Pasting that link here
        // finishes the login inside this window instead.
        var hint = new TextBlock
        {
            Text = Lang.Tr("邮箱登录：把邮件里的登录链接粘贴到这里", "Email login: paste the sign-in link from the email here"),
            Foreground = System.Windows.Media.Brushes.Gray, IsHitTestVisible = false, Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        linkField.VerticalContentAlignment = VerticalAlignment.Center;
        linkField.Height = 28;
        linkField.TextChanged += (_, _) => hint.Visibility = linkField.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        linkField.KeyDown += (_, e) => { if (e.Key == Key.Enter) OpenPastedLink(); };
        AutomationPropertiesHelper.SetName(linkField, Lang.Tr("邮箱登录链接", "Email sign-in link"));
        var fieldGrid = new Grid();
        fieldGrid.Children.Add(linkField);
        fieldGrid.Children.Add(hint);
        var open = new Button { Content = Lang.Tr("打开链接", "Open Link"), Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0), Height = 28 };
        open.Click += (_, _) => OpenPastedLink();
        var bar = new DockPanel { Margin = new Thickness(10, 8, 10, 8) };
        DockPanel.SetDock(open, Dock.Right);
        bar.Children.Add(open);
        bar.Children.Add(fieldGrid);

        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(webView);
        Content = root;

        Loaded += async (_, _) => await InitializeAsync();
        poll.Tick += async (_, _) => await CheckLoginAsync();
        Closed += (_, _) => Finish(null, closeWindow: false);
    }

    private async Task InitializeAsync()
    {
        try
        {
            var env = await host.EnvironmentAsync();
            await webView.EnsureCoreWebView2Async(env, await host.ControllerOptionsAsync(account.Id));
        }
        catch (Exception e) when (e is WebView2RuntimeNotFoundException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            MessageBox.Show(this, Lang.Tr("无法启动 WebView2。请安装 Microsoft Edge WebView2 运行时后重试。",
                                          "WebView2 could not start. Install the Microsoft Edge WebView2 Runtime and try again.")
                                  + "\n\n" + e.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        if (finished) return;
        var core = webView.CoreWebView2;
        WebHost.Configure(core);
        core.NavigationCompleted += async (_, _) => await CheckLoginAsync();
        core.NewWindowRequested += OnNewWindowRequested;
        core.Navigate(client.LoginUrl.AbsoluteUri);
        poll.Start();
    }

    private void OpenPastedLink()
    {
        if (client.LoginUrl(linkField.Text) is not { } url || webView.CoreWebView2 is null)
        {
            System.Media.SystemSounds.Beep.Play();
            return;
        }
        linkField.Text = "";
        webView.CoreWebView2.Navigate(url.AbsoluteUri);
    }

    /// <summary>Logged in once the session cookie is set and the service names the account.</summary>
    private async Task CheckLoginAsync()
    {
        var core = webView.CoreWebView2;
        if (finished || checking || core is null || !client.Owns(Uri.TryCreate(core.Source, UriKind.Absolute, out var url) ? url : null)) return;
        checking = true;
        try
        {
            var cookies = await core.CookieManager.GetCookiesAsync("https://" + client.Host);
            if (finished || !cookies.Any(c => c.Name.StartsWith(client.SessionCookie, StringComparison.Ordinal))) return;
            if (!client.Owns(Uri.TryCreate(core.Source, UriKind.Absolute, out var current) ? current : null)) return;
            var found = await client.AccountAsync(new CorePage(core));
            if (found is not null) Finish(found, closeWindow: true);
        }
        catch (Exception e) when (e is ServiceException or InvalidOperationException or System.Runtime.InteropServices.COMException or OperationCanceledException)
        {
            // Not logged in yet; try again on the next tick.
        }
        finally { checking = false; }
    }

    /// <summary>Closed because the account changed elsewhere; the result no longer applies.</summary>
    public void Abandon()
    {
        finished = true;
        Cleanup();
        Close();
    }

    private void Finish(ServiceAccount? found, bool closeWindow)
    {
        if (finished) return;
        finished = true;
        Cleanup();
        if (closeWindow) Close();
        onFinish(found);
    }

    private void Cleanup()
    {
        poll.Stop();
        foreach (var popup in popups.ToList()) popup.Close();
        popups.Clear();
        try { webView.Dispose(); }
        catch (Exception) { /* already gone */ }
    }

    // "Continue with Google" and similar flows open a popup; show it as a real window in the same profile.
    private async void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        var deferral = e.GetDeferral();
        try
        {
            var popupView = new WebView2();
            var popup = new Window
            {
                Title = Lang.Tr("登录", "Log In"), Width = 500, Height = 680, MinWidth = 420, MinHeight = 480,
                Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = popupView, Icon = Icon,
            };
            popups.Add(popup);
            popup.Closed += (_, _) =>
            {
                popups.Remove(popup);
                popupView.Dispose();
            };
            popup.Show();
            await popupView.EnsureCoreWebView2Async(await host.EnvironmentAsync(), await host.ControllerOptionsAsync(account.Id));
            WebHost.Configure(popupView.CoreWebView2);
            popupView.CoreWebView2.WindowCloseRequested += (_, _) => popup.Close();
            popupView.CoreWebView2.NewWindowRequested += OnNewWindowRequested;
            e.NewWindow = popupView.CoreWebView2;
            e.Handled = true;
        }
        catch (Exception)
        {
            e.Handled = false;
        }
        finally { deferral.Complete(); }
    }
}

internal static class AutomationPropertiesHelper
{
    public static void SetName(DependencyObject element, string name) =>
        System.Windows.Automation.AutomationProperties.SetName(element, name);
}
