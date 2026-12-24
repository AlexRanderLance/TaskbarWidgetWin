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

        // 顶部指数列表中港股、美股指数在东方财富的代码。东财的指数代码与行情使用的代码不同
        // （hk.HSI、hk.HSTECH、us.IXIC、us.INX），检索结果按东财代码识别是否为顶部指数
        private static readonly HashSet<string> TopIndexEastSecids = new HashSet<string>(StringComparer.Ordinal)
        {
            "100.HSI",
            "100.HSTECH",
            "100.NDX",
            "100.SPX"
        };

        private readonly Dispatcher _dispatcher;
        private readonly EastmoneyClient _eastmoney = new EastmoneyClient();
        private readonly TencentClient _tencent = new TencentClient();
        private readonly SinaClient _sina = new SinaClient();

        /// <summary>各分时数据源的失败退避状态，键为数据源名称</summary>
        private readonly ConcurrentDictionary<string, SourceBackoff> _trendBackoff = new ConcurrentDictionary<string, SourceBackoff>();

        /// <summary>分时面板当前显示的请求状态提示，用于避免重复发送相同的提示</summary>
        private string _detailStatus;
        private readonly WeatherClient _weatherClient = new WeatherClient();
        private readonly WatchlistStore _watchlist = new WatchlistStore();
        private readonly DispatcherTimer _marketTimer;
        private readonly DispatcherTimer _sparkTimer;
        private readonly DispatcherTimer _weatherTimer;
        private readonly DispatcherTimer _detailTimer;
        private readonly ClipboardHistory _clipboard = new ClipboardHistory();

        /// <summary>定时电源调度器：锁屏 / 睡眠 / 休眠 / 关机，任务仅在程序运行期间有效。</summary>
        private readonly PowerScheduler _power = new PowerScheduler();

        private List<Quote> _quotes = new List<Quote>();
        private readonly Dictionary<string, Spark> _sparks = new Dictionary<string, Spark>();
        private WeatherSnapshot _weather;
        private DateTime _lastQuoteFetch = DateTime.MinValue;
        private DateTime _lastSparkFetch = DateTime.MinValue;
        private DateTime _lastWeatherFetch = DateTime.MinValue;
        private bool _marketBusy;
        private bool _sparkBusy;
        private bool _weatherBusy;
        private bool _detailBusy;
        private bool _detailOfflineDone;
        private string _detailSecid;
        private string _detailPeriod = "day";
        private CancellationTokenSource _searchCts;
        private bool _panelOpen;

        /// <summary>向面板推送消息的事件（参数为可 JSON 序列化的对象）。</summary>
        public event Action<object> Message;

        /// <summary>状态数据变化的通知（参数为状态数据对象），供浏览器独立视图的推送使用。</summary>
        public event Action<object> StatePublished;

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

            var settings = StripSettingsStore.Load();
            _marketTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(StripSettings.NormalizeRotateSeconds(settings.RotateSeconds))
            };
            _marketTimer.Tick += (_, __) =>
            {
                // 三地市场（A股 / 港股 / 美股）任一在交易（含竞价、盘前盘后）时按轮播间隔刷新行情价格
                if (MarketHours.AnyTrading(DateTime.Now))
                {
                    _ = RefreshQuotesAsync();
                }
            };

            // 迷你走势独立计时：即使行情价格刷新很快，也不会跟着高频请求分时数据
            _sparkTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(StripSettings.NormalizeSparkSeconds(settings.SparkSeconds))
            };
            _sparkTimer.Tick += (_, __) =>
            {
                if (MarketHours.AnyTrading(DateTime.Now))
                {
                    _ = RefreshSparksOnDemandAsync(true);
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

                // 按标的所属市场的交易时段轮询：港股、美股的交易时间长于 A股
                if (!MarketHours.IsTrading(MarketHours.MarketOf(_detailSecid), DateTime.Now))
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

            // 定时电源任务：状态变化推送给面板，执行结果以轻提示反馈
            _power.StateChanged += PushPowerSchedule;
            _power.Executed += action => Toast(PowerScheduler.LabelOf(action) + "已执行");
            _power.Failed += text => Toast(text);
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
            _sparkTimer.Start();
            _weatherTimer.Start();
        }

        /// <summary>
        /// 设置变化后重新应用刷新间隔：行情价格按轮播切换间隔，迷你走势按自身的刷新间隔。
        /// 定时器从现在起按新的间隔重新计时。
        /// </summary>
        public void ApplyRefreshIntervals()
        {
            var settings = StripSettingsStore.Load();
            _marketTimer.Interval = TimeSpan.FromSeconds(
                StripSettings.NormalizeRotateSeconds(settings.RotateSeconds));
            _sparkTimer.Interval = TimeSpan.FromSeconds(
                StripSettings.NormalizeSparkSeconds(settings.SparkSeconds));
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
            // 任一市场在交易（含美股盘前盘后）就刷新行情，保证每次打开面板都能拿到最新数据；
            // 20 秒内重复打开面板不重复请求
            if (MarketHours.AnyTrading(now))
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

            // 迷你走势：距上次刷新不足设定间隔时跳过，到点后由定时器自动刷新
            var sparkSeconds = StripSettings.NormalizeSparkSeconds(StripSettingsStore.Load().SparkSeconds);
            if (MarketHours.AnyTrading(now) && (now - _lastSparkFetch).TotalSeconds >= sparkSeconds)
            {
                _ = RefreshSparksOnDemandAsync(false);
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
                    PushPowerSchedule();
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
                    _ = AddStockAsync(
                        Text(root, "code"),
                        Int(root, "market"),
                        Text(root, "name"),
                        Text(root, "eastSecid"),
                        root.Value<bool?>("isIndex") == true);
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
                    SetAllIndicesStripSelected(root.Value<bool?>("selected") == true, false);
                    WriteStrip();
                    PushState();
                    break;
                case "getPowerSchedule":
                    PushPowerSchedule();
                    break;
                case "setPowerSchedule":
                    SetPowerSchedule(Text(root, "action"), root.Value<long?>("dueAt"));
                    break;
                case "cancelPowerSchedule":
                    _power.Cancel();
                    break;
            }
        }

        /// <summary>
        /// 设定定时电源任务：校验操作名与执行时刻，通过后交给调度器（覆盖原有任务）。
        /// </summary>
        /// <param name="actionText">操作名：lock / sleep / hibernate / shutdown。</param>
        /// <param name="dueAtMs">执行时刻的 Unix 毫秒时间戳。</param>
        private void SetPowerSchedule(string actionText, long? dueAtMs)
        {
            PowerAction action;
            if (!PowerScheduler.TryParseAction(actionText, out action))
            {
                Toast("不支持的定时操作");
                return;
            }

            if (!dueAtMs.HasValue)
            {
                Toast("定时时间无效");
                return;
            }

            DateTime dueAt;
            try
            {
                dueAt = DateTimeOffset.FromUnixTimeMilliseconds(dueAtMs.Value).LocalDateTime;
            }
            catch (ArgumentOutOfRangeException)
            {
                Toast("定时时间无效");
                return;
            }

            var now = DateTime.Now;
            if (dueAt <= now.AddSeconds(1))
            {
                Toast("定时时间必须晚于当前时间");
                return;
            }

            if (dueAt > now.AddDays(7))
            {
                Toast("定时时间不能超过 7 天");
                return;
            }

            _power.Schedule(action, dueAt);
            Toast("已设定定时" + PowerScheduler.LabelOf(action) + "：" + dueAt.ToString("HH:mm"));
        }

        /// <summary>
        /// 把当前定时任务状态推送给面板：没有任务时 active 为 false。
        /// </summary>
        private void PushPowerSchedule()
        {
            var has = _power.HasTask;
            string action = null;
            string label = null;
            long? dueAt = null;
            if (has)
            {
                action = _power.Action.Value.ToString().ToLowerInvariant();
                label = PowerScheduler.LabelOf(_power.Action.Value);
                dueAt = new DateTimeOffset(_power.DueAt).ToUnixTimeMilliseconds();
            }

            Emit(new
            {
                type = "powerSchedule",
                active = has,
                action = action,
                label = label,
                dueAt = dueAt,
                remaining = _power.RemainingSeconds
            });
        }

        /// <summary>
        /// 设置一个个股或顶部指数是否参与悬浮条轮播：保存后刷新悬浮条数据并同步面板。
        /// </summary>
        /// <param name="secid">个股或指数标识。</param>
        /// <param name="selected">true 表示参与轮播。</param>
        private void SetStripSelected(string secid, bool selected)
        {
            if (string.IsNullOrEmpty(secid))
            {
                return;
            }

            if (IndexSecids.Contains(secid))
            {
                SetIndexStripSelected(secid, selected);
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
        /// 取参与悬浮条轮播的顶部指数（保存在悬浮轮播条设置中）。
        /// </summary>
        /// <returns>指数标识集合。</returns>
        private static HashSet<string> LoadStripIndices()
        {
            return new HashSet<string>(StripSettingsStore.Load().StripIndices ?? new List<string>(), StringComparer.Ordinal);
        }

        /// <summary>
        /// 设置一个顶部指数是否参与悬浮条轮播：保存后同步面板（悬浮条窗口每 2 秒自行拉取快照），
        /// 加入轮播时立即补取该指数的迷你走势。
        /// </summary>
        /// <param name="secid">指数标识。</param>
        /// <param name="selected">true 表示参与轮播。</param>
        private void SetIndexStripSelected(string secid, bool selected)
        {
            var settings = StripSettingsStore.Load();
            var secids = settings.StripIndices ?? new List<string>();
            if (selected)
            {
                if (secids.Contains(secid))
                {
                    return;
                }

                secids.Add(secid);
            }
            else if (!secids.Remove(secid))
            {
                return;
            }

            settings.StripIndices = secids;
            StripSettingsStore.Save(settings);
            PushState();
            if (selected)
            {
                _ = RefreshIndexSparksAsync();
            }
        }

        /// <summary>
        /// 设置全部顶部指数是否参与悬浮条轮播。
        /// </summary>
        /// <param name="selected">true 表示全部参与轮播。</param>
        /// <param name="pushState">保存后是否向面板推送状态（「全选 / 全不选」由调用方统一推送一次）。</param>
        private void SetAllIndicesStripSelected(bool selected, bool pushState)
        {
            var settings = StripSettingsStore.Load();
            settings.StripIndices = selected ? IndexSecidOrder.ToList() : new List<string>();
            StripSettingsStore.Save(settings);
            if (pushState)
            {
                PushState();
            }

            if (selected)
            {
                _ = RefreshIndexSparksAsync();
            }
        }

        // ---------------------------------------------------------------- 浏览器独立视图接口

        /// <summary>
        /// 网页检索证券（结果只返回给浏览器，不推送到面板）：与面板检索规则一致，
        /// 标记出已经在顶部指数列表中的指数，这些指数不能再加入自选股。
        /// </summary>
        /// <param name="query">代码或名称关键字。</param>
        /// <returns>检索结果列表；检索失败时返回空列表。</returns>
        public async Task<List<SearchItem>> SearchForWebAsync(string query)
        {
            try
            {
                var items = await _eastmoney.SearchAsync(query ?? string.Empty, CancellationToken.None)
                    .ConfigureAwait(false);
                foreach (var item in items.Where(item => item.IsIndex))
                {
                    item.InTopIndexList = IndexSecids.Contains(item.Market + "." + item.Code) ||
                                          TopIndexEastSecids.Contains(item.EastSecid);
                }

                return items;
            }
            catch (Exception ex)
            {
                AppPaths.Log("web search: " + ex.Message);
                return new List<SearchItem>();
            }
        }

        /// <summary>
        /// 网页添加自选股：在 UI 线程上执行，添加成功后向面板推送状态。
        /// </summary>
        /// <param name="code">证券代码。</param>
        /// <param name="market">市场：0 深市、1 沪市、2 港股、3 美股；为负数时按代码格式推断。</param>
        /// <param name="name">名称，可以留空。</param>
        /// <param name="eastSecid">东方财富的代码，可以留空。</param>
        /// <param name="isIndex">是否为指数。</param>
        public void AddStockForWeb(string code, int market, string name, string eastSecid, bool isIndex)
        {
            RunOnUiThread(() => _ = AddStockAsync(code, market, name, eastSecid, isIndex));
        }

        /// <summary>
        /// 网页删除自选股。
        /// </summary>
        /// <param name="secid">标的标识。</param>
        public void RemoveStockForWeb(string secid)
        {
            RunOnUiThread(() => RemoveStock(secid));
        }

        /// <summary>
        /// 网页上移 / 下移自选股。
        /// </summary>
        /// <param name="secid">标的标识。</param>
        /// <param name="dir">-1 上移，1 下移。</param>
        public void MoveStockForWeb(string secid, int dir)
        {
            RunOnUiThread(() => MoveStock(secid, dir));
        }

        /// <summary>
        /// 网页长按拖动排序：把标的移动到 beforeSecid 之前，空串表示移到末尾。
        /// </summary>
        /// <param name="secid">标的标识。</param>
        /// <param name="beforeSecid">目标位置之后紧邻的标的标识。</param>
        public void ReorderStockForWeb(string secid, string beforeSecid)
        {
            RunOnUiThread(() => ReorderStock(secid, beforeSecid));
        }

        /// <summary>
        /// 网页勾选 / 取消一个个股或顶部指数的悬浮条轮播。
        /// </summary>
        /// <param name="secid">标的标识。</param>
        /// <param name="selected">true 表示参与轮播。</param>
        public void SetStripSelectedForWeb(string secid, bool selected)
        {
            RunOnUiThread(() => SetStripSelected(secid, selected));
        }

        /// <summary>
        /// 网页全部加入 / 移出悬浮条轮播（自选股与顶部指数）。
        /// </summary>
        /// <param name="selected">true 为全选，false 为全不选。</param>
        public void SetStripAllForWeb(bool selected)
        {
            RunOnUiThread(() =>
            {
                _watchlist.SetAllStripSelected(selected);
                SetAllIndicesStripSelected(selected, false);
                WriteStrip();
                PushState();
            });
        }

        /// <summary>
        /// 网页手动刷新：强制刷新指数与自选股行情、天气；调用方随后自行拉取最新状态。
        /// </summary>
        public void RefreshForWeb()
        {
            RunOnUiThread(() =>
            {
                _ = RefreshQuotesAsync(true);
                _ = RefreshWeatherAsync(true);
            });
        }

        /// <summary>
        /// 在 UI 线程上执行操作；当前已在 UI 线程时直接执行。
        /// </summary>
        /// <param name="action">要执行的操作。</param>
        private void RunOnUiThread(Action action)
        {
            if (_dispatcher.CheckAccess())
            {
                action();
            }
            else
            {
                _dispatcher.Invoke(action);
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

            if (!force && !MarketHours.AnyTrading(DateTime.Now))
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

                // 日常价格刷新不再连带请求每只股票的分时；启动、手动刷新、添加自选股时强制更新全部走势
                if (force)
                {
                    await RefreshSparksAsync(false).ConfigureAwait(true);
                    SaveSparksCache();
                }

                SaveQuotesCache();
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
            _detailStatus = null;

            if (_detailPeriod == "minute")
            {
                _ = PollDetailAsync();
                if (MarketHours.IsTrading(MarketHours.MarketOf(secid), DateTime.Now))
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
            // 顶部指数只轮播在悬浮轮播条设置里勾选了轮播的；自选股只轮播勾选了「悬浮条轮播」的个股
            var stripIndices = LoadStripIndices();
            foreach (var quote in quotes.Where(q => IndexSecids.Contains(q.Secid)
                         ? stripIndices.Contains(q.Secid)
                         : IsInStripRotation(q.Secid)))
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
                var trends = await GetTrendsFromAnyAsync(secid, text => SetDetailStatus(secid, text)).ConfigureAwait(true);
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

        /// <summary>
        /// 按顺序向各数据源请求当日分时数据：腾讯的各个接入主机 → 新浪 → 东方财富。
        /// 拿到足够的数据即返回，否则返回点数最多的结果；连续失败的数据源会被暂停一段时间，暂停期间不再向它发请求。
        /// </summary>
        /// <param name="secid">标的代码</param>
        /// <param name="progress">进度回调，参数为要在分时面板上显示的提示文字；为空表示不需要提示</param>
        private async Task<TrendResult> GetTrendsFromAnyAsync(string secid, Action<string> progress = null)
        {
            var sources = new List<KeyValuePair<string, Func<Task<TrendResult>>>>();
            for (var i = 0; i < TencentClient.TrendHosts.Length; i++)
            {
                var hostIndex = i;
                sources.Add(new KeyValuePair<string, Func<Task<TrendResult>>>(
                    "腾讯（" + TencentClient.TrendHosts[i].Name + "）",
                    () => _tencent.GetTrendsAsync(secid, hostIndex)));
            }

            if (SinaClient.Supports(secid))
            {
                sources.Add(new KeyValuePair<string, Func<Task<TrendResult>>>(
                    SinaClient.Name,
                    () => _sina.GetTrendsAsync(secid)));
            }

            sources.Add(new KeyValuePair<string, Func<Task<TrendResult>>>(
                "东方财富（push2.eastmoney.com）",
                () => _eastmoney.GetTrendsAsync(ResolveEastSecid(secid))));

            var best = new TrendResult();
            var failed = false;
            foreach (var source in sources)
            {
                var result = await GetTrendsFromSourceAsync(source.Key, source.Value, progress);
                if (result == null)
                {
                    failed = true;
                    continue;
                }

                if (result.Points.Count > 1)
                {
                    ReportTrendProgress(progress, null);
                    return result;
                }

                if (result.Points.Count > best.Points.Count)
                {
                    best = result;
                }
            }

            ReportTrendProgress(progress, failed ? "分时数据获取失败，稍后自动重试…" : null);
            return best;
        }

        /// <summary>
        /// 向单个数据源请求分时数据：数据源处于暂停期时直接跳过；请求失败时记录失败次数并写入日志。
        /// </summary>
        /// <param name="source">数据源名称，用作退避状态的键</param>
        /// <param name="fetch">执行实际请求的函数</param>
        /// <param name="progress">进度回调，可为空</param>
        /// <returns>数据源返回的结果；数据源被暂停或请求失败时返回 null</returns>
        private async Task<TrendResult> GetTrendsFromSourceAsync(
            string source,
            Func<Task<TrendResult>> fetch,
            Action<string> progress)
        {
            var backoff = _trendBackoff.GetOrAdd(source, key => new SourceBackoff());
            if (backoff.IsPaused)
            {
                return null;
            }

            ReportTrendProgress(progress, "正在向" + source + "请求数据，请等待…");
            TrendResult result;
            try
            {
                result = await fetch();
            }
            catch (Exception ex)
            {
                if (backoff.RecordFailure())
                {
                    AppPaths.Log("minute source paused: " + source + " (" + ex.Message + ")");
                }
                else
                {
                    AppPaths.Log("minute " + source + ": " + ex.Message);
                }

                return null;
            }

            if (backoff.RecordSuccess())
            {
                AppPaths.Log("minute source recovered: " + source);
            }

            return result;
        }

        /// <summary>向调用方报告分时数据的请求进度；文字为空表示清除提示</summary>
        private static void ReportTrendProgress(Action<string> progress, string text)
        {
            progress?.Invoke(text);
        }

        /// <summary>更新分时面板上的数据请求状态提示；提示文字没有变化时不重复发送</summary>
        private void SetDetailStatus(string secid, string text)
        {
            if (secid != _detailSecid || text == _detailStatus)
            {
                return;
            }

            _detailStatus = text;
            Emit(new { type = "detailStatus", secid, text });
        }

        /// <summary>数据源的失败退避状态：连续失败达到阈值后暂停一段时间，暂停结束后先试一次以确认是否恢复</summary>
        private sealed class SourceBackoff
        {
            private const int FailureThreshold = 5;
            private static readonly TimeSpan PauseDuration = TimeSpan.FromMinutes(5);

            private int _failures;
            private DateTime _pausedUntil = DateTime.MinValue;
            private bool _recovering;

            /// <summary>获取当前是否处于暂停期</summary>
            public bool IsPaused
            {
                get
                {
                    lock (this)
                    {
                        return DateTime.Now < _pausedUntil;
                    }
                }
            }

            /// <summary>记录一次失败；进入暂停期时返回 true</summary>
            public bool RecordFailure()
            {
                lock (this)
                {
                    if (++_failures < FailureThreshold)
                    {
                        return false;
                    }

                    _failures = 0;
                    _pausedUntil = DateTime.Now.Add(PauseDuration);
                    _recovering = true;
                    return true;
                }
            }

            /// <summary>记录一次成功；如果这次成功结束了一次暂停期则返回 true</summary>
            public bool RecordSuccess()
            {
                lock (this)
                {
                    _failures = 0;
                    _pausedUntil = DateTime.MinValue;
                    var recovering = _recovering;
                    _recovering = false;
                    return recovering;
                }
            }
        }

        private string ResolveEastSecid(string secid)
        {
            if (IndexSecids.Contains(secid))
            {
                // 顶部指数不能直接当东财代码用：港股、美股指数在东财的代码不同（如 us.IXIC 对应 100.NDX），
                // 否则腾讯取不到分时时，东财兜底对这些指数会取不到数据
                return EastmoneyClient.ToKlineSecid(secid);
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

        /// <summary>
        /// 刷新迷你走势：自选股，加上已加入悬浮条轮播的顶部指数。日常刷新只更新所属市场正在交易的标的，
        /// 休市市场的走势不会变化，保留上一次的结果；强制刷新（启动、手动刷新、添加自选股）时更新全部。
        /// 同一时间只允许一次刷新，未完成的刷新会被跳过。
        /// </summary>
        /// <param name="onlyTrading">true 表示只刷新所属市场正在交易的标的。</param>
        private async Task RefreshSparksAsync(bool onlyTrading)
        {
            if (_sparkBusy)
            {
                return;
            }

            _sparkBusy = true;
            try
            {
                var secids = GetSparkSecids();
                if (secids.Count == 0)
                {
                    _sparks.Clear();
                    _lastSparkFetch = DateTime.Now;
                    return;
                }

                if (onlyTrading)
                {
                    var now = DateTime.Now;
                    secids = secids
                        .Where(secid => MarketHours.IsTrading(MarketHours.MarketOf(secid), now))
                        .ToList();
                }

                await FetchSparksAsync(secids).ConfigureAwait(true);
                _lastSparkFetch = DateTime.Now;

                // 删除已移出自选股、也不再参与轮播的指数的走势。这里重新取一次列表，
                // 避免把请求期间刚勾选轮播的指数的走势误删
                var current = GetSparkSecids();
                foreach (var stale in _sparks.Keys.Where(k => !current.Contains(k)).ToList())
                {
                    _sparks.Remove(stale);
                }
            }
            finally
            {
                _sparkBusy = false;
            }
        }

        /// <summary>
        /// 刷新迷你走势并保存、推送给面板与网页：定时刷新与面板打开时的按需刷新共用。
        /// </summary>
        /// <param name="onlyTrading">true 表示只刷新所属市场正在交易的标的。</param>
        private async Task RefreshSparksOnDemandAsync(bool onlyTrading)
        {
            await RefreshSparksAsync(onlyTrading).ConfigureAwait(true);
            SaveSparksCache();
            WriteStrip();
            PushState();
        }

        /// <summary>
        /// 取需要迷你走势的全部标的：自选股，加上在悬浮条轮播中勾选的顶部指数。
        /// </summary>
        /// <returns>去重后的标的代码列表。</returns>
        private List<string> GetSparkSecids()
        {
            return _watchlist.Items
                .Select(item => item.Secid)
                .Concat(LoadStripIndices())
                .Distinct()
                .ToList();
        }

        /// <summary>
        /// 顶部指数加入轮播后立即补取它的迷你走势：只请求已加入轮播、但还没有走势数据的指数。
        /// 行情定时器只在交易时段刷新，休市期间勾选轮播也要能马上显示最近一个交易日的走势。
        /// </summary>
        private async Task RefreshIndexSparksAsync()
        {
            try
            {
                var missing = LoadStripIndices()
                    .Where(secid => !_sparks.ContainsKey(secid))
                    .ToList();
                if (missing.Count == 0)
                {
                    return;
                }

                await FetchSparksAsync(missing).ConfigureAwait(true);
                SaveSparksCache();
            }
            catch (Exception ex)
            {
                AppPaths.Log("index sparks: " + ex.Message);
            }
        }

        /// <summary>
        /// 向分时数据源请求指定标的的当日走势并写入迷你走势缓存；
        /// 数据源返回的点数不足 2 个（没有当日分时数据）时保留原有的走势。
        /// </summary>
        /// <param name="secids">需要刷新的标的代码。</param>
        private async Task FetchSparksAsync(List<string> secids)
        {
            if (secids.Count == 0)
            {
                return;
            }

            var quotesBySecid = _quotes.ToDictionary(q => q.Secid, q => q);
            var updated = new ConcurrentDictionary<string, Spark>();
            var limiter = new SemaphoreSlim(3);

            var tasks = secids.Select(async secid =>
            {
                await limiter.WaitAsync().ConfigureAwait(false);
                try
                {
                    var trends = await GetTrendsFromAnyAsync(secid).ConfigureAwait(false);
                    if (trends.Points.Count >= 2)
                    {
                        var prevClose = trends.PrevClose;
                        if (quotesBySecid.TryGetValue(secid, out var quote) && quote.PrevClose > 0)
                        {
                            prevClose = quote.PrevClose;
                        }

                        updated[secid] = new Spark
                        {
                            PrevClose = prevClose,
                            Points = Downsample(trends.Points, 40)
                        };
                    }
                }
                catch (Exception ex)
                {
                    AppPaths.Log("spark " + secid + ": " + ex.Message);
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
        }

        /// <summary>
        /// 检索证券（含指数），并把属于面板顶部指数列表的指数标记出来：这些指数已在顶部显示，不能加入自选股。
        /// </summary>
        /// <param name="query">代码或名称关键字。</param>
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

                foreach (var item in items.Where(item => item.IsIndex))
                {
                    item.InTopIndexList = IndexSecids.Contains(item.Market + "." + item.Code) ||
                                          TopIndexEastSecids.Contains(item.EastSecid);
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

        /// <summary>
        /// 把一只证券加入自选股。指数只在行情接口能取到它的行情时才允许添加（部分海外指数没有行情）。
        /// </summary>
        /// <param name="code">证券代码。</param>
        /// <param name="market">市场：0 深市、1 沪市、2 港股、3 美股；为负数时按代码格式推断。</param>
        /// <param name="name">名称，可以留空，留空时从行情接口取。</param>
        /// <param name="eastSecid">东方财富的代码，留空时按市场规则生成。</param>
        /// <param name="isIndex">是否为指数。</param>
        private async Task AddStockAsync(string code, int market, string name, string eastSecid, bool isIndex)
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
                var digits = code.Length >= 4 && code.Length <= 5 && code.All(char.IsDigit);

                // 港股指数的代码是字母（如恒生国企指数 HSCEI），其余港股的代码都是 4 到 5 位数字
                if (!digits && !(isIndex && code.All(char.IsLetterOrDigit)))
                {
                    Toast("港股需要 5 位数字代码");
                    return;
                }

                if (digits)
                {
                    code = code.PadLeft(5, '0');
                }
                else
                {
                    code = code.ToUpperInvariant();
                }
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

            // 指数：行情接口必须能取到它的行情才允许添加；名称留空时同样从行情接口取名称
            var quoteFound = false;
            if (isIndex || string.IsNullOrWhiteSpace(name))
            {
                try
                {
                    var quotes = await _tencent.GetQuotesAsync(new[] { secid }, IndexSecids).ConfigureAwait(true);
                    var quote = quotes.FirstOrDefault();
                    if (quote != null)
                    {
                        quoteFound = true;
                        if (string.IsNullOrWhiteSpace(name))
                        {
                            name = quote.Name;
                        }
                    }
                }
                catch (Exception ex)
                {
                    AppPaths.Log("add validate: " + ex.Message);
                }

                if (!quoteFound && string.IsNullOrWhiteSpace(name) && !string.IsNullOrEmpty(eastSecid))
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

                if (isIndex && !quoteFound)
                {
                    Toast("该指数暂不支持行情，无法添加");
                    return;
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

            // 上面的 _sparks.Clear() 连顶部指数的迷你走势一起清掉了，这里补回来，悬浮条上的指数才不会缺走势
            _ = RefreshIndexSparksAsync();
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
            var payload = BuildStatePayload();
            Emit(payload);

            // 浏览器独立视图：把同一份状态推送给网页，网页无需高频轮询
            var handlers = StatePublished;
            if (handlers == null)
            {
                return;
            }

            try
            {
                handlers(payload);
            }
            catch (Exception ex)
            {
                AppPaths.Log("state publish: " + ex.Message);
            }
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
                stripIndices = StripSettingsStore.Load().StripIndices ?? new List<string>(),
                marketOpen = MarketHours.IsOpen(DateTime.Now),
                markets = MarketHours.GetStatuses(DateTime.Now),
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
            StatePublished = null;
            _marketTimer.Stop();
            _sparkTimer.Stop();
            _weatherTimer.Stop();
            _detailTimer.Stop();
            _searchCts?.Cancel();
            _eastmoney.Dispose();
            _tencent.Dispose();
            _weatherClient.Dispose();
            _clipboard.Dispose();
            _power.Dispose();
        }
    }
}
