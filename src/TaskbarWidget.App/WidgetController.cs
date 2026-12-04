using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TaskbarWidget.App.Data;

namespace TaskbarWidget.App
{
    public sealed class WidgetController : IDisposable
    {
        private static readonly string[] IndexSecidOrder =
        {
            "1.000001", "1.000688", "0.399001", "0.399006",
            "hk.HSI", "hk.HSTECH", "us.IXIC", "us.INX"
        };

        private static readonly Dictionary<string, string> IndexDisplayNames =
            new Dictionary<string, string>
            {
                { "1.000001", "上证指数" },
                { "1.000688", "科创50" },
                { "0.399001", "深证成指" },
                { "0.399006", "创业板指" },
                { "hk.HSI", "恒生指数" },
                { "hk.HSTECH", "恒生科技" },
                { "us.IXIC", "纳斯达克" },
                { "us.INX", "标普500" }
            };

        private static readonly string[] StripIndexOrder = { "1.000001", "1.000688" };
        private static readonly HashSet<string> IndexSecids = new HashSet<string>(IndexSecidOrder);

        private readonly Dispatcher _dispatcher;
        private readonly EastmoneyClient _eastmoney = new EastmoneyClient();
        private readonly TencentClient _tencent = new TencentClient();
        private readonly WeatherClient _weatherClient = new WeatherClient();
        private readonly WatchlistStore _watchlist = new WatchlistStore();
        private readonly DispatcherTimer _marketTimer;
        private readonly DispatcherTimer _weatherTimer;
        private readonly DispatcherTimer _detailTimer;
        private readonly ClipboardHistory _clipboard = new ClipboardHistory();

        private List<Quote> _quotes = new List<Quote>();
        private readonly Dictionary<string, Spark> _sparks = new Dictionary<string, Spark>();
        private WeatherSnapshot _weather;
        private DateTime _lastQuoteFetch = DateTime.MinValue;
        private DateTime _lastWeatherFetch = DateTime.MinValue;
        private bool _marketBusy;
        private bool _weatherBusy;
        private bool _detailBusy;
        private bool _detailOfflineDone;
        private string _detailSecid;
        private string _detailPeriod = "day";
        private CancellationTokenSource _searchCts;
        private bool _panelOpen;

        /// <summary>向面板推送消息的事件（参数为可 JSON 序列化的对象）。</summary>
        public event Action<object> Message;

        /// <summary>
        /// 构造函数：保存当前 Dispatcher，创建行情 / 天气 / 分时定时器，并订阅剪贴板变化。
        /// 必须在 UI 线程上调用。
        /// </summary>
        public WidgetController()
        {
            _dispatcher = Dispatcher.CurrentDispatcher;

            _clipboard.Changed += () =>
            {
                // 仅在面板打开时推送，面板隐藏期间不产生消息
                if (_panelOpen)
                {
                    PushClipboard();
                }
            };

            _marketTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            _marketTimer.Tick += (_, __) =>
            {
                if (MarketHours.IsOpen(DateTime.Now))
                {
                    _ = RefreshQuotesAsync();
                }
            };

            _weatherTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(4) };
            _weatherTimer.Tick += (_, __) => _ = RefreshWeatherAsync(true);

            _detailTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _detailTimer.Tick += (_, __) =>
            {
                if (string.IsNullOrEmpty(_detailSecid) || _detailPeriod != "minute")
                {
                    _detailTimer.Stop();
                    return;
                }

                if (!MarketHours.IsOpen(DateTime.Now))
                {
                    if (_detailOfflineDone)
                    {
                        _detailTimer.Stop();
                        return;
                    }

                    _detailOfflineDone = true;
                }

                _ = PollDetailAsync();
            };
        }

        public void Start()
        {
            LoadCaches();
            _clipboard.Start();
            PushState();
            WriteStrip();

            _ = RefreshWeatherAsync(false);
            _ = RefreshQuotesAsync(true);

            _marketTimer.Start();
            _weatherTimer.Start();
        }

        /// <summary>
        /// 向面板重新推送一次状态数据。
        /// </summary>
        public void SendState()
        {
            PushState();
        }

        /// <summary>
        /// 面板打开：标记面板状态并推送行情与剪贴板数据，必要时触发一次刷新。
        /// </summary>
        public void OnPanelOpened()
        {
            _panelOpen = true;
            PushState();
            PushClipboard();

            var now = DateTime.Now;
            if (MarketHours.IsOpen(now))
            {
                if ((now - _lastQuoteFetch).TotalSeconds > 20)
                {
                    _ = RefreshQuotesAsync();
                }
            }
            else if ((now - _lastQuoteFetch).TotalHours > 12)
            {
                _ = RefreshQuotesAsync(true);
            }

            if ((now - _lastWeatherFetch).TotalHours > 1)
            {
                _ = RefreshWeatherAsync(false);
            }
        }

        /// <summary>
        /// 面板关闭：清除面板标记并结束详情轮询。
        /// </summary>
        public void OnPanelClosed()
        {
            _panelOpen = false;
            CloseDetail();
        }

        /// <summary>
        /// 处理前端（WebView）发来的消息，按 type 分发到对应功能。
        /// </summary>
        /// <param name="root">消息 JSON 对象。</param>
        public void HandleUiMessage(JObject root)
        {
            var type = root.Value<string>("type");
            if (string.IsNullOrEmpty(type))
            {
                return;
            }
            switch (type)
            {
                case "ready":
                    PushState();
                    PushClipboard();
                    break;
                case "openDetail":
                    OpenDetail(Text(root, "secid"), Text(root, "period"));
                    break;
                case "loadKline":
                    LoadDetailPeriod(Text(root, "secid"), Text(root, "period"));
                    break;
                case "closeDetail":
                    CloseDetail();
                    break;
                case "search":
                    _ = SearchAsync(Text(root, "query"));
                    break;
                case "addStock":
                    _ = AddStockAsync(Text(root, "code"), Int(root, "market"), Text(root, "name"), Text(root, "eastSecid"));
                    break;
                case "removeStock":
                    RemoveStock(Text(root, "secid"));
                    break;
                case "moveStock":
                    MoveStock(Text(root, "secid"), Int(root, "dir"));
                    break;
                case "reorderStock":
                    ReorderStock(Text(root, "secid"), Text(root, "beforeSecid"));
                    break;
                case "refresh":
                    _ = RefreshQuotesAsync(true);
                    _ = RefreshWeatherAsync(true);
                    Toast("正在刷新数据");
                    break;
                case "getClipboard":
                    PushClipboard();
                    break;
                case "copyClipboard":
                    RestoreClipboard(Text(root, "id"));
                    break;
                case "removeClipboard":
                    _clipboard.Remove(Text(root, "id"));
                    break;
                case "clearClipboard":
                    _clipboard.Clear();
                    break;
                case "clipboardPause":
                    SetClipboardPaused(root.Value<bool?>("paused") == true);
                    break;
                case "setStrip":
                    SetStripSelected(Text(root, "secid"), root.Value<bool?>("selected") == true);
                    break;
                case "setStripAll":
                    _watchlist.SetAllStripSelected(root.Value<bool?>("selected") == true);
                    WriteStrip();
                    PushState();
                    break;
            }
        }

        /// <summary>
        /// 设置一个个股是否参与悬浮条轮播：保存后刷新悬浮条数据并同步面板。
        /// </summary>
        /// <param name="secid">个股标识。</param>
        /// <param name="selected">true 表示参与轮播。</param>
        private void SetStripSelected(string secid, bool selected)
        {
            if (string.IsNullOrEmpty(secid))
            {
                return;
            }

            // 悬浮条窗口每 2 秒自行拉取快照，这里只需保存并同步面板
            if (_watchlist.SetStripSelected(secid, selected))
            {
                WriteStrip();
                PushState();
            }
        }

        /// <summary>
        /// 向面板推送一次剪贴板历史数据包。
        /// </summary>
        private void PushClipboard()
        {
            Emit(_clipboard.BuildPayload());
        }

        /// <summary>
        /// 把指定剪贴板记录写回系统剪贴板，并把结果反馈给前端。
        /// </summary>
        /// <param name="id">记录 Id。</param>
        private void RestoreClipboard(string id)
        {
            var ok = _clipboard.Restore(id, out var warning);
            Emit(new { type = "clipboardCopied", id, ok, warning });
        }

        /// <summary>
        /// 设置剪贴板记录的暂停状态，并立即推送最新数据。
        /// </summary>
        /// <param name="paused">true 表示暂停记录。</param>
        private void SetClipboardPaused(bool paused)
        {
            _clipboard.SetPaused(paused);
            PushClipboard();
        }

        public async Task RefreshQuotesAsync(bool force = false)
        {
            if (_marketBusy)
            {
                return;
            }

            if (!force && !MarketHours.IsOpen(DateTime.Now))
            {
                return;
            }

            _marketBusy = true;
            try
            {
                var secids = new List<string>(IndexSecidOrder);
                foreach (var item in _watchlist.Items)
                {
                    secids.Add(item.Secid);
                }

                List<Quote> quotes = null;
                try
                {
                    quotes = await _tencent.GetQuotesAsync(secids, IndexSecids).ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    AppPaths.Log("tencent quotes: " + ex.Message);
                }

                if (quotes == null || quotes.Count == 0)
                {
                    var fallbackIds = secids
                        .Where(secid => secid.StartsWith("1.", StringComparison.Ordinal) ||
                                        secid.StartsWith("0.", StringComparison.Ordinal))
                        .ToList();
                    quotes = fallbackIds.Count > 0
                        ? await _eastmoney.GetQuotesAsync(fallbackIds, IndexSecids).ConfigureAwait(true)
                        : new List<Quote>();
                }

                if (quotes.Count == 0)
                {
                    return;
                }

                _quotes = OrderQuotes(quotes);
                _lastQuoteFetch = DateTime.Now;

                foreach (var quote in _quotes.Where(q => q.IsIndex))
                {
                    if (IndexDisplayNames.TryGetValue(quote.Secid, out var displayName))
                    {
                        quote.Name = displayName;
                    }
                }

                foreach (var quote in _quotes.Where(q => !q.IsIndex))
                {
                    _watchlist.UpdateName(quote.Secid, quote.Name);
                }

                await RefreshSparksAsync().ConfigureAwait(true);

                SaveQuotesCache();
                SaveSparksCache();
                WriteStrip();
                PushState();
            }
            catch (Exception ex)
            {
                AppPaths.Log("quotes: " + ex);
            }
            finally
            {
                _marketBusy = false;
            }
        }

        public async Task RefreshWeatherAsync(bool force)
        {
            if (_weatherBusy)
            {
                return;
            }

            if (!force && _weather != null &&
                _weather.Daily != null && _weather.Daily.Count >= 6 &&
                (DateTime.Now - _lastWeatherFetch).TotalHours < 4)
            {
                return;
            }

            _weatherBusy = true;
            try
            {
                var snapshot = await _weatherClient.GetBeijingAsync().ConfigureAwait(true);
                _weather = snapshot;
                _lastWeatherFetch = DateTime.Now;

                try
                {
                    AppPaths.AtomicWriteAllText(
                        AppPaths.WeatherCacheFile,
                        JsonConvert.SerializeObject(snapshot, JsonDefaults.Settings));
                }
                catch (Exception ex)
                {
                    AppPaths.Log("weather cache: " + ex.Message);
                }

                WriteStrip();
                PushState();
            }
            catch (Exception ex)
            {
                AppPaths.Log("weather: " + ex.Message);
            }
            finally
            {
                _weatherBusy = false;
            }
        }

        public void OpenDetail(string secid, string period)
        {
            if (string.IsNullOrWhiteSpace(secid))
            {
                return;
            }

            _detailSecid = secid;
            LoadDetailPeriod(secid, period);
        }

        private void LoadDetailPeriod(string secid, string period)
        {
            if (string.IsNullOrWhiteSpace(secid))
            {
                return;
            }

            _detailSecid = secid;
            _detailPeriod = NormalizePeriod(period);
            _detailOfflineDone = false;

            if (_detailPeriod == "minute")
            {
                _ = PollDetailAsync();
                if (MarketHours.IsOpen(DateTime.Now))
                {
                    _detailTimer.Start();
                }
                else
                {
                    _detailOfflineDone = true;
                }

                return;
            }

            _detailTimer.Stop();
            _ = LoadKlineAsync(secid, _detailPeriod);
        }

        private async Task LoadKlineAsync(string secid, string period)
        {
            try
            {
                var points = await FetchKlineAsync(secid, period).ConfigureAwait(true);

                if (secid != _detailSecid || period != _detailPeriod)
                {
                    return;
                }

                Emit(new
                {
                    type = "kline",
                    secid,
                    period,
                    points,
                    updatedAt = DateTime.Now
                });
            }
            catch (Exception ex)
            {
                AppPaths.Log("kline: " + ex.Message);
            }
        }

        private async Task<List<KlinePoint>> FetchKlineAsync(string secid, string period)
        {
            var cached = KlineCacheStore.Load(secid, period);
            if (cached.Count > 1 && KlineCacheStore.IsFresh(secid, period, TimeSpan.FromMinutes(10)))
            {
                return cached;
            }

            var points = new List<KlinePoint>();
            try
            {
                points = await _tencent.GetKlineAsync(secid, period).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppPaths.Log("tencent kline: " + ex.Message);
            }

            if (points.Count < 2)
            {
                try
                {
                    points = await _eastmoney.GetKlineAsync(ResolveEastSecid(secid), period).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    AppPaths.Log("eastmoney kline: " + ex.Message);
                }
            }

            if (points.Count > 1)
            {
                KlineCacheStore.Save(secid, period, points);
                return points;
            }

            return cached;
        }

        public Task<List<KlinePoint>> GetKlineForWebAsync(string secid, string period)
        {
            return FetchKlineAsync(secid, NormalizePeriod(period));
        }

        public Task<TrendResult> GetMinuteForWebAsync(string secid)
        {
            return GetTrendsFromAnyAsync(secid);
        }

        public StripSnapshot GetStripSnapshot()
        {
            if (!_dispatcher.CheckAccess())
            {
                return _dispatcher.Invoke(BuildStripSnapshot);
            }

            return BuildStripSnapshot();
        }

        private StripSnapshot BuildStripSnapshot()
        {
            var snapshot = new StripSnapshot();
            if (_weather != null)
            {
                snapshot.WeatherCity = _weather.City;
                snapshot.WeatherText = _weather.Text;
                snapshot.WeatherTemp = _weather.Temp;
            }

            var quotes = OrderQuotes(_quotes);
            // 只轮播自选股中勾选了「悬浮条轮播」的个股
            foreach (var quote in quotes.Where(q => !q.IsIndex && IsInStripRotation(q.Secid)))
            {
                var item = ToStripQuote(quote);
                if (_sparks.TryGetValue(quote.Secid, out var spark))
                {
                    item.PrevClose = spark.PrevClose;
                    item.Spark = spark.Points;
                }

                snapshot.Items.Add(item);
            }

            // 自选非空但全部取消了轮播：显示占位文字
            if (snapshot.Items.Count == 0 &&
                _watchlist.Items.Count > 0 &&
                _watchlist.Items.All(i => !i.ShowInStrip))
            {
                snapshot.Placeholder = "未选择轮播";
            }

            return snapshot;
        }

        /// <summary>
        /// 个股是否在悬浮条轮播中；不在自选里的行情默认参与。
        /// </summary>
        /// <param name="secid">个股标识。</param>
        /// <returns>参与轮播时返回 true。</returns>
        private bool IsInStripRotation(string secid)
        {
            var item = _watchlist.Items.FirstOrDefault(i => i.Secid == secid);
            return item == null || item.ShowInStrip;
        }

        private static StripQuote ToStripQuote(Quote quote)
        {
            return new StripQuote
            {
                Name = quote.Name,
                Price = quote.Price,
                ChangePercent = quote.ChangePercent
            };
        }

        public string GetStateJson()
        {
            try
            {
                if (!_dispatcher.CheckAccess())
                {
                    return _dispatcher.Invoke(() => JsonConvert.SerializeObject(BuildStatePayload(), JsonDefaults.Settings));
                }

                return JsonConvert.SerializeObject(BuildStatePayload(), JsonDefaults.Settings);
            }
            catch (Exception ex)
            {
                AppPaths.Log("state json: " + ex.Message);
                return "{}";
            }
        }

        private static string NormalizePeriod(string period)
        {
            switch ((period ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "week": return "week";
                case "month": return "month";
                case "year": return "year";
                case "minute": return "minute";
                default: return "day";
            }
        }

        public void CloseDetail()
        {
            _detailSecid = null;
            _detailTimer.Stop();
        }

        private async Task PollDetailAsync()
        {
            var secid = _detailSecid;
            if (string.IsNullOrEmpty(secid) || _detailBusy)
            {
                return;
            }

            _detailBusy = true;
            try
            {
                var trends = await GetTrendsFromAnyAsync(secid).ConfigureAwait(true);
                if (secid != _detailSecid)
                {
                    return;
                }

                var quote = _quotes.FirstOrDefault(q => q.Secid == secid);
                var prevClose = trends.PrevClose;
                if (quote != null && prevClose <= 0)
                {
                    prevClose = quote.PrevClose;
                }

                Emit(new
                {
                    type = "detail",
                    secid,
                    period = "minute",
                    isIndex = IndexSecids.Contains(secid),
                    quote,
                    prevClose,
                    points = trends.Points,
                    updatedAt = DateTime.Now
                });
            }
            catch (Exception ex)
            {
                AppPaths.Log("detail: " + ex.Message);
            }
            finally
            {
                _detailBusy = false;
            }
        }

        private async Task<TrendResult> GetTrendsFromAnyAsync(string secid)
        {
            try
            {
                var result = await _tencent.GetTrendsAsync(secid).ConfigureAwait(false);
                if (result.Points.Count > 1)
                {
                    return result;
                }
            }
            catch (Exception ex)
            {
                AppPaths.Log("tencent trends: " + ex.Message);
            }

            return await _eastmoney.GetTrendsAsync(ResolveEastSecid(secid)).ConfigureAwait(false);
        }

        private string ResolveEastSecid(string secid)
        {
            if (IndexSecids.Contains(secid))
            {
                return secid;
            }

            var item = _watchlist.Items.FirstOrDefault(i => i.Secid == secid);
            if (item != null && !string.IsNullOrEmpty(item.EastSecid))
            {
                return item.EastSecid;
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

        private async Task RefreshSparksAsync()
        {
            var items = _watchlist.Items.ToList();
            if (items.Count == 0)
            {
                _sparks.Clear();
                return;
            }

            var quotesBySecid = _quotes.ToDictionary(q => q.Secid, q => q);
            var updated = new ConcurrentDictionary<string, Spark>();
            var limiter = new SemaphoreSlim(3);

            var tasks = items.Select(async item =>
            {
                await limiter.WaitAsync().ConfigureAwait(false);
                try
                {
                    var trends = await GetTrendsFromAnyAsync(item.Secid).ConfigureAwait(false);
                    if (trends.Points.Count >= 2)
                    {
                        var prevClose = trends.PrevClose;
                        if (quotesBySecid.TryGetValue(item.Secid, out var quote) && quote.PrevClose > 0)
                        {
                            prevClose = quote.PrevClose;
                        }

                        updated[item.Secid] = new Spark
                        {
                            PrevClose = prevClose,
                            Points = Downsample(trends.Points, 40)
                        };
                    }
                }
                catch (Exception ex)
                {
                    AppPaths.Log("spark " + item.Secid + ": " + ex.Message);
                }
                finally
                {
                    limiter.Release();
                }
            });

            await Task.WhenAll(tasks).ConfigureAwait(true);

            foreach (var pair in updated)
            {
                _sparks[pair.Key] = pair.Value;
            }

            foreach (var stale in _sparks.Keys.Where(k => items.All(i => i.Secid != k)).ToList())
            {
                _sparks.Remove(stale);
            }
        }

        private async Task SearchAsync(string query)
        {
            _searchCts?.Cancel();
            var cts = new CancellationTokenSource();
            _searchCts = cts;

            try
            {
                var items = await _eastmoney.SearchAsync(query ?? string.Empty, cts.Token).ConfigureAwait(true);
                if (cts.IsCancellationRequested)
                {
                    return;
                }

                Emit(new { type = "searchResults", query, items });
            }
            catch (OperationCanceledException)
            {
                // superseded by a newer query
            }
            catch (Exception ex)
            {
                AppPaths.Log("search: " + ex.Message);
                Emit(new { type = "searchResults", query, items = new List<SearchItem>() });
            }
        }

        private async Task AddStockAsync(string code, int market, string name, string eastSecid)
        {
            code = (code ?? string.Empty).Trim();
            eastSecid = (eastSecid ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(code))
            {
                Toast("请输入股票代码");
                return;
            }

            if (market < 0 || market > 3)
            {
                if (code.Length == 5 && code.All(char.IsDigit))
                {
                    market = 2;
                }
                else if (code.Any(char.IsLetter))
                {
                    market = 3;
                }
                else if (code.Length == 6 && code.All(char.IsDigit))
                {
                    market = code[0] == '6' || code[0] == '9' ? 1 : 0;
                }
                else
                {
                    Toast("请输入正确的股票代码");
                    return;
                }
            }

            if (market == 0 || market == 1)
            {
                if (code.Length != 6 || !code.All(char.IsDigit))
                {
                    Toast("A 股 / ETF 需要 6 位数字代码");
                    return;
                }
            }
            else if (market == 2)
            {
                if (code.Length < 4 || code.Length > 5 || !code.All(char.IsDigit))
                {
                    Toast("港股需要 5 位数字代码");
                    return;
                }

                code = code.PadLeft(5, '0');
            }
            else if (market == 3)
            {
                code = code.ToUpperInvariant();
                if (!code.All(ch => char.IsLetterOrDigit(ch) || ch == '.' || ch == '-'))
                {
                    Toast("美股代码格式不正确");
                    return;
                }
            }

            var secid = market == 2
                ? "hk." + code
                : market == 3
                    ? "us." + code
                    : market + "." + code;
            if (_watchlist.Contains(secid))
            {
                Toast("已在自选股中");
                return;
            }

            if (string.IsNullOrWhiteSpace(name))
            {
                try
                {
                    var quotes = await _tencent.GetQuotesAsync(new[] { secid }, IndexSecids).ConfigureAwait(true);
                    var quote = quotes.FirstOrDefault();
                    if (quote != null)
                    {
                        name = quote.Name;
                    }
                }
                catch (Exception ex)
                {
                    AppPaths.Log("add validate: " + ex.Message);
                }

                if (string.IsNullOrWhiteSpace(name) && !string.IsNullOrEmpty(eastSecid))
                {
                    try
                    {
                        var quotes = await _eastmoney.GetQuotesAsync(new[] { eastSecid }, IndexSecids).ConfigureAwait(true);
                        var quote = quotes.FirstOrDefault();
                        if (quote != null)
                        {
                            name = quote.Name;
                        }
                    }
                    catch (Exception ex)
                    {
                        AppPaths.Log("add eastmoney validate: " + ex.Message);
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(name))
            {
                Toast("未找到该股票");
                return;
            }

            if (string.IsNullOrEmpty(eastSecid))
            {
                eastSecid = market == 2
                    ? "116." + code
                    : market == 0 || market == 1
                        ? secid
                        : string.Empty;
            }

            if (!_watchlist.Add(code, market, name, eastSecid))
            {
                Toast("该股票已在自选股中");
                return;
            }

            Toast("已添加 " + name);
            PushState();
            await RefreshQuotesAsync(true).ConfigureAwait(true);
        }

        private void RemoveStock(string secid)
        {
            if (string.IsNullOrEmpty(secid))
            {
                return;
            }

            var removed = _watchlist.Remove(secid);
            if (removed == null)
            {
                return;
            }

            _quotes.RemoveAll(q => q.Secid == secid || q.Secid == removed.Secid);
            _sparks.Remove(secid);
            if (removed.Secid != secid)
            {
                _sparks.Remove(removed.Secid);
            }

            DeleteStockKlineCache(secid);
            DeleteStockKlineCache(removed.Secid);

            if (string.Equals(_detailSecid, secid, StringComparison.Ordinal) ||
                string.Equals(_detailSecid, removed.Secid, StringComparison.Ordinal))
            {
                CloseDetail();
            }

            SaveQuotesCache();
            SaveSparksCache();
            WriteStrip();
            PushState();
            Emit(new { type = "stockRemoved", secid });
            Toast("已移除 " + removed.Name);
        }

        public void ClearAllStocks()
        {
            _watchlist.Clear();
            _quotes.RemoveAll(q => !q.IsIndex);
            _sparks.Clear();
            CloseDetail();

            TryDelete(AppPaths.QuotesCacheFile);
            TryDelete(AppPaths.SparksCacheFile);
            TryDeleteDirectory(AppPaths.KlineCacheDir);

            SaveQuotesCache();
            SaveSparksCache();
            WriteStrip();
            PushState();
            Emit(new { type = "stocksCleared" });
            Toast("已清除所有股票数据");
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex)
            {
                AppPaths.Log("delete cache: " + ex.Message);
            }
        }

        private static void TryDeleteDirectory(string path)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, true);
                }
            }
            catch (Exception ex)
            {
                AppPaths.Log("delete cache dir: " + ex.Message);
            }
        }

        private static void DeleteStockKlineCache(string secid)
        {
            if (!string.IsNullOrEmpty(secid))
            {
                KlineCacheStore.Delete(secid);
            }
        }

        private void MoveStock(string secid, int dir)
        {
            if (string.IsNullOrEmpty(secid) || dir == 0)
            {
                return;
            }

            if (_watchlist.Move(secid, dir))
            {
                _quotes = OrderQuotes(_quotes);
                PushState();
                WriteStrip();
            }
        }

        private void ReorderStock(string secid, string beforeSecid)
        {
            if (string.IsNullOrEmpty(secid) || secid == beforeSecid)
            {
                return;
            }

            if (_watchlist.Reorder(secid, beforeSecid))
            {
                _quotes = OrderQuotes(_quotes);
                PushState();
                WriteStrip();
            }
        }

        private List<Quote> OrderQuotes(IEnumerable<Quote> quotes)
        {
            var map = quotes.GroupBy(q => q.Secid).ToDictionary(g => g.Key, g => g.First());
            var result = new List<Quote>();

            foreach (var secid in IndexSecidOrder)
            {
                if (map.TryGetValue(secid, out var index))
                {
                    result.Add(index);
                }
            }

            foreach (var item in _watchlist.Items)
            {
                if (map.TryGetValue(item.Secid, out var quote))
                {
                    result.Add(quote);
                }
            }

            return result;
        }

        private void PushState()
        {
            Emit(BuildStatePayload());
        }

        private object BuildStatePayload()
        {
            return new
            {
                type = "state",
                weather = _weather,
                quotes = _quotes,
                sparks = _sparks,
                watchlist = _watchlist.Items,
                marketOpen = MarketHours.IsOpen(DateTime.Now),
                updatedAt = _lastQuoteFetch
            };
        }

        private void Toast(string text)
        {
            Emit(new { type = "toast", text });
        }

        private void Emit(object message)
        {
            if (_dispatcher.CheckAccess())
            {
                Message?.Invoke(message);
            }
            else
            {
                _dispatcher.BeginInvoke(new Action(() => Message?.Invoke(message)));
            }
        }

        private void WriteStrip()
        {
            try
            {
                var builder = new StringBuilder();

                if (_weather != null)
                {
                    builder.Append("W|").Append(_weather.City).Append('|')
                        .Append(_weather.Text).Append('|')
                        .Append(Math.Round(_weather.Temp).ToString("0", CultureInfo.InvariantCulture))
                        .AppendLine();
                }

                var quotes = OrderQuotes(_quotes);
                foreach (var secid in StripIndexOrder)
                {
                    var quote = quotes.FirstOrDefault(q => q.Secid == secid);
                    if (quote != null)
                    {
                        AppendQuote(builder, quote);
                    }
                }

                foreach (var quote in quotes.Where(q => !q.IsIndex && IsInStripRotation(q.Secid)).Take(4))
                {
                    AppendQuote(builder, quote);
                }

                AppPaths.AtomicWriteAllText(AppPaths.StripFile, builder.ToString());
            }
            catch (Exception ex)
            {
                AppPaths.Log("strip: " + ex.Message);
            }
        }

        private static void AppendQuote(StringBuilder builder, Quote quote)
        {
            builder.Append("Q|").Append(quote.Name).Append('|')
                .Append(quote.Price.ToString("0.00", CultureInfo.InvariantCulture)).Append('|')
                .Append(quote.ChangePercent.ToString("0.00", CultureInfo.InvariantCulture))
                .AppendLine();
        }

        private void LoadCaches()
        {
            try
            {
                if (File.Exists(AppPaths.QuotesCacheFile))
                {
                    var json = File.ReadAllText(AppPaths.QuotesCacheFile);
                    var cached = JsonConvert.DeserializeObject<List<Quote>>(json, JsonDefaults.Settings);
                    if (cached != null)
                    {
                        _quotes = cached;
                        _lastQuoteFetch = File.GetLastWriteTime(AppPaths.QuotesCacheFile);
                    }
                }
            }
            catch (Exception ex)
            {
                AppPaths.Log("quotes cache load: " + ex.Message);
            }

            try
            {
                if (File.Exists(AppPaths.SparksCacheFile))
                {
                    var json = File.ReadAllText(AppPaths.SparksCacheFile);
                    var cached = JsonConvert.DeserializeObject<Dictionary<string, Spark>>(json, JsonDefaults.Settings);
                    if (cached != null)
                    {
                        foreach (var pair in cached)
                        {
                            _sparks[pair.Key] = pair.Value;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppPaths.Log("sparks cache load: " + ex.Message);
            }

            try
            {
                if (File.Exists(AppPaths.WeatherCacheFile))
                {
                    var json = File.ReadAllText(AppPaths.WeatherCacheFile);
                    var cached = JsonConvert.DeserializeObject<WeatherSnapshot>(json, JsonDefaults.Settings);
                    if (cached != null)
                    {
                        _weather = cached;
                        _lastWeatherFetch = cached.UpdatedAt;
                    }
                }
            }
            catch (Exception ex)
            {
                AppPaths.Log("weather cache load: " + ex.Message);
            }
        }

        private void SaveQuotesCache()
        {
            try
            {
                AppPaths.AtomicWriteAllText(
                    AppPaths.QuotesCacheFile,
                    JsonConvert.SerializeObject(_quotes, JsonDefaults.Settings));
            }
            catch (Exception ex)
            {
                AppPaths.Log("quotes cache save: " + ex.Message);
            }
        }

        private void SaveSparksCache()
        {
            try
            {
                AppPaths.AtomicWriteAllText(
                    AppPaths.SparksCacheFile,
                    JsonConvert.SerializeObject(_sparks, JsonDefaults.Settings));
            }
            catch (Exception ex)
            {
                AppPaths.Log("sparks cache save: " + ex.Message);
            }
        }

        private static List<double> Downsample(List<TrendPoint> points, int max)
        {
            if (points.Count <= max)
            {
                return points.Select(p => p.Price).ToList();
            }

            var result = new List<double>(max);
            for (var i = 0; i < max; i++)
            {
                var index = (int)Math.Round(i * (points.Count - 1.0) / (max - 1));
                result.Add(points[index].Price);
            }

            return result;
        }

        private static string Text(JToken root, string name)
        {
            var token = root?[name];
            return token == null || token.Type == JTokenType.Null ? string.Empty : token.ToString();
        }

        private static int Int(JToken root, string name)
        {
            var token = root?[name];
            if (token == null || token.Type == JTokenType.Null)
            {
                return 0;
            }

            return int.TryParse(token.ToString(), out var parsed) ? parsed : 0;
        }

        /// <summary>
        /// 释放资源：停止定时器、取消搜索、释放网络客户端与剪贴板监听。
        /// </summary>
        public void Dispose()
        {
            _marketTimer.Stop();
            _weatherTimer.Stop();
            _detailTimer.Stop();
            _searchCts?.Cancel();
            _eastmoney.Dispose();
            _tencent.Dispose();
            _weatherClient.Dispose();
            _clipboard.Dispose();
        }
    }
}
