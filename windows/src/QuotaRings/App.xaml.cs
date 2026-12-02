using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using QuotaRings.Core;
using QuotaRings.UI;
using QuotaRings.Web;
using QuotaRings.Widget;

namespace QuotaRings;

public partial class App : Application
{
    private const string InstanceName = "QuotaRings.SingleInstance";
    private Mutex? instance;
    private EventWaitHandle? showSignal;
    private AppController? controller;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length == 3 && e.Args[0] == "--splash-demo")
        {
            // Plays the merge splash at a pixel point, for checking the animation.
            Widget.Splash.Play(int.Parse(e.Args[1]), int.Parse(e.Args[2]),
                [System.Windows.Media.Color.FromRgb(0xF2, 0x99, 0x4A), System.Windows.Media.Color.FromRgb(0x2E, 0xC4, 0xB6)]);
            var quit = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            quit.Tick += (_, _) => Shutdown();
            quit.Start();
            return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--render-previews")
        {
            Previews.Render(e.Args[1]);
            Shutdown();
            return;
        }
        // Opening the app again brings up the settings window of the running copy.
        // One copy per user and data folder, so a copy with its own QUOTARINGS_HOME can run alongside.
        var key = Environment.UserName + "." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(Paths.AppData.ToLowerInvariant())))[..16];
        instance = new Mutex(true, InstanceName + "." + key, out var first);
        showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName + ".Show." + key);
        if (!first)
        {
            // This launch came from the user, so it may hand the foreground to the running copy.
            AllowSetForegroundWindow(-1);
            showSignal.Set();
            Shutdown();
            return;
        }
        var signal = showSignal;
        var listener = new Thread(() =>
        {
            while (signal.WaitOne()) Dispatcher.BeginInvoke(() => controller?.ShowSettings());
        }) { IsBackground = true, Name = "QuotaRings show listener" };
        listener.Start();

#pragma warning disable WPF0001 // Fluent styling for standard controls, following the Windows light/dark mode.
        ThemeMode = ThemeMode.System;
#pragma warning restore WPF0001
        DispatcherUnhandledException += (_, args) =>
        {
            System.Diagnostics.Debug.WriteLine($"QuotaRings: {args.Exception}");
            // Kept beside the settings, so a problem the app recovered from can still be looked into.
            try
            {
                System.IO.Directory.CreateDirectory(Paths.AppData);
                System.IO.File.AppendAllText(System.IO.Path.Combine(Paths.AppData, "error.log"),
                    $"{DateTimeOffset.Now:O} {args.Exception}{Environment.NewLine}");
            }
            catch (System.IO.IOException) { }
            args.Handled = true;
        };
        controller = new AppController(e.Args.Contains("--background"));
        controller.Start();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    protected override void OnExit(ExitEventArgs e)
    {
        controller?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}

/// <summary>Owns the model, the tray icon, the widgets and the app's windows.</summary>
public sealed class AppController : IDisposable
{
    private readonly bool launchedInBackground;
    private readonly WebHost webHost = new();
    private readonly WebAccountFetcher fetcher;
    private readonly AppModel model;
    private readonly List<WidgetWindow> widgets = [];
    private readonly Dictionary<Guid, LoginWindow> logins = [];
    private readonly DispatcherTimer timer = new();
    private TrayIcon? tray;
    private SettingsWindow? settings;

    public AppController(bool launchedInBackground)
    {
        this.launchedInBackground = launchedInBackground;
        fetcher = new WebAccountFetcher(webHost);
        var store = new SettingsStore(Paths.Settings);
        if (FakeAccounts.Requested is { } fakeCount)
        {
            // Example accounts with made-up numbers, for trying layouts (see FakeAccounts).
            FakeAccounts.Seed(store, fakeCount);
            var fake = new FakeAccounts();
            model = new AppModel(store, Paths.Snapshot, fake, fake);
        }
        else model = new AppModel(store, Paths.Snapshot, fetcher, fetcher);
        model.LoginInvalidated += id =>
        {
            if (logins.Remove(id, out var window)) window.Abandon();
        };
    }

    public AppModel Model => model;
    public WebHost WebHost => webHost;
    public int WidgetCount => widgets.Count;
    public IReadOnlyList<WidgetWindow> Widgets => widgets;
    /// <summary>Owns every widget window, so they share one Alt+Tab entry.</summary>
    public WidgetHost Host { get; } = new();

    private IReadOnlyList<string> AccountIds => model.Accounts.Select(a => a.Id.ToString()).ToList();
    private List<string> knownAccounts = [];

    public void Start()
    {
        tray = new TrayIcon(model, this);
        // Choosing Quota Rings in Alt+Tab or on the taskbar shows every widget at the front.
        Host.Summoned += () => Application.Current.Dispatcher.BeginInvoke(() => { if (!quitting) ShowWidgets(); });
        Host.Show();
        Journal.Log(null, $"started, {System.Windows.Forms.Screen.AllScreens.Length} screens: " + string.Join(" ",
            System.Windows.Forms.Screen.AllScreens.Select(sc => $"{sc.Bounds.X},{sc.Bounds.Y} {sc.Bounds.Width}x{sc.Bounds.Height}")));
        // The first start places one medium widget. Each account shows in one widget only.
        var (configs, hidden) = WidgetLayout.Normalize(model.Widgets ?? [new WidgetConfig { Size = WidgetSize.Medium }],
                                                      AccountIds, model.HiddenAccounts);
        model.SetLayout(configs, hidden);
        knownAccounts = AccountIds.ToList();
        foreach (var config in configs) OpenWidget(config);
        model.Changed += OnAccountsMaybeChanged;
        WatchForeground();

        _ = model.RetryRemovalsAsync();
        timer.Tick += (_, _) => _ = model.RefreshAllAsync();
        model.Changed += ScheduleTimer;
        ScheduleTimer();
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        // Signing out of Windows closes every window too; the layout stays as it is.
        Application.Current.SessionEnding += (_, _) => quitting = true;

        // For checking animations without a mouse: QUOTARINGS_DEMO=split tears the first widget apart,
        // QUOTARINGS_DEMO=spotlight numbers every widget and points at the first, as the tray's widget menus do.
        if (Environment.GetEnvironmentVariable("QUOTARINGS_DEMO") is { } demoName && widgets.Count > 0)
        {
            var demo = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            demo.Tick += (_, _) =>
            {
                demo.Stop();
                if (demoName == "split") widgets[0].SplitForDemo();
                if (demoName == "menu") widgets[0].OpenMenuForDemo();
                if (demoName == "language")
                {
                    // Switches to English with Settings open, as choosing English there does.
                    ShowSettings();
                    var later = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                    later.Tick += (_, _) => { later.Stop(); model.Language = AppLanguage.En; };
                    later.Start();
                }
                if (demoName == "spotlight")
                    for (var i = 0; i < widgets.Count; i++)
                    {
                        widgets[i].ShowNumber(i + 1);
                        widgets[i].Spotlight(i == 0);
                    }
            };
            demo.Start();
        }
        if (model.NeedsSetup && !launchedInBackground) ShowSettings();
        _ = model.RefreshAllAsync();
    }

    private void ScheduleTimer()
    {
        var interval = TimeSpan.FromMinutes(Math.Max(2, model.RefreshMinutes));
        if (timer.Interval == interval && timer.IsEnabled) return;
        timer.Interval = interval;
        timer.Start();
    }

    /// <summary>Refresh a few seconds after waking, once the network is back.</summary>
    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume) return;
        Application.Current.Dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(8));
            await model.RefreshAllAsync();
        });
    }

    // Keeping always-on-top widgets and balls on top. Another app's own always-on-top window can push them
    // down; each time the foreground window changes, they are raised again.

    private delegate void WinEventProc(IntPtr hook, uint type, IntPtr window, int objectId, int childId, uint thread, uint time);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint process, uint thread, uint flags);
    private WinEventProc? foregroundProc;

    private void WatchForeground()
    {
        foregroundProc = (_, _, _, _, _, _, _) =>
            Application.Current.Dispatcher.BeginInvoke(() => { foreach (var widget in widgets) widget.KeepOnTop(); });
        // EVENT_SYSTEM_FOREGROUND, delivered on this thread's message loop.
        SetWinEventHook(0x0003, 0x0003, IntPtr.Zero, foregroundProc, 0, 0, 0);
    }

    // The layout: every account shows in exactly one widget, unless its widget was closed.

    /// <summary>Accounts added or removed in Settings: newcomers join the first widget, and widgets whose
    /// accounts are all gone close.</summary>
    private void OnAccountsMaybeChanged()
    {
        var now = AccountIds.ToList();
        if (now.SequenceEqual(knownAccounts)) return;
        knownAccounts = now;
        Application.Current.Dispatcher.BeginInvoke(SyncLayout);
    }

    private void SyncLayout()
    {
        var (configs, hidden) = WidgetLayout.Normalize(widgets.Select(w => w.Config).ToList(), AccountIds, model.HiddenAccounts);
        foreach (var gone in widgets.Where(w => configs.All(c => c.Id != w.Id)).ToList())
        {
            widgets.Remove(gone);
            gone.Close();
        }
        foreach (var config in configs)
        {
            if (widgets.FirstOrDefault(w => w.Id == config.Id) is { } window) window.SetAccounts(config.Accounts);
            else OpenWidget(config).Pop();
        }
        model.SetLayout(widgets.Select(w => w.Config).ToList(), hidden);
    }

    private WidgetWindow OpenWidget(WidgetConfig config)
    {
        var window = new WidgetWindow(model, this, config) { Owner = Host };
        // Closed some other way (Alt+F4, say): it leaves the list, as if closed from its menu, so nothing
        // later tries to show a closed window. Quitting closes every window and keeps the layout.
        window.Closed += (_, _) =>
        {
            if (quitting || !widgets.Remove(window)) return;
            Journal.Log(window.Id, "window closed from outside the app (e.g. Alt+F4)");
            model.SetLayout(widgets.Select(w => w.Config).ToList(), model.HiddenAccounts.Union(window.Config.Accounts).ToList());
        };
        widgets.Add(window);
        window.Present();
        return window;
    }

    /// <summary>A new widget, e.g. torn off another one. The caller keeps every account in one widget.</summary>
    public WidgetWindow AddWidget(WidgetConfig config)
    {
        model.SaveWidget(config);
        return OpenWidget(config);
    }

    /// <summary>The current grouping of accounts into widgets.</summary>
    public List<List<string>> Grouping() => widgets.Select(w => w.Config.Accounts.ToList()).Where(g => g.Count > 0).ToList();

    /// <summary>Regroups every account: the existing widgets take the groups in order, more open beside the
    /// last one when needed, and leftover widgets close. Hidden accounts come back.</summary>
    public void ApplyLayout(IReadOnlyList<List<string>> groups)
    {
        for (var i = 0; i < groups.Count; i++)
        {
            if (i < widgets.Count)
            {
                widgets[i].SetAccounts(groups[i]);
                widgets[i].Pop();
                continue;
            }
            var last = widgets.LastOrDefault()?.Config;
            var area = SystemParameters.WorkArea;
            var height = WidgetRenderer.SizeOf(last?.Size ?? WidgetSize.Medium).Height + 24;
            AddWidget(new WidgetConfig
            {
                Size = last?.Size ?? WidgetSize.Medium, Scale = last?.Scale ?? 1, Snap = last?.Snap ?? SnapMode.Ball,
                Accounts = groups[i], Left = last?.Left, Top = Math.Min(area.Bottom - height, (last?.Top ?? area.Top) + height + 4),
            }).Pop();
        }
        foreach (var extra in widgets.Skip(groups.Count).ToList())
        {
            widgets.Remove(extra);
            extra.Close();
        }
        model.SetLayout(widgets.Select(w => w.Config).ToList(), []);
    }

    /// <summary>Shows hidden accounts again, in a new widget of their own.</summary>
    public void ShowHidden(IReadOnlyList<string> ids)
    {
        var shown = ids.Where(model.HiddenAccounts.Contains).ToList();
        if (shown.Count == 0) return;
        var hidden = model.HiddenAccounts.Except(shown).ToList();
        AddWidget(new WidgetConfig { Size = WidgetSize.Medium, Accounts = shown }).Pop();
        model.SetLayout(widgets.Select(w => w.Config).ToList(), hidden);
    }

    /// <summary>Combines a dragged widget into the one it was dropped on: that one takes its accounts, splashes,
    /// and the dragged one melts away.</summary>
    public void Merge(WidgetWindow source, WidgetWindow target)
    {
        Journal.Log(source.Id, $"merge into {target.Id.ToString()[..4]}");
        if (source == target) return;
        target.MergeIn(source.Config.Accounts);
        source.VanishThen(() => CloseWidget(source, hide: false));
    }

    /// <summary>Gathers every AI back into one widget: the others melt into it, hidden AIs come back, and it
    /// splashes once.</summary>
    public void GatherInto(WidgetWindow target)
    {
        var others = widgets.Where(w => w != target).ToList();
        var accounts = others.SelectMany(w => w.Config.Accounts).Concat(model.HiddenAccounts).ToList();
        if (accounts.Count == 0) return;
        target.MergeIn(accounts);
        model.SetLayout(widgets.Select(w => w.Config).ToList(), []);
        foreach (var other in others) other.VanishThen(() => CloseWidget(other, hide: false));
    }

    /// <summary>Closing a widget hides its accounts until they are shown again (or merged: not hidden).</summary>
    public void CloseWidget(WidgetWindow window) => CloseWidget(window, hide: true);

    private void CloseWidget(WidgetWindow window, bool hide)
    {
        Journal.Log(window.Id, $"close widget (hide its AIs: {hide})  by {Journal.Callers()}");
        var hidden = hide ? model.HiddenAccounts.Union(window.Config.Accounts).ToList() : model.HiddenAccounts.ToList();
        widgets.Remove(window);
        window.Close();
        model.SetLayout(widgets.Select(w => w.Config).ToList(), hidden);
    }

    /// <summary>Every widget comes to the front and stays always on top.</summary>
    public void ShowWidgets()
    {
        Journal.Log(null, $"show widgets ({widgets.Count} open, {model.HiddenAccounts.Count} hidden AIs)  by {Journal.Callers()}");
        if (widgets.Count == 0)
        {
            if (model.HiddenAccounts.Count > 0) ShowHidden(model.HiddenAccounts.ToList());
            else AddWidget(new WidgetConfig { Size = WidgetSize.Medium, Accounts = AccountIds.ToList() });
        }
        foreach (var widget in widgets.ToList()) widget.Reveal(pinOnTop: true);
    }

    public void ShowSettings()
    {
        if (settings is null)
        {
            settings = new SettingsWindow(model, this);
            settings.Closed += (_, _) => settings = null;
            settings.Show();
        }
        if (settings.WindowState == WindowState.Minimized) settings.WindowState = WindowState.Normal;
        settings.Activate();
        // Raise it above other apps' windows even when Windows withholds the focus.
        settings.Topmost = true;
        settings.Topmost = false;
    }

    public void Login(AccountConfig account)
    {
        if (model.IsChanging(account.Id) || model.Accounts.All(a => a.Id != account.Id)) return;
        if (logins.TryGetValue(account.Id, out var existing))
        {
            existing.Activate();
            return;
        }
        var generation = model.LoginGeneration(account.Id);
        var window = new LoginWindow(webHost, account, found =>
        {
            logins.Remove(account.Id);
            if (found is not null) _ = model.CompleteLoginAsync(found, account.Id, generation);
        });
        logins[account.Id] = window;
        window.Show();
        window.Activate();
    }

    /// <summary>Set while the app is closing all its windows on the way out.</summary>
    private bool quitting;

    public void Quit()
    {
        quitting = true;
        Application.Current.Shutdown();
    }

    public void Dispose()
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        timer.Stop();
        tray?.Dispose();
        webHost.Dispose();
    }
}

/// <summary>Starts the app when the user logs in to Windows.</summary>
public static class LaunchAtLogin
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "QuotaRings";

    private static string Command => $"\"{Environment.ProcessPath}\" --background";

    public static bool Enabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(Name) is string value && value == Command;
            }
            catch (Exception) { return false; }
        }
        set
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKey);
                if (value) key.SetValue(Name, Command);
                else key.DeleteValue(Name, throwOnMissingValue: false);
            }
            catch (Exception e)
            {
                System.Diagnostics.Debug.WriteLine($"QuotaRings: launch at login change failed: {e.Message}");
            }
        }
    }
}
