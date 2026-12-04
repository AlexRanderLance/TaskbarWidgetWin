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
    public sealed class FloatingStripWindow : Window
    {
        private const double NameWidth = 64;
        private const double SparkWidth = 52;
        private const double PriceWidth = 56;
        private const double PercentWidth = 50;
        private const double SeparatorWidth = 9;
        private const double NameHeight = 20;
        private static readonly Brush NameBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225));
        private static readonly Brush UpBrush = new SolidColorBrush(Color.FromRgb(248, 113, 113));
        private static readonly Brush DownBrush = new SolidColorBrush(Color.FromRgb(74, 222, 128));
        private static readonly Brush FlatBrush = new SolidColorBrush(Color.FromRgb(148, 163, 184));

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
                Foreground = NameBrush,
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

            _root = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Color.FromArgb(238, 24, 30, 42)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(48, 255, 255, 255)),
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
            _root.MouseEnter += (_, __) =>
                _root.BorderBrush = new SolidColorBrush(Color.FromArgb(100, 255, 255, 255));
            _root.MouseLeave += (_, __) =>
                _root.BorderBrush = new SolidColorBrush(Color.FromArgb(48, 255, 255, 255));

            _dataTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _dataTimer.Tick += (_, __) => RefreshNow();

            _rotateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _rotateTimer.Tick += (_, __) => RotateQuote();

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
                SavePosition();
            };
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
                _nameText.Foreground = FlatBrush;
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
                ? UpBrush
                : quote.ChangePercent < -0.0001 ? DownBrush : FlatBrush;

            _nameText.Foreground = NameBrush;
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
                Fill = new SolidColorBrush(Color.FromArgb(70, 148, 163, 184)),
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

        private void LoadPosition()
        {
            var settings = StripSettingsStore.Load();
            if (settings.Left >= 0 && settings.Top >= 0 &&
                settings.Left < SystemParameters.VirtualScreenWidth - 40 &&
                settings.Top < SystemParameters.VirtualScreenHeight - 20)
            {
                Left = settings.Left;
                Top = settings.Top;
                return;
            }

            var work = SystemParameters.WorkArea;
            Left = work.Left + 12;
            Top = work.Bottom - Height - 8;
        }

        private void SavePosition()
        {
            var settings = StripSettingsStore.Load();
            settings.Left = Left;
            settings.Top = Top;
            StripSettingsStore.Save(settings);
        }

        private void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left)
            {
                return;
            }

            _pressed = true;
            _dragged = false;
            _dragStartScreen = PointToScreen(e.GetPosition(this));
            _windowStart = new Point(Left, Top);
            _root.Cursor = Cursors.SizeAll;
            _root.CaptureMouse();
            e.Handled = true;
        }

        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (!_pressed || e.LeftButton != MouseButtonState.Pressed)
            {
                return;
            }

            var current = PointToScreen(e.GetPosition(this));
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

        private void SnapToEdges()
        {
            var work = SystemParameters.WorkArea;
            const double margin = 4;
            const double threshold = 30;

            var taskbar = GetTaskbarBounds();
            if (taskbar.HasValue)
            {
                var tb = taskbar.Value;
                var centerY = Top + Height / 2;
                if (centerY >= tb.Top - 6 && centerY <= tb.Bottom + 6)
                {
                    Top = tb.Top + (tb.Height - Height) / 2;
                    Left = Math.Max(tb.Left + margin, Math.Min(tb.Right - Width - margin, Left));
                    return;
                }
            }

            if (Left < threshold)
            {
                Left = work.Left + margin;
            }
            else if (Left + Width > work.Right - threshold)
            {
                Left = work.Right - Width - margin;
            }

            if (Top < threshold)
            {
                Top = work.Top + margin;
            }
            else if (Top + Height > work.Bottom - threshold)
            {
                Top = work.Bottom - Height - margin;
            }

            Left = Math.Max(work.Left, Math.Min(work.Right - Width, Left));
            Top = Math.Max(work.Top, Math.Min(work.Bottom - Height, Top));
        }

        private Rect? GetTaskbarBounds()
        {
            var handle = FindWindow("Shell_TrayWnd", null);
            if (handle == IntPtr.Zero || !GetWindowRect(handle, out var rect))
            {
                return null;
            }

            var source = PresentationSource.FromVisual(this);
            var matrix = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
            return new Rect(
                matrix.Transform(new Point(rect.Left, rect.Top)),
                matrix.Transform(new Point(rect.Right, rect.Bottom)));
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var handle = new WindowInteropHelper(this).Handle;
            var exStyle = GetWindowLongPtr(handle, -20);
            SetWindowLongPtr(handle, -20, (IntPtr)((long)exStyle | 0x00000080));
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string className, string windowName);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
        private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
    }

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
