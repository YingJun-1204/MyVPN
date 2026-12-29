using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Interop;
using System.Diagnostics;
using WF = System.Windows.Forms;
using Drawing = System.Drawing;
using System.Reflection;
namespace MyVPN;
public partial class MainWindow : Window
{
    Engine? engine;
    Engine E => engine ?? throw new Exception("Clash 未连接");
    Preferences P => E.P;
    WF.NotifyIcon tray = new();
    DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(6) };
    bool busy, quitting, polling;
    TextBlock? mainLabel;
    string page = "应用分流", mainNode = "—", warning = "", lastAlarm = "";
    Dictionary<string, string> live = new(), actual = new();
    Dictionary<string, TextBlock> labels = new();
    Dictionary<string, int> fails = new();
    DateTime lastCheck = DateTime.MinValue;
    TextBox? input;
    CheckBox? subs;
    Domain? editing;
    static Brush B(string hex) => (Brush)new BrushConverter().ConvertFromString(hex)!;
    const string Blue = "#2458D6", Ink = "#182B4B", Grey = "#657791", Green = "#007959", Red = "#B53D35";
    static TextBlock Txt(string s, double size = 13, string color = Ink, bool bold = false) => new() { Text = s, FontSize = size, Foreground = B(color), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis };
    static StackPanel Row() => new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    static Button Btn(string name, Action click, bool main = false)
    {
        var b = new Button { Content = name, VerticalAlignment = VerticalAlignment.Center };
        if (main)
            b.SetResourceReference(StyleProperty, "Primary");
        b.Click += (s, e) => click();
        return b;
    }
    static Border Card(UIElement child, int padding = 0)
    {
        var c = new Border { Child = child, Padding = new Thickness(padding), Margin = new Thickness(0, 0, 0, 12) };
        c.SetResourceReference(StyleProperty, "Card");
        return c;
    }
    static Grid Line(double h, params (UIElement el, double width)[] items)
    {
        var g = new Grid { Height = h, Margin = new Thickness(18, 0, 18, 0) };
        foreach (var (child, width) in items)
        {
            var def = new ColumnDefinition { Width = width <= 0 ? new GridLength(-width, GridUnitType.Star) : new GridLength(width) };
            Grid.SetColumn(child, g.ColumnDefinitions.Count);
            g.ColumnDefinitions.Add(def);
            g.Children.Add(child);
        }
        return g;
    }
    static Border Sep() => new() { Height = 1, Background = B("#ECF0F6"), Margin = new Thickness(16, 0, 16, 0) };
    static Button Tab(string s, bool active, Action click)
    {
        var b = Btn(s, click);
        b.Background = b.BorderBrush = active ? B("#EAF0FF") : Brushes.Transparent;
        b.Foreground = B(active ? Blue : Grey);
        b.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        b.Margin = new Thickness(0, 0, 4, 0);
        b.Padding = new Thickness(13, 7, 13, 7);
        return b;
    }
    static BitmapSource Pic(Drawing.Icon icon) => Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
    Dictionary<string, ImageSource> images = new();
    void LoadIcons()
    {
        foreach (var app in AppInfo.All)
        {
            string? path = app.Key switch
            {
                "Chrome" => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe"),
                "Edge" => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
                "AGY" => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Antigravity IDE\Antigravity IDE.exe"),
                _ => null
            };
            foreach (var exe in app.Exes.Reverse())
            {
                if (File.Exists(path))
                    break;
                path = null;
                foreach (var proc in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
                {
                    using (proc)
                    {
                        try
                        {
                            path ??= proc.MainModule?.FileName;
                        }
                        catch { /* Protected process. The icon is optional. */ }
                    }
                }
            }
            if (!File.Exists(path))
                continue;
            try
            {
                using var ic = Drawing.Icon.ExtractAssociatedIcon(path);
                if (ic != null)
                    images[app.Key] = Pic(ic);
            }
            catch { }
        }
    }
    public MainWindow()
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 20);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 18);
        var icon = Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? Drawing.SystemIcons.Application;
        Icon = Logo.Source = Pic(icon);
        tray.Icon = icon;
        tray.Text = "MyVPN  ·  网络管理";
        tray.MouseClick += (s, e) => { if (e.Button == WF.MouseButtons.Left) Open("应用分流"); };
        tray.Visible = true;
        LoadIcons();
        MenuTray();
        Closing += (s, e) => { if (!quitting) { e.Cancel = true; Hide(); } };
        Closed += (s, e) => { timer.Stop(); tray.Visible = false; tray.Dispose(); engine?.Dispose(); };
        timer.Tick += async (s, e) =>
        {
            if (engine == null || disconnected)
                await Connect();
            else
                await Poll();
        };
        System.Windows.Application.Current.SessionEnding += (s, e) => quitting = true;
    }
    bool disconnected;
    readonly DateTime silentUntil = DateTime.Now.AddSeconds(60);
    public async void StartMonitoring()
    {
        await Connect();
        if (!quitting)
            timer.Start();
    }
    void Open(string tab)
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        page = tab;
        Scroll.ScrollToTop();
        Draw();
        if (tab == "直连名单")
            input?.Focus();
    }
    void MenuTray()
    {
        var menu = new WF.ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = true };
        menu.Items.Add("打开 MyVPN", null, (_, _) => Open("应用分流"));
        menu.Items.Add("添加直连域名…", null, (_, _) => { editing = null; Open("直连名单"); });
        if (engine?.P.Enabled == true)
        {
            menu.Items.Add(new WF.ToolStripSeparator());
            foreach (var a in AppInfo.All)
            {
                var sub = new WF.ToolStripMenuItem(a.Name + "   ›   " + Display(ShowRoute(a)));
                void Item(string label, string mode, string node = "")
                {
                    var item = new WF.ToolStripMenuItem(label) { Checked = P.Apps[a.Key] == new Choice(mode, node) };
                    item.Click += (_, _) => Change(a, new(mode, node));
                    sub.DropDownItems.Add(item);
                }
                if (a.Web)
                    Item("全部直连", "直连", P.Apps[a.Key].Node);
                else
                {
                    Item("直连", "直连");
                    Item("跟随 Clash 规则", "跟随 Clash");
                }
                string mode = a.Web ? "智能分流" : "代理";
                Item(a.Web ? "智能分流 · Clash 主节点" : "使用 Clash 主节点", mode);
                sub.DropDownItems.Add(new WF.ToolStripSeparator());
                foreach (var n in E.Nodes)
                    Item(Display(n), mode, n);
                menu.Items.Add(sub);
            }
        }
        menu.Items.Add(new WF.ToolStripSeparator());
        menu.Items.Add("完全退出", null, (_, _) => { if (!busy) { quitting = true; Close(); } });
        var old = tray.ContextMenuStrip;
        tray.ContextMenuStrip = menu;
        if (old != null)
            Dispatcher.BeginInvoke(new Action(() => old.Dispose()));
    }
    static string Display(string s) => Regex.Replace(s, @"^(?:\uD83C[\uDDE6-\uDDFF]){2}\s*", "").Replace(" | ", "  ·  ");
    string ShowRoute(AppInfo a)
    {
        var c = P.Apps[a.Key];
        return c.Mode is "智能分流" or "代理" ? (c.Node == "" ? "Clash 主节点" : c.Node) : c.Mode;
    }
    async Task Connect()
    {
        if (busy || polling)
            return;
        try
        {
            engine?.Dispose();
            engine = null;
            engine = new Engine();
            Draw();
            MenuTray();
            await Poll();
            Say(P.Enabled ? "分流已启用，关闭窗口可收至托盘。" : "首次使用前请启用分流。");
        }
        catch (Exception ex) { Alarm(ex.Message); Draw(); }
    }
    void Alarm(string s)
    {
        warning = s;
        WarnText.Text = s;
        Warning.Visibility = s.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    void Say(string s, bool error = false)
    {
        Info.Text = s;
        Info.ToolTip = s;
        Info.Foreground = B(error ? Red : Grey);
        if (error && !IsVisible)
            tray.ShowBalloonTip(3500, "MyVPN", s, WF.ToolTipIcon.Warning);
    }
    async void RefreshClick(object s, RoutedEventArgs args)
    {
        if (busy)
            return;
        if (engine == null)
            await Connect();
        else
        {
            lastCheck = DateTime.MinValue;
            await Poll();
            if (warning == "")
                Say("已刷新 Clash 连接状态。");
        }
    }
    async Task Poll()
    {
        if (engine == null || busy || polling)
            return;
        polling = true;
        try
        {
            if (Disk.Profile != P.Profile)
                throw new Exception("已切换订阅，请切回原订阅后再使用 MyVPN。");
            var cfg = await E.Api.Call("/configs");
            var nodes = await E.Api.Nodes();
            bool tun = cfg.GetProperty("tun").GetProperty("enable").GetBoolean();
            var errors = new List<string>();
            if (cfg.Str("mode").ToLowerInvariant() != "rule")
                errors.Add("请将 Clash 切换到规则模式。");
            if (!tun)
                errors.Add("TUN 已关闭，部分应用可能绕过分流。");
            mainNode = nodes.Now(P.Main);
            if (mainLabel != null)
                mainLabel.Text = Footer();
            if (P.Enabled && await E.Count() != P.Domains.Count)
                errors.Add("名单尚未同步，请在设置中重新接入。");
            if (P.Enabled && nodes.TryGetProperty("MyVPN-Chrome", out var webGroup))
            {
                if (webGroup.GetProperty("all").GetArrayLength() == 1 && nodes.TryGetProperty("MyVPN-Edge", out var edgeGroup))
                    webGroup = edgeGroup;
                var ns = webGroup.GetProperty("all").EnumerateArray().Select(n => n.GetString()!).Where(x => x != P.Main && x != "REJECT" && x != "DIRECT").ToArray();
                if (ns.Length > 0 && !ns.ToHashSet().SetEquals(E.Nodes))
                {
                    E.Nodes = Routing.Names(Routing.Map(File.ReadAllText(Disk.Config)));
                    MenuTray();
                    if (page == "应用分流" && !busy)
                        Draw();
                }
            }
            Status.Text = "Clash 已连接    ·    TUN " + (tun ? "开启" : "关闭");
            Light.Fill = B("#15B287");
            var list = await E.Api.Connections();
            disconnected = false;
            ObserveUU(list);
            bool probe = DateTime.Now - lastCheck > TimeSpan.FromMinutes(2);
            var fixedNodes = new HashSet<string>();
            if (P.Enabled)
            {
                foreach (var a in AppInfo.All)
                {
                    var want = P.Desired(a);
                    var now = nodes.Now(a.Group);
                    if (now == "")
                    {
                        errors.Add("分流规则未加载，请在「设置」中重新接入。");
                        break;
                    }
                    if (now != want)
                        errors.Add(a.Name + (now == "REJECT" ? " 固定节点缺失，已阻止换线。" : " 当前策略与本地选择不一致。"));
                    if (P.Apps[a.Key].Node != "" && P.Apps[a.Key].Node == now)
                        fixedNodes.Add(now);
                    var cs = list.Where(x => AppInfo.Find(x.GetProperty("metadata").Str("process")) == a).ToArray();
                    var routes = cs.Select(v => v.GetProperty("chains").EnumerateArray().FirstOrDefault().ToString()).Where(n => n != "").Distinct().ToArray();
                    live[a.Key] = cs.Length == 0 ? "暂无连接" : cs.Length + " 条连接";
                    actual[a.Key] = routes.Length == 0 ? "尚无活动连接" : string.Join("、", routes);
                    if (labels.TryGetValue(a.Key, out var lab))
                    {
                        lab.Text = live[a.Key];
                        lab.Foreground = B(cs.Length == 0 ? Grey : Green);
                        lab.ToolTip = actual[a.Key];
                    }
                }
                if (probe)
                {
                    lastCheck = DateTime.Now;
                    _ = CheckNodes(fixedNodes, E);
                }
                foreach (string n in fixedNodes)
                    if (fails.GetValueOrDefault(n) >= 2)
                        errors.Add(n + " 连续两次探测失败，已保留选择。");
            }
            TimeLabel.Text = "上次同步  " + DateTime.Now.ToString("HH:mm:ss");
            Alarm(string.Join("  ", errors.Distinct()));
        }
        catch (Exception ex) { disconnected = true; Light.Fill = B("#E09722"); Status.Text = "连接异常"; Alarm("无法同步，请检查 Clash Verge。" + ex.Message); }
        finally
        {
            if (!quitting && warning != "" && warning != lastAlarm && !IsVisible && DateTime.Now >= silentUntil)
                tray.ShowBalloonTip(4000, "MyVPN · 分流提醒", warning, WF.ToolTipIcon.Warning);
            if (DateTime.Now >= silentUntil || IsVisible)
                lastAlarm = warning;
            polling = false;
        }
    }
    async Task CheckNodes(HashSet<string> set, Engine e)
    {
        foreach (string n in set)
        {
            var ok = await e.Api.Probe(n);
            if (engine != e)
                return;
            fails[n] = ok ? 0 : fails.GetValueOrDefault(n) + 1;
        }
    }
    async void Change(AppInfo a, Choice c)
    {
        if (engine == null || c == P.Apps[a.Key] || busy)
            return;
        await Work(async () => { await E.Switch(a, c); return a.Name + " 已更新，新连接使用 " + ShowRoute(a) + "。"; });
    }
    async Task Work(Func<Task<string>> fn)
    {
        if (busy)
            return;
        busy = true;
        Body.IsEnabled = Tabs.IsEnabled = false;
        Say("正在同步到 Clash…");
        try
        {
            var result = await fn();
            editing = null;
            MenuTray();
            Say(result);
            lastCheck = DateTime.MinValue;
        }
        catch (Exception ex) { Say(ex.Message, true); MessageBox.Show(this, ex.Message, "MyVPN · 未完成", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally { busy = false; Body.IsEnabled = Tabs.IsEnabled = true; Draw(); await Poll(); }
    }
    void Header(string title, string sub, string? action = null, Action? click = null)
    {
        var d = new DockPanel { Margin = new Thickness(0, 0, 0, 17) };
        if (action != null)
        {
            var button = Btn(action, click!, true);
            DockPanel.SetDock(button, Dock.Right);
            d.Children.Add(button);
        }
        var titleBox = new StackPanel();
        titleBox.Children.Add(Txt(title, 21, Ink, true));
        var desc = Txt(sub, 12, Grey);
        desc.Margin = new Thickness(0, 5, 5, 0);
        titleBox.Children.Add(desc);
        d.Children.Add(titleBox);
        Body.Children.Add(d);
    }
    void Draw()
    {
        Tabs.Children.Clear();
        Body.Children.Clear();
        labels.Clear();
        input = null;
        foreach (var s in new[] { "应用分流", "直连名单", "UU 远程", "设置" })
            Tabs.Children.Add(Tab(s, s == page, () => { page = s; Scroll.ScrollToTop(); Draw(); }));
        if (engine == null)
        {
            Header("连接 Clash Verge", "请启动本机 Clash Verge，再重新连接。", "重新连接", async () => await Connect());
            return;
        }
        if (page == "UU 远程")
        {
            UUPage();
            return;
        }
        if (!P.Enabled && page != "设置")
        {
            Header("开始管理应用网络", "首次接入将备份当前订阅扩展，并让 Clash 加载分流规则。", "启用分流", () => Activate(true));
            Body.Children.Add(Card(Txt("保持 TUN 和规则模式开启。首次加载期间，网络连接可能短暂波动。", 13, Grey), 22));
            return;
        }
        if (page == "应用分流")
            AppsPage();
        else if (page == "直连名单")
            SitesPage();
        else
            SettingsPage();
    }
    string Footer() => "主节点   " + Display(mainNode) + "     ·     直连名单仅用于智能分流的浏览器";
    void AppsPage()
    {
        Header("应用分流", "为每个应用设置新连接的出口。悬停在连接数上可查看实际节点。", "直连名单  " + P.Domains.Count + "  ›", () => Open("直连名单"));
        var grid = new StackPanel();
        grid.Children.Add(Line(40, (Txt("应用", 12, Grey), 173), (Txt("分流模式", 12, Grey), 186), (Txt("代理节点", 12, Grey), -1), (Txt("实时连接", 12, Grey), 88)));
        foreach (var a in AppInfo.All)
        {
            var c = P.Apps[a.Key];
            var left = Row();
            if (images.TryGetValue(a.Key, out var icon))
                left.Children.Add(new Image { Source = icon, Width = 30, Height = 30, Margin = new Thickness(0, 0, 11, 0) });
            left.Children.Add(Txt(a.Name, 14, Ink, true));
            var modes = Row();
            foreach (string mode in a.Web ? new[] { "直连", "智能分流" } : new[] { "直连", "代理", "跟随 Clash" })
            {
                var btn = Tab(mode, mode == c.Mode, () => Change(a, new Choice(mode, c.Node)));
                btn.FontSize = 12;
                btn.Padding = new Thickness(7, 7, 7, 7);
                btn.Margin = new Thickness(0, 0, 1, 0);
                modes.Children.Add(btn);
            }
            var active = c.Mode is "智能分流" or "代理";
            var box = new ComboBox { FontSize = 12, MaxDropDownHeight = 310, VerticalContentAlignment = VerticalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Height = 33, Padding = new Thickness(9, 5, 5, 5), Margin = new Thickness(0, 0, 20, 0), IsEnabled = active, Background = Brushes.White, BorderBrush = B("#D7E0F0") };
            var options = new List<string> { "" };
            options.AddRange(E.Nodes);
            if (!options.Contains(c.Node))
                options.Add(c.Node);
            if (active)
            {
                foreach (var name in options)
                    box.Items.Add(name == "" ? "Clash 主节点" : E.Nodes.Contains(name) ? Display(name) : "缺失 · " + Display(name));
                box.SelectedIndex = options.IndexOf(c.Node);
                box.ToolTip = c.Node == "" ? "主节点 · " + Display(mainNode) : c.Node;
                box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0) Change(a, new(c.Mode, options[box.SelectedIndex])); };
            }
            else
            {
                box.Items.Add(c.Mode == "直连" ? "本地网络" : "按 Clash 规则选择");
                box.SelectedIndex = 0;
            }
            var n = Txt(live.GetValueOrDefault(a.Key, "检测中"), 12, Grey);
            labels[a.Key] = n;
            grid.Children.Add(Sep());
            grid.Children.Add(Line(64, (left, 173), (modes, 186), (box, -1), (n, 88)));
        }
        Body.Children.Add(Card(grid));
        var footer = mainLabel = Txt(Footer(), 12, Grey);
        footer.Margin = new Thickness(4, 1, 0, 0);
        Body.Children.Add(footer);
    }
    void SitesPage()
    {
        Header("浏览器直连名单", "Chrome 和 Edge 在智能分流时共用此名单。直连模式下所有网站都走本地网络。");
        var pane = new StackPanel();
        input = new TextBox { Height = 36, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 16, 0), BorderBrush = B("#BAC9E2"), Text = editing?.Host ?? "", ToolTip = "粘贴网址或输入域名，如 lib.example.edu.cn" };
        input.KeyDown += (_, k) => { if (k.Key == System.Windows.Input.Key.Enter) SaveSite(); };
        subs = new CheckBox { IsChecked = editing?.Subs ?? true, Content = "包含子域名", VerticalAlignment = VerticalAlignment.Center };
        var controls = Row();
        controls.Children.Add(Btn(editing == null ? "＋ 添加" : "保存", SaveSite, true));
        if (editing != null)
            controls.Children.Add(Btn("取消", () => { editing = null; Draw(); }));
        pane.Children.Add(Line(66, (input, -1), (subs, 120), (controls, editing == null ? 92 : 146)));
        var hint = Txt("可输入域名或粘贴完整网址。修改规则会断开受影响的浏览器连接，可能中断该站点的下载。", 12, Grey);
        hint.Margin = new Thickness(18, 0, 18, 16);
        pane.Children.Add(hint);
        Body.Children.Add(Card(pane));
        var title = Txt($"已保存  ·  {P.Domains.Count} 个域名", 14, Ink, true);
        title.Margin = new Thickness(2, 7, 0, 12);
        Body.Children.Add(title);
        var panel = new StackPanel();
        if (P.Domains.Count == 0)
        {
            var prompt = Txt("尚未添加域名。试试输入学校网站的域名，例如 lib.example.edu.cn", 13, Grey);
            prompt.HorizontalAlignment = HorizontalAlignment.Center;
            prompt.Margin = new Thickness(0, 42, 0, 42);
            panel.Children.Add(prompt);
        }
        foreach (var d in P.Domains)
        {
            var edit = Btn("编辑", () => { editing = d; Draw(); Scroll.ScrollToTop(); input?.Focus(); input?.SelectAll(); });
            var del = Btn("移除", async () => { await ApplyDomains(P.Domains.Where(x => x != d).ToList()); });
            del.Foreground = B(Red);
            del.Margin = new Thickness(8, 0, 0, 0);
            var buttons = Row();
            buttons.Children.Add(edit);
            buttons.Children.Add(del);
            if (panel.Children.Count > 0)
                panel.Children.Add(Sep());
            panel.Children.Add(Line(57, (Txt(d.Host, 14, Ink, true), -1), (Txt(d.Subs ? "包含子域名" : "仅此域名", 12, Grey), 135), (buttons, 145)));
        }
        Body.Children.Add(Card(panel));
    }
    async void SaveSite()
    {
        if (input == null || busy)
            return;
        try
        {
            var item = Domain.Parse(input.Text, subs?.IsChecked == true);
            var list = P.Domains.ToList();
            if (list.Any(d => d.Host == item.Host && d != editing))
                throw new Exception("该域名已在名单中。");
            if (editing != null)
                list.Remove(editing);
            list.Insert(0, item);
            await ApplyDomains(list);
        }
        catch (Exception ex) { Say(ex.Message, true); input?.Focus(); }
    }
    async Task ApplyDomains(List<Domain> domains) => await Work(async () =>
    {
        E.Notice = "";
        int count = await E.UpdateSites(domains);
        return $"名单已更新，已断开 {count} 条匹配连接。刷新目标网页即可重新连接。" + E.Notice;
    });
    void Activate(bool on)
    {
        if (MessageBox.Show(this, on ? "将备份订阅扩展并加载分流规则。首次加载可能短暂影响网络，继续吗？" : "将撤下 MyVPN 分流规则并还原接入前的扩展。保留你的名单和偏好，继续吗？", "MyVPN", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            _ = Work(async () => { await E.Activate(on); page = on ? "应用分流" : "设置"; return on ? "分流已启用。" : "已恢复原配置。"; });
    }
    void SettingsPage()
    {
        Header("设置", "规则由本机 Clash Verge 执行。MyVPN 完全退出后，已加载的分流规则仍然生效。");
        var pane = new StackPanel();
        void Item(string name, string description, Button? b = null)
        {
            if (pane.Children.Count > 0)
                pane.Children.Add(Sep());
            pane.Children.Add(Line(59, (Txt(name, 14, Ink, true), 142), (Txt(description, 12, Grey), -1), (b ?? new Button { Visibility = Visibility.Hidden }, 137)));
        }
        Item("分流规则", P.Enabled ? "当前订阅已接入 MyVPN，切换订阅后需重新核对。" : "当前已停用，保留名单和应用设置。", Btn(P.Enabled ? "重新接入" : "启用分流", () => Activate(true), true));
        bool auto = AutoStart.Enabled;
        Item("开机自启", auto ? "已开启。登录 Windows 后自动运行，静默收至托盘。" : "已关闭。下次登录 Windows 时不会启动 MyVPN。", Btn(auto ? "关闭自启" : "开启自启", () =>
        {
            try
            {
                AutoStart.Set(!auto);
                Draw();
                Say(auto ? "已关闭登录自启。" : "已开启登录自启。");
            }
            catch (Exception ex) { Say(ex.Message, true); }
        }));
        Item("系统托盘", "关闭窗口后继续运行。右击托盘图标可添加域名或切换节点。", Btn("托盘菜单", () => tray.ContextMenuStrip?.Show(WF.Cursor.Position)));
        Item("节点异常", "固定节点每两分钟进行连通性探测，连续失败两次后提醒，不自动切换。");
        Item("本地数据", "仅在本机保存名单、节点选择和扩展备份。", Btn("打开目录", () => { Directory.CreateDirectory(Disk.Data); Process.Start(new ProcessStartInfo("explorer.exe", "\"" + Disk.Data + "\"") { UseShellExecute = true }); }));
        Item("完全退出", "停止托盘和异常提醒，保持已加载的 Clash 分流规则。", Btn("完全退出", () => { if (!busy) { quitting = true; Close(); } }));
        if (P.Enabled)
            Item("恢复原配置", "移除 MyVPN 规则，保留当前订阅、其他自定义规则和本地偏好。", Btn("恢复原配置", () => Activate(false)));
        Body.Children.Add(Card(pane));
        Body.Children.Add(Txt("MyVPN   1.2   ·   Windows x64     /     Clash Verge Rev", 12, Grey));
    }
}
