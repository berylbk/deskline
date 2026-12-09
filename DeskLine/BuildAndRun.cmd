@echo off
chcp 65001 >nul
cd /d "%~dp0"
echo [DeskLine v0.4.5] 正在恢复依赖...
dotnet restore "DeskLine.csproj"
if errorlevel 1 goto failed
echo [DeskLine v0.4.5] 正在编译...
dotnet build "DeskLine.csproj" --no-restore
if errorlevel 1 goto failed
echo [DeskLine v0.4.5] 编译完成，正在启动...
dotnet run --project "DeskLine.csproj" --no-build
echo DeskLine 已退出。
pause
exit /b 0
:failed
echo.
echo 编译失败：请将上面的 ERROR/错误 信息复制给开发者。
pause
exit /b 1
