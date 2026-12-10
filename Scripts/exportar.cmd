@echo off
rem Gera o jogo para Windows em Build\QuemMuge (QuemMuge.exe + pasta de dados .NET)
rem e um ficheiro Build\QuemMuge.zip para enviar aos amigos.
setlocal
set ROOT=%~dp0..
set GODOT=%ROOT%\Tools\Godot\Godot_v4.7.2-stable_mono_win64_console.exe
if exist "%ROOT%\Build\QuemMuge" rmdir /s /q "%ROOT%\Build\QuemMuge"
mkdir "%ROOT%\Build\QuemMuge"
echo A exportar (demora 1 a 2 minutos)...
"%GODOT%" --headless --path "%ROOT%\Source" --export-release "Windows" "%ROOT%\Build\QuemMuge\QuemMuge.exe" > "%ROOT%\Build\exportar.log" 2>&1
if errorlevel 1 goto falhou
findstr /C:"ERROR:" "%ROOT%\Build\exportar.log" >nul && goto falhou
if not exist "%ROOT%\Build\QuemMuge\data_QuemMuge_windows_x86_64" goto falhou
rem Verificacao: o jogo exportado tem de arrancar e fechar sem erros.
"%ROOT%\Build\QuemMuge\QuemMuge.exe" --headless --quit-after 120 -- --qm-sem-fundo
if errorlevel 1 goto falhou
copy /y "%ROOT%\Documentation\ComoJogarComAmigos.md" "%ROOT%\Build\QuemMuge\LEIA-ME.txt" >nul
if exist "%ROOT%\Build\QuemMuge.zip" del "%ROOT%\Build\QuemMuge.zip"
powershell -NoProfile -Command "Compress-Archive -Path '%ROOT%\Build\QuemMuge\*' -DestinationPath '%ROOT%\Build\QuemMuge.zip'"
echo Pronto: %ROOT%\Build\QuemMuge.zip
endlocal
exit /b 0
:falhou
echo ERRO: a exportacao falhou. Ver Build\exportar.log
endlocal
exit /b 1
