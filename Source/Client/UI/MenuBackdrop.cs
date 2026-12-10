using System;
using Godot;
using QuemMuge.Client.Actors;
using QuemMuge.Client.World;
using QuemMuge.Shared;

namespace QuemMuge.Client.UI;

/// <summary>
/// Fundo animado dos menus: o próprio mapa do jogo com alguns animais a pastar e uma câmara
/// a dar a volta devagar, ligeiramente escurecido para o texto se ler bem.
/// </summary>
public partial class MenuBackdrop : SubViewportContainer
{
    private const int Seed = 7731;
    private Camera3D _cam;
    private float _angle;
    private Vector3 _center;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        Stretch = true;
        StretchShrink = 2; // metade da resolução: é só um fundo
        MouseFilter = MouseFilterEnum.Ignore;
        var vp = new SubViewport { OwnWorld3D = true, Msaa3D = Viewport.Msaa.Disabled };
        AddChild(vp);
        var map = new WorldMap(Seed);
        vp.AddChild(MapBuilder.Build(map));
        _center = new Vector3(0, map.HeightAt(0, 0), 0);
        var rng = new Random(Seed);
        int i = 0;
        foreach (var s in SpeciesCatalog.All)
        {
            // Um pequeno grupo de cada espécie à volta do centro.
            float a = i++ * MathF.Tau / SpeciesCatalog.All.Count;
            for (int k = 0; k < 2; k++)
            {
                var p = new Vector2(MathF.Cos(a), MathF.Sin(a)) * (9 + (float)rng.NextDouble() * 10) + new Vector2((float)rng.NextDouble() * 3, (float)rng.NextDouble() * 3);
                p = map.ResolveCollisions(p, s.Radius);
                var v = AnimalVisual.Create(s, k);
                vp.AddChild(v);
                v.Position = new Vector3(p.X, map.HeightAt(p), p.Y);
                v.Rotation = new Vector3(0, (float)rng.NextDouble() * MathF.Tau, 0);
                v.Play(rng.Next(3) == 0 ? AnimalAnim.Eating : AnimalAnim.Idle);
            }
        }
        _cam = new Camera3D { Fov = 55, Current = true, Far = 300 };
        vp.AddChild(_cam);
        var dim = new ColorRect { Color = new Color(0.02f, 0.05f, 0.03f, 0.45f), MouseFilter = MouseFilterEnum.Ignore };
        dim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(dim);
        Place();
    }

    public override void _Process(double delta)
    {
        _angle += (float)delta * 0.03f;
        Place();
    }

    private void Place()
    {
        if (_cam == null) return;
        var pos = _center + new Vector3(MathF.Cos(_angle) * 34, 9, MathF.Sin(_angle) * 34);
        _cam.Position = pos;
        _cam.LookAt(_center + Vector3.Up * 1.5f, Vector3.Up);
    }
}
