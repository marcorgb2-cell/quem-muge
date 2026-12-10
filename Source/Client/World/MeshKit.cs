using System;
using System.Collections.Generic;
using Godot;

namespace QuemMuge.Client.World;

/// <summary>
/// Junta muitas peças simples (caixas, cilindros, esferas) numa só malha por material, para
/// construir objetos por código (cabana, troncos, tocas…) com poucas chamadas de desenho.
/// </summary>
public sealed class MeshKit
{
    private readonly Dictionary<Material, SurfaceTool> _tools = new();
    private readonly List<Material> _order = new();

    public void Add(Mesh mesh, Transform3D t, Material mat)
    {
        if (!_tools.TryGetValue(mat, out var st))
        {
            st = new SurfaceTool();
            st.Begin(Mesh.PrimitiveType.Triangles);
            _tools[mat] = st;
            _order.Add(mat);
        }
        st.AppendFrom(mesh, 0, t);
    }

    public bool IsEmpty => _order.Count == 0;

    // Peças iguais reutilizam a mesma malha primitiva.
    private static readonly Dictionary<(int, int, int, int), Mesh> Cache = new();
    private static int Q(float v) => (int)MathF.Round(v * 1000f);

    public static Mesh BoxMesh(Vector3 size)
    {
        var key = (1, Q(size.X), Q(size.Y), Q(size.Z));
        if (!Cache.TryGetValue(key, out var m)) Cache[key] = m = new BoxMesh { Size = size };
        return m;
    }

    public static Mesh CylMesh(float top, float bottom, float height, int segments)
    {
        var key = (2 + segments * 10, Q(top), Q(bottom), Q(height));
        if (!Cache.TryGetValue(key, out var m))
            Cache[key] = m = new CylinderMesh { TopRadius = top, BottomRadius = bottom, Height = height, RadialSegments = segments, Rings = 1 };
        return m;
    }

    public static Mesh SphereMesh(float radius, int segments = 12)
    {
        var key = (3 + segments * 10, Q(radius), 0, 0);
        if (!Cache.TryGetValue(key, out var m))
            Cache[key] = m = new SphereMesh { Radius = radius, Height = radius * 2f, RadialSegments = segments, Rings = Math.Max(4, segments / 2) };
        return m;
    }

    /// <summary>Caixa com o centro em <paramref name="center"/>, rodada por <paramref name="basis"/>.</summary>
    public void Box(Vector3 size, Vector3 center, Material mat, Basis? basis = null) =>
        Add(BoxMesh(size), new Transform3D(basis ?? Basis.Identity, center), mat);

    /// <summary>Cilindro (eixo Y local) com o centro em <paramref name="center"/>.</summary>
    public void Cylinder(float radius, float height, Vector3 center, Material mat, Basis? basis = null, int segments = 10, float topRadius = -1f) =>
        Add(CylMesh(topRadius < 0 ? radius : topRadius, radius, height, segments), new Transform3D(basis ?? Basis.Identity, center), mat);

    /// <summary>Cilindro entre dois pontos (troncos, ramos, postes).</summary>
    public void CylinderBetween(Vector3 a, Vector3 b, float radius, Material mat, int segments = 10)
    {
        Vector3 axis = b - a;
        float len = axis.Length();
        if (len < 1e-4f) return;
        Add(CylMesh(radius, radius, len, segments), new Transform3D(AlignY(axis / len), (a + b) / 2f), mat);
    }

    /// <summary>Esfera achatada/esticada (escala por eixo).</summary>
    public void Ellipsoid(Vector3 radii, Vector3 center, Material mat, float yaw = 0f, int segments = 12) =>
        Add(SphereMesh(1f, segments), new Transform3D(new Basis(Vector3.Up, yaw).Scaled(radii), center), mat);

    /// <summary>Base cujo eixo Y aponta para <paramref name="dir"/> (unitário).</summary>
    public static Basis AlignY(Vector3 dir)
    {
        Vector3 helper = MathF.Abs(dir.Y) < 0.95f ? Vector3.Up : Vector3.Right;
        Vector3 x = helper.Cross(dir).Normalized();
        Vector3 z = x.Cross(dir).Normalized();
        return new Basis(x, dir, z);
    }

    public MeshInstance3D Build(string name, bool shadows = true)
    {
        var am = new ArrayMesh();
        foreach (var mat in _order)
        {
            _tools[mat].Commit(am);
            am.SurfaceSetMaterial(am.GetSurfaceCount() - 1, mat);
        }
        return new MeshInstance3D
        {
            Name = name,
            Mesh = am,
            CastShadow = shadows ? GeometryInstance3D.ShadowCastingSetting.On : GeometryInstance3D.ShadowCastingSetting.Off,
        };
    }

    // ---------- Materiais ----------

    public static StandardMaterial3D Plain(Color c, float roughness = 0.9f) =>
        new() { AlbedoColor = c, Roughness = roughness };

    private static NoiseTexture2D _grain;
    /// <summary>Textura de ruído cinzenta (multiplica a cor) partilhada pelos materiais "texturados".</summary>
    public static NoiseTexture2D Grain { get { Textured(Colors.White); return _grain; } }

    /// <summary>Material com textura de ruído (madeira, pedra, casca) aplicada sem UVs (triplanar).</summary>
    public static StandardMaterial3D Textured(Color c, float scale = 1.6f, float roughness = 0.9f)
    {
        _grain ??= new NoiseTexture2D
        {
            Width = 256, Height = 256, Seamless = true, GenerateMipmaps = true,
            Noise = new FastNoiseLite { Frequency = 0.035f, FractalOctaves = 4, Seed = 7 },
            ColorRamp = new Gradient { Colors = new[] { new Color(0.8f, 0.8f, 0.8f), new Color(1.08f, 1.08f, 1.08f) }, Offsets = new[] { 0.25f, 0.75f } },
        };
        return new StandardMaterial3D
        {
            AlbedoColor = c,
            AlbedoTexture = _grain,
            Uv1Triplanar = true,
            Uv1Scale = Vector3.One * scale,
            Roughness = roughness,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
        };
    }

    public static StandardMaterial3D Glow(Color c, float energy = 1.5f) => new()
    {
        AlbedoColor = c,
        EmissionEnabled = true,
        Emission = c,
        EmissionEnergyMultiplier = energy,
    };
}
