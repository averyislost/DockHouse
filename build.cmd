@echo off
setlocal
title Build DockHouse
cd /d "%~dp0"

echo.
echo  ==========================================
echo    DockHouse - build and start
echo  ==========================================
echo.

rem --- 1. Is the .NET SDK installed? -------------------------------------------
where dotnet >nul 2>nul
if errorlevel 1 goto :nosdk
dotnet --list-sdks 2>nul | findstr /r "^[1-9][0-9]\." >nul
if errorlevel 1 goto :nosdk

rem --- 2. DockHouse must be closed so its files can be replaced -------------
tasklist /fi "imagename eq DockHouse.exe" 2>nul | find /i "DockHouse.exe" >nul
if not errorlevel 1 (
    echo  DockHouse is running. Please close it, then press any key to continue.
    pause >nul
)
rem The app was called Wheelhouse before. Both use the same library, so they mustn't run together.
tasklist /fi "imagename eq Wheelhouse.exe" 2>nul | find /i "Wheelhouse.exe" >nul
if not errorlevel 1 (
    echo  Wheelhouse, the old version of DockHouse, is running. Please close it, then press any key to continue.
    pause >nul
)

rem --- 3. Build ---------------------------------------------------------------
echo  Building... The first build downloads a few packages and takes a minute or two.
echo.
dotnet publish "src\DockHouse.App\DockHouse.App.csproj" -c Release -r win-x64 --self-contained false -o "%~dp0DockHouse" > "%~dp0build-log.txt" 2>&1
if errorlevel 1 goto :failed

rem --- 4. ffmpeg (converts FLAC and other songs for the iPod) ----------------
rem DockHouse looks for ffmpeg.exe right next to DockHouse.exe. Its licence and notes go with it (GPL).
if exist "%~dp0tools\ffmpeg\ffmpeg.exe" (
    copy /y "%~dp0tools\ffmpeg\ffmpeg.exe" "%~dp0DockHouse\ffmpeg.exe" >nul 2>nul
    if errorlevel 1 (
        echo  ffmpeg couldn't be copied next to DockHouse - maybe DockHouse is still running.
        echo  Close it and double-click build.cmd again. FLAC and other songs that need converting won't sync until then.
    ) else (
        if exist "%~dp0tools\ffmpeg\LICENSE" copy /y "%~dp0tools\ffmpeg\LICENSE" "%~dp0DockHouse\ffmpeg-LICENSE.txt" >nul
        if exist "%~dp0tools\ffmpeg\README.txt" copy /y "%~dp0tools\ffmpeg\README.txt" "%~dp0DockHouse\ffmpeg-README.txt" >nul
        echo  Copied ffmpeg next to DockHouse.
    )
) else (
    echo  ffmpeg.exe not found in tools\ffmpeg - FLAC and other songs that need converting won't sync until it's there.
)
echo.

rem --- 5. Desktop shortcut (only the first time) ------------------------------
if not exist "%USERPROFILE%\Desktop\DockHouse.lnk" (
    powershell -NoProfile -ExecutionPolicy Bypass -Command "$s=(New-Object -ComObject WScript.Shell).CreateShortcut([Environment]::GetFolderPath('Desktop')+'\DockHouse.lnk'); $s.TargetPath='%~dp0DockHouse\DockHouse.exe'; $s.WorkingDirectory='%~dp0DockHouse'; $s.Save()" >nul 2>nul
    echo  Added a DockHouse shortcut to your desktop.
)

echo  Done! Starting DockHouse...
start "" "%~dp0DockHouse\DockHouse.exe"
timeout /t 3 >nul
exit /b 0

:nosdk
echo  The .NET 10 SDK isn't installed yet. It's free from Microsoft.
echo.
echo  1. On the page that opens, under ".NET 10.0", find "SDK" and download
echo     the Windows x64 installer.
echo  2. Run the installer (just click through).
echo  3. Double-click build.cmd again.
echo.
start "" "https://dotnet.microsoft.com/download/dotnet/10.0"
pause
exit /b 1

:failed
echo  The build didn't finish. The details are in build-log.txt (opening it now).
echo  Send that file, or copy the lines that say "error", to Claude and it will fix them.
echo.
start "" notepad "%~dp0build-log.txt"
pause
exit /b 1
