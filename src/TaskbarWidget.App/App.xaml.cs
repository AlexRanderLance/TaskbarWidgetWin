//------------------------------------------------------------------------------
// 文件名   : App.xaml.cs
// 所属项目 : TaskbarWidget.App
// 功能说明 : 应用入口。负责单实例检查，以及托盘图标、面板窗口、悬浮轮播条、
//             进程间通信和内置网页服务器的创建与销毁。
// 备注     : 托盘图标和悬浮轮播条的右键菜单是同一个自绘菜单窗口（StripMenuWindow，菜单项样式见 App.xaml），
//             每次弹出时重新创建，勾选状态取当前设置；菜单卡片贴着鼠标右键点击的位置摆放，可以盖住任务栏。
//             菜单项「轮播切换间隔」点击后弹出的输入卡片也用这个窗口显示。
// 创建日期 : 2026-12-02
// 修改日期 : 2026-12-10
//------------------------------------------------------------------------------

using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using TaskbarWidget.App.Data;

namespace TaskbarWidget.App
{
    /// <summary>
    /// 应用入口：管理托盘图标、面板窗口、悬浮轮播条，以及进程间通信和内置网页服务器的生命周期。
    /// </summary>
    public partial class App : Application
    {
        // 悬浮轮播条的风格模式：托盘菜单和悬浮条右键菜单共用
        private const int StripThemeLight = 0;
        private const int StripThemeDark = 1;
        private const int StripThemeSun = 2;

        private Mutex _mutex;
        private WidgetController _controller;
        private PanelWindow _panel;
        private IpcServer _ipc;
        private LocalWebServer _webServer;
        private FloatingStripWindow _strip;
        private Forms.NotifyIcon _tray;
        private System.Drawing.Icon _trayIcon;

        // 定时检查悬浮轮播条是否进入 / 离开自动置顶时段（每天 09:00–16:00）
        private DispatcherTimer _stripTopmostTimer;
        // 上次应用自动置顶时段时是否处于置顶时段；null 表示还没有应用过
        private bool? _topmostWindowActive;

        // 当前打开的右键菜单；同一时间最多只有一个
        private StripMenuWindow _stripMenu;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            DispatcherUnhandledException += (_, args) =>
            {
                AppPaths.Log("unhandled: " + args.Exception);
                args.Handled = true;
            };

            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
                AppPaths.Log("domain unhandled: " + args.ExceptionObject);
            AppDomain.CurrentDomain.ProcessExit += (_, __) =>
                AppPaths.Log("process exit");

            _mutex = new Mutex(true, "TaskbarWidget.App.SingleInstance", out var created);
            if (!created)
            {
                IpcClient.Send("toggle");
                Shutdown();
                return;
            }

            AppPaths.Log("app start");
            // 开机自动启动已开启时，让启动项指向当前运行的 exe（exe 换了位置也能跟着更新）
            StartupRegistration.SyncToRunningProcess();
            EmbeddedAssets.EnsureExtracted();
            CoreWebView2Environment.SetLoaderDllFolderPath(EmbeddedAssets.LoaderDirectory);

            _controller = new WidgetController();
            _panel = new PanelWindow(_controller);
            _panel.OpenWebRequested += OpenWebView;
            _controller.Message += _panel.Send;
            _controller.Start();

            _ipc = new IpcServer(Dispatcher, HandleCommand);
            _ipc.Start();

            _webServer = new LocalWebServer(_controller);
            _webServer.Start();
            AppPaths.Log("web view: " + _webServer.Url);

            try
            {
                var exe = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
                if (!string.IsNullOrEmpty(exe))
                {
                    _trayIcon = System.Drawing.Icon.ExtractAssociatedIcon(exe);
                }
            }
            catch
            {
                // use the default icon below
            }

            _tray = new Forms.NotifyIcon
            {
                Icon = _trayIcon ?? System.Drawing.SystemIcons.Application,
                Text = "TaskbarWidget 天气 / 自选股 / 剪贴板",
                Visible = true
            };
            _tray.MouseClick += (_, args) =>
            {
                if (args.Button == Forms.MouseButtons.Left)
                {
                    Dispatcher.BeginInvoke(new Action(() => _panel.ShowPanel()));
                }
            };
            // 托盘图标右键弹出与悬浮条相同的自绘菜单。在 MouseUp 里打开：此时鼠标键已经松开，
            // 菜单打开后不会被同一次点击关掉
            _tray.MouseUp += (_, args) =>
            {
                if (args.Button == Forms.MouseButtons.Right)
                {
                    ShowTrayMenu();
                }
            };

            // 按当前时间应用自动置顶时段，再决定悬浮条的初始置顶状态
            ApplyStripTopmostSchedule(true);
            _stripTopmostTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            _stripTopmostTimer.Tick += (_, __) => ApplyStripTopmostSchedule(false);
            _stripTopmostTimer.Start();

            if (StripSettingsStore.Load().Enabled)
            {
                ShowStrip();
            }

            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => _ = _panel.PrewarmAsync()));

            if (e.Args.Any(a => a.Equals("--panel", StringComparison.OrdinalIgnoreCase)))
            {
                Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => _panel.ShowPanel()));
            }
        }

        /// <summary>
        /// 切换悬浮轮播条的显示 / 隐藏。
        /// </summary>
        private void ToggleStrip()
        {
            if (_strip != null && _strip.IsVisible)
            {
                HideStrip();
            }
            else
            {
                ShowStrip();
            }
        }

        private void ShowStrip()
        {
            var settings = StripSettingsStore.Load();
            if (_strip == null)
            {
                _strip = new FloatingStripWindow(_controller, () => _panel.ShowPanel(), ShowStripMenu);
            }

            _strip.Topmost = settings.Topmost;
            _strip.Show();
            _strip.EnsureOnScreen();
            _strip.RefreshNow();

            settings.Enabled = true;
            StripSettingsStore.Save(settings);
        }

        /// <summary>
        /// 在鼠标位置弹出悬浮轮播条的右键菜单（面板风格的自绘菜单）。
        /// </summary>
        private void ShowStripMenu()
        {
            if (_strip == null)
            {
                return;
            }

            OpenStripMenu();
        }

        /// <summary>
        /// 在鼠标位置弹出托盘图标的右键菜单（面板风格的自绘菜单），菜单项与悬浮轮播条的右键菜单完全相同。
        /// </summary>
        private void ShowTrayMenu()
        {
            OpenStripMenu();
        }

        /// <summary>
        /// 在当前鼠标位置打开右键菜单（托盘图标和悬浮轮播条共用）：菜单卡片贴着鼠标右键点击的位置，
        /// 放不下时翻到鼠标的另一侧；右键点击托盘图标时，菜单盖在任务栏上弹出。
        /// </summary>
        private void OpenStripMenu()
        {
            // 上一次弹出的菜单还没有关闭时先关掉，保证同一时间只有一个菜单
            _stripMenu?.Dismiss();

            var menu = new StripMenuWindow();
            menu.Closed += (_, __) =>
            {
                // 关闭的是当前记录的菜单时才清空；输入卡片弹出后会顶替它成为当前菜单
                if (ReferenceEquals(_stripMenu, menu))
                {
                    _stripMenu = null;
                }
            };
            _stripMenu = menu;
            menu.Open(
                StripMenuWindow.CreateCard(CreateStripThemeRow(), CreateStripMenu()),
                Forms.Control.MousePosition);
        }

        /// <summary>
        /// 点击菜单项后关闭菜单，把前台还给之前的窗口，然后由调用方执行菜单项对应的动作。
        /// </summary>
        private void CloseStripMenu()
        {
            _stripMenu?.CloseByUser();
        }

        /// <summary>
        /// 创建托盘图标和悬浮轮播条共用的右键菜单项；每次弹出都重新创建，勾选状态取当前设置。
        /// </summary>
        /// <returns>竖排的菜单项列表。</returns>
        private Menu CreateStripMenu()
        {
            var settings = StripSettingsStore.Load();
            var menu = new Menu
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = 12.5,
                Foreground = new SolidColorBrush(Color.FromRgb(0x18, 0x20, 0x2C)),
                UseLayoutRounding = true,
                ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(StackPanel)))
            };

            menu.Items.Add(CreateStripMenuItem("打开面板", false, false, (_, __) => _panel.ShowPanel()));
            menu.Items.Add(CreateStripMenuItem("显示悬浮轮播条", true, _strip != null && _strip.IsVisible, (_, __) => ToggleStrip()));
            menu.Items.Add(CreateStripMenuItem("悬浮轮播条置顶", true, settings.Topmost, (_, __) => ToggleStripTopmost()));
            menu.Items.Add(CreateStripMenuItem("自动置顶（09:00–16:00）", true, settings.AutoTopmost, (_, __) => ToggleAutoTopmost()));
            menu.Items.Add(CreateRotateIntervalRow(settings));
            menu.Items.Add(CreateSparkIntervalRow(settings));
            menu.Items.Add(CreateStripMenuItem("开机自动启动", true, StartupRegistration.IsEnabled, (_, __) => ToggleStartup()));
            menu.Items.Add(CreateStripSeparator());
            menu.Items.Add(CreateStripMenuItem("下载 WebView2 运行库", false, false, (_, __) => WebViewRuntime.OpenDownloadPage()));
            menu.Items.Add(CreateStripMenuItem("清除所有股票数据", false, false, (_, __) => ConfirmClearStocks()));
            menu.Items.Add(CreateStripSeparator());
            menu.Items.Add(CreateStripMenuItem("退出", false, false, (_, __) => ExitApp()));
            return menu;
        }

        /// <summary>
        /// 创建右键菜单的分隔线，样式取 App.xaml 中以 MenuItem.SeparatorStyleKey 为键的样式。
        /// </summary>
        private Separator CreateStripSeparator()
        {
            return new Separator { Style = (Style)FindResource(MenuItem.SeparatorStyleKey) };
        }

        /// <summary>
        /// 创建右键菜单的一个菜单项。
        /// </summary>
        /// <param name="header">菜单项文字。</param>
        /// <param name="isCheckable">是否为勾选项。</param>
        /// <param name="isChecked">勾选项的初始勾选状态。</param>
        /// <param name="onClick">点击菜单项时执行的处理方法。</param>
        private MenuItem CreateStripMenuItem(string header, bool isCheckable, bool isChecked, RoutedEventHandler onClick)
        {
            var item = new MenuItem
            {
                Header = header,
                IsCheckable = isCheckable,
                IsChecked = isChecked
            };
            // 点击菜单项：先关闭菜单，再执行菜单项的动作
            item.Click += (sender, args) =>
            {
                CloseStripMenu();
                onClick(sender, args);
            };

            return item;
        }

        /// <summary>
        /// 创建风格切换行：左侧文字「风格切换」，右侧三个选项 浅色 / 深色 / 自动。
        /// 点击选项立即切换悬浮轮播条的风格，菜单保持打开。
        /// </summary>
        /// <returns>风格切换行。</returns>
        private FrameworkElement CreateStripThemeRow()
        {
            var mode = GetStripThemeMode(StripSettingsStore.Load());
            var options = new StackPanel { Orientation = Orientation.Horizontal };
            options.Children.Add(CreateStripThemeOption("浅色", StripThemeLight, mode));
            options.Children.Add(CreateStripThemeOption("深色", StripThemeDark, mode));
            options.Children.Add(CreateStripThemeOption("自动", StripThemeSun, mode));

            // 与菜单项相同的行高和列宽：左侧 28 为勾选标记列，文字与各菜单项的文字左对齐
            var label = new TextBlock { Text = "风格切换", VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(label, 1);
            Grid.SetColumn(options, 2);

            var row = new Grid { Height = 32, Margin = new Thickness(4, 0, 4, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(label);
            row.Children.Add(options);
            return row;
        }

        /// <summary>
        /// 创建风格切换的一个选项（显示为胶囊，选中的选项高亮）。
        /// </summary>
        /// <param name="text">选项文字。</param>
        /// <param name="mode">选项对应的风格模式。</param>
        /// <param name="current">当前的风格模式，用来决定选中项。</param>
        /// <returns>选项。</returns>
        private RadioButton CreateStripThemeOption(string text, int mode, int current)
        {
            var option = new RadioButton
            {
                Style = (Style)FindResource("StripThemeOption"),
                Content = text,
                GroupName = "StripTheme",
                IsChecked = mode == current,
                ToolTip = mode == StripThemeSun ? "日出后浅色，日落后深色" : null
            };
            option.Click += (_, __) => SetStripTheme(mode);
            return option;
        }

        private void HideStrip()
        {
            _strip?.Hide();

            var settings = StripSettingsStore.Load();
            settings.Enabled = false;
            StripSettingsStore.Save(settings);
        }

        /// <summary>
        /// 设置悬浮轮播条的风格并立即生效，同时保存设置。
        /// 托盘图标和悬浮轮播条的右键菜单风格项都调用这个方法。
        /// </summary>
        /// <param name="mode">风格模式：StripThemeLight（浅色）、StripThemeDark（深色）或 StripThemeSun（跟随日出日落）。</param>
        private void SetStripTheme(int mode)
        {
            var settings = StripSettingsStore.Load();
            settings.FollowSun = mode == StripThemeSun;
            if (mode != StripThemeSun)
            {
                settings.Dark = mode == StripThemeDark;
            }

            StripSettingsStore.Save(settings);
            _strip?.ApplyTheme(settings);
        }

        /// <summary>
        /// 把悬浮轮播条设置换算成风格模式。
        /// </summary>
        /// <param name="settings">悬浮轮播条设置。</param>
        /// <returns>StripThemeLight、StripThemeDark 或 StripThemeSun。</returns>
        private static int GetStripThemeMode(StripSettings settings)
        {
            if (settings.FollowSun)
            {
                return StripThemeSun;
            }

            return settings.Dark ? StripThemeDark : StripThemeLight;
        }

        /// <summary>
        /// 创建「轮播切换/行情刷新间隔」调整行：左侧文字，右侧当前值与上下调整按钮。
        /// 点击按钮立即保存并生效，菜单保持打开。
        /// </summary>
        /// <param name="settings">悬浮轮播条设置，使用其中的轮播切换间隔（RotateSeconds）。</param>
        /// <returns>菜单中的一行。</returns>
        private FrameworkElement CreateRotateIntervalRow(StripSettings settings)
        {
            return CreateIntervalRow(
                "轮播/行情刷新",
                StripSettings.NormalizeRotateSeconds(settings.RotateSeconds),
                StripSettings.MinRotateSeconds,
                StripSettings.MaxRotateSeconds,
                1,
                SetRotateInterval);
        }

        /// <summary>
        /// 创建「迷你 K 线刷新间隔」调整行：左侧文字，右侧当前值与上下调整按钮。
        /// 点击按钮立即保存并生效，菜单保持打开。
        /// </summary>
        /// <param name="settings">悬浮轮播条设置，使用其中的迷你走势刷新间隔（SparkSeconds）。</param>
        /// <returns>菜单中的一行。</returns>
        private FrameworkElement CreateSparkIntervalRow(StripSettings settings)
        {
            return CreateIntervalRow(
                "迷你K线刷新",
                StripSettings.NormalizeSparkSeconds(settings.SparkSeconds),
                StripSettings.MinSparkSeconds,
                StripSettings.MaxSparkSeconds,
                10,
                SetSparkInterval);
        }

        /// <summary>
        /// 创建一行间隔调节控件：左侧标签，右侧「上按钮、下按钮、当前值」。
        /// 点击按钮按步长增减并立即保存生效，菜单保持打开。
        /// </summary>
        /// <param name="label">左侧标签文字。</param>
        /// <param name="value">当前值（秒）。</param>
        /// <param name="min">允许的最小值（秒）。</param>
        /// <param name="max">允许的最大值（秒）。</param>
        /// <param name="step">每次点击调整的步长（秒）。</param>
        /// <param name="onChanged">数值变化后的处理（保存并应用）。</param>
        /// <returns>菜单中的一行。</returns>
        private FrameworkElement CreateIntervalRow(
            string label,
            int value,
            int min,
            int max,
            int step,
            Action<int> onChanged)
        {
            var current = value;
            var valueText = new TextBlock
            {
                Text = current + " 秒",
                MinWidth = 44,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Right
            };

            var up = CreateIntervalButton("▲");
            var down = CreateIntervalButton("▼");

            up.Click += (_, __) =>
            {
                var next = Math.Min(max, current + step);
                if (next == current)
                {
                    return;
                }

                current = next;
                valueText.Text = current + " 秒";
                onChanged(current);
            };

            down.Click += (_, __) =>
            {
                var next = Math.Max(min, current - step);
                if (next == current)
                {
                    return;
                }

                current = next;
                valueText.Text = current + " 秒";
                onChanged(current);
            };

            var controls = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            controls.Children.Add(up);
            controls.Children.Add(down);
            controls.Children.Add(valueText);

            // 这一行会被菜单自动包进带勾选列的容器，内部不再保留勾选列，
            // 否则文字会比普通菜单项额外缩进一列
            var labelText = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(labelText, 0);
            Grid.SetColumn(controls, 1);

            var row = new Grid { Height = 32 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(labelText);
            row.Children.Add(controls);
            return row;
        }

        /// <summary>
        /// 创建间隔调节用的上/下小按钮，样式与菜单风格保持一致。
        /// </summary>
        /// <param name="glyph">按钮文字（▲ 或 ▼）。</param>
        /// <returns>菜单中的按钮。</returns>
        private Button CreateIntervalButton(string glyph)
        {
            return new Button
            {
                Content = glyph,
                Width = 22,
                Height = 22,
                Margin = new Thickness(2, 0, 0, 0),
                Padding = new Thickness(0),
                FontSize = 9,
                Foreground = new SolidColorBrush(Color.FromRgb(0x51, 0x5B, 0x6B)),
                Background = new SolidColorBrush(Color.FromRgb(0xF0, 0xF2, 0xF6)),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
        }

        /// <summary>
        /// 保存轮播切换间隔并立即应用到悬浮轮播条与行情刷新定时器；
        /// 悬浮轮播条当前隐藏时，下次显示起按新的间隔轮播。
        /// </summary>
        /// <param name="seconds">新的切换间隔（秒）。</param>
        private void SetRotateInterval(int seconds)
        {
            var settings = StripSettingsStore.Load();
            settings.RotateSeconds = StripSettings.NormalizeRotateSeconds(seconds);
            StripSettingsStore.Save(settings);
            _strip?.ApplyRotateInterval(settings.RotateSeconds);
            _controller?.ApplyRefreshIntervals();
        }

        /// <summary>
        /// 保存迷你走势刷新间隔并立即应用；定时器从现在起按新的间隔计时。
        /// </summary>
        /// <param name="seconds">新的刷新间隔（秒）。</param>
        private void SetSparkInterval(int seconds)
        {
            var settings = StripSettingsStore.Load();
            settings.SparkSeconds = StripSettings.NormalizeSparkSeconds(seconds);
            StripSettingsStore.Save(settings);
            _controller?.ApplyRefreshIntervals();
        }

        /// <summary>
        /// 切换悬浮轮播条的置顶状态并保存设置。
        /// </summary>
        private void ToggleStripTopmost()
        {
            var settings = StripSettingsStore.Load();
            settings.Topmost = !settings.Topmost;
            StripSettingsStore.Save(settings);
            if (_strip != null)
            {
                _strip.Topmost = settings.Topmost;
            }
        }

        /// <summary>
        /// 切换「自动置顶（09:00–16:00）」：开启后立即按当前时段应用一次，
        /// 关闭后恢复为手动控制置顶状态。
        /// </summary>
        private void ToggleAutoTopmost()
        {
            var settings = StripSettingsStore.Load();
            settings.AutoTopmost = !settings.AutoTopmost;
            StripSettingsStore.Save(settings);
            if (settings.AutoTopmost)
            {
                ApplyStripTopmostSchedule(true);
            }
            else
            {
                _topmostWindowActive = null;
            }
        }

        /// <summary>
        /// 按每天 09:00–16:00 的时段自动切换悬浮轮播条的置顶状态并保存设置：
        /// 09:00 进入置顶时段、16:00 离开置顶时段时各应用一次。
        /// 时段内手动修改的置顶状态不会被反复覆盖，下一次时段切换时再按规则生效。
        /// </summary>
        /// <param name="force">true 表示立即按当前时段应用一次（启动、重新开启自动置顶时使用）；
        /// false 表示只在时段切换时应用。</param>
        private void ApplyStripTopmostSchedule(bool force)
        {
            var settings = StripSettingsStore.Load();
            if (!settings.AutoTopmost)
            {
                _topmostWindowActive = null;
                return;
            }

            var active = StripTopmostSchedule.IsActive(DateTime.Now);
            if (!force && _topmostWindowActive == active)
            {
                return;
            }

            _topmostWindowActive = active;
            if (settings.Topmost == active)
            {
                return;
            }

            settings.Topmost = active;
            StripSettingsStore.Save(settings);
            if (_strip != null)
            {
                _strip.Topmost = active;
                _strip.EnsureTopmostState();
            }

            AppPaths.Log("strip topmost schedule: " + (active ? "on" : "off"));
        }

        /// <summary>
        /// 切换开机自动启动。
        /// </summary>
        /// <returns>切换后开机自动启动是否已启用。</returns>
        private static bool ToggleStartup()
        {
            StartupRegistration.SetEnabled(!StartupRegistration.IsEnabled);
            return StartupRegistration.IsEnabled;
        }

        /// <summary>
        /// 弹窗确认后清除所有股票数据。
        /// </summary>
        private void ConfirmClearStocks()
        {
            if (MessageBox.Show(
                    "将删除所有自选股及其行情、走势和 K 线缓存，是否继续？",
                    "TaskbarWidget",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning) == MessageBoxResult.Yes)
            {
                _controller.ClearAllStocks();
            }
        }

        private void OpenWebView()
        {
            try
            {
                if (_webServer != null)
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_webServer.Url)
                    {
                        UseShellExecute = true
                    });
                }
            }
            catch (Exception ex)
            {
                AppPaths.Log("open web view: " + ex.Message);
            }
        }

        private void HandleCommand(string command)
        {
            switch (command)
            {
                case "toggle":
                    _panel.Toggle();
                    break;
                case "show":
                    _panel.ShowPanel();
                    break;
                case "hide":
                    _panel.HidePanel();
                    break;
                case "quit":
                    ExitApp();
                    break;
            }
        }

        private void ExitApp()
        {
            try
            {
                _stripTopmostTimer?.Stop();

                if (_tray != null)
                {
                    _tray.Visible = false;
                    _tray.Dispose();
                    _tray = null;
                }

                if (_trayIcon != null)
                {
                    _trayIcon.Dispose();
                    _trayIcon = null;
                }

                _ipc?.Dispose();
                _webServer?.Dispose();
                _strip?.Close();
                _strip = null;
                _panel?.PrepareShutdown();
                _controller?.Dispose();

                if (_mutex != null)
                {
                    try
                    {
                        _mutex.ReleaseMutex();
                    }
                    catch
                    {
                        // ignored
                    }

                    _mutex.Dispose();
                    _mutex = null;
                }
            }
            finally
            {
                Shutdown();
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            AppPaths.Log("app exit");
            base.OnExit(e);
        }
    }
}
