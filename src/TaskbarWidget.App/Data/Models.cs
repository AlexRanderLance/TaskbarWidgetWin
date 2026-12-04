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
        public double Left { get; set; } = -1;
        public double Top { get; set; } = -1;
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
