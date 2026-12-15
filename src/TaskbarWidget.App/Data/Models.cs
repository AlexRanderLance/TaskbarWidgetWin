using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace TaskbarWidget.App.Data
{
    public static class AppPaths
    {
        public static string Root { get; } = EnsureRoot();

        public static string WatchlistFile => Path.Combine(Root, "watchlist.json");
        public static string QuotesCacheFile => Path.Combine(Root, "quotes.json");
        public static string SparksCacheFile => Path.Combine(Root, "sparks.json");
        public static string WeatherCacheFile => Path.Combine(Root, "weather.json");
        public static string StripFile => Path.Combine(Root, "strip.txt");
        public static string StripLayoutFile => Path.Combine(Root, "strip-layout.json");
        public static string KlineCacheDir => Path.Combine(Root, "KlineCache");
        public static string ClipboardFile => Path.Combine(Root, "clipboard.json");
        public static string ClipboardImageDir => Path.Combine(Root, "Clipboard");
        public static string LogFile => Path.Combine(Root, "log.txt");
        public static string WebViewDataDir => Path.Combine(Root, "WebView2");

        private static string EnsureRoot()
        {
            var root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "TaskbarWidget");
            Directory.CreateDirectory(root);
            return root;
        }

        public static void AtomicWriteAllText(string path, string content)
        {
            var temp = path + ".tmp";
            File.WriteAllText(temp, content);
            if (File.Exists(path))
            {
                File.Replace(temp, path, null);
            }
            else
            {
                File.Move(temp, path);
            }
        }

        public static void Log(string message)
        {
            try
            {
                File.AppendAllText(LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}");
            }
            catch
            {
                // ignored
            }
        }
    }

    public static class JsonDefaults
    {
        public static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            ContractResolver = new CamelCasePropertyNamesContractResolver(),
            NullValueHandling = NullValueHandling.Ignore,
            DateFormatHandling = DateFormatHandling.IsoDateFormat,
            DateTimeZoneHandling = DateTimeZoneHandling.Local
        };
    }

    /// <summary>
    /// 市场交易时段状态，对应面板上的颜色：绿色 = 正式交易中，
    /// 黄色 = 集合竞价或盘前 / 盘后交易，红色 = 闭市。
    /// </summary>
    public enum MarketPhase
    {
        /// <summary>闭市：非交易日、午间休市或当日交易已结束</summary>
        Closed,
        /// <summary>正式交易时段（连续竞价）</summary>
        Open,
        /// <summary>集合竞价（开盘 / 收盘），或美股的盘前、盘后交易时段</summary>
        Extended
    }

    /// <summary>
    /// 单个市场（A股 / 港股 / 美股）在某一时刻的开盘状态，随行情状态一起推送给面板。
    /// </summary>
    public sealed class MarketStatus
    {
        /// <summary>市场标识：cn（A股）/ hk（港股）/ us（美股）</summary>
        public string Key { get; set; } = string.Empty;
        /// <summary>市场简称：A股 / 港股 / 美股</summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>状态：open（正式交易）/ extended（竞价或盘前盘后）/ closed（闭市）</summary>
        public string Phase { get; set; } = string.Empty;
        /// <summary>状态文字，如「交易中」「午间休市」「盘前交易」</summary>
        public string Label { get; set; } = string.Empty;
    }

    /// <summary>
    /// 交易时段规则。A股、港股按本机本地时间（北京时间）判断，美股按美东时间判断并自动处理夏令时。
    /// 只区分周末，不包含法定节假日。
    /// </summary>
    public static class MarketHours
    {
        /// <summary>面板上展示的市场，顺序即显示顺序</summary>
        public static readonly string[] DisplayMarkets = { "cn", "hk", "us" };

        /// <summary>美东时区。美股自 2026-12-06 起实行 23/5 交易，所有时段均以美东时间为准</summary>
        private static readonly TimeZoneInfo UsEastern =
            TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");

        /// <summary>
        /// 判断 A股是否处于正式交易时段（不含开盘集合竞价）。
        /// </summary>
        /// <param name="time">本机本地时间。</param>
        /// <returns>正式交易时段内为 true。</returns>
        public static bool IsOpen(DateTime time)
        {
            return GetPhase("cn", time) == MarketPhase.Open;
        }

        /// <summary>
        /// 根据标的代码判断所属市场。
        /// </summary>
        /// <param name="secid">标的代码，如 1.600519、hk.00700、us.IXIC。</param>
        /// <returns>cn（A股）/ hk（港股）/ us（美股）。</returns>
        public static string MarketOf(string secid)
        {
            if (secid != null && secid.StartsWith("hk.", StringComparison.Ordinal))
            {
                return "hk";
            }

            if (secid != null && secid.StartsWith("us.", StringComparison.Ordinal))
            {
                return "us";
            }

            return "cn";
        }

        /// <summary>
        /// 取得指定市场在某一时刻的交易时段状态。
        /// </summary>
        /// <param name="market">市场：cn / hk / us。</param>
        /// <param name="time">本机本地时间。</param>
        /// <returns>闭市 / 正式交易 / 竞价或盘前盘后。</returns>
        public static MarketPhase GetPhase(string market, DateTime time)
        {
            switch (market)
            {
                case "hk":
                    return GetHkPhase(time);
                case "us":
                    return GetUsPhase(time);
                default:
                    return GetCnPhase(time);
            }
        }

        /// <summary>
        /// 判断指定市场是否处于交易状态（正式交易，或集合竞价、盘前盘后交易）。
        /// </summary>
        /// <param name="market">市场：cn / hk / us。</param>
        /// <param name="time">本机本地时间。</param>
        /// <returns>非闭市状态即为 true。</returns>
        public static bool IsTrading(string market, DateTime time)
        {
            return GetPhase(market, time) != MarketPhase.Closed;
        }

        /// <summary>
        /// 判断 A股、港股、美股中是否至少有一个正在交易（含集合竞价与盘前盘后时段）。
        /// </summary>
        /// <param name="time">本机本地时间。</param>
        /// <returns>任一市场在交易即为 true。</returns>
        public static bool AnyTrading(DateTime time)
        {
            foreach (var market in DisplayMarkets)
            {
                if (IsTrading(market, time))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 取得指定市场在某一时刻的开盘状态（含状态文字）。
        /// </summary>
        /// <param name="market">市场：cn / hk / us。</param>
        /// <param name="time">本机本地时间。</param>
        /// <returns>市场状态对象。</returns>
        public static MarketStatus GetStatus(string market, DateTime time)
        {
            var key = market == "hk" || market == "us" ? market : "cn";
            var us = key == "us";
            var local = us ? TimeZoneInfo.ConvertTime(time, UsEastern) : time;
            var phase = GetPhase(key, time);
            string label;
            switch (key)
            {
                case "hk":
                    label = GetHkLabel(phase, local);
                    break;
                case "us":
                    label = GetUsLabel(phase, local);
                    break;
                default:
                    label = GetCnLabel(phase, local);
                    break;
            }

            return new MarketStatus
            {
                Key = key,
                Name = key == "cn" ? "A股" : key == "hk" ? "港股" : "美股",
                Phase = phase == MarketPhase.Open ? "open" : phase == MarketPhase.Extended ? "extended" : "closed",
                Label = label
            };
        }

        /// <summary>
        /// 取得面板展示的全部市场（A股 / 港股 / 美股）在某一时刻的开盘状态。
        /// </summary>
        /// <param name="time">本机本地时间。</param>
        /// <returns>按显示顺序排列的市场状态列表。</returns>
        public static List<MarketStatus> GetStatuses(DateTime time)
        {
            var list = new List<MarketStatus>();
            foreach (var market in DisplayMarkets)
            {
                list.Add(GetStatus(market, time));
            }

            return list;
        }

        /// <summary>
        /// A股交易时段：9:15–9:30 开盘集合竞价，9:30–11:30 与 13:00–14:57 连续竞价，
        /// 14:57–15:00 收盘集合竞价。
        /// </summary>
        private static MarketPhase GetCnPhase(DateTime time)
        {
            if (IsWeekend(time))
            {
                return MarketPhase.Closed;
            }

            var m = Minute(time);
            if (InRange(m, 555, 570) || InRange(m, 897, 900))
            {
                return MarketPhase.Extended;
            }

            if (InRange(m, 570, 690) || InRange(m, 780, 897))
            {
                return MarketPhase.Open;
            }

            return MarketPhase.Closed;
        }

        /// <summary>
        /// 港股交易时段：9:00–9:30 开盘竞价，9:30–12:00 与 13:00–16:00 连续竞价，
        /// 16:00–16:10 收盘竞价。
        /// </summary>
        private static MarketPhase GetHkPhase(DateTime time)
        {
            if (IsWeekend(time))
            {
                return MarketPhase.Closed;
            }

            var m = Minute(time);
            if (InRange(m, 540, 570) || InRange(m, 960, 970))
            {
                return MarketPhase.Extended;
            }

            if (InRange(m, 570, 720) || InRange(m, 780, 960))
            {
                return MarketPhase.Open;
            }

            return MarketPhase.Closed;
        }

        /// <summary>
        /// 美股 23/5 交易时段（美东时间）：周日 21:00 至周五 20:00 连续交易，
        /// 其中 9:30–16:00 为常规时段，每个交易日 20:00–21:00 暂停一小时，
        /// 其余为盘前、盘后与隔夜时段。
        /// </summary>
        private static MarketPhase GetUsPhase(DateTime time)
        {
            var et = TimeZoneInfo.ConvertTime(time, UsEastern);
            var m = Minute(et);
            if (et.DayOfWeek == DayOfWeek.Saturday)
            {
                return MarketPhase.Closed;
            }

            if (et.DayOfWeek == DayOfWeek.Sunday)
            {
                return m >= 1260 ? MarketPhase.Extended : MarketPhase.Closed;
            }

            if (InRange(m, 570, 960))
            {
                return MarketPhase.Open;
            }

            if ((et.DayOfWeek == DayOfWeek.Friday && m >= 1200) || InRange(m, 1200, 1260))
            {
                return MarketPhase.Closed;
            }

            return MarketPhase.Extended;
        }

        /// <summary>
        /// 取得 A股的状态文字。
        /// </summary>
        private static string GetCnLabel(MarketPhase phase, DateTime time)
        {
            var m = Minute(time);
            if (phase == MarketPhase.Open)
            {
                return "交易中";
            }

            if (phase == MarketPhase.Extended)
            {
                return m < 570 ? "开盘竞价" : "收盘竞价";
            }

            if (!IsWeekend(time) && InRange(m, 690, 780))
            {
                return "午间休市";
            }

            return IsWeekend(time) ? "周末休市" : "已收盘";
        }

        /// <summary>
        /// 取得港股的状态文字。
        /// </summary>
        private static string GetHkLabel(MarketPhase phase, DateTime time)
        {
            var m = Minute(time);
            if (phase == MarketPhase.Open)
            {
                return "交易中";
            }

            if (phase == MarketPhase.Extended)
            {
                return m < 570 ? "开盘竞价" : "收盘竞价";
            }

            if (!IsWeekend(time) && InRange(m, 720, 780))
            {
                return "午间休市";
            }

            return IsWeekend(time) ? "周末休市" : "已收盘";
        }

        /// <summary>
        /// 取得美股的状态文字，参数为美东时间。
        /// </summary>
        private static string GetUsLabel(MarketPhase phase, DateTime et)
        {
            if (phase == MarketPhase.Open)
            {
                return "交易中";
            }

            if (phase == MarketPhase.Extended)
            {
                // 16:00–20:00 是当日常规时段之后的盘后交易；
                // 21:00 至次日 9:30（含隔夜时段）是下一个交易日开盘之前的盘前交易
                return InRange(Minute(et), 960, 1200) ? "盘后交易" : "盘前交易";
            }

            var weekend = et.DayOfWeek == DayOfWeek.Saturday || et.DayOfWeek == DayOfWeek.Sunday ||
                          (et.DayOfWeek == DayOfWeek.Friday && Minute(et) >= 1200);
            return weekend ? "周末休市" : "休市";
        }

        /// <summary>
        /// 判断是否为周六或周日。
        /// </summary>
        private static bool IsWeekend(DateTime time)
        {
            return time.DayOfWeek == DayOfWeek.Saturday || time.DayOfWeek == DayOfWeek.Sunday;
        }

        /// <summary>
        /// 取得一天中的分钟数（0–1439）。
        /// </summary>
        private static int Minute(DateTime time)
        {
            return time.Hour * 60 + time.Minute;
        }

        /// <summary>
        /// 判断分钟数是否落在 [from, to) 区间内。
        /// </summary>
        private static bool InRange(int minutes, int from, int to)
        {
            return minutes >= from && minutes < to;
        }
    }

    public sealed class WatchItem
    {
        public string Code { get; set; } = string.Empty;
        public int Market { get; set; }
        public string Name { get; set; } = string.Empty;
        public string EastSecid { get; set; } = string.Empty;

        /// <summary>是否参与悬浮轮播条的轮播；默认加入（旧数据文件没有该字段时同样为 true）。</summary>
        public bool ShowInStrip { get; set; } = true;

        [JsonIgnore]
        public string Secid
        {
            get
            {
                if (Market == 2) return "hk." + Code;
                if (Market == 3) return "us." + Code;
                return Market + "." + Code;
            }
        }

        [JsonIgnore]
        public string DisplayCode
        {
            get
            {
                if (Market == 1) return "SH" + Code;
                if (Market == 0) return "SZ" + Code;
                if (Market == 2) return "HK" + Code;
                if (Market == 3) return "US" + Code;
                return Code;
            }
        }
    }

    public sealed class Quote
    {
        public string Secid { get; set; } = string.Empty;
        public string Code { get; set; } = string.Empty;
        public int Market { get; set; }
        public string Name { get; set; } = string.Empty;
        public double Price { get; set; }
        public double Change { get; set; }
        public double ChangePercent { get; set; }
        public double Open { get; set; }
        public double High { get; set; }
        public double Low { get; set; }
        public double PrevClose { get; set; }
        public double Volume { get; set; }
        public double Amount { get; set; }
        public bool IsIndex { get; set; }
    }

    public sealed class TrendPoint
    {
        public string Time { get; set; } = string.Empty;
        public double Price { get; set; }

        /// <summary>成交量，单位：手。</summary>
        public double Volume { get; set; }

        /// <summary>成交额，单位：元。</summary>
        public double Amount { get; set; }
    }

    public sealed class Spark
    {
        public double PrevClose { get; set; }
        public List<double> Points { get; set; } = new List<double>();
    }

    public sealed class KlinePoint
    {
        public string Date { get; set; } = string.Empty;
        public double Open { get; set; }
        public double Close { get; set; }
        public double High { get; set; }
        public double Low { get; set; }
        public double Volume { get; set; }
    }

    public sealed class StripQuote
    {
        public string Name { get; set; } = string.Empty;
        public double Price { get; set; }
        public double ChangePercent { get; set; }
        public double PrevClose { get; set; }
        public List<double> Spark { get; set; } = new List<double>();
    }

    public sealed class StripSnapshot
    {
        public string WeatherCity { get; set; } = string.Empty;
        public string WeatherText { get; set; } = string.Empty;
        public double WeatherTemp { get; set; }
        public List<StripQuote> Items { get; set; } = new List<StripQuote>();

        /// <summary>没有可轮播的个股时显示的占位文字；为空表示使用默认的「暂无自选股」。</summary>
        public string Placeholder { get; set; } = string.Empty;
    }

    public sealed class StripSettings
    {
        /// <summary>轮播切换间隔的默认值（秒），即加入设置功能之前悬浮条使用的固定间隔。</summary>
        public const int DefaultRotateSeconds = 5;
        /// <summary>轮播切换间隔允许的最小值（秒），同时也是行情价格刷新间隔的最小值。</summary>
        public const int MinRotateSeconds = 2;
        /// <summary>轮播切换间隔允许的最大值（秒）。</summary>
        public const int MaxRotateSeconds = 3600;

        /// <summary>迷你走势（K 线）刷新间隔的默认值（秒）。</summary>
        public const int DefaultSparkSeconds = 30;
        /// <summary>迷你走势刷新间隔允许的最小值（秒）。</summary>
        public const int MinSparkSeconds = 30;
        /// <summary>迷你走势刷新间隔允许的最大值（秒）。</summary>
        public const int MaxSparkSeconds = 3600;

        public bool Enabled { get; set; }
        public bool Topmost { get; set; } = true;
        /// <summary>是否按每天 09:00–16:00 的时段自动置顶：16:00 自动取消置顶，次日 09:00 自动恢复；
        /// 默认开启。关闭后由「悬浮轮播条置顶」菜单项手动控制。</summary>
        public bool AutoTopmost { get; set; } = true;
        /// <summary>手动选择时悬浮轮播条是否使用深色风格；默认 false 即浅色风格（与面板一致）。
        /// FollowSun 为 true 时该项不生效，由日出、日落时间决定。</summary>
        public bool Dark { get; set; }
        /// <summary>是否跟随日出、日落自动切换风格（日出后浅色，日落后深色）；默认 false。</summary>
        public bool FollowSun { get; set; }
        /// <summary>参与悬浮条轮播的顶部指数（面板顶部指数列表中勾选了轮播的指数）；为空表示指数都不轮播。</summary>
        public List<string> StripIndices { get; set; } = new List<string>();
        /// <summary>轮播切换间隔（秒），同时决定行情价格刷新间隔；默认 5 秒（旧数据文件没有该字段时同样为 5 秒）。</summary>
        public int RotateSeconds { get; set; } = DefaultRotateSeconds;
        /// <summary>迷你走势（K 线）刷新间隔（秒），默认 30 秒（旧数据文件没有该字段时同样为 30 秒）。</summary>
        public int SparkSeconds { get; set; } = DefaultSparkSeconds;
        public double Left { get; set; } = -1;
        public double Top { get; set; } = -1;

        /// <summary>
        /// 把轮播切换间隔限制在允许的范围内：超过最大值时取最大值；
        /// 小于最小值（数据文件被手改等情况）时取最小值，避免保存的非法值让悬浮条过快切换。
        /// </summary>
        /// <param name="seconds">要规范化的间隔（秒）。</param>
        /// <returns>允许范围内的间隔（秒）。</returns>
        public static int NormalizeRotateSeconds(int seconds)
        {
            if (seconds < MinRotateSeconds)
            {
                return MinRotateSeconds;
            }

            return seconds > MaxRotateSeconds ? MaxRotateSeconds : seconds;
        }

        /// <summary>
        /// 把迷你走势刷新间隔限制在允许的范围内：超过最大值时取最大值；
        /// 小于最小值时取最小允许值 30 秒，避免请求过于频繁。
        /// </summary>
        /// <param name="seconds">要规范化的间隔（秒）。</param>
        /// <returns>允许范围内的间隔（秒）。</returns>
        public static int NormalizeSparkSeconds(int seconds)
        {
            if (seconds < MinSparkSeconds)
            {
                return MinSparkSeconds;
            }

            return seconds > MaxSparkSeconds ? MaxSparkSeconds : seconds;
        }
    }

    /// <summary>
    /// 日出、日落时间计算：按北京的经纬度在本地算出某一天的日出、日落时刻，并判断某一时刻是否在白天。
    /// 全程本地计算，不访问网络。
    /// </summary>
    public static class SunSchedule
    {
        /// <summary>日出、日落时太阳中心低于地平线的角度（已计入大气折射和太阳视半径）。</summary>
        private const double ZenithDegrees = 90.8333;

        /// <summary>
        /// 判断指定时刻是否在白天，即日出之后、日落之前。
        /// </summary>
        /// <param name="time">要判断的本地时间。</param>
        /// <returns>在白天返回 true，否则（夜间）返回 false。</returns>
        public static bool IsDaytime(DateTime time)
        {
            GetSunTimes(time.Date, out var sunrise, out var sunset);
            return time >= sunrise && time < sunset;
        }

        /// <summary>
        /// 计算北京在某一天的日出、日落时刻。
        /// </summary>
        /// <param name="date">要计算的日期，只用到年、月、日。</param>
        /// <param name="sunrise">返回日出时刻（本地时间）。</param>
        /// <param name="sunset">返回日落时刻（本地时间）。</param>
        public static void GetSunTimes(DateTime date, out DateTime sunrise, out DateTime sunset)
        {
            var longitudeHour = WeatherClient.BeijingLongitude / 15;
            sunrise = date.AddMinutes(CalcLocalMinutes(date, longitudeHour, true));
            sunset = date.AddMinutes(CalcLocalMinutes(date, longitudeHour, false));
        }

        /// <summary>
        /// 用《Almanac for Computers》的太阳升落公式计算日出（或日落）时刻，精度约 1 分钟。
        /// </summary>
        /// <param name="date">要计算的日期。</param>
        /// <param name="longitudeHour">北京经度换算成的小时数（东经为正）。</param>
        /// <param name="rising">true 计算日出，false 计算日落。</param>
        /// <returns>日出（或日落）距当天 0 点的分钟数（本地时间）。</returns>
        private static double CalcLocalMinutes(DateTime date, double longitudeHour, bool rising)
        {
            var latitude = DegreesToRadians(WeatherClient.BeijingLatitude);

            // 以当地时间的 6 点（日出）/ 18 点（日落）为初值，换算成从 1 月 1 日起算的天数
            var t = date.DayOfYear + ((rising ? 6 : 18) - longitudeHour) / 24;

            // 太阳平近点角和真黄经
            var meanAnomaly = DegreesToRadians(0.9856 * t - 3.289);
            var longitude = meanAnomaly +
                            DegreesToRadians(1.916 * Math.Sin(meanAnomaly)) +
                            DegreesToRadians(0.020 * Math.Sin(2 * meanAnomaly)) +
                            DegreesToRadians(282.634);

            // 太阳赤经（弧度）和赤纬；atan2 的结果在 -180°~180° 之间，要换算到 0°~360°
            var sinLongitude = Math.Sin(longitude);
            var rightAscension = Math.Atan2(sinLongitude * 0.91764, Math.Cos(longitude));
            if (rightAscension < 0)
            {
                rightAscension += 2 * Math.PI;
            }
            var sinDeclination = sinLongitude * 0.39782;
            var cosDeclination = Math.Sqrt(1 - sinDeclination * sinDeclination);

            // 太阳时角：acos 得到的是下午的时角，日落直接使用，日出用 360° 减去它换算成上午的时角
            var cosHourAngle = (Math.Cos(DegreesToRadians(ZenithDegrees)) - sinDeclination * Math.Sin(latitude)) /
                               (cosDeclination * Math.Cos(latitude));
            var hourAngle = Math.Acos(cosHourAngle);
            if (rising)
            {
                hourAngle = 2 * Math.PI - hourAngle;
            }

            // 地方平时（小时）= 时角 + 赤经 - 均时差项，再按经度和时区换算成本地时间；
            // 结果可能是负数（相当于落到了前一天），按 24 小时取模回到当天
            var hoursPerRadian = 12 / Math.PI;
            var localHours = (hourAngle + rightAscension) * hoursPerRadian - 0.06571 * t - 6.622 - longitudeHour +
                             TimeZoneInfo.Local.GetUtcOffset(date).TotalHours;
            var minutes = localHours * 60 % 1440;
            return minutes < 0 ? minutes + 1440 : minutes;
        }

        /// <summary>
        /// 角度转弧度。
        /// </summary>
        /// <param name="degrees">角度值。</param>
        /// <returns>对应的弧度值。</returns>
        private static double DegreesToRadians(double degrees)
        {
            return degrees * Math.PI / 180;
        }
    }

    /// <summary>
    /// 悬浮轮播条自动置顶时段：每天 09:00 起自动置顶，16:00 起自动取消置顶。
    /// 全程本地计算，不访问网络。
    /// </summary>
    public static class StripTopmostSchedule
    {
        /// <summary>自动置顶开始的时刻（小时，含），即每天 09:00。</summary>
        public const int StartHour = 9;

        /// <summary>自动取消置顶的时刻（小时，不含），即每天 16:00。</summary>
        public const int EndHour = 16;

        /// <summary>
        /// 判断指定时刻是否处于自动置顶时段，即每天 09:00–16:00。
        /// </summary>
        /// <param name="time">要判断的本地时间。</param>
        /// <returns>在自动置顶时段内返回 true，否则返回 false。</returns>
        public static bool IsActive(DateTime time)
        {
            return time.Hour >= StartHour && time.Hour < EndHour;
        }
    }

    public sealed class HourlyWeather
    {
        public string Time { get; set; } = string.Empty;
        public double Temp { get; set; }
        public int Code { get; set; }
        public int PrecipProb { get; set; }
    }

    public sealed class DailyWeather
    {
        public string Date { get; set; } = string.Empty;
        public string Weekday { get; set; } = string.Empty;
        public int Code { get; set; }
        public double Max { get; set; }
        public double Min { get; set; }
    }

    public sealed class WeatherSnapshot
    {
        public string City { get; set; } = "北京";
        public double Temp { get; set; }
        public double FeelsLike { get; set; }
        public int Humidity { get; set; }
        public double WindSpeed { get; set; }
        public int WeatherCode { get; set; }
        public string Text { get; set; } = string.Empty;
        public bool IsDay { get; set; } = true;
        public int PrecipProb { get; set; }
        public string Sunrise { get; set; } = string.Empty;
        public string Sunset { get; set; } = string.Empty;
        public int Aqi { get; set; }
        public string AqiText { get; set; } = string.Empty;
        public double Pm25 { get; set; }
        public List<HourlyWeather> Hourly { get; set; } = new List<HourlyWeather>();
        public List<DailyWeather> Daily { get; set; } = new List<DailyWeather>();
        public DateTime UpdatedAt { get; set; }
    }

    public static class KlineCacheStore
    {
        public static string PathFor(string secid, string period)
        {
            var safe = (secid ?? string.Empty).Replace('.', '_').Replace('/', '_').Replace('\\', '_');
            return Path.Combine(AppPaths.KlineCacheDir, safe + "_" + (period ?? "day") + ".json");
        }

        public static List<KlinePoint> Load(string secid, string period)
        {
            try
            {
                var path = PathFor(secid, period);
                if (!File.Exists(path))
                {
                    return new List<KlinePoint>();
                }

                var points = JsonConvert.DeserializeObject<List<KlinePoint>>(
                    File.ReadAllText(path), JsonDefaults.Settings);
                return points ?? new List<KlinePoint>();
            }
            catch (Exception ex)
            {
                AppPaths.Log("kline cache load: " + ex.Message);
                return new List<KlinePoint>();
            }
        }

        public static bool IsFresh(string secid, string period, TimeSpan ttl)
        {
            var path = PathFor(secid, period);
            return File.Exists(path) && DateTime.Now - File.GetLastWriteTime(path) < ttl;
        }

        public static void Save(string secid, string period, List<KlinePoint> points)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.KlineCacheDir);
                AppPaths.AtomicWriteAllText(
                    PathFor(secid, period),
                    JsonConvert.SerializeObject(points, JsonDefaults.Settings));
            }
            catch (Exception ex)
            {
                AppPaths.Log("kline cache save: " + ex.Message);
            }
        }

        public static void Delete(string secid)
        {
            try
            {
                var safe = (secid ?? string.Empty).Replace('.', '_').Replace('/', '_').Replace('\\', '_');
                if (!Directory.Exists(AppPaths.KlineCacheDir))
                {
                    return;
                }

                foreach (var file in Directory.GetFiles(AppPaths.KlineCacheDir, safe + "_*.json"))
                {
                    File.Delete(file);
                }
            }
            catch (Exception ex)
            {
                AppPaths.Log("kline cache delete: " + ex.Message);
            }
        }
    }

    public static class WeatherCodes
    {
        public static string Describe(int code)
        {
            switch (code)
            {
                case 0: return "晴";
                case 1: return "晴间多云";
                case 2: return "多云";
                case 3: return "阴";
                case 45:
                case 48: return "雾";
                case 51:
                case 53:
                case 55: return "毛毛雨";
                case 56:
                case 57: return "冻雨";
                case 61:
                case 63:
                case 65: return "雨";
                case 66:
                case 67: return "冻雨";
                case 71:
                case 73:
                case 75: return "雪";
                case 77: return "雪粒";
                case 80:
                case 81:
                case 82: return "阵雨";
                case 85:
                case 86: return "阵雪";
                case 95: return "雷雨";
                case 96:
                case 99: return "雷暴冰雹";
                default: return "多云";
            }
        }

        public static string AqiText(int aqi)
        {
            if (aqi <= 0) return "--";
            if (aqi <= 50) return "优";
            if (aqi <= 100) return "良";
            if (aqi <= 150) return "轻度污染";
            if (aqi <= 200) return "中度污染";
            if (aqi <= 300) return "重度污染";
            return "严重污染";
        }
    }
}
