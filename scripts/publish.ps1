$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$release = Join-Path $root 'release'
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

New-Item -ItemType Directory -Force -Path $release | Out-Null
Copy-Item -LiteralPath $appExe -Destination (Join-Path $release 'TaskbarWidget.exe') -Force

Write-Host ''
Write-Host '发布完成：' -ForegroundColor Green
Write-Host "  $release\TaskbarWidget.exe"
Write-Host ''
Write-Host '界面资源与 WebView2 Loader 已打包进主程序，运行时自动释放。'
