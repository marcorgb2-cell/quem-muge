@echo off
setlocal
chcp 65001 >nul
set ROOT=%~dp0..
set GODOT=%ROOT%\Tools\Godot\Godot_v4.7.2-stable_mono_win64_console.exe
set DOTNET=dotnet
if exist "%ProgramFiles%\dotnet\dotnet.exe" set DOTNET=%ProgramFiles%\dotnet\dotnet.exe
rem Compila e executa todos os testes automáticos (sem janela).
rem Uso: test.cmd [filtro1,filtro2]
"%DOTNET%" build "%ROOT%\Source\QuemMuge.csproj" -nologo -v q || exit /b 1
"%GODOT%" --headless --path "%ROOT%\Source" --import >nul 2>&1
if "%~1"=="" (
  "%GODOT%" --headless --path "%ROOT%\Source" res://Tests/TestRunner.tscn
) else (
  "%GODOT%" --headless --path "%ROOT%\Source" res://Tests/TestRunner.tscn -- --filtro=%~1
)
exit /b %ERRORLEVEL%
