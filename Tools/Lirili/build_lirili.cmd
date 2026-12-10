@echo off
rem Gera Source\Assets\Animals\Lirili a partir de "Lirili Larila.3mf" (MakerWorld 1373543, CC0).
rem 1) converte o 3MF (Mesh3mf.cs) para malha.bin; 2) o Godot simplifica, alinha, pinta e cria o esqueleto.
setlocal
set HERE=%~dp0
set ROOT=%HERE%..\..
set GODOT=%ROOT%\Tools\Godot\Godot_v4.7.2-stable_mono_win64_console.exe
if not exist "%HERE%3mf" powershell -NoProfile -Command "Copy-Item '%HERE%Lirili Larila.3mf' '%HERE%m.zip'; Expand-Archive '%HERE%m.zip' '%HERE%3mf' -Force; Remove-Item '%HERE%m.zip'"
powershell -NoProfile -Command "Add-Type -Path '%HERE%Mesh3mf.cs' -ReferencedAssemblies System.Xml; [Mesh3mf]::Convert('%HERE%3mf\3D\Objects\object_1.model','2.74838048 1.33440444 0.375728405 -1.17469668 2.68473163 -0.942181573 -0.736135012 0.697841811 2.90629048 128 128 60.0275913',0.02,'%HERE%malha.bin')"
if errorlevel 1 exit /b 1
"%GODOT%" --headless --path "%ROOT%\Source" --script "%HERE%build_lirili.gd" -- "%HERE%malha.bin" "res://Assets/Animals/Lirili"
endlocal
