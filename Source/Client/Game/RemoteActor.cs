using System.Collections.Generic;
using Godot;
using QuemMuge.Client.Actors;
using QuemMuge.Shared;

namespace QuemMuge.Client.Game;

/// <summary>
/// Outro jogador visto neste PC. As posições chegam ~20 vezes por segundo; o ator é
/// desenhado ligeiramente no passado (<see cref="InterpolationDelay"/>) a interpolar entre
/// dois estados recebidos, para o movimento ficar suave mesmo com pacotes irregulares.
/// </summary>
public partial class RemoteActor : Node3D
{
    public const float InterpolationDelay = 0.1f;

    public int PlayerId { get; private set; }
    public Role Role { get; private set; }
    public SpeciesInfo Species { get; private set; }
    public int Variant { get; private set; }
    public float RunSpeed { get; set; } = 5f;
    /// <summary>Altura aproximada (para a câmara de espectador).</summary>
    public float Height => Role == Role.Hunter ? 1.85f : Species?.Height ?? 1f;
    public MoverState Latest => _buffer.Count > 0 ? _buffer[^1].state : default;

    private readonly List<(float time, MoverState state)> _buffer = new();
    private AnimalVisual _animal;
    private HunterVisual _hunter;
    private Node3D _highlight;
    public bool Highlighted => _highlight?.Visible == true;

    /// <summary>
    /// Destaque de quem falhou um desafio de som (só o Caçador o recebe): um feixe de luz e um
    /// marcador por cima do animal, visíveis através das árvores.
    /// </summary>
    public void SetHighlighted(bool on)
    {
        if (!on) { if (_highlight != null) _highlight.Visible = false; return; }
        if (_highlight == null)
        {
            _highlight = new Node3D { Name = "Destaque" };
            var beamMat = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                AlbedoColor = new Color(1f, 0.2f, 0.1f, 0.35f),
                CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            };
            _highlight.AddChild(new MeshInstance3D
            {
                Mesh = new CylinderMesh { TopRadius = 0.12f, BottomRadius = 0.3f, Height = 40f, Material = beamMat },
                Position = new Vector3(0, 20f, 0),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            });
            var markMat = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                NoDepthTest = true,
                AlbedoColor = new Color(1f, 0.25f, 0.1f),
                RenderPriority = 10,
            };
            _highlight.AddChild(new MeshInstance3D
            {
                Mesh = new SphereMesh { Radius = 0.35f, Height = 0.7f, Material = markMat },
                Position = new Vector3(0, Height + 0.9f, 0),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            });
            AddChild(_highlight);
        }
        _highlight.Visible = true;
    }

    private Node3D _dogMarker;
    private double _dogMarkerUntil;

    /// <summary>O cão de guarda farejou este Animal: seta amarela por cima, vista através de tudo (só Caçadores).</summary>
    public void ShowDogMarker(float seconds)
    {
        if (_dogMarker == null)
        {
            var mat = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                NoDepthTest = true,
                AlbedoColor = new Color(1f, 0.8f, 0.1f),
                RenderPriority = 10,
            };
            _dogMarker = new MeshInstance3D
            {
                Name = "MarcadorCao",
                Mesh = new CylinderMesh { TopRadius = 0.4f, BottomRadius = 0f, Height = 0.6f, RadialSegments = 4, Material = mat },
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            };
            AddChild(_dogMarker);
        }
        _dogMarkerUntil = Time.GetTicksMsec() / 1000.0 + seconds;
        _dogMarker.Visible = true;
    }

    public bool DogMarked => _dogMarker?.Visible == true;

    public static RemoteActor Create(int playerId, Role role, SpeciesInfo species, int variant)
    {
        var a = new RemoteActor { Name = $"Jogador_{playerId}", PlayerId = playerId, Role = role, Species = species, Variant = variant };
        if (role == Role.Animal && species != null)
        {
            a._animal = AnimalVisual.Create(species, variant);
            a.AddChild(a._animal);
        }
        else
        {
            a._hunter = HunterVisual.Create();
            a.AddChild(a._hunter);
        }
        return a;
    }

    public void Push(float serverTime, MoverState state)
    {
        if (_buffer.Count > 0 && serverTime <= _buffer[^1].time) return;
        _buffer.Add((serverTime, state));
        if (_buffer.Count > 30) _buffer.RemoveAt(0);
    }

    /// <summary>Estado interpolado para um instante do relógio do servidor.</summary>
    public MoverState Sample(float serverTime)
    {
        if (_buffer.Count == 0) return default;
        if (serverTime <= _buffer[0].time) return _buffer[0].state;
        for (int i = 1; i < _buffer.Count; i++)
        {
            var (t1, s1) = _buffer[i];
            if (serverTime > t1) continue;
            var (t0, s0) = _buffer[i - 1];
            float k = (serverTime - t0) / Mathf.Max(1e-4f, t1 - t0);
            return new MoverState
            {
                Position = s0.Position.Lerp(s1.Position, k),
                Height = Mathf.Lerp(s0.Height, s1.Height, k),
                Yaw = Mathf.LerpAngle(s0.Yaw, s1.Yaw, k),
                Pitch = Mathf.Lerp(s0.Pitch, s1.Pitch, k),
                Velocity = s0.Velocity.Lerp(s1.Velocity, k),
            };
        }
        return _buffer[^1].state; // sem dados mais recentes: fica no último
    }

    private double _reactUntil;

    /// <summary>Reação a um tiro (NPC atingido): um instante de susto antes de fugir.</summary>
    public void React()
    {
        if (_animal == null || !_animal.HasAnimation(AnimalAnim.HitReact)) return;
        _animal.Play(AnimalAnim.HitReact, 1.3f, 0.05f);
        _reactUntil = Time.GetTicksMsec() / 1000.0 + 0.3;
    }

    /// <summary>Este jogador (Caçador) disparou: animação de tiro.</summary>
    public void ShowShot() => _hunter?.Shoot();

    public HunterVisual HunterBody => _hunter;
    public AnimalVisual AnimalBody => _animal;

    public void Render(float serverTime, float dt)
    {
        var s = Sample(serverTime - InterpolationDelay);
        GlobalPosition = s.Position3;
        Rotation = new Vector3(0, s.Yaw, 0);
        if (Time.GetTicksMsec() / 1000.0 >= _reactUntil) _animal?.UpdateLocomotion(s.Speed, RunSpeed);
        _hunter?.UpdateLocomotion(s.Speed, RunSpeed);
        if (_dogMarker != null && _dogMarker.Visible)
        {
            double now = Time.GetTicksMsec() / 1000.0;
            _dogMarker.Visible = now < _dogMarkerUntil;
            _dogMarker.Position = new Vector3(0, Height + 0.9f + 0.15f * Mathf.Sin((float)now * 6f), 0);
            _dogMarker.RotateY(dt * 3f);
        }
    }
}
