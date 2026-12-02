using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using TaskbarWidget.App.Data;

namespace TaskbarWidget.App
{
    public partial class App : Application
    {
        private Mutex _mutex;
        private WidgetController _controller;
        private PanelWindow _panel;
        private IpcServer _ipc;
        private LocalWebServer _webServer;
        private FloatingStripWindow _strip;
        private Forms.ToolStripMenuItem _stripItem;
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

            if (HandleRegistrationCommand(e.Args))
            {
                Shutdown();
                return;
            }

            _mutex = new Mutex(true, "TaskbarWidget.App.SingleInstance", out var created);
            if (!created)
            {
                IpcClient.Send("toggle");
                Shutdown();
                return;
            }

            AppPaths.Log("app start");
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
                Text = "TaskbarWidget 天气 / 自选股",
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

            RegisterDeskbandAtStartup();
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => _ = _panel.PrewarmAsync()));

            if (e.Args.Any(a => a.Equals("--panel", StringComparison.OrdinalIgnoreCase)))
            {
                Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => _panel.ShowPanel()));
            }
        }

        private void RegisterDeskbandAtStartup()
        {
            var result = DeskbandRegistration.Register();
            AppPaths.Log(result.Replace(Environment.NewLine, " | "));

            if (!result.StartsWith("任务栏栏已注册", StringComparison.Ordinal))
            {
                return;
            }

            var shown = DeskbandRegistration.ShowOnTaskbar();
            AppPaths.Log("show deskband: " + shown);

            if (!shown.StartsWith("已请求", StringComparison.Ordinal) &&
                !shown.StartsWith("当前系统不支持", StringComparison.Ordinal))
            {
                ShowToolbarHintOnce();
            }
        }

        private void ShowToolbarHintOnce()
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\TaskbarWidget"))
                {
                    if (key.GetValue("ToolbarHintShown") != null)
                    {
                        return;
                    }

                    key.SetValue("ToolbarHintShown", 1, Microsoft.Win32.RegistryValueKind.DWord);
                }
            }
            catch
            {
                return;
            }

            _tray?.ShowBalloonTip(
                6000,
                "TaskbarWidget",
                "任务栏栏已注册。若任务栏没有显示，请右键任务栏 → 工具栏 → 勾选 TaskbarWidget。",
                Forms.ToolTipIcon.Info);
        }

        private bool HandleRegistrationCommand(string[] args)
        {
            bool Has(string name) => args.Any(arg => arg.Equals(name, StringComparison.OrdinalIgnoreCase));

            if (Has("--register") || Has("/register"))
            {
                EmbeddedAssets.EnsureExtracted();
                var message = DeskbandRegistration.Register() +
                              Environment.NewLine + Environment.NewLine +
                              DeskbandRegistration.ShowOnTaskbar();
                if (Has("--restart-explorer"))
                {
                    message += Environment.NewLine + Environment.NewLine + DeskbandRegistration.RestartExplorer();
                }

                MessageBox.Show(message, "TaskbarWidget");
                return true;
            }

            if (Has("--unregister") || Has("/unregister"))
            {
                var message = DeskbandRegistration.Unregister();
                if (Has("--restart-explorer"))
                {
                    message += Environment.NewLine + Environment.NewLine + DeskbandRegistration.RestartExplorer();
                }

                MessageBox.Show(message, "TaskbarWidget");
                return true;
            }

            if (Has("--restart-explorer"))
            {
                MessageBox.Show(DeskbandRegistration.RestartExplorer(), "TaskbarWidget");
                return true;
            }

            return false;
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

            var startupItem = new Forms.ToolStripMenuItem("开机自动启动")
            {
                Checked = StartupRegistration.IsEnabled
            };
            startupItem.Click += (_, __) =>
            {
                StartupRegistration.SetEnabled(!startupItem.Checked);
                startupItem.Checked = StartupRegistration.IsEnabled;
            };
            menu.Items.Add(startupItem);

            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("下载 WebView2 运行库", null, (_, __) => WebViewRuntime.OpenDownloadPage());
            menu.Items.Add("注册/修复任务栏栏", null, (_, __) =>
            {
                EmbeddedAssets.EnsureExtracted();
                MessageBox.Show(
                    DeskbandRegistration.Register() + Environment.NewLine + Environment.NewLine +
                    DeskbandRegistration.ShowOnTaskbar(),
                    "TaskbarWidget");
            });
            menu.Items.Add("卸载任务栏栏", null, (_, __) =>
                MessageBox.Show(DeskbandRegistration.Unregister(), "TaskbarWidget"));
            menu.Items.Add("重启资源管理器", null, (_, __) =>
            {
                if (MessageBox.Show(
                        "重启资源管理器会关闭当前所有资源管理器窗口，是否继续？",
                        "TaskbarWidget",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question) != MessageBoxResult.Yes)
                {
                    return;
                }

                MessageBox.Show(DeskbandRegistration.RestartExplorer(), "TaskbarWidget");
            });
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("清除所有股票数据", null, (_, __) =>
            {
                if (MessageBox.Show(
                        "将删除所有自选股及其行情、走势和 K 线缓存，是否继续？",
                        "TaskbarWidget",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning) == MessageBoxResult.Yes)
                {
                    _controller.ClearAllStocks();
                }
            });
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
            if (_strip == null)
            {
                _strip = new FloatingStripWindow(_controller, () => _panel.ShowPanel(), ShowStripMenu);
            }

            _strip.Show();
            _strip.RefreshNow();
            if (_stripItem != null)
            {
                _stripItem.Checked = true;
            }

            var settings = StripSettingsStore.Load();
            settings.Enabled = true;
            StripSettingsStore.Save(settings);
        }

        private void ShowStripMenu()
        {
            if (_tray?.ContextMenuStrip != null)
            {
                _tray.ContextMenuStrip.Show(Forms.Cursor.Position);
            }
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
