param(
    [switch]$IncludeAppData,
    [int]$LocalPort = 5191
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$ProjectFile = Join-Path $RepoRoot "src\OpsCopilot.Web\OpsCopilot.Web.csproj"
$OutRoot = Join-Path $PSScriptRoot "package"
$ServiceOut = Join-Path $OutRoot "service"
$IisProxyOut = Join-Path $OutRoot "iis-subsite"

Write-Host "====================================================" -ForegroundColor Cyan
Write-Host "  正在编译 Windows Server 2016 自包含发布包 (win-x64)..." -ForegroundColor Cyan
Write-Host "====================================================" -ForegroundColor Cyan

if (Test-Path $OutRoot) {
    Remove-Item -Path $OutRoot -Recurse -Force
}
New-Item -ItemType Directory -Path $ServiceOut -Force | Out-Null
New-Item -ItemType Directory -Path $IisProxyOut -Force | Out-Null

dotnet publish $ProjectFile -c Release -r win-x64 --self-contained true -o $ServiceOut
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish 编译失败，退出码: $LASTEXITCODE"
}

# 还原默认开发态 project.assets.json，确保打包后本地双击 start-company.bat (--no-restore) 依然直接可用
dotnet restore $ProjectFile | Out-Null

# 移除 dotnet publish 默认生成的 IIS InProcess web.config，防止误将 IIS 直接指向 service 目录锁死进程
$defaultWebConfig = Join-Path $ServiceOut "web.config"
if (Test-Path $defaultWebConfig) {
    Remove-Item $defaultWebConfig -Force
}

# 复制 IIS 子站反向代理 web.config（支持替换端口）
$rawWebConfig = Get-Content (Join-Path $PSScriptRoot "iis-subsite\web.config") -Raw -Encoding UTF8
if ($LocalPort -ne 5191) {
    $rawWebConfig = $rawWebConfig.Replace("127.0.0.1:5191", "127.0.0.1:$LocalPort")
}
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText((Join-Path $IisProxyOut "web.config"), $rawWebConfig, $utf8NoBom)

# 复制服务器服务安装/卸载脚本与部署说明（保持 UTF-8 BOM 兼容 Windows Server 2016 PowerShell 5.1）
$utf8Bom = New-Object System.Text.UTF8Encoding($true)
foreach ($scriptName in @("install-win-service.ps1", "uninstall-win-service.ps1")) {
    $content = Get-Content (Join-Path $PSScriptRoot $scriptName) -Raw -Encoding UTF8
    [System.IO.File]::WriteAllText((Join-Path $OutRoot $scriptName), $content, $utf8Bom)
}
Copy-Item (Join-Path $PSScriptRoot "DEPLOY-WINDOWS-IIS.md") (Join-Path $OutRoot "DEPLOY-WINDOWS-IIS.md") -Force

# 可选拷贝本地公司版知识库数据
if ($IncludeAppData) {
    $srcData = Join-Path $RepoRoot "src\OpsCopilot.Web\App_Data"
    $dstData = Join-Path $ServiceOut "App_Data"
    New-Item -ItemType Directory -Path $dstData -Force | Out-Null

    $dbFile = Join-Path $srcData "ops_kb.db"
    $walFile = Join-Path $srcData "ops_kb.db-wal"
    if (Test-Path $walFile) {
        Write-Warning "检测到 ops_kb.db-wal 存在（本地服务可能正在运行），建议先关闭本地运行窗口再带 -IncludeAppData 打包，或在网页端使用【备份 JSON】迁移知识库。"
    }
    if (Test-Path $dbFile) {
        Copy-Item $dbFile (Join-Path $dstData "ops_kb.db") -Force
    }
    $imgDir = Join-Path $srcData "card_images"
    if (Test-Path $imgDir) {
        Copy-Item $imgDir (Join-Path $dstData "card_images") -Recurse -Force
    }
    Write-Host "已附带复制本地知识库与配图到 package\service\App_Data" -ForegroundColor Yellow
}

Write-Host ""
Write-Host "打包完成！输出目录: $OutRoot" -ForegroundColor Green
Write-Host "  1. package\service               -> 后台常驻 Windows 服务程序"
Write-Host "  2. package\iis-subsite           -> IIS 子站/虚拟目录指向的反向代理配置"
Write-Host "  3. package\install-win-service.ps1 -> 在服务器上以管理员运行一键注册/更新服务"
