//------------------------------------------------------------------------------
// 文件名   : FloatingStripWindow.cs
// 所属项目 : TaskbarWidget.App
// 功能说明 : 桌面悬浮行情轮播条窗口。定时轮播自选股行情，支持鼠标拖动，
//             松手后吸附任务栏 / 屏幕边缘，并记住位置。
//             拖动、吸附、位置恢复都按「轮播条所在显示器」计算；
//             保存的位置不在任何显示器可见范围内时，回到主屏左下角。
//             提供深色 / 浅色两套配色（浅色对齐面板风格），可在右键菜单中手动切换，
//             也可以设为跟随日出、日落自动切换（日出后浅色，日落后深色）。
// 创建日期 : 2026-12-02
// 修改日期 : 2026-12-07
//------------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Newtonsoft.Json;
using TaskbarWidget.App.Data;

namespace TaskbarWidget.App
{
    /// <summary>
    /// 悬浮行情轮播条窗口：定时轮播自选股行情，支持拖动、吸附任务栏 / 屏幕边缘，并记住位置；
    /// 支持深色 / 浅色两套配色，可通过 ApplyTheme 在运行时手动切换，或跟随日出、日落自动切换。
    /// </summary>
    public sealed class FloatingStripWindow : Window
    {
        private const double NameWidth = 64;
        private const double SparkWidth = 52;
        private const double PriceWidth = 56;
        private const double PercentWidth = 50;
        private const double SeparatorWidth = 9;
        private const double NameHeight = 20;
        private const uint MonitorDefaultToNull = 0x00000000;
        private const uint MonitorDefaultToNearest = 0x00000001;
        // 深色风格配色
        private static readonly StripPalette DarkPalette = new StripPalette
        {
            Background = Freeze(Color.FromArgb(238, 24, 30, 42)),
            Border = Freeze(Color.FromArgb(48, 255, 255, 255)),
            BorderHover = Freeze(Color.FromArgb(100, 255, 255, 255)),
            Name = Freeze(Color.FromRgb(203, 213, 225)),
            Up = Freeze(Color.FromRgb(248, 113, 113)),
            Down = Freeze(Color.FromRgb(74, 222, 128)),
            Flat = Freeze(Color.FromRgb(148, 163, 184)),
            Separator = Freeze(Color.FromArgb(70, 148, 163, 184))
        };

        // 浅色风格配色：与面板 src/Ui/style.css 的设计令牌一致（行尾注释为对应的变量名）
        private static readonly StripPalette LightPalette = new StripPalette
        {
            Background = CreateLightBackground(),
            // 卡片边框 rgba(22,34,51,.07)，这里略加深，便于在浅色壁纸上看清轮廓
            Border = Freeze(Color.FromArgb(26, 22, 34, 51)),
            BorderHover = Freeze(Color.FromArgb(153, 59, 130, 246)),   // --accent
            Name = Freeze(Color.FromRgb(0x3B, 0x47, 0x59)),            // --text-2
            Up = Freeze(Color.FromRgb(0xE1, 0x4B, 0x4B)),              // --up
            Down = Freeze(Color.FromRgb(0x0F, 0x9D, 0x67)),            // --down
            Flat = Freeze(Color.FromRgb(0x8A, 0x94, 0xA6)),            // --flat
            Separator = Freeze(Color.FromArgb(26, 17, 24, 39))         // --line
        };

        private readonly WidgetController _controller;
        private readonly Action _openPanel;
        private readonly Action _openMenu;
        private readonly Border _root;
        private readonly Grid _quotePanel;
        private readonly Canvas _nameHost;
        private readonly TextBlock _nameText;
        private readonly TranslateTransform _nameShift = new TranslateTransform();
        private readonly Polyline _sparkLine;
        private readonly TextBlock _priceText;
        private readonly TextBlock _pctText;
        private readonly Rectangle[] _separators;
        private readonly TranslateTransform _panelShift = new TranslateTransform();
        private readonly DispatcherTimer _dataTimer;
        private readonly DispatcherTimer _rotateTimer;
        private readonly DispatcherTimer _sunTimer;

        private List<StripQuote> _items = new List<StripQuote>();
        private int _index;
        private string _renderedName;
        // 没有可轮播的个股时显示的占位文字（为空则显示「暂无自选股」）
        private string _placeholder = string.Empty;
        private bool _rotating;
        private bool _pressed;
        private bool _dragged;
        private Point _dragStartScreen;
        private Point _windowStart;
        // 当前是否为深色配色（false 为浅色配色）
        private bool _dark;
        // 是否跟随日出、日落自动切换配色
        private bool _followSun;

        public FloatingStripWindow(WidgetController controller, Action openPanel, Action openMenu)
        {
            _controller = controller;
            _openPanel = openPanel;
            _openMenu = openMenu;

            Title = "TaskbarWidget Strip";
            Width = NameWidth + SparkWidth + PriceWidth + PercentWidth + SeparatorWidth * 3 + 22;
            Height = 34;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;

            _quotePanel = new Grid
            {
                ClipToBounds = true,
                RenderTransform = _panelShift
            };
            _quotePanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(NameWidth) });
            _quotePanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SeparatorWidth) });
            _quotePanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SparkWidth) });
            _quotePanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SeparatorWidth) });
            _quotePanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(PriceWidth) });
            _quotePanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SeparatorWidth) });
            _quotePanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(PercentWidth) });

            _nameHost = new Canvas
            {
                Width = NameWidth,
                Height = NameHeight,
                ClipToBounds = true,
                VerticalAlignment = VerticalAlignment.Center
            };
            _nameText = new TextBlock
            {
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = 12,
                FontWeight = FontWeights.Normal,
                RenderTransform = _nameShift
            };
            _nameHost.Children.Add(_nameText);
            Grid.SetColumn(_nameHost, 0);

            _sparkLine = new Polyline
            {
                Width = SparkWidth,
                Height = 20,
                Stretch = Stretch.None,
                StrokeThickness = 1.6,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            Grid.SetColumn(_sparkLine, 2);

            _priceText = new TextBlock
            {
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = 12,
                FontWeight = FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                Width = PriceWidth
            };
            Grid.SetColumn(_priceText, 4);

            _pctText = new TextBlock
            {
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = 12,
                FontWeight = FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                Width = PercentWidth
            };
            Grid.SetColumn(_pctText, 6);

            _separators = new[]
            {
                CreateSeparator(1),
                CreateSeparator(3),
                CreateSeparator(5)
            };

            _quotePanel.Children.Add(_nameHost);
            _quotePanel.Children.Add(_sparkLine);
            _quotePanel.Children.Add(_priceText);
            _quotePanel.Children.Add(_pctText);
            foreach (var separator in _separators)
            {
                _quotePanel.Children.Add(separator);
            }

            // 底色、边框颜色随风格变化，由下面的 ApplyTheme 统一设置
            _root = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 0, 10, 0),
                Child = _quotePanel,
                Cursor = Cursors.Arrow
            };
            Content = _root;

            _root.MouseLeftButtonDown += OnMouseDown;
            _root.MouseMove += OnMouseMove;
            _root.MouseLeftButtonUp += OnMouseUp;
            _root.MouseRightButtonUp += (_, e) =>
            {
                _openMenu?.Invoke();
                e.Handled = true;
            };
            _root.MouseEnter += (_, __) => _root.BorderBrush = Palette.BorderHover;
            _root.MouseLeave += (_, __) => _root.BorderBrush = Palette.Border;

            _dataTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _dataTimer.Tick += (_, __) => RefreshNow();

            _rotateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _rotateTimer.Tick += (_, __) => RotateQuote();

            _sunTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            _sunTimer.Tick += (_, __) => UpdateSunTheme();

            // 按保存的风格设置配色；跟随日出日落时会启动 _sunTimer，所以要放在它创建之后
            ApplyTheme(StripSettingsStore.Load());

            LoadPosition();
            Loaded += (_, __) =>
            {
                _dataTimer.Start();
                _rotateTimer.Start();
                RefreshNow();
            };
            Closed += (_, __) =>
            {
                _dataTimer.Stop();
                _rotateTimer.Stop();
                _sunTimer.Stop();
                SavePosition();
            };
        }

        /// <summary>
        /// 当前风格（深色 / 浅色）对应的配色。
        /// </summary>
        private StripPalette Palette
        {
            get { return _dark ? DarkPalette : LightPalette; }
        }

        /// <summary>
        /// 按设置应用悬浮条风格并立即生效：跟随日出日落时按当前时间决定用浅色还是深色，
        /// 并每分钟自动检查一次；手动选择时停止自动检查。
        /// </summary>
        /// <param name="settings">悬浮条设置，使用其中的 Dark（手动选择的风格）和 FollowSun（是否跟随日出日落）。</param>
        public void ApplyTheme(StripSettings settings)
        {
            _followSun = settings.FollowSun;
            ApplyColors(settings.FollowSun ? !SunSchedule.IsDaytime(DateTime.Now) : settings.Dark);

            if (_followSun)
            {
                _sunTimer.Start();
            }
            else
            {
                _sunTimer.Stop();
            }
        }

        /// <summary>
        /// 跟随日出日落时的定时检查：当前时刻跨过日出或日落，就切换配色。
        /// </summary>
        private void UpdateSunTheme()
        {
            var dark = !SunSchedule.IsDaytime(DateTime.Now);
            if (dark != _dark)
            {
                ApplyColors(dark);
            }
        }

        /// <summary>
        /// 切换深色 / 浅色配色并立即生效：更新底色、边框、分隔线，再按新配色重绘当前行情。
        /// </summary>
        /// <param name="dark">true 为深色配色，false 为浅色配色。</param>
        private void ApplyColors(bool dark)
        {
            _dark = dark;
            _root.Background = Palette.Background;
            _root.BorderBrush = Palette.Border;
            foreach (var separator in _separators)
            {
                separator.Fill = Palette.Separator;
            }

            RenderQuote();
        }

        public void RefreshNow()
        {
            try
            {
                var snapshot = _controller.GetStripSnapshot();
                _items = snapshot.Items ?? new List<StripQuote>();
                _placeholder = snapshot.Placeholder ?? string.Empty;
                if (_items.Count > 0)
                {
                    _index %= _items.Count;
                }

                if (!_rotating)
                {
                    RenderQuote();
                }
            }
            catch (Exception ex)
            {
                AppPaths.Log("strip refresh: " + ex.Message);
            }
        }

        private void RenderQuote()
        {
            if (_items.Count == 0)
            {
                _renderedName = null;
                _nameText.Text = string.IsNullOrEmpty(_placeholder) ? "暂无自选股" : _placeholder;
                _nameText.Foreground = Palette.Flat;
                _nameText.Width = NameWidth;
                _nameText.TextAlignment = TextAlignment.Center;
                Canvas.SetLeft(_nameText, 0);
                Canvas.SetTop(_nameText, 2);
                _nameShift.BeginAnimation(TranslateTransform.XProperty, null);
                _nameShift.X = 0;
                _priceText.Text = string.Empty;
                _pctText.Text = string.Empty;
                _sparkLine.Points = null;
                _sparkLine.Visibility = Visibility.Collapsed;
                foreach (var separator in _separators)
                {
                    separator.Visibility = Visibility.Collapsed;
                }
                return;
            }

            foreach (var separator in _separators)
            {
                separator.Visibility = Visibility.Visible;
            }

            var quote = _items[_index % _items.Count];
            var brush = quote.ChangePercent > 0.0001
                ? Palette.Up
                : quote.ChangePercent < -0.0001 ? Palette.Down : Palette.Flat;

            _nameText.Foreground = Palette.Name;
            if (!string.Equals(_renderedName, quote.Name, StringComparison.Ordinal))
            {
                _renderedName = quote.Name;
                StartNameScroll(quote.Name);
            }

            _priceText.Text = quote.Price.ToString("0.00");
            _priceText.Foreground = brush;

            _pctText.Text = (quote.ChangePercent >= 0 ? "+" : "") +
                            quote.ChangePercent.ToString("0.00") + "%";
            _pctText.Foreground = brush;

            RenderSpark(quote, brush);
        }

        private static Rectangle CreateSeparator(int column)
        {
            var separator = new Rectangle
            {
                Width = 1,
                Height = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            Grid.SetColumn(separator, column);
            return separator;
        }

        private void StartNameScroll(string name)
        {
            _nameShift.BeginAnimation(TranslateTransform.XProperty, null);
            _nameShift.X = 0;
            _nameText.Text = name ?? string.Empty;

            _nameText.Width = double.NaN;
            _nameText.TextAlignment = TextAlignment.Left;
            _nameText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

            var textWidth = _nameText.DesiredSize.Width;
            _nameText.Width = textWidth;
            Canvas.SetTop(_nameText, Math.Max(0, (NameHeight - _nameText.DesiredSize.Height) / 2));

            var overflow = textWidth - NameWidth + 3;
            if (overflow <= 1)
            {
                Canvas.SetLeft(_nameText, Math.Max(0, (NameWidth - textWidth) / 2));
                return;
            }

            Canvas.SetLeft(_nameText, 0);
            var animation = new DoubleAnimation(0, -overflow,
                TimeSpan.FromSeconds(Math.Max(2.2, overflow / 16.0)))
            {
                BeginTime = TimeSpan.FromSeconds(0.8),
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            _nameShift.BeginAnimation(TranslateTransform.XProperty, animation);
        }

        private void RenderSpark(StripQuote quote, Brush brush)
        {
            var values = new List<double>();
            if (quote.Spark != null)
            {
                foreach (var value in quote.Spark)
                {
                    if (!double.IsNaN(value) && !double.IsInfinity(value))
                    {
                        values.Add(value);
                    }
                }
            }

            if (values.Count < 2)
            {
                _sparkLine.Points = null;
                _sparkLine.Visibility = Visibility.Collapsed;
                return;
            }

            var min = values[0];
            var max = values[0];
            foreach (var value in values)
            {
                if (value < min) min = value;
                if (value > max) max = value;
            }

            var range = max - min;
            if (range < 0.0001)
            {
                range = 1;
            }

            var points = new PointCollection();
            for (var i = 0; i < values.Count; i++)
            {
                var x = 2 + i * 48.0 / (values.Count - 1);
                var y = 18 - (values[i] - min) / range * 16.0;
                points.Add(new Point(x, y));
            }

            _sparkLine.Points = points;
            _sparkLine.Stroke = brush;
            _sparkLine.Visibility = Visibility.Visible;
        }

        private void RotateQuote()
        {
            if (_items.Count <= 1 || _rotating)
            {
                return;
            }

            _rotating = true;
            var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(120));
            var slideOut = new DoubleAnimation(0, 4, TimeSpan.FromMilliseconds(120));
            fadeOut.Completed += (_, __) =>
            {
                _index = (_index + 1) % _items.Count;
                RenderQuote();

                var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180));
                var slideIn = new DoubleAnimation(-4, 0, TimeSpan.FromMilliseconds(180));
                fadeIn.Completed += (_, ___) => _rotating = false;
                _quotePanel.BeginAnimation(OpacityProperty, fadeIn);
                _panelShift.BeginAnimation(TranslateTransform.YProperty, slideIn);
            };

            _quotePanel.BeginAnimation(OpacityProperty, fadeOut);
            _panelShift.BeginAnimation(TranslateTransform.YProperty, slideOut);
        }

        /// <summary>
        /// 恢复上次保存的位置；轮播条中心点不在任何显示器上（被挪到屏幕外、显示器拔掉等）时回到主屏左下角。
        /// </summary>
        private void LoadPosition()
        {
            var settings = StripSettingsStore.Load();
            // StripSettings 的默认值 -1 表示还没有保存过位置
            var hasSavedPosition = settings.Left != -1 || settings.Top != -1;
            if (hasSavedPosition && IsOnScreen(settings.Left, settings.Top))
            {
                Left = settings.Left;
                Top = settings.Top;
                return;
            }

            var work = SystemParameters.WorkArea;
            Left = work.Left + 12;
            Top = work.Bottom - Height - 8;
        }

        /// <summary>
        /// 判断轮播条放在指定位置（WPF 设备无关单位）时，中心点是否落在某个显示器范围内。
        /// </summary>
        private bool IsOnScreen(double left, double top)
        {
            // 换算矩阵是纯缩放，按缩放系数反算回设备像素
            var matrix = TransformFromDevice;
            var point = new POINT
            {
                X = (int)Math.Round((left + Width / 2) / matrix.M11),
                Y = (int)Math.Round((top + Height / 2) / matrix.M22)
            };
            return MonitorFromPoint(point, MonitorDefaultToNull) != IntPtr.Zero;
        }

        /// <summary>
        /// 设备像素 → WPF 设备无关单位的换算矩阵。
        /// 窗口还没有 PresentationSource 时（构造函数阶段）取不到 CompositionTarget，退回按系统 DPI 换算。
        /// </summary>
        private Matrix TransformFromDevice
        {
            get
            {
                var source = PresentationSource.FromVisual(this);
                if (source?.CompositionTarget != null)
                {
                    return source.CompositionTarget.TransformFromDevice;
                }

                var scale = GetDpiForSystem() / 96.0;
                return new Matrix(scale, 0, 0, scale, 0, 0);
            }
        }

        /// <summary>
        /// 把设备像素矩形换算为 WPF 设备无关单位。
        /// </summary>
        private Rect ToDip(RECT rect)
        {
            var matrix = TransformFromDevice;
            return new Rect(
                matrix.Transform(new Point(rect.Left, rect.Top)),
                matrix.Transform(new Point(rect.Right, rect.Bottom)));
        }

        /// <summary>
        /// 把设备像素坐标换算为 WPF 设备无关单位。
        /// </summary>
        private Point ToDip(Point point)
        {
            return TransformFromDevice.Transform(point);
        }

        /// <summary>
        /// 保存当前位置，下次启动时恢复。
        /// </summary>
        private void SavePosition()
        {
            var settings = StripSettingsStore.Load();
            settings.Left = Left;
            settings.Top = Top;
            StripSettingsStore.Save(settings);
        }

        /// <summary>
        /// 鼠标左键按下：记录拖动起点并捕获鼠标。
        /// </summary>
        private void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left)
            {
                return;
            }

            _pressed = true;
            _dragged = false;
            // PointToScreen 返回的是设备像素，先换算成设备无关单位，否则缩放比例不是 100% 的屏幕上拖动会偏移
            _dragStartScreen = ToDip(PointToScreen(e.GetPosition(this)));
            _windowStart = new Point(Left, Top);
            _root.Cursor = Cursors.SizeAll;
            _root.CaptureMouse();
            e.Handled = true;
        }

        /// <summary>
        /// 鼠标移动：按住左键且位移超过阈值后，让窗口跟随鼠标移动。
        /// </summary>
        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (!_pressed || e.LeftButton != MouseButtonState.Pressed)
            {
                return;
            }

            var current = ToDip(PointToScreen(e.GetPosition(this)));
            var dx = current.X - _dragStartScreen.X;
            var dy = current.Y - _dragStartScreen.Y;
            if (!_dragged && Math.Abs(dx) + Math.Abs(dy) > 4)
            {
                _dragged = true;
            }

            if (_dragged)
            {
                Left = _windowStart.X + dx;
                Top = _windowStart.Y + dy;
            }
        }

        /// <summary>
        /// 鼠标左键松开：拖动过则吸附落点并保存位置，否则当作单击打开面板。
        /// </summary>
        private void OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_pressed)
            {
                return;
            }

            _pressed = false;
            _root.ReleaseMouseCapture();
            _root.Cursor = Cursors.Arrow;
            e.Handled = true;

            if (_dragged)
            {
                SnapToEdges();
                SavePosition();
                if (Topmost)
                {
                    Topmost = false;
                    Topmost = true;
                }
                return;
            }

            _openPanel?.Invoke();
        }

        /// <summary>
        /// 松开鼠标后的落点处理：先判断是否放到横向任务栏上；
        /// 否则按轮播条所在显示器的工作区吸附屏幕边缘，并夹回工作区内。
        /// </summary>
        private void SnapToEdges()
        {
            var work = GetWorkArea();
            const double margin = 4;
            const double threshold = 30;

            // 只处理横向任务栏（顶部 / 底部）：压在任务栏上垂直居中，横向位置限制在任务栏范围内。
            // 纵向任务栏（左侧 / 右侧）比轮播条窄，压不上去，走下面的边缘吸附贴在任务栏旁边。
            // 两个方向都要求轮播条中心点落在任务栏范围内，否则纵向任务栏上下贯穿屏幕时条件恒成立。
            var taskbar = GetTaskbarBounds();
            if (taskbar.HasValue && taskbar.Value.Width >= taskbar.Value.Height)
            {
                var tb = taskbar.Value;
                var centerX = Left + Width / 2;
                var centerY = Top + Height / 2;
                if (centerX >= tb.Left && centerX <= tb.Right &&
                    centerY >= tb.Top - 6 && centerY <= tb.Bottom + 6)
                {
                    Top = tb.Top + (tb.Height - Height) / 2;
                    Left = Math.Max(tb.Left + margin, Math.Min(tb.Right - Width - margin, Left));
                    return;
                }
            }

            if (Left - work.Left < threshold)
            {
                Left = work.Left + margin;
            }
            else if (work.Right - (Left + Width) < threshold)
            {
                Left = work.Right - Width - margin;
            }

            if (Top - work.Top < threshold)
            {
                Top = work.Top + margin;
            }
            else if (work.Bottom - (Top + Height) < threshold)
            {
                Top = work.Bottom - Height - margin;
            }

            Left = Math.Max(work.Left, Math.Min(work.Right - Width, Left));
            Top = Math.Max(work.Top, Math.Min(work.Bottom - Height, Top));
        }

        /// <summary>
        /// 获取轮播条当前所在显示器的工作区（不含任务栏），单位为 WPF 设备无关单位；取不到时退回主屏工作区。
        /// </summary>
        private Rect GetWorkArea()
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle != IntPtr.Zero)
            {
                var info = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
                var monitor = MonitorFromWindow(handle, MonitorDefaultToNearest);
                if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
                {
                    return ToDip(info.rcWork);
                }
            }

            return SystemParameters.WorkArea;
        }

        /// <summary>
        /// 获取主显示器任务栏的位置（WPF 设备无关单位），取不到时返回 null。
        /// </summary>
        private Rect? GetTaskbarBounds()
        {
            var handle = FindWindow("Shell_TrayWnd", null);
            if (handle == IntPtr.Zero || !GetWindowRect(handle, out var rect))
            {
                return null;
            }

            return ToDip(rect);
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var handle = new WindowInteropHelper(this).Handle;
            var exStyle = GetWindowLongPtr(handle, -20);
            SetWindowLongPtr(handle, -20, (IntPtr)((long)exStyle | 0x00000080));
        }

        /// <summary>
        /// 悬浮轮播条一套风格的全部配色；深色、浅色各有一个静态实例，切换风格时整体替换。
        /// </summary>
        private sealed class StripPalette
        {
            public Brush Background;
            public Brush Border;
            public Brush BorderHover;
            public Brush Name;
            public Brush Up;
            public Brush Down;
            public Brush Flat;
            public Brush Separator;
        }

        /// <summary>
        /// 创建已冻结的纯色画刷（静态配色共用，冻结后可在任意线程使用）。
        /// </summary>
        private static Brush Freeze(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        /// <summary>
        /// 浅色风格的底色：面板卡片同款的白到浅蓝渐变（对应 style.css 的 --card-bg）。
        /// </summary>
        private static Brush CreateLightBackground()
        {
            var brush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0.3, 1)
            };
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(246, 0xFF, 0xFF, 0xFF), 0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(246, 0xF9, 0xFB, 0xFF), 0.55));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(246, 0xF5, 0xF8, 0xFD), 1));
            brush.Freeze();
            return brush;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string className, string windowName);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
        private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT point, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForSystem();
    }

    /// <summary>
    /// 悬浮轮播条设置（是否显示、是否置顶、窗口位置）的读写。
    /// </summary>
    public static class StripSettingsStore
    {
        public static bool Exists => File.Exists(AppPaths.StripLayoutFile);

        public static StripSettings Load()
        {
            try
            {
                if (File.Exists(AppPaths.StripLayoutFile))
                {
                    var settings = JsonConvert.DeserializeObject<StripSettings>(
                        File.ReadAllText(AppPaths.StripLayoutFile), JsonDefaults.Settings);
                    if (settings != null)
                    {
                        return settings;
                    }
                }
            }
            catch (Exception ex)
            {
                AppPaths.Log("strip settings: " + ex.Message);
            }

            return new StripSettings();
        }

        public static void Save(StripSettings settings)
        {
            try
            {
                AppPaths.AtomicWriteAllText(
                    AppPaths.StripLayoutFile,
                    JsonConvert.SerializeObject(settings, JsonDefaults.Settings));
            }
            catch (Exception ex)
            {
                AppPaths.Log("strip settings save: " + ex.Message);
            }
        }
    }
}
