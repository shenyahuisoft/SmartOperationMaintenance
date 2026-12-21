param(
    [string]$ServiceName = "OpsCopilot"
)

$ErrorActionPreference = "Stop"

$currentPrincipal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $currentPrincipal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Error "请右键以【管理员身份】运行此 PowerShell 脚本！"
    exit 1
}

$existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($null -eq $existing) {
    Write-Host "服务 [$ServiceName] 不存在，无需卸载。" -ForegroundColor Yellow
    exit 0
}

if ($existing.Status -ne 'Stopped') {
    Write-Host "正在停止服务 [$ServiceName]..." -ForegroundColor Yellow
    Stop-Service -Name $ServiceName -Force
    Start-Sleep -Seconds 2
}

sc.exe delete $ServiceName | Out-Null
Write-Host "已卸载 Windows 服务 [$ServiceName]（service\App_Data 数据文件已完整保留）。" -ForegroundColor Green
