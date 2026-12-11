using Godot;

namespace QuemMuge.Client;

/// <summary>
/// Teclas do jogo, criadas em código (assim não dependem do editor). As teclas configuráveis
/// pelo jogador (Pressionar para falar = V por omissão) vêm das definições pessoais.
/// </summary>
public static class InputSetup
{
    public const string Forward = "mover_frente";
    public const string Back = "mover_tras";
    public const string Left = "mover_esquerda";
    public const string Right = "mover_direita";
    public const string Run = "correr";
    /// <summary>Pressionar para falar (tecla configurável; V por omissão).</summary>
    public const string Talk = "falar";
    /// <summary>Animal: deixar um coco (C).</summary>
    public const string Poop = "coco";
    /// <summary>Animal: fazer/cancelar a mini-missão (E).</summary>
    public const string Interact = "interagir";
    /// <summary>Animal: mostrar as missões enquanto a tecla está premida (Tab).</summary>
    public const string Missions = "missoes";
    /// <summary>Caçador: pôr o cão de guarda (G).</summary>
    public const string Dog = "cao";
    /// <summary>Animal: rasteira ao Caçador (F).</summary>
    public const string Trip = "rasteira";

    public static void Ensure()
    {
        Key(Forward, Godot.Key.W, Godot.Key.Up);
        Key(Back, Godot.Key.S, Godot.Key.Down);
        Key(Left, Godot.Key.A, Godot.Key.Left);
        Key(Right, Godot.Key.D, Godot.Key.Right);
        Key(Run, Godot.Key.Shift);
        Key(Talk, Godot.Key.V);
        Key(Poop, Godot.Key.C);
        Key(Interact, Godot.Key.E);
        Key(Missions, Godot.Key.Tab);
        Key(Dog, Godot.Key.G);
        Key(Trip, Godot.Key.F);
    }

    /// <summary>Teclas que já fazem outra coisa no jogo (não podem ser a tecla de falar).</summary>
    public static readonly Key[] Reserved =
    {
        Godot.Key.W, Godot.Key.A, Godot.Key.S, Godot.Key.D, Godot.Key.Up, Godot.Key.Down, Godot.Key.Left, Godot.Key.Right,
        Godot.Key.Shift, Godot.Key.C, Godot.Key.E, Godot.Key.Tab, Godot.Key.G, Godot.Key.F, Godot.Key.Escape, Godot.Key.F1,
    };

    /// <summary>Tecla de falar válida (as reservadas voltam a V).</summary>
    public static Key SafeTalkKey(Key key) => System.Array.IndexOf(Reserved, key) >= 0 || key == Godot.Key.None ? Godot.Key.V : key;

    /// <summary>Muda a tecla de falar (definições pessoais).</summary>
    public static Key CurrentTalkKey { get; private set; } = Godot.Key.V;

    public static void SetTalkKey(Key key)
    {
        key = SafeTalkKey(key);
        CurrentTalkKey = key;
        if (!InputMap.HasAction(Talk)) InputMap.AddAction(Talk);
        InputMap.ActionEraseEvents(Talk);
        InputMap.ActionAddEvent(Talk, new InputEventKey { PhysicalKeycode = key });
    }

    public static string KeyName(Key key) => OS.GetKeycodeString(key);

    private static void Key(string action, params Key[] keys)
    {
        if (InputMap.HasAction(action)) return;
        InputMap.AddAction(action);
        foreach (var k in keys) InputMap.ActionAddEvent(action, new InputEventKey { PhysicalKeycode = k });
    }

    /// <summary>Movimento pedido pelo teclado: X = direita, Y = frente.</summary>
    public static Vector2 MoveVector()
    {
        var v = new Vector2(
            Input.GetActionStrength(Right) - Input.GetActionStrength(Left),
            Input.GetActionStrength(Forward) - Input.GetActionStrength(Back));
        return v.LengthSquared() > 1f ? v.Normalized() : v;
    }
}
