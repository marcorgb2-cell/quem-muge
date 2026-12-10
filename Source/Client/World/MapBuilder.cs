using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using QuemMuge.Shared;

namespace QuemMuge.Client.World;

/// <summary>
/// Constrói a parte visual do <see cref="WorldMap"/>: terreno, céu, luz, árvores, rochas e
/// decoração (MultiMesh: milhares de plantas com poucas chamadas de desenho).
/// </summary>
public static class MapBuilder
{
    private const string NatureDir = "res://Assets/Nature/";

    private static readonly Dictionary<ObstacleKind, string[]> ObstacleModels = new()
    {
        [ObstacleKind.Tree] = new[] { "CommonTree_1", "CommonTree_2", "CommonTree_3", "CommonTree_4", "CommonTree_5" },
        [ObstacleKind.Pine] = new[] { "Pine_1", "Pine_2", "Pine_3", "Pine_4", "Pine_5" },
        [ObstacleKind.DeadTree] = new[] { "DeadTree_1", "DeadTree_2", "DeadTree_3", "DeadTree_4", "DeadTree_5" },
        [ObstacleKind.Rock] = new[] { "Rock_Medium_1", "Rock_Medium_2", "Rock_Medium_3" },
        [ObstacleKind.Twisted] = new[] { "TwistedTree_1", "TwistedTree_2", "TwistedTree_3", "TwistedTree_4", "TwistedTree_5" },
    };

    private static readonly Dictionary<DecorKind, string[]> DecorModels = new()
    {
        [DecorKind.Grass] = new[] { "Grass_Common_Short", "Grass_Wispy_Short" },
        [DecorKind.TallGrass] = new[] { "Grass_Common_Tall", "Grass_Wispy_Tall" },
        [DecorKind.Flowers] = new[] { "Flower_3_Group", "Flower_4_Group" },
        [DecorKind.Bush] = new[] { "Bush_Common", "Bush_Common_Flowers" },
        [DecorKind.Fern] = new[] { "Fern_1" },
        [DecorKind.Clover] = new[] { "Clover_1", "Clover_2" },
        [DecorKind.Pebble] = new[] { "Pebble_Round_1", "Pebble_Round_2", "Pebble_Round_3", "Pebble_Square_1", "Pebble_Square_2" },
        [DecorKind.Mushroom] = new[] { "Mushroom_Common", "Mushroom_Laetiporus" },
        [DecorKind.Reed] = new[] { "Grass_Wispy_Tall" },
        [DecorKind.Plant] = new[] { "Plant_1", "Plant_1_Big" },
    };

    /// <summary>Altura pretendida (m) de cada tipo de decoração, antes da variação aleatória.</summary>
    public static readonly Dictionary<DecorKind, float> DecorHeight = new()
    {
        [DecorKind.Grass] = 0.30f,
        [DecorKind.TallGrass] = 0.75f,
        [DecorKind.Flowers] = 0.45f,
        [DecorKind.Bush] = 1.30f,
        [DecorKind.Fern] = 0.70f,
        [DecorKind.Clover] = 0.15f,
        [DecorKind.Pebble] = 0.15f,
        [DecorKind.Mushroom] = 0.20f,
        [DecorKind.Reed] = 1.25f,
        [DecorKind.Plant] = 0.6f,
    };

    /// <summary>Todos os modelos de natureza usados (os testes verificam que existem).</summary>
    public static IEnumerable<string> AllModelPaths() =>
        ObstacleModels.Values.Concat(DecorModels.Values).SelectMany(a => a)
            .Concat(new[] { "Bush_Common_Flowers", "Mushroom_Laetiporus", "RockPath_Round_Small_1", "RockPath_Round_Small_2", "RockPath_Round_Small_3" })
            .Distinct().Select(n => NatureDir + n + ".gltf");

    public static Node3D Build(WorldMap map, bool withEnvironment = true)
    {
        var root = new Node3D { Name = "Mapa" };
        if (withEnvironment) AddEnvironment(root);
        root.AddChild(BuildTerrain(map));

        foreach (var group in map.Obstacles.GroupBy(o => (o.Kind, o.Variant)))
        {
            string model = ObstacleModels[group.Key.Kind][group.Key.Variant % ObstacleModels[group.Key.Kind].Length];
            var transforms = group.Select(o => Placement(map, o.Position, o.Yaw, o.Scale, sink: 0.15f)).ToList();
            AddMultiMesh(root, model, transforms, castShadows: true);
        }
        foreach (var group in map.Decor.GroupBy(d => (d.Kind, d.Variant)))
        {
            string model = DecorModels[group.Key.Kind][group.Key.Variant % DecorModels[group.Key.Kind].Length];
            // Os modelos do pack têm tamanhos de "cenário de fantasia"; normaliza para alturas
            // realistas ao lado dos animais (a erva alta continua a dar para esconder uma raposa).
            float baseScale = DecorHeight[group.Key.Kind] / MathF.Max(0.01f, LoadMergedMesh(model).GetAabb().Size.Y);
            var items = group.AsEnumerable();
            // Opção gráfica pessoal: menos decoração BAIXA. Esconderijos (relva alta, arbustos, fetos) ficam sempre.
            float density = QuemMuge.Client.GraphicsPrefs.Current.DecorDensity;
            if (density < 0.999f && IsLowDecor(group.Key.Kind))
                items = items.Where((d, i) => (uint)(i * 2654435761u) % 1000u < density * 1000f);
            var transforms = items.Select(d => Placement(map, d.Position, d.Yaw, d.Scale * baseScale, sink: 0.02f)).ToList();
            if (transforms.Count == 0) continue;
            bool shadows = group.Key.Kind is DecorKind.Bush or DecorKind.Fern;
            AddMultiMesh(root, model, transforms, shadows);
        }
        // Cabana do Caçador, água e elementos naturais (nós próprios, fora da contagem da decoração).
        root.AddChild(CabinBuilder.Build(map));
        root.AddChild(WaterBuilder.Build(map));
        root.AddChild(NatureFeatures.Build(map));
        return root;
    }

    /// <summary>Decoração que não serve de esconderijo (pode ser reduzida nas opções gráficas).</summary>
    public static bool IsLowDecor(DecorKind k) => k is DecorKind.Grass or DecorKind.Clover or DecorKind.Pebble or DecorKind.Flowers or DecorKind.Mushroom;

    private static Transform3D Placement(WorldMap map, Vector2 p, float yaw, float scale, float sink)
    {
        var basis = new Basis(Vector3.Up, yaw).Scaled(Vector3.One * scale);
        return new Transform3D(basis, new Vector3(p.X, map.HeightAt(p) - sink, p.Y));
    }

    /// <summary>Junta as malhas de um glTF numa só (com a transformação de cada nó) para usar em MultiMesh.</summary>
    private static readonly Dictionary<string, Mesh> MeshCache = new();

    private static readonly Dictionary<Material, Material> SmoothCache = new();

    /// <summary>
    /// Ao longe, folhas e relva recortadas (alpha scissor) ficam serrilhadas e a cintilar.
    /// "Alpha to coverage" deixa o MSAA suavizar essas bordas; o filtro anisotrópico mantém as
    /// texturas nítidas em ângulos rasantes (o chão e a relva vistos de longe).
    /// </summary>
    private static Material Smooth(Material mat)
    {
        if (mat is not BaseMaterial3D bm) return mat;
        if (SmoothCache.TryGetValue(mat, out var done)) return done;
        var m = (BaseMaterial3D)bm.Duplicate();
        m.TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic;
        if (m.Transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor)
        {
            m.AlphaAntialiasingMode = BaseMaterial3D.AlphaAntiAliasing.AlphaToCoverageAndToOne;
            m.AlphaAntialiasingEdge = 0.3f;
        }
        SmoothCache[mat] = m;
        return m;
    }

    public static Mesh LoadMergedMesh(string modelName)
    {
        if (MeshCache.TryGetValue(modelName, out var cached)) return cached;
        var scene = GD.Load<PackedScene>(NatureDir + modelName + ".gltf").Instantiate<Node3D>();
        var merged = new ArrayMesh();
        foreach (var node in scene.FindChildren("*", "MeshInstance3D", true, false))
        {
            var mi = (MeshInstance3D)node;
            Transform3D t = Transform3D.Identity;
            for (Node n = mi; n != null && n != scene; n = n.GetParent()) if (n is Node3D q) t = q.Transform * t;
            for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
            {
                var st = new SurfaceTool();
                st.CreateFrom(mi.Mesh, s);
                var arrays = st.Commit().SurfaceGetArrays(0);
                var verts = (Vector3[])arrays[(int)Mesh.ArrayType.Vertex];
                for (int i = 0; i < verts.Length; i++) verts[i] = t * verts[i];
                arrays[(int)Mesh.ArrayType.Vertex] = verts;
                if (arrays[(int)Mesh.ArrayType.Normal].Obj is Vector3[] normals)
                {
                    var nb = t.Basis.Inverse().Transposed();
                    for (int i = 0; i < normals.Length; i++) normals[i] = (nb * normals[i]).Normalized();
                    arrays[(int)Mesh.ArrayType.Normal] = normals;
                }
                merged.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
                var mat = Smooth(mi.GetActiveMaterial(s));
                if (mat != null) merged.SurfaceSetMaterial(merged.GetSurfaceCount() - 1, mat);
            }
        }
        scene.Free();
        MeshCache[modelName] = merged;
        return merged;
    }

    private static void AddMultiMesh(Node3D root, string model, List<Transform3D> transforms, bool castShadows)
    {
        var mm = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = LoadMergedMesh(model),
            InstanceCount = transforms.Count,
        };
        for (int i = 0; i < transforms.Count; i++) mm.SetInstanceTransform(i, transforms[i]);
        root.AddChild(new MultiMeshInstance3D
        {
            Name = model,
            Multimesh = mm,
            CastShadow = castShadows ? GeometryInstance3D.ShadowCastingSetting.On : GeometryInstance3D.ShadowCastingSetting.Off,
        });
    }

    private static MeshInstance3D BuildTerrain(WorldMap map)
    {
        const float step = 1f;
        int n = (int)(WorldMap.HalfSize * 2 / step) + 1;
        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);
        var grass = new Color(0.36f, 0.58f, 0.24f);
        var dry = new Color(0.55f, 0.62f, 0.30f);
        var hill = new Color(0.30f, 0.47f, 0.22f);

        Vector3 Vertex(int i, int j) => new(-WorldMap.HalfSize + i * step, 0, -WorldMap.HalfSize + j * step);
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                var v = Vertex(i, j);
                v.Y = map.HeightAt(v.X, v.Z);
                float e = 0.5f;
                var normal = new Vector3(map.HeightAt(v.X - e, v.Z) - map.HeightAt(v.X + e, v.Z), 2 * e,
                                         map.HeightAt(v.X, v.Z - e) - map.HeightAt(v.X, v.Z + e)).Normalized();
                float noise = 0.5f + 0.5f * MathF.Sin(v.X * 0.13f + MathF.Cos(v.Z * 0.09f) * 2f);
                float r = MathF.Sqrt(v.X * v.X + v.Z * v.Z);
                var c = grass.Lerp(dry, noise * 0.35f).Lerp(hill, Math.Clamp((r - WorldMap.PlayRadius + 4) / 14f, 0, 1));
                c = TintGround(map, v.X, v.Z, c);
                st.SetColor(c);
                st.SetNormal(normal);
                st.SetUV(new Vector2(v.X, v.Z)); // em metros: o shader repete a textura
                st.AddVertex(v);
            }
        for (int j = 0; j < n - 1; j++)
            for (int i = 0; i < n - 1; i++)
            {
                int a = j * n + i, b = a + 1, c = a + n, d = c + 1;
                st.AddIndex(a); st.AddIndex(b); st.AddIndex(c);
                st.AddIndex(b); st.AddIndex(d); st.AddIndex(c);
            }
        st.GenerateTangents();
        var mesh = st.Commit();
        mesh.SurfaceSetMaterial(0, GroundMaterial());
        return new MeshInstance3D { Name = "Terreno", Mesh = mesh };
    }

    /// <summary>
    /// Cor do chão nas zonas especiais: areia e fundo dos lagos, leito do riacho, terreiro da cabana,
    /// zona rochosa (mais seca), prados (mais verdes) e terra à volta das tocas.
    /// </summary>
    public static Color TintGround(WorldMap map, float x, float z, Color c)
    {
        var p = new Vector2(x, z);
        foreach (var lake in map.Lakes)
        {
            float d = p.DistanceTo(lake.Center);
            if (d < lake.Radius + 2.6f)
                c = c.Lerp(d < lake.Radius - 0.6f ? new Color(0.29f, 0.27f, 0.19f) : new Color(0.47f, 0.43f, 0.30f),
                    1f - WorldMap.Smooth((d - lake.Radius) / 2.6f));
        }
        if (map.Stream != null)
        {
            float d = map.Stream.DistanceTo(p);
            if (d < WaterStream.HalfWidth + 1.6f)
                c = c.Lerp(new Color(0.42f, 0.40f, 0.33f), 1f - WorldMap.Smooth((d - WaterStream.HalfWidth + 0.3f) / 1.6f));
        }
        float dc = p.DistanceTo(map.Cabin.Center);
        if (dc < 9.5f) c = c.Lerp(new Color(0.45f, 0.37f, 0.25f), 0.85f * (1f - WorldMap.Smooth((dc - 5.5f) / 4f)));
        foreach (var f in map.Features)
        {
            float d = p.DistanceTo(f.Position);
            switch (f.Kind)
            {
                case FeatureKind.RockFormation or FeatureKind.Lookout when d < 7f:
                    c = c.Lerp(new Color(0.50f, 0.52f, 0.38f), 0.6f * (1f - WorldMap.Smooth((d - 3f) / 4f))); break;
                case FeatureKind.TallGrassMeadow when d < f.Radius + 1.5f:
                    c = c.Lerp(new Color(0.30f, 0.54f, 0.19f), 0.5f * (1f - WorldMap.Smooth((d - f.Radius + 1f) / 2.5f))); break;
                case FeatureKind.FlowerMeadow when d < f.Radius + 1.5f:
                    c = c.Lerp(new Color(0.42f, 0.60f, 0.26f), 0.4f * (1f - WorldMap.Smooth((d - f.Radius + 1f) / 2.5f))); break;
                case FeatureKind.Burrow when d < 2f:
                    c = c.Lerp(new Color(0.42f, 0.31f, 0.2f), 1f - WorldMap.Smooth((d - 0.8f) / 1.2f)); break;
            }
        }
        return c;
    }

    public const string GroundColorTex = "res://Assets/Ground/Grass001_Color.jpg";
    public const string GroundNormalTex = "res://Assets/Ground/Grass001_NormalGL.jpg";
    private static ShaderMaterial _ground;

    /// <summary>
    /// Chão com textura de relva (ambientCG, CC0). A cor de cada zona continua a vir do terreno
    /// (relva, zonas secas, encostas); a textura dá o detalhe por cima. É usada em duas escalas,
    /// uma delas rodada, para não se notar a repetição ao longe.
    /// </summary>
    public static ShaderMaterial GroundMaterial()
    {
        if (_ground != null) return _ground;
        var color = GD.Load<Texture2D>(GroundColorTex);
        var shader = new Shader
        {
            Code = @"
shader_type spatial;
render_mode diffuse_burley;
uniform sampler2D albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform vec3 tex_mean = vec3(0.1, 0.2, 0.05);
uniform float tile_m = 2.2;
uniform float detail = 0.85;
void fragment() {
	vec2 uv = UV / tile_m;
	vec2 uv2 = mat2(vec2(0.8, 0.6), vec2(-0.6, 0.8)) * UV / (tile_m * 3.7) + vec2(0.37, 0.71);
	vec3 t = mix(texture(albedo_tex, uv).rgb, texture(albedo_tex, uv2).rgb, 0.4);
	vec3 base = pow(COLOR.rgb, vec3(2.2));
	ALBEDO = clamp(base * mix(vec3(1.0), t / tex_mean, detail), 0.0, 1.0);
	NORMAL_MAP = texture(normal_tex, uv).rgb;
	NORMAL_MAP_DEPTH = 0.6;
	ROUGHNESS = 0.95;
}",
        };
        _ground = new ShaderMaterial { Shader = shader };
        _ground.SetShaderParameter("albedo_tex", color);
        _ground.SetShaderParameter("normal_tex", GD.Load<Texture2D>(GroundNormalTex));
        _ground.SetShaderParameter("tex_mean", MeanLinearColor(color));
        return _ground;
    }

    /// <summary>Cor média (linear) da textura: dividir por ela mantém a cor original do terreno.</summary>
    public static Vector3 MeanLinearColor(Texture2D tex)
    {
        var img = tex.GetImage();
        if (img.IsCompressed()) img.Decompress();
        img.Resize(16, 16, Image.Interpolation.Bilinear);
        Vector3 sum = Vector3.Zero;
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
            {
                var c = img.GetPixel(x, y).SrgbToLinear();
                sum += new Vector3(c.R, c.G, c.B);
            }
        sum /= 256f;
        return new Vector3(MathF.Max(sum.X, 0.01f), MathF.Max(sum.Y, 0.01f), MathF.Max(sum.Z, 0.01f));
    }

    private static void AddEnvironment(Node3D root)
    {
        var sky = new ProceduralSkyMaterial
        {
            SkyTopColor = new Color(0.32f, 0.55f, 0.85f),
            SkyHorizonColor = new Color(0.72f, 0.82f, 0.90f),
            GroundHorizonColor = new Color(0.55f, 0.62f, 0.55f),
            GroundBottomColor = new Color(0.25f, 0.32f, 0.22f),
        };
        var env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Sky,
            Sky = new Sky { SkyMaterial = sky },
            AmbientLightSource = Godot.Environment.AmbientSource.Sky,
            AmbientLightEnergy = 0.6f,
            TonemapMode = Godot.Environment.ToneMapper.Filmic,
            FogEnabled = true,
            FogLightColor = new Color(0.75f, 0.83f, 0.9f),
            FogDensity = 0.0035f,
            FogSkyAffect = 0.2f,
        };
        root.AddChild(new WorldEnvironment { Name = "Ambiente", Environment = env });
        var sun = new DirectionalLight3D
        {
            Name = "Sol",
            ShadowEnabled = true,
            LightEnergy = 1.15f,
            LightColor = new Color(1f, 0.96f, 0.88f),
            DirectionalShadowMaxDistance = 70f,
        };
        sun.RotationDegrees = new Vector3(-52, -35, 0);
        sun.AddToGroup(QuemMuge.Client.GraphicsPrefs.SunGroup);
        QuemMuge.Client.GraphicsPrefs.Current.ConfigureSun(sun);
        root.AddChild(sun);
    }
}
