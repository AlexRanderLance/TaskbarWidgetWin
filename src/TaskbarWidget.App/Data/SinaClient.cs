// 文件名：SinaClient.cs
// 创建日期：2026-12-07
// 功能：新浪分时数据客户端，作为沪深市场分时数据的兜底来源（腾讯接口失败时使用）。
// 说明：固定直连，不读取系统代理；仅支持沪深市场，不支持港股、美股。
using System;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace TaskbarWidget.App.Data
{
    /// <summary>
    /// 新浪分时数据客户端：通过 1 分钟 K 线接口获取沪深市场标的的当日分时数据。
    /// </summary>
    public sealed class SinaClient
    {
        /// <summary>用于界面提示和日志的数据源名称</summary>
        public const string Name = "新浪（quotes.sina.cn）";

        private readonly HttpClient _http;

        /// <summary>创建客户端，固定直连</summary>
        public SinaClient()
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

        /// <summary>判断标的是否支持从新浪获取分时数据（仅沪深市场，代码以 0. 或 1. 开头）</summary>
        public static bool Supports(string secid)
        {
            return secid != null &&
                   (secid.StartsWith("0.", StringComparison.Ordinal) || secid.StartsWith("1.", StringComparison.Ordinal));
        }

        /// <summary>获取当日分时数据；接口不可用时抛出异常，由调用方改试其他数据源</summary>
        public async Task<TrendResult> GetTrendsAsync(
            string secid,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            var result = new TrendResult();
            if (!Supports(secid))
            {
                return result;
            }

            var symbol = (secid[0] == '1' ? "sh" : "sz") + secid.Substring(2);
            var url = "https://quotes.sina.cn/cn/api/json_v2.php/CN_MarketDataService.getKLineData" +
                      "?symbol=" + Uri.EscapeDataString(symbol) + "&scale=1&ma=no&datalen=300";
            using (var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var today = DateTime.Now.ToString("yyyy-MM-dd");
                foreach (var row in JArray.Parse(json))
                {
                    var day = (string)row["day"];
                    if (day == null || day.Length < 16 || !day.StartsWith(today, StringComparison.Ordinal) ||
                        !double.TryParse((string)row["close"], NumberStyles.Float, CultureInfo.InvariantCulture, out var price) ||
                        price <= 0)
                    {
                        continue;
                    }

                    // 分钟 K 线字段：收盘价、成交量(股)、成交额(元)；成交量换算为手后返回
                    double volumeShares;
                    double amount;
                    double.TryParse((string)row["volume"], NumberStyles.Float, CultureInfo.InvariantCulture,
                        out volumeShares);
                    double.TryParse((string)row["amount"], NumberStyles.Float, CultureInfo.InvariantCulture,
                        out amount);
                    result.Points.Add(new TrendPoint
                    {
                        Time = day.Substring(11, 5),
                        Price = price,
                        Volume = volumeShares / 100,
                        Amount = amount
                    });
                }
            }

            return result;
        }
    }
}
