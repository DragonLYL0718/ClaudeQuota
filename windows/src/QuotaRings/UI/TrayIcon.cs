using System.Windows;
using QuotaRings.Core;
using QuotaRings.Widget;
using Forms = System.Windows.Forms;

namespace QuotaRings.UI;

/// <summary>The notification area icon: a summary of every account, refresh, widgets, settings and quit.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon icon;
    private readonly AppModel model;
    private readonly AppController controller;

    public TrayIcon(AppModel model, AppController controller)
    {
        this.model = model;
        this.controller = controller;
        var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"))!.Stream;
        icon = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize),
            Visible = true,
            ContextMenuStrip = new Forms.ContextMenuStrip(),
        };
        DarkMenuRenderer.Apply(icon.ContextMenuStrip);
        icon.ContextMenuStrip.Closed += (_, _) => EndHoverEffects();
        icon.ContextMenuStrip.Opening += (_, _) => BuildMenu();
        icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) controller.ShowWidgets();
        };
        icon.DoubleClick += (_, _) => controller.ShowSettings();
        model.Changed += UpdateTooltip;
        UpdateTooltip();
        // An empty strip refuses to open, so it is built once up front and again on every opening.
        BuildMenu();
    }

    private void UpdateTooltip()
    {
        var lines = new List<string> { Lang.Tr("额度环", "Quota Rings") };
        lines.AddRange(model.Accounts.Select(Line));
        var text = string.Join("\n", lines);
        // The notification area truncates tooltips at 127 characters.
        if (FakeAccounts.Requested is not null) text = "[DEMO] " + text;
        icon.Text = text.Length > 127 ? text[..126] + "…" : text;
    }

    private string Line(AccountConfig account)
    {
        var name = account.Name;
        if (account.RemoteId is null) return Lang.Tr($"{name}：未登录", $"{name}: not logged in");
        if (model.Snapshot(account.Id) is not { } snapshot) return Lang.Tr($"{name}：读取中…", $"{name}: loading…");
        var lang = model.Language;
        if (snapshot.Status == AccountStatus.NeedsLogin) return Lang.Tr($"{name}：需要重新登录", $"{name}: log in again");
        if (snapshot.Status == AccountStatus.Error)
        {
            var cached = snapshot.HasData ? " · " + Format.Summary(snapshot, lang) : "";
            return Lang.Tr($"{name}：更新失败", $"{name}: update failed") + cached;
        }
        if (!snapshot.HasData) return Lang.Tr($"{name}：暂无数据", $"{name}: no data yet");
        var stale = snapshot.IsStale(DateTimeOffset.Now) ? Lang.Tr("（旧数据）", " (outdated)") : "";
        return Lang.Tr($"{name}：", $"{name}: ") + Format.Summary(snapshot, lang) + stale;
    }

    /// <summary>Hover effects on the widgets (lifted, veiled) by the menu item that started them. Entering any
    /// other item, or closing the menu, ends them, even when a submenu never got to open.</summary>
    private readonly Dictionary<Forms.ToolStripItem, Action> hoverEffects = [];

    private void EndHoverEffects(Forms.ToolStripItem? except = null)
    {
        foreach (var (item, end) in hoverEffects.ToList())
            if (item != except) end();
    }

    private void BuildMenu()
    {
        var menu = icon.ContextMenuStrip!;
        EndHoverEffects();
        hoverEffects.Clear();
        menu.Items.Clear();
        foreach (var service in new[] { Service.Claude, Service.ChatGpt })
        {
            var accounts = model.Accounts.Where(a => a.Service == service).ToList();
            if (accounts.Count == 0) continue;
            menu.Items.Add(new Forms.ToolStripMenuItem(service.DisplayName()) { Enabled = false });
            foreach (var account in accounts)
                menu.Items.Add(new Forms.ToolStripMenuItem("    " + Line(account)) { Enabled = false });
        }
        if (model.Accounts.Count > 0) menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(new Forms.ToolStripMenuItem(Format.Updated(model.LastRefresh, DateTimeOffset.Now, model.Language)) { Enabled = false });
        menu.Items.Add(Item(model.IsRefreshing ? Lang.Tr("刷新中…", "Refreshing…") : Lang.Tr("立即刷新", "Refresh Now"),
            () => _ = model.RefreshAllAsync(), !model.IsRefreshing));
        menu.Items.Add(ShowItem(menu));
        if (LayoutMenu() is { } layout) menu.Items.Add(layout);
        if (HiddenMenu() is { } hidden) menu.Items.Add(hidden);
        menu.Items.Add(CloseMenu());
        menu.Items.Add(Item(Lang.Tr("设置…", "Settings…"), controller.ShowSettings));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(Item(Lang.Tr("退出额度环", "Quit Quota Rings"), controller.Quit));
        Snappy(menu.Items);
    }

    /// <summary>Show Widgets: while pointed at, every widget comes to the front under the blue veil; leaving
    /// puts them back; choosing it shows them all in front.</summary>
    private Forms.ToolStripMenuItem ShowItem(Forms.ToolStripDropDown menu)
    {
        var widgets = controller.Widgets.ToList();
        var z = new ZOrder();
        var on = false;
        void Start()
        {
            if (on) return;
            on = true;
            foreach (var widget in widgets) widget.ShowMergeHint(true);
            Lift(z, widgets, menu);
        }
        void End()
        {
            if (!on) return;
            on = false;
            foreach (var widget in widgets) widget.ShowMergeHint(false);
            z.Restore();
        }
        var item = new Forms.ToolStripMenuItem(Lang.Tr("显示小组件", "Show Widgets"));
        item.MouseEnter += (_, _) => Start();
        item.MouseLeave += (_, _) => End();
        item.Click += (_, _) =>
        {
            End();
            controller.ShowWidgets();
        };
        hoverEffects[item] = End;
        return item;
    }

    /// <summary>Submenus open the moment the pointer reaches their item, and the others close at once,
    /// instead of after Windows' hover delay.</summary>
    private void Snappy(Forms.ToolStripItemCollection items, bool topLevel = true)
    {
        var entries = items.OfType<Forms.ToolStripMenuItem>().ToList();
        foreach (var entry in entries)
        {
            entry.MouseEnter += (_, _) =>
            {
                // Items inside a submenu keep their parent's effect (Close Widget's numbers and veils).
                if (topLevel) EndHoverEffects(except: entry);
                foreach (var other in entries)
                    if (other != entry && other.DropDown.Visible) other.HideDropDown();
                if (entry.HasDropDownItems && entry.Enabled && !entry.DropDown.Visible) entry.ShowDropDown();
            };
            if (entry.HasDropDownItems) Snappy(entry.DropDownItems, topLevel: false);
        }
    }

    private string AccountName(string id) =>
        model.Accounts.FirstOrDefault(a => a.Id.ToString() == id)?.Name ?? "?";

    /// <summary>Every way to group the AIs into widgets, each AI in one widget; the current one is ticked.</summary>
    private Forms.ToolStripMenuItem? LayoutMenu()
    {
        var ids = model.Accounts.Select(a => a.Id.ToString()).ToList();
        if (ids.Count < 2) return null;
        var current = controller.Grouping();
        var complete = model.HiddenAccounts.Count == 0;
        var layout = new Forms.ToolStripMenuItem(Lang.Tr("布局", "Layout"));
        foreach (var grouping in WidgetLayout.Partitions(ids))
        {
            var text = grouping.Count == 1 ? Lang.Tr("全部合在一起", "All Together")
                : grouping.All(g => g.Count == 1) ? Lang.Tr("全部分开", "All Apart")
                : string.Join("  ｜  ", grouping.Select(g => string.Join(" + ", g.Select(AccountName))));
            var item = Item(text, () => controller.ApplyLayout(grouping));
            item.Checked = complete && WidgetLayout.SameGrouping(current, grouping);
            layout.DropDownItems.Add(item);
        }
        return layout;
    }

    /// <summary>AIs whose widget was closed, to show again.</summary>
    private Forms.ToolStripMenuItem? HiddenMenu()
    {
        var hidden = model.HiddenAccounts.ToList();
        if (hidden.Count == 0) return null;
        var menu = new Forms.ToolStripMenuItem(Lang.Tr("显示已关闭的 AI", "Show Closed AIs"));
        foreach (var id in hidden) menu.DropDownItems.Add(Item(AccountName(id), () => controller.ShowHidden([id])));
        if (hidden.Count > 1)
        {
            menu.DropDownItems.Add(new Forms.ToolStripSeparator());
            menu.DropDownItems.Add(Item(Lang.Tr("全部（放在一个小组件里）", "All (in one widget)"), () => controller.ShowHidden(hidden)));
        }
        return menu;
    }

    private static string WidgetLabel(int index, WidgetWindow widget)
    {
        var config = widget.Config;
        var size = config.Size switch
        {
            WidgetSize.Small => Lang.Tr("小", "small"),
            WidgetSize.Large => Lang.Tr("大", "large"),
            _ => Lang.Tr("中", "medium"),
        };
        var shape = config.Docked ? Lang.Tr("，悬浮球", ", ball") : "";
        return Lang.Tr($"小组件 {index + 1}（{size}{shape}）", $"Widget {index + 1} ({size}{shape})");
    }

    /// <summary>Lifts the given widgets above every window, keeping the menu itself on top of them.</summary>
    private void Lift(ZOrder z, IEnumerable<WidgetWindow> widgets, Forms.ToolStripDropDown dropDown)
    {
        foreach (var surface in widgets.SelectMany(w => w.Surfaces)) z.Lift(surface);
        ZOrder.KeepOnTop(icon.ContextMenuStrip!.Handle);
        ZOrder.KeepOnTop(dropDown.Handle);
    }

    /// <summary>A submenu that picks one widget. While it is open every widget comes to the front, greyed with
    /// its number; the one under the pointer grows and turns 10% transparent, the rest 50%. Afterwards they all
    /// go back where they were, and then the choice is carried out.</summary>
    private Forms.ToolStripMenuItem WidgetPicker(string title, Action<WidgetWindow> pick,
                                                 (string Text, Action Action)? first = null)
    {
        var widgets = controller.Widgets.ToList();
        var z = new ZOrder();
        // Runs once the widgets are back in place, so a widget brought to the front stays there.
        Action? chosen = null;
        var closed = false;
        // The click and the closing can come in either order; the choice runs after both.
        void Choose(Action action)
        {
            if (closed) action();
            else chosen = action;
        }
        var picker = new Forms.ToolStripMenuItem(title) { Enabled = widgets.Count > 0 || first is not null };
        void Focus(WidgetWindow? focused)
        {
            foreach (var widget in widgets) widget.Spotlight(focused is null ? null : widget == focused);
        }
        if (first is { } extra)
        {
            var item = Item(extra.Text, () => Choose(extra.Action));
            item.MouseEnter += (_, _) => Focus(null);
            picker.DropDownItems.Add(item);
            if (widgets.Count > 0) picker.DropDownItems.Add(new Forms.ToolStripSeparator());
        }
        for (var i = 0; i < widgets.Count; i++)
        {
            var widget = widgets[i];
            var item = Item(WidgetLabel(i, widget), () => Choose(() => pick(widget)));
            item.MouseEnter += (_, _) => Focus(widget);
            picker.DropDownItems.Add(item);
        }
        // Numbers and veils appear the moment the pointer reaches the item, and go as soon as it leaves.
        var active = false;
        void On()
        {
            closed = false;
            if (active) return;
            active = true;
            for (var i = 0; i < widgets.Count; i++) widgets[i].ShowNumber(i + 1);
            Lift(z, widgets, picker.DropDown);
        }
        void Off()
        {
            if (!active) return;
            active = false;
            foreach (var widget in widgets)
            {
                widget.ShowNumber(null);
                widget.Spotlight(null);
            }
            z.Restore();
        }
        picker.MouseEnter += (_, _) => On();
        hoverEffects[picker] = Off;
        picker.DropDownOpened += (_, _) =>
        {
            On();
            Lift(z, widgets, picker.DropDown);
        };
        picker.DropDown.MouseLeave += (_, _) => Focus(null);
        picker.DropDownClosed += (_, _) =>
        {
            Off();
            closed = true;
            chosen?.Invoke();
            chosen = null;
        };
        return picker;
    }

    private Forms.ToolStripMenuItem CloseMenu() =>
        WidgetPicker(Lang.Tr("关闭小组件", "Close Widget"), controller.CloseWidget);

    private static Forms.ToolStripMenuItem Item(string text, Action action, bool enabled = true)
    {
        var item = new Forms.ToolStripMenuItem(text) { Enabled = enabled };
        item.Click += (_, _) => action();
        return item;
    }

    public void Dispose()
    {
        model.Changed -= UpdateTooltip;
        icon.Visible = false;
        icon.Dispose();
    }
}
