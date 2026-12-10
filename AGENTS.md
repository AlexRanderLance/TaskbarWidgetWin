# AGENTS.md — TaskbarWidgetWin 协作约定

本文件供自动化编码代理使用，适用于本仓库的所有改动。

## 项目概况

- Windows 桌面股票组件：WPF（.NET Framework 4.8）+ WebView2。
- 主程序项目：`src/TaskbarWidget.App/TaskbarWidget.App.csproj`。
- 网页资源与 WebView2 Loader 打包进主程序，运行时自动释放，发布为单个 exe。

## 编码约定

- 代码文件使用 UTF-8 带 BOM + CRLF；README、.gitignore、本文件使用无 BOM + CRLF。
- 源文件要有文件头注释（含创建/修改日期），类、函数要有注释。
- 网页功能升级只修改网页部分，不动主面板代码。
- 不主动启动托盘程序；运行时效果由用户自己验证。

## 构建

本机 Visual Studio BuildTools 的 MSBuild 缺少 .NET SDK，必须使用用户本地安装的 dotnet：

```powershell
& "$env:USERPROFILE\.local\lib\dotnet\dotnet.exe" build "src\TaskbarWidget.App\TaskbarWidget.App.csproj" -c Release
```

## Git 提交

- 仓库级身份必须为 `AlexRanderLance <lanceluotian@outlook.com>`，提交前核对
  `git config --local user.name` 与 `git config --local user.email`。
- 使用英文 Conventional Commits（feat / fix / docs / chore），一次逻辑变更一个提交。
- 不提交 `release/`、exe、临时构建产物。
- 不对 main 强推；未经用户要求不改写历史提交。

## 发布 Release

1. 用户明确要求发布时，运行 `scripts\publish.ps1`：构建 → 结束旧进程 → 复制到
   `release\` 与 `D:\Misc\` → 启动新版本。
2. 版本号按远程 Release 历史递增（如 V1.7 之后为 V1.8），Release 名称用 `稳定版Vx.y`。
3. 本机没有 `gh` CLI，GitHub 凭据由 Git Credential Manager 保存。在当次命令内执行
   `"protocol=https`nhost=github.com`n`n" | git credential fill` 读取 token，
   不打印、不落盘，并先调用 `GET https://api.github.com/user` 验证。
4. 创建 Release：
   `POST https://api.github.com/repos/AlexRanderLance/TaskbarWidgetWin/releases`
   参数：`tag_name`、`target_commitish=main`、`name=稳定版Vx.y`、
   `body`（中文要点 + 英文要点）、`draft=false`、`prerelease=false`。
   正文必须用 UTF-8 字节提交，避免中文乱码；GitHub 会自动在 main 最新提交上创建 tag。
5. 上传 `release\TaskbarWidget.exe` 到返回的 `upload_url`
   （`?name=TaskbarWidget.exe`，`Content-Type: application/octet-stream`）。
6. 复核：tag 指向本次提交，Release 资产 `TaskbarWidget.exe` 的 `state=uploaded`。
