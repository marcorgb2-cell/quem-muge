using Godot;
using QuemMuge.Client.Game;

namespace QuemMuge.Client;

/// <summary>
/// Ponto de entrada do jogo. Na fase 2 abre o modo de teste (mapa + servidor local);
/// o menu principal (alojar / entrar / definições) chega na fase 3.
/// </summary>
public partial class Main : Node
{
    public override void _Ready()
    {
        WindowPlacement.Apply(GetWindow());
        AddChild(new SandboxGame { Name = "Teste" });
    }
}
