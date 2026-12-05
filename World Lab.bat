@echo off
rem World Lab: Twin Realms straight into the overworld with the dev menu docked; tune the world live (docs/DEVMENU.md).
rem Your last hero is used but never saved. Builds the C# first.
cd /d "%~dp0"
set "GODOT="
if exist ".devloop\godot_path.txt" set /p GODOT=<".devloop\godot_path.txt"
if not defined GODOT (
  echo Put the path of your Godot .NET exe in .devloop\godot_path.txt
  pause
  exit /b 1
)
set "GODOT=%GODOT:_console.exe=.exe%"
dotnet build -v q -nologo
if errorlevel 1 (
  echo The C# build failed ^(see above; a running game can lock it^). Starting with the last good build.
  timeout /t 4 >nul
)
start "" "%GODOT%" --path . -- --worldlab
