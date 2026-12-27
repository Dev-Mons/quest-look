@echo off
setlocal
chcp 65001 >nul
cd /d "%~dp0"

echo [Quest Look] Release 빌드 중...
dotnet build "Live\QuestLook.Live.csproj" -c Release --nologo
if errorlevel 1 (
    echo.
    echo 빌드에 실패했습니다.
    pause
    exit /b 1
)

set "APP_DIR=%~dp0Live\bin\Release\net10.0-windows"
set "APP_EXE=%APP_DIR%\QuestLook.Live.exe"
if not exist "%APP_EXE%" (
    echo 실행 파일을 찾을 수 없습니다: "%APP_EXE%"
    pause
    exit /b 1
)

echo [Quest Look] 실행 중...
start "" /d "%APP_DIR%" "%APP_EXE%"
endlocal
