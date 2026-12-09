using Godot;

namespace QuemMuge.Client;

/// <summary>
/// Ponto de entrada do jogo. Na fase 2 passa a abrir o mapa de teste;
/// o menu principal (alojar / entrar / definições) chega na fase 3.
/// </summary>
public partial class Main : Node
{
    public override void _Ready()
    {
        var label = new Label
        {
            Text = "Quem Muge?  —  em desenvolvimento (fase 2)",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        label.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(label);
    }
}
