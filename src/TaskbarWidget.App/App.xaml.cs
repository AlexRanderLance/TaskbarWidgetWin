//------------------------------------------------------------------------------
// 文件名   : App.xaml.cs
// 所属项目 : TaskbarWidget.App
// 功能说明 : 应用入口。负责单实例检查，以及托盘图标、面板窗口、悬浮轮播条、
//             进程间通信和内置网页服务器的创建与销毁。
// 备注     : 托盘图标右键菜单是 WinForms 菜单；悬浮轮播条右键菜单是 WPF 自绘菜单
//             （样式见 App.xaml），两者的菜单项共用同一组处理方法。
// 创建日期 : 2026-12-02
// 修改日期 : 2026-12-07
//------------------------------------------------------------------------------

using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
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
        // 悬浮条右键菜单模板四周留给阴影的宽度，需与 App.xaml 中 ContextMenu 模板的 Margin 一致
        private const double StripMenuShadowMargin = 12;

        private Mutex _mutex;
        private WidgetController _controller;
        private PanelWindow _panel;
        private IpcServer _ipc;
        private LocalWebServer _webServer;
        private FloatingStripWindow _strip;
        private Forms.ToolStripMenuItem _stripItem;
        private Forms.ToolStripMenuItem _topmostItem;
        private Forms.NotifyIcon _tray;
        private System.Drawing.Icon _trayIcon;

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
                Visible = true,
                ContextMenuStrip = BuildMenu()
            };
            _tray.MouseClick += (_, args) =>
            {
                if (args.Button == Forms.MouseButtons.Left)
                {
                    Dispatcher.BeginInvoke(new Action(() => _panel.ShowPanel()));
                }
            };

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

        private Forms.ContextMenuStrip BuildMenu()
        {
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("打开面板", null, (_, __) => _panel.ShowPanel());

            _stripItem = new Forms.ToolStripMenuItem("显示悬浮轮播条")
            {
                Checked = _strip != null && _strip.IsVisible
            };
            _stripItem.Click += (_, __) => ToggleStrip();
            menu.Items.Add(_stripItem);

            var stripSettings = StripSettingsStore.Load();
            _topmostItem = new Forms.ToolStripMenuItem("悬浮轮播条置顶")
            {
                Checked = stripSettings.Topmost
            };
            _topmostItem.Click += (_, __) => _topmostItem.Checked = ToggleStripTopmost();
            menu.Items.Add(_topmostItem);

            var startupItem = new Forms.ToolStripMenuItem("开机自动启动")
            {
                Checked = StartupRegistration.IsEnabled
            };
            startupItem.Click += (_, __) => startupItem.Checked = ToggleStartup();
            menu.Items.Add(startupItem);

            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("下载 WebView2 运行库", null, (_, __) => WebViewRuntime.OpenDownloadPage());
            menu.Items.Add("清除所有股票数据", null, (_, __) => ConfirmClearStocks());
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("退出", null, (_, __) => ExitApp());
            return menu;
        }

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
            _strip.RefreshNow();
            if (_stripItem != null)
            {
                _stripItem.Checked = true;
            }
            if (_topmostItem != null)
            {
                _topmostItem.Checked = settings.Topmost;
            }

            settings.Enabled = true;
            StripSettingsStore.Save(settings);
        }

        /// <summary>
        /// 在鼠标位置弹出悬浮轮播条的右键菜单（面板风格的自绘菜单）。
        /// 菜单项与托盘菜单一一对应，另外多出「浅色风格」「深色风格」「跟随日出日落」三个单选项；
        /// 每次弹出都重新创建，勾选状态取当前设置。
        /// </summary>
        private void ShowStripMenu()
        {
            if (_strip == null)
            {
                return;
            }

            var settings = StripSettingsStore.Load();
            var menu = new ContextMenu
            {
                PlacementTarget = _strip,
                Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint,
                // 模板四周留了阴影边距，反向偏移同样的距离，让菜单卡片左上角对齐鼠标位置
                HorizontalOffset = -StripMenuShadowMargin,
                VerticalOffset = -StripMenuShadowMargin
            };
            menu.Items.Add(CreateStripMenuItem("打开面板", false, false, (_, __) => _panel.ShowPanel()));
            menu.Items.Add(CreateStripMenuItem("显示悬浮轮播条", true, _strip.IsVisible, (_, __) => ToggleStrip()));
            menu.Items.Add(CreateStripMenuItem("悬浮轮播条置顶", true, settings.Topmost, (_, __) => ToggleStripTopmost()));
            menu.Items.Add(CreateStripMenuItem("浅色风格", true, !settings.FollowSun && !settings.Dark, (_, __) => SetStripTheme(false, false)));
            menu.Items.Add(CreateStripMenuItem("深色风格", true, !settings.FollowSun && settings.Dark, (_, __) => SetStripTheme(true, false)));
            menu.Items.Add(CreateStripMenuItem("跟随日出日落", true, settings.FollowSun, (_, __) => SetStripTheme(settings.Dark, true)));
            menu.Items.Add(CreateStripMenuItem("开机自动启动", true, StartupRegistration.IsEnabled, (_, __) => ToggleStartup()));
            menu.Items.Add(CreateStripSeparator());
            menu.Items.Add(CreateStripMenuItem("下载 WebView2 运行库", false, false, (_, __) => WebViewRuntime.OpenDownloadPage()));
            menu.Items.Add(CreateStripMenuItem("清除所有股票数据", false, false, (_, __) => ConfirmClearStocks()));
            menu.Items.Add(CreateStripSeparator());
            menu.Items.Add(CreateStripMenuItem("退出", false, false, (_, __) => ExitApp()));
            menu.IsOpen = true;
        }

        /// <summary>
        /// 创建悬浮条右键菜单的分隔线，样式取 App.xaml 中以 MenuItem.SeparatorStyleKey 为键的样式。
        /// </summary>
        private Separator CreateStripSeparator()
        {
            return new Separator { Style = (Style)FindResource(MenuItem.SeparatorStyleKey) };
        }

        /// <summary>
        /// 创建悬浮条右键菜单的一个菜单项。
        /// </summary>
        /// <param name="header">菜单项文字。</param>
        /// <param name="isCheckable">是否为勾选项。</param>
        /// <param name="isChecked">勾选项的初始勾选状态。</param>
        /// <param name="onClick">点击菜单项时执行的处理方法。</param>
        private static MenuItem CreateStripMenuItem(string header, bool isCheckable, bool isChecked, RoutedEventHandler onClick)
        {
            var item = new MenuItem
            {
                Header = header,
                IsCheckable = isCheckable,
                IsChecked = isChecked
            };
            item.Click += onClick;
            return item;
        }

        private void HideStrip()
        {
            _strip?.Hide();
            if (_stripItem != null)
            {
                _stripItem.Checked = false;
            }

            var settings = StripSettingsStore.Load();
            settings.Enabled = false;
            StripSettingsStore.Save(settings);
        }

        /// <summary>
        /// 设置悬浮轮播条的风格并立即生效，同时保存设置：手动选浅色 / 深色，或改为跟随日出日落自动切换。
        /// </summary>
        /// <param name="dark">手动选择时是否使用深色风格。</param>
        /// <param name="followSun">是否跟随日出、日落自动切换风格。</param>
        private void SetStripTheme(bool dark, bool followSun)
        {
            var settings = StripSettingsStore.Load();
            settings.Dark = dark;
            settings.FollowSun = followSun;
            StripSettingsStore.Save(settings);
            _strip?.ApplyTheme(settings);
        }

        /// <summary>
        /// 切换悬浮轮播条的置顶状态并保存设置。
        /// </summary>
        /// <returns>切换后是否置顶。</returns>
        private bool ToggleStripTopmost()
        {
            var settings = StripSettingsStore.Load();
            settings.Topmost = !settings.Topmost;
            StripSettingsStore.Save(settings);
            if (_strip != null)
            {
                _strip.Topmost = settings.Topmost;
            }

            if (_topmostItem != null)
            {
                _topmostItem.Checked = settings.Topmost;
            }

            return settings.Topmost;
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
