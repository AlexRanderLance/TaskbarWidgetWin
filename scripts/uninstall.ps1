param(
    [switch]$RestartExplorer
)

$ErrorActionPreference = 'Stop'

$clsid = '{7E9C2B4A-5D31-4A8E-9B6F-2C1D8A7F3E01}'

Stop-Process -Name 'TaskbarWidget' -Force -ErrorAction SilentlyContinue
Stop-Process -Name 'TaskbarWidget.App' -Force -ErrorAction SilentlyContinue

foreach ($root in @('HKCU:\Software\Classes', 'HKLM:\Software\Classes')) {
    $clsidKey = "$root\CLSID\$clsid"
    if (Test-Path $clsidKey) {
        Remove-Item -Path $clsidKey -Recurse -Force -ErrorAction SilentlyContinue
    }
}

foreach ($toolbarKey in @('HKCU:\Software\Microsoft\Internet Explorer\Toolbar', 'HKLM:\Software\Microsoft\Internet Explorer\Toolbar')) {
    if (Test-Path $toolbarKey) {
        Remove-ItemProperty -Path $toolbarKey -Name $clsid -ErrorAction SilentlyContinue
    }
}

if (Test-Path 'HKCU:\Software\TaskbarWidget') {
    Remove-Item -Path 'HKCU:\Software\TaskbarWidget' -Recurse -Force
}

if ($RestartExplorer) {
    Stop-Process -Name explorer -Force -ErrorAction SilentlyContinue
}

Write-Host '已退出 TaskbarWidget 并清理旧版任务栏组件注册。' -ForegroundColor Green
