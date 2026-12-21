@echo off
chcp 65001 >nul
title 公司智能运维客服 · 公司版 (http://localhost:5191)
cd /d "%~dp0"

echo ====================================================
echo   正在启动【公司智能运维客服 · 公司版】...
echo   本地访问地址: http://localhost:5191
echo   数据存储文件: src\OpsCopilot.Web\App_Data\ops_kb.db
echo   配图存储目录: src\OpsCopilot.Web\App_Data\card_images
echo   (关闭此窗口即可停止服务)
echo ====================================================
echo.

start "" powershell -NoProfile -WindowStyle Hidden -Command "Start-Sleep -Seconds 2; Start-Process 'http://localhost:5191'"
if exist "src\OpsCopilot.Web\obj\project.assets.json" (
    dotnet run --no-restore --project src\OpsCopilot.Web\OpsCopilot.Web.csproj -- --urls "http://localhost:5191" --AppMode=Company
) else (
    dotnet run --project src\OpsCopilot.Web\OpsCopilot.Web.csproj -- --urls "http://localhost:5191" --AppMode=Company
)
pause
