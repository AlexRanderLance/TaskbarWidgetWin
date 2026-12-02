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

  let state = {
    weather: null,
    quotes: [],
    sparks: {},
    watchlist: [],
    marketOpen: false,
    updatedAt: null
  };
  let view = 'home';
  let navStack = [];
  let detailSecid = null;
  let detailPeriod = 'day';
  let lastDetail = null;
  let lastKline = null;
  let indexPage = 0;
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
  let rowDrag = null;
  let suppressRowClick = false;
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

  function timeText(value) {
    if (!value) return '';
    const date = new Date(value);
    if (Number.isNaN(date.getTime())) return '';
    return date.toLocaleTimeString('zh-CN', { hour: '2-digit', minute: '2-digit' });
  }

  function sessionLabel() {
    const now = new Date();
    const day = now.getDay();
    const minutes = now.getHours() * 60 + now.getMinutes();
    if (day === 0 || day === 6) return '周末休市';
    if (minutes >= 570 && minutes <= 690) return '交易中';
    if (minutes > 690 && minutes < 780) return '午间休市';
    if (minutes >= 780 && minutes <= 900) return '交易中';
    return '已收盘';
  }

  function showToast(text) {
    if (!text) return;
    toastEl.textContent = text;
    toastEl.classList.add('show');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => toastEl.classList.remove('show'), 2200);
  }

  // ---------------------------------------------------------------- icons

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

  function sparkSvg(spark) {
    const empty = '<svg class="spark" viewBox="0 0 160 40" preserveAspectRatio="none">' +
      '<line x1="0" y1="20" x2="160" y2="20" stroke="rgba(17,24,39,.14)" stroke-dasharray="3 4"/></svg>';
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
    const line = points.map((value, index) => (index ? 'L' : 'M') + x(index).toFixed(1) + ' ' + y(value).toFixed(1)).join(' ');
    const area = line + ' L ' + (width - pad) + ' ' + (height - pad) + ' L ' + pad + ' ' + (height - pad) + ' Z';
    const up = points[points.length - 1] >= base;
    const color = up ? '#e14b4b' : '#0f9d67';
    const gradientId = 'sp' + Math.random().toString(36).slice(2, 8);

    return '<svg class="spark" viewBox="0 0 160 40" preserveAspectRatio="none">' +
      '<defs><linearGradient id="' + gradientId + '" x1="0" y1="0" x2="0" y2="1">' +
      '<stop offset="0" stop-color="' + color + '" stop-opacity=".28"/>' +
      '<stop offset="1" stop-color="' + color + '" stop-opacity="0"/>' +
      '</linearGradient></defs>' +
      '<line x1="0" y1="' + y(base).toFixed(1) + '" x2="160" y2="' + y(base).toFixed(1) +
      '" stroke="rgba(17,24,39,.12)" stroke-dasharray="3 4"/>' +
      '<path d="' + area + '" fill="url(#' + gradientId + ')"/>' +
      '<path d="' + line + '" fill="none" stroke="' + color + '" stroke-width="1.6" stroke-linejoin="round" stroke-linecap="round"/>' +
      '</svg>';
  }

  // ---------------------------------------------------------------- home

  function indexChip(index) {
    return '<div class="chip" data-secid="' + esc(index.secid) + '">' +
      '<span class="nm">' + esc(index.name) + '</span>' +
      '<span class="px ' + trendClass(index.changePercent) + '">' + priceText(index) + '</span>' +
      '<span class="pc ' + trendClass(index.changePercent) + '">' + pctFor(index) + '</span>' +
      '</div>';
  }

  function indexChipsHtml() {
    const all = getIndices();
    if (webMode) return all.map(indexChip).join();

    const pages = Math.max(1, Math.ceil(all.length / 4));
    if (indexPage >= pages) indexPage = 0;
    const visible = all.length <= 4 ? all : all.slice(indexPage * 4, indexPage * 4 + 4);
    return visible.map(indexChip).join('');
  }

  function renderIndexStrip() {
    const strip = document.getElementById('indexStrip');
    if (strip) strip.innerHTML = indexChipsHtml();
  }

  function renderWebHome() {
    const stocks = getStocks();
    const chips = getIndices().map(indexChip).join('');
    const cards = stocks.map(quote =>
      '<div class="web-stock-card" data-secid="' + esc(quote.secid) + '">' +
      '<div class="web-card-head"><span class="web-name">' + esc(quote.name) + '</span>' +
      '<span class="web-code">' + esc(codeText(quote)) + '</span></div>' +
      '<div class="web-price-row"><span class="web-price ' + trendClass(quote.changePercent) + '">' +
      priceText(quote) + '</span><span class="web-change ' + trendClass(quote.changePercent) + '">' +
      pctFor(quote) + '</span></div>' +
      '<div class="web-spark">' + sparkSvg(state.sparks[quote.secid]) + '</div>' +
      '</div>'
    ).join('');

    app.innerHTML =
      '<div class="web-home">' +
      '<div class="web-head"><div><div class="web-title">自选股</div>' +
      '<div class="web-sub">共 ' + stocks.length + ' 只' +
      (state.updatedAt ? ' · 更新 ' + timeText(state.updatedAt) : '') + '</div></div></div>' +
      '<section class="web-index-bar">' + chips + '</section>' +
      '<div class="web-stock-grid">' +
      (cards || '<div class="web-empty">暂无自选股，请在托盘面板中添加</div>') +
      '</div></div>';
  }

  function renderHome() {
    if (webMode) {
      renderWebHome();
      return;
    }

    const weather = state.weather;
    const stocks = getStocks();
    const chips = indexChipsHtml();

    const rows = stocks.map(quote => {
      const actions = manageMode
        ? '<div class="stock-actions">' +
          '<button class="mini-btn" data-action="up" title="上移">↑</button>' +
          '<button class="mini-btn" data-action="down" title="下移">↓</button>' +
          '<button class="mini-btn danger" data-action="remove" title="删除">×</button>' +
          '</div>'
        : '';
      return '<div class="stock-row" data-secid="' + esc(quote.secid) + '">' +
        '<div class="stock-id"><div class="stock-name">' + esc(quote.name) + '</div>' +
        '<div class="stock-code">' + esc(codeText(quote)) + '</div></div>' +
        '<div class="spark-wrap">' + sparkSvg(state.sparks[quote.secid]) + '</div>' +
        '<div class="stock-quote"><div class="stock-price">' + priceText(quote) + '</div>' +
        '<div class="stock-change ' + trendClass(quote.changePercent) + '">' + pctFor(quote) + '</div></div>' +
        actions + '</div>';
    }).join('');

    const empty = '<div class="watch-empty"><div class="plus">＋</div>' +
      '<div>还没有自选股</div><div class="small">点击右上角 ＋ 添加股票</div></div>';

    const addPanel = '<div class="watch-add">' +
      '<div class="watch-add-head"><span>添加自选股</span>' +
      '<button class="watch-tool" id="addClose" title="关闭">×</button></div>' +
      '<div class="search-box open"><input class="search-input" id="searchInput" maxlength="24" ' +
      'placeholder="代码 / 名称，支持 A股、ETF、港股、美股" value="' + esc(searchQuery) + '"></div>' +
      '<div class="search-results' + (searchOpen && searchQuery ? ' open' : '') + '">' +
      searchResultsHtml() + '</div>' +
      '</div>';

    app.innerHTML =
      '<div class="home">' +
      weatherCard(weather) +
      '<section class="card watch' + (manageMode ? ' manage' : '') + (searchOpen ? ' adding' : '') + '">' +
      '<div class="watch-inner">' +
      '<div class="watch-head">' +
      '<div class="watch-title">自选股<span>' + sessionLabel() + '</span>' +
      '<div class="watch-tools">' +
      '<button class="watch-tool" id="addBtn" title="添加自选股">＋</button>' +
      '<button class="watch-tool' + (manageMode ? ' active' : '') + '" id="manageBtn" title="管理自选股">' +
      (manageMode ? '✓' : '≡') + '</button>' +
      '<button class="watch-tool" id="webBtn" title="在浏览器中打开">⤢</button>' +
      '</div></div>' +
      '<div class="indices" id="indexStrip">' + chips + '</div>' +
      '</div>' +
      '<div class="stock-rows">' + (stocks.length ? rows : empty) + '</div>' +
      '<div class="watch-foot"><span>' + (state.updatedAt ? '更新 ' + timeText(state.updatedAt) : '') +
      '</span><span>' + (manageMode
        ? '拖动排序 · ↑↓ 移动 · × 删除'
        : '共 ' + stocks.length + ' 只' + (stocks.length > 5 ? ' · 滚动查看' : '')) +
      '</span></div>' +
      '</div>' +
      addPanel +
      '</section>' +
      '</div>';

    bindSearch();
  }

  function weatherCard(weather) {
    if (!weather) {
      return '<section class="card weather" data-nav="weather">' +
        '<div class="chart-empty">天气加载中…</div></section>';
    }

    const forecast = (weather.daily || []).slice(0, 6).map(day =>
      '<div class="wx-day">' +
      '<span class="d-day">' + esc(day.weekday) + '</span>' +
      '<span class="d-ico">' + weatherSvg(day.code, true) + '</span>' +
      '<span class="d-desc">' + esc(describe(day.code)) + '</span>' +
      '<span class="d-range">' + Math.round(day.min) + '°~' + Math.round(day.max) + '°</span>' +
      '</div>'
    ).join('');

    return '<section class="card weather" data-nav="weather">' +
      '<div class="weather-inner">' +
      '<div class="weather-top">' +
      '<div class="wx-main">' +
      '<span class="wx-icon">' + weatherSvg(weather.weatherCode, weather.isDay) + '</span>' +
      '<div><div class="wx-temp">' + Math.round(weather.temp) + '<sup>°</sup></div>' +
      '<div class="wx-desc">' + esc(weather.city) + ' · ' + esc(weather.text) + '</div></div>' +
      '</div>' +
      '<div class="wx-grid">' +
      statBlock('湿度', weather.humidity + '%') +
      statBlock('风速', fmt(weather.windSpeed, 1) + ' km/h') +
      statBlock('空气质量', weather.aqi > 0 ? weather.aqiText + ' ' + weather.aqi : '--') +
      statBlock('降水概率', (weather.precipProb || 0) + '%') +
      '</div></div>' +
      '<div class="wx-forecast">' + forecast + '</div>' +
      '</div></section>';
  }

  function statBlock(key, value) {
    return '<div class="wx-stat"><div class="k">' + esc(key) + '</div><div class="v">' + esc(value) + '</div></div>';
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
      '<div class="view-sub">共 ' + stocks.length + ' 只 · 支持 A股 / ETF / 港股 / 美股</div></div>' +
      '<div class="view-actions">' +
      '<button class="icon-btn" id="webBtn" title="在浏览器中打开">⤢</button>' +
      '<button class="icon-btn" id="addBtn">＋ 添加</button>' +
      '<button class="icon-btn" id="refreshBtn">↻ 刷新</button>' +
      '</div></div>' +
      '<div class="search-box' + (searchOpen ? ' open' : '') + '">' +
      '<input class="search-input" id="searchInput" maxlength="24" ' +
      'placeholder="输入代码 / 名称搜索，回车添加 6 位代码" value="' + esc(searchQuery) + '">' +
      '</div>' +
      '<div class="search-results' + (searchOpen && searchQuery ? ' open' : '') + '">' + resultsHtml + '</div>' +
      '<div class="list">' +
      (stockRows || '<div class="list-empty">暂无自选股，点击右上角添加</div>') +
      '</div>' +
      '</section>';

    bindSearch();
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

      if (searchResults.length > 0) {
        addFromResult(0);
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

  function searchResultsHtml() {
    if (!searchOpen || !searchQuery) return '';
    if (!searchResults.length) {
      return '<div class="sr-empty">没有匹配结果，回车按代码添加</div>';
    }

    return searchResults.map((item, index) =>
      '<div class="sr-row" data-idx="' + index + '">' +
      '<span>' + esc(item.name) + '</span>' +
      '<span class="code">' + esc(marketLabel(item.market) + item.code) + '</span>' +
      '<span class="type">' + esc(searchTypeLabel(item.typeName)) + '</span>' +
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

  function closeAddPanel() {
    searchOpen = false;
    searchQuery = '';
    searchResults = [];
    clearTimeout(searchTimer);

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

  function addFromResult(index) {
    const item = searchResults[index];
    if (!item) return;
    bridge.post({
      type: 'addStock',
      code: item.code,
      market: item.market,
      name: item.name,
      eastSecid: item.eastSecid || ''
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
      chart.innerHTML = '<div class="chart-empty">' + periodLabel(period) + '加载中…</div>';
    }

    bridge.post({ type: 'loadKline', secid: detailSecid, period });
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
      statBlock('成交量', fmtBig(q.volume, '手')) +
      statBlock('成交额', fmtBig(q.amount, '元'));
  }

  function detailChart(points, prevClose, viewCount, width, height) {
    if (!Array.isArray(points) || points.length < 2) {
      return '<div class="chart-empty">暂无分时数据</div>';
    }

    if (viewCount > 0 && viewCount < points.length) {
      points = points.slice(-viewCount);
    }

    const values = points.map(point => Number(point.price)).filter(Number.isFinite);
    if (values.length < 2) {
      return '<div class="chart-empty">分钟线加载中…</div>';
    }

    const padLeft = 6;
    const padRight = 46;
    const padTop = 12;
    const padBottom = 20;
    const minuteStroke = webMode ? 1.1 : 1.4;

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
    const y = value => padTop + (height - padTop - padBottom) * (1 - (value - min) / (max - min));
    const line = points.map((point, index) =>
      (index ? 'L' : 'M') + x(index).toFixed(1) + ' ' + y(point.price).toFixed(1)
    ).join(' ');
    const area = line + ' L ' + x(points.length - 1).toFixed(1) + ' ' + (height - padBottom) +
      ' L ' + padLeft + ' ' + (height - padBottom) + ' Z';

    const up = values[values.length - 1] >= base;
    const color = up ? '#e14b4b' : '#0f9d67';
    const gradientId = 'dc' + Math.random().toString(36).slice(2, 8);

    const grid = [0, 1, 2, 3].map(index => {
      const lineY = padTop + (height - padTop - padBottom) * index / 3;
      return '<line x1="' + padLeft + '" y1="' + lineY.toFixed(1) + '" x2="' + (width - padRight) +
        '" y2="' + lineY.toFixed(1) + '" stroke="rgba(17,24,39,.06)"/>';
    }).join('');

    const labels = [max, (max + min) / 2, min].map((value, index) => {
      const labelY = padTop + (height - padTop - padBottom) * index / 2 + 4;
      return '<text x="' + (width - padRight + 6) + '" y="' + labelY.toFixed(1) +
        '" fill="#7c8698" font-size="10">' + value.toFixed(2) + '</text>';
    }).join('');

    return '<svg viewBox="0 0 ' + width + ' ' + height + '">' +
      '<defs><linearGradient id="' + gradientId + '" x1="0" y1="0" x2="0" y2="1">' +
      '<stop offset="0" stop-color="' + color + '" stop-opacity=".26"/>' +
      '<stop offset="1" stop-color="' + color + '" stop-opacity="0"/>' +
      '</linearGradient></defs>' +
      grid +
      '<line x1="' + padLeft + '" y1="' + y(base).toFixed(1) + '" x2="' + (width - padRight) +
      '" y2="' + y(base).toFixed(1) + '" stroke="rgba(17,24,39,.28)" stroke-dasharray="4 5"/>' +
      '<path d="' + area + '" fill="url(#' + gradientId + ')"/>' +
      '<path d="' + line + '" fill="none" stroke="' + color +
      '" stroke-width="' + minuteStroke + '" stroke-linejoin="round" stroke-linecap="round"/>' +
      labels +
      '<text x="' + padLeft + '" y="' + (height - 5) + '" fill="#7c8698" font-size="10">' +
      esc(points[0].time || '') + '</text>' +
      '<text x="' + (width - padRight) + '" y="' + (height - 5) +
      '" text-anchor="end" fill="#7c8698" font-size="10">' + esc(points[points.length - 1].time || '') + '</text>' +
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
      chart.innerHTML = '<div class="chart-empty">' + periodLabel(detailPeriod) + '加载中…</div>';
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
      tip = '<b>' + esc(point.date) + '</b><br>' +
        '开 ' + fmt(point.open) + '　高 ' + fmt(point.high) + '<br>' +
        '低 ' + fmt(point.low) + '　收 ' + fmt(point.close);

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
      const y = val => padTop + (height - padTop - padBottom) * (1 - (val - min) / (max - min));
      valueY = y(Number(point.price));
      tip = '<b>' + esc(point.time || '') + '</b><br>价格 ' + fmt(point.price);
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

    app.innerHTML =
      '<section class="card view-card">' +
      '<div class="view-head">' +
      '<button class="back-btn" id="backBtn">‹</button>' +
      '<div><div class="view-title" id="dName">' + esc(name) + '</div>' +
      '<div class="view-sub" id="dSub">' + esc(codeText(quote)) + '</div></div>' +
      '<div class="view-actions"><span class="badge' + (state.marketOpen ? ' live' : '') + '">' +
      sessionLabel() + '</span></div>' +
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
      periodLabel(detailPeriod) + '加载中…</div></div>' +
      '<div class="detail-stats" id="dStats">' + detailStats(quote) + '</div>' +
      '</div></section>';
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
      metaElement.textContent = (state.marketOpen ? '实时 · ' : '') + '更新 ' + timeText(data.updatedAt);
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

  function tempChart(hourly) {
    const points = hourly.slice(0, 12);
    if (points.length < 2) {
      return '<div class="chart-empty">暂无逐小时数据</div>';
    }

    const width = 360;
    const height = 160;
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
        const row = action.closest('.stock-row');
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
        openDetail(chip.dataset.secid);
        return;
      }

      const stockRow = event.target.closest('.stock-row[data-secid]');
      if (stockRow) {
        if (!manageMode) openDetail(stockRow.dataset.secid);
        return;
      }

      const webCard = event.target.closest('.web-stock-card[data-secid]');
      if (webCard) {
        openDetail(webCard.dataset.secid);
        return;
      }

      const card = event.target.closest('.card[data-nav]');
      if (card && card.dataset.nav === 'weather') {
        openWeather();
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

  document.addEventListener('pointerdown', event => {
    if (view !== 'home' || webMode || event.button !== 0 || rowDrag) return;
    const row = event.target.closest('.stock-row[data-secid]');
    if (!row || event.target.closest('button')) return;

    rowDrag = {
      row,
      secid: row.dataset.secid,
      startX: event.clientX,
      startY: event.clientY,
      moved: false
    };
  });

  document.addEventListener('pointermove', event => {
    if (!rowDrag) return;
    const dx = event.clientX - rowDrag.startX;
    const dy = event.clientY - rowDrag.startY;
    if (!rowDrag.moved && Math.sqrt(dx * dx + dy * dy) < 5) return;

    if (!rowDrag.moved) {
      rowDrag.moved = true;
      rowDrag.row.classList.add('dragging');
    }

    const target = document.elementFromPoint(event.clientX, event.clientY);
    const row = target && target.closest ? target.closest('.stock-row[data-secid]') : null;
    if (row && row !== rowDrag.row) {
      const rect = row.getBoundingClientRect();
      const after = event.clientY > rect.top + rect.height / 2;
      row.parentNode.insertBefore(rowDrag.row, after ? row.nextSibling : row);
    }

    event.preventDefault();
  });

  document.addEventListener('pointerup', () => {
    if (!rowDrag) return;

    const drag = rowDrag;
    rowDrag = null;
    drag.row.classList.remove('dragging');
    if (!drag.moved) return;

    const next = drag.row.nextElementSibling;
    const beforeSecid = next && next.classList.contains('stock-row') ? next.dataset.secid : '';
    if (beforeSecid !== drag.secid) {
      bridge.post({ type: 'reorderStock', secid: drag.secid, beforeSecid });
    }

    suppressRowClick = true;
    setTimeout(() => { suppressRowClick = false; }, 350);
  });

  document.addEventListener('pointercancel', () => {
    if (!rowDrag) return;
    rowDrag.row.classList.remove('dragging');
    rowDrag = null;
  });

  window.addEventListener('keydown', event => {
    if (event.key !== 'Escape') return;
    if (view === 'home') bridge.post({ type: 'close' });
    else goBack();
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
      state = {
        weather: message.weather || state.weather,
        quotes: Array.isArray(message.quotes) ? message.quotes : [],
        sparks: message.sparks || {},
        watchlist: Array.isArray(message.watchlist) ? message.watchlist : [],
        marketOpen: !!message.marketOpen,
        updatedAt: message.updatedAt || state.updatedAt
      };

      if (view === 'home') renderHome();
      else if (view === 'watchlist') renderWatchlist();
      else if (view === 'weather') renderWeatherDetail();
      else if (view === 'detail') updateDetailQuote();
      return;
    }

    if (message.type === 'detail') {
      if (message.secid !== detailSecid || detailPeriod !== 'minute') return;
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
      webMinuteTimer = setInterval(() => fetchWebMinute(secid), 5000);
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

  function handleWebRequest(message) {
    if (!message || !message.type) return;
    switch (message.type) {
      case 'ready':
      case 'refresh':
        fetchWebState();
        break;
      case 'openDetail':
      case 'loadKline':
        fetchWebDetail(message.secid, message.period);
        break;
      case 'closeDetail':
        stopWebMinutePolling();
        break;
      case 'search':
        onHostMessage({ type: 'searchResults', query: message.query, items: [] });
        break;
      case 'addStock':
      case 'removeStock':
      case 'moveStock':
        showToast('请在桌面端管理自选股');
        break;
    }
  }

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
      makeQuote('1.600036', '600036', 1, '招商银行', 39.52, -0.32)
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
        '1.600036': makeSpark(39.52, -0.32)
      },
      watchlist: [
        { code: '600519', market: 1, name: '贵州茅台' },
        { code: '300750', market: 0, name: '宁德时代' },
        { code: '601318', market: 1, name: '中国平安' },
        { code: '002594', market: 0, name: '比亚迪' },
        { code: '600036', market: 1, name: '招商银行' }
      ],
      marketOpen: true,
      updatedAt: new Date().toISOString()
    };

    renderHome();

    const params = new URLSearchParams(window.location.search);
    const previewView = params.get('view');
    if (previewView === 'watchlist') openWatchlist();
    else if (previewView === 'weather') openWeather();

    if (!params.has('clean')) {
      showToast('预览模式：桌面端运行时显示实时数据');
    }
  }

  if (host) {
    bridge.post({ type: 'ready' });
    renderHome();
  } else if (webMode) {
    renderHome();
    fetchWebState();
    setInterval(fetchWebState, 10000);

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

  setInterval(() => {
    if (webMode || view !== 'home') return;
    const pages = Math.ceil(getIndices().length / 4);
    if (pages <= 1) return;
    indexPage = (indexPage + 1) % pages;
    renderIndexStrip();
  }, 5000);
})();
