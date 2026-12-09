@echo off
rem Abre o jogo (menu: alojar / entrar / modo de teste).
rem Uso: jogar.cmd [secundario]  - 'secundario' abre a janela no 2.o monitor.
set ROOT=%~dp0..
set GODOT=%ROOT%\Tools\Godot\Godot_v4.7.2-stable_mono_win64.exe
set DOTNET=dotnet
if exist "%ProgramFiles%\dotnet\dotnet.exe" set DOTNET=%ProgramFiles%\dotnet\dotnet.exe
"%DOTNET%" build "%ROOT%\Source\QuemMuge.csproj" -nologo -v q || exit /b 1
if /i "%~1"=="secundario" (
  start "" "%GODOT%" --screen 0 --path "%ROOT%\Source" -- --qm-monitor=secundario
) else (
  start "" "%GODOT%" --path "%ROOT%\Source"
)
