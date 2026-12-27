@echo off
setlocal
cd /d "%~dp0"

where dotnet >nul 2>nul || (echo The .NET 10 SDK is required: https://dotnet.microsoft.com/download & pause & exit /b 1)

echo Collecting yt-dlp, FFmpeg and Deno...
powershell -NoProfile -ExecutionPolicy Bypass -File get-tools.ps1 || goto :error

echo Publishing the app...
dotnet publish SpotifyYouTubeResolver.Wpf.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o dist || goto :error
echo.
echo Created dist\MusicResolver.exe

where iscc >nul 2>nul && (iscc installer.iss || goto :error)
pause
exit /b 0

:error
echo.
echo Build failed. The messages above say why.
pause
exit /b 1
