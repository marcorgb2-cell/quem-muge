using System;
using System.Collections.Generic;
using Godot;
using QuemMuge.Shared;

namespace QuemMuge.Client.World;

/// <summary>
/// Desenha os elementos naturais com função (<see cref="WorldMap.Features"/>): arbustos com bagas,
/// troncos caídos, cepos, tocas, pedras de sal, marcos no miradouro e manchas no chão (lama,
/// terra seca, musgo). As ervas, flores e cogumelos destes sítios são decoração normal do mapa.
/// </summary>
public static class NatureFeatures
{
    public static Node3D Build(WorldMap map)
    {
        var root = new Node3D { Name = "Elementos" };
        var rng = new Random(map.Seed ^ 0x2f17);
        float R() => (float)rng.NextDouble();

        var bark = MeshKit.Textured(new Color(0.36f, 0.25f, 0.16f), 1.6f);
        var wood = MeshKit.Textured(new Color(0.70f, 0.55f, 0.36f), 3f);
        var moss = MeshKit.Textured(new Color(0.24f, 0.42f, 0.14f), 2f);
        var dirt = MeshKit.Textured(new Color(0.40f, 0.29f, 0.18f), 1.5f);
        var hole = MeshKit.Plain(new Color(0.05f, 0.035f, 0.025f));
        var salt = MeshKit.Textured(new Color(0.88f, 0.82f, 0.78f), 2.5f, 0.6f);
        var stone = MeshKit.Textured(new Color(0.55f, 0.55f, 0.52f), 1.2f);
        var berry = MeshKit.Plain(new Color(0.72f, 0.06f, 0.12f), 0.3f);
        var kit = new MeshKit();
        var bushes = new List<Transform3D>();
        var shelves = new List<Transform3D>();
        Mesh bushMesh = MapBuilder.LoadMergedMesh("Bush_Common_Flowers"); // folhas verdes: as bagas vermelhas destacam-se
        Aabb bushBox = bushMesh.GetAabb();
        float bushBase = MapBuilder.DecorHeight[DecorKind.Bush] / MathF.Max(0.01f, bushBox.Size.Y);
        Mesh shelfMesh = MapBuilder.LoadMergedMesh("Mushroom_Laetiporus");
        float shelfBase = 0.16f / MathF.Max(0.01f, shelfMesh.GetAabb().Size.Y);

        Vector3 At(Vector2 p, float up = 0f) => new(p.X, map.HeightAt(p) + up, p.Y);

        foreach (var f in map.Features)
        {
            switch (f.Kind)
            {
                case FeatureKind.BerryBush:
                {
                    float s = bushBase * f.Scale;
                    bushes.Add(new Transform3D(new Basis(Vector3.Up, f.Yaw).Scaled(Vector3.One * s), At(f.Position, -0.02f)));
                    // Bagas vermelhas espalhadas pela copa (meia elipse por cima).
                    Vector3 half = bushBox.Size * s * 0.5f, center = At(f.Position) + new Vector3(0, (bushBox.Position.Y + bushBox.Size.Y * 0.5f) * s, 0);
                    for (int i = 0; i < 44; i++)
                    {
                        float a = R() * MathF.Tau, h = 0.15f + 0.8f * R();
                        float ring = MathF.Sqrt(1f - h * h);
                        var dir = new Vector3(MathF.Cos(a) * ring, h, MathF.Sin(a) * ring);
                        var pos = center + new Vector3(dir.X * half.X, dir.Y * half.Y, dir.Z * half.Z) * 0.92f;
                        kit.Add(MeshKit.SphereMesh(0.055f, 6), new Transform3D(Basis.Identity, pos), berry);
                    }
                    break;
                }
                case FeatureKind.FallenLog:
                {
                    var dir = new Vector2(MathF.Cos(f.Yaw), MathF.Sin(f.Yaw));
                    float len = f.Scale, r = 0.3f;
                    foreach (var w in map.Walls)
                        if (!w.HunterDoor && ((w.A + w.B) / 2f).DistanceTo(f.Position) < 0.01f) r = w.HalfThickness;
                    Vector2 a2 = f.Position - dir * (len / 2f), b2 = f.Position + dir * (len / 2f);
                    Vector3 a = At(a2, r * 0.8f), b = At(b2, r * 0.8f);
                    kit.CylinderBetween(a, b, r, bark, 12);
                    Vector3 axis = (b - a).Normalized();
                    var cap = MeshKit.AlignY(axis);
                    kit.Add(MeshKit.CylMesh(r * 0.9f, r * 0.9f, 0.02f, 12), new Transform3D(cap, a - axis * 0.005f), wood);
                    kit.Add(MeshKit.CylMesh(r * 0.9f, r * 0.9f, 0.02f, 12), new Transform3D(cap, b + axis * 0.005f), wood);
                    // Ramos partidos, musgo e cogumelos de prateleira.
                    for (int i = 0; i < 2; i++)
                    {
                        var p = a.Lerp(b, 0.3f + 0.4f * i);
                        var side = new Vector3(-axis.Z, 0.6f, axis.X).Normalized() * (i == 0 ? 1 : -1);
                        kit.CylinderBetween(p, p + side * (0.45f + 0.3f * R()), r * 0.28f, bark, 6);
                    }
                    for (int i = 0; i < 3; i++)
                        kit.Ellipsoid(new Vector3(r * 0.9f, r * 0.25f, r * 1.2f), a.Lerp(b, 0.2f + 0.3f * i) + Vector3.Up * r * 0.85f, moss, f.Yaw, 8);
                    for (int i = 0; i < 2; i++)
                    {
                        var p = a.Lerp(b, 0.35f + 0.3f * i) + new Vector3(-axis.Z, 0, axis.X) * r * (i == 0 ? 1 : -1);
                        shelves.Add(new Transform3D(new Basis(Vector3.Up, f.Yaw + (i == 0 ? 1.6f : -1.6f)).Scaled(Vector3.One * shelfBase), p));
                    }
                    break;
                }
                case FeatureKind.Stump:
                {
                    var c = At(f.Position);
                    kit.Cylinder(0.42f, 0.55f, c + new Vector3(0, 0.22f, 0), bark, segments: 14, topRadius: 0.38f);
                    kit.Cylinder(0.37f, 0.02f, c + new Vector3(0, 0.5f, 0), wood, segments: 14);
                    for (int i = 0; i < 5; i++)
                    {
                        float a = f.Yaw + i * MathF.Tau / 5f;
                        var o = new Vector3(MathF.Cos(a), 0, MathF.Sin(a));
                        kit.CylinderBetween(c + o * 0.3f + Vector3.Up * 0.2f, c + o * 0.75f - Vector3.Up * 0.05f, 0.08f, bark, 6);
                    }
                    break;
                }
                case FeatureKind.Burrow:
                {
                    var c = At(f.Position);
                    var fwd = new Vector3(MathF.Cos(f.Yaw), 0, MathF.Sin(f.Yaw));
                    kit.Ellipsoid(new Vector3(1.1f, 0.45f, 1.0f), c - fwd * 0.2f, dirt, f.Yaw, 14);
                    kit.Ellipsoid(new Vector3(0.34f, 0.26f, 0.2f), c + fwd * 0.72f + Vector3.Up * 0.14f, hole, -f.Yaw + MathF.PI / 2f, 10);
                    for (int i = 0; i < 6; i++)
                        kit.Ellipsoid(new Vector3(0.12f, 0.06f, 0.1f), c + fwd * (1.0f + 0.4f * R()) + new Vector3(-fwd.Z, 0, fwd.X) * (R() - 0.5f) * 0.9f, dirt, R() * 3f, 6);
                    break;
                }
                case FeatureKind.SaltLick:
                {
                    var c = At(f.Position);
                    kit.Ellipsoid(new Vector3(0.45f, 0.32f, 0.38f), c + new Vector3(0, 0.12f, 0), salt, f.Yaw, 10);
                    kit.Ellipsoid(new Vector3(0.18f, 0.14f, 0.15f), c + new Vector3(0.42f, 0.05f, 0.2f), salt, f.Yaw + 1, 8);
                    kit.Ellipsoid(new Vector3(0.14f, 0.1f, 0.12f), c + new Vector3(-0.3f, 0.03f, 0.38f), salt, f.Yaw + 2, 8);
                    break;
                }
                case FeatureKind.Lookout:
                {
                    // Marco de pedras empilhadas no ponto alto.
                    var c = At(f.Position + new Vector2(0.9f, -0.6f));
                    float y = 0;
                    for (int i = 0; i < 4; i++)
                    {
                        float s = 0.3f - i * 0.05f;
                        kit.Ellipsoid(new Vector3(s, s * 0.5f, s * 0.9f), c + new Vector3(0, y + s * 0.4f, 0), stone, i * 0.7f, 8);
                        y += s * 0.85f;
                    }
                    break;
                }
            }
        }
        if (!kit.IsEmpty) root.AddChild(kit.Build("Objetos"));
        AddMulti(root, "ArbustosBagas", bushMesh, bushes, true);
        AddMulti(root, "CogumelosPrateleira", shelfMesh, shelves, false);
        root.AddChild(GroundPatches(map));
        return root;
    }

    private static void AddMulti(Node3D root, string name, Mesh mesh, List<Transform3D> list, bool shadows)
    {
        if (list.Count == 0) return;
        var mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = mesh, InstanceCount = list.Count };
        for (int i = 0; i < list.Count; i++) mm.SetInstanceTransform(i, list[i]);
        root.AddChild(new MultiMeshInstance3D
        {
            Name = name, Multimesh = mm,
            CastShadow = shadows ? GeometryInstance3D.ShadowCastingSetting.On : GeometryInstance3D.ShadowCastingSetting.Off,
        });
    }

    /// <summary>
    /// Manchas que seguem o relevo, com borda irregular e suave: lama (molhada, brilhante),
    /// terra seca (banhos de pó) e musgo (locais de descanso).
    /// </summary>
    private static Node3D GroundPatches(WorldMap map)
    {
        var root = new Node3D { Name = "Manchas" };
        var specs = new Dictionary<FeatureKind, (Color color, float rough)>
        {
            [FeatureKind.MudPit] = (new Color(0.36f, 0.24f, 0.12f), 0.55f),
            [FeatureKind.DustPatch] = (new Color(0.66f, 0.55f, 0.38f), 1f),
            [FeatureKind.RestSpot] = (new Color(0.16f, 0.30f, 0.08f), 0.95f),
        };
        foreach (var (kind, (color, rough)) in specs)
        {
            var st = new SurfaceTool();
            st.Begin(Mesh.PrimitiveType.Triangles);
            int verts = 0;
            foreach (var f in map.Features)
            {
                if (f.Kind != kind) continue;
                const int rings = 6, segs = 28;
                float ph = f.Position.X * 0.7f + f.Position.Y * 1.3f;
                int start = verts;
                st.SetColor(new Color(color, 1f)); st.SetNormal(Vector3.Up);
                st.AddVertex(new Vector3(f.Position.X, map.HeightAt(f.Position) + 0.03f, f.Position.Y));
                verts++;
                for (int r = 1; r <= rings; r++)
                    for (int s = 0; s < segs; s++)
                    {
                        float a = s * MathF.Tau / segs;
                        float wob = 1f + 0.18f * MathF.Sin(a * 3f + ph) + 0.1f * MathF.Sin(a * 5f + ph * 2f);
                        float rr = f.Radius * wob * r / rings;
                        var p = f.Position + new Vector2(MathF.Cos(a), MathF.Sin(a)) * rr;
                        float alpha = r < rings - 1 ? 1f : r == rings - 1 ? 0.75f : 0f;
                        st.SetColor(new Color(color, alpha)); st.SetNormal(Vector3.Up);
                        st.AddVertex(new Vector3(p.X, map.HeightAt(p) + 0.03f, p.Y));
                        verts++;
                    }
                for (int s = 0; s < segs; s++)
                {
                    st.AddIndex(start); st.AddIndex(start + 1 + s); st.AddIndex(start + 1 + (s + 1) % segs);
                }
                for (int r = 1; r < rings; r++)
                    for (int s = 0; s < segs; s++)
                    {
                        int a = start + 1 + (r - 1) * segs + s, b = start + 1 + (r - 1) * segs + (s + 1) % segs;
                        int c = a + segs, d = b + segs;
                        st.AddIndex(a); st.AddIndex(c); st.AddIndex(b);
                        st.AddIndex(c); st.AddIndex(d); st.AddIndex(b);
                    }
            }
            if (verts == 0) continue;
            var mat = new StandardMaterial3D
            {
                VertexColorUseAsAlbedo = true,
                VertexColorIsSrgb = true,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                Roughness = rough,
                MetallicSpecular = 0.25f,
                AlbedoTexture = MeshKit.Grain,
                Uv1Triplanar = true,
                Uv1Scale = Vector3.One * 0.8f,
            };
            root.AddChild(new MeshInstance3D { Name = kind.ToString(), Mesh = st.Commit(), MaterialOverride = mat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        }
        return root;
    }
}
