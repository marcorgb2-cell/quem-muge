using System;
using System.Collections.Generic;
using Godot;
using QuemMuge.Shared;

namespace QuemMuge.Client.World;

/// <summary>
/// Água dos lagos e do riacho: superfície transparente com ondulação animada, mais escura onde é
/// funda e com espuma clara junto à margem; nenúfares nos lagos.
/// </summary>
public static class WaterBuilder
{
    private static ShaderMaterial _lake, _stream;

    private const string ShaderCode = @"
shader_type spatial;
render_mode blend_mix, depth_draw_opaque, cull_disabled, diffuse_burley, specular_schlick_ggx;
uniform vec3 shallow_color : source_color = vec3(0.28, 0.48, 0.42);
uniform vec3 deep_color : source_color = vec3(0.05, 0.17, 0.22);
uniform sampler2D wave_a : hint_normal, filter_linear_mipmap, repeat_enable;
uniform sampler2D wave_b : hint_normal, filter_linear_mipmap, repeat_enable;
uniform sampler2D depth_tex : hint_depth_texture, filter_linear_mipmap;
uniform float flow_speed = 0.0;
uniform float depth_scale = 1.2;
void fragment() {
	float d = texture(depth_tex, SCREEN_UV).r;
	vec4 view = INV_PROJECTION_MATRIX * vec4(SCREEN_UV * 2.0 - 1.0, d, 1.0);
	view.xyz /= view.w;
	float depth = max(0.0, VERTEX.z - view.z);
	float t = clamp(depth / depth_scale, 0.0, 1.0);
	vec3 world = (INV_VIEW_MATRIX * vec4(VERTEX, 1.0)).xyz;
	vec2 uv = flow_speed > 0.0 ? UV * vec2(0.5, 0.35) + vec2(0.0, -TIME * flow_speed) : world.xz * 0.07;
	vec3 n1 = texture(wave_a, uv + TIME * vec2(0.012, 0.008)).rgb;
	vec3 n2 = texture(wave_b, uv * 1.7 - TIME * vec2(0.01, 0.014)).rgb;
	NORMAL_MAP = mix(n1, n2, 0.5);
	NORMAL_MAP_DEPTH = 0.5;
	float foam = 1.0 - smoothstep(0.0, 0.1, depth);
	ALBEDO = mix(mix(shallow_color, deep_color, t), vec3(0.82, 0.88, 0.86), foam * 0.45);
	ALPHA = mix(0.5, 0.93, t) + foam * 0.2;
	ROUGHNESS = 0.05;
	SPECULAR = 0.6;
	METALLIC = 0.0;
}";

    private static ShaderMaterial Material(bool flowing)
    {
        ref var cached = ref flowing ? ref _stream : ref _lake;
        if (cached != null) return cached;
        NoiseTexture2D Waves(int seed, float freq) => new()
        {
            Width = 256, Height = 256, Seamless = true, AsNormalMap = true, BumpStrength = 4f, GenerateMipmaps = true,
            Noise = new FastNoiseLite { Seed = seed, Frequency = freq, FractalOctaves = 3 },
        };
        cached = new ShaderMaterial { Shader = new Shader { Code = ShaderCode } };
        cached.SetShaderParameter("wave_a", Waves(11, 0.02f));
        cached.SetShaderParameter("wave_b", Waves(23, 0.035f));
        cached.SetShaderParameter("flow_speed", flowing ? 0.35f : 0f);
        cached.SetShaderParameter("depth_scale", flowing ? 0.5f : 1.2f);
        return cached;
    }

    public static Node3D Build(WorldMap map)
    {
        var root = new Node3D { Name = "Agua" };
        int li = 0;
        foreach (var lake in map.Lakes)
        {
            var disc = new MeshInstance3D
            {
                Name = $"Lago{li}",
                Mesh = new CylinderMesh { TopRadius = lake.Radius + 1.2f, BottomRadius = lake.Radius + 1.2f, Height = 0.01f, RadialSegments = 64, Rings = 1 },
                MaterialOverride = Material(false),
                Position = new Vector3(lake.Center.X, lake.WaterLevel - 0.005f, lake.Center.Y),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            };
            root.AddChild(disc);
            AddLilyPads(root, lake, new Random(map.Seed + 101 * li));
            li++;
        }
        if (map.Stream != null) root.AddChild(StreamRibbon(map));
        return root;
    }

    private static MeshInstance3D StreamRibbon(WorldMap map)
    {
        var s = map.Stream;
        var pts = new List<(Vector2 p, float level)>();
        for (int i = 0; i < s.Points.Count - 1; i++)
            for (int k = 0; k < 4; k++)
            {
                float t = k / 4f;
                pts.Add((s.Points[i].Lerp(s.Points[i + 1], t), s.Levels[i] + (s.Levels[i + 1] - s.Levels[i]) * t));
            }
        pts.Add((s.Points[^1], s.Levels[^1]));
        // Não sobrepor a água do lago (o fim do riacho entra no lago).
        var lake = map.Lakes.Count > 0 ? map.Lakes[0] : null;
        while (lake != null && pts.Count > 2 && lake.Contains(pts[^1].p, -0.4f)) pts.RemoveAt(pts.Count - 1);

        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);
        float half = WaterStream.HalfWidth + 0.5f, v = 0;
        for (int i = 0; i < pts.Count; i++)
        {
            Vector2 dir = (pts[Math.Min(i + 1, pts.Count - 1)].p - pts[Math.Max(i - 1, 0)].p).Normalized();
            Vector2 perp = new(-dir.Y, dir.X);
            if (i > 0) v += pts[i].p.DistanceTo(pts[i - 1].p);
            foreach (float side in new[] { -1f, 1f })
            {
                Vector2 q = pts[i].p + perp * side * half;
                st.SetUV(new Vector2(side * 0.5f + 0.5f, v));
                st.SetNormal(Vector3.Up);
                st.AddVertex(new Vector3(q.X, pts[i].level - 0.005f, q.Y));
            }
        }
        for (int i = 0; i < pts.Count - 1; i++)
        {
            int a = i * 2;
            st.AddIndex(a); st.AddIndex(a + 2); st.AddIndex(a + 1);
            st.AddIndex(a + 1); st.AddIndex(a + 2); st.AddIndex(a + 3);
        }
        st.GenerateTangents();
        return new MeshInstance3D
        {
            Name = "Riacho",
            Mesh = st.Commit(),
            MaterialOverride = Material(true),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
    }

    private static void AddLilyPads(Node3D root, Lake lake, Random rng)
    {
        var kit = new MeshKit();
        var leaf = MeshKit.Plain(new Color(0.22f, 0.45f, 0.16f), 0.5f);
        var flower = MeshKit.Plain(new Color(0.98f, 0.82f, 0.9f), 0.6f);
        int n = (int)(lake.Radius * 1.6f);
        for (int i = 0; i < n; i++)
        {
            float a = (float)(rng.NextDouble() * MathF.Tau), r = lake.Radius * (0.35f + 0.5f * (float)rng.NextDouble());
            var p = lake.Center + new Vector2(MathF.Cos(a), MathF.Sin(a)) * r;
            float size = 0.16f + 0.14f * (float)rng.NextDouble();
            var c = new Vector3(p.X, lake.WaterLevel + 0.006f, p.Y);
            kit.Cylinder(size, 0.008f, c, leaf, segments: 10);
            if (rng.NextDouble() < 0.3)
                kit.Ellipsoid(new Vector3(0.07f, 0.05f, 0.07f), c + new Vector3(size * 0.3f, 0.03f, 0), flower, 0f, 8);
        }
        root.AddChild(kit.Build("Nenufares", shadows: false));
    }
}
