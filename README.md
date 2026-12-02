<p align="center">
  <img src="docs/icon.png" width="96" alt="TaskbarWidget icon" />
</p>

<h1 align="center">TaskbarWidget</h1>

<p align="center">
  Windows 10 任务栏天气 / 指数 / 自选股小组件
  <br />
  Deskband 任务栏轮播 + WebView2 卡片面板
</p>

<p align="center">
  <img src="https://img.shields.io/badge/Windows-10-0078D6?logo=windows" alt="Windows 10" />
  <img src="https://img.shields.io/badge/.NET%20Framework-4.8-512BD4" alt=".NET Framework 4.8" />
  <img src="https://img.shields.io/badge/WebView2-Evergreen-4B8BF5" alt="WebView2" />
</p>

<p align="center">
  <img src="docs/panel.png" width="400" alt="主面板截图" />
  <br />
  <sub>界面截图使用演示数据，实际数据来自公开行情 / 天气接口</sub>
</p>

## 功能

- **任务栏轮播条**：左侧固定显示北京天气，右侧整条文字轮播上证指数、科创50和前几只自选股，每 5 秒切换。
- **Win11 悬浮轮播条**：只显示自选股轮播；名称最多显示约 5 个字，超出自动来回滚动；中间带迷你走势，价格与涨跌幅同色；切换股票带淡入淡出和轻微位移动画；可自由拖动、吸附任务栏/屏幕边缘并记住位置；右键弹出完整托盘菜单。
- **卡片面板**：单击托盘图标或点击任务栏条打开面板，天气卡 + 自选股卡上下排列，宽度 400px；天气卡显示当前天气和近 6 日天气 / 气温范围。
- **自选股管理**：首页自选股卡直接显示完整列表，默认 5 行可见、可滚动；支持搜索 A 股 / ETF / 港股 / 美股，按代码添加、删除、上下移动，数量不限；可按住个股拖动排序，右上角 ＋ / ≡ / ⤢ 分别是添加、管理、浏览器打开。每行显示名称、迷你走势图和价格。
- **指数轮播**：上证指数、科创50、深证成指、创业板指、恒生指数、恒生科技、纳斯达克、标普500，共 8 个指数，一行 4 个自动轮播；点击可查看指数详情。
- **个股 / 指数详情**：实时价格、涨跌幅、今开/最高/最低/昨收/成交量/成交额，支持分时、日线、周线、月线、年线切换；日/周/月/年线为蜡烛图并带成交量与 MA5/10/20/30/60/120 均线，首次打开会分页下载全部历史数据并缓存；鼠标移入显示十字虚线和日期 / 价格，滚轮缩放，按住图表左右拖动可平移历史区间。
- **浏览器独立视图**：自选股卡右上角 ⤢ 用默认浏览器打开独立网页版；顶部是 8 个指数的横向条，股票采用全宽响应式网格（窄屏 1 列、宽屏 2～4 列），不显示天气，不再是面板的放大版。
- **天气详情**：点击天气卡查看逐小时温度曲线和未来几天预报。
- **托盘常驻**：左键单击托盘图标打开面板；右键菜单支持显示悬浮轮播条、开机自动启动、注册/修复任务栏栏、卸载、重启资源管理器、清除所有股票数据、退出。
- **自动注册**：首次运行自动释放内置 Deskband DLL 并写入当前用户注册表，无需管理员权限。
- **交易时段感知**：A 股交易时段每 60 秒刷新行情，非交易时段不周期请求；详情分时每 2 秒刷新，天气每 4 小时刷新。

## 任务栏轮播

<p align="center">
  <img src="docs/taskbar.png" width="680" alt="任务栏轮播条截图" />
  <br />
  <sub>轮播条效果示意（Windows 10 任务栏 Deskband），每 5 秒轮播指数 / 自选股</sub>
</p>

<p align="center">
  <img src="docs/strip.png" width="420" alt="Win11 悬浮轮播条" />
  <br />
  <sub>Win11 悬浮条：可贴在任务栏上沿，也可拖动吸附到任务栏或屏幕边缘</sub>
</p>

> Windows 11 已移除任务栏工具栏（Deskband）。内置的悬浮轮播条可以在不修改系统的前提下提供类似效果；如需真正嵌入任务栏，可安装 ExplorerPatcher 或 StartAllBack 恢复 Windows 10 风格任务栏。

## 面板界面

| 添加自选股 | 自选股管理 | 天气详情 |
| :---: | :---: | :---: |
| <img src="docs/search.png" width="260" /> | <img src="docs/watchlist.png" width="260" /> | <img src="docs/weather.png" width="260" /> |

## 浏览器视图

| 自选股总览 | 个股详情 |
| :---: | :---: |
| <img src="docs/web-home.png" width="420" /> | <img src="docs/web-detail.png" width="420" /> |

<sub>独立网页版：顶部指数横条 + 全宽响应式股票网格；详情页图表按实际像素渲染，字号统一，K 线更清晰</sub>

## 个股 / 指数详情

<p align="center">
  <img src="docs/detail.png" width="320" alt="个股详情截图" />
  <br />
  <sub>日线蜡烛图 + MA5/10/20/30/60/120，可切换分时 / 日线 / 周线 / 月线 / 年线；十字虚线显示日期、价格与均线值，滚轮缩放、拖动平移</sub>
</p>

## 运行要求

| 组件 | 说明 |
| --- | --- |
| Windows 10 | 任务栏轮播依赖 Windows 任务栏工具栏（Deskband） |
| Windows 11 | 无任务栏工具栏，可使用内置悬浮轮播条（托盘右键开启），面板功能不受影响 |
| .NET Framework 4.8 | Windows 10 通常已自带 |
| WebView2 Runtime | 面板渲染依赖；大多数安装了新版 Edge 的电脑已有。缺失时程序会提示打开官方下载页 |

## 快速开始

1. 下载或构建 `release/TaskbarWidget.exe`。
2. 双击运行，程序会：
   - 释放内置的 Deskband DLL 到 `%LOCALAPPDATA%\TaskbarWidget\Deskband`
   - 自动注册任务栏栏
   - 常驻托盘
3. 如果任务栏没有出现轮播条：
   - 右键任务栏 → **工具栏** → 勾选 **TaskbarWidget**
   - 或右键托盘图标 → **注册/修复任务栏栏**
   - 必要时使用托盘菜单里的 **重启资源管理器**

托盘菜单：

```text
打开面板
显示悬浮轮播条
开机自动启动
下载 WebView2 运行库
注册/修复任务栏栏
卸载任务栏栏
重启资源管理器
清除所有股票数据
退出
```

## 构建

构建机需要 .NET SDK（建议 8.0 或更高，本项目使用 SDK 10 验证）：

```powershell
cd TaskbarWidget

# 发布到 release\TaskbarWidget.exe
powershell -ExecutionPolicy Bypass -File .\scripts\publish.ps1
```

发布结果只有一个文件：

```text
release\
  TaskbarWidget.exe
```

Deskband DLL、界面 HTML/CSS/JS、WebView2 Loader 均已内置，运行时自动释放。

> `publish.ps1` 会先构建 Deskband，再把它嵌入主程序，请优先使用该脚本生成发布版本。

## 项目结构

```text
TaskbarWidget/
├─ src/
│  ├─ TaskbarWidget.App/        # WPF 主程序：托盘、面板、行情、天气、自动注册
│  ├─ TaskbarWidget.Deskband/   # net48 COM Deskband：任务栏轮播条
│  └─ Ui/                       # 面板 HTML / CSS / JS
├─ scripts/
│  ├─ publish.ps1               # 构建并输出 release\TaskbarWidget.exe
│  ├─ install.ps1               # 启动程序（自动注册）
│  └─ uninstall.ps1             # 卸载任务栏栏并退出程序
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

方式一：托盘右键 → **卸载任务栏栏**，然后退出。

方式二：

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\uninstall.ps1 -RestartExplorer
```

用户数据与释放文件位于：

```text
%LOCALAPPDATA%\TaskbarWidget
```

删除该目录可同时清除自选股、缓存和 WebView2 数据。

## 已知限制

- Windows 11 不再支持任务栏工具栏，Deskband 轮播条只能在 Windows 10 使用；Windows 11 可开启内置悬浮轮播条，或安装 ExplorerPatcher / StartAllBack 恢复经典任务栏后使用 Deskband。悬浮条拖进任务栏会覆盖该区域的原生任务栏图标。
- 面板依赖 WebView2 Runtime，纯净版/LTSC 系统可能需要手动安装。
- .NET Framework 4.8 下 WebView2 使用经典控件，面板外框为直角（内部卡片保持圆角），以避免窗口区域裁剪造成的锯齿。
- 行情为公开接口数据，可能存在延迟，仅供个人参考，不构成投资建议。
