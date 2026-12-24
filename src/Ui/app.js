//------------------------------------------------------------------------------
// 文件名   : app.js
// 所属项目 : TaskbarWidget（面板前端 src/Ui）
// 功能说明 : 面板单页应用脚本。负责「股票 / 天气 / 剪贴板」三个页签与个股详情的渲染和
//             交互（点击复制、删除、搜索过滤、内联二次确认、涨幅排序、手动刷新行情、
//             轮播多选（自选股与顶部 8 个指数）、自选股拖拽排序），并通过 WebView2 消息桥与主机
//             WidgetController 通信。
//             运行模式：
//               host —— WebView2 面板：window.chrome.webview 收发消息，功能完整
//               web  —— 浏览器独立视图：仅股票，通过 /api/* 轮询
//               demo —— 直接打开 index.html：内置演示数据，仅用于预览
// 备注     : * 走势曲线（迷你走势、分时图）以昨收价（0%）为分界线：分界线以上为红色，以下为绿色
//             * 检索支持指数；已显示在顶部指数列表中的 8 个指数不能加入自选股，
//               但可以在管理模式里勾选加入悬浮条轮播
//             * 分时图的十字线气泡显示时间、价格与涨幅（相对昨收）
//             * 剪贴板的「表格」记录（Excel 等复制的单元格区域）在列表里按行列预览
//------------------------------------------------------------------------------

(() => {
  'use strict';

  const app = document.getElementById('app');
  const toastEl = document.getElementById('toast');
  const hostBridge = window.chrome && window.chrome.webview;
  // The panel is also served over https (widget.local), so protocol alone cannot
  // distinguish it from the browser view. Only true browser pages run in web mode.
  const webMode = !hostBridge && (location.protocol === 'http:' || location.protocol === 'https:');
  if (webMode) {
    document.documentElement.classList.add('web');
    document.body.classList.add('web');
  }
  const INDEX_ORDER = [
    '1.000001', '1.000688', '0.399001', '0.399006',
    'hk.HSI', 'hk.HSTECH', 'us.IXIC', 'us.INX'
  ];
  const INDEX_NAMES = {
    '1.000001': '上证指数',
    '1.000688': '科创50',
    '0.399001': '深证成指',
    '0.399006': '创业板指',
    'hk.HSI': '恒生指数',
    'hk.HSTECH': '恒生科技',
    'us.IXIC': '纳斯达克',
    'us.INX': '标普500'
  };
  const PERIODS = [
    { key: 'minute', label: '分时' },
    { key: 'day', label: '日线' },
    { key: 'week', label: '周线' },
    { key: 'month', label: '月线' },
    { key: 'year', label: '年线' }
  ];

  const MA_CONFIG = [
    { n: 5, label: 'MA5', color: '#f59e0b' },
    { n: 10, label: 'MA10', color: '#3b82f6' },
    { n: 20, label: 'MA20', color: '#a855f7' },
    { n: 30, label: 'MA30', color: '#14b8a6' },
    { n: 60, label: 'MA60', color: '#ef4444' },
    { n: 120, label: 'MA120', color: '#64748b' }
  ];

  // 页签定义与本地存储键（用于记住上次停留的页签）
  const TABS = [
    { key: 'stock', label: '股票', icon: 'stock' },
    { key: 'weather', label: '天气', icon: 'weather' },
    { key: 'clipboard', label: '剪贴板', icon: 'clipboard' },
    { key: 'tools', label: '工具', icon: 'tools' }
  ];

  // 定时工具页支持的操作（与主机 PowerScheduler 的操作名一一对应）
  const POWER_ACTIONS = [
    { key: 'lock', label: '锁屏', icon: 'lock' },
    { key: 'sleep', label: '睡眠', icon: 'sleep' },
    { key: 'hibernate', label: '休眠', icon: 'hibernate' },
    { key: 'shutdown', label: '关机', icon: 'shutdown' }
  ];
  const TAB_KEY = 'tw.tab';

  // 涨幅排序的本地存储键（取消排序时移除）
  const SORT_KEY = 'tw.sort';

  // 剪贴板记录类型 → 中文名
  const CLIP_KINDS = { text: '文本', link: '链接', table: '表格', file: '文件', image: '图片' };

  // 列表中表格记录最多预览的行数与列数，完整内容见悬停提示
  const CLIP_TABLE_ROWS = 3;
  const CLIP_TABLE_COLS = 4;

  // 手动刷新行情的最长等待时间（毫秒）：超时后恢复刷新按钮，避免图标一直旋转
  const REFRESH_TIMEOUT = 15000;

  let state = {
    weather: null,
    quotes: [],
    sparks: {},
    watchlist: [],
    stripIndices: [], // 参与悬浮条轮播的顶部指数标识（由主机下发）
    markets: [], // 三地市场开盘状态：[{ key, name, phase, label }]
    updatedAt: null
  };
  let view = 'home';
  let navStack = [];
  let detailSecid = null;
  let detailPeriod = 'day';
  let lastDetail = null;
  let detailStatus = null; // 分时数据的请求状态：{ secid, text }，只在图表尚无数据时作为占位提示显示
  let lastKline = null;
  let tab = 'stock';
  let powerSchedule = null; // 主机下发的定时任务：{ action, label, dueAt, remaining }，无任务时为 null
  let toolAction = 'lock'; // 工具页当前选择的操作
  let toolMode = 'countdown'; // 工具页定时方式：countdown 倒计时 / at 指定时刻
  let toolMinutes = 30; // 倒计时模式的分钟数
  let toolAt = '18:00'; // 指定时刻模式的 HH:mm
  let powerTickTimer = null; // 工具页剩余时间每秒刷新的计时器
  let animateNext = false;
  let clipItems = [];
  let clipLoaded = false;
  let clipPaused = false;
  let clipMax = 100;
  let clipQuery = '';
  let confirmClear = false;
  let confirmTimer = null;
  let pendingId = '';
  let pendingTimer = null;
  let flashId = '';
  let flashTimer = null;
  let chartKind = 'kline';
  let chartPoints = [];
  let chartPrevClose = 0;
  let chartViewCount = 0;
  let chartEnd = 0;
  let chartRenderWidth = 360;
  let chartRenderHeight = 240;
  let chartDragging = false;
  let chartDragX = 0;
  let chartDragEnd = 0;
  let chartDragMoved = false;
  let searchOpen = false;
  let searchQuery = '';
  let searchResults = [];
  let searchTimer = null;
  let toastTimer = null;
  let manageMode = false;
  // 涨幅排序：none 自选顺序 / desc 从高到低 / asc 从低到高
  let sortMode = 'none';
  let rowDrag = null;
  let suppressRowClick = false;
  // 拖动排序期间到达的行情更新：先记下，动画结束后再重绘
  let stateDirty = false;
  // 手动刷新行情进行中为 true；收到新的行情数据或等待超时后恢复为 false
  let refreshing = false;
  let refreshTimer = null;
  let host = false;

  const bridge = (() => {
    const webview = window.chrome && window.chrome.webview;
    if (webview) {
      host = true;
      webview.addEventListener('message', event => onHostMessage(event.data));
      return { post: message => webview.postMessage(message) };
    }

    if (webMode) {
      return { post: message => handleWebRequest(message) };
    }

    return { post: () => {} };
  })();

  // ---------------------------------------------------------------- utils

  function esc(value) {
    return String(value == null ? '' : value).replace(/[&<>"']/g, ch => ({
      '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;'
    }[ch]));
  }

  function fmt(value, digits) {
    const number = Number(value);
    return Number.isFinite(number) ? number.toFixed(digits == null ? 2 : digits) : '--';
  }

  function fmtSigned(value, digits) {
    const number = Number(value);
    if (!Number.isFinite(number)) return '--';
    return (number > 0 ? '+' : '') + number.toFixed(digits == null ? 2 : digits);
  }

  function pctText(value) {
    const number = Number(value);
    if (!Number.isFinite(number)) return '--';
    return fmtSigned(number) + '%';
  }

  function trendClass(value) {
    const number = Number(value);
    if (!Number.isFinite(number) || Math.abs(number) < 0.0001) return 'flat';
    return number > 0 ? 'up' : 'down';
  }

  function codeText(quote) {
    if (!quote) return '';
    const secid = quote.secid || '';
    const prefix = secid.startsWith('hk.')
      ? 'HK'
      : secid.startsWith('us.')
        ? 'US'
        : quote.market === 1 ? 'SH' : quote.market === 0 ? 'SZ' : '';
    return prefix + (quote.code || '');
  }

  function fmtBig(value, suffix) {
    const number = Number(value);
    if (!Number.isFinite(number) || number <= 0) return '--';
    if (number >= 1e8) return (number / 1e8).toFixed(2) + '亿' + (suffix || '');
    if (number >= 1e4) return (number / 1e4).toFixed(2) + '万' + (suffix || '');
    return number.toFixed(0) + (suffix || '');
  }

  /**
   * 按亿、万、千三个量级格式化大数值，用于 K 线提示中的成交量和成交额。
   * @param {number} value 原始数值。
   * @param {string} [unit] 单位文字，如「手」「股」「元」。
   * @returns {string} 形如 3.45亿元、1234.56万手、12.34千股；数据缺失时返回 --。
   */
  function fmtUnit(value, unit) {
    const number = Number(value);
    const suffix = unit || '';
    if (!Number.isFinite(number) || number <= 0) return '--';
    if (number >= 1e8) return (number / 1e8).toFixed(2) + '亿' + suffix;
    if (number >= 1e4) return (number / 1e4).toFixed(2) + '万' + suffix;
    if (number >= 1e3) return (number / 1e3).toFixed(2) + '千' + suffix;
    return number.toFixed(0) + suffix;
  }

  function timeText(value) {
    if (!value) return '';
    const date = new Date(value);
    if (Number.isNaN(date.getTime())) return '';
    return date.toLocaleTimeString('zh-CN', { hour: '2-digit', minute: '2-digit' });
  }

  /**
   * 取得标的所属市场的标识。
   * @param {string} secid 标的代码。
   * @returns {string} cn（A股）/ hk（港股）/ us（美股）。
   */
  function marketKey(secid) {
    const id = secid || '';
    return id.startsWith('hk.') ? 'hk' : id.startsWith('us.') ? 'us' : 'cn';
  }

  /**
   * 取得标的所属市场的开盘状态。
   * @param {string} secid 标的代码。
   * @returns {object|null} 市场状态 { key, name, phase, label }；没有状态数据时返回 null。
   */
  function marketOf(secid) {
    const key = marketKey(secid);
    return state.markets.find(market => market.key === key) || null;
  }

  /**
   * 判断标的所属市场是否处于正式交易时段（用于标注行情是否为实时）。
   * @param {string} secid 标的代码。
   * @returns {boolean} 正式交易中为 true。
   */
  function isRegularOpen(secid) {
    const market = marketOf(secid);
    return !!market && market.phase === 'open';
  }

  /**
   * 生成市场状态胶囊：绿色 = 正式交易中，黄色 = 竞价或盘前盘后交易，红色 = 闭市。
   * @param {object} market 市场状态：{ key, name, phase, label }。
   * @returns {string} 胶囊的 HTML 字符串。
   */
  function marketChip(market) {
    return '<span class="mkt ' + esc(market.phase) + '">' +
      '<i></i>' + esc(market.name) + ' ' + esc(market.label) + '</span>';
  }

  /**
   * 生成三地市场（A股 / 港股 / 美股）状态栏；主机尚未推送市场状态时返回空串。
   * @returns {string} 状态栏的 HTML 字符串。
   */
  function marketBarHtml() {
    if (!state.markets.length) return '';
    return '<div class="market-bar">' + state.markets.map(marketChip).join('') + '</div>';
  }

  function showToast(text) {
    if (!text) return;
    toastEl.textContent = text;
    toastEl.classList.add('show');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => toastEl.classList.remove('show'), 2200);
  }

  // ---------------------------------------------------------------- icons

  // 线性图标路径（24 × 24 视图框，描边跟随 currentColor）
  const ICONS = {
    stock: '<polyline points="3 17 9 11 13 15 21 7"/><polyline points="15 7 21 7 21 13"/>',
    weather: '<circle cx="12" cy="12" r="4"/><path d="M12 2v2M12 20v2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M2 12h2M20 12h2M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4"/>',
    clipboard: '<path d="M9 4h6a1 1 0 0 1 1 1v1H8V5a1 1 0 0 1 1-1z"/><path d="M9 4H7a2 2 0 0 0-2 2v13a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V6a2 2 0 0 0-2-2h-2"/><path d="M9 12h6M9 16h4"/>',
    table: '<rect x="3" y="4" width="18" height="16" rx="2"/><path d="M3 10h18M3 15h18M9 4v16M15 4v16"/>',
    plus: '<path d="M12 5v14M5 12h14"/>',
    // 涨幅排序：未排序（仅横条）/ 从高到低（向下箭头）/ 从低到高（向上箭头）
    sort: '<path d="M4 7h16M4 12h10M4 17h5"/>',
    sortDesc: '<path d="M7 5v13"/><path d="M3.5 14.5L7 18l3.5-3.5"/><path d="M14 6h6M14 12h5M14 18h4"/>',
    sortAsc: '<path d="M7 19V6"/><path d="M3.5 9.5L7 6l3.5 3.5"/><path d="M14 6h6M14 12h5M14 18h4"/>',
    // 刷新行情：顺时针旋转的箭头
    refresh: '<path d="M20 12a8 8 0 1 1-2.34-5.66L21 10"/><path d="M21 4v6h-6"/>',
    menu: '<path d="M4 7h16M4 12h16M4 17h16"/>',
    external: '<path d="M14 4h6v6"/><path d="M20 4l-9 9"/><path d="M19 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V6a1 1 0 0 1 1-1h5"/>',
    check: '<polyline points="5 12 10 17 19 7"/>',
    search: '<circle cx="11" cy="11" r="7"/><path d="M20 20l-4-4"/>',
    pause: '<rect x="6" y="5" width="4" height="14" rx="1"/><rect x="14" y="5" width="4" height="14" rx="1"/>',
    play: '<path d="M8 5l11 7-11 7z" fill="currentColor" stroke="none"/>',
    trash: '<path d="M4 7h16"/><path d="M9 7V5a1 1 0 0 1 1-1h4a1 1 0 0 1 1 1v2"/><path d="M6 7l1 13a1 1 0 0 0 1 1h8a1 1 0 0 0 1-1l1-13"/><path d="M10 11v6M14 11v6"/>',
    text: '<path d="M5 6h14"/><path d="M5 12h14"/><path d="M5 18h9"/>',
    link: '<path d="M10 14a4 4 0 0 0 5.7 0l3-3a4 4 0 0 0-5.7-5.7l-1.5 1.5"/><path d="M14 10a4 4 0 0 0-5.7 0l-3 3a4 4 0 0 0 5.7 5.7l1.5-1.5"/>',
    file: '<path d="M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z"/><path d="M14 3v5h5"/>',
    image: '<rect x="3" y="5" width="18" height="14" rx="2"/><circle cx="9" cy="10" r="1.6"/><path d="M21 16l-5-5-9 8"/>',
    drop: '<path d="M12 3s6 6.6 6 11a6 6 0 0 1-12 0c0-4.4 6-11 6-11z"/>',
    wind: '<path d="M3 8h11a3 3 0 1 0-3-3"/><path d="M3 12h16a3 3 0 1 1-3 3"/><path d="M3 16h7a2.5 2.5 0 1 1-2.5 2.5"/>',
    umbrella: '<path d="M12 3a9 9 0 0 1 9 9H3a9 9 0 0 1 9-9z"/><path d="M12 12v6a2 2 0 0 0 4 0"/>',
    sunrise: '<path d="M12 9a5 5 0 0 0-5 5h10a5 5 0 0 0-5-5z"/><path d="M12 3v2M5.6 6.6l1.4 1.4M18.4 6.6L17 8M3 17h18M3 21h18"/>',
    // 工具页签与定时操作
    tools: '<circle cx="12" cy="12" r="8"/><path d="M12 7.5v4.5l3 1.8"/>',
    lock: '<rect x="5" y="11" width="14" height="9" rx="2"/><path d="M8 11V8a4 4 0 0 1 8 0v3"/>',
    sleep: '<path d="M20 14.5A8.5 8.5 0 0 1 9.5 4a8.5 8.5 0 1 0 10.5 10.5z"/>',
    hibernate: '<path d="M12 3v18M4.2 7.5l15.6 9M19.8 7.5l-15.6 9"/>',
    shutdown: '<path d="M12 3v8"/><path d="M6.6 6.2a8 8 0 1 0 10.8 0"/>'
  };

  /**
   * 生成内联 SVG 图标。
   * @param {string} name ICONS 中的图标名。
   * @returns {string} SVG 标签字符串；图标名不存在时返回空串。
   */
  function icon(name) {
    const body = ICONS[name];
    if (!body) return '';
    return '<svg class="ic" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" ' +
      'stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">' + body + '</svg>';
  }

  function weatherKind(code) {
    const value = Number(code);
    if (value === 0) return 'sun';
    if (value === 1 || value === 2) return 'partly';
    if (value === 3) return 'cloud';
    if (value === 45 || value === 48) return 'fog';
    if ([51, 53, 55, 56, 57, 61, 63, 65, 66, 67, 80, 81, 82].includes(value)) return 'rain';
    if ([71, 73, 75, 77, 85, 86].includes(value)) return 'snow';
    if ([95, 96, 99].includes(value)) return 'thunder';
    return 'cloud';
  }

  const CLOUD_PATH = '<path d="M19 45h25a10.5 10.5 0 0 0 1.2-20.9A15 15 0 0 0 16.7 29 9 9 0 0 0 19 45z" fill="#bcc8da"/>';

  function weatherSvg(code, isDay) {
    const kind = weatherKind(code);
    const sun = '<circle cx="32" cy="32" r="12" fill="#ffd36b"/>' +
      '<g stroke="#ffd36b" stroke-width="3" stroke-linecap="round">' +
      '<line x1="32" y1="6" x2="32" y2="13"/><line x1="32" y1="51" x2="32" y2="58"/>' +
      '<line x1="6" y1="32" x2="13" y2="32"/><line x1="51" y1="32" x2="58" y2="32"/>' +
      '<line x1="13.6" y1="13.6" x2="18.6" y2="18.6"/><line x1="45.4" y1="45.4" x2="50.4" y2="50.4"/>' +
      '<line x1="50.4" y1="13.6" x2="45.4" y2="18.6"/><line x1="18.6" y1="45.4" x2="13.6" y2="50.4"/>' +
      '</g>';

    const moon = '<path d="M43 10a21 21 0 1 0 11 34A18 18 0 0 1 43 10z" fill="#c9d6ea"/>' +
      '<circle cx="24" cy="22" r="1.6" fill="#94a6c4"/><circle cx="20" cy="34" r="1.1" fill="#94a6c4"/>';

    let inner;
    if (kind === 'sun') {
      inner = isDay === false ? moon : sun;
    } else if (kind === 'partly') {
      inner = '<circle cx="43" cy="20" r="9" fill="#ffd36b"/>' +
        '<g stroke="#ffd36b" stroke-width="2.4" stroke-linecap="round">' +
        '<line x1="43" y1="5" x2="43" y2="9"/><line x1="43" y1="31" x2="43" y2="35"/>' +
        '<line x1="28" y1="20" x2="32" y2="20"/><line x1="54" y1="20" x2="58" y2="20"/>' +
        '</g>' +
        '<path d="M16 47h26a10 10 0 0 0 1-19.9A15 15 0 0 0 14 31 9 9 0 0 0 16 47z" fill="#cdd9e9"/>';
    } else if (kind === 'rain') {
      inner = CLOUD_PATH +
        '<g stroke="#4d8fdc" stroke-width="3" stroke-linecap="round">' +
        '<line x1="23" y1="50" x2="20" y2="57"/><line x1="33" y1="50" x2="30" y2="57"/>' +
        '<line x1="43" y1="50" x2="40" y2="57"/></g>';
    } else if (kind === 'snow') {
      inner = CLOUD_PATH +
        '<g fill="#8dbbeb"><circle cx="23" cy="53" r="2"/><circle cx="33" cy="56" r="2"/><circle cx="43" cy="53" r="2"/></g>';
    } else if (kind === 'thunder') {
      inner = CLOUD_PATH + '<path d="M35 47l-8 11h6l-3 8 11-13h-6l3-6z" fill="#f2b93b"/>';
    } else if (kind === 'fog') {
      inner = '<path d="M19 39h25a10.5 10.5 0 0 0 1.2-20.9A15 15 0 0 0 16.7 23 9 9 0 0 0 19 39z" fill="#bcc8da"/>' +
        '<g stroke="#aab7cb" stroke-width="3" stroke-linecap="round">' +
        '<line x1="14" y1="47" x2="45" y2="47"/><line x1="20" y1="55" x2="50" y2="55"/></g>';
    } else if (kind === 'cloud') {
      inner = '<path d="M19 45h25a10.5 10.5 0 0 0 1.2-20.9A15 15 0 0 0 16.7 29 9 9 0 0 0 19 45z" fill="#aab7cb"/>';
    } else {
      inner = CLOUD_PATH;
    }

    return '<svg viewBox="0 0 64 64" xmlns="http://www.w3.org/2000/svg">' + inner + '</svg>';
  }

  // ---------------------------------------------------------------- data helpers

  function getIndices() {
    return INDEX_ORDER.map(secid => {
      const found = state.quotes.find(quote => quote.secid === secid);
      if (found) return found;
      return {
        secid,
        code: secid.split('.')[1],
        market: 1,
        name: INDEX_NAMES[secid],
        price: 0,
        changePercent: 0,
        isIndex: true,
        placeholder: true
      };
    });
  }

  function getStocks() {
    const map = new Map(state.quotes.map(quote => [quote.secid, quote]));
    return state.watchlist.map(item => {
      const secid = watchSecid(item);
      const quote = map.get(secid);
      if (quote) return quote;
      return {
        secid,
        code: item.code,
        market: item.market,
        name: item.name || item.code,
        price: 0,
        changePercent: 0,
        isIndex: false,
        placeholder: true
      };
    });
  }

  function quoteByName(secid) {
    return state.quotes.find(quote => quote.secid === secid) || null;
  }

  function priceText(quote) {
    return quote && quote.price > 0 ? fmt(quote.price) : '--';
  }

  function pctFor(quote) {
    return quote && quote.price > 0 ? pctText(quote.changePercent) : '--';
  }

  /**
   * 把走势折线按分界线（昨收价，即 0%）拆成上下两部分的 SVG 路径：分界线以上为 up（红色），
   * 分界线以下为 down（绿色）。跨过分界线的一段在交点处拆开，交点同时作为两段的端点，曲线保持连续。
   * @param {Array<number>} values 走势数值，依次对应各个点。
   * @param {number} base 分界线对应的数值（昨收价）。
   * @param {Function} x 取第 index 个点横坐标的函数。
   * @param {Function} y 取某个数值对应纵坐标的函数。
   * @returns {object} { up, down, upArea, downArea }：分界线上下两侧的折线路径，
   *   以及折线与分界线之间区域的填充路径（用于渐变底色）。
   */
  function splitLinePaths(values, base, x, y) {
    const baseline = y(base);
    const lines = { up: [], down: [] };

    // 把一段线接到同侧上一段的末尾；与上一段不相连时另起一段
    function append(side, from, to) {
      const group = lines[side];
      const last = group[group.length - 1];
      if (last && Math.abs(last[last.length - 1][0] - from[0]) < 0.01 &&
          Math.abs(last[last.length - 1][1] - from[1]) < 0.01) {
        last.push(to);
      } else {
        group.push([from, to]);
      }
    }

    for (let i = 1; i < values.length; i++) {
      const from = [x(i - 1), y(values[i - 1])];
      const to = [x(i), y(values[i])];
      const fromUp = values[i - 1] >= base;
      const toUp = values[i] >= base;
      if (fromUp === toUp) {
        append(fromUp ? 'up' : 'down', from, to);
        continue;
      }

      // 这一段跨过分界线：求它与分界线的交点
      const ratio = (base - values[i - 1]) / (values[i] - values[i - 1]);
      const cross = [from[0] + (to[0] - from[0]) * ratio, baseline];
      append(fromUp ? 'up' : 'down', from, cross);
      append(fromUp ? 'down' : 'up', cross, to);
    }

    const toLine = line => line
      .map((point, index) => (index ? 'L' : 'M') + point[0].toFixed(1) + ' ' + point[1].toFixed(1))
      .join(' ');
    const toArea = line => {
      const start = line[0];
      const end = line[line.length - 1];
      const edge = ' ' + baseline.toFixed(1);
      // 曲线 → 终点垂直落到基准线 → 沿基准线回到起点 → 闭合，
      // 底部必须是水平的基准线，不能直接连到曲线起点
      return toLine(line) +
        ' L' + end[0].toFixed(1) + edge +
        ' L' + start[0].toFixed(1) + edge + ' Z';
    };

    return {
      up: lines.up.map(toLine).join(' '),
      down: lines.down.map(toLine).join(' '),
      upArea: lines.up.map(toArea).join(' '),
      downArea: lines.down.map(toArea).join(' ')
    };
  }

  /**
   * 生成红、绿两个纵向渐变的定义：红色渐变自上而下变淡，绿色渐变自下而上变淡，
   * 分别作为分界线上方、下方区域的底色。
   * @param {string} id 渐变 id 的前缀。
   * @returns {string} <defs> 内容的 HTML 片段。
   */
  function splitGradientDefs(id) {
    return '<linearGradient id="' + id + 'u" x1="0" y1="0" x2="0" y2="1">' +
      '<stop offset="0" stop-color="#e14b4b" stop-opacity=".26"/>' +
      '<stop offset="1" stop-color="#e14b4b" stop-opacity="0"/></linearGradient>' +
      '<linearGradient id="' + id + 'd" x1="0" y1="0" x2="0" y2="1">' +
      '<stop offset="0" stop-color="#0f9d67" stop-opacity="0"/>' +
      '<stop offset="1" stop-color="#0f9d67" stop-opacity=".26"/></linearGradient>';
  }

  function sparkSvg(spark) {
    const empty = '<svg class="spark" viewBox="0 0 160 40" preserveAspectRatio="none">' +
      '<line x1="0" y1="20" x2="160" y2="20" stroke="rgba(55,65,81,.5)" stroke-dasharray="3 4"/></svg>';
    if (!spark || !Array.isArray(spark.points) || spark.points.length < 2) return empty;

    const points = spark.points.map(Number).filter(Number.isFinite);
    if (points.length < 2) return empty;

    const base = Number(spark.prevClose) > 0 ? Number(spark.prevClose) : points[0];
    const min = Math.min(...points, base);
    const max = Math.max(...points, base);
    const range = max - min || 1;
    const width = 160;
    const height = 40;
    const pad = 2;
    const x = index => pad + index * (width - pad * 2) / (points.length - 1);
    const y = value => pad + (height - pad * 2) * (1 - (value - min) / range);
    // 以昨收价（0%）为分界线：分界线以上红色，以下绿色
    const parts = splitLinePaths(points, base, x, y);
    const gradientId = 'sp' + Math.random().toString(36).slice(2, 8);

    return '<svg class="spark" viewBox="0 0 160 40" preserveAspectRatio="none">' +
      '<defs>' + splitGradientDefs(gradientId) + '</defs>' +
      '<line x1="0" y1="' + y(base).toFixed(1) + '" x2="160" y2="' + y(base).toFixed(1) +
      '" stroke="rgba(55,65,81,.5)" stroke-dasharray="3 4"/>' +
      '<path d="' + parts.upArea + '" fill="url(#' + gradientId + 'u)"/>' +
      '<path d="' + parts.downArea + '" fill="url(#' + gradientId + 'd)"/>' +
      '<path d="' + parts.down + '" fill="none" stroke="#0f9d67" stroke-width="1.6" ' +
      'stroke-linejoin="round" stroke-linecap="round"/>' +
      '<path d="' + parts.up + '" fill="none" stroke="#e14b4b" stroke-width="1.6" ' +
      'stroke-linejoin="round" stroke-linecap="round"/>' +
      '</svg>';
  }

  // ---------------------------------------------------------------- home

  /**
   * 生成一个顶部指数的卡片；管理模式下名称前带有悬浮条轮播多选框，已勾选轮播的卡片高亮。
   * @param {object} index 指数行情。
   * @returns {string} 卡片的 HTML 字符串。
   */
  function indexChip(index) {
    const name = '<span class="nm">' + esc(index.name) + '</span>';
    if (!manageMode) {
      return '<div class="chip" data-secid="' + esc(index.secid) + '">' + name +
        '<span class="px ' + trendClass(index.changePercent) + '">' + priceText(index) + '</span>' +
        '<span class="pc ' + trendClass(index.changePercent) + '">' + pctFor(index) + '</span>' +
        '</div>';
    }

    const on = isStripSelected(index.secid);
    return '<div class="chip selectable' + (on ? ' in-strip' : '') + '" data-secid="' +
      esc(index.secid) + '">' +
      '<span class="chip-head">' + stripCheckHtml(index.secid) + name + '</span>' +
      '<span class="px ' + trendClass(index.changePercent) + '">' + priceText(index) + '</span>' +
      '<span class="pc ' + trendClass(index.changePercent) + '">' + pctFor(index) + '</span>' +
      '</div>';
  }

  /**
   * 全部 8 个指数的卡片（面板 4 × 2 网格 / 浏览器视图单行）。
   * @returns {string} HTML 片段。
   */
  function indexChipsHtml() {
    return getIndices().map(indexChip).join('');
  }

  /**
   * 渲染浏览器独立视图的自选股首页：三地市场开盘状态、8 个指数、自选股网格与工具按钮
   * （刷新 / 涨幅排序 / 添加 / 管理），布局与面板股票页保持一致。
   */
  function renderWebHome() {
    const all = getStocks();
    const stocks = stocksForView(all);
    const chips = getIndices().map(indexChip).join('');
    const sort = sortState();
    // 轮播计数包含自选股与顶部 8 个指数中勾选了轮播的
    const stripCount = all.filter(quote => isStripSelected(quote.secid)).length +
      INDEX_ORDER.filter(secid => isStripSelected(secid)).length;

    const cards = stocks.map(quote => {
      const check = manageMode ? stripCheckHtml(quote.secid) : '';
      const actions = manageMode
        ? '<div class="web-card-actions">' +
          '<button class="mini-btn" data-action="up" title="上移">↑</button>' +
          '<button class="mini-btn" data-action="down" title="下移">↓</button>' +
          '<button class="mini-btn danger" data-action="remove" title="删除">×</button>' +
          '</div>'
        : '';
      return '<div class="web-stock-card' + (manageMode ? ' manage' : '') +
        '" data-secid="' + esc(quote.secid) + '">' +
        '<div class="web-card-head">' + check +
        '<span class="web-name">' + esc(quote.name) + '</span>' +
        '<span class="web-code">' + esc(codeText(quote)) + '</span>' + actions +
        '</div>' +
        '<div class="web-price-row"><span class="web-price ' + trendClass(quote.changePercent) + '">' +
        priceText(quote) + '</span><span class="web-change ' + trendClass(quote.changePercent) + '">' +
        pctFor(quote) + '</span></div>' +
        '<div class="web-spark">' + sparkSvg(state.sparks[quote.secid]) + '</div>' +
        '</div>';
    }).join('');

    const marketBar = marketBarHtml();

    let footLeft = state.updatedAt ? '<span>更新 ' + timeText(state.updatedAt) + '</span>' : '<span></span>';
    let footRight;
    if (manageMode) {
      footLeft = '<div class="strip-bulk">' +
        '<span class="foot-label">悬浮条</span>' +
        '<button type="button" class="foot-btn" id="stripAllBtn" title="全部加入悬浮条轮播">全选</button>' +
        '<button type="button" class="foot-btn" id="stripNoneBtn" title="全部移出悬浮条轮播">全不选</button></div>';
      footRight = '<span>勾选轮播 · 长按拖动排序 · ↑↓ 移动 · × 删除</span>';
    } else if (sort.label) {
      footRight = '<span>共 ' + stocks.length + ' 只 · ' + sort.label + '</span>';
    } else {
      footRight = '<span>共 ' + stocks.length + ' 只</span>';
    }

    const addPanel = searchOpen
      ? '<div class="web-add">' +
        '<div class="web-add-head"><span>添加自选股</span>' +
        '<button type="button" class="watch-tool" id="addClose" title="关闭">×</button></div>' +
        '<div class="search-box open"><input class="search-input" id="searchInput" maxlength="24" ' +
        'placeholder="代码 / 名称，支持 A股、ETF、指数、港股、美股" value="' + esc(searchQuery) + '"></div>' +
        '<div class="search-results' + (searchQuery ? ' open' : '') + '">' +
        searchResultsHtml() + '</div></div>'
      : '';

    app.innerHTML =
      '<div class="web-home' + (manageMode ? ' manage' : '') + '">' +
      '<div class="web-head">' +
      '<div class="web-head-main">' +
      '<div class="web-title"><span>自选股</span>' +
      (manageMode
        ? '<span class="strip-count' + (stripCount ? '' : ' none') + '">轮播 ' + stripCount + ' / ' +
          (all.length + INDEX_ORDER.length) + '</span>'
        : '') +
      (marketBar ? '<div class="web-market">' + marketBar + '</div>' : '') +
      '</div><div class="web-sub">共 ' + all.length + ' 只' +
      (state.updatedAt ? ' · 更新 ' + timeText(state.updatedAt) : '') + '</div></div>' +
      '<div class="web-tools">' +
      '<button class="watch-tool' + (refreshing ? ' busy' : '') + '" id="refreshTool" title="' +
      (refreshing ? '刷新中…' : '刷新股价') + '"' + (refreshing ? ' disabled' : '') + '>' +
      icon('refresh') + '</button>' +
      '<button class="watch-tool' + (manageMode || sortMode === 'none' ? '' : ' active') + '" id="sortBtn"' +
      (manageMode ? ' disabled title="管理模式按自选顺序显示"' : ' title="' + sort.title + '"') + '>' +
      icon(sort.icon) + '</button>' +
      '<button class="watch-tool" id="addBtn" title="添加自选股">' + icon('plus') + '</button>' +
      '<button class="watch-tool' + (manageMode ? ' active' : '') + '" id="manageBtn" title="' +
      (manageMode ? '完成管理' : '管理悬浮窗') + '">' + icon(manageMode ? 'check' : 'menu') + '</button>' +
      '</div></div>' +
      addPanel +
      '<section class="web-index-bar' + (manageMode ? ' managing' : '') + '">' + chips + '</section>' +
      '<div class="web-stock-grid">' +
      (cards || '<div class="web-empty">' +
        (manageMode ? '暂无自选股' : '暂无自选股，点击右上角 ＋ 添加股票') + '</div>') +
      '</div>' +
      '<div class="web-foot">' + footLeft + footRight + '</div>' +
      '</div>';
    bindSearch();
  }

  /**
   * 渲染根视图：按当前页签分发到股票 / 天气 / 剪贴板 / 工具页面，并同步页签栏状态。
   */
  function renderHome() {
    if (webMode) {
      renderWebHome();
      return;
    }

    if (tab === 'weather') renderWeatherTab();
    else if (tab === 'clipboard') renderClipboardTab();
    else if (tab === 'tools') renderToolsTab();
    else renderStockTab();
    syncTabbar();
  }

  /**
   * 股票页要显示的自选股列表：开启涨幅排序且不在管理模式时按当前涨跌幅排序，否则保持自选顺序。
   * @param {Array} stocks 自选顺序的个股行情。
   * @returns {Array} 待渲染的个股列表；没有行情数据的个股排在末尾，涨跌幅相同的保持自选顺序。
   */
  function stocksForView(stocks) {
    if (sortMode === 'none' || manageMode) return stocks;
    const rank = quote => quote.price > 0 && Number.isFinite(Number(quote.changePercent))
      ? Number(quote.changePercent)
      : -Infinity;
    return stocks
      .map((quote, index) => ({ quote, index, rank: rank(quote) }))
      .sort((a, b) => (sortMode === 'desc' ? b.rank - a.rank : a.rank - b.rank) || a.index - b.index)
      .map(entry => entry.quote);
  }

  /**
   * 涨幅排序开关的当前状态。
   * @returns {{icon: string, title: string, label: string}} 图标名、按钮提示、底部状态文字。
   */
  function sortState() {
    if (sortMode === 'desc') {
      return { icon: 'sortDesc', title: '当前：涨幅从高到低，点击改为从低到高', label: '涨幅从高到低' };
    }
    if (sortMode === 'asc') {
      return { icon: 'sortAsc', title: '当前：涨幅从低到高，点击取消排序', label: '涨幅从低到高' };
    }
    return { icon: 'sort', title: '按涨幅从高到低排序', label: '' };
  }

  /**
   * 读取上次使用的涨幅排序方式，读取失败或未设置时为自选顺序。
   * @returns {string} none / desc / asc。
   */
  function loadSort() {
    try {
      const saved = localStorage.getItem(SORT_KEY);
      if (saved === 'desc' || saved === 'asc') return saved;
    } catch {
      // localStorage 不可用时使用默认值
    }
    return 'none';
  }

  /**
   * 记住涨幅排序方式；取消排序时移除存储项。
   */
  function saveSort() {
    try {
      if (sortMode === 'none') localStorage.removeItem(SORT_KEY);
      else localStorage.setItem(SORT_KEY, sortMode);
    } catch {
      // 存储不可用时忽略
    }
  }

  /**
   * 涨幅排序开关三态循环：取消 → 从高到低 → 从低到高 → 取消。
   */
  function cycleSort() {
    sortMode = sortMode === 'none' ? 'desc' : sortMode === 'desc' ? 'asc' : 'none';
    saveSort();
    renderHome();
  }

  /**
   * 切换刷新按钮的「刷新中」状态：只更新按钮本身，不重绘整个页面。
   * @param {boolean} value true 为开始刷新（图标旋转、按钮禁用），false 为结束刷新。
   */
  function setRefreshing(value) {
    refreshing = value;
    clearTimeout(refreshTimer);
    const button = document.getElementById('refreshTool');
    if (button) {
      button.classList.toggle('busy', value);
      if (value) button.setAttribute('disabled', '');
      else button.removeAttribute('disabled');
      button.title = value ? '刷新中…' : '刷新股价';
    }
    if (value) refreshTimer = setTimeout(() => setRefreshing(false), REFRESH_TIMEOUT);
  }

  /**
   * 手动刷新全部行情：通知主机强制刷新指数与自选股行情，等待期间按钮显示为刷新中。
   * 浏览器独立视图通过本地 Web 服务的 /api/refresh 触发同样的刷新。
   */
  function requestRefresh() {
    if (refreshing || (!host && !webMode)) return;
    setRefreshing(true);
    bridge.post({ type: 'refresh' });
  }

  /**
   * 个股或顶部指数是否参与悬浮条轮播；主机未下发个股的勾选字段（旧版本数据）时默认勾选。
   * @param {string} secid 个股或顶部指数的标识。
   * @returns {boolean} 是否轮播。
   */
  function isStripSelected(secid) {
    // 顶部指数不在自选列表里，是否轮播由主机下发的勾选列表决定
    if (INDEX_ORDER.indexOf(secid) >= 0) return state.stripIndices.indexOf(secid) >= 0;
    const item = state.watchlist.find(entry => watchSecid(entry) === secid);
    return !item || item.showInStrip !== false;
  }

  /**
   * 更新本地的轮播勾选状态（自选列表里的个股 / 顶部指数勾选列表），行情推送重绘时勾选保持一致。
   * @param {string} secid 个股或顶部指数的标识。
   * @param {boolean} selected 是否轮播。
   */
  function applyStripSelected(secid, selected) {
    if (INDEX_ORDER.indexOf(secid) >= 0) {
      const at = state.stripIndices.indexOf(secid);
      if (selected && at < 0) state.stripIndices.push(secid);
      else if (!selected && at >= 0) state.stripIndices.splice(at, 1);
      return;
    }

    const item = state.watchlist.find(entry => watchSecid(entry) === secid);
    if (item) item.showInStrip = selected;
  }

  /**
   * 生成悬浮条轮播多选框的 HTML（管理模式的个股行首与顶部指数卡片共用）。
   * @param {string} secid 个股或顶部指数的标识。
   * @returns {string} 多选框的 HTML 字符串。
   */
  function stripCheckHtml(secid) {
    const on = isStripSelected(secid);
    return '<button type="button" class="strip-check' + (on ? ' on' : '') +
      '" data-secid="' + esc(secid) + '" role="checkbox" aria-checked="' + on + '" title="' +
      (on ? '正在悬浮条轮播，点击取消' : '未参与悬浮条轮播，点击勾选') + '">' + icon('check') + '</button>';
  }

  /**
   * 勾选 / 取消一个个股或顶部指数的悬浮条轮播：先更新本地状态并重绘（轮播计数同步变化），再通知主机保存。
   * @param {Element} box 被点击的多选框。
   */
  function toggleStrip(box) {
    const secid = box.dataset.secid;
    const next = !isStripSelected(secid);
    applyStripSelected(secid, next);
    if (host) bridge.post({ type: 'setStrip', secid, selected: next });
    renderHome();
  }

  /**
   * 全部加入 / 移出悬浮条轮播（自选股与顶部 8 个指数）。
   * @param {boolean} selected true 为全选，false 为全不选。
   */
  function setStripAll(selected) {
    state.watchlist.forEach(item => { item.showInStrip = selected; });
    state.stripIndices = selected ? INDEX_ORDER.slice() : [];
    if (host) bridge.post({ type: 'setStripAll', selected });
    renderHome();
  }

  /**
   * 记住自选股列表的滚动位置（以首个可见行为锚点），供重绘后恢复。
   * @returns {object|null} 锚点信息；列表不存在或未滚动时为 null。
   */
  function captureListAnchor() {
    const list = document.querySelector('.stock-rows');
    if (!list || list.scrollTop <= 0) return null;
    const top = list.getBoundingClientRect().top;
    const rows = list.querySelectorAll('.stock-row');
    for (let i = 0; i < rows.length; i++) {
      const rect = rows[i].getBoundingClientRect();
      if (rect.bottom > top + 1) return { secid: rows[i].dataset.secid, offset: rect.top - top };
    }
    return null;
  }

  /**
   * 恢复 captureListAnchor 记录的滚动位置；锚点行已不存在时保持默认位置。
   * @param {object|null} anchor 锚点信息。
   */
  function restoreListAnchor(anchor) {
    const list = document.querySelector('.stock-rows');
    if (!anchor || !list) return;
    const row = list.querySelector('.stock-row[data-secid="' + anchor.secid + '"]');
    if (!row) return;
    list.scrollTop += row.getBoundingClientRect().top - list.getBoundingClientRect().top - anchor.offset;
  }

  /**
   * 渲染「股票」页：标题与工具按钮、8 个指数、自选股列表，以及可展开的添加面板。
   *             开启涨幅排序时列表按涨跌幅显示；管理模式下自选股行首与顶部指数卡片显示轮播多选框并恢复自选顺序。
   */
  function renderStockTab() {
    const all = getStocks();
    const stocks = stocksForView(all);
    const chips = indexChipsHtml();
    const sort = sortState();
    // 轮播计数包含自选股与顶部 8 个指数中勾选了轮播的
    const stripCount = all.filter(quote => isStripSelected(quote.secid)).length +
      INDEX_ORDER.filter(secid => isStripSelected(secid)).length;

    const rows = stocks.map(quote => {
      const actions = manageMode
        ? '<div class="stock-actions">' +
          '<button class="mini-btn" data-action="up" title="上移">↑</button>' +
          '<button class="mini-btn" data-action="down" title="下移">↓</button>' +
          '<button class="mini-btn danger" data-action="remove" title="删除">×</button>' +
          '</div>'
        : '';

      let head = '';
      let spark = '<div class="spark-wrap">' + sparkSvg(state.sparks[quote.secid]) + '</div>';
      if (manageMode) {
        // 管理模式：行首为轮播多选框，隐藏迷你走势为名称和操作按钮让位
        head = stripCheckHtml(quote.secid);
        spark = '';
      }

      return '<div class="stock-row" data-secid="' + esc(quote.secid) + '">' + head +
        '<div class="stock-id" title="' + esc(quote.name) + '"><div class="stock-name">' + esc(quote.name) + '</div>' +
        '<div class="stock-code">' + esc(codeText(quote)) + '</div></div>' +
        spark +
        '<div class="stock-quote"><div class="stock-price">' + priceText(quote) + '</div>' +
        '<div class="stock-change ' + trendClass(quote.changePercent) + '">' + pctFor(quote) + '</div></div>' +
        actions + '</div>';
    }).join('');

    let footLeft = '<span>' + (state.updatedAt ? '更新 ' + timeText(state.updatedAt) : '') + '</span>';
    let footRight;
    if (manageMode) {
      footLeft = '<div class="strip-bulk">' +
        '<span class="foot-label">悬浮条</span>' +
        '<button type="button" class="foot-btn" id="stripAllBtn" title="全部加入悬浮条轮播">全选</button>' +
        '<button type="button" class="foot-btn" id="stripNoneBtn" title="全部移出悬浮条轮播">全不选</button></div>';
      footRight = '<span>勾选轮播 · 拖动排序 · ↑↓ 移动 · × 删除</span>';
    } else if (sort.label) {
      footRight = '<span>共 ' + stocks.length + ' 只 · ' + sort.label + '</span>';
    } else {
      footRight = '<span>共 ' + stocks.length + ' 只' + (stocks.length > 6 ? ' · 滚动查看' : '') + '</span>';
    }

    const empty = '<div class="watch-empty"><div class="plus">＋</div>' +
      '<div>还没有自选股</div><div class="small">点击右上角 ＋ 添加股票</div></div>';

    const addPanel = '<div class="watch-add">' +
      '<div class="watch-add-head"><span>添加自选股</span>' +
      '<button class="watch-tool" id="addClose" title="关闭">×</button></div>' +
      '<div class="search-box open"><input class="search-input" id="searchInput" maxlength="24" ' +
      'placeholder="代码 / 名称，支持 A股、ETF、指数、港股、美股" value="' + esc(searchQuery) + '"></div>' +
      '<div class="search-results' + (searchOpen && searchQuery ? ' open' : '') + '">' +
      searchResultsHtml() + '</div>' +
      '</div>';

    const anchor = captureListAnchor();
    app.innerHTML =
      '<div class="home' + (animateNext ? ' enter' : '') + '">' +
      '<section class="card page watch' + (manageMode ? ' manage' : '') + (searchOpen ? ' adding' : '') + '">' +
      '<div class="watch-inner">' +
      '<div class="watch-head">' +
      '<div class="watch-title">自选股' +
      (manageMode
        ? '<span class="strip-count' + (stripCount ? '' : ' none') + '">轮播 ' + stripCount + ' / ' +
          (all.length + INDEX_ORDER.length) + '</span>'
        : '') +
      '<div class="watch-tools">' +
      '<button class="watch-tool' + (refreshing ? ' busy' : '') + '" id="refreshTool" title="' +
      (refreshing ? '刷新中…' : '刷新股价') + '"' + (refreshing ? ' disabled' : '') + '>' +
      icon('refresh') + '</button>' +
      '<button class="watch-tool' + (manageMode || sortMode === 'none' ? '' : ' active') + '" id="sortBtn"' +
      (manageMode ? ' disabled title="管理模式按自选顺序显示"' : ' title="' + sort.title + '"') + '>' +
      icon(sort.icon) + '</button>' +
      '<button class="watch-tool" id="addBtn" title="添加自选股">' + icon('plus') + '</button>' +
      '<button class="watch-tool' + (manageMode ? ' active' : '') + '" id="manageBtn" title="' +
      (manageMode ? '完成管理' : '管理自选股') + '">' + icon(manageMode ? 'check' : 'menu') + '</button>' +
      '<button class="watch-tool" id="webBtn" title="在浏览器中打开">' + icon('external') + '</button>' +
      '</div></div>' +
      marketBarHtml() +
      '<div class="indices" id="indexStrip">' + chips + '</div>' +
      '</div>' +
      '<div class="stock-rows">' + (stocks.length ? rows : empty) + '</div>' +
      '<div class="watch-foot">' + footLeft + footRight + '</div>' +
      '</div>' +
      addPanel +
      '</section>' +
      '</div>';
    restoreListAnchor(anchor);

    animateNext = false;
    bindSearch();
  }

  // ---------------------------------------------------------------- tabs

  /**
   * 读取上次停留的页签；浏览器独立视图固定为股票页，读取失败时返回默认值。
   * @returns {string} stock / weather / clipboard / tools。
   */
  function loadTab() {
    if (webMode) return 'stock';
    try {
      const saved = localStorage.getItem(TAB_KEY);
      if (TABS.some(item => item.key === saved)) return saved;
    } catch {
      // localStorage 不可用时使用默认页签
    }
    return 'stock';
  }

  /**
   * 记住当前页签，下次打开面板时恢复。
   */
  function saveTab() {
    try {
      localStorage.setItem(TAB_KEY, tab);
    } catch {
      // 存储不可用时忽略
    }
  }

  /**
   * 切换页签：若正处在详情等二级视图，先通知主机结束详情；随后重置页内临时状态并重新渲染。
   * @param {string} next 目标页签：stock / weather / clipboard / tools。
   */
  function switchTab(next) {
    if (next === tab || !TABS.some(item => item.key === next)) return;

    if (view !== 'home') {
      bridge.post({ type: 'closeDetail' });
      detailSecid = null;
      detailPeriod = 'day';
      lastDetail = null;
      lastKline = null;
      navStack = [];
    }

    resetAddPanel();
    cancelClearConfirm();
    clipQuery = '';
    tab = next;
    view = 'home';
    animateNext = true;
    saveTab();

    if (tab === 'clipboard') bridge.post({ type: 'getClipboard' });
    if (tab === 'tools') {
      // 切到工具页时向主机索取当前任务，避免错过面板关闭期间的状态变化
      bridge.post({ type: 'getPowerSchedule' });
    } else {
      stopPowerTick();
    }
    renderHome();
  }

  /**
   * 同步页签栏：仅在面板模式的根视图显示，并高亮当前页签。
   */
  function syncTabbar() {
    const bar = document.getElementById('tabbar');
    if (!bar) return;

    const show = !webMode && view === 'home';
    bar.hidden = !show;
    app.classList.toggle('tabbed', show);
    if (!show) return;

    if (!bar.childElementCount) {
      bar.innerHTML = TABS.map(item =>
        '<button class="tab-btn" data-tab="' + item.key + '" role="tab">' +
        icon(item.icon) + '<span>' + item.label + '</span></button>'
      ).join('');
    }

    bar.querySelectorAll('.tab-btn').forEach(btn => {
      const active = btn.dataset.tab === tab;
      btn.classList.toggle('active', active);
      btn.setAttribute('aria-selected', active ? 'true' : 'false');
    });
  }

  // ---------------------------------------------------------------- tools tab

  /**
   * 把秒数格式化为 HH:mm:ss。
   * @param {number} seconds 剩余秒数。
   * @returns {string} 倒计时文本。
   */
  function remainText(seconds) {
    const total = Math.max(0, Math.floor(Number(seconds) || 0));
    const pad = value => String(value).padStart(2, '0');
    return pad(Math.floor(total / 3600)) + ':' +
      pad(Math.floor((total % 3600) / 60)) + ':' + pad(total % 60);
  }

  /**
   * 把任务执行时刻格式化为「今天 18:30」「明天 08:00」或「12月26日 09:00」。
   * @param {number} dueAt 执行时刻的毫秒时间戳。
   * @returns {string} 可读时间文本。
   */
  function dueText(dueAt) {
    const date = new Date(Number(dueAt));
    if (!Number.isFinite(date.getTime())) return '--';
    const pad = value => String(value).padStart(2, '0');
    const hm = pad(date.getHours()) + ':' + pad(date.getMinutes());
    const today = new Date();
    const dayStart = new Date(date.getFullYear(), date.getMonth(), date.getDate()).getTime();
    const todayStart = new Date(today.getFullYear(), today.getMonth(), today.getDate()).getTime();
    const days = Math.round((dayStart - todayStart) / 86400000);
    if (days === 0) return '今天 ' + hm;
    if (days === 1) return '明天 ' + hm;
    return (date.getMonth() + 1) + '月' + date.getDate() + '日 ' + hm;
  }

  /**
   * 停止工具页的剩余时间刷新计时器。
   */
  function stopPowerTick() {
    if (powerTickTimer) {
      clearInterval(powerTickTimer);
      powerTickTimer = null;
    }
  }

  /**
   * 刷新工具页任务卡片上的剩余时间；任务卡片不在页面上时自动停止计时。
   */
  function updatePowerRemain() {
    const el = document.getElementById('toolRemain');
    if (!el) {
      stopPowerTick();
      return;
    }

    if (!powerSchedule) return;
    const remain = powerSchedule.dueAt - Date.now();
    el.textContent = remainText(remain / 1000);
    // 剩余不足 1 分钟时标红提醒
    el.classList.toggle('soon', remain <= 60000);
  }

  /**
   * 启动工具页的每秒倒计时刷新。
   */
  function startPowerTick() {
    stopPowerTick();
    updatePowerRemain();
    powerTickTimer = setInterval(updatePowerRemain, 1000);
  }

  /**
   * 渲染工具页：定时任务卡片、操作选择、定时方式与开始 / 取消按钮。
   */
  function renderToolsTab() {
    const actions = POWER_ACTIONS.map(item =>
      '<button class="tool-action' + (item.key === toolAction ? ' active' : '') +
      '" data-action="' + item.key + '">' + icon(item.icon) + '<span>' + item.label + '</span></button>'
    ).join('');

    const task = powerSchedule
      ? '<div class="tool-task">' +
          '<div class="tool-task-main">' +
            '<div class="tool-task-title">' + esc(powerSchedule.label) +
              '<span class="tool-task-at">' + esc(dueText(powerSchedule.dueAt)) + '</span></div>' +
            '<div class="tool-task-remain" id="toolRemain">' + remainText(powerSchedule.remaining) + '</div>' +
          '</div>' +
          '<button id="cancelScheduleBtn" class="tool-cancel">取消</button>' +
        '</div>'
      : '<div class="tool-task empty">' + icon('tools') + '<span>未设定定时任务</span></div>';

    const fields = toolMode === 'countdown'
      ? '<div class="tool-count">' +
          '<input id="toolMinutes" type="number" min="1" max="10080" value="' + (Number(toolMinutes) || 30) + '">' +
          '<span>分钟后执行</span>' +
        '</div>' +
        '<div class="tool-quick">' + [15, 30, 60, 120].map(minutes =>
          '<button class="tool-quick-btn' + (minutes === Number(toolMinutes) ? ' active' : '') +
          '" data-min="' + minutes + '">' + minutes + ' 分钟</button>').join('') + '</div>'
      : '<div class="tool-count">' +
          '<input id="toolAt" type="time" value="' + esc(toolAt) + '">' +
          '<span>执行时刻</span>' +
        '</div>' +
        '<div class="tool-hint">已过的时间自动按明天计算</div>';

    app.innerHTML =
      '<div class="home"><section class="card view-card tools-card">' +
        '<div class="tools-head">' +
          '<div class="tools-title">定时工具</div>' +
          '<div class="tools-sub">到点自动执行，关闭面板不影响计时</div>' +
        '</div>' +
        '<div class="tools-body">' +
          task +
          '<div class="tools-label">操作</div>' +
          '<div class="tool-actions">' + actions + '</div>' +
          '<div class="tools-label">定时方式</div>' +
          '<div class="tool-modes">' +
            '<button class="tool-mode' + (toolMode === 'countdown' ? ' active' : '') +
              '" data-mode="countdown">倒计时</button>' +
            '<button class="tool-mode' + (toolMode === 'at' ? ' active' : '') +
              '" data-mode="at">指定时刻</button>' +
          '</div>' +
          '<div class="tool-fields">' + fields + '</div>' +
          '<button id="scheduleBtn" class="tool-primary">开始计时</button>' +
          '<div class="tools-tip">定时任务仅在 TaskbarWidget 运行期间有效；' +
            '睡眠、休眠或关机前请先保存工作。</div>' +
        '</div>' +
      '</section></div>';

    if (powerSchedule) startPowerTick();
  }

  /**
   * 提交定时任务：按当前模式计算执行时刻（毫秒时间戳）并发送给主机。
   */
  function submitPowerSchedule() {
    let dueAt = 0;
    if (toolMode === 'countdown') {
      const minutes = Math.floor(Number(toolMinutes));
      if (!Number.isFinite(minutes) || minutes < 1) {
        showToast('请输入 1 分钟以上的倒计时');
        return;
      }

      if (minutes > 10080) {
        showToast('倒计时不能超过 7 天');
        return;
      }

      dueAt = Date.now() + minutes * 60000;
    } else {
      const match = /^(\d{1,2}):(\d{2})$/.exec(toolAt || '');
      if (!match) {
        showToast('请输入 HH:mm 格式的时间');
        return;
      }

      const hours = Number(match[1]);
      const minutes = Number(match[2]);
      if (hours > 23 || minutes > 59) {
        showToast('时间格式不正确');
        return;
      }

      const at = new Date();
      at.setHours(hours, minutes, 0, 0);
      // 今天的时间已过则顺延到明天
      if (at.getTime() <= Date.now() + 1000) at.setDate(at.getDate() + 1);
      dueAt = at.getTime();
    }

    bridge.post({ type: 'setPowerSchedule', action: toolAction, dueAt });
  }

  /**
   * 工具页点击处理：操作选择、定时方式切换、快捷分钟数、开始计时与取消任务。
   * @param {Event} event 点击事件。
   */
  function handleToolsClick(event) {
    const action = event.target.closest('.tool-action[data-action]');
    if (action) {
      toolAction = action.dataset.action;
      renderToolsTab();
      return;
    }

    const mode = event.target.closest('.tool-mode[data-mode]');
    if (mode) {
      toolMode = mode.dataset.mode;
      renderToolsTab();
      return;
    }

    const quick = event.target.closest('.tool-quick-btn[data-min]');
    if (quick) {
      toolMinutes = Number(quick.dataset.min);
      renderToolsTab();
      return;
    }

    if (event.target.closest('#scheduleBtn')) {
      submitPowerSchedule();
      return;
    }

    if (event.target.closest('#cancelScheduleBtn')) {
      bridge.post({ type: 'cancelPowerSchedule' });
    }
  }

  // ---------------------------------------------------------------- weather tab

  /**
   * 整数文本：四舍五入，非数字返回 --。
   * @param {number} value 数值。
   * @returns {string} 整数文本。
   */
  function intText(value) {
    const number = Number(value);
    return Number.isFinite(number) ? String(Math.round(number)) : '--';
  }

  /**
   * 天气页主视觉主题：按天气种类（晴天区分昼夜）返回类名。
   * @param {object} weather 天气数据。
   * @returns {string} 形如 k-sun / k-night / k-rain 的类名。
   */
  function weatherTheme(weather) {
    const kind = weatherKind(weather.weatherCode);
    if (kind === 'sun' && weather.isDay === false) return 'k-night';
    return 'k-' + kind;
  }

  /**
   * 空气质量等级对应的类名（aqi-1 优 ～ aqi-6 严重）。
   * @param {number} aqi 空气质量指数。
   * @returns {string} 类名。
   */
  function aqiClass(aqi) {
    const value = Number(aqi);
    if (!(value > 0)) return 'aqi-0';
    if (value <= 50) return 'aqi-1';
    if (value <= 100) return 'aqi-2';
    if (value <= 150) return 'aqi-3';
    if (value <= 200) return 'aqi-4';
    if (value <= 300) return 'aqi-5';
    return 'aqi-6';
  }

  /**
   * 生成一个指标小块。
   * @param {string} iconName 图标名。
   * @param {string} key 指标名称。
   * @param {string} value 指标值。
   * @param {boolean} wide 是否使用更宽的列。
   * @returns {string} HTML 片段。
   */
  function wxTile(iconName, key, value, wide) {
    return '<div class="wxp-tile' + (wide ? ' wide' : '') + '">' +
      '<div class="k">' + icon(iconName) + esc(key) + '</div>' +
      '<div class="v">' + esc(value) + '</div></div>';
  }

  /**
   * 取前 6 天有效的逐日预报（最低 / 最高气温均为数字）。
   * @param {Array} daily 逐日预报。
   * @returns {Array} 有效的预报项。
   */
  function weatherDays(daily) {
    return (Array.isArray(daily) ? daily : [])
      .filter(day => Number.isFinite(Number(day.min)) && Number.isFinite(Number(day.max)))
      .slice(0, 6);
  }

  /**
   * 逐日温度范围条：以这 6 天的最低 / 最高气温为量程，画出每天的温度区间。
   * @param {Array} days 有效的逐日预报。
   * @returns {string} HTML 片段。
   */
  function weatherDaysHtml(days) {
    if (!days.length) return '<div class="chart-empty">暂无预报数据</div>';

    const lows = days.map(day => Number(day.min));
    const highs = days.map(day => Number(day.max));
    const lowest = Math.min(...lows);
    const highest = Math.max(...highs);
    const span = Math.max(1, highest - lowest);

    return days.map((day, index) => {
      const low = Number(day.min);
      const high = Number(day.max);
      const left = (low - lowest) / span * 100;
      const right = (highest - high) / span * 100;
      return '<div class="wxp-day' + (index === 0 ? ' today' : '') + '">' +
        '<span class="day">' + esc(day.weekday) + '</span>' +
        '<span class="ico">' + weatherSvg(day.code, true) + '</span>' +
        '<span class="desc">' + esc(describe(day.code)) + '</span>' +
        '<span class="lo">' + Math.round(low) + '°</span>' +
        '<span class="wxp-range"><i style="left:' + left.toFixed(1) + '%;right:' + right.toFixed(1) + '%"></i></span>' +
        '<span class="hi">' + Math.round(high) + '°</span>' +
        '</div>';
    }).join('');
  }

  /**
   * 渲染「天气」页：主视觉 + 指标 + 12 小时温度曲线 + 逐日温度范围。
   */
  function renderWeatherTab() {
    const weather = state.weather;

    if (!weather) {
      app.innerHTML =
        '<div class="home' + (animateNext ? ' enter' : '') + '">' +
        '<section class="card page wxp-page">' +
        '<div class="sk wxp-sk-hero"></div>' +
        '<div class="wxp-tiles">' + '<div class="sk wxp-sk-tile"></div>'.repeat(4) + '</div>' +
        '<div class="sk wxp-sk-block"></div>' +
        '<div class="sk wxp-sk-block last"></div>' +
        '</section></div>';
      animateNext = false;
      return;
    }

    const aqi = Number(weather.aqi) > 0 ? Math.round(Number(weather.aqi)) : 0;
    const days = weatherDays(weather.daily);

    app.innerHTML =
      '<div class="home' + (animateNext ? ' enter' : '') + '">' +
      '<section class="card page wxp-page">' +
      '<div class="wxp-hero ' + weatherTheme(weather) + '">' +
      '<span class="wxp-icon">' + weatherSvg(weather.weatherCode, weather.isDay) + '</span>' +
      '<div class="wxp-main">' +
      '<div class="wxp-temp">' + intText(weather.temp) + '<sup>°</sup></div>' +
      '<div class="wxp-desc">' + esc(weather.text) + '</div>' +
      '<div class="wxp-city">' + esc(weather.city) +
      (weather.updatedAt ? ' · 更新 ' + timeText(weather.updatedAt) : '') + '</div>' +
      '</div>' +
      '<div class="wxp-badges">' +
      '<span class="wxp-badge"><span class="k">体感</span>' + intText(weather.feelsLike) + '°</span>' +
      '<span class="wxp-badge ' + aqiClass(aqi) + '"><i class="dot"></i>' +
      (aqi > 0 ? esc(weather.aqiText) + ' ' + aqi : '空气质量 --') + '</span>' +
      '</div>' +
      '</div>' +
      '<div class="wxp-tiles">' +
      wxTile('drop', '湿度', intText(weather.humidity) + '%') +
      wxTile('wind', '风速', fmt(weather.windSpeed, 1) + ' km/h') +
      wxTile('umbrella', '降水概率', intText(weather.precipProb || 0) + '%') +
      wxTile('sunrise', '日出 / 日落', (weather.sunrise || '--') + ' / ' + (weather.sunset || '--'), true) +
      '</div>' +
      '<div class="wxp-block">' +
      '<div class="wxp-block-head"><span class="wxp-block-title">未来 12 小时</span>' +
      '<span class="wxp-block-sub">气温 °C</span></div>' +
      '<div class="wxp-hourly" id="wxHourly"></div>' +
      '</div>' +
      '<div class="wxp-block">' +
      '<div class="wxp-block-head"><span class="wxp-block-title">逐日预报</span>' +
      '<span class="wxp-block-sub">最低 / 最高 °C</span></div>' +
      '<div class="wxp-days">' + weatherDaysHtml(days) + '</div>' +
      '</div>' +
      '</section>' +
      '</div>';

    animateNext = false;

    // 曲线按容器实际尺寸绘制，保证图中文字为真实字号
    const box = document.getElementById('wxHourly');
    if (box) {
      box.innerHTML = tempChart(
        weather.hourly || [],
        Math.max(240, Math.floor(box.clientWidth)),
        Math.max(60, Math.floor(box.clientHeight))
      );
    }
  }

  function statBlock(key, value) {
    return '<div class="wx-stat"><div class="k">' + esc(key) + '</div><div class="v">' + esc(value) + '</div></div>';
  }

  // ---------------------------------------------------------------- clipboard tab

  /**
   * 把字节数格式化为便于阅读的大小。
   * @param {number} bytes 字节数。
   * @returns {string} 形如 1.2 MB / 34 KB / 512 B；无效时返回空串。
   */
  function fmtSize(bytes) {
    const number = Number(bytes);
    if (!Number.isFinite(number) || number <= 0) return '';
    if (number >= 1048576) return (number / 1048576).toFixed(1) + ' MB';
    if (number >= 1024) return Math.round(number / 1024) + ' KB';
    return Math.round(number) + ' B';
  }

  /**
   * 取路径中的文件名部分（兼容 \ 与 /）。
   * @param {string} path 完整路径。
   * @returns {string} 文件名。
   */
  function fileName(path) {
    return String(path).replace(/^.*[\\/]/, '');
  }

  /**
   * 取链接的主机名，解析失败时返回空串。
   * @param {string} url 链接。
   * @returns {string} 主机名，如 github.com。
   */
  function hostName(url) {
    try {
      return new URL(url).host;
    } catch {
      return '';
    }
  }

  /**
   * 剪贴板记录的时间：今天只显示时分，昨天加「昨天」，同年显示月日，否则显示年月日。
   * @param {string} value ISO 时间字符串。
   * @returns {string} 时间文本。
   */
  function clipTime(value) {
    if (!value) return '';
    const date = new Date(value);
    if (Number.isNaN(date.getTime())) return '';
    const pad = n => String(n).padStart(2, '0');
    const clock = pad(date.getHours()) + ':' + pad(date.getMinutes());
    const now = new Date();
    const dayStart = d => new Date(d.getFullYear(), d.getMonth(), d.getDate()).getTime();
    const diffDays = Math.round((dayStart(now) - dayStart(date)) / 86400000);
    if (diffDays === 0) return clock;
    if (diffDays === 1) return '昨天 ' + clock;
    if (date.getFullYear() === now.getFullYear()) return (date.getMonth() + 1) + '月' + date.getDate() + '日';
    return date.getFullYear() + '/' + (date.getMonth() + 1) + '/' + date.getDate();
  }

  /**
   * 规范化记录类型：未知类型按文本处理。
   * @param {object} item 剪贴板记录。
   * @returns {string} text / link / table / file / image。
   */
  function clipKind(item) {
    return CLIP_KINDS[item.kind] ? item.kind : 'text';
  }

  /**
   * 解析表格记录的文字：单元格以制表符分隔、行以换行分隔。
   * 含换行 / 制表符 / 双引号的单元格由 Excel 用双引号包裹，内部的双引号写成两个。
   * @param {string} text 表格记录的文字。
   * @returns {string[][]} 二维数组：每个元素是一行的单元格列表。
   */
  function parseTableText(text) {
    const source = String(text == null ? '' : text);
    const rows = [];
    let row = [];
    let cell = '';
    let quoted = false;

    for (let i = 0; i < source.length; i++) {
      const ch = source[i];
      if (quoted) {
        if (ch !== '"') {
          cell += ch;
        } else if (source[i + 1] === '"') {
          cell += '"';
          i++;
        } else {
          quoted = false;
        }
      } else if (ch === '"' && cell === '') {
        quoted = true;
      } else if (ch === '\t') {
        row.push(cell);
        cell = '';
      } else if (ch === '\r' || ch === '\n') {
        if (ch === '\r' && source[i + 1] === '\n') i++;
        row.push(cell);
        cell = '';
        rows.push(row);
        row = [];
      } else {
        cell += ch;
      }
    }

    // 末尾没有换行符时，补收最后一个单元格与最后一行
    if (cell !== '' || row.length) {
      row.push(cell);
      rows.push(row);
    }

    return rows;
  }

  /**
   * 计算表格的列数：取各行单元格数的最大值。
   * @param {string[][]} rows 二维数组：每个元素是一行的单元格列表。
   * @returns {number} 列数；空表格为 0。
   */
  function tableColumnCount(rows) {
    return rows.reduce((widest, cells) => Math.max(widest, cells.length), 0);
  }

  /**
   * 生成表格记录的紧凑预览：最多显示前几行、前几列，多出的列以省略号结尾。
   * @param {string[][]} rows 二维数组：每个元素是一行的单元格列表。
   * @returns {string} HTML 片段。
   */
  function clipTableHtml(rows) {
    const shown = (rows || []).slice(0, CLIP_TABLE_ROWS);
    const cols = Math.max(1, Math.min(CLIP_TABLE_COLS, tableColumnCount(shown)));
    const body = shown.map(cells => {
      const parts = [];
      for (let i = 0; i < cols; i++) {
        parts.push('<td>' + esc(i < cells.length ? cells[i] : '') + '</td>');
      }
      if (cells.length > cols) {
        parts.push('<td class="more">…</td>');
      }
      return '<tr>' + parts.join('') + '</tr>';
    }).join('');

    return body ? '<table class="clip-table">' + body + '</table>'
      : '<div class="clip-text">（空内容）</div>';
  }

  /**
   * 计算一条记录在列表中显示的内容文字、悬停提示和元信息。
   * @param {object} item 剪贴板记录。
   * @param {string} kind 规范化后的类型。
   * @returns {{ text: string, title: string, meta: string, rows: string[][]|null }} 显示信息；
   *          rows 为表格记录解析出的单元格（仅 table，其余为 null）。
   */
  function clipInfo(item, kind) {
    const time = clipTime(item.copiedAt);
    const count = Number(item.copyCount) > 1 ? '×' + Number(item.copyCount) : '';
    let text = '';
    let title = '';
    let extra = '';
    let rows = null;

    if (kind === 'file') {
      const files = Array.isArray(item.files) ? item.files.filter(Boolean) : [];
      text = files.length > 1
        ? fileName(files[0]) + ' 等 ' + files.length + ' 个文件'
        : (files[0] || '');
      title = files.join('\n');
      extra = files.length ? files.length + ' 项' : '';
    } else if (kind === 'image') {
      const width = Number(item.imageWidth);
      const height = Number(item.imageHeight);
      text = width > 0 && height > 0 ? '图片（' + width + ' × ' + height + '）' : '图片';
      extra = fmtSize(item.size);
    } else {
      text = String(item.text == null ? '' : item.text);
      if (kind === 'table') {
        rows = parseTableText(text);
        extra = rows.length + ' 行 × ' + tableColumnCount(rows) + ' 列';
        title = rows.slice(0, 20).map(cells => cells.join(' | ')).join('\n') +
          (rows.length > 20 ? '\n…' : '');
      } else {
        title = text.slice(0, 300);
        extra = kind === 'link' ? hostName(text) : text.length + ' 字';
      }
    }

    return {
      text: text || '（空内容）',
      title,
      rows,
      meta: [CLIP_KINDS[kind], extra, time, count].filter(Boolean).join(' · ')
    };
  }

  /**
   * 生成一条剪贴板记录行。
   * @param {object} item 剪贴板记录。
   * @returns {string} HTML 片段。
   */
  function clipRowHtml(item) {
    const kind = clipKind(item);
    const info = clipInfo(item, kind);
    const stateClass = item.id === flashId ? ' copied' : (item.id === pendingId ? ' copying' : '');

    return '<div class="clip-row' + stateClass + '" data-id="' + esc(item.id) + '"' +
      (info.title ? ' title="' + esc(info.title) + '"' : '') + '>' +
      '<div class="clip-thumb k-' + kind + '">' + icon(kind) +
      (item.thumbUrl ? '<img loading="lazy" alt="" src="' + esc(item.thumbUrl) + '">' : '') +
      '</div>' +
      '<div class="clip-main">' +
      (kind === 'table' ? clipTableHtml(info.rows) : '<div class="clip-text">' + esc(info.text) + '</div>') +
      '<div class="clip-meta">' + esc(info.meta) + '</div></div>' +
      '<div class="clip-state"><span class="clip-ok">' + icon('check') + '已复制</span>' +
      '<button class="clip-del" data-del="' + esc(item.id) + '" title="删除这条记录">×</button></div>' +
      '</div>';
  }

  /**
   * 剪贴板列表内容：加载中显示骨架屏，有关键字时按内容过滤，无记录时显示空状态。
   * @returns {string} HTML 片段。
   */
  function clipboardListHtml() {
    if (!clipLoaded) {
      return ('<div class="clip-sk"><div class="sk thumb"></div><div class="lines">' +
        '<div class="sk l1"></div><div class="sk l2"></div></div></div>').repeat(6);
    }

    const query = clipQuery.toLowerCase();
    const items = query
      ? clipItems.filter(item => clipInfo(item, clipKind(item)).text.toLowerCase().includes(query))
      : clipItems;

    if (items.length) return items.map(clipRowHtml).join('');
    if (query) {
      return '<div class="clip-empty">' + icon('search') + '<div>没有匹配的记录</div></div>';
    }
    return '<div class="clip-empty">' + icon('clipboard') + '<div>还没有剪贴板记录</div>' +
      '<div class="hint">复制文字、链接、文件或图片后会出现在这里</div></div>';
  }

  /**
   * 计数徽章文字：当前条数 / 上限。
   * @returns {string} 形如 12 / 100。
   */
  function clipCountText() {
    return clipItems.length + ' / ' + clipMax;
  }

  /**
   * 渲染「剪贴板」页：标题与计数、暂停 / 清空工具、搜索框、记录列表。
   */
  function renderClipboardTab() {
    app.innerHTML =
      '<div class="home' + (animateNext ? ' enter' : '') + '">' +
      '<section class="card page clip-page' + (confirmClear ? ' confirm' : '') + '" id="clipPage">' +
      '<div class="clip-head">' +
      '<div class="clip-title">' + icon('clipboard') + '剪贴板' +
      '<span class="clip-count" id="clipCount"></span></div>' +
      '<div class="clip-confirm"><span>清空全部记录？</span>' +
      '<button class="clip-tool yes" id="clipClearYes">清空</button>' +
      '<button class="clip-tool" id="clipClearNo">取消</button></div>' +
      '<div class="clip-tools">' +
      '<button class="clip-tool" id="clipPauseBtn">' +
      icon(clipPaused ? 'play' : 'pause') + (clipPaused ? '继续记录' : '暂停记录') + '</button>' +
      '<button class="clip-tool danger" id="clipClearBtn" title="清空全部记录">' +
      icon('trash') + '清空</button>' +
      '</div></div>' +
      '<div class="clip-search' + (clipQuery ? ' has' : '') + '">' + icon('search') +
      '<input id="clipSearchInput" maxlength="40" autocomplete="off" placeholder="搜索剪贴板内容…" value="' +
      esc(clipQuery) + '">' +
      '<button class="clear" id="clipSearchClear" title="清除搜索">×</button></div>' +
      '<div class="clip-list" id="clipList"></div>' +
      '</section>' +
      '</div>';

    animateNext = false;

    const input = document.getElementById('clipSearchInput');
    if (input) input.addEventListener('input', () => setClipQuery(input.value));

    syncClipboardView();
  }

  /**
   * 局部刷新剪贴板页（列表、计数、暂停按钮、暂停横幅），不重建搜索框以保持输入焦点。
   */
  function syncClipboardView() {
    const page = document.getElementById('clipPage');
    if (!page) return;

    const count = document.getElementById('clipCount');
    if (count) count.textContent = clipCountText();

    const pause = document.getElementById('clipPauseBtn');
    if (pause) {
      pause.classList.toggle('active', clipPaused);
      pause.title = clipPaused ? '恢复记录剪贴板' : '暂停记录，复制的内容不会被保存';
      pause.innerHTML = icon(clipPaused ? 'play' : 'pause') + (clipPaused ? '继续记录' : '暂停记录');
    }

    const list = document.getElementById('clipList');
    if (!list) return;
    list.innerHTML = clipboardListHtml();
    bindClipImages(list);

    let banner = page.querySelector('.clip-banner');
    if (clipPaused && !banner) {
      banner = document.createElement('div');
      banner.className = 'clip-banner';
      banner.innerHTML = icon('pause') + '已暂停记录：新的复制内容不会保存到历史';
      page.insertBefore(banner, list);
    } else if (!clipPaused && banner) {
      banner.remove();
    }
  }

  /**
   * 更新搜索关键字并刷新列表。
   * @param {string} value 输入框内容。
   */
  function setClipQuery(value) {
    clipQuery = value;
    const box = document.querySelector('.clip-search');
    if (box) box.classList.toggle('has', !!clipQuery);

    const list = document.getElementById('clipList');
    if (list) {
      list.innerHTML = clipboardListHtml();
      bindClipImages(list);
    }
  }

  /**
   * 清空搜索框并恢复完整列表。
   */
  function clearClipSearch() {
    const input = document.getElementById('clipSearchInput');
    if (input) input.value = '';
    setClipQuery('');
  }

  /**
   * 为缩略图绑定加载失败处理：失败时移除图片，露出下方的类型图标。
   * @param {Element} scope 查找范围。
   */
  function bindClipImages(scope) {
    scope.querySelectorAll('.clip-thumb img').forEach(img => {
      img.addEventListener('error', () => img.remove());
    });
  }

  /**
   * 按记录 ID 查找列表行元素。
   * @param {string} id 记录 ID。
   * @returns {Element|null} 行元素。
   */
  function findClipRow(id) {
    const rows = document.querySelectorAll('.clip-row[data-id]');
    for (let i = 0; i < rows.length; i++) {
      if (rows[i].dataset.id === id) return rows[i];
    }
    return null;
  }

  /**
   * 点击记录：请求主机把该条内容重新写入剪贴板。正在选择文字时不触发。
   * @param {Element} row 记录行元素。
   */
  function copyClipboard(row) {
    const selection = window.getSelection();
    if (selection && selection.toString().length) return;

    const id = row.dataset.id;
    if (id === pendingId) return;
    pendingId = id;
    row.classList.add('copying');

    // 演示模式没有主机，直接显示「已复制」
    if (!host) {
      markCopied(id);
      return;
    }

    bridge.post({ type: 'copyClipboard', id });
    clearTimeout(pendingTimer);
    pendingTimer = setTimeout(() => {
      const stale = findClipRow(pendingId);
      if (stale) stale.classList.remove('copying');
      pendingId = '';
    }, 4000);
  }

  /**
   * 主机确认已写入剪贴板：在对应行闪现「已复制」。
   * @param {string} id 记录 ID。
   */
  function markCopied(id) {
    clearTimeout(pendingTimer);
    if (pendingId === id) pendingId = '';
    flashId = id;

    const row = findClipRow(id);
    if (row) {
      row.classList.remove('copying');
      row.classList.add('copied');
    }

    clearTimeout(flashTimer);
    flashTimer = setTimeout(() => {
      flashId = '';
      const current = findClipRow(id);
      if (current) current.classList.remove('copied');
    }, 1400);
  }

  /**
   * 进入「清空」的行内二次确认，5 秒无操作自动取消。
   */
  function armClearConfirm() {
    if (!clipItems.length) {
      showToast('没有可清空的记录');
      return;
    }
    confirmClear = true;
    const page = document.getElementById('clipPage');
    if (page) page.classList.add('confirm');
    clearTimeout(confirmTimer);
    confirmTimer = setTimeout(cancelClearConfirm, 5000);
  }

  /**
   * 退出「清空」的二次确认。
   */
  function cancelClearConfirm() {
    clearTimeout(confirmTimer);
    if (!confirmClear) return;
    confirmClear = false;
    const page = document.getElementById('clipPage');
    if (page) page.classList.remove('confirm');
  }

  /**
   * 剪贴板页的点击分发：删除 → 清空确认 → 暂停 → 清除搜索 → 点击记录复制。
   * @param {Event} event 点击事件。
   */
  function handleClipboardClick(event) {
    const target = event.target;
    if (!target.closest) return;

    const del = target.closest('.clip-del[data-del]');
    if (del) {
      bridge.post({ type: 'removeClipboard', id: del.dataset.del });
      return;
    }
    if (target.closest('#clipClearYes')) {
      cancelClearConfirm();
      bridge.post({ type: 'clearClipboard' });
      return;
    }
    if (target.closest('#clipClearNo')) {
      cancelClearConfirm();
      return;
    }
    if (target.closest('#clipClearBtn')) {
      armClearConfirm();
      return;
    }
    if (target.closest('#clipPauseBtn')) {
      bridge.post({ type: 'clipboardPause', paused: !clipPaused });
      return;
    }
    if (target.closest('#clipSearchClear')) {
      clearClipSearch();
      return;
    }

    const row = target.closest('.clip-row[data-id]');
    if (row) copyClipboard(row);
  }

  // ---------------------------------------------------------------- watchlist view

  function renderWatchlist() {
    const stocks = getStocks();

    const stockRows = stocks.map(quote =>
      '<div class="wl-row" data-secid="' + esc(quote.secid) + '">' +
      '<div class="wl-id"><div class="wl-name">' + esc(quote.name) + '</div>' +
      '<div class="wl-code">' + esc(codeText(quote)) + '</div></div>' +
      '<div class="wl-spark">' + sparkSvg(state.sparks[quote.secid]) + '</div>' +
      '<div class="wl-quote"><div class="wl-price ' + trendClass(quote.changePercent) + '">' + priceText(quote) + '</div>' +
      '<div class="wl-change ' + trendClass(quote.changePercent) + '">' + pctFor(quote) + '</div></div>' +
      '<div class="wl-actions">' +
      '<button class="mini-btn" data-action="up" title="上移">↑</button>' +
      '<button class="mini-btn" data-action="down" title="下移">↓</button>' +
      '<button class="mini-btn danger" data-action="remove" title="删除">×</button>' +
      '</div></div>'
    ).join('');

    const resultsHtml = searchResultsHtml();

    app.innerHTML =
      '<section class="card view-card watch-view">' +
      '<div class="view-head">' +
      '<button class="back-btn" id="backBtn">‹</button>' +
      '<div><div class="view-title">自选股</div>' +
      '<div class="view-sub">共 ' + stocks.length + ' 只 · 支持 A股 / ETF / 指数 / 港股 / 美股</div></div>' +
      '<div class="view-actions">' +
      '<button class="icon-btn" id="webBtn" title="在浏览器中打开">⤢</button>' +
      '<button class="icon-btn" id="addBtn">＋ 添加</button>' +
      '<button class="icon-btn" id="refreshBtn">↻ 刷新</button>' +
      '</div></div>' +
      '<div class="search-box' + (searchOpen ? ' open' : '') + '">' +
      '<input class="search-input" id="searchInput" maxlength="24" ' +
      'placeholder="输入代码 / 名称搜索，支持指数；回车添加 6 位代码" value="' + esc(searchQuery) + '">' +
      '</div>' +
      '<div class="search-results' + (searchOpen && searchQuery ? ' open' : '') + '">' + resultsHtml + '</div>' +
      '<div class="list">' +
      (stockRows || '<div class="list-empty">暂无自选股，点击右上角添加</div>') +
      '</div>' +
      '</section>';

    bindSearch();
    syncTabbar();
  }

  function bindSearch() {
    const input = document.getElementById('searchInput');
    if (!input) return;

    if (searchOpen) {
      input.focus();
    }

    input.addEventListener('input', () => {
      searchQuery = input.value.trim();
      clearTimeout(searchTimer);
      if (!searchQuery) {
        searchResults = [];
        updateSearchResultsView();
        return;
      }

      searchTimer = setTimeout(() => {
        bridge.post({ type: 'search', query: searchQuery });
      }, 300);
    });

    input.addEventListener('keydown', event => {
      if (event.key !== 'Enter') return;
      const keyword = input.value.trim();
      if (/^\d{5,6}$/.test(keyword) || /^[A-Za-z][A-Za-z0-9.\-]{0,9}$/.test(keyword)) {
        bridge.post({ type: 'addStock', code: keyword });
        closeAddPanel();
        return;
      }

      if (firstAddable() >= 0) {
        addFromResult(firstAddable());
        return;
      }

      if (keyword) {
        bridge.post({ type: 'search', query: keyword });
      }
    });
  }

  function watchSecid(item) {
    if (!item) return '';
    if (item.market === 2) return 'hk.' + item.code;
    if (item.market === 3) return 'us.' + item.code;
    return item.market + '.' + item.code;
  }

  function marketLabel(market) {
    if (market === 1) return 'SH';
    if (market === 0) return 'SZ';
    if (market === 2) return 'HK';
    if (market === 3) return 'US';
    return '';
  }

  function searchTypeLabel(typeName) {
    if (!typeName) return '';
    if (typeName.indexOf('基金') >= 0 || typeName.indexOf('ETF') >= 0) return 'ETF';
    return typeName;
  }

  /**
   * 取得第一个可以加入自选的检索结果的序号（已显示在顶部指数列表中的指数不可添加）。
   * @returns {number} 结果序号；没有可添加的结果时返回 -1。
   */
  function firstAddable() {
    return searchResults.findIndex(item => !item.inTopIndexList);
  }

  /**
   * 检索结果行的类型文字：指数显示为「指数」，已显示在顶部指数列表中的指数显示为「已在顶部指数列表中」。
   * @param {object} item 检索结果。
   * @returns {string} 类型文字。
   */
  function searchTagText(item) {
    if (item.inTopIndexList) return '已在顶部指数列表中';
    return searchTypeLabel(item.typeName);
  }

  function searchResultsHtml() {
    if (!searchOpen || !searchQuery) return '';
    if (!searchResults.length) {
      return '<div class="sr-empty">没有匹配结果，回车按代码添加</div>';
    }

    return searchResults.map((item, index) =>
      '<div class="sr-row' + (item.inTopIndexList ? ' locked' : '') + '" data-idx="' + index + '">' +
      '<span>' + esc(item.name) + '</span>' +
      '<span class="code">' + esc(marketLabel(item.market) + item.code) + '</span>' +
      '<span class="type">' + esc(searchTagText(item)) + '</span>' +
      '</div>'
    ).join('');
  }

  function updateSearchResultsView() {
    const results = document.querySelector('.search-results');
    if (!results) return;

    if (!searchOpen || !searchQuery) {
      results.classList.remove('open');
      results.innerHTML = '';
      return;
    }

    results.classList.add('open');
    results.innerHTML = searchResultsHtml();
  }

  /**
   * 关闭添加面板但不重绘（切换页签时使用，随后会整体重新渲染）。
   */
  function resetAddPanel() {
    searchOpen = false;
    searchQuery = '';
    searchResults = [];
    clearTimeout(searchTimer);
  }

  function closeAddPanel() {
    resetAddPanel();

    if (view === 'home') renderHome();
    else if (view === 'watchlist') renderWatchlist();
  }

  function openAddPanel() {
    searchOpen = true;
    searchQuery = '';
    searchResults = [];
    if (view === 'home') renderHome();
    else if (view === 'watchlist') renderWatchlist();
  }

  /**
   * 把一条检索结果加入自选股；已显示在顶部指数列表中的指数不能加入自选股。
   * @param {number} index 检索结果的序号。
   */
  function addFromResult(index) {
    const item = searchResults[index];
    if (!item || item.inTopIndexList) return;
    bridge.post({
      type: 'addStock',
      code: item.code,
      market: item.market,
      name: item.name,
      eastSecid: item.eastSecid || '',
      isIndex: !!item.isIndex
    });
    closeAddPanel();
  }

  // ---------------------------------------------------------------- detail view

  function openDetail(secid) {
    if (!secid) return;
    navStack.push(view);
    detailSecid = secid;
    detailPeriod = 'day';
    lastDetail = null;
    lastKline = null;
    chartKind = 'kline';
    chartPoints = [];
    chartPrevClose = 0;
    chartViewCount = 120;
    chartEnd = 0;
    view = 'detail';

    const quote = quoteByName(secid);
    renderDetail(quote);
    bridge.post({ type: 'openDetail', secid, period: detailPeriod });
  }

  function periodLabel(period) {
    const found = PERIODS.find(item => item.key === period);
    return found ? found.label : '日线';
  }

  function periodTabs() {
    return '<div class="period-tabs">' + PERIODS.map(item =>
      '<button class="period-tab' + (item.key === detailPeriod ? ' active' : '') +
      '" data-period="' + item.key + '">' + item.label + '</button>'
    ).join('') + '</div>';
  }

  function maLegendHtml() {
    return '<div class="ma-legend" id="maLegend"' +
      (detailPeriod === 'minute' ? ' style="display:none"' : '') + '>' +
      MA_CONFIG.map(item =>
        '<span class="ma-item"><i class="ma-line" style="background:' + item.color + '"></i>' +
        item.label + '</span>'
      ).join('') + '</div>';
  }

  function switchDetailPeriod(period) {
    if (!detailSecid || !period || period === detailPeriod) return;
    detailPeriod = period;
    lastDetail = null;
    lastKline = null;
    chartKind = period === 'minute' ? 'minute' : 'kline';
    chartPoints = [];
    chartPrevClose = 0;
    chartViewCount = 0;
    chartEnd = 0;

    document.querySelectorAll('.period-tab').forEach(tab => {
      tab.classList.toggle('active', tab.dataset.period === period);
    });

    const legend = document.getElementById('maLegend');
    if (legend) {
      legend.style.display = period === 'minute' ? 'none' : 'flex';
    }

    const chart = document.getElementById('dChart');
    if (chart) {
      chart.innerHTML = '<div class="chart-empty">' + chartPlaceholder(periodLabel(period)) + '</div>';
    }

    bridge.post({ type: 'loadKline', secid: detailSecid, period });
  }

  /** 图表尚未拿到数据时显示的占位文字：分时图有当前标的的请求状态时显示该状态，否则显示「加载中」 */
  function chartPlaceholder(label) {
    if (detailPeriod === 'minute' && detailStatus && detailStatus.secid === detailSecid && detailStatus.text) {
      return detailStatus.text;
    }
    return label + '加载中…';
  }

  function detailName(quote) {
    if (quote && quote.name) return quote.name;
    if (INDEX_NAMES[detailSecid]) return INDEX_NAMES[detailSecid];
    const item = state.watchlist.find(entry => watchSecid(entry) === detailSecid);
    return item ? item.name : '加载中…';
  }

  function detailStats(quote) {
    const q = quote || {};
    return '' +
      statBlock('今开', q.open > 0 ? fmt(q.open) : '--') +
      statBlock('最高', q.high > 0 ? fmt(q.high) : '--') +
      statBlock('最低', q.low > 0 ? fmt(q.low) : '--') +
      statBlock('昨收', q.prevClose > 0 ? fmt(q.prevClose) : '--') +
      statBlock('成交量(手)', fmtBig(q.volume)) +
      statBlock('成交额(元)', fmtBig(q.amount));
  }

  /**
   * 计算分时图的纵向分区：上方价格曲线，下方依次为成交量、成交额两个子图。
   * @param {number} height 图表总高度（像素）。
   * @returns {object} 价格区与两个子图的上下边界。
   */
  function minuteLayout(height) {
    const padTop = 12;
    const padBottom = 20;
    const gap = 8;
    const usable = height - padTop - padBottom - gap * 2;
    const priceHeight = Math.round(usable * 0.58);
    const subHeight = Math.floor((usable - priceHeight) / 2);
    const priceBottom = padTop + priceHeight;
    const volumeTop = priceBottom + gap;
    const volumeBottom = volumeTop + subHeight;
    const amountTop = volumeBottom + gap;
    const amountBottom = amountTop + subHeight;
    return { padTop, padBottom, gap, priceBottom, volumeTop, volumeBottom, amountTop, amountBottom };
  }

  /**
   * 渲染分时图：价格曲线在上，成交量和成交额柱状图依次排列在下方。
   * @param {Array} points 分时点，含 price、volume（手）、amount（元）。
   * @param {number} prevClose 昨收价，用作红涨绿跌的分界线。
   * @param {number} viewCount 只显示最近的点数；0 表示全部。
   * @param {number} width 图表宽度。
   * @param {number} height 图表高度。
   * @returns {string} SVG 标记。
   */
  function detailChart(points, prevClose, viewCount, width, height) {
    if (!Array.isArray(points) || points.length < 2) {
      return '<div class="chart-empty">暂无分时数据</div>';
    }

    if (viewCount > 0 && viewCount < points.length) {
      points = points.slice(-viewCount);
    }

    points = points.filter(point => Number.isFinite(Number(point.price)));
    const values = points.map(point => Number(point.price));
    if (values.length < 2) {
      return '<div class="chart-empty">' + chartPlaceholder('分钟线') + '</div>';
    }

    const padLeft = 6;
    const padRight = 46;
    const minuteStroke = webMode ? 1.8 : 1.4;
    const layout = minuteLayout(height);
    const padTop = layout.padTop;
    const padBottom = layout.padBottom;
    const priceBottom = layout.priceBottom;

    const base = Number(prevClose) > 0 ? Number(prevClose) : values[0];
    let min = Math.min(...values, base);
    let max = Math.max(...values, base);
    if (max - min < 0.01) {
      max += 0.01;
      min -= 0.01;
    }

    const padding = (max - min) * 0.08;
    min -= padding;
    max += padding;

    const x = index => padLeft + index * (width - padLeft - padRight) / (points.length - 1);
    const y = value => padTop + (priceBottom - padTop) * (1 - (value - min) / (max - min));
    // 以昨收价（0%）为分界线：分界线以上红色，以下绿色
    const parts = splitLinePaths(values, base, x, y);
    const gradientId = 'dc' + Math.random().toString(36).slice(2, 8);

    const grid = [0, 1, 2, 3].map(index => {
      const lineY = padTop + (priceBottom - padTop) * index / 3;
      return '<line x1="' + padLeft + '" y1="' + lineY.toFixed(1) + '" x2="' + (width - padRight) +
        '" y2="' + lineY.toFixed(1) + '" stroke="rgba(17,24,39,.06)"/>';
    }).join('');

    const labels = [max, (max + min) / 2, min].map((value, index) => {
      const labelY = padTop + (priceBottom - padTop) * index / 2 + 4;
      return '<text x="' + (width - padRight + 6) + '" y="' + labelY.toFixed(1) +
        '" fill="#7c8698" font-size="10">' + value.toFixed(2) + '</text>';
    }).join('');

    // 最新价圆点：所属市场仍在交易（含竞价、盘前盘后）时加呼吸光点，表示价格还在变化
    const lastIndex = points.length - 1;
    const lastX = x(lastIndex).toFixed(1);
    const lastY = y(values[lastIndex]).toFixed(1);
    const lastColor = values[lastIndex] >= base ? '#e14b4b' : '#0f9d67';
    const market = marketOf(detailSecid);
    const live = !!market && market.phase !== 'closed';
    const liveDot = live
      ? '<circle class="minute-pulse" cx="' + lastX + '" cy="' + lastY +
        '" r="4" fill="none" stroke="' + lastColor + '" stroke-width="1.4"/>' +
        '<circle class="minute-dot" cx="' + lastX + '" cy="' + lastY +
        '" r="2.6" fill="' + lastColor + '" style="filter:drop-shadow(0 0 3px ' + lastColor + ')"/>'
      : '<circle cx="' + lastX + '" cy="' + lastY + '" r="2.2" fill="' + lastColor + '"/>';

    const plotWidth = width - padLeft - padRight;
    const barWidth = Math.max(1, Math.min(3, plotWidth / (points.length - 1) * 0.62));
    const volumes = points.map(point => Number(point.volume) || 0);
    const amounts = points.map(point => Number(point.amount) || 0);

    // 量能柱与上一分钟价格比较：上涨红色、下跌绿色，与价格曲线颜色一致
    const bars = (series, maxValue, top, bottom) => points.map((point, index) => {
      const value = series[index];
      if (value <= 0) return '';
      const center = x(index);
      const barHeight = value / maxValue * (bottom - top);
      const up = index === 0 ? values[index] >= base : values[index] >= values[index - 1];
      return '<rect x="' + (center - barWidth / 2).toFixed(1) + '" y="' + (bottom - barHeight).toFixed(1) +
        '" width="' + barWidth.toFixed(1) + '" height="' + barHeight.toFixed(1) +
        '" fill="' + (up ? '#e14b4b' : '#0f9d67') + '" opacity=".3"/>';
    }).join('');

    const maxVolume = Math.max(...volumes);
    const maxAmount = Math.max(...amounts);
    const subHead = (title, valueText, top) =>
      '<text x="' + padLeft + '" y="' + (top + 9) + '" fill="#7c8698" font-size="9">' + title + '</text>' +
      '<text x="' + (width - 2) + '" y="' + (top + 9) + '" text-anchor="end" fill="#7c8698" font-size="9">' +
      valueText + '</text>' +
      '<line x1="' + padLeft + '" y1="' + (top + 11) + '" x2="' + (width - padRight) + '" y2="' + (top + 11) +
      '" stroke="rgba(17,24,39,.06)"/>';

    const volumeHtml = subHead('成交量(手)', maxVolume > 0 ? fmtBig(maxVolume) : '--', layout.volumeTop) +
      bars(volumes, maxVolume > 0 ? maxVolume : 1, layout.volumeTop + 12, layout.volumeBottom);
    const amountHtml = subHead('成交额(元)', maxAmount > 0 ? fmtBig(maxAmount) : '--', layout.amountTop) +
      bars(amounts, maxAmount > 0 ? maxAmount : 1, layout.amountTop + 12, layout.amountBottom);

    return '<svg viewBox="0 0 ' + width + ' ' + height + '">' +
      '<defs>' + splitGradientDefs(gradientId) + '</defs>' +
      grid +
      '<line x1="' + padLeft + '" y1="' + y(base).toFixed(1) + '" x2="' + (width - padRight) +
      '" y2="' + y(base).toFixed(1) + '" stroke="rgba(55,65,81,.62)" stroke-dasharray="4 5"/>' +
      '<path d="' + parts.upArea + '" fill="url(#' + gradientId + 'u)"/>' +
      '<path d="' + parts.downArea + '" fill="url(#' + gradientId + 'd)"/>' +
      '<path d="' + parts.down + '" fill="none" stroke="#0f9d67" stroke-width="' + minuteStroke +
      '" stroke-linejoin="round" stroke-linecap="round"/>' +
      '<path d="' + parts.up + '" fill="none" stroke="#e14b4b" stroke-width="' + minuteStroke +
      '" stroke-linejoin="round" stroke-linecap="round"/>' +
      labels +
      volumeHtml +
      amountHtml +
      '<text x="' + padLeft + '" y="' + (height - 5) + '" fill="#7c8698" font-size="10">' +
      esc(points[0].time || '') + '</text>' +
      '<text x="' + (width - padRight) + '" y="' + (height - 5) +
      '" text-anchor="end" fill="#7c8698" font-size="10">' + esc(points[points.length - 1].time || '') + '</text>' +
      liveDot +
      '</svg>';
  }

  function maValue(points, index, days) {
    if (!points || index < days - 1 || index >= points.length) return null;
    let sum = 0;
    for (let i = index - days + 1; i <= index; i++) {
      const close = Number(points[i].close);
      if (!Number.isFinite(close)) return null;
      sum += close;
    }

    return sum / days;
  }

  function klineChart(points, viewCount, endIndex, width, height) {
    if (!Array.isArray(points) || points.length < 2) {
      return '<div class="chart-empty">暂无 K 线数据</div>';
    }

    const end = endIndex > 0 ? Math.min(endIndex, points.length) : points.length;
    const count = viewCount > 0 ? Math.min(viewCount, end) : end;
    const start = Math.max(0, end - count);
    const data = points.slice(start, end);
    const padLeft = 6;
    const padRight = 46;
    const padTop = 10;
    const padBottom = 18;
    const volumeHeight = Math.round(height * 0.18);
    const gap = 8;
    const priceTop = padTop;
    const priceBottom = height - padBottom - volumeHeight - gap;
    const volTop = priceBottom + gap;
    const volBottom = height - padBottom;

    const highs = data.map(point => Number(point.high)).filter(Number.isFinite);
    const lows = data.map(point => Number(point.low)).filter(Number.isFinite);
    if (!highs.length || !lows.length) {
      return '<div class="chart-empty">暂无 K 线数据</div>';
    }

    let min = Math.min(...lows);
    let max = Math.max(...highs);
    if (max - min < 0.01) {
      max += 0.01;
      min -= 0.01;
    }

    const padding = (max - min) * 0.06;
    min = Math.max(0, min - padding);
    max += padding;

    const step = (width - padLeft - padRight) / data.length;
    const y = value => priceTop + (priceBottom - priceTop) * (1 - (value - min) / (max - min));
    const maxVolume = Math.max(...data.map(point => Number(point.volume) || 0), 1);

    const grid = [0, 1, 2].map(index => {
      const lineY = priceTop + (priceBottom - priceTop) * index / 2;
      return '<line x1="' + padLeft + '" y1="' + lineY.toFixed(1) + '" x2="' + (width - padRight) +
        '" y2="' + lineY.toFixed(1) + '" stroke="rgba(17,24,39,.06)"/>';
    }).join('');

    const labels = [max, (max + min) / 2, min].map((value, index) => {
      const labelY = priceTop + (priceBottom - priceTop) * index / 2 + 4;
      return '<text x="' + (width - padRight + 6) + '" y="' + labelY.toFixed(1) +
        '" fill="#7c8698" font-size="10">' + value.toFixed(2) + '</text>';
    }).join('');

    const candles = data.map((point, index) => {
      const open = Number(point.open);
      const close = Number(point.close);
      const high = Number(point.high);
      const low = Number(point.low);
      const volume = Number(point.volume) || 0;
      if (![open, close, high, low].every(Number.isFinite)) return '';

      const center = padLeft + step * (index + 0.5);
      const bodyWidth = Math.max(1, Math.min(3, step * 0.62));
      const color = close >= open ? '#e14b4b' : '#0f9d67';
      const openY = y(open);
      const closeY = y(close);
      const bodyTop = Math.min(openY, closeY);
      const bodyHeight = Math.max(1, Math.abs(openY - closeY));
      const volumeHeightPx = volume / maxVolume * (volBottom - volTop);

      return '<line x1="' + center.toFixed(1) + '" y1="' + y(high).toFixed(1) +
        '" x2="' + center.toFixed(1) + '" y2="' + y(low).toFixed(1) +
        '" stroke="' + color + '" stroke-width="1"/>' +
        '<rect x="' + (center - bodyWidth / 2).toFixed(1) + '" y="' + bodyTop.toFixed(1) +
        '" width="' + bodyWidth.toFixed(1) + '" height="' + bodyHeight.toFixed(1) +
        '" fill="' + color + '"/>' +
        '<rect x="' + (center - bodyWidth / 2).toFixed(1) + '" y="' + (volBottom - volumeHeightPx).toFixed(1) +
        '" width="' + bodyWidth.toFixed(1) + '" height="' + volumeHeightPx.toFixed(1) +
        '" fill="' + color + '" opacity=".28"/>';
    }).join('');

    const maPaths = MA_CONFIG.map(config => {
      let path = '';
      for (let i = start; i < end; i++) {
        const value = maValue(points, i, config.n);
        if (value == null) continue;
        const x = padLeft + step * (i - start + 0.5);
        path += (path ? 'L' : 'M') + x.toFixed(1) + ' ' + y(value).toFixed(1);
      }

      return path
        ? '<path d="' + path + '" fill="none" stroke="' + config.color +
          '" stroke-width="1" stroke-linejoin="round" opacity=".9"/>'
        : '';
    }).join('');

    const dateLabel = date => {
      const text = String(date || '');
      if (detailPeriod === 'year') return text;
      if (detailPeriod === 'month') return text.slice(0, 7);
      return text.slice(5);
    };

    const xLabels = [0, Math.floor(data.length / 2), data.length - 1].map((index, position) => {
      const anchor = position === 0 ? 'start' : position === 2 ? 'end' : 'middle';
      return '<text x="' + (padLeft + step * (index + 0.5)).toFixed(1) + '" y="' + (height - 4) +
        '" text-anchor="' + anchor + '" fill="#7c8698" font-size="10">' +
        esc(dateLabel(data[index].date)) + '</text>';
    }).join('');

    return '<svg viewBox="0 0 ' + width + ' ' + height + '">' +
      grid + candles + maPaths + labels + xLabels + '</svg>';
  }

  function chartVisibleRange() {
    const end = chartEnd > 0 ? Math.min(chartEnd, chartPoints.length) : chartPoints.length;
    const count = chartViewCount > 0 ? Math.min(chartViewCount, end) : end;
    const start = Math.max(0, end - count);
    return { start, end, data: chartPoints.slice(start, end) };
  }

  function chartVisiblePoints() {
    return chartVisibleRange().data;
  }

  function drawDetailChart() {
    const chart = document.getElementById('dChart');
    if (!chart) return;

    if (!chartPoints.length) {
      chart.innerHTML = '<div class="chart-empty">' + chartPlaceholder(periodLabel(detailPeriod)) + '</div>';
      return;
    }

    const chartStyle = getComputedStyle(chart);
    const padX = (parseFloat(chartStyle.paddingLeft) || 0) + (parseFloat(chartStyle.paddingRight) || 0);
    const padY = (parseFloat(chartStyle.paddingTop) || 0) + (parseFloat(chartStyle.paddingBottom) || 0);
    chartRenderWidth = chart.clientWidth - padX > 40 ? chart.clientWidth - padX : 360;
    chartRenderHeight = chart.clientHeight - padY > 40 ? chart.clientHeight - padY : 240;

    chart.innerHTML = chartKind === 'kline'
      ? klineChart(chartPoints, chartViewCount, chartEnd, chartRenderWidth, chartRenderHeight)
      : detailChart(chartPoints, chartPrevClose, chartViewCount, chartRenderWidth, chartRenderHeight);

    chart.insertAdjacentHTML(
      'beforeend',
      '<div class="chart-cross-x"></div><div class="chart-cross-y"></div><div class="chart-tip"></div>'
    );
    hideChartCrosshair();
  }

  function hideChartCrosshair() {
    document.querySelectorAll('#dChart .chart-cross-x, #dChart .chart-cross-y, #dChart .chart-tip')
      .forEach(el => { el.style.display = 'none'; });
  }

  function showChartCrosshair(chart, event) {
    if (chartDragging) {
      hideChartCrosshair();
      return;
    }

    const svg = chart.querySelector('svg');
    if (!svg || !chartPoints.length) return;

    const range = chartVisibleRange();
    const data = range.data;
    if (data.length < 2) return;

    const width = chartRenderWidth;
    const height = chartRenderHeight;
    const rect = svg.getBoundingClientRect();
    const chartRect = chart.getBoundingClientRect();
    if (!rect.width || !rect.height) return;

    const sx = (event.clientX - rect.left) / rect.width * width;

    let padLeft = 6;
    let padRight = 46;
    let padTop = 12;
    let padBottom = 20;
    let min = 0;
    let max = 1;
    let index = 0;
    let centerX = 0;
    let valueY = 0;
    let tip = '';

    if (chartKind === 'kline') {
      padTop = 10;
      padBottom = 18;
      const volumeHeight = Math.round(height * 0.18);
      const priceBottom = height - padBottom - volumeHeight - 8;
      const lows = data.map(point => Number(point.low)).filter(Number.isFinite);
      const highs = data.map(point => Number(point.high)).filter(Number.isFinite);
      if (!lows.length || !highs.length) return;

      min = Math.min(...lows);
      max = Math.max(...highs);
      if (max - min < 0.01) {
        max += 0.01;
        min -= 0.01;
      }
      const padding = (max - min) * 0.06;
      min = Math.max(0, min - padding);
      max += padding;

      const step = (width - padLeft - padRight) / data.length;
      index = Math.max(0, Math.min(data.length - 1, Math.floor((sx - padLeft) / step)));
      centerX = padLeft + step * (index + 0.5);
      const point = data[index];
      const y = val => padTop + (priceBottom - padTop) * (1 - (val - min) / (max - min));
      valueY = y(Number(point.close));
      // 成交量单位：A股为手（1手=100股），港股、美股为股；成交额按当根 K 线的均价估算
      const cnMarket = marketKey(detailSecid) === 'cn';
      const volume = Number(point.volume) || 0;
      const shares = cnMarket ? volume * 100 : volume;
      const avgPrice = (Number(point.open) + Number(point.high) +
        Number(point.low) + Number(point.close)) / 4;
      const amount = avgPrice > 0 ? shares * avgPrice : 0;
      tip = '<b>' + esc(point.date) + '</b><br>' +
        '开 ' + fmt(point.open) + '　高 ' + fmt(point.high) + '<br>' +
        '低 ' + fmt(point.low) + '　收 ' + fmt(point.close) + '<br>' +
        '成交量 ' + fmtUnit(volume, cnMarket ? '手' : '股') +
        '　成交额 ' + fmtUnit(amount, '元');

      const fullIndex = range.start + index;
      const maParts = MA_CONFIG.map(config => {
        const value = maValue(chartPoints, fullIndex, config.n);
        return value == null ? '' : config.label + ' ' + fmt(value);
      }).filter(Boolean);
      if (maParts.length) {
        tip += '<br>' + maParts.slice(0, 3).join('　');
        if (maParts.length > 3) {
          tip += '<br>' + maParts.slice(3).join('　');
        }
      }
    } else {
      const values = data.map(point => Number(point.price)).filter(Number.isFinite);
      if (values.length < 2) return;

      const base = chartPrevClose > 0 ? chartPrevClose : values[0];
      min = Math.min(...values, base);
      max = Math.max(...values, base);
      if (max - min < 0.01) {
        max += 0.01;
        min -= 0.01;
      }
      const padding = (max - min) * 0.08;
      min -= padding;
      max += padding;

      const step = (width - padLeft - padRight) / (data.length - 1);
      index = Math.max(0, Math.min(data.length - 1, Math.round((sx - padLeft) / step)));
      centerX = padLeft + step * index;
      const point = data[index];
      const layout = minuteLayout(height);
      padTop = layout.padTop;
      padBottom = layout.padBottom;
      const y = val => padTop + (layout.priceBottom - padTop) * (1 - (val - min) / (max - min));
      valueY = y(Number(point.price));
      // 涨幅相对分时基准线（昨收；没有昨收时取首点），红涨绿跌
      const pct = base > 0 ? (Number(point.price) - base) / base * 100 : NaN;
      tip = '<b>' + esc(point.time || '') + '</b><br>价格 ' + fmt(point.price) +
        '　涨幅 <span class="' + trendClass(pct) + '">' + pctText(pct) + '</span>' +
        '<br>量 ' + fmtBig(point.volume) + '手　额 ' + fmtBig(point.amount) + '元';
    }

    const left = (rect.left - chartRect.left) + centerX / width * rect.width;
    const top = (rect.top - chartRect.top) + valueY / height * rect.height;

    const crossX = chart.querySelector('.chart-cross-x');
    const crossY = chart.querySelector('.chart-cross-y');
    const tipEl = chart.querySelector('.chart-tip');
    if (!crossX || !crossY || !tipEl) return;

    crossX.style.display = 'block';
    crossX.style.left = left.toFixed(1) + 'px';
    crossY.style.display = 'block';
    crossY.style.top = top.toFixed(1) + 'px';

    tipEl.innerHTML = tip;
    tipEl.style.display = 'block';
    const tipWidth = tipEl.offsetWidth || 120;
    let tipLeft = left + 12;
    if (tipLeft + tipWidth > chartRect.width - 4) {
      tipLeft = Math.max(4, left - tipWidth - 12);
    }
    let tipTop = top - 10;
    if (tipTop < 4) tipTop = 4;
    if (tipTop + tipEl.offsetHeight > chartRect.height - 4) {
      tipTop = chartRect.height - tipEl.offsetHeight - 4;
    }
    tipEl.style.left = tipLeft.toFixed(1) + 'px';
    tipEl.style.top = tipTop.toFixed(1) + 'px';
  }

  function renderDetail(quote) {
    const name = detailName(quote);
    const price = quote && quote.price > 0 ? fmt(quote.price) : '--';
    const change = quote && quote.price > 0
      ? fmtSigned(quote.change) + '　' + pctText(quote.changePercent)
      : '--';
    const cssClass = quote ? trendClass(quote.changePercent) : 'flat';
    // 详情页右上角显示该标的所属市场（A股 / 港股 / 美股）的开盘状态
    const detailMarket = marketOf(detailSecid);

    app.innerHTML =
      '<section class="card view-card">' +
      '<div class="view-head">' +
      '<button class="back-btn" id="backBtn">‹</button>' +
      '<div><div class="view-title" id="dName">' + esc(name) + '</div>' +
      '<div class="view-sub" id="dSub">' + esc(codeText(quote)) + '</div></div>' +
      '<div class="view-actions">' + (detailMarket ? marketChip(detailMarket) : '') + '</div>' +
      '</div>' +
      '<div class="detail-body">' +
      '<div class="detail-price-row">' +
      '<div class="detail-price ' + cssClass + '" id="dPrice">' + price + '</div>' +
      '<div class="detail-change ' + cssClass + '" id="dChange">' + change + '</div>' +
      '<div class="detail-meta" id="dMeta">加载中…</div>' +
      '</div>' +
      periodTabs() +
      maLegendHtml() +
      '<div class="detail-chart" id="dChart"><div class="chart-empty">' +
      chartPlaceholder(periodLabel(detailPeriod)) + '</div></div>' +
      '<div class="detail-stats" id="dStats">' + detailStats(quote) + '</div>' +
      '</div></section>';
    syncTabbar();
  }

  function updateDetailQuote() {
    if (view !== 'detail' || !detailSecid) return;
    const quote = quoteByName(detailSecid);
    if (!quote) return;

    const nameElement = document.getElementById('dName');
    if (nameElement && quote.name) nameElement.textContent = quote.name;

    const subElement = document.getElementById('dSub');
    if (subElement) subElement.textContent = codeText(quote);

    const priceElement = document.getElementById('dPrice');
    if (priceElement) {
      const cssClass = trendClass(quote.changePercent);
      priceElement.textContent = quote.price > 0 ? fmt(quote.price) : '--';
      priceElement.className = 'detail-price ' + cssClass;

      const changeElement = document.getElementById('dChange');
      if (changeElement) {
        changeElement.textContent = quote.price > 0
          ? fmtSigned(quote.change) + '　' + pctText(quote.changePercent)
          : '--';
        changeElement.className = 'detail-change ' + cssClass;
      }
    }

    const statsElement = document.getElementById('dStats');
    if (statsElement) statsElement.innerHTML = detailStats(quote);
  }

  function updateDetailLive() {
    const data = lastDetail;
    if (!data || view !== 'detail' || detailPeriod !== 'minute') return;

    const quote = data.quote || quoteByName(data.secid) || {};
    const points = Array.isArray(data.points) ? data.points : [];
    const prevClose = Number(data.prevClose) > 0 ? Number(data.prevClose) : Number(quote.prevClose) || 0;
    const lastPrice = points.length ? Number(points[points.length - 1].price) : Number(quote.price) || 0;
    const change = prevClose > 0 ? lastPrice - prevClose : Number(quote.change) || 0;
    const pct = prevClose > 0 ? change / prevClose * 100 : Number(quote.changePercent) || 0;
    const cssClass = trendClass(pct);

    const nameElement = document.getElementById('dName');
    if (nameElement && quote.name) nameElement.textContent = quote.name;

    const subElement = document.getElementById('dSub');
    if (subElement) subElement.textContent = codeText(quote);

    const priceElement = document.getElementById('dPrice');
    if (priceElement) {
      priceElement.textContent = lastPrice > 0 ? fmt(lastPrice) : '--';
      priceElement.className = 'detail-price ' + cssClass;
    }

    const changeElement = document.getElementById('dChange');
    if (changeElement) {
      changeElement.textContent = lastPrice > 0
        ? fmtSigned(change) + '　' + pctText(pct)
        : '--';
      changeElement.className = 'detail-change ' + cssClass;
    }

    const metaElement = document.getElementById('dMeta');
    if (metaElement) {
      metaElement.textContent = (isRegularOpen(data.secid) ? '实时 · ' : '') + '更新 ' + timeText(data.updatedAt);
    }

    const wasMinute = chartKind === 'minute' && chartPoints.length > 0;
    chartKind = 'minute';
    if (!wasMinute) chartViewCount = 0;
    chartPoints = points;
    chartPrevClose = prevClose;
    chartEnd = points.length;
    drawDetailChart();

    const statsElement = document.getElementById('dStats');
    if (statsElement) statsElement.innerHTML = detailStats(quote);
  }

  // ---------------------------------------------------------------- weather detail

  function renderWeatherDetail() {
    const weather = state.weather;
    if (!weather) {
      app.innerHTML = '<section class="card view-card">' +
        '<div class="view-head"><button class="back-btn" id="backBtn">‹</button>' +
        '<div><div class="view-title">天气</div><div class="view-sub">北京</div></div></div>' +
        '<div class="chart-empty">天气加载中…</div></section>';
      syncTabbar();
      return;
    }

    const daily = (weather.daily || []).map(day =>
      '<div class="wx-daily-row">' +
      '<span class="day">' + esc(day.weekday) + '</span>' +
      '<span class="ico">' + weatherSvg(day.code, true) + '</span>' +
      '<span class="desc">' + esc(describe(day.code)) + '</span>' +
      '<span class="range"><b>' + Math.round(day.max) + '°</b> / ' + Math.round(day.min) + '°</span>' +
      '</div>'
    ).join('');

    app.innerHTML =
      '<section class="card view-card">' +
      '<div class="view-head">' +
      '<button class="back-btn" id="backBtn">‹</button>' +
      '<div><div class="view-title">天气</div>' +
      '<div class="view-sub">' + esc(weather.city) + ' · 更新 ' + timeText(weather.updatedAt) + '</div></div>' +
      '<div class="view-actions"><span class="badge">每 4 小时更新</span></div>' +
      '</div>' +
      '<div class="wx-detail-body">' +
      '<div class="wx-hero">' +
      '<span class="wx-icon">' + weatherSvg(weather.weatherCode, weather.isDay) + '</span>' +
      '<div><div class="wx-hero-temp">' + Math.round(weather.temp) + '°</div>' +
      '<div class="wx-hero-meta">' + esc(weather.text) + '<br>体感 ' + Math.round(weather.feelsLike) + '°</div></div>' +
      '<div class="wx-stats">' +
      statBlock('湿度', weather.humidity + '%') +
      statBlock('风速', fmt(weather.windSpeed, 1) + ' km/h') +
      statBlock('空气质量', weather.aqi > 0 ? weather.aqiText + ' ' + weather.aqi : '--') +
      statBlock('降水概率', (weather.precipProb || 0) + '%') +
      statBlock('日出', weather.sunrise || '--') +
      statBlock('日落', weather.sunset || '--') +
      '</div></div>' +
      '<div class="wx-detail-chart">' + tempChart(weather.hourly || []) + '</div>' +
      '<div class="wx-daily-list">' + daily + '</div>' +
      '</div></section>';
    syncTabbar();
  }

  function describe(code) {
    const value = Number(code);
    const table = {
      0: '晴', 1: '晴间多云', 2: '多云', 3: '阴', 45: '雾', 48: '雾',
      51: '毛毛雨', 53: '毛毛雨', 55: '毛毛雨', 56: '冻雨', 57: '冻雨',
      61: '小雨', 63: '中雨', 65: '大雨', 66: '冻雨', 67: '冻雨',
      71: '小雪', 73: '中雪', 75: '大雪', 77: '雪粒', 80: '阵雨', 81: '阵雨',
      82: '强阵雨', 85: '阵雪', 86: '阵雪', 95: '雷雨', 96: '雷暴冰雹', 99: '雷暴冰雹'
    };
    return table[value] || '多云';
  }

  /**
   * 12 小时温度曲线（面积折线图）。
   * @param {Array} hourly 逐小时数据（time / temp）。
   * @param {number} width 画布宽度（像素），默认 360。
   * @param {number} height 画布高度（像素），默认 160。
   * @returns {string} SVG 字符串；数据不足时返回占位提示。
   */
  function tempChart(hourly, width, height) {
    const points = hourly.slice(0, 12);
    if (points.length < 2) {
      return '<div class="chart-empty">暂无逐小时数据</div>';
    }

    width = width > 0 ? width : 360;
    height = height > 0 ? height : 160;
    const padLeft = 10;
    const padRight = 12;
    const padTop = 24;
    const padBottom = 22;
    const temps = points.map(point => Number(point.temp));
    const min = Math.min(...temps);
    const max = Math.max(...temps);
    const span = Math.max(1, max - min);
    const y = value => padTop + (height - padTop - padBottom) * (1 - (value - min + span * 0.2) / (span * 1.4));
    const x = index => padLeft + index * (width - padLeft - padRight) / (points.length - 1);
    const line = points.map((point, index) =>
      (index ? 'L' : 'M') + x(index).toFixed(1) + ' ' + y(point.temp).toFixed(1)
    ).join(' ');
    const area = line + ' L ' + x(points.length - 1).toFixed(1) + ' ' + (height - padBottom) +
      ' L ' + padLeft + ' ' + (height - padBottom) + ' Z';
    const gradientId = 'wx' + Math.random().toString(36).slice(2, 8);

    const dots = points.map((point, index) => index % 2 === 0
      ? '<circle cx="' + x(index).toFixed(1) + '" cy="' + y(point.temp).toFixed(1) + '" r="2.6" fill="#3b82f6"/>' +
        '<text x="' + x(index).toFixed(1) + '" y="' + (y(point.temp) - 9).toFixed(1) +
        '" text-anchor="middle" fill="#2f5c9e" font-size="10">' + Math.round(point.temp) + '°</text>'
      : ''
    ).join('');

    const labels = points.map((point, index) => index % 2 === 0
      ? '<text x="' + x(index).toFixed(1) + '" y="' + (height - 6) +
        '" text-anchor="middle" fill="#7c8698" font-size="10">' + esc(point.time) + '</text>'
      : ''
    ).join('');

    return '<svg viewBox="0 0 ' + width + ' ' + height + '">' +
      '<defs><linearGradient id="' + gradientId + '" x1="0" y1="0" x2="0" y2="1">' +
      '<stop offset="0" stop-color="#3b82f6" stop-opacity=".22"/>' +
      '<stop offset="1" stop-color="#3b82f6" stop-opacity="0"/>' +
      '</linearGradient></defs>' +
      '<path d="' + area + '" fill="url(#' + gradientId + ')"/>' +
      '<path d="' + line + '" fill="none" stroke="#3b82f6" stroke-width="2" stroke-linejoin="round" stroke-linecap="round"/>' +
      dots + labels +
      '</svg>';
  }

  // ---------------------------------------------------------------- navigation / events

  function openWatchlist() {
    navStack.push(view);
    view = 'watchlist';
    renderWatchlist();
  }

  function openWeather() {
    navStack.push(view);
    view = 'weather';
    renderWeatherDetail();
  }

  function goBack() {
    bridge.post({ type: 'closeDetail' });
    detailSecid = null;
    detailPeriod = 'day';
    lastDetail = null;
    lastKline = null;
    const previous = navStack.pop() || 'home';
    view = previous;
    if (previous === 'watchlist') renderWatchlist();
    else if (previous === 'weather') renderWeatherDetail();
    else renderHome();
  }

  app.addEventListener('click', event => {
    if (suppressRowClick) {
      suppressRowClick = false;
      event.stopPropagation();
      return;
    }

    if (event.target.closest('#backBtn')) {
      goBack();
      return;
    }

    if (view === 'detail') {
      const periodTab = event.target.closest('.period-tab[data-period]');
      if (periodTab) {
        switchDetailPeriod(periodTab.dataset.period);
      }
      return;
    }

    if (view === 'home') {
      // 剪贴板页、工具页的点击单独分发
      if (tab === 'clipboard') {
        handleClipboardClick(event);
        return;
      }

      if (tab === 'tools') {
        handleToolsClick(event);
        return;
      }

      if (event.target.closest('#refreshTool')) {
        requestRefresh();
        event.stopPropagation();
        return;
      }

      if (event.target.closest('#sortBtn')) {
        cycleSort();
        event.stopPropagation();
        return;
      }

      if (event.target.closest('.strip-check[data-secid]')) {
        toggleStrip(event.target.closest('.strip-check[data-secid]'));
        event.stopPropagation();
        return;
      }

      if (event.target.closest('#stripAllBtn')) {
        setStripAll(true);
        event.stopPropagation();
        return;
      }

      if (event.target.closest('#stripNoneBtn')) {
        setStripAll(false);
        event.stopPropagation();
        return;
      }

      if (event.target.closest('#webBtn')) {
        bridge.post({ type: 'openWeb' });
        event.stopPropagation();
        return;
      }

      if (event.target.closest('#addBtn')) {
        openAddPanel();
        event.stopPropagation();
        return;
      }

      if (event.target.closest('#manageBtn')) {
        manageMode = !manageMode;
        renderHome();
        event.stopPropagation();
        return;
      }

      if (event.target.closest('#addClose')) {
        closeAddPanel();
        event.stopPropagation();
        return;
      }

      const result = event.target.closest('.sr-row[data-idx]');
      if (result) {
        addFromResult(Number(result.dataset.idx));
        return;
      }

      const action = event.target.closest('[data-action]');
      if (action) {
        const row = action.closest('.stock-row') || action.closest('.web-stock-card');
        if (row) {
          const secid = row.dataset.secid;
          if (action.dataset.action === 'remove') bridge.post({ type: 'removeStock', secid });
          else if (action.dataset.action === 'up') bridge.post({ type: 'moveStock', secid, dir: -1 });
          else if (action.dataset.action === 'down') bridge.post({ type: 'moveStock', secid, dir: 1 });
        }
        event.stopPropagation();
        return;
      }

      const chip = event.target.closest('.chip[data-secid]');
      if (chip) {
        event.stopPropagation();
        // 管理模式下指数卡片只用于勾选轮播，不打开分时详情（与自选股行一致）
        if (!manageMode) openDetail(chip.dataset.secid);
        return;
      }

      const stockRow = event.target.closest('.stock-row[data-secid]');
      if (stockRow) {
        if (!manageMode) openDetail(stockRow.dataset.secid);
        return;
      }

      const webCard = event.target.closest('.web-stock-card[data-secid]');
      if (webCard) {
        // 管理模式与拖动排序后不打开详情
        if (!manageMode) openDetail(webCard.dataset.secid);
        return;
      }
      return;
    }

    if (view === 'watchlist') {
      if (event.target.closest('#webBtn')) {
        bridge.post({ type: 'openWeb' });
        event.stopPropagation();
        return;
      }

      if (event.target.closest('#addBtn')) {
        openAddPanel();
        return;
      }

      if (event.target.closest('#refreshBtn')) {
        bridge.post({ type: 'refresh' });
        showToast('正在刷新数据');
        return;
      }

      const result = event.target.closest('.sr-row[data-idx]');
      if (result) {
        addFromResult(Number(result.dataset.idx));
        return;
      }

      const action = event.target.closest('[data-action]');
      if (action) {
        const row = action.closest('.wl-row');
        if (row) {
          const secid = row.dataset.secid;
          if (action.dataset.action === 'remove') bridge.post({ type: 'removeStock', secid });
          else if (action.dataset.action === 'up') bridge.post({ type: 'moveStock', secid, dir: -1 });
          else if (action.dataset.action === 'down') bridge.post({ type: 'moveStock', secid, dir: 1 });
        }
        event.stopPropagation();
        return;
      }

      const row = event.target.closest('.wl-row[data-secid]');
      if (row) openDetail(row.dataset.secid);
    }
  });

  // ---------------------------------------------------------------- watchlist drag sort

  const DRAG_SLOP = 5;
  // 长按多久后抬起（ms）
  const DRAG_HOLD = 250;
  // 触发自动滚动的边缘区域高度（px）
  const DRAG_EDGE = 56;
  // 自动滚动的最大速度（px/s）
  const DRAG_MAX_SPEED = 640;
  // 让位 / 落位动画的弹簧参数：角频率（rad/s）与阻尼比，略带一点回弹
  const SPRING_OMEGA = 34;
  const SPRING_ZETA = 0.78;

  /**
   * 让位动画使用的弹簧推进一帧（半隐式欧拉）。
   * @param {object} part 形如 { value, velocity, target } 的弹簧状态，原地修改。
   * @param {number} dt 帧间隔（秒）。
   * @returns {boolean} 已静止在目标位置时返回 true。
   */
  function stepSpring(part, dt) {
    part.velocity += (-2 * SPRING_ZETA * SPRING_OMEGA * part.velocity -
      SPRING_OMEGA * SPRING_OMEGA * (part.value - part.target)) * dt;
    part.value += part.velocity * dt;
    if (Math.abs(part.value - part.target) < 0.3 && Math.abs(part.velocity) < 20) {
      part.value = part.target;
      part.velocity = 0;
      return true;
    }
    return false;
  }

  /**
   * 进入拖动：被按住的行脱离文档流并抬起，原位留下等高的占位元素，
   * 其余行准备做让位动画，同时显示落点槽位提示。
   */
  function beginRowDrag() {
    const drag = rowDrag;
    if (!drag || drag.phase !== 'pending') return;
    clearTimeout(drag.holdTimer);

    const list = drag.row.parentElement;
    const rows = Array.from(list.querySelectorAll('.stock-row[data-secid]'));
    const rect = drag.row.getBoundingClientRect();
    const startIndex = rows.indexOf(drag.row);
    const following = rows[startIndex + 1];
    const pitch = following ? following.getBoundingClientRect().top - rect.top : rect.height + 4;

    const holder = document.createElement('div');
    holder.className = 'stock-drop';
    list.insertBefore(holder, drag.row);

    const hint = document.createElement('div');
    hint.className = 'stock-drop-hint';
    hint.style.left = rect.left + 'px';
    hint.style.top = rect.top + 'px';
    hint.style.width = rect.width + 'px';
    hint.style.height = rect.height + 'px';
    list.appendChild(hint);
    void hint.offsetWidth;
    hint.classList.add('show');

    drag.phase = 'drag';
    drag.list = list;
    drag.holder = holder;
    drag.hint = hint;
    drag.startIndex = startIndex;
    drag.slot = startIndex;
    drag.pitch = pitch;
    drag.rowHeight = rect.height;
    drag.padTop = parseFloat(getComputedStyle(list).paddingTop) || 0;
    drag.grabY = drag.pointerY - rect.top;
    drag.floatY = rect.top;
    // items：除被拖行外的各行及其让位偏移；gap：落点槽位；float：松手后的落位
    drag.items = rows.filter(item => item !== drag.row).map(el => ({ el, value: 0, velocity: 0, target: 0, drawn: 0 }));
    drag.gap = { value: rect.top, velocity: 0, target: rect.top };
    drag.float = { value: rect.top, velocity: 0, target: rect.top };

    drag.row.classList.add('dragging');
    drag.row.style.left = rect.left + 'px';
    drag.row.style.top = rect.top + 'px';
    drag.row.style.width = rect.width + 'px';
    list.classList.add('reordering');
    drag.frame = requestAnimationFrame(rowDragFrame);
  }

  /**
   * 拖动的逐帧更新：边缘自动滚动 → 计算落点槽位 → 弹簧推进让位行、槽位提示与落位中的浮动行。
   * @param {number} now requestAnimationFrame 提供的时间戳。
   */
  function rowDragFrame(now) {
    const drag = rowDrag;
    if (!drag) return;
    drag.frame = 0;

    // 列表在拖动期间被整体重绘（如清除全部股票）：放弃本次拖动
    if (!drag.row.isConnected) {
      rowDrag = null;
      stateDirty = false;
      return;
    }

    const dt = drag.lastTime ? Math.min(0.034, Math.max(0.001, (now - drag.lastTime) / 1000)) : 1 / 60;
    drag.lastTime = now;
    const list = drag.list;
    const rect = list.getBoundingClientRect();
    let settled = true;

    if (drag.phase === 'drag') {
      const y = drag.pointerY;

      // 边缘自动滚动：指针越靠近列表上下边缘越快，拖出列表范围时按最大速度
      const edge = Math.min(DRAG_EDGE, rect.height / 3);
      let speed = 0;
      if (edge > 0) {
        if (y < rect.top + edge) speed = -Math.min(1, (rect.top + edge - y) / edge);
        else if (y > rect.bottom - edge) speed = Math.min(1, (y - (rect.bottom - edge)) / edge);
      }
      if (speed) list.scrollTop += speed * DRAG_MAX_SPEED * dt;

      // 第 0 行的上沿（视口坐标）：随滚动变化
      const base = rect.top + drag.padTop - list.scrollTop;
      // 落点槽位 = 中点位于指针之上的行数；指针在列表外时按边缘处计算
      const probe = Math.min(Math.max(y, rect.top + 1), rect.bottom - 1);
      let slot = 0;
      drag.items.forEach((item, index) => {
        const middle = base + (index + (index < drag.slot ? 0 : 1)) * drag.pitch + drag.rowHeight / 2;
        if (probe > middle) slot++;
      });
      drag.slot = slot;

      drag.items.forEach((item, index) => {
        item.target = ((index >= slot ? 1 : 0) - (index >= drag.startIndex ? 1 : 0)) * drag.pitch;
      });
      drag.gap.target = base + slot * drag.pitch;
      drag.floatY = y - drag.grabY;
    } else {
      // 落位：浮动行弹向占位元素的位置
      if (!stepSpring(drag.float, dt)) settled = false;
      drag.floatY = drag.float.value;
    }

    drag.items.forEach(item => {
      if (!stepSpring(item, dt)) settled = false;
      const rounded = Math.round(item.value * 100) / 100;
      if (rounded !== item.drawn) {
        item.drawn = rounded;
        item.el.style.transform = rounded ? 'translateY(' + rounded + 'px)' : '';
      }
    });
    stepSpring(drag.gap, dt);
    drag.hint.style.top = drag.gap.value.toFixed(1) + 'px';
    drag.row.style.top = drag.floatY.toFixed(1) + 'px';

    if (drag.phase === 'drop' && (settled || now - drag.dropTime > 500)) {
      finishRowDrag();
      return;
    }
    drag.frame = requestAnimationFrame(rowDragFrame);
  }

  /**
   * 松手或取消：占位元素移到目标槽位，让位中的行与浮动行一起弹回；动画结束后提交新顺序。
   * @param {boolean} cancelled 是否取消拖动（放回原位，不提交顺序）。
   */
  function endRowDrag(cancelled) {
    const drag = rowDrag;
    if (!drag || drag.phase !== 'drag') return;

    const slot = cancelled ? drag.startIndex : drag.slot;
    const others = drag.items.map(item => item.el);
    drag.slot = slot;
    drag.cancelled = cancelled;
    if (slot === 0) drag.list.insertBefore(drag.holder, others[0] || null);
    else others[slot - 1].after(drag.holder);

    // 占位元素换位后各行的自然位置随之改变，换算偏移量可保持画面不动并继续弹回 0
    drag.items.forEach((item, index) => {
      item.value -= ((index >= slot ? 1 : 0) - (index >= drag.startIndex ? 1 : 0)) * drag.pitch;
      item.target = 0;
    });

    drag.phase = 'drop';
    drag.dropTime = performance.now();
    drag.float.value = drag.floatY;
    drag.float.velocity = 0;
    drag.float.target = drag.holder.getBoundingClientRect().top;
    drag.row.classList.add('landing');
    drag.hint.classList.remove('show');

    // 松开后浏览器会紧接着补发一次 click，需拦截以免打开详情
    suppressRowClick = true;
    setTimeout(() => { suppressRowClick = false; }, 350);
    if (!drag.frame) drag.frame = requestAnimationFrame(rowDragFrame);
  }

  /**
   * 拖动结束：被拖行放回占位元素的位置、清除拖动样式，提交新顺序并补上拖动期间积压的重绘。
   */
  function finishRowDrag() {
    const drag = rowDrag;
    rowDrag = null;
    cancelAnimationFrame(drag.frame);

    drag.items.forEach(item => {
      item.el.style.transform = '';
    });
    drag.hint.remove();
    drag.list.classList.remove('reordering');
    drag.row.classList.remove('dragging', 'landing');
    drag.row.style.cssText = '';
    drag.holder.replaceWith(drag.row);

    if (!drag.cancelled && drag.slot !== drag.startIndex) {
      // 松手后位于被拖行之后的那一行；不存在则表示移到末尾
      const next = drag.items[drag.slot];
      bridge.post({ type: 'reorderStock', secid: drag.secid, beforeSecid: next ? next.el.dataset.secid : '' });
    }

    if (stateDirty) {
      stateDirty = false;
      renderHome();
    }
  }

  /**
   * 取消拖动：尚未抬起时直接丢弃，拖动中则放回原位。
   * @param {Event} [event] 触发取消的指针事件；指针不匹配时忽略。
   */
  function cancelRowDrag(event) {
    const drag = rowDrag;
    if (!drag || (event && event.pointerId !== drag.pointerId)) return;
    if (drag.phase === 'pending') {
      clearTimeout(drag.holdTimer);
      rowDrag = null;
    } else if (drag.phase === 'drag') {
      endRowDrag(true);
    }
  }

  document.addEventListener('pointerdown', event => {
    if (view !== 'home' || webMode || tab !== 'stock' || event.button !== 0 || rowDrag) return;
    // 涨幅排序视图下行的位置由涨跌幅决定，不启动拖动
    if (!manageMode && sortMode !== 'none') return;
    const row = event.target.closest('.stock-row[data-secid]');
    if (!row || event.target.closest('button')) return;

    rowDrag = {
      phase: 'pending',
      row,
      secid: row.dataset.secid,
      pointerId: event.pointerId,
      startX: event.clientX,
      startY: event.clientY,
      pointerY: event.clientY
    };
    try {
      // 捕获指针：拖出面板窗口后仍能持续收到移动与松开事件
      row.setPointerCapture(event.pointerId);
    } catch {
      // 指针已释放时忽略
    }
    rowDrag.holdTimer = setTimeout(() => {
      if (rowDrag && rowDrag.phase === 'pending') beginRowDrag();
    }, DRAG_HOLD);
  });

  document.addEventListener('pointermove', event => {
    const drag = rowDrag;
    if (!drag || event.pointerId !== drag.pointerId) return;
    drag.pointerY = event.clientY;

    if (drag.phase === 'pending') {
      const dx = event.clientX - drag.startX;
      const dy = event.clientY - drag.startY;
      if (Math.sqrt(dx * dx + dy * dy) < DRAG_SLOP) return;
      beginRowDrag();
    }
    if (drag.phase === 'drag' && !drag.frame) {
      drag.frame = requestAnimationFrame(rowDragFrame);
    }
  });

  document.addEventListener('pointerup', event => {
    const drag = rowDrag;
    if (!drag || event.pointerId !== drag.pointerId) return;
    if (drag.phase === 'pending') {
      // 普通点击
      clearTimeout(drag.holdTimer);
      rowDrag = null;
      return;
    }
    if (drag.phase === 'drag') endRowDrag(false);
  });

  document.addEventListener('pointercancel', cancelRowDrag);
  document.addEventListener('lostpointercapture', cancelRowDrag);
  window.addEventListener('blur', () => cancelRowDrag());

  // ---------------------------------------------------------------- web card drag sort

  // 浏览器独立视图的长按门槛与拖动状态
  const WEB_DRAG_HOLD = 250;
  const WEB_DRAG_SLOP = 5;

  let webDrag = null;

  /**
   * 读取网页自选股网格的几何信息：卡片相对网格的位置、列数、横纵间距。
   * @returns {object|null} 网格信息；卡片不足 2 个或找不到网格时返回 null。
   */
  function webGridMetrics() {
    const grid = document.querySelector('.web-stock-grid');
    if (!grid) return null;
    const cards = Array.from(grid.querySelectorAll('.web-stock-card[data-secid]'));
    if (cards.length < 2) return null;

    const gridRect = grid.getBoundingClientRect();
    const rects = cards.map(el => {
      const rect = el.getBoundingClientRect();
      return { el, x: rect.left - gridRect.left, y: rect.top - gridRect.top };
    });

    // 第一行卡片数即列数；只有一列 / 一行时用卡片尺寸加间距近似
    const firstY = rects[0].y;
    let cols = 1;
    while (cols < rects.length && Math.abs(rects[cols].y - firstY) < 1) cols++;
    const pitchX = cols > 1 ? rects[1].x - rects[0].x : rects[0].el.offsetWidth + 14;
    const pitchY = rects.length > cols ? rects[cols].y - rects[0].y : rects[0].el.offsetHeight + 14;

    return { grid, gridRect, rects, cols, pitchX, pitchY };
  }

  /**
   * 进入网页卡片拖动：原卡片留作落点占位，创建跟手的浮动卡片，其余卡片准备让位。
   */
  function beginWebCardDrag() {
    const drag = webDrag;
    if (!drag || drag.phase !== 'pending') return;
    clearTimeout(drag.holdTimer);

    const metrics = webGridMetrics();
    if (!metrics) {
      webDrag = null;
      return;
    }

    const index = metrics.rects.findIndex(item => item.el === drag.card);
    if (index < 0) {
      webDrag = null;
      return;
    }

    const rect = drag.card.getBoundingClientRect();
    drag.phase = 'drag';
    drag.metrics = metrics;
    drag.startIndex = index;
    drag.slot = index;

    drag.card.classList.add('web-drag-source');
    metrics.grid.classList.add('web-reordering');

    const ghost = drag.card.cloneNode(true);
    ghost.classList.add('web-drag-ghost');
    ghost.style.width = rect.width + 'px';
    ghost.style.left = rect.left + 'px';
    ghost.style.top = rect.top + 'px';
    document.body.appendChild(ghost);
    drag.ghost = ghost;
  }

  /**
   * 拖动中的逐次更新：浮动卡片跟随指针，按指针所在行列计算落点，让其余卡片平移到新位置。
   * @param {number} clientX 指针横坐标。
   * @param {number} clientY 指针纵坐标。
   */
  function updateWebCardDrag(clientX, clientY) {
    const drag = webDrag;
    if (!drag || drag.phase !== 'drag' || !drag.ghost) return;

    const metrics = drag.metrics;
    drag.ghost.style.transform = 'translate(' + (clientX - drag.startX).toFixed(1) + 'px,' +
      (clientY - drag.startY).toFixed(1) + 'px) scale(1.02)';

    // 指针所在行列 → 落点序号；最后一行之后的空白归入末尾
    const first = metrics.rects[0];
    const localX = clientX - metrics.gridRect.left - first.x;
    const localY = clientY - metrics.gridRect.top - first.y;
    const col = Math.max(0, Math.min(metrics.cols - 1, Math.floor(localX / metrics.pitchX)));
    const row = Math.max(0, Math.floor(localY / metrics.pitchY));
    const slot = Math.max(0, Math.min(metrics.rects.length - 1, row * metrics.cols + col));
    drag.slot = slot;

    // 让位：原位置与落点之间的卡片整体前移或后移一格
    metrics.rects.forEach((item, index) => {
      if (index === drag.startIndex) return;
      let target = index;
      if (index < drag.startIndex && index >= slot) target = index + 1;
      else if (index > drag.startIndex && index <= slot) target = index - 1;
      const dx = (target % metrics.cols) * metrics.pitchX - item.x;
      const dy = Math.floor(target / metrics.cols) * metrics.pitchY - item.y;
      item.el.style.transform = dx || dy
        ? 'translate(' + dx.toFixed(1) + 'px,' + dy.toFixed(1) + 'px)'
        : '';
    });
  }

  /**
   * 结束网页卡片拖动：恢复卡片样式；未取消且落点变化时更新本地顺序并写回主程序。
   * @param {boolean} cancelled 是否取消（放回原位，不提交顺序）。
   */
  function finishWebCardDrag(cancelled) {
    const drag = webDrag;
    if (!drag) return;
    webDrag = null;
    clearTimeout(drag.holdTimer);

    const wasDragging = drag.phase === 'drag';
    if (drag.ghost) {
      drag.ghost.remove();
      drag.ghost = null;
    }
    drag.card.classList.remove('web-drag-source');
    if (drag.metrics) {
      drag.metrics.grid.classList.remove('web-reordering');
      drag.metrics.rects.forEach(item => { item.el.style.transform = ''; });
    }

    // 拖动结束后浏览器会补发一次 click，需拦截以免打开详情
    if (wasDragging) {
      suppressRowClick = true;
      setTimeout(() => { suppressRowClick = false; }, 350);
    }

    const moved = !cancelled && wasDragging && drag.slot !== drag.startIndex;
    if (moved) {
      // 构造拖动后的顺序，取拖动项之后的一项作为 beforeSecid
      const order = drag.metrics.rects.map(item => item.el);
      const next = [];
      order.forEach((el, index) => {
        if (index === drag.startIndex) return;
        let target = index;
        if (index < drag.startIndex && index >= drag.slot) target = index + 1;
        else if (index > drag.startIndex && index <= drag.slot) target = index - 1;
        next[target] = el;
      });
      next[drag.slot] = drag.card;
      const before = next[drag.slot + 1] ? next[drag.slot + 1].dataset.secid : '';

      // 先更新本地顺序立即生效，再写回主程序；写回失败时下一次轮询会恢复真实顺序
      reorderWatchlistLocal(drag.secid, before);
      renderHome();
      bridge.post({ type: 'reorderStock', secid: drag.secid, beforeSecid: before });
      return;
    }

    renderHome();
  }

  /**
   * 取消网页卡片拖动：尚未抬起时直接丢弃，拖动中则放回原位。
   * @param {Event} [event] 触发取消的指针事件；指针不匹配时忽略。
   */
  function cancelWebCardDrag(event) {
    const drag = webDrag;
    if (!drag || (event && event.pointerId !== drag.pointerId)) return;
    if (drag.phase === 'pending') {
      clearTimeout(drag.holdTimer);
      webDrag = null;
      return;
    }
    finishWebCardDrag(true);
  }

  /**
   * 按网页拖动的结果调整本地自选股顺序，使重绘结果立即与目标位置一致。
   * @param {string} secid 被拖动的标的标识。
   * @param {string} beforeSecid 目标位置之后紧邻的标的标识，空串表示移到末尾。
   */
  function reorderWatchlistLocal(secid, beforeSecid) {
    const items = state.watchlist.slice();
    const from = items.findIndex(item => watchSecid(item) === secid);
    if (from < 0) return;

    const item = items.splice(from, 1)[0];
    const to = beforeSecid ? items.findIndex(entry => watchSecid(entry) === beforeSecid) : -1;
    if (to < 0) items.push(item);
    else items.splice(to, 0, item);
    state.watchlist = items;
  }

  document.addEventListener('pointerdown', event => {
    if (!webMode || view !== 'home' || tab !== 'stock' || event.button !== 0 || webDrag) return;
    // 涨幅排序视图下卡片位置由涨跌幅决定，不启动拖动
    if (sortMode !== 'none') return;
    if (event.target.closest('button')) return;
    const card = event.target.closest('.web-stock-card[data-secid]');
    if (!card) return;

    webDrag = {
      phase: 'pending',
      card,
      secid: card.dataset.secid,
      pointerId: event.pointerId,
      startX: event.clientX,
      startY: event.clientY
    };
    try {
      // 捕获指针：拖出卡片范围后仍能持续收到移动与松开事件
      card.setPointerCapture(event.pointerId);
    } catch {
      // 指针已释放时忽略
    }
    webDrag.holdTimer = setTimeout(() => {
      if (webDrag && webDrag.phase === 'pending') beginWebCardDrag();
    }, WEB_DRAG_HOLD);
  });

  document.addEventListener('pointermove', event => {
    const drag = webDrag;
    if (!drag || event.pointerId !== drag.pointerId) return;
    if (drag.phase === 'pending') {
      const dx = event.clientX - drag.startX;
      const dy = event.clientY - drag.startY;
      if (Math.sqrt(dx * dx + dy * dy) < WEB_DRAG_SLOP) return;
      beginWebCardDrag();
    }
    if (drag.phase === 'drag') updateWebCardDrag(event.clientX, event.clientY);
  });

  document.addEventListener('pointerup', event => {
    const drag = webDrag;
    if (!drag || event.pointerId !== drag.pointerId) return;
    if (drag.phase === 'pending') {
      clearTimeout(drag.holdTimer);
      webDrag = null;
      return;
    }
    finishWebCardDrag(false);
  });

  document.addEventListener('pointercancel', cancelWebCardDrag);
  document.addEventListener('lostpointercapture', cancelWebCardDrag);
  window.addEventListener('blur', () => cancelWebCardDrag());
  window.addEventListener('resize', () => {
    if (webDrag) cancelWebCardDrag();
  });

  // Esc 逐层退出：取消拖动 → 二级视图 → 添加面板 → 清空确认 → 剪贴板搜索 → 关闭面板
  window.addEventListener('keydown', event => {
    if (event.key !== 'Escape') return;
    if (rowDrag && rowDrag.phase === 'drag') {
      endRowDrag(true);
      return;
    }
    if (webDrag && webDrag.phase === 'drag') {
      finishWebCardDrag(true);
      return;
    }
    if (view !== 'home') goBack();
    else if (searchOpen) closeAddPanel();
    else if (confirmClear) cancelClearConfirm();
    else if (tab === 'clipboard' && clipQuery) clearClipSearch();
    else bridge.post({ type: 'close' });
  });

  // 页签栏点击：切换页签
  const tabbar = document.getElementById('tabbar');
  if (tabbar) {
    tabbar.addEventListener('click', event => {
      const btn = event.target.closest('.tab-btn[data-tab]');
      if (btn) switchTab(btn.dataset.tab);
    });
  }

  // 工具页输入：分钟数与指定时刻即时保存到状态变量，供重绘后恢复
  app.addEventListener('input', event => {
    if (event.target.id === 'toolMinutes') {
      toolMinutes = Number(event.target.value) || 0;
      return;
    }

    if (event.target.id === 'toolAt') {
      toolAt = event.target.value || '18:00';
    }
  });

  document.addEventListener('contextmenu', event => event.preventDefault());

  document.addEventListener('mousemove', event => {
    const chart = event.target.closest && event.target.closest('#dChart');
    if (!chart) {
      hideChartCrosshair();
      return;
    }
    showChartCrosshair(chart, event);
  });

  document.addEventListener('wheel', event => {
    const chart = event.target.closest && event.target.closest('#dChart');
    if (!chart) {
      const list = event.target.closest && event.target.closest('.stock-rows');
      if (list) {
        list.scrollTop += event.deltaY;
        event.preventDefault();
      }
      return;
    }

    if (!chartPoints.length) return;
    event.preventDefault();
    const max = chartPoints.length;
    if (max < 10) return;

    const available = chartEnd > 0 ? Math.min(chartEnd, max) : max;
    const base = chartViewCount > 0 ? Math.min(chartViewCount, available) : available;
    const step = Math.max(5, Math.round(base * 0.12));
    let next = base + (event.deltaY > 0 ? step : -step);
    next = Math.max(Math.min(20, available), Math.min(available, next));
    if (next === chartViewCount) return;

    chartViewCount = next;
    drawDetailChart();
  }, { passive: false });

  document.addEventListener('pointerdown', event => {
    const chart = event.target.closest && event.target.closest('#dChart');
    if (!chart || chartKind !== 'kline' || event.button !== 0 || !chartPoints.length) return;

    chartDragging = true;
    chartDragMoved = false;
    chartDragX = event.clientX;
    chartDragEnd = chartEnd > 0 ? chartEnd : chartPoints.length;
    chart.classList.add('dragging');
    event.preventDefault();
  });

  document.addEventListener('pointermove', event => {
    if (!chartDragging) return;
    const chart = document.getElementById('dChart');
    const svg = chart && chart.querySelector('svg');
    if (!chart || !svg) return;

    const dx = event.clientX - chartDragX;
    if (!chartDragMoved && Math.abs(dx) < 3) return;
    chartDragMoved = true;

    const range = chartVisibleRange();
    const rect = svg.getBoundingClientRect();
    if (!range.data.length || !rect.width) return;

    const step = ((chartRenderWidth - 52) / range.data.length) * (rect.width / chartRenderWidth);
    if (step <= 0) return;

    const minEnd = Math.min(range.data.length, chartPoints.length);
    const maxEnd = chartPoints.length;
    const nextEnd = Math.max(minEnd, Math.min(maxEnd, chartDragEnd - Math.round(dx / step)));
    if (nextEnd !== chartEnd) {
      chartEnd = nextEnd;
      drawDetailChart();
    }

    event.preventDefault();
  });

  function endChartPan() {
    if (!chartDragging) return;
    chartDragging = false;
    const chart = document.getElementById('dChart');
    if (chart) chart.classList.remove('dragging');
  }

  document.addEventListener('pointerup', endChartPan);
  document.addEventListener('pointercancel', endChartPan);

  // ---------------------------------------------------------------- host messages

  function onHostMessage(message) {
    if (!message || !message.type) return;

    if (message.type === 'state') {
      const previousWeatherAt = state.weather ? state.weather.updatedAt : null;
      // 行情更新时间发生变化说明手动刷新已完成：结束刷新中状态
      if (refreshing && message.updatedAt && message.updatedAt !== state.updatedAt) setRefreshing(false);
      state = {
        weather: message.weather || state.weather,
        quotes: Array.isArray(message.quotes) ? message.quotes : [],
        sparks: message.sparks || {},
        watchlist: Array.isArray(message.watchlist) ? message.watchlist : [],
        stripIndices: Array.isArray(message.stripIndices) ? message.stripIndices : [],
        markets: Array.isArray(message.markets) ? message.markets : state.markets,
        updatedAt: message.updatedAt || state.updatedAt
      };

      if (view === 'home') {
        // 天气页仅在天气数据更新时重绘；剪贴板页不随行情推送重绘
        if (tab === 'stock') {
          // 添加面板打开时不重绘：面板与浏览器视图都会按轮询间隔收到行情推送，
          // 重绘会销毁搜索框、丢失输入焦点与中文输入法的组合状态，导致无法继续输入
          if (searchOpen) return;
          // 拖动排序进行中：等动画结束再重绘，避免打断拖动
          if ((rowDrag && rowDrag.phase !== 'pending') || (webDrag && webDrag.phase !== 'pending')) {
            stateDirty = true;
            return;
          }
          if (rowDrag) cancelRowDrag();
          if (webDrag) cancelWebCardDrag();
          renderHome();
        } else if (tab === 'weather' && (state.weather ? state.weather.updatedAt : null) !== previousWeatherAt) {
          renderHome();
        }
      } else if (view === 'watchlist') {
        // 自选股视图的搜索框同样不能随行情推送重绘，否则会打断输入
        if (searchOpen) return;
        renderWatchlist();
      } else if (view === 'weather') renderWeatherDetail();
      else if (view === 'detail') updateDetailQuote();
      return;
    }

    if (message.type === 'clipboard') {
      clipItems = Array.isArray(message.items) ? message.items : [];
      clipPaused = !!message.paused;
      clipMax = Number(message.max) > 0 ? Number(message.max) : 100;
      clipLoaded = true;
      if (view === 'home' && tab === 'clipboard') syncClipboardView();
      return;
    }

    if (message.type === 'powerSchedule') {
      powerSchedule = message.active
        ? {
            action: message.action || '',
            label: message.label || '定时操作',
            dueAt: Number(message.dueAt) || 0,
            remaining: Number(message.remaining) || 0
          }
        : null;
      if (view === 'home' && tab === 'tools') renderToolsTab();
      return;
    }

    if (message.type === 'clipboardCopied') {
      if (!message.ok) {
        const failed = findClipRow(message.id);
        if (failed) failed.classList.remove('copying');
        if (pendingId === message.id) pendingId = '';
        clearTimeout(pendingTimer);
        showToast(message.warning || '复制失败，请重试');
        return;
      }
      markCopied(message.id);
      if (message.warning) showToast(message.warning);
      return;
    }

    if (message.type === 'detailStatus') {
      if (message.secid !== detailSecid || detailPeriod !== 'minute') return;
      detailStatus = message.text ? { secid: message.secid, text: message.text } : null;
      // 图表还没有数据时，把现有的占位提示换成最新的请求状态；已有数据时保留原图表不动
      const chart = document.getElementById('dChart');
      const empty = chart ? chart.querySelector('.chart-empty') : null;
      if (empty) empty.textContent = chartPlaceholder(periodLabel(detailPeriod));
      return;
    }

    if (message.type === 'detail') {
      if (message.secid !== detailSecid || detailPeriod !== 'minute') return;
      detailStatus = null;
      lastDetail = message;
      updateDetailLive();
      return;
    }

    if (message.type === 'kline') {
      if (message.secid !== detailSecid || message.period !== detailPeriod) return;
      lastKline = message;
      chartKind = 'kline';
      chartPoints = Array.isArray(message.points) ? message.points : [];
      chartViewCount = Math.min(120, chartPoints.length);
      chartEnd = chartPoints.length;
      drawDetailChart();
      const meta = document.getElementById('dMeta');
      if (meta) meta.textContent = '更新 ' + timeText(message.updatedAt);
      return;
    }

    if (message.type === 'searchResults') {
      if (message.query !== searchQuery) return;
      searchResults = Array.isArray(message.items) ? message.items : [];
      updateSearchResultsView();
      return;
    }

    if (message.type === 'stocksCleared') {
      detailSecid = null;
      navStack = [];
      view = 'home';
      renderHome();
      return;
    }

    if (message.type === 'stockRemoved') {
      if (detailSecid === message.secid) {
        detailSecid = null;
        navStack = [];
        view = 'home';
        renderHome();
      }
      return;
    }

    if (message.type === 'toast') {
      showToast(message.text);
    }
  }

  // ---------------------------------------------------------------- web view

  let webMinuteTimer = null;

  function stopWebMinutePolling() {
    if (webMinuteTimer) {
      clearInterval(webMinuteTimer);
      webMinuteTimer = null;
    }
  }

  async function fetchWebState() {
    try {
      const response = await fetch('/api/state', { cache: 'no-store' });
      if (!response.ok) return;
      const data = await response.json();
      onHostMessage(Object.assign({}, data, { type: 'state' }));
    } catch {
      // ignore network errors
    }
  }

  let webEvents = null;

  /**
   * 建立与本地服务的 SSE 长连接：桌面端刷新行情或操作后把状态推送给网页，
   * 网页据此重绘，不再按固定间隔轮询；连接断开时浏览器会自动重连。
   */
  function startWebEvents() {
    if (webEvents || typeof EventSource === 'undefined') return;
    try {
      webEvents = new EventSource('/api/events');
      webEvents.onmessage = event => {
        try {
          const data = JSON.parse(event.data);
          if (data && data.type === 'state') onHostMessage(data);
        } catch {
          // ignore malformed frames
        }
      };
    } catch {
      webEvents = null;
    }
  }

  async function fetchWebMinute(secid) {
    try {
      const response = await fetch('/api/minute?secid=' + encodeURIComponent(secid), { cache: 'no-store' });
      if (!response.ok) return;
      const data = await response.json();
      onHostMessage(Object.assign({}, data, { type: 'detail', period: 'minute' }));
    } catch {
      // ignore network errors
    }
  }

  async function fetchWebDetail(secid, period) {
    if (!secid) return;
    period = period || 'day';

    if (period === 'minute') {
      stopWebMinutePolling();
      await fetchWebMinute(secid);
      // 与面板内嵌分时保持一致，同为 2 秒刷新
      webMinuteTimer = setInterval(() => fetchWebMinute(secid), 2000);
      return;
    }

    stopWebMinutePolling();
    try {
      const response = await fetch(
        '/api/kline?secid=' + encodeURIComponent(secid) + '&period=' + encodeURIComponent(period),
        { cache: 'no-store' }
      );
      if (!response.ok) return;
      const data = await response.json();
      onHostMessage(Object.assign({}, data, { type: 'kline' }));
    } catch {
      // ignore network errors
    }
  }

  /**
   * 浏览器独立视图的证券检索：把本地 Web 服务的检索结果按主机消息的格式送回页面。
   * @param {string} query 代码或名称关键字。
   */
  async function fetchWebSearch(query) {
    try {
      const response = await fetch('/api/search?query=' + encodeURIComponent(query || ''), { cache: 'no-store' });
      if (!response.ok) return;
      const data = await response.json();
      onHostMessage(Object.assign({}, data, { type: 'searchResults' }));
    } catch {
      // ignore network errors
    }
  }

  /**
   * 拼装带查询参数的本地 Web 服务地址。
   * @param {string} path 接口路径，如 /api/add。
   * @param {object} params 查询参数，值为 null / undefined 的项会被忽略。
   * @returns {string} 完整地址。
   */
  function webQuery(path, params) {
    const pairs = Object.keys(params || {})
      .filter(key => params[key] !== undefined && params[key] !== null)
      .map(key => encodeURIComponent(key) + '=' + encodeURIComponent(params[key]));
    return path + (pairs.length ? '?' + pairs.join('&') : '');
  }

  /**
   * 调用本地 Web 服务的写操作，并随后拉取最新状态（写入在主程序中执行，需要短暂等待）。
   * @param {string} path 接口路径。
   * @param {object} params 查询参数。
   */
  function webCommand(path, params) {
    fetch(webQuery(path, params), { cache: 'no-store' }).catch(() => {});
    // 写入在主程序中异步完成，SSE 会推送最新状态；这里保留一次拉取作为兜底
    setTimeout(fetchWebState, 1200);
  }

  function handleWebRequest(message) {
    if (!message || !message.type) return;
    switch (message.type) {
      case 'ready':
        fetchWebState();
        break;
      case 'refresh':
        fetch('/api/refresh', { cache: 'no-store' }).catch(() => {});
        fetchWebState();
        setTimeout(fetchWebState, 1500);
        setTimeout(fetchWebState, 4000);
        setTimeout(fetchWebState, 8000);
        break;
      case 'openDetail':
      case 'loadKline':
        fetchWebDetail(message.secid, message.period);
        break;
      case 'closeDetail':
        stopWebMinutePolling();
        break;
      case 'search':
        fetchWebSearch(message.query);
        break;
      case 'addStock':
        webCommand('/api/add', {
          code: message.code,
          market: message.market == null ? -1 : message.market,
          name: message.name || '',
          eastSecid: message.eastSecid || '',
          isIndex: message.isIndex ? 1 : 0
        });
        break;
      case 'removeStock':
        webCommand('/api/remove', { secid: message.secid });
        break;
      case 'moveStock':
        webCommand('/api/move', { secid: message.secid, dir: message.dir });
        break;
      case 'reorderStock':
        webCommand('/api/reorder', { secid: message.secid, beforeSecid: message.beforeSecid || '' });
        break;
      case 'setStrip':
        webCommand('/api/strip', { secid: message.secid, selected: message.selected ? 1 : 0 });
        break;
      case 'setStripAll':
        webCommand('/api/strip-all', { selected: message.selected ? 1 : 0 });
        break;
    }
  }

  // 浏览器窗口尺寸变化：详情页图表按新的窗口尺寸重绘
  let webResizeTimer = null;
  window.addEventListener('resize', () => {
    if (!webMode) return;
    clearTimeout(webResizeTimer);
    webResizeTimer = setTimeout(() => {
      if (view === 'detail' && chartPoints.length) drawDetailChart();
    }, 120);
  });

  // ---------------------------------------------------------------- preview / boot

  function demo() {
    const makeQuote = (secid, code, market, name, price, pct, isIndex) => ({
      secid,
      code,
      market,
      name,
      price,
      change: price * pct / 100,
      changePercent: pct,
      open: price * 0.995,
      high: price * 1.012,
      low: price * 0.985,
      prevClose: price / (1 + pct / 100),
      volume: 1234567,
      amount: 987654321,
      isIndex: !!isIndex
    });

    const makeSpark = (base, pct) => ({
      prevClose: base,
      points: Array.from({ length: 40 }, (_, index) =>
        base * (1 + Math.sin(index / 4.5) * 0.004 + (pct >= 0 ? 1 : -1) * index * 0.00015)
      )
    });

    const quotes = [
      makeQuote('1.000001', '000001', 1, '上证指数', 3667.76, 0.40, true),
      makeQuote('1.000688', '000688', 1, '科创50', 1397.74, 1.90, true),
      makeQuote('0.399001', '399001', 0, '深证成指', 11062.43, 0.55, true),
      makeQuote('0.399006', '399006', 0, '创业板指', 2484.30, 0.62, true),
      makeQuote('hk.HSI', 'HSI', 2, '恒生指数', 22642.86, -0.69, true),
      makeQuote('hk.HSTECH', 'HSTECH', 2, '恒生科技', 3535.82, -1.43, true),
      makeQuote('us.IXIC', 'IXIC', 3, '纳斯达克', 24800.05, 1.31, true),
      makeQuote('us.INX', 'INX', 3, '标普500', 7404.20, 0.81, true),
      makeQuote('1.600519', '600519', 1, '贵州茅台', 1680.00, 1.24),
      makeQuote('0.300750', '300750', 0, '宁德时代', 210.35, -0.86),
      makeQuote('1.601318', '601318', 1, '中国平安', 52.18, 0.42),
      makeQuote('0.002594', '002594', 0, '比亚迪', 245.80, 1.05),
      makeQuote('1.600036', '600036', 1, '招商银行', 39.52, -0.32),
      makeQuote('0.002475', '002475', 0, '立讯精密', 38.66, 2.31),
      makeQuote('1.603259', '603259', 1, '药明康德', 62.40, -1.12),
      makeQuote('0.300059', '300059', 0, '东方财富', 26.18, 3.42),
      makeQuote('1.510300', '510300', 1, '沪深300ETF', 4.12, 0.35),
      makeQuote('1.601012', '601012', 1, '隆基绿能', 18.52, -2.05),
      makeQuote('hk.00700', '00700', 2, '腾讯控股', 412.00, 1.18),
      makeQuote('us.NVDA', 'NVDA', 3, '英伟达', 182.30, 2.76)
    ];

    state = {
      weather: {
        city: '北京',
        temp: 7.2,
        feelsLike: 5.3,
        humidity: 46,
        windSpeed: 12.4,
        weatherCode: 1,
        text: '晴间多云',
        isDay: true,
        precipProb: 10,
        sunrise: '07:12',
        sunset: '16:52',
        aqi: 62,
        aqiText: '良',
        hourly: Array.from({ length: 12 }, (_, index) => ({
          time: String((new Date().getHours() + index) % 24).padStart(2, '0') + ':00',
          temp: 7 + Math.sin(index / 3) * 2,
          code: index % 4 === 3 ? 3 : 1,
          precipProb: 10
        })),
        daily: [
          { weekday: '今天', code: 1, max: 9, min: 2 },
          { weekday: '明天', code: 3, max: 8, min: 1 },
          { weekday: '12月4日', code: 61, max: 6, min: 0 },
          { weekday: '12月5日', code: 0, max: 10, min: 1 },
          { weekday: '12月6日', code: 2, max: 8, min: -1 },
          { weekday: '12月7日', code: 3, max: 7, min: 0 }
        ],
        updatedAt: new Date().toISOString()
      },
      quotes,
      sparks: {
        '1.600519': makeSpark(1680, 1.24),
        '0.300750': makeSpark(210.35, -0.86),
        '1.601318': makeSpark(52.18, 0.42),
        '0.002594': makeSpark(245.80, 1.05),
        '1.600036': makeSpark(39.52, -0.32),
        '0.002475': makeSpark(38.66, 2.31),
        '1.603259': makeSpark(62.40, -1.12),
        '0.300059': makeSpark(26.18, 3.42),
        '1.510300': makeSpark(4.12, 0.35),
        '1.601012': makeSpark(18.52, -2.05),
        'hk.00700': makeSpark(412, 1.18),
        'us.NVDA': makeSpark(182.30, 2.76)
      },
      stripIndices: [],
      watchlist: [
        { code: '600519', market: 1, name: '贵州茅台' },
        { code: '300750', market: 0, name: '宁德时代' },
        { code: '601318', market: 1, name: '中国平安' },
        { code: '002594', market: 0, name: '比亚迪', showInStrip: false },
        { code: '600036', market: 1, name: '招商银行' },
        { code: '002475', market: 0, name: '立讯精密' },
        { code: '603259', market: 1, name: '药明康德', showInStrip: false },
        { code: '300059', market: 0, name: '东方财富' },
        { code: '510300', market: 1, name: '沪深300ETF' },
        { code: '601012', market: 1, name: '隆基绿能' },
        { code: '00700', market: 2, name: '腾讯控股' },
        { code: 'NVDA', market: 3, name: '英伟达' }
      ],
      markets: [
        { key: 'cn', name: 'A股', phase: 'open', label: '交易中' },
        { key: 'hk', name: '港股', phase: 'extended', label: '收盘竞价' },
        { key: 'us', name: '美股', phase: 'closed', label: '已收盘' }
      ],
      updatedAt: new Date().toISOString()
    };

    // 剪贴板演示数据（缩略图用内联 SVG 代替真实图片）
    const demoThumb = "data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' width='112' height='63'%3E%3Cdefs%3E%3ClinearGradient id='g' x1='0' y1='0' x2='1' y2='1'%3E%3Cstop offset='0' stop-color='%236aa8ff'/%3E%3Cstop offset='1' stop-color='%23b7e3ff'/%3E%3C/linearGradient%3E%3C/defs%3E%3Crect width='112' height='63' fill='url(%23g)'/%3E%3Ccircle cx='84' cy='20' r='10' fill='%23fff7d6'/%3E%3Cpath d='M0 63L34 30l24 22 20-16 34 27z' fill='%233f7fd0' opacity='.55'/%3E%3C/svg%3E";
    const now = Date.now();
    clipItems = [
      {
        id: 'demo-text', kind: 'text', size: 132, copyCount: 3,
        text: '会议纪要：周三 10:00 评审剪贴板面板交互稿，请提前准备好原型和标注。',
        copiedAt: new Date(now - 120000).toISOString()
      },
      {
        id: 'demo-link', kind: 'link', size: 47, copyCount: 2,
        text: 'https://github.com/AlexRanderLance/TaskbarWidgetWin',
        copiedAt: new Date(now - 1800000).toISOString()
      },
      {
        id: 'demo-table', kind: 'table', size: 118, copyCount: 1,
        text: '日期\t开盘\t收盘\t涨跌幅\r\n12-02\t18.52\t18.61\t+0.49%\r\n12-03\t18.60\t18.35\t-1.40%\r\n12-04\t18.40\t18.72\t+1.74%',
        copiedAt: new Date(now - 3600000).toISOString()
      },
      {
        id: 'demo-image', kind: 'image', size: 486220, copyCount: 1,
        thumbUrl: demoThumb, imageWidth: 1920, imageHeight: 1080,
        copiedAt: new Date(now - 7200000).toISOString()
      },
      {
        id: 'demo-file', kind: 'file', size: 0, copyCount: 1,
        files: ['H:\\1HarmonyDevelope\\taskbar\\TaskbarWidgetWin\\README.md',
          'H:\\1HarmonyDevelope\\taskbar\\TaskbarWidgetWin\\src\\Ui\\style.css'],
        copiedAt: new Date(now - 86400000).toISOString()
      },
      {
        id: 'demo-json', kind: 'text', size: 42, copyCount: 1,
        text: '{"type":"clipboard","paused":false,"max":100}',
        copiedAt: new Date(now - 86400000 * 3).toISOString()
      }
    ];
    clipLoaded = true;

    // ?tab=weather|clipboard 可直接预览指定页签；?view=… 预览二级视图
    const params = new URLSearchParams(window.location.search);
    const previewTab = params.get('tab');
    if (TABS.some(item => item.key === previewTab)) tab = previewTab;

    renderHome();

    const previewView = params.get('view');
    if (previewView === 'watchlist') openWatchlist();
    else if (previewView === 'weather') openWeather();

    if (!params.has('clean')) {
      showToast('预览模式：桌面端运行时显示实时数据');
    }
  }

  // 启动：恢复上次停留的页签（首次为股票页）和涨幅排序方式（默认自选顺序）
  tab = loadTab();
  sortMode = loadSort();

  if (host) {
    bridge.post({ type: 'ready' });
    renderHome();
  } else if (webMode) {
    renderHome();
    fetchWebState();
    // 桌面端刷新行情或操作后主动推送状态；另保留低频兜底与切回页面时的即时拉取
    startWebEvents();
    setInterval(() => {
      if (!document.hidden) fetchWebState();
    }, 60000);
    document.addEventListener('visibilitychange', () => {
      if (!document.hidden) fetchWebState();
    });

    const params = new URLSearchParams(location.search);
    const webSecid = params.get('secid');
    if (webSecid) {
      openDetail(webSecid);
      const webPeriod = params.get('period');
      if (webPeriod && webPeriod !== 'day') switchDetailPeriod(webPeriod);
    } else {
      const webView = params.get('view');
      if (webView === 'watchlist') openWatchlist();
      else if (webView === 'weather') openWeather();
    }
  } else {
    demo();
  }
})();
