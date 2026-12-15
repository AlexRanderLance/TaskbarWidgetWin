using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace TaskbarWidget.App.Data
{
    /// <summary>
    /// 检索结果：代码、所属市场、名称等；市场编号与自选股一致（0 深市、1 沪市、2 港股、3 美股）。
    /// </summary>
    public sealed class SearchItem
    {
        public string Code { get; set; } = string.Empty;
        public int Market { get; set; }
        public string Name { get; set; } = string.Empty;
        public string TypeName { get; set; } = string.Empty;
        public string EastSecid { get; set; } = string.Empty;

        /// <summary>是否为指数。</summary>
        public bool IsIndex { get; set; }

        /// <summary>是否为面板顶部指数列表中的指数；这些指数已在顶部显示，不能再加入自选股。</summary>
        public bool InTopIndexList { get; set; }
    }

    public sealed class EastmoneyClient
    {
        private const string PushHost = "https://push2.eastmoney.com";
        private const string PushHistoryHost = "https://push2his.eastmoney.com";
        private const string SuggestToken = "D43BF722C8E33BDC906FB84D85E326E8";

        private readonly HttpClient _http;

        public EastmoneyClient()
        {
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                UseProxy = false
            };
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
            _http.DefaultRequestHeaders.Referrer = new Uri("https://quote.eastmoney.com/");
        }

        public async Task<List<Quote>> GetQuotesAsync(
            IEnumerable<string> secids,
            ISet<string> indexSecids,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            var ids = secids.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToList();
            var quotes = new List<Quote>();
            if (ids.Count == 0)
            {
                return quotes;
            }

            var url = PushHost + "/api/qt/ulist.np/get" +
                      "?fltt=2&invt=2&ut=fa5fd1943c7b386f172d6893dbfba10b" +
                      "&fields=f2,f3,f4,f5,f6,f12,f13,f14,f15,f16,f17,f18" +
                      "&secids=" + string.Join(",", ids);

            using (var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var root = JObject.Parse(json);
                var diff = root["data"]?["diff"];
                if (diff == null)
                {
                    return quotes;
                }

                IEnumerable<JToken> items;
                if (diff is JArray array)
                {
                    items = array.Children();
                }
                else if (diff is JObject obj)
                {
                    items = obj.Properties().Select(property => property.Value);
                }
                else
                {
                    return quotes;
                }

                foreach (var item in items)
                {
                    var code = Text(item, "f12");
                    var market = (int)Number(item, "f13");
                    if (string.IsNullOrEmpty(code))
                    {
                        continue;
                    }

                    var secid = market + "." + code;
                    quotes.Add(new Quote
                    {
                        Secid = secid,
                        Code = code,
                        Market = market,
                        Name = Text(item, "f14"),
                        Price = Number(item, "f2"),
                        ChangePercent = Number(item, "f3"),
                        Change = Number(item, "f4"),
                        Volume = Number(item, "f5"),
                        Amount = Number(item, "f6"),
                        High = Number(item, "f15"),
                        Low = Number(item, "f16"),
                        Open = Number(item, "f17"),
                        PrevClose = Number(item, "f18"),
                        IsIndex = indexSecids.Contains(secid)
                    });
                }
            }

            return quotes;
        }

        public async Task<TrendResult> GetTrendsAsync(string secid, CancellationToken cancellationToken = default(CancellationToken))
        {
            var result = new TrendResult();
            var url = PushHost + "/api/qt/stock/trends2/get" +
                      "?secid=" + Uri.EscapeDataString(ToKlineSecid(secid)) +
                      "&fields1=f1,f2,f3,f4,f5,f6,f7,f8,f9,f10,f11,f12,f13" +
                      "&fields2=f51,f53,f56,f57,f58&iscr=0&iscca=0&ndays=1" +
                      "&ut=fa5fd1943c7b386f172d6893dbfba10b";

            using (var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var root = JObject.Parse(json);
                var data = root["data"] as JObject;
                if (data == null)
                {
                    return result;
                }

                result.PrevClose = Number(data, "preClose");
                var trends = data["trends"] as JArray;
                if (trends == null)
                {
                    return result;
                }

                foreach (var element in trends)
                {
                    var raw = element.Type == JTokenType.String ? element.Value<string>() : null;
                    if (string.IsNullOrEmpty(raw))
                    {
                        continue;
                    }

                    var parts = raw.Split(',');
                    if (parts.Length < 2 ||
                        !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var price) ||
                        price <= 0)
                    {
                        continue;
                    }

                    var time = parts[0];
                    var space = time.IndexOf(' ');
                    if (space >= 0 && space + 1 < time.Length)
                    {
                        time = time.Substring(space + 1);
                    }

                    // trends2 行格式：时间,收盘价,成交量(手),成交额(元),均价
                    result.Points.Add(new TrendPoint
                    {
                        Time = time,
                        Price = price,
                        Volume = parts.Length > 2 ? ParseDouble(parts[2]) : 0,
                        Amount = parts.Length > 3 ? ParseDouble(parts[3]) : 0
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
            var points = new List<KlinePoint>();
            var klt = period == "week" ? "102" : (period == "month" || period == "year") ? "103" : "101";
            var eastSecid = ToKlineSecid(secid);
            var url = PushHistoryHost + "/api/qt/stock/kline/get?secid=" + Uri.EscapeDataString(eastSecid) +
                      "&klt=" + klt + "&fqt=0&lmt=1000000&beg=0&end=20500101" +
                      "&fields1=f1,f2,f3,f4,f5,f6" +
                      "&fields2=f51,f52,f53,f54,f55,f56" +
                      "&ut=fa5fd1943c7b386f172d6893dbfba10b";

            using (var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var root = JObject.Parse(json);
                var rows = root["data"]?["klines"] as JArray;
                if (rows == null)
                {
                    return points;
                }

                foreach (var row in rows)
                {
                    var raw = row.Type == JTokenType.String ? row.Value<string>() : null;
                    if (string.IsNullOrEmpty(raw))
                    {
                        continue;
                    }

                    var parts = raw.Split(',');
                    if (parts.Length < 6)
                    {
                        continue;
                    }

                    var open = ParseDouble(parts[1]);
                    var close = ParseDouble(parts[2]);
                    var high = ParseDouble(parts[3]);
                    var low = ParseDouble(parts[4]);
                    var volume = ParseDouble(parts[5]);
                    if (open <= 0 || close <= 0 || high <= 0 || low <= 0)
                    {
                        continue;
                    }

                    points.Add(new KlinePoint
                    {
                        Date = parts[0],
                        Open = open,
                        Close = close,
                        High = high,
                        Low = low,
                        Volume = volume
                    });
                }
            }

            if (period == "year")
            {
                return AggregateYear(points);
            }

            return points;
        }

        /// <summary>
        /// 把行情使用的标的代码换算成东方财富的代码。沪深标的两者相同；港股、美股在东财使用各自的市场编号；
        /// 顶部指数中的港股、美股指数在东财归在 100 号市场下，代码也不同（如 us.IXIC 对应 100.NDX）。
        /// 分时和 K 线接口共用这一换算。
        /// </summary>
        /// <param name="secid">行情使用的标的代码，如 1.600519、hk.00700、us.IXIC。</param>
        /// <returns>东方财富的代码。</returns>
        internal static string ToKlineSecid(string secid)
        {
            switch (secid)
            {
                case "hk.HSI": return "100.HSI";
                case "hk.HSTECH": return "100.HSTECH";
                case "us.IXIC": return "100.NDX";
                case "us.INX": return "100.SPX";
            }

            if (secid.StartsWith("hk.", StringComparison.Ordinal))
            {
                return "116." + secid.Substring(3);
            }

            if (secid.StartsWith("us.", StringComparison.Ordinal))
            {
                return "105." + secid.Substring(3);
            }

            return secid;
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

        private static double ParseDouble(string value)
        {
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : 0;
        }

        public async Task<List<SearchItem>> SearchAsync(string query, CancellationToken cancellationToken = default(CancellationToken))
        {
            var results = new List<SearchItem>();
            if (string.IsNullOrWhiteSpace(query))
            {
                return results;
            }

            var url = "https://searchapi.eastmoney.com/api/suggest/get" +
                      "?input=" + Uri.EscapeDataString(query.Trim()) +
                      "&type=14&token=" + SuggestToken + "&count=12";

            using (var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var root = JObject.Parse(json);
                var table = root["QuotationCodeTable"] as JObject;
                var data = table?["Data"] as JArray;
                if (data == null)
                {
                    return results;
                }

                foreach (var item in data)
                {
                    var code = Text(item, "Code").Trim();
                    var marketText = Text(item, "MktNum");
                    var typeName = Text(item, "SecurityTypeName");
                    if (string.IsNullOrEmpty(code) ||
                        !int.TryParse(marketText, out var market) ||
                        typeName.Contains("板块") ||
                        typeName.Contains("三板"))
                    {
                        continue;
                    }

                    var isIndex = typeName.Contains("指数");
                    int internalMarket;
                    if (market == 0 || market == 1)
                    {
                        if (code.Length != 6 || !code.All(char.IsDigit))
                        {
                            continue;
                        }

                        internalMarket = market;
                    }
                    else if (market == 116)
                    {
                        if (code.Length < 4 || code.Length > 5 || !code.All(char.IsDigit))
                        {
                            continue;
                        }

                        internalMarket = 2;
                    }
                    else if (market == 105 || market == 106 || market == 107)
                    {
                        internalMarket = 3;
                    }
                    else if (isIndex && market == 100)
                    {
                        // 东财把港股、美股以及其他市场的指数都归在 100 号市场下，代码为字母：
                        // 恒生系列指数（HS 开头）归入港股，其余（纳斯达克、标普、道琼斯等）归入美股
                        internalMarket = code.StartsWith("HS", StringComparison.OrdinalIgnoreCase) ? 2 : 3;
                        if (code.Equals("DJIA", StringComparison.OrdinalIgnoreCase))
                        {
                            // 东财的道琼斯代码是 DJIA，行情接口（腾讯）使用 DJI
                            code = "DJI";
                        }
                    }
                    else
                    {
                        continue;
                    }

                    var eastSecid = Text(item, "QuoteID");
                    if (string.IsNullOrEmpty(eastSecid))
                    {
                        eastSecid = market + "." + code;
                    }

                    var name = Text(item, "Name");
                    // 同一个指数可能在沪深两个市场下各有一条（如沪深 300：1.000300 和 0.399300），只保留第一条
                    if (results.Any(r => r.Market == internalMarket && r.Code == code) ||
                        (isIndex && results.Any(r => r.IsIndex && r.Name == name)))
                    {
                        continue;
                    }

                    results.Add(new SearchItem
                    {
                        Code = code,
                        Market = internalMarket,
                        Name = name,
                        TypeName = typeName,
                        EastSecid = eastSecid,
                        IsIndex = isIndex
                    });
                }
            }

            return results;
        }

        private static double Number(JToken element, string name)
        {
            var value = element?[name];
            if (value == null || value.Type == JTokenType.Null)
            {
                return 0;
            }

            if (value.Type == JTokenType.Float || value.Type == JTokenType.Integer)
            {
                return value.Value<double>();
            }

            return double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : 0;
        }

        private static string Text(JToken element, string name)
        {
            var value = element?[name];
            if (value == null || value.Type == JTokenType.Null)
            {
                return string.Empty;
            }

            return value.ToString();
        }

        public void Dispose()
        {
            _http.Dispose();
        }
    }

    public sealed class TrendResult
    {
        public double PrevClose { get; set; }
        public List<TrendPoint> Points { get; } = new List<TrendPoint>();
    }
}
