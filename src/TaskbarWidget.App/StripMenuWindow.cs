//------------------------------------------------------------------------------
// 文件名   : StripMenuWindow.cs
// 所属项目 : TaskbarWidget.App
// 功能说明 : 托盘图标和悬浮轮播条共用的右键菜单窗口。面板风格的自绘卡片，显示在鼠标右键点击的位置，
//             可以盖住任务栏；点击菜单以外的位置、切换到其他窗口或按 Esc 时自动关闭。
// 备注     : 不使用 WPF 的 ContextMenu：它的弹窗被限制在显示器工作区内，盖不住任务栏；
//             而且应用不在前台时收不到菜单以外的点击，菜单不会自动关闭。
//             菜单项的样式见 App.xaml；卡片四周留 12px 给阴影。
//             右键菜单项「轮播切换间隔」弹出的输入卡片也用这个窗口显示（卡片内容见 App.xaml.cs），
//             因此同样在鼠标位置弹出，点击卡片以外的位置或按 Esc 时关闭。
// 创建日期 : 2026-12-07
// 修改日期 : 2026-12-07
//------------------------------------------------------------------------------

using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace TaskbarWidget.App
{
    /// <summary>
    /// 托盘图标和悬浮轮播条共用的右键菜单窗口：面板风格的自绘卡片，显示在鼠标位置，可以盖住任务栏；
    /// 点击菜单以外的位置、切换到其他窗口或按 Esc 时自动关闭。
    /// </summary>
    internal sealed class StripMenuWindow : Window
    {
        // 菜单卡片四周留给阴影的宽度
        private const double ShadowMargin = 12;

        // 检查鼠标是否点在菜单以外的间隔（毫秒）
        private const int OutsideClickPollMilliseconds = 40;

        // 鼠标左键、右键的虚拟键代码
        private const int LeftMouseButton = 0x01;
        private const int RightMouseButton = 0x02;

        private readonly DispatcherTimer _outsideClickTimer;
        private bool _closing;
        private bool _closedByOtherWindow;
        private IntPtr _previousForeground = IntPtr.Zero;

        /// <summary>
        /// 创建菜单窗口：无边框、透明背景、始终置顶、不显示在任务栏中。
        /// </summary>
        public StripMenuWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;

            _outsideClickTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(OutsideClickPollMilliseconds)
            };
            _outsideClickTimer.Tick += OnOutsideClickCheck;
            Deactivated += OnDeactivated;
            PreviewKeyDown += OnPreviewKeyDown;
        }

        /// <summary>
        /// 创建菜单卡片：白色圆角底 + 面板同款阴影，自上而下依次为风格切换行和菜单项。
        /// </summary>
        /// <param name="header">菜单项上方的一行（风格切换）。</param>
        /// <param name="items">菜单项列表。</param>
        /// <returns>菜单卡片；四周带有阴影边距。</returns>
        public static FrameworkElement CreateCard(UIElement header, UIElement items)
        {
            var rows = new StackPanel();
            rows.Children.Add(header);
            rows.Children.Add(items);

            var card = new Border
            {
                Margin = new Thickness(ShadowMargin),
                Padding = new Thickness(4),
                CornerRadius = new CornerRadius(12),
                Background = new SolidColorBrush(Color.FromArgb(0xF9, 0xFF, 0xFF, 0xFF)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x12, 0x22, 0x16, 0x33)),
                BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect
                {
                    Color = Color.FromArgb(0xFF, 0x23, 0x37, 0x5A),
                    Direction = 270,
                    ShadowDepth = 6,
                    BlurRadius = 18,
                    Opacity = 0.16
                },
                Child = rows
            };

            return new Grid { Children = { card } };
        }

        /// <summary>
        /// 在鼠标位置显示菜单：菜单卡片（不含阴影边距）的左上角落在鼠标上，向右下展开；
        /// 右边或下边放不下时翻到鼠标的另一侧。
        /// 可摆放范围为鼠标所在显示器的整个屏幕（含任务栏），所以右键点击托盘图标时，菜单盖在任务栏上弹出。
        /// </summary>
        /// <param name="content">菜单卡片。</param>
        /// <param name="mouse">鼠标位置（设备像素）。</param>
        public void Open(UIElement content, System.Drawing.Point mouse)
        {
            Content = content;

            // 显示前先量出菜单（含阴影边距）的尺寸，用来判断往哪个方向摆得下
            content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Width = Math.Ceiling(content.DesiredSize.Width);
            Height = Math.Ceiling(content.DesiredSize.Height);

            // 进程按系统 DPI 运行，设备像素换算成设备无关单位：像素 × 96 / 系统 DPI
            var scale = 96.0 / GetDpiForSystem();
            var bounds = Forms.Screen.FromPoint(mouse).Bounds;
            var mouseX = mouse.X * scale;
            var mouseY = mouse.Y * scale;
            var left = bounds.Left * scale;
            var top = bounds.Top * scale;
            var right = bounds.Right * scale;
            var bottom = bounds.Bottom * scale;

            var x = mouseX - ShadowMargin;
            var y = mouseY - ShadowMargin;
            if (x + Width > right)
            {
                // 右边放不下：改为卡片右上角落在鼠标上
                x = mouseX + ShadowMargin - Width;
            }

            if (y + Height > bottom)
            {
                // 下边放不下：改为卡片左下角落在鼠标上
                y = mouseY + ShadowMargin - Height;
            }

            // 菜单比屏幕还大时，上面算出的位置会越出屏幕：贴回屏幕边缘
            Left = Math.Max(left, Math.Min(x, right - Width));
            Top = Math.Max(top, Math.Min(y, bottom - Height));

            // 记下打开菜单之前的活动窗口，稍后按 Esc 或点击菜单项关闭菜单时把前台还给它
            _previousForeground = GetForegroundWindow();
            Show();
            _outsideClickTimer.Start();
        }

        /// <summary>
        /// 用户按 Esc 或点击菜单项关闭菜单：把前台还给打开菜单之前的活动窗口。
        /// </summary>
        public void CloseByUser()
        {
            _closedByOtherWindow = false;
            CloseInternal();
        }

        /// <summary>
        /// 关闭菜单，并且不改变当前的前台窗口（点击了其他窗口，或者要重新弹出菜单时使用）。
        /// </summary>
        public void Dismiss()
        {
            _closedByOtherWindow = true;
            CloseInternal();
        }

        /// <summary>
        /// 关闭菜单窗口；只处理一次，避免 Deactivated 等事件在关闭过程中重复触发。
        /// </summary>
        private void CloseInternal()
        {
            if (_closing)
            {
                return;
            }

            _closing = true;
            Close();
        }

        /// <summary>
        /// 其他窗口被激活（点击了菜单以外的窗口或桌面）时关闭菜单；前台保持在那个窗口上。
        /// </summary>
        private void OnDeactivated(object sender, EventArgs e)
        {
            if (_closing)
            {
                return;
            }

            Dismiss();
        }

        /// <summary>
        /// 按 Esc 关闭菜单。
        /// </summary>
        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape)
            {
                return;
            }

            e.Handled = true;
            CloseByUser();
        }

        /// <summary>
        /// 定时检查鼠标：菜单没有取得前台时（点击其他窗口不会触发 Deactivated），
        /// 只要鼠标键在菜单卡片以外被按下就关闭菜单。
        /// </summary>
        private void OnOutsideClickCheck(object sender, EventArgs e)
        {
            if (!IsButtonPressed(LeftMouseButton) && !IsButtonPressed(RightMouseButton))
            {
                return;
            }

            var scale = GetDpiForSystem() / 96.0;
            var origin = PointToScreen(new Point(ShadowMargin, ShadowMargin));
            var cardWidth = (Width - ShadowMargin * 2) * scale;
            var cardHeight = (Height - ShadowMargin * 2) * scale;
            var cursor = Forms.Control.MousePosition;
            var insideCard = cursor.X >= origin.X && cursor.X < origin.X + cardWidth &&
                             cursor.Y >= origin.Y && cursor.Y < origin.Y + cardHeight;
            if (!insideCard)
            {
                Dismiss();
            }
        }

        /// <summary>
        /// 判断鼠标键当前是否被按下。
        /// </summary>
        /// <param name="button">鼠标键的虚拟键代码。</param>
        /// <returns>被按下时为 true。</returns>
        private static bool IsButtonPressed(int button)
        {
            return (GetAsyncKeyState(button) & 0x8000) != 0;
        }

        /// <summary>
        /// 菜单关闭后停止检查鼠标；因 Esc 或点击菜单项关闭时，把前台还给打开菜单之前的活动窗口。
        /// </summary>
        protected override void OnClosed(EventArgs e)
        {
            _outsideClickTimer.Stop();
            if (!_closedByOtherWindow && _previousForeground != IntPtr.Zero && IsWindowVisible(_previousForeground))
            {
                SetForegroundWindow(_previousForeground);
            }

            base.OnClosed(e);
        }

        // 取系统 DPI；进程按系统 DPI 运行，WPF 的设备无关单位就按它换算
        [DllImport("user32.dll")]
        private static extern uint GetDpiForSystem();

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);
    }
}
