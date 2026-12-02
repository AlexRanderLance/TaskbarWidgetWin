<p align="center">
  <img src="docs/icon.png" width="96" alt="TaskbarWidget icon" />
</p>

<h1 align="center">TaskbarWidget</h1>

<p align="center">
  Windows 10 / 11 桌面天气、指数与自选股小组件
  <br />
  悬浮轮播条 + WebView2 卡片面板
</p>

<p align="center">
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D6?logo=windows" alt="Windows 10 / 11" />
  <img src="https://img.shields.io/badge/.NET%20Framework-4.8-512BD4" alt=".NET Framework 4.8" />
  <img src="https://img.shields.io/badge/WebView2-Evergreen-4B8BF5" alt="WebView2" />
</p>

<p align="center">
  <img src="docs/panel.png" width="400" alt="主面板截图" />
  <br />
  <sub>界面截图使用演示数据，实际数据来自公开行情 / 天气接口</sub>
</p>

TaskbarWidget 是一个轻量的 Windows 桌面行情工具：常驻托盘，用悬浮轮播条快速查看自选股，点击后打开完整卡片面板。发布版本为单个 `TaskbarWidget.exe`，免安装，程序自身无需管理员权限。

## 目录

- [功能](#功能)
- [界面预览](#界面预览)
- [快速开始](#快速开始)
- [使用说明](#使用说明)
- [运行要求](#运行要求)
- [常见问题](#常见问题)
- [构建](#构建)
- [项目结构](#项目结构)
- [数据来源](#数据来源)
- [卸载](#卸载)
- [已知限制](#已知限制)
- [License](#license)

## 功能

- **悬浮轮播条**：只显示自选股轮播，每 5 秒切换；名称在格子内居中，超出宽度自动滚动；带迷你走势，价格与涨跌幅同色；切换股票带淡入淡出和轻微位移动画；可自由拖动、吸附任务栏 / 屏幕边缘并记住位置；右键直接弹出托盘菜单，可切换悬浮轮播条置顶。
- **卡片面板**：单击托盘图标或点击悬浮轮播条打开面板，天气卡 + 自选股卡上下排列，宽度 400px；天气卡显示当前天气和近 6 日天气 / 气温范围。
- **自选股管理**：首页自选股卡直接显示完整列表，默认 5 行可见、可滚动；支持搜索 A 股 / ETF / 港股 / 美股，按代码添加、删除、上下移动，数量不限；可按住个股拖动排序，右上角 ＋ / ≡ / ⤢ 分别是添加、管理、浏览器打开。每行显示名称、迷你走势图和价格。
- **指数轮播**：上证指数、科创50、深证成指、创业板指、恒生指数、恒生科技、纳斯达克、标普500，共 8 个指数，一行 4 个自动轮播；点击可查看指数详情。
- **个股 / 指数详情**：实时价格、涨跌幅、今开 / 最高 / 最低 / 昨收 / 成交量 / 成交额，支持分时、日线、周线、月线、年线切换；日 / 周 / 月 / 年线为蜡烛图并带成交量与 MA5/10/20/30/60/120 均线，首次打开会分页下载全部历史数据并缓存；鼠标移入显示十字虚线和日期 / 价格，滚轮缩放，按住图表左右拖动可平移历史区间。
- **浏览器独立视图**：自选股卡右上角 ⤢ 用默认浏览器打开独立网页版；顶部是 8 个指数的横向条，股票采用全宽响应式网格（窄屏 1 列、宽屏 2～4 列），不显示天气，不再是面板的放大版。
- **天气详情**：点击天气卡查看逐小时温度曲线和未来几天预报。
- **托盘常驻**：左键单击托盘图标打开面板；右键菜单支持显示悬浮轮播条、开机自动启动、下载 WebView2 运行库、清除所有股票数据、退出。
- **交易时段感知**：A 股交易时段每 60 秒刷新行情，非交易时段不周期请求；详情分时每 2 秒刷新，天气每 4 小时刷新。

## 界面预览

### 悬浮轮播条

<p align="center">
  <img src="docs/strip.png" width="420" alt="悬浮轮播条" />
  <br />
  <sub>名称居中，超长自动滚动；迷你走势、价格、涨跌幅用竖线分隔</sub>
</p>

悬浮轮播条是独立置顶窗口，不修改或注入任务栏；可以拖到任务栏上沿，也可以吸附到屏幕边缘，位置会自动记忆。

### 卡片面板

| 添加自选股 | 自选股管理 | 天气详情 |
| :---: | :---: | :---: |
| <img src="docs/search.png" width="260" /> | <img src="docs/watchlist.png" width="260" /> | <img src="docs/weather.png" width="260" /> |

### 浏览器视图

| 自选股总览 | 个股详情 |
| :---: | :---: |
| <img src="docs/web-home.png" width="420" /> | <img src="docs/web-detail.png" width="420" /> |

<sub>独立网页版：顶部指数横条 + 全宽响应式股票网格；详情页图表按实际像素渲染，字号统一，K 线更清晰</sub>

### 个股 / 指数详情

<p align="center">
  <img src="docs/detail.png" width="320" alt="个股详情截图" />
  <br />
  <sub>日线蜡烛图 + MA5/10/20/30/60/120，可切换分时 / 日线 / 周线 / 月线 / 年线；十字虚线显示日期、价格与均线值，滚轮缩放、拖动平移</sub>
</p>

## 快速开始

1. 下载 [release/TaskbarWidget.exe](https://github.com/AlexRanderLance/TaskbarWidgetWin/raw/main/release/TaskbarWidget.exe)，或从仓库的 [release 目录](https://github.com/AlexRanderLance/TaskbarWidgetWin/tree/main/release) 获取。
2. 双击运行，托盘出现图标；首次启动会释放界面资源并预热 WebView2，稍等几秒即可。
3. 右键托盘图标 → **显示悬浮轮播条**，它会出现在屏幕左下角。
4. 左键托盘图标或悬浮轮播条打开面板，点击自选股卡右上角的 ＋ 搜索并添加股票。

## 使用说明

- **悬浮轮播条**：单击打开面板；按住拖动可移动；靠近任务栏或屏幕边缘会自动吸附；右键弹出托盘菜单，可切换 **悬浮轮播条置顶**。每 5 秒轮播一只自选股，名称过长时自动滚动。
- **面板**：自选股列表可直接滚动，按住个股拖动可调整顺序；右上角 ＋ 添加、≡ 管理、⤢ 打开网页版；点击天气卡或指数查看详情。
- **托盘菜单**：

```text
打开面板
显示悬浮轮播条
悬浮轮播条置顶
开机自动启动
下载 WebView2 运行库
清除所有股票数据
退出
```

- **数据存储**：自选股、行情与 K 线缓存保存在 `%LOCALAPPDATA%\TaskbarWidget`，不上传任何服务器。

## 运行要求

| 组件 | 说明 |
| --- | --- |
| Windows 10 / 11（64 位） | 悬浮轮播条为独立置顶窗口，无需修改任务栏 |
| .NET Framework 4.8 | Windows 10 通常已自带 |
| WebView2 Runtime | 面板渲染依赖；大多数安装了新版 Edge 的电脑已有，缺失时程序会提示打开官方下载页 |

## 常见问题

**面板空白或提示缺少 WebView2？**
右键托盘图标 → **下载 WebView2 运行库**，安装完成后重启 TaskbarWidget。

**悬浮轮播条不见了？**
右键托盘图标，勾选 **显示悬浮轮播条**；若开启后仍看不到，检查是否被拖到了屏幕边缘之外。

**悬浮轮播条总是盖住其他窗口？**
右键托盘图标，取消勾选 **悬浮轮播条置顶**，悬浮轮播条就会像普通窗口一样被其他窗口覆盖；重新勾选即可恢复持续置顶。

**搜索不到股票？**
支持 A 股、ETF、港股和美股，优先输入股票代码；名称搜索依赖公开接口的联想结果。

**行情多久刷新？**
A 股交易时段每 60 秒刷新一次，详情分时每 2 秒刷新；非交易时段不周期请求。行情数据可能存在延迟。

**需要管理员权限吗？**
不需要。程序以当前用户身份运行，开机启动也写入当前用户启动项。

## 构建

构建机需要 .NET SDK（建议 8.0 或更高，本项目使用 SDK 10 验证）：

```powershell
git clone https://github.com/AlexRanderLance/TaskbarWidgetWin.git
cd TaskbarWidgetWin

# 发布到 release\TaskbarWidget.exe
powershell -ExecutionPolicy Bypass -File .\scripts\publish.ps1
```

发布结果只有一个文件：

```text
release\
  TaskbarWidget.exe
```

界面 HTML/CSS/JS、WebView2 Loader 均已内置，运行时自动释放。

## 项目结构

```text
TaskbarWidget/
├─ src/
│  ├─ TaskbarWidget.App/        # WPF 主程序：托盘、面板、悬浮轮播条、行情、天气
│  └─ Ui/                       # 面板 HTML / CSS / JS
├─ scripts/
│  ├─ publish.ps1               # 构建并输出 release\TaskbarWidget.exe
│  ├─ install.ps1               # 启动程序
│  └─ uninstall.ps1             # 退出程序并清理旧版任务栏组件注册
├─ docs/                        # README 截图
└─ release/                     # 发布产物
```

## 数据来源

项目只使用公开接口，不需要 API Key：

- **天气**：Open-Meteo Forecast / Ensemble / Air Quality
  - 默认城市：北京
  - 当 `api.open-meteo.com` 不可达时自动切换到 Open-Meteo Ensemble 接口
- **实时行情**：腾讯行情 `qt.gtimg.cn`
  - 备用：东方财富 `push2.eastmoney.com`
- **分时数据**：腾讯分钟线 `web.ifzq.gtimg.cn`
  - 备用：东方财富 `trends2`
- **股票搜索**：东方财富 Suggest 接口，支持 A 股、ETF、港股、美股

公开接口可能限流或调整，请勿高频请求。

## 卸载

方式一：托盘右键 → **退出**；如果开启过开机自动启动，先在菜单里取消。然后删除程序文件即可。

方式二：运行以下脚本退出程序，并清理旧版本遗留的任务栏组件注册：

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\uninstall.ps1
```

用户数据与释放文件位于：

```text
%LOCALAPPDATA%\TaskbarWidget
```

删除该目录可同时清除自选股、缓存和 WebView2 数据。

## 已知限制

- 面板依赖 WebView2 Runtime，纯净版 / LTSC 系统可能需要手动安装。
- .NET Framework 4.8 下 WebView2 使用经典控件，面板外框为直角（内部卡片保持圆角），以避免窗口区域裁剪造成的锯齿。
- 悬浮轮播条是独立置顶窗口，拖到任务栏上会覆盖该区域的原生任务栏图标。
- 行情为公开接口数据，可能存在延迟，仅供个人参考，不构成投资建议。

## License

[MIT](LICENSE) © 2026 AlexRanderLance
