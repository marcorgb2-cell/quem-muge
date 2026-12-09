using System;
using System.Linq;
using Godot;

namespace QuemMuge.Client;

/// <summary>
/// Põe a janela noutro monitor quando pedido (testes no 2.º monitor):
/// argumento <c>--qm-monitor=secundario</c> ou variável de ambiente QUEMMUGE_MONITOR=secundario.
/// </summary>
public static class WindowPlacement
{
    public static void Apply(Window window)
    {
        string wanted = OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--qm-monitor="))?["--qm-monitor=".Length..]
                        ?? System.Environment.GetEnvironmentVariable("QUEMMUGE_MONITOR");
        if (!string.Equals(wanted, "secundario", StringComparison.OrdinalIgnoreCase)) return;
        if (DisplayServer.GetName() == "headless") return;
        int primary = DisplayServer.GetPrimaryScreen();
        for (int s = 0; s < DisplayServer.GetScreenCount(); s++)
        {
            if (s == primary) continue;
            window.CurrentScreen = s;
            var rect = DisplayServer.ScreenGetUsableRect(s);
            window.Position = rect.Position + (rect.Size - window.Size) / 2;
            return;
        }
    }
}
