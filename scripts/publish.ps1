$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$release = Join-Path $root 'release'
$installDir = 'D:\Misc'
$dotnet = 'dotnet'
if (Test-Path "$env:USERPROFILE\.local\lib\dotnet\dotnet.exe") {
    $dotnet = "$env:USERPROFILE\.local\lib\dotnet\dotnet.exe"
}

Push-Location $root
try {
    & $dotnet build 'src\TaskbarWidget.App\TaskbarWidget.App.csproj' -c Release
    if ($LASTEXITCODE -ne 0) { throw '主程序构建失败' }
}
finally {
    Pop-Location
}

$appExe = Join-Path $root 'src\TaskbarWidget.App\bin\Release\net48\TaskbarWidget.exe'
if (-not (Test-Path $appExe)) { throw '未找到 TaskbarWidget.exe' }

# 结束正在运行的旧版本，避免覆盖被占用的文件
$running = Get-Process -Name 'TaskbarWidget' -ErrorAction SilentlyContinue
if ($running) {
    $running | Stop-Process -Force
    foreach ($proc in $running) {
        try { $proc.WaitForExit(5000) | Out-Null } catch { }
    }
    # 等单实例锁与文件句柄完全释放
    Start-Sleep -Milliseconds 800
}

# 仓库内发布目录
New-Item -ItemType Directory -Force -Path $release | Out-Null
Copy-Item -LiteralPath $appExe -Destination (Join-Path $release 'TaskbarWidget.exe') -Force

# 本机安装目录（D:\Misc）
New-Item -ItemType Directory -Force -Path $installDir | Out-Null
Copy-Item -LiteralPath $appExe -Destination (Join-Path $installDir 'TaskbarWidget.exe') -Force

# 启动新版本：旧实例的单实例锁释放可能滞后，启动后未存活时重试
$targetExe = Join-Path $installDir 'TaskbarWidget.exe'
$started = $false
for ($i = 0; $i -lt 10; $i++) {
    Start-Process -FilePath $targetExe
    Start-Sleep -Milliseconds 800
    if (Get-Process -Name 'TaskbarWidget' -ErrorAction SilentlyContinue) {
        $started = $true
        break
    }
}

if (-not $started) { throw '新版本启动失败：请手动运行 ' + $targetExe }

Write-Host ''
Write-Host '发布完成：' -ForegroundColor Green
Write-Host "  $release\TaskbarWidget.exe"
Write-Host "  $targetExe（已启动）"
Write-Host ''
Write-Host '界面资源与 WebView2 Loader 已打包进主程序，运行时自动释放。'
