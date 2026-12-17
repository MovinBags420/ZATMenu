@echo off
setlocal

set "GAME_DIR=%~1"

if not defined GAME_DIR if exist "C:\Steam\steamapps\common\Zombie Apocalypse Together\BepInEx\core\BepInEx.Unity.IL2CPP.dll" set "GAME_DIR=C:\Steam\steamapps\common\Zombie Apocalypse Together"
if not defined GAME_DIR if exist "%ProgramFiles(x86)%\Steam\steamapps\common\Zombie Apocalypse Together\BepInEx\core\BepInEx.Unity.IL2CPP.dll" set "GAME_DIR=%ProgramFiles(x86)%\Steam\steamapps\common\Zombie Apocalypse Together"
if not defined GAME_DIR if exist "%ProgramFiles%\Steam\steamapps\common\Zombie Apocalypse Together\BepInEx\core\BepInEx.Unity.IL2CPP.dll" set "GAME_DIR=%ProgramFiles%\Steam\steamapps\common\Zombie Apocalypse Together"

if not defined GAME_DIR set /p "GAME_DIR=Enter the full Zombie Apocalypse Together folder path: "
set "GAME_DIR=%GAME_DIR:"=%"

if not exist "%GAME_DIR%\BepInEx\core\BepInEx.Unity.IL2CPP.dll" (
    echo BepInEx IL2CPP was not found in "%GAME_DIR%".
    echo Install the official BepInEx IL2CPP build and launch the game once, then run this installer again.
    exit /b 1
)

if not exist "%~dp0ZATMenuClient.dll" (
    echo ZATMenuClient.dll is missing beside this installer.
    exit /b 1
)

set "PLUGIN_DIR=%GAME_DIR%\BepInEx\plugins\ZATMenuClient"
if not exist "%PLUGIN_DIR%" mkdir "%PLUGIN_DIR%"
if errorlevel 1 (
    echo Could not create "%PLUGIN_DIR%".
    exit /b 1
)

copy /Y "%~dp0ZATMenuClient.dll" "%PLUGIN_DIR%\ZATMenuClient.dll" >nul
if errorlevel 1 (
    echo Could not copy the client plugin.
    exit /b 1
)

echo ZAT Menu Client installed. Restart the game to load it.
exit /b 0
