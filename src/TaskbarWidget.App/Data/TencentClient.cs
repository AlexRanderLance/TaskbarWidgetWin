using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace TaskbarWidget.App.Data
{
    public sealed class TencentClient
    {
        private static readonly Encoding Gbk = Encoding.GetEncoding("GBK");

        /// <summary>分时接口的一个接入主机：同一接口在不同域名下的入口</summary>
        public sealed class TrendHost
        {
            /// <summary>主机名称，用于界面提示和日志</summary>
            public string Name { get; private set; }

            /// <summary>请求地址前缀，使用时在其后拼接标的代码</summary>
            public string Url { get; private set; }

            /// <summary>创建接入主机</summary>
            public TrendHost(string name, string url)
            {
                Name = name;
                Url = url;
            }
        }

        /// <summary>分时接口的接入主机，依次尝试：前一个请求失败时再试下一个</summary>
        public static readonly TrendHost[] TrendHosts =
        {
            new TrendHost("web.ifzq.gtimg.cn", "https://web.ifzq.gtimg.cn/appstock/app/minute/query?code="),
            new TrendHost("ifzq.gtimg.cn", "https://ifzq.gtimg.cn/appstock/app/minute/query?code="),
            new TrendHost("proxy.finance.qq.com", "https://proxy.finance.qq.com/ifzqgtimg/appstock/app/minute/query?code=")
        };

        private readonly HttpClient _http;

        public TencentClient()
        {
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                UseProxy = false
            };
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        }

        public async Task<List<Quote>> GetQuotesAsync(
            IEnumerable<string> secids,
            ISet<string> indexSecids,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            var codes = secids
                .Select(ToTencentCode)
                .Where(code => !string.IsNullOrEmpty(code))
                .Distinct()
                .ToList();

            var quotes = new List<Quote>();
            if (codes.Count == 0)
            {
                return quotes;
            }

            var url = "https://qt.gtimg.cn/q=" + string.Join(",", codes);
            using (var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                var text = Gbk.GetString(bytes);

                foreach (var line in text.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var trimmed = line.Trim();
                    var equals = trimmed.IndexOf('=');
                    if (equals <= 0)
                    {
                        continue;
                    }

                    var key = trimmed.Substring(0, equals);
                    var raw = trimmed.Substring(equals + 1).Trim().Trim('"');
                    var fields = raw.Split('~');
                    if (fields.Length < 38)
                    {
                        continue;
                    }

                    var rawKey = key.StartsWith("v_", StringComparison.OrdinalIgnoreCase)
                        ? key.Substring(2)
                        : key;
                    if (rawKey.Length < 4)
                    {
                        continue;
                    }

                    var prefix = rawKey.Substring(0, 2).ToLowerInvariant();
                    var code = rawKey.Substring(2);
                    int market;
                    string secid;
                    switch (prefix)
                    {
                        case "sh":
                            market = 1;
                            secid = "1." + code;
                            break;
                        case "sz":
                            market = 0;
                            secid = "0." + code;
                            break;
                        case "hk":
                            market = 2;
                            secid = "hk." + code;
                            break;
                        case "us":
                            market = 3;
                            code = code.TrimStart('.');
                            secid = "us." + code;
                            break;
                        default:
                            continue;
                    }

                    if (string.IsNullOrEmpty(code))
                    {
                        continue;
                    }

                    quotes.Add(new Quote
                    {
                        Secid = secid,
                        Code = code,
                        Market = market,
                        Name = fields[1],
                        Price = ParseDouble(fields[3]),
                        PrevClose = ParseDouble(fields[4]),
                        Open = ParseDouble(fields[5]),
                        Change = ParseDouble(fields[31]),
                        ChangePercent = ParseDouble(fields[32]),
                        High = ParseDouble(fields[33]),
                        Low = ParseDouble(fields[34]),
                        Volume = ParseDouble(fields[36]),
                        Amount = ParseDouble(fields[37]) * 10000,
                        IsIndex = indexSecids.Contains(secid)
                    });
                }
            }

            return quotes;
        }

        /// <summary>从指定序号的接入主机获取当日分时数据；请求失败时抛出异常，由调用方改试其他主机</summary>
        /// <param name="secid">标的代码，如 1.688825、0.300672、hk.01810</param>
        /// <param name="hostIndex">接入主机在 TrendHosts 中的序号</param>
        public async Task<TrendResult> GetTrendsAsync(
            string secid,
            int hostIndex,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            var result = new TrendResult();
            var code = ToTencentCode(secid);
            if (string.IsNullOrEmpty(code))
            {
                return result;
            }

            var host = TrendHosts[Math.Max(0, Math.Min(hostIndex, TrendHosts.Length - 1))];
            var url = host.Url + Uri.EscapeDataString(code);
            using (var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var root = JObject.Parse(json);
                var data = root["data"] as JObject;
                var node = data?[code] as JObject;
                if (node == null)
                {
                    return result;
                }

                var qt = node["qt"]?[code] as JArray;
                if (qt != null && qt.Count > 4)
                {
                    result.PrevClose = ParseDouble(qt[4].ToString());
                }

                var minuteData = node["data"] as JObject;
                var rows = minuteData?["data"] as JArray;
                if (rows == null)
                {
                    return result;
                }

                var lastVolume = 0d;
                var lastAmount = 0d;
                foreach (var row in rows)
                {
                    if (row.Type != JTokenType.String)
                    {
                        continue;
                    }

                    var text = row.Value<string>();
                    if (string.IsNullOrEmpty(text))
                    {
                        continue;
                    }

                    var parts = text.Split(' ');
                    if (parts.Length < 2 || parts[0].Length != 4)
                    {
                        continue;
                    }

                    var price = ParseDouble(parts[1]);
                    if (price <= 0)
                    {
                        continue;
                    }

                    // 腾讯分时返回当日累计成交量、成交额，这里换算为每分钟增量
                    var totalVolume = parts.Length > 2 ? ParseDouble(parts[2]) : 0;
                    var totalAmount = parts.Length > 3 ? ParseDouble(parts[3]) : 0;
                    var volume = Math.Max(0, totalVolume - lastVolume);
                    var amount = Math.Max(0, totalAmount - lastAmount);
                    lastVolume = totalVolume;
                    lastAmount = totalAmount;

                    // 分时行格式：时间 价格 累计成交量(手) 累计成交额(元)
                    result.Points.Add(new TrendPoint
                    {
                        Time = parts[0].Substring(0, 2) + ":" + parts[0].Substring(2, 2),
                        Price = price,
                        Volume = volume,
                        Amount = amount
                    });
                }
            }

            return result;
        }

        public async Task<List<KlinePoint>> GetKlineAsync(
            string secid,
            string period,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            var code = ToTencentCode(secid);
            if (string.IsNullOrEmpty(code))
            {
                return new List<KlinePoint>();
            }

            var tenor = period == "week" ? "week" : (period == "month" || period == "year") ? "month" : "day";
            var maxPages = period == "day" ? 15 : period == "week" ? 3 : 1;
            var byDate = new Dictionary<string, KlinePoint>(StringComparer.Ordinal);
            var end = string.Empty;
            var previousEarliest = string.Empty;

            for (var page = 0; page < maxPages; page++)
            {
                var url = "https://web.ifzq.gtimg.cn/appstock/app/fqkline/get?param=" +
                          Uri.EscapeDataString(code + "," + tenor + ",," + end + ",640,");
                try
                {
                    using (var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false))
                    {
                        response.EnsureSuccessStatusCode();
                        var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        var root = JObject.Parse(json);
                        var node = root["data"]?[code] as JObject;
                        var rows = node?[tenor] as JArray;
                        if (rows == null || rows.Count == 0)
                        {
                            break;
                        }

                        var earliest = string.Empty;
                        foreach (var row in rows)
                        {
                            if (!(row is JArray values) || values.Count < 6)
                            {
                                continue;
                            }

                            var open = ParseDouble(values[1].ToString());
                            var close = ParseDouble(values[2].ToString());
                            var high = ParseDouble(values[3].ToString());
                            var low = ParseDouble(values[4].ToString());
                            var volume = ParseDouble(values[5].ToString());
                            if (open <= 0 || close <= 0 || high <= 0 || low <= 0)
                            {
                                continue;
                            }

                            var date = values[0].ToString();
                            if (date.Length >= 10)
                            {
                                date = date.Substring(0, 10);
                            }

                            if (!byDate.ContainsKey(date))
                            {
                                byDate[date] = new KlinePoint
                                {
                                    Date = date,
                                    Open = open,
                                    Close = close,
                                    High = high,
                                    Low = low,
                                    Volume = volume
                                };
                            }

                            if (string.IsNullOrEmpty(earliest) ||
                                string.CompareOrdinal(date, earliest) < 0)
                            {
                                earliest = date;
                            }
                        }

                        if (rows.Count < 640 || string.IsNullOrEmpty(earliest) ||
                            string.Equals(earliest, previousEarliest, StringComparison.Ordinal))
                        {
                            break;
                        }

                        previousEarliest = earliest;
                        if (!DateTime.TryParse(earliest, CultureInfo.InvariantCulture,
                                DateTimeStyles.None, out var earliestDate))
                        {
                            break;
                        }

                        end = earliestDate.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                        if (string.CompareOrdinal(end, "1990-01-01") < 0)
                        {
                            break;
                        }
                    }
                }
                catch (Exception ex)
                {
                    AppPaths.Log("tencent kline page: " + ex.Message);
                    break;
                }
            }

            var points = byDate.Values
                .OrderBy(point => point.Date, StringComparer.Ordinal)
                .ToList();

            if (period == "year")
            {
                return AggregateYear(points);
            }

            return points;
        }

        private static List<KlinePoint> AggregateYear(List<KlinePoint> months)
        {
            return months
                .GroupBy(point => point.Date.Length >= 4 ? point.Date.Substring(0, 4) : point.Date)
                .OrderBy(group => group.Key)
                .Select(group =>
                {
                    var ordered = group.OrderBy(point => point.Date).ToList();
                    return new KlinePoint
                    {
                        Date = group.Key,
                        Open = ordered.First().Open,
                        Close = ordered.Last().Close,
                        High = ordered.Max(point => point.High),
                        Low = ordered.Min(point => point.Low),
                        Volume = ordered.Sum(point => point.Volume)
                    };
                })
                .ToList();
        }

        public static string ToTencentCode(string secid)
        {
            if (string.IsNullOrWhiteSpace(secid))
            {
                return string.Empty;
            }

            var dot = secid.IndexOf('.');
            if (dot <= 0 || dot + 1 >= secid.Length)
            {
                return string.Empty;
            }

            var market = secid.Substring(0, dot);
            var code = secid.Substring(dot + 1).TrimStart('.');
            switch (market)
            {
                case "1": return "sh" + code;
                case "0": return "sz" + code;
                case "hk": return "hk" + code;
                case "us": return "us" + code;
                default: return string.Empty;
            }
        }

        private static double ParseDouble(string value)
        {
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : 0;
        }

        public void Dispose()
        {
            _http.Dispose();
        }
    }
}
