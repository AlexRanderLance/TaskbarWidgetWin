param(
    [switch]$NoStart
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$app = Join-Path $root 'release\TaskbarWidget.exe'
if (-not (Test-Path $app)) {
    $app = Join-Path $root 'src\TaskbarWidget.App\bin\Release\net48\TaskbarWidget.exe'
}
if (-not (Test-Path $app)) {
    throw '找不到 TaskbarWidget.exe，请先运行 scripts\publish.ps1'
}

if (-not $NoStart) {
    Start-Process -FilePath $app
}

Write-Host 'TaskbarWidget 已启动。' -ForegroundColor Green
Write-Host '悬浮轮播条与托盘面板会随程序启动。'
