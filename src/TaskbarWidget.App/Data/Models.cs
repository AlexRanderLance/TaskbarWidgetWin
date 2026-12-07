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

    public static class MarketHours
    {
        public static bool IsOpen(DateTime time)
        {
            if (time.DayOfWeek == DayOfWeek.Saturday || time.DayOfWeek == DayOfWeek.Sunday)
            {
                return false;
            }

            var t = time.TimeOfDay;
            return (t >= new TimeSpan(9, 30, 0) && t <= new TimeSpan(11, 30, 0)) ||
                   (t >= new TimeSpan(13, 0, 0) && t <= new TimeSpan(15, 0, 0));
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
        public bool Enabled { get; set; }
        public bool Topmost { get; set; } = true;
        /// <summary>手动选择时悬浮轮播条是否使用深色风格；默认 false 即浅色风格（与面板一致）。
        /// FollowSun 为 true 时该项不生效，由日出、日落时间决定。</summary>
        public bool Dark { get; set; }
        /// <summary>是否跟随日出、日落自动切换风格（日出后浅色，日落后深色）；默认 false。</summary>
        public bool FollowSun { get; set; }
        public double Left { get; set; } = -1;
        public double Top { get; set; } = -1;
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
