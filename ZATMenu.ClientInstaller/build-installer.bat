@echo off
setlocal
cd /d "%~dp0.."

dotnet build ".\ZATMenu.Client\ZATMenu.Client.csproj" -c Release -p:SkipGameDeploy=true
if errorlevel 1 exit /b 1

dotnet publish ".\ZATMenu.ClientInstaller\ZATMenuClientInstaller.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
if errorlevel 1 exit /b 1

echo Installer created in ZATMenu.ClientInstaller\bin\Release\net8.0\win-x64\publish
