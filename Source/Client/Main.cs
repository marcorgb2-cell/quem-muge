using System.Linq;
using Godot;
using QuemMuge.Server;

namespace QuemMuge.Client;

/// <summary>
/// Ponto de entrada. Normalmente abre o jogo (menu → lobby → partida).
/// Com <c>--qm-servidor</c> corre só o servidor, sem janela nem interface
/// (ex.: <c>Godot --headless --path Source -- --qm-servidor</c>), útil para testes ou um PC sempre ligado.
/// </summary>
public partial class Main : Node
{
    public override void _Ready()
    {
        var args = OS.GetCmdlineUserArgs();
        if (args.Contains("--qm-servidor"))
        {
            var server = new GameServer { Name = "Servidor", ServerName = "Servidor dedicado" };
            AddChild(server);
            string err = server.Start();
            if (err != null) { GD.PrintErr(err); GetTree().Quit(1); }
            return;
        }
        WindowPlacement.Apply(GetWindow());
        AddChild(new App { Name = "App" });
    }
}
