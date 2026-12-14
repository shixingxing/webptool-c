# 生成可运行的发布包到 release/（发布产物不入库，见 .gitignore）
#
# 用法：
#   pwsh -File publish.ps1                  # 默认：win-x64，框架依赖单文件
#   pwsh -File publish.ps1 -SelfContained   # 自包含（不依赖已安装的 .NET 运行时，体积大）
#
# 依赖：.NET 10 SDK

param(
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64',
    [switch]$SelfContained
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$project = Join-Path $root 'webptool\webptool.csproj'
$tools = Join-Path $root 'tools'
$out = Join-Path $root 'release'

if (-not (Test-Path $project)) { throw "找不到项目文件：$project" }
if (-not (Test-Path $tools)) { throw "找不到工具目录：$tools" }

# tools/ 全部是 x64 PE，传其它 RID 会打出静默坏包，提前拦住
if ($Runtime -ne 'win-x64') { throw "tools/ 只有 x64 二进制，不支持 Runtime=$Runtime" }

if (Test-Path $out) { Remove-Item $out -Recurse -Force }

# 兼容 Windows PowerShell 5.1：不用三元运算符
$selfContainedFlag = 'false'
if ($SelfContained) { $selfContainedFlag = 'true' }

$publishArgs = @(
    $project,
    '-c', $Configuration,
    '-r', $Runtime,
    '--self-contained', $selfContainedFlag,
    '-p:PublishSingleFile=true',
    '-p:DebugType=None',
    '-o', $out
)

Write-Host "dotnet publish $($publishArgs -join ' ')" -ForegroundColor Cyan
& dotnet publish @publishArgs

if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败（退出码 $LASTEXITCODE）" }

# 双保险：csproj 已经把 tools\*.exe / *.dll 设为随发布复制，这里再确认一次。
# 必须带上 *.dll —— vwebp.exe 依赖 freeglut.dll，缺了它预览功能会静默失效。
Copy-Item (Join-Path $tools '*.exe'), (Join-Path $tools '*.dll') $out -Force

Write-Host ''
Write-Host "发布完成：$out" -ForegroundColor Green
Get-ChildItem $out | Sort-Object Name | Select-Object Name, Length | Format-Table
