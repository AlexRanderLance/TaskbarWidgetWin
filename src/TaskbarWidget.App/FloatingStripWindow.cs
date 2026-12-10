//------------------------------------------------------------------------------
// 文件名   : FloatingStripWindow.cs
// 所属项目 : TaskbarWidget.App
// 功能说明 : 桌面悬浮行情轮播条窗口。定时轮播自选股行情（切换间隔取自悬浮条设置，
//             可在右键菜单中修改），支持鼠标拖动，
//             松手后吸附任务栏 / 屏幕边缘，并记住位置。
//             拖动、吸附、位置恢复都按「轮播条所在显示器」计算；
//             保存的位置不在任何显示器可见范围内时，回到主屏左下角。
//             提供深色 / 浅色两套配色（浅色对齐面板风格），可在右键菜单中手动切换，
//             也可以设为跟随日出、日落自动切换（日出后浅色，日落后深色）。
//             迷你走势以昨收价（0%）为分界线：分界线以上为红色，以下为绿色。
//             置顶状态每小时自检一次，睡眠唤醒、锁屏解锁或显示器变化后自动恢复，
//             避免系统重置窗口样式后悬浮条被其他窗口盖住。
// 创建日期 : 2026-12-02
// 修改日期 : 2026-12-10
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
using Microsoft.Win32;
using Newtonsoft.Json;
using TaskbarWidget.App.Data;

namespace TaskbarWidget.App
{
    /// <summary>
    /// 悬浮行情轮播条窗口：定时轮播自选股行情，支持拖动、吸附任务栏 / 屏幕边缘，并记住位置；
    /// 支持深色 / 浅色两套配色，可通过 ApplyTheme 在运行时手动切换，或跟随日出、日落自动切换；
    /// 轮播切换间隔可通过 ApplyRotateInterval 在运行时修改。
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
        // 窗口扩展样式序号与 WS_EX_TOPMOST 位，用于检查窗口当前是否真的是置顶窗口
        private const int GwlExStyle = -20;
        private const long WsExTopmost = 0x00000008;
        // ShowWindow 以「显示但不激活」的方式恢复窗口
        private const int SwShowNoActivate = 4;
        // SetWindowPos 使用的「不移动、不缩放、不激活」标志
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoActivate = 0x0010;
        private static readonly IntPtr HwndTopmost = new IntPtr(-1);
        private static readonly IntPtr HwndNotTopmost = new IntPtr(-2);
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
        // 迷你走势以昨收价（0%）为分界线拆成红、绿两条折线：_sparkUp 在分界线及其上方，_sparkDown 在分界线及其下方
        private readonly System.Windows.Shapes.Path _sparkUp;
        private readonly System.Windows.Shapes.Path _sparkDown;
        private readonly TextBlock _priceText;
        private readonly TextBlock _pctText;
        private readonly Rectangle[] _separators;
        private readonly TranslateTransform _panelShift = new TranslateTransform();
        private readonly DispatcherTimer _dataTimer;
        private readonly DispatcherTimer _rotateTimer;
        private readonly DispatcherTimer _sunTimer;
        // 定时检查窗口的实际置顶状态，被系统重置后自动恢复
        private readonly DispatcherTimer _topmostWatchTimer;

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

            _sparkUp = CreateSparkPath();
            _sparkDown = CreateSparkPath();
            _sparkUp.Stroke = LightPalette.Up;
            _sparkDown.Stroke = LightPalette.Down;
            Grid.SetColumn(_sparkUp, 2);
            Grid.SetColumn(_sparkDown, 2);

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
            _quotePanel.Children.Add(_sparkUp);
            _quotePanel.Children.Add(_sparkDown);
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

            var settings = StripSettingsStore.Load();
            _rotateTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(StripSettings.NormalizeRotateSeconds(settings.RotateSeconds))
            };
            _rotateTimer.Tick += (_, __) => RotateQuote();

            _sunTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            _sunTimer.Tick += (_, __) => UpdateSunTheme();

            _topmostWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(1) };
            _topmostWatchTimer.Tick += (_, __) => EnsureTopmostState();

            // 睡眠唤醒、锁屏解锁、显示器变化后，系统可能重置窗口的置顶样式或把窗口挪出屏幕
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

            // 按保存的风格设置配色；跟随日出日落时会启动 _sunTimer，所以要放在它创建之后
            ApplyTheme(settings);

            LoadPosition();
            Loaded += (_, __) =>
            {
                _dataTimer.Start();
                _rotateTimer.Start();
                _topmostWatchTimer.Start();
                RefreshNow();
            };
            Closed += (_, __) =>
            {
                _dataTimer.Stop();
                _rotateTimer.Stop();
                _sunTimer.Stop();
                _topmostWatchTimer.Stop();
                SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                SystemEvents.SessionSwitch -= OnSessionSwitch;
                SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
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

            // 迷你走势固定按「分界线以上红、以下绿」着色，两种配色使用各自的涨跌色
            _sparkUp.Stroke = Palette.Up;
            _sparkDown.Stroke = Palette.Down;
            RenderQuote();
        }

        /// <summary>
        /// 修改轮播切换间隔并立即生效：更新轮播定时器的周期，定时器从现在起按新的间隔重新计时。
        /// </summary>
        /// <param name="seconds">新的切换间隔（秒）；超出允许范围时按 StripSettings.NormalizeRotateSeconds 处理。</param>
        public void ApplyRotateInterval(int seconds)
        {
            _rotateTimer.Interval = TimeSpan.FromSeconds(StripSettings.NormalizeRotateSeconds(seconds));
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
                ShowSpark(null, null);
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

            RenderSpark(quote);
        }

        /// <summary>
        /// 创建迷你走势的一条折线（不填充，圆头圆角），初始为隐藏状态。
        /// </summary>
        /// <returns>折线图形。</returns>
        private static System.Windows.Shapes.Path CreateSparkPath()
        {
            return new System.Windows.Shapes.Path
            {
                Width = SparkWidth,
                Height = 20,
                Stretch = Stretch.None,
                StrokeThickness = 1.6,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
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

        /// <summary>
        /// 绘制迷你走势：以昨收价（0%）为分界线，高于分界线的部分为红色，低于分界线的部分为绿色，
        /// 跨过分界线的一段在交点处拆开；没有昨收价时以第一个点作为分界线。
        /// 分界线始终包含在纵向范围内，走势再高或再低也不会超出图形。
        /// </summary>
        /// <param name="quote">当前显示的行情。</param>
        private void RenderSpark(StripQuote quote)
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
                ShowSpark(null, null);
                return;
            }

            var baseline = quote.PrevClose > 0 && !double.IsInfinity(quote.PrevClose) ? quote.PrevClose : values[0];
            var min = baseline;
            var max = baseline;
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

            var points = new List<Point>(values.Count);
            for (var i = 0; i < values.Count; i++)
            {
                var x = 2 + i * 48.0 / (values.Count - 1);
                var y = 18 - (values[i] - min) / range * 16.0;
                points.Add(new Point(x, y));
            }

            var baselineY = 18 - (baseline - min) / range * 16.0;
            var above = new List<PointCollection>();
            var below = new List<PointCollection>();
            SplitByBaseline(points, baselineY, above, below);
            ShowSpark(CreateSparkGeometry(above), CreateSparkGeometry(below));
        }

        /// <summary>
        /// 更新两条迷你走势折线的图形；图形为空（没有这一侧的走势）时隐藏对应的折线。
        /// </summary>
        /// <param name="up">分界线及其上方的折线图形。</param>
        /// <param name="down">分界线下方的折线图形。</param>
        private void ShowSpark(Geometry up, Geometry down)
        {
            _sparkUp.Data = up;
            _sparkDown.Data = down;
            _sparkUp.Visibility = up == null ? Visibility.Collapsed : Visibility.Visible;
            _sparkDown.Visibility = down == null ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>
        /// 把折线按水平分界线拆成两组：分界线及其上方的部分，以及分界线下方的部分。
        /// 跨过分界线的一段在交点处拆开，交点同时作为两段的端点，保证折线看起来是连续的。
        /// </summary>
        /// <param name="points">折线的顶点（图形坐标，纵坐标向下增大）。</param>
        /// <param name="baselineY">分界线的纵坐标。</param>
        /// <param name="above">返回分界线及其上方的各段折线。</param>
        /// <param name="below">返回分界线下方的各段折线。</param>
        private static void SplitByBaseline(
            List<Point> points,
            double baselineY,
            List<PointCollection> above,
            List<PointCollection> below)
        {
            for (var i = 1; i < points.Count; i++)
            {
                var start = points[i - 1];
                var end = points[i];
                var startAbove = start.Y <= baselineY;
                var endAbove = end.Y <= baselineY;
                if (startAbove == endAbove)
                {
                    AppendSegment(startAbove ? above : below, start, end);
                    continue;
                }

                // 这一段跨过分界线：求它与分界线的交点
                var ratio = (baselineY - start.Y) / (end.Y - start.Y);
                var crossing = new Point(start.X + (end.X - start.X) * ratio, baselineY);
                AppendSegment(startAbove ? above : below, start, crossing);
                AppendSegment(startAbove ? below : above, crossing, end);
            }
        }

        /// <summary>
        /// 把一段折线接到同侧上一段的末尾；与上一段不相连时另起一段。
        /// </summary>
        /// <param name="lines">同一侧的各段折线。</param>
        /// <param name="start">这一段的起点。</param>
        /// <param name="end">这一段的终点。</param>
        private static void AppendSegment(List<PointCollection> lines, Point start, Point end)
        {
            var last = lines.Count > 0 ? lines[lines.Count - 1] : null;
            if (last != null && last.Count > 0)
            {
                var tail = last[last.Count - 1];
                if (Math.Abs(tail.X - start.X) < 0.001 && Math.Abs(tail.Y - start.Y) < 0.001)
                {
                    last.Add(end);
                    return;
                }
            }

            lines.Add(new PointCollection { start, end });
        }

        /// <summary>
        /// 把多段折线合并为一个只描边、不填充的几何图形。
        /// </summary>
        /// <param name="lines">各段折线。</param>
        /// <returns>折线图形；没有任何折线时返回 null。</returns>
        private static Geometry CreateSparkGeometry(List<PointCollection> lines)
        {
            if (lines.Count == 0)
            {
                return null;
            }

            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                foreach (var line in lines)
                {
                    context.BeginFigure(line[0], false, false);
                    context.PolyLineTo(line, true, true);
                }
            }

            geometry.Freeze();
            return geometry;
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

        /// <summary>
        /// 检查窗口的实际置顶状态，与 Topmost 属性不一致时立即恢复。
        /// 睡眠唤醒、其他程序改写窗口样式等情况会让 Windows 丢掉 WS_EX_TOPMOST，
        /// 悬浮条随后会被普通窗口盖住，看起来像消失了；这里把样式补回去。
        /// </summary>
        public void EnsureTopmostState()
        {
            if (!IsVisible)
            {
                return;
            }

            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero)
            {
                return;
            }

            var exStyle = (long)GetWindowLongPtr(handle, GwlExStyle);
            var actualTopmost = (exStyle & WsExTopmost) != 0;
            if (actualTopmost == Topmost)
            {
                return;
            }

            SetTopmost(Topmost);
            AppPaths.Log("strip topmost restored: " + Topmost);
        }

        /// <summary>
        /// 把窗口重新放到置顶窗口组的最上层。
        /// 窗口样式仍然是置顶、但被任务栏等后创建的置顶窗口压住时（例如资源管理器重启或睡眠唤醒后），
        /// 仅检查样式无法发现，需要在系统事件后主动提升一次 z 序。
        /// </summary>
        public void ReassertTopmost()
        {
            if (Topmost)
            {
                SetTopmost(true);
            }
        }

        /// <summary>
        /// 确保悬浮条落在某个显示器的工作区内：显示器拔插、分辨率变化后，
        /// 原来保存的坐标可能落在已不存在的显示器上，需要夹回最近的屏幕。
        /// </summary>
        public void EnsureOnScreen()
        {
            if (!IsVisible)
            {
                return;
            }

            var work = GetWorkArea();
            var left = Math.Max(work.Left, Math.Min(work.Right - Width, Left));
            var top = Math.Max(work.Top, Math.Min(work.Bottom - Height, Top));
            if (Math.Abs(left - Left) < 0.5 && Math.Abs(top - Top) < 0.5)
            {
                return;
            }

            Left = left;
            Top = top;
            SavePosition();
            AppPaths.Log("strip moved on screen: " + Left + "," + Top);
        }

        /// <summary>
        /// 睡眠唤醒、锁屏解锁、显示器变化后恢复悬浮条：夹回屏幕、重新置顶并强制重绘，
        /// 避免窗口停在屏幕外或被系统重置样式后不可见。
        /// </summary>
        private void RestoreAfterSystemEvent()
        {
            if (!IsVisible)
            {
                return;
            }

            EnsureOnScreen();
            ReassertTopmost();

            var handle = new WindowInteropHelper(this).Handle;
            if (handle != IntPtr.Zero)
            {
                ShowWindow(handle, SwShowNoActivate);
            }

            InvalidateVisual();
        }

        /// <summary>
        /// 系统从睡眠唤醒时恢复悬浮条。
        /// </summary>
        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume)
            {
                RunOnUiThread(RestoreAfterSystemEvent);
            }
        }

        /// <summary>
        /// 锁屏解锁时恢复悬浮条。
        /// </summary>
        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionUnlock)
            {
                RunOnUiThread(RestoreAfterSystemEvent);
            }
        }

        /// <summary>
        /// 显示器分辨率、数量或排列变化时恢复悬浮条。
        /// </summary>
        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            RunOnUiThread(RestoreAfterSystemEvent);
        }

        /// <summary>
        /// 把系统事件的处理转到 UI 线程执行；应用正在退出时忽略。
        /// </summary>
        /// <param name="action">要在 UI 线程执行的操作。</param>
        private void RunOnUiThread(Action action)
        {
            if (Dispatcher.HasShutdownStarted)
            {
                return;
            }

            Dispatcher.BeginInvoke(action);
        }

        /// <summary>
        /// 用 SetWindowPos 设置窗口的置顶状态，不移动、不缩放、不激活窗口。
        /// </summary>
        /// <param name="topmost">true 置顶，false 取消置顶。</param>
        private void SetTopmost(bool topmost)
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero)
            {
                return;
            }

            SetWindowPos(
                handle,
                topmost ? HwndTopmost : HwndNotTopmost,
                0,
                0,
                0,
                0,
                SwpNoMove | SwpNoSize | SwpNoActivate);
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var handle = new WindowInteropHelper(this).Handle;
            var exStyle = GetWindowLongPtr(handle, GwlExStyle);
            SetWindowLongPtr(handle, GwlExStyle, (IntPtr)((long)exStyle | 0x00000080));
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

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(
            IntPtr hWnd,
            IntPtr hWndInsertAfter,
            int x,
            int y,
            int cx,
            int cy,
            uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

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
