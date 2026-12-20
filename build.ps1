<#
.SYNOPSIS
    一键交付：编译 → 测试 → 发布 → 打包 → 产物校验。

.DESCRIPTION
    把这套固定流程收成一个脚本，避免手工敲多条命令时漏掉其中一步
    （尤其是"密钥泄露扫描"这种只有下意识才会想起的检查）。

    两个关键点：

    1. 编译阶段用 -t:Rebuild（全量重建）。WPF 的增量构建会跳过 XAML 标记编译，
       从而**漏报** MC 系列错误：改了 XAML 里引用的类型之后，普通 dotnet build
       会显示成功，实际编译不过。本脚本宁可慢一点也要走全量。

    2. 打包后对发布产物做一次 API Key 形态扫描。此前项目里出现过硬编码密钥入库，
       这一步用于防止它再次发生，属于发布前必查项。

.PARAMETER SkipTests
    跳过单元测试（仅用于快速验证编译）。

.PARAMETER NoPackage
    只发布、不打包（不调用 Inno Setup）。

.EXAMPLE
    .\build.ps1
    .\build.ps1 -SkipTests
    .\build.ps1 -NoPackage
#>
[CmdletBinding()]
param(
    [switch]$SkipTests,
    [switch]$NoPackage
)

$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
Set-Location $root

$project = Join-Path $root 'MathPaperGenerator.csproj'
$testProject = Join-Path $root 'tests\MathPaperGenerator.Tests\MathPaperGenerator.Tests.csproj'
$publishDir = Join-Path $root 'installer\app'
$issFile = Join-Path $root 'installer\setup.iss'
$outputDir = Join-Path $root 'installer_output'

function Write-Step {
    param([string]$Text)
    Write-Host ''
    Write-Host "==== $Text ====" -ForegroundColor Cyan
}

function Fail {
    param([string]$Text)
    Write-Host ''
    Write-Host "失败：$Text" -ForegroundColor Red
    exit 1
}

# ---------------------------------------------------------------- 1. 编译
Write-Step '1/5 编译（全量重建）'

$buildOutput = & dotnet build $project -t:Rebuild --nologo 2>&1
if ($LASTEXITCODE -ne 0) {
    $buildOutput | Select-String -Pattern 'error ' | Select-Object -First 20 | ForEach-Object { $_.ToString().Trim() }
    Fail '编译未通过'
}

# 告警需要去重：WPF 会用临时工程（*_wpftmp.csproj）把同一批源码再编译一遍，
# 因此命令行里报告的行数是重复计数的（同一告警会出现两次）。
$warningLines = $buildOutput |
    Select-String -Pattern 'warning (CS\d+)' |
    ForEach-Object { ($_.ToString() -replace '\s*\[.*$', '').Trim() } |
    Sort-Object -Unique

Write-Host "编译通过，唯一告警数：$($warningLines.Count)"
if ($warningLines.Count -gt 0) {
    Write-Host '（本轮目标为 0；出现告警请先处理，否则新引入的问题会被淹没）' -ForegroundColor Yellow
    $warningLines | Select-Object -First 10 | ForEach-Object { Write-Host "  $_" }
}

# ---------------------------------------------------------------- 2. 测试
if ($SkipTests) {
    Write-Step '2/5 单元测试（已跳过）'
}
else {
    Write-Step '2/5 单元测试'

    $testOutput = & dotnet test $testProject --nologo 2>&1
    if ($LASTEXITCODE -ne 0) {
        $testOutput | Select-String -Pattern 'error CS|失败 |Failed ' | Select-Object -First 20 | ForEach-Object { $_.ToString().Trim() }
        Fail '单元测试未通过'
    }

    $testOutput | Select-String -Pattern '通过|Passed' | Select-Object -Last 2 | ForEach-Object { Write-Host $_.ToString().Trim() }
}

# ---------------------------------------------------------------- 3. 发布
Write-Step '3/5 发布（win-x64 自包含）'

& dotnet publish $project -c Release -r win-x64 --self-contained true -o $publishDir --nologo | Out-Null
if ($LASTEXITCODE -ne 0) { Fail 'dotnet publish 未通过' }

Write-Host "已发布到：$publishDir"

# ---------------------------------------------------------------- 4. 产物校验
Write-Step '4/5 产物校验（API Key 泄露扫描）'

$dll = Join-Path $publishDir 'MathPaperGenerator.dll'
if (-not (Test-Path $dll)) { Fail "找不到发布产物：$dll" }

$bytes = [System.IO.File]::ReadAllBytes($dll)
# 托管程序集的字符串常量多为 UTF-16，UTF-8 兜底，两种编码都扫
$text = [System.Text.Encoding]::Unicode.GetString($bytes) + [System.Text.Encoding]::UTF8.GetString($bytes)

$leaks = [regex]::Matches($text, 'sk-[A-Za-z0-9\-_]{20,}')
if ($leaks.Count -gt 0) {
    Fail "发布产物中检测到 $($leaks.Count) 处形如 API Key 的字符串，已中止打包"
}

Write-Host '密钥扫描通过（未发现形如 sk- 的凭据）' -ForegroundColor Green

# ---------------------------------------------------------------- 5. 打包
if ($NoPackage) {
    Write-Step '5/5 安装包（已跳过）'
    return
}

Write-Step '5/5 打包安装包'

$iscc = 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'
if (-not (Test-Path $iscc)) { Fail "找不到 Inno Setup 编译器：$iscc" }

$isccOutput = & $iscc $issFile 2>&1
if ($LASTEXITCODE -ne 0) {
    $isccOutput | Select-String -Pattern 'Error' | Select-Object -First 20 | ForEach-Object { $_.ToString().Trim() }
    Fail '安装包编译未通过'
}

Write-Host '安装包编译完成'

# ---------------------------------------------------------------- 汇总
Write-Step '完成'

Get-ChildItem $outputDir -File -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 5 Name, @{n = '大小(MB)'; e = { [math]::Round($_.Length / 1MB, 2) } }, LastWriteTime |
    Format-Table -AutoSize
