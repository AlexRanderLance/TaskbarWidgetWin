using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TaskbarWidget.App.Data;

namespace TaskbarWidget.App
{
    public sealed class PanelWindow : Window
    {
        private const double PanelWidth = 400;
        private const double PanelHeight = 570;

        private readonly WidgetController _controller;
        private readonly WebView2 _webView;
        private readonly List<string> _pending = new List<string>();
        private readonly TaskCompletionSource<bool> _ready =
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _webReady;
        private bool _initialized;
        private bool _prewarming;
        private bool _pendingShow;
        private bool _allowClose;
        private DateTime _lastShown = DateTime.MinValue;
        private DateTime _lastAutoHide = DateTime.MinValue;

        public event Action OpenWebRequested;

        public PanelWindow(WidgetController controller)
        {
            _controller = controller;
            Title = "TaskbarWidget";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Width = PanelWidth;
            Height = PanelHeight;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Background = new SolidColorBrush(Color.FromRgb(248, 250, 253));

            _webView = new WebView2
            {
                DefaultBackgroundColor = System.Drawing.Color.FromArgb(248, 250, 253)
            };
            Content = _webView;

            Activated += (_, __) => AppPaths.Log("panel activated");
            Deactivated += OnDeactivated;
            Closing += OnClosing;
            Loaded += (_, __) =>
            {
                if (!_initialized)
                {
                    _initialized = true;
                    _ = InitializeAsync();
                }
            };
        }

        public async Task InitializeAsync()
        {
            try
            {
                AppPaths.Log("webview init: start");
                EmbeddedAssets.EnsureExtracted();
                Directory.CreateDirectory(AppPaths.WebViewDataDir);
                AppPaths.Log("webview loader: " + Path.Combine(EmbeddedAssets.LoaderDirectory, "WebView2Loader.dll"));

                var environment = await CoreWebView2Environment.CreateAsync(null, AppPaths.WebViewDataDir);
                AppPaths.Log("webview init: environment ready");
                await _webView.EnsureCoreWebView2Async(environment);
                AppPaths.Log("webview init: core ready");

                var core = _webView.CoreWebView2;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreDevToolsEnabled = true;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.AreBrowserAcceleratorKeysEnabled = false;
                core.Settings.IsZoomControlEnabled = false;
                core.WebMessageReceived += OnWebMessage;
                core.NavigationCompleted += (_, __) =>
                {
                    AppPaths.Log("webview init: navigation completed");
                    _webReady = true;
                    FlushPending();
                    _ready.TrySetResult(true);
                };

                core.SetVirtualHostNameToFolderMapping(
                    "widget.local",
                    EmbeddedAssets.UiDirectory,
                    CoreWebView2HostResourceAccessKind.Allow);

                // 剪贴板图片缩略图：前端通过 https://img.taskbarwidget.local/{file} 访问
                Directory.CreateDirectory(AppPaths.ClipboardImageDir);
                core.SetVirtualHostNameToFolderMapping(
                    "img.taskbarwidget.local",
                    AppPaths.ClipboardImageDir,
                    CoreWebView2HostResourceAccessKind.Allow);

                _webView.Source = new Uri("https://widget.local/index.html");
            }
            catch (Exception ex)
            {
                AppPaths.Log("webview init failed: " + ex);
                _ready.TrySetResult(false);
            }
        }

        public async Task PrewarmAsync()
        {
            if (_initialized || !WebViewRuntime.IsAvailable())
            {
                return;
            }

            _prewarming = true;
            var watch = Stopwatch.StartNew();
            try
            {
                ShowActivated = false;
                Opacity = 0.01;
                Left = -20000;
                Top = -20000;
                Show();

                await Task.WhenAny(_ready.Task, Task.Delay(TimeSpan.FromSeconds(15)));
                AppPaths.Log("prewarm ready: " + watch.ElapsedMilliseconds + " ms");

                // Let the compositor present the first frame while the window is parked offscreen.
                await Task.Delay(250);
            }
            catch (Exception ex)
            {
                AppPaths.Log("prewarm: " + ex.Message);
            }
            finally
            {
                Hide();
                Opacity = 1;
                ShowActivated = true;
                _prewarming = false;
            }

            if (_pendingShow)
            {
                _pendingShow = false;
                ShowPanel();
            }
        }

        public void Send(object payload)
        {
            string json;
            try
            {
                json = JsonConvert.SerializeObject(payload, JsonDefaults.Settings);
            }
            catch (Exception ex)
            {
                AppPaths.Log("serialize: " + ex.Message);
                return;
            }

            if (Dispatcher.CheckAccess())
            {
                Deliver(json);
            }
            else
            {
                Dispatcher.BeginInvoke(new Action(() => Deliver(json)));
            }
        }

        private void Deliver(string json)
        {
            if (!_webReady || _webView.CoreWebView2 == null)
            {
                _pending.Add(json);
                if (_pending.Count > 40)
                {
                    _pending.RemoveAt(0);
                }

                return;
            }

            try
            {
                _webView.CoreWebView2.PostWebMessageAsJson(json);
            }
            catch (Exception ex)
            {
                AppPaths.Log("post web message: " + ex.Message);
            }
        }

        private void FlushPending()
        {
            if (!_webReady || _webView.CoreWebView2 == null)
            {
                return;
            }

            var pending = _pending.ToArray();
            _pending.Clear();
            foreach (var json in pending)
            {
                try
                {
                    _webView.CoreWebView2.PostWebMessageAsJson(json);
                }
                catch
                {
                    // ignored
                }
            }
        }

        private void OnWebMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                var root = JObject.Parse(e.WebMessageAsJson);
                var type = root.Value<string>("type");
                if (type == "close")
                {
                    HidePanel();
                    return;
                }

                if (type == "openWeb")
                {
                    OpenWebRequested?.Invoke();
                    return;
                }

                _controller.HandleUiMessage(root);
            }
            catch (Exception ex)
            {
                AppPaths.Log("web message: " + ex.Message);
            }
        }

        public void ShowPanel()
        {
            if (_prewarming)
            {
                _pendingShow = true;
                return;
            }

            if (!WebViewRuntime.EnsureAvailable())
            {
                return;
            }

            Topmost = true;
            ShowActivated = true;

            if (!IsVisible)
            {
                PositionWindow();
                var watch = Stopwatch.StartNew();
                Show();
                AppPaths.Log("panel show: " + watch.ElapsedMilliseconds + " ms");

                if (_webReady)
                {
                    EventHandler onRendering = null;
                    onRendering = (_, __) =>
                    {
                        CompositionTarget.Rendering -= onRendering;
                        AppPaths.Log("panel first frame: " + watch.ElapsedMilliseconds + " ms");
                    };
                    CompositionTarget.Rendering += onRendering;
                }

                _lastShown = DateTime.UtcNow;
                _controller.OnPanelOpened();
            }

            // A tray click is delivered through the shell, so Windows may show the
            // window without giving it foreground activation. Without activation the
            // Deactivated event never fires and the panel would not auto-hide.
            ForceForeground();
            _webView.Focus();
        }

        private void ForceForeground()
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero)
            {
                return;
            }

            if (GetForegroundWindow() == handle)
            {
                return;
            }

            var foreground = GetForegroundWindow();
            var foregroundThread = foreground == IntPtr.Zero
                ? 0
                : GetWindowThreadProcessId(foreground, IntPtr.Zero);
            var currentThread = GetCurrentThreadId();
            var attached = foregroundThread != 0 &&
                           foregroundThread != currentThread &&
                           AttachThreadInput(foregroundThread, currentThread, true);
            try
            {
                SetForegroundWindow(handle);
                Activate();
            }
            finally
            {
                if (attached)
                {
                    AttachThreadInput(foregroundThread, currentThread, false);
                }
            }
        }

        public void HidePanel()
        {
            if (!IsVisible)
            {
                return;
            }

            Hide();
            _controller.OnPanelClosed();
        }

        public void Toggle()
        {
            var autoHideRecently = (DateTime.UtcNow - _lastAutoHide).TotalMilliseconds < 600;
            if (IsVisible)
            {
                HidePanel();
            }
            else if (!autoHideRecently)
            {
                ShowPanel();
            }
        }

        public void PrepareShutdown()
        {
            _allowClose = true;
            try
            {
                Close();
            }
            catch
            {
                // ignored
            }
        }

        private void OnDeactivated(object sender, EventArgs e)
        {
            if (_prewarming || !IsVisible)
            {
                return;
            }

            if ((DateTime.UtcNow - _lastShown).TotalMilliseconds < 350)
            {
                return;
            }

            AppPaths.Log("panel deactivated: hide");
            HidePanel();
            _lastAutoHide = DateTime.UtcNow;
        }

        private void OnClosing(object sender, CancelEventArgs e)
        {
            if (_allowClose)
            {
                return;
            }

            e.Cancel = true;
            HidePanel();
        }

        private void PositionWindow()
        {
            var area = SystemParameters.WorkArea;
            Left = Math.Max(area.Left + 12, area.Right - Width - 12);
            Top = Math.Max(area.Top + 12, area.Bottom - Height - 12);
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);

            var handle = new WindowInteropHelper(this).Handle;
            var exStyle = GetWindowLongPtr(handle, -20);
            SetWindowLongPtr(handle, -20, (IntPtr)((long)exStyle | 0x00000080));

            var corner = 2;
            DwmSetWindowAttribute(handle, 33, ref corner, sizeof(int));
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr processId);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
        private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    }
}
