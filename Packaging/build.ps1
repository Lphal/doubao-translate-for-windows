# 构建与打包（对应 Mac 版的 Packaging/build.sh）。
# 用法：.\Packaging\build.ps1 [-Configuration Release] [-FrameworkDependent]
# 默认自包含发布：目标机器无需安装 .NET 运行时。
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$FrameworkDependent
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) {
    $dotnet = 'dotnet'
}

$project = Join-Path $root 'Sources\DoubaoTranslate\DoubaoTranslate.csproj'
$output = Join-Path $root "dist\$Configuration"

if (-not (Test-Path (Join-Path $root 'Sources\DoubaoTranslate\Assets\app.ico'))) {
    & (Join-Path $PSScriptRoot 'make-icon.ps1')
}

$publishArguments = @(
    'publish', $project,
    '-c', $Configuration,
    '-o', $output,
    '--nologo'
)
if (-not $FrameworkDependent) {
    $publishArguments += @('-r', 'win-x64', '--self-contained', 'true')
}

& $dotnet @publishArguments
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish 失败（退出码 $LASTEXITCODE）"
}

Write-Output "已生成：$output\DoubaoTranslate.exe"
