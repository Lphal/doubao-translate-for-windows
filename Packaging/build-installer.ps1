# 打包 Windows 安装包（NSIS，输出 exe）。对应 Mac 版的 Packaging/create-dmg.sh。
# 用法：.\Packaging\build-installer.ps1 [-Configuration Release] [-SkipPublish]
#
# 依赖：
#   - .NET 10 SDK（用于 dotnet publish）
#   - NSIS 3（makensis）。默认查找以下位置，也可以用 -NsisDir 指定：
#       %LOCALAPPDATA%\Programs\nsis-3.11\makensis.exe
#       C:\Program Files (x86)\NSIS\makensis.exe
#       PATH 中的 makensis
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$SkipPublish,
    [string]$NsisDir
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$distDir = Join-Path $root "dist\$Configuration"

function Find-Makensis {
    if ($NsisDir) {
        $candidate = Join-Path $NsisDir 'makensis.exe'
        if (Test-Path $candidate) { return (Resolve-Path $candidate).Path }
    }
    $candidates = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\nsis-3.11\makensis.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'NSIS\makensis.exe'),
        (Join-Path $env:ProgramFiles 'NSIS\makensis.exe')
    )
    foreach ($candidate in $candidates) {
        if ($candidate -and (Test-Path $candidate)) { return $candidate }
    }
    $fromPath = Get-Command makensis.exe -ErrorAction SilentlyContinue
    if ($fromPath) { return $fromPath.Source }
    return $null
}

$makensis = Find-Makensis
if (-not $makensis) {
    throw @"
找不到 makensis.exe。请任选一种方式准备 NSIS 3：
  1. 下载 NSIS 便携版解压到 %LOCALAPPDATA%\Programs\nsis-3.11
     （https://nsis.sourceforge.io/Download）
  2. 安装 NSIS 后重新运行本脚本，或用 -NsisDir 指定安装目录
"@
}

# 1. 发布 .NET Framework 程序
if (-not $SkipPublish) {
    & (Join-Path $PSScriptRoot 'build.ps1') -Configuration $Configuration
}

if (-not (Test-Path (Join-Path $distDir 'DoubaoTranslate.exe'))) {
    throw "发布目录不存在或缺少 DoubaoTranslate.exe：$distDir"
}
if (Test-Path (Join-Path $distDir 'coreclr.dll')) {
    throw "发布目录包含旧版 .NET 运行时文件：$distDir。请先移走或清理该目录，再重新构建。"
}

# 安装包版本取自实际发布文件，避免 SkipPublish 使用错误的版本号。
$application = Get-Item (Join-Path $distDir 'DoubaoTranslate.exe')
$version = $application.VersionInfo.ProductVersion
$fileVersion = $application.VersionInfo.FileVersion
if ($version -notmatch '^\d+\.\d+\.\d+$' -or $fileVersion -notmatch '^\d+\.\d+\.\d+\.\d+$') {
    throw "发布文件的版本号无效：ProductVersion=$version，FileVersion=$fileVersion"
}
$setupPath = Join-Path $root "dist\DoubaoTranslate-Setup-$version-x64.exe"

# 2. 许可声明（安装向导的许可页需要）
if (-not (Test-Path (Join-Path $PSScriptRoot 'license.rtf'))) {
    & (Join-Path $PSScriptRoot 'make-license.ps1')
}

# 3. 编译安装包
Push-Location $PSScriptRoot
try {
    & $makensis /V2 "/DPRODUCT_VERSION=$version" "/DPRODUCT_FILE_VERSION=$fileVersion" "/DSOURCE_DIR=$distDir" installer.nsi
    if ($LASTEXITCODE -ne 0) {
        throw "makensis 失败（退出码 $LASTEXITCODE）"
    }
}
finally {
    Pop-Location
}

if (-not (Test-Path $setupPath)) {
    throw "未生成安装包：$setupPath"
}
$size = [math]::Round((Get-Item $setupPath).Length / 1MB, 1)
Write-Output "已生成安装包：$setupPath（$size MB）"
