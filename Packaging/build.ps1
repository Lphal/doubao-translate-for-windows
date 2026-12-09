# 构建与打包（对应 Mac 版的 Packaging/build.sh）。
# 用法：.\Packaging\build.ps1 [-Configuration Release]
# 使用 Windows 自带的 .NET Framework 4.7.2 或更高版本。
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) {
    $dotnet = 'dotnet'
}

$project = Join-Path $root 'Sources\DoubaoTranslate\DoubaoTranslate.csproj'
$output = Join-Path $root "dist\$Configuration"

if (Test-Path (Join-Path $output 'coreclr.dll')) {
    throw "发布目录包含旧版 .NET 运行时文件：$output。请先移走或清理该目录，再重新构建。"
}

if (-not (Test-Path (Join-Path $root 'Sources\DoubaoTranslate\Assets\app.ico'))) {
    & (Join-Path $PSScriptRoot 'make-icon.ps1')
}

$publishArguments = @(
    'publish', $project,
    '-c', $Configuration,
    '-o', $output,
    '--nologo',
    '-p:PlatformTarget=x64'
)

& $dotnet @publishArguments
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish 失败（退出码 $LASTEXITCODE）"
}

Write-Output "已生成：$output\DoubaoTranslate.exe"
