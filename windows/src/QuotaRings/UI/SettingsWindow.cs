using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using QuotaRings.Core;

namespace QuotaRings.UI;

public sealed class SettingsWindow : Window
{
    private const string DragFormat = "QuotaRings.Account";
    private readonly AppModel model;
    private readonly AppController controller;
    private readonly StackPanel rows = new();
    private readonly Dictionary<Guid, AccountRow> rowViews = [];
    private readonly List<Guid> rowOrder = [];
    private TextBlock? updated;
    private Button? refreshButton;
    private Button? addButton;
    private AppLanguage builtLanguage;

    public SettingsWindow(AppModel model, AppController controller)
    {
        this.model = model;
        this.controller = controller;
        Width = 760;
        Height = 700;
        MinWidth = 640;
        MinHeight = 460;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = Theme.Font;
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Assets/app.ico"));
        Build();
        model.Changed += OnChanged;
        Closed += (_, _) => model.Changed -= OnChanged;
    }

    private AppLanguage L => model.Language;

    private static TextBlock Text(string text, double size = 14, bool secondary = false, FontWeight? weight = null, bool wrap = false)
    {
        var block = new TextBlock
        {
            Text = text, FontSize = size, FontWeight = weight ?? FontWeights.Normal,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
        };
        if (secondary) block.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        return block;
    }

    private static Border Card(UIElement child)
    {
        var card = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 0, 0, 8), BorderThickness = new Thickness(1), Child = child };
        card.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        return card;
    }

    private static TextBlock SectionHeader(string text) =>
        With(Text(text, 15, weight: FontWeights.SemiBold), t => t.Margin = new Thickness(2, 16, 0, 8));

    private static T With<T>(T element, Action<T> configure)
    {
        configure(element);
        return element;
    }

    private static Grid SettingRow(string label, UIElement control, string? help = null)
    {
        var grid = new Grid { MinHeight = 36 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = Text(label);
        text.VerticalAlignment = VerticalAlignment.Center;
        if (help is not null) grid.ToolTip = help;
        grid.Children.Add(text);
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return grid;
    }

    private void Build()
    {
        builtLanguage = L;
        Title = L.Pick("额度环", "Quota Rings");
        var content = new StackPanel { Margin = new Thickness(24, 8, 24, 24) };

        if (model.NeedsRecovery)
        {
            var banner = Text(L.Pick("部分账号配置无法读取，已保留原始备份并恢复可用账号。",
                "Some account settings could not be read. The original data was backed up and available accounts were recovered."), 13, wrap: true);
            banner.Foreground = Theme.Brush(0xC86400);
            content.Children.Add(Card(banner));
        }

        // Accounts
        content.Children.Add(SectionHeader(L.Pick("账号", "Accounts")));
        // The account list is kept across rebuilds; it must leave the old layout before joining the new one.
        (rows.Parent as Panel)?.Children.Remove(rows);
        content.Children.Add(rows);
        BuildRows();

        addButton = new Button { Content = L.Pick("添加账号 ▾", "Add Account ▾"), Padding = new Thickness(14, 5, 14, 6), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        var addMenu = new ContextMenu();
        addMenu.Items.Add(MenuItem("Claude", () => model.AddAccount(Service.Claude)));
        addMenu.Items.Add(MenuItem(L.Pick("ChatGPT（Codex 额度）", "ChatGPT (Codex limits)"), () => model.AddAccount(Service.ChatGpt)));
        addButton.ContextMenu = addMenu;
        addButton.Click += (_, _) => { addMenu.PlacementTarget = addButton; addMenu.Placement = PlacementMode.Bottom; addMenu.IsOpen = true; };
        addButton.IsEnabled = model.Accounts.Count < AppModel.MaxAccounts;
        content.Children.Add(addButton);
        content.Children.Add(With(Text(L.Pick(
            "拖动左侧的 ≡ 调整顺序。小组件按账号数量自动排版：小号和中号一页最多 4 个，大号最多 6 个，再多时点击小组件翻页。每个账号的登录单独保存在这台电脑上，只用来读取用量数据。",
            "Drag ≡ to change the order. Widgets lay themselves out by account count: up to 4 per page on small and medium, 6 on large; click the widget to see more pages. Each login is stored separately on this PC and is only used to read usage numbers."),
            12, secondary: true, wrap: true), t => t.Margin = new Thickness(2, 10, 0, 0)));

        // General
        content.Children.Add(SectionHeader(L.Pick("通用", "General")));
        var general = new StackPanel();

        // Named in both languages, so it can be found whichever language the window is in.
        var language = Segmented(new[] { (AppLanguage.System, L.Pick("跟随系统", "System")), (AppLanguage.Zh, "中文"), (AppLanguage.En, "English") },
                                 model.Language, value => model.Language = value);
        general.Children.Add(SettingRow("语言 Language", language));

        var interval = new ComboBox { MinWidth = 160 };
        foreach (var minutes in AppSettings.RefreshChoices)
            interval.Items.Add(new ComboBoxItem { Content = L.Pick($"{minutes} 分钟", $"{minutes} minutes"), Tag = minutes, IsSelected = model.RefreshMinutes == minutes });
        interval.SelectionChanged += (_, _) => { if (interval.SelectedItem is ComboBoxItem { Tag: int value }) model.RefreshMinutes = value; };
        general.Children.Add(SettingRow(L.Pick("刷新间隔", "Refresh every"), interval));

        var seconds = new CheckBox { IsChecked = model.ShowSeconds, VerticalAlignment = VerticalAlignment.Center };
        seconds.Click += (_, _) => model.ShowSeconds = seconds.IsChecked == true;
        general.Children.Add(SettingRow(L.Pick("显示秒数", "Show seconds"), seconds,
            L.Pick("在小组件的倒计时和上次更新时间中显示秒数。", "Show seconds in widget countdowns and last update times.")));

        var login = new CheckBox { IsChecked = LaunchAtLogin.Enabled, VerticalAlignment = VerticalAlignment.Center };
        login.Click += (_, _) => { LaunchAtLogin.Enabled = login.IsChecked == true; login.IsChecked = LaunchAtLogin.Enabled; };
        general.Children.Add(SettingRow(L.Pick("开机时自动启动", "Open at login"), login));

        updated = Text("", 13, secondary: true);
        updated.VerticalAlignment = VerticalAlignment.Center;
        refreshButton = new Button { Padding = new Thickness(14, 5, 14, 6) };
        refreshButton.Click += (_, _) => _ = model.RefreshAllAsync();
        var refreshRow = new Grid { MinHeight = 40, Margin = new Thickness(0, 4, 0, 0) };
        refreshRow.ColumnDefinitions.Add(new ColumnDefinition());
        refreshRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        refreshRow.Children.Add(updated);
        Grid.SetColumn(refreshButton, 1);
        refreshRow.Children.Add(refreshButton);
        general.Children.Add(refreshRow);
        content.Children.Add(Card(general));

        // Widgets
        content.Children.Add(SectionHeader(L.Pick("桌面小组件", "Desktop Widgets")));
        var widgetButtons = new WrapPanel();
        var show = new Button { Content = L.Pick("显示所有小组件", "Show All Widgets"), Padding = new Thickness(14, 5, 14, 6) };
        show.Click += (_, _) => controller.ShowWidgets();
        widgetButtons.Children.Add(show);
        var widgetCard = new StackPanel();
        widgetCard.Children.Add(widgetButtons);
        widgetCard.Children.Add(With(Text(L.Pick(
            "小组件是可以拖动的桌面小窗，点击翻页。每个 AI 只出现在一个小组件里：右键小组件可以把某个 AI 拆分出去，把一个小组件拖到另一个上就能合并；托盘菜单的“布局”可以一次选好怎么分组。默认的吸附方式是悬浮球，拖到屏幕边缘收成半圆，鼠标移上去展开。",
            "Widgets are small desktop windows; click one to turn the page. Each AI shows in one widget only: right-click a widget to tear an AI off, drag one widget onto another to merge them, or pick a grouping from Layout in the tray menu. By default a widget snaps as a ball: drop it on a screen edge to tuck it into a half circle that opens while the mouse is over it."),
            12, secondary: true, wrap: true), t => t.Margin = new Thickness(0, 10, 0, 0)));
        content.Children.Add(Card(widgetCard));

        Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        UpdateStatus();
    }

    private static MenuItem MenuItem(string header, Action action, bool enabled = true)
    {
        var item = new MenuItem { Header = header, IsEnabled = enabled };
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>A sliding choice of a few options: the chosen one sits on a blue pill that glides to the next.</summary>
    private static FrameworkElement Segmented<T>(IReadOnlyList<(T Value, string Text)> options, T chosen, Action<T> pick)
    {
        var track = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(3) };
        track.SetResourceReference(Border.BackgroundProperty, "ControlFillColorSecondaryBrush");
        var grid = new Grid();
        foreach (var _ in options) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var thumb = new Border { CornerRadius = new CornerRadius(7), Background = Theme.Brush(0x2F6FEB), RenderTransform = new TranslateTransform() };
        Grid.SetColumnSpan(thumb, 1);
        grid.Children.Add(thumb);
        var labels = new List<TextBlock>();
        var index = Math.Max(0, options.ToList().FindIndex(o => EqualityComparer<T>.Default.Equals(o.Value, chosen)));
        void Paint()
        {
            for (var i = 0; i < labels.Count; i++)
            {
                if (i == index) labels[i].Foreground = Brushes.White;
                else labels[i].SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            }
        }
        for (var i = 0; i < options.Count; i++)
        {
            var column = i;
            var label = new TextBlock
            {
                Text = options[i].Text, Padding = new Thickness(14, 5, 14, 6), TextAlignment = TextAlignment.Center,
                Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand,
            };
            label.MouseLeftButtonUp += (_, _) =>
            {
                if (column == index) return;
                var width = thumb.ActualWidth;
                var from = (column - index) * -width;
                index = column;
                Grid.SetColumn(thumb, index);
                Paint();
                ((TranslateTransform)thumb.RenderTransform).BeginAnimation(TranslateTransform.XProperty,
                    new System.Windows.Media.Animation.DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(160))
                    { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } });
                pick(options[column].Value);
            };
            Grid.SetColumn(label, i);
            grid.Children.Add(label);
            labels.Add(label);
        }
        Grid.SetColumn(thumb, index);
        Paint();
        track.Child = grid;
        return track;
    }

    private void OnChanged()
    {
        if (builtLanguage != L)
        {
            // Rebuilt once the click that changed the language has finished, never in the middle of it.
            builtLanguage = L;
            Dispatcher.BeginInvoke(Build, System.Windows.Threading.DispatcherPriority.Background);
            return;
        }
        var ids = model.Accounts.Select(a => a.Id).ToList();
        if (!ids.SequenceEqual(rowOrder)) BuildRows();
        else foreach (var account in model.Accounts) rowViews[account.Id].Update(account);
        if (addButton is not null) addButton.IsEnabled = model.Accounts.Count < AppModel.MaxAccounts;
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        if (updated is not null) updated.Text = Format.Updated(model.LastRefresh, DateTimeOffset.Now, L);
        if (refreshButton is not null)
        {
            refreshButton.Content = model.IsRefreshing ? L.Pick("刷新中…", "Refreshing…") : L.Pick("立即刷新", "Refresh Now");
            refreshButton.IsEnabled = !model.IsRefreshing;
        }
    }

    private void BuildRows()
    {
        rows.Children.Clear();
        rowViews.Clear();
        rowOrder.Clear();
        rowOrder.AddRange(model.Accounts.Select(a => a.Id));
        if (model.Accounts.Count == 0)
        {
            rows.Children.Add(Card(Text(L.Pick("还没有账号。添加一个 Claude 或 ChatGPT 账号，然后登录。",
                                               "No accounts yet. Add a Claude or ChatGPT account, then log in."), 13, secondary: true, wrap: true)));
            return;
        }
        var list = new StackPanel();
        foreach (var account in model.Accounts)
        {
            var row = new AccountRow(this, account);
            rowViews[account.Id] = row;
            list.Children.Add(row.View);
        }
        rows.Children.Add(Card(list));
    }

    // One account

    private sealed class AccountRow
    {
        private readonly SettingsWindow owner;
        private readonly TextBox name = new() { Width = 180, VerticalContentAlignment = VerticalAlignment.Center };
        private readonly TextBlock status = Text("", 13);
        private readonly TextBlock warning = new() { FontFamily = Theme.Icons, FontSize = 12, Foreground = Theme.Brush(0xC86400), Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock detail = Text("", 12, secondary: true);
        private readonly Button login = new() { Padding = new Thickness(10, 4, 10, 5), MinWidth = 96 };
        private readonly Button more = new() { Content = new TextBlock { Text = Glyph.More, FontFamily = Theme.Icons, FontSize = 14 }, Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(6, 0, 0, 0) };
        private AccountConfig account;

        public Border View { get; }

        private AppModel Model => owner.model;
        private AppLanguage L => owner.L;

        public AccountRow(SettingsWindow owner, AccountConfig account)
        {
            this.owner = owner;
            this.account = account;
            var grip = new TextBlock { Text = Glyph.Grip, FontFamily = Theme.Icons, FontSize = 14, Cursor = Cursors.SizeAll, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(2, 6, 10, 6), Background = Brushes.Transparent, ToolTip = L.Pick("拖动调整顺序", "Drag to reorder") };
            grip.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
            grip.MouseMove += (_, e) =>
            {
                if (e.LeftButton == MouseButtonState.Pressed)
                    DragDrop.DoDragDrop(grip, new DataObject(DragFormat, this.account.Id.ToString()), DragDropEffects.Move);
            };

            name.Text = account.Name;
            name.TextChanged += (_, _) => { if (name.Text != this.account.Name) Model.Rename(this.account.Id, name.Text); };
            System.Windows.Automation.AutomationProperties.SetName(name, L.Pick("账号名称", "Account name"));

            var statusLine = new StackPanel { Orientation = Orientation.Horizontal };
            statusLine.Children.Add(warning);
            statusLine.Children.Add(status);
            var text = new StackPanel { Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(statusLine);
            text.Children.Add(detail);

            login.Click += (_, _) => owner.controller.Login(this.account);
            more.Click += (_, _) => ShowMenu();
            System.Windows.Automation.AutomationProperties.SetName(more, L.Pick("账号操作", "Account actions"));

            var grid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            foreach (var width in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            UIElement[] cells = [grip, name, text, login, more];
            for (var i = 0; i < cells.Length; i++)
            {
                Grid.SetColumn(cells[i], i);
                grid.Children.Add(cells[i]);
            }
            View = new Border { Child = grid, CornerRadius = new CornerRadius(6), Padding = new Thickness(4, 0, 4, 0), AllowDrop = true, Background = Brushes.Transparent };
            View.DragOver += (_, e) =>
            {
                var valid = e.Data.GetData(DragFormat) is string id && id != this.account.Id.ToString();
                e.Effects = valid ? DragDropEffects.Move : DragDropEffects.None;
                View.Background = valid ? Theme.Brush(0x0071E3, 0.15) : Brushes.Transparent;
                e.Handled = true;
            };
            View.DragLeave += (_, _) => View.Background = Brushes.Transparent;
            View.Drop += (_, e) =>
            {
                View.Background = Brushes.Transparent;
                if (e.Data.GetData(DragFormat) is string id && Guid.TryParse(id, out var moved) && moved != this.account.Id)
                    Model.MoveAccount(moved, this.account.Id);
            };
            Update(account);
        }

        public void Update(AccountConfig next)
        {
            account = next;
            if (!name.IsKeyboardFocusWithin && name.Text != account.Name) name.Text = account.Name;
            var snapshot = Model.Snapshot(account.Id);
            status.Text = $"{account.Service.DisplayName()} · {State(snapshot)}";
            status.ToolTip = status.Text;
            var isError = snapshot?.Status == AccountStatus.Error;
            warning.Text = isError ? Glyph.Warning : "";
            warning.Visibility = isError ? Visibility.Visible : Visibility.Collapsed;
            var detailText = Detail(snapshot);
            detail.Text = detailText ?? "";
            detail.ToolTip = detailText;
            detail.Visibility = detailText is null ? Visibility.Collapsed : Visibility.Visible;
            login.Content = account.RemoteId is null ? L.Pick("登录…", "Log In…") : L.Pick("重新登录…", "Log In Again…");
            login.IsEnabled = !Model.IsChanging(account.Id);
        }

        private string State(AccountSnapshot? snapshot)
        {
            if (account.RemoteId is null) return L.Pick("未登录", "Not logged in");
            return snapshot?.Status switch
            {
                AccountStatus.NeedsLogin => L.Pick("需要重新登录", "Log in again"),
                AccountStatus.Error => L.Pick("暂时获取失败", "Couldn't update"),
                _ => account.Plan is { } plan ? L.Pick($"已登录 · {plan}", $"Logged in · {plan}") : L.Pick("已登录", "Logged in"),
            };
        }

        private string? Detail(AccountSnapshot? snapshot)
        {
            if (snapshot is null) return null;
            if (snapshot.Status == AccountStatus.Error && snapshot.Message is { } message) return message;
            return snapshot.HasData ? Format.Summary(snapshot, L) : snapshot.Message;
        }

        private void ShowMenu()
        {
            var index = Model.Accounts.ToList().FindIndex(a => a.Id == account.Id);
            var changing = Model.IsChanging(account.Id);
            var menu = new ContextMenu { PlacementTarget = more, Placement = PlacementMode.Bottom };
            menu.Items.Add(MenuItem(L.Pick("上移", "Move Up"), () => Model.MoveAccount(account.Id, -1), index > 0));
            menu.Items.Add(MenuItem(L.Pick("下移", "Move Down"), () => Model.MoveAccount(account.Id, 1), index < Model.Accounts.Count - 1));
            menu.Items.Add(new Separator());
            if (account.Service == Service.Claude)
                menu.Items.Add(MenuItem(L.Pick("粘贴 sessionKey…", "Paste sessionKey…"), PasteSessionKey, !changing));
            menu.Items.Add(MenuItem(L.Pick("退出登录", "Log Out"), () => _ = Model.SignOutAsync(account.Id), account.RemoteId is not null && !changing));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem(L.Pick("删除这个账号", "Remove Account"), Remove));
            menu.IsOpen = true;
        }

        private void Remove()
        {
            var answer = MessageBox.Show(owner, L.Pick($"删除账号“{account.Name}”？它的登录信息也会一起删除。", $"Remove “{account.Name}”? Its login is deleted too."),
                L.Pick("删除账号", "Remove Account"), MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.OK) _ = Model.RemoveAsync(account.Id);
        }

        private void PasteSessionKey()
        {
            var dialog = new SessionKeyDialog(L) { Owner = owner };
            if (dialog.ShowDialog() == true) _ = Model.UseSessionKeyAsync(dialog.Key, account.Id);
        }
    }
}

/// <summary>The fallback when the built-in login page doesn't work for a Claude account.</summary>
public sealed class SessionKeyDialog : Window
{
    private readonly PasswordBox box = new() { Height = 30, VerticalContentAlignment = VerticalAlignment.Center };

    public string Key => box.Password;

    public SessionKeyDialog(AppLanguage lang)
    {
        Title = lang.Pick("粘贴 sessionKey", "Paste sessionKey");
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = Theme.Font;
        var message = new TextBlock
        {
            Text = lang.Pick("内置登录页用不了时的备用办法：在浏览器里登录 claude.ai，打开开发者工具（F12）→ 应用程序 → Cookie，复制 sessionKey 的值。",
                             "A fallback if the built-in login page doesn't work: log in to claude.ai in a browser, open Developer Tools (F12) → Application → Cookies and copy the value of sessionKey."),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12),
        };
        var cancel = new Button { Content = lang.Pick("取消", "Cancel"), IsCancel = true, MinWidth = 88, Padding = new Thickness(12, 5, 12, 6) };
        var save = new Button { Content = lang.Pick("保存", "Save"), IsDefault = true, MinWidth = 88, Padding = new Thickness(12, 5, 12, 6), Margin = new Thickness(8, 0, 0, 0) };
        save.Click += (_, _) => DialogResult = box.Password.Trim().Length > 0;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        var stack = new StackPanel { Margin = new Thickness(20) };
        stack.Children.Add(message);
        stack.Children.Add(box);
        stack.Children.Add(buttons);
        Content = stack;
        Loaded += (_, _) => box.Focus();
    }
}
