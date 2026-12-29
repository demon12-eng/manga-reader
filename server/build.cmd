@echo off
rem Rebuilds the app after a change to the code. Close Manga Reader first.
cd /d "%~dp0"
dotnet publish -c Release -o "..\app"
pause
