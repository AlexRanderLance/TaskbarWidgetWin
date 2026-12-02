using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace TaskbarWidget.Deskband
{
    internal sealed class StripQuote
    {
        public StripQuote(string name, double price, double changePercent)
        {
            Name = name;
            Price = price;
            ChangePercent = changePercent;
        }

        public string Name { get; }
        public double Price { get; }
        public double ChangePercent { get; }
    }

    internal sealed class StripState
    {
        public string City = "北京";
        public string Condition = string.Empty;
        public string Temperature = "--";
        public readonly List<StripQuote> Quotes = new List<StripQuote>();

        public static StripState Parse(string text)
        {
            var state = new StripState();
            if (string.IsNullOrWhiteSpace(text))
            {
                return state;
            }

            foreach (var line in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split('|');
                if (parts.Length < 4)
                {
                    continue;
                }

                if (parts[0] == "W")
                {
                    state.City = string.IsNullOrWhiteSpace(parts[1]) ? "北京" : parts[1];
                    state.Condition = parts[2];
                    state.Temperature = string.IsNullOrWhiteSpace(parts[3]) ? "--" : parts[3];
                }
                else if (parts[0] == "Q" &&
                         double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var price) &&
                         double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var pct))
                {
                    state.Quotes.Add(new StripQuote(parts[1], price, pct));
                }
            }

            return state;
        }
    }

    internal sealed class StripControl : Control
    {
        private readonly Timer _fileTimer;
        private readonly Timer _rotateTimer;
        private readonly ToolTip _toolTip;
        private readonly string _stripPath;
        private readonly bool _lightTheme;
        private StripState _state = new StripState();
        private string _raw;
        private int _rotateIndex;
        private bool _hover;

        public StripControl()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.UserPaint |
                ControlStyles.ResizeRedraw,
                true);

            _stripPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "TaskbarWidget",
                "strip.txt");

            _lightTheme = DetectLightTaskbar();
            Cursor = Cursors.Hand;
            Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular, GraphicsUnit.Point);
            _toolTip = new ToolTip();
            _toolTip.SetToolTip(this, "点击打开 TaskbarWidget 面板");

            _fileTimer = new Timer { Interval = 2000 };
            _fileTimer.Tick += (_, __) => PollStripFile();

            _rotateTimer = new Timer { Interval = 5000 };
            _rotateTimer.Tick += (_, __) =>
            {
                if (_state.Quotes.Count > 1)
                {
                    _rotateIndex = (_rotateIndex + 1) % _state.Quotes.Count;
                    Invalidate();
                }
            };

            HandleCreated += (_, __) =>
            {
                _fileTimer.Start();
                _rotateTimer.Start();
                PollStripFile();
            };
        }

        private static bool DetectLightTaskbar()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(
                           @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    var value = key?.GetValue("SystemUsesLightTheme");
                    if (value != null)
                    {
                        return Convert.ToInt32(value) == 1;
                    }
                }
            }
            catch
            {
                // ignored
            }

            return false;
        }

        private void PollStripFile()
        {
            try
            {
                if (!File.Exists(_stripPath))
                {
                    return;
                }

                string raw;
                using (var stream = new FileStream(_stripPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    raw = reader.ReadToEnd();
                }

                if (raw == _raw)
                {
                    return;
                }

                _raw = raw;
                _state = StripState.Parse(raw);
                if (_rotateIndex >= _state.Quotes.Count)
                {
                    _rotateIndex = 0;
                }

                Invalidate();
            }
            catch
            {
                // ignored - the app may be rewriting the file
            }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left)
            {
                PanelLauncher.Toggle();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            float scale = Math.Max(1f, DeviceDpi / 96f);
            int pad = (int)Math.Round(10 * scale);
            var background = _lightTheme ? Color.FromArgb(243, 243, 243) : Color.FromArgb(32, 32, 32);

            using (var brush = new SolidBrush(background))
            {
                g.FillRectangle(brush, ClientRectangle);
            }

            if (_hover)
            {
                using (var brush = new SolidBrush(_lightTheme ? Color.FromArgb(18, 0, 0, 0) : Color.FromArgb(26, 255, 255, 255)))
                {
                    g.FillRectangle(brush, ClientRectangle);
                }
            }

            using (var textBrush = new SolidBrush(_lightTheme ? Color.FromArgb(28, 28, 28) : Color.FromArgb(242, 242, 242)))
            using (var mutedBrush = new SolidBrush(_lightTheme ? Color.FromArgb(96, 96, 96) : Color.FromArgb(168, 172, 180)))
            using (var upBrush = new SolidBrush(Color.FromArgb(238, 90, 90)))
            using (var downBrush = new SolidBrush(Color.FromArgb(54, 196, 138)))
            using (var textFont = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular, GraphicsUnit.Point))
            using (var boldFont = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold, GraphicsUnit.Point))
            using (var glyphFont = new Font("Segoe UI Symbol", 11f, FontStyle.Regular, GraphicsUnit.Point))
            {
                string weatherText = BuildWeatherText();
                string glyph = GlyphFor(_state.Condition);

                var glyphSize = g.MeasureString(glyph, glyphFont);
                var weatherSize = g.MeasureString(weatherText, textFont);
                float contentHeight = Math.Max(glyphSize.Height, weatherSize.Height);
                float y = Math.Max(0, (Height - contentHeight) / 2f);

                g.DrawString(glyph, glyphFont, mutedBrush, pad, y);
                float weatherX = pad + glyphSize.Width + 3 * scale;
                g.DrawString(weatherText, textFont, textBrush, weatherX, y + (contentHeight - weatherSize.Height) / 2f);

                if (_state.Quotes.Count == 0)
                {
                    return;
                }

                var quote = _state.Quotes[_rotateIndex % _state.Quotes.Count];
                string price = quote.Price.ToString("0.00", CultureInfo.InvariantCulture);
                string pct = (quote.ChangePercent >= 0 ? "+" : string.Empty) +
                             quote.ChangePercent.ToString("0.00", CultureInfo.InvariantCulture) + "%";
                var pctBrush = quote.ChangePercent > 0.0001 ? upBrush : quote.ChangePercent < -0.0001 ? downBrush : mutedBrush;

                float gap = 8 * scale;
                float nameWidth = g.MeasureString(quote.Name, textFont).Width;
                float priceWidth = g.MeasureString(price, boldFont).Width;
                float pctWidth = g.MeasureString(pct, boldFont).Width;
                float totalWidth = nameWidth + priceWidth + pctWidth + gap * 2;
                float startX = Width - pad - totalWidth;

                if (startX < weatherX + weatherSize.Width + 14 * scale)
                {
                    return;
                }

                float quoteHeight = g.MeasureString("0000", textFont).Height;
                float quoteY = Math.Max(0, (Height - quoteHeight) / 2f);

                g.DrawString(quote.Name, textFont, mutedBrush, startX, quoteY);
                g.DrawString(price, boldFont, textBrush, startX + nameWidth + gap, quoteY);
                g.DrawString(pct, boldFont, pctBrush, startX + nameWidth + gap + priceWidth + gap, quoteY);
            }
        }

        private string BuildWeatherText()
        {
            if (string.IsNullOrEmpty(_state.Condition))
            {
                return _state.City + " --°";
            }

            string temp = _state.Temperature == "--" ? "--" : _state.Temperature;
            return _state.City + " " + _state.Condition + " " + temp + "°";
        }

        private static string GlyphFor(string condition)
        {
            if (string.IsNullOrEmpty(condition))
            {
                return "·";
            }

            if (condition.Contains("雷"))
            {
                return "⚡";
            }

            if (condition.Contains("雪"))
            {
                return "❄";
            }

            if (condition.Contains("雨"))
            {
                return "☂";
            }

            if (condition.Contains("雾") || condition.Contains("霾") || condition.Contains("沙"))
            {
                return "≡";
            }

            if (condition.Contains("阴"))
            {
                return "☁";
            }

            if (condition.Contains("云"))
            {
                return "⛅";
            }

            if (condition.Contains("晴"))
            {
                return "☀";
            }

            return "·";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _fileTimer?.Stop();
                _fileTimer?.Dispose();
                _rotateTimer?.Stop();
                _rotateTimer?.Dispose();
                _toolTip?.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
