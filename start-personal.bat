@echo off
chcp 65001 >nul
title 个人经验外脑 · 个人版 (http://localhost:5190)
cd /d "%~dp0"

echo ====================================================
echo   正在启动【个人经验外脑 · 个人版】...
echo   本地访问地址: http://localhost:5190
echo   数据存储文件: src\OpsCopilot.Web\App_Data\ops_personal.db
echo   配图存储目录: src\OpsCopilot.Web\App_Data\card_images_personal
echo   (关闭此窗口即可停止服务)
echo ====================================================
echo.

if not exist "%USERPROFILE%\.nuget\packages\dapper" (
    echo [提示] 检测到本地 NuGet 包缓存缺失，正在重新还原依赖...
    dotnet restore src\OpsCopilot.Web\OpsCopilot.Web.csproj --source https://api.nuget.org/v3/index.json
)

start "" powershell -NoProfile -WindowStyle Hidden -Command "Start-Sleep -Seconds 2; Start-Process 'http://localhost:5190'"
if exist "src\OpsCopilot.Web\obj\project.assets.json" (
    dotnet run --no-restore --project src\OpsCopilot.Web\OpsCopilot.Web.csproj -- --urls "http://localhost:5190" --AppMode=Personal
) else (
    dotnet run --project src\OpsCopilot.Web\OpsCopilot.Web.csproj -- --urls "http://localhost:5190" --AppMode=Personal
)
pause
