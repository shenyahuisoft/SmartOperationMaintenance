param(
    [string]$ServiceName = "OpsCopilot",
    [string]$BindHost = "127.0.0.1",
    [int]$Port = 5191,
    [string]$AppMode = "Company"
)

$ErrorActionPreference = "Stop"

# 校验管理员权限
$currentPrincipal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $currentPrincipal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Error "请右键以【管理员身份】运行此 PowerShell 脚本！"
    exit 1
}

$ServiceDir = Join-Path $PSScriptRoot "service"
$ExePath = Join-Path $ServiceDir "OpsCopilot.Web.exe"

if (-not (Test-Path $ExePath)) {
    Write-Error "未找到程序文件: $ExePath ，请确认当前脚本位于打包输出的 package 根目录下。"
    exit 1
}

$ListenUrl = "http://${BindHost}:${Port}"
$BinPathWithArgs = "`"$ExePath`" --urls `"$ListenUrl`" --AppMode=$AppMode"

$existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($null -ne $existing) {
    Write-Host "检测到已存在服务 [$ServiceName]，正在平滑停止并更新配置..." -ForegroundColor Yellow
    if ($existing.Status -ne 'Stopped') {
        Stop-Service -Name $ServiceName -Force
        Start-Sleep -Seconds 2
    }
    sc.exe config $ServiceName binPath= $BinPathWithArgs start= auto | Out-Null
} else {
    Write-Host "正在创建 Windows 常驻服务 [$ServiceName]..." -ForegroundColor Cyan
    sc.exe create $ServiceName binPath= $BinPathWithArgs start= auto DisplayName= "OpsCopilot 智能运维客服 (企微长连接)" | Out-Null
}

sc.exe description $ServiceName "智能运维客服系统 Web 服务与企业微信智能机器人 WebSocket 长连接后台常驻服务" | Out-Null
# 配置异常崩溃后 5 秒自动拉起保活，确保企业微信长连接 7x24 小时在线
sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/5000/restart/5000 | Out-Null

Write-Host "正在启动服务 [$ServiceName] (监听 $ListenUrl)..." -ForegroundColor Cyan
Start-Service -Name $ServiceName
Start-Sleep -Seconds 3

$svc = Get-Service -Name $ServiceName
Write-Host "服务当前状态: $($svc.Status)" -ForegroundColor Green

try {
    $healthUrl = "http://127.0.0.1:${Port}/api/aibot/status"
    $botStatus = Invoke-RestMethod -Uri $healthUrl -TimeoutSec 5
    Write-Host "本机接口健康检查通过 ($healthUrl)" -ForegroundColor Green
    Write-Host "企微长连接状态: $($botStatus.stateText) (BotId: $($botStatus.botId))" -ForegroundColor Cyan
} catch {
    Write-Warning "服务已启动，但暂时未能读取状态接口（可能仍在初始化中）: $($_.Exception.Message)"
}
