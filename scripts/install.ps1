param(
    [switch]$RestartExplorer,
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

if ($RestartExplorer) {
    Stop-Process -Name explorer -Force -ErrorAction SilentlyContinue
}

Write-Host 'TaskbarWidget 已启动。' -ForegroundColor Green
Write-Host '程序会自动释放并注册 Deskband，无需手动执行注册命令。'
Write-Host '若任务栏没有显示，请右键任务栏 -> 工具栏 -> 勾选 TaskbarWidget。'
