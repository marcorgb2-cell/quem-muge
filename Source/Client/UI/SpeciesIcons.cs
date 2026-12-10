using System.Collections.Generic;
using Godot;
using QuemMuge.Client.Actors;
using QuemMuge.Shared;

namespace QuemMuge.Client.UI;

/// <summary>
/// Retratos dos animais (e do Caçador) para a interface: cada um é desenhado uma vez a partir
/// do próprio modelo 3D numa SubViewport pequena e guardado. Usados na tabela de pontos, no
/// lobby e nos resultados ("avatar ou imagem do animal").
/// </summary>
public static class SpeciesIcons
{
    public const string HunterKey = "#cacador";
    private const int Size = 128;
    private static readonly Dictionary<string, Texture2D> Cache = new();
    private static Node _holder;

    /// <summary>Nó onde ficam as SubViewports (o App chama isto no arranque).</summary>
    public static void Init(Node holder) => _holder = holder;

    public static Texture2D ForSpecies(string speciesId)
    {
        var s = SpeciesCatalog.Get(speciesId);
        return s == null ? null : Get(s.Id);
    }

    public static Texture2D Hunter => Get(HunterKey);

    private static Texture2D Get(string key)
    {
        if (Cache.TryGetValue(key, out var tex)) return tex;
        if (_holder == null || !GodotObject.IsInstanceValid(_holder) || !_holder.IsInsideTree()) return null;
        var vp = new SubViewport
        {
            Name = "Retrato_" + key.TrimStart('#'),
            Size = new Vector2I(Size, Size),
            TransparentBg = true,
            OwnWorld3D = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
            Msaa3D = Viewport.Msaa.Msaa4X,
        };
        _holder.AddChild(vp);
        var env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.ClearColor,
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color(0.75f, 0.8f, 0.85f),
            AmbientLightEnergy = 0.7f,
        };
        vp.AddChild(new WorldEnvironment { Environment = env });
        var light = new DirectionalLight3D { LightEnergy = 1.2f };
        light.RotationDegrees = new Vector3(-40, 30, 0);
        vp.AddChild(light);

        Node3D model;
        float height;
        if (key == HunterKey) { model = HunterVisual.Create(); height = 1.9f; }
        else
        {
            var s = SpeciesCatalog.Get(key);
            model = AnimalVisual.Create(s);
            height = s.Height;
        }
        vp.AddChild(model);
        // Ângulo de 3/4 à frente; enquadra pela caixa do modelo.
        // O Caçador tem esqueleto com escala 100 (a caixa "em repouso" não serve): caixa fixa.
        var box = key == HunterKey ? new Aabb(new Vector3(-0.45f, 0, -0.45f), new Vector3(0.9f, HunterVisual.Height, 0.9f)) : Bounds(model);
        var center = box.GetCenter();
        float extent = Mathf.Max(box.Size.Y, Mathf.Max(box.Size.X, box.Size.Z) * 0.75f);
        if (extent < 0.05f) extent = height;
        var cam = new Camera3D { Projection = Camera3D.ProjectionType.Orthogonal, Size = extent * 1.15f, Near = 0.01f, Far = 100f };
        vp.AddChild(cam);
        var dir = new Vector3(0.75f, 0.35f, -1f).Normalized();
        cam.Position = center + dir * (extent * 4f);
        cam.LookAt(center, Vector3.Up);
        // Depois de algumas imagens (animação já posta), deixa de redesenhar: o retrato fica guardado.
        _holder.GetTree().CreateTimer(0.6).Timeout += () => { if (GodotObject.IsInstanceValid(vp)) vp.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled; };
        tex = vp.GetTexture();
        Cache[key] = tex;
        return tex;
    }

    private static Aabb Bounds(Node3D root)
    {
        Aabb? box = null;
        foreach (var n in root.FindChildren("*", "MeshInstance3D", true, false))
        {
            var mi = (MeshInstance3D)n;
            var b = mi.GlobalTransform * mi.GetAabb();
            box = box == null ? b : box.Value.Merge(b);
        }
        return box ?? new Aabb(Vector3.Zero, Vector3.One);
    }

    /// <summary>Imagem pronta a pôr num contentor (quadrada, com o tamanho dado).</summary>
    public static TextureRect Rect(Texture2D tex, float size) => new()
    {
        Texture = tex,
        CustomMinimumSize = new Vector2(size, size),
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
        MouseFilter = Control.MouseFilterEnum.Ignore,
    };
}
