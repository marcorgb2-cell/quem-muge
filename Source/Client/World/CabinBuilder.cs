using System;
using System.Collections.Generic;
using Godot;
using QuemMuge.Shared;

namespace QuemMuge.Client.World;

/// <summary>
/// Desenha a cabana do Caçador (feita de raiz, por código): paredes de troncos encaixados nos
/// cantos, telhado de duas águas com alpendre, chaminé de pedra, janelas com portadas, porta que
/// abre sozinha e o interior (lareira, mesa, bancos, cabide das espingardas, lanterna, tapete e a
/// caixa das munições com a zona de recarga marcada no chão). As medidas vêm de <see cref="Cabin"/>.
/// </summary>
public static class CabinBuilder
{
    private const float LogR = 0.16f, Step = 0.3f;

    public static Node3D Build(WorldMap map)
    {
        var c = map.Cabin;
        var root = new Node3D { Name = "Cabana", Position = new Vector3(c.Center.X, c.Floor, c.Center.Y) };
        float hw = Cabin.HalfWidth, hd = Cabin.HalfDepth;

        var log = MeshKit.Textured(new Color(0.50f, 0.33f, 0.19f), 1.3f);
        var logEnd = MeshKit.Textured(new Color(0.72f, 0.56f, 0.36f), 3f);
        var plank = MeshKit.Textured(new Color(0.56f, 0.40f, 0.25f), 1.1f);
        var plankDark = MeshKit.Textured(new Color(0.44f, 0.30f, 0.18f), 1.1f);
        var roofA = MeshKit.Textured(new Color(0.34f, 0.27f, 0.23f), 1.0f);
        var roofB = MeshKit.Textured(new Color(0.29f, 0.23f, 0.20f), 1.0f);
        var stone = MeshKit.Textured(new Color(0.55f, 0.55f, 0.52f), 0.8f);
        var dark = MeshKit.Plain(new Color(0.06f, 0.05f, 0.05f));
        var metal = new StandardMaterial3D { AlbedoColor = new Color(0.16f, 0.16f, 0.17f), Metallic = 0.6f, Roughness = 0.45f };
        var shutter = MeshKit.Textured(new Color(0.48f, 0.17f, 0.12f), 1.2f);
        var olive = MeshKit.Textured(new Color(0.30f, 0.34f, 0.18f), 1.5f);
        var red = MeshKit.Plain(new Color(0.62f, 0.12f, 0.08f), 0.6f);
        var rug = MeshKit.Textured(new Color(0.52f, 0.20f, 0.13f), 3f);
        var beige = MeshKit.Plain(new Color(0.85f, 0.78f, 0.6f));
        var glass = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.62f, 0.76f, 0.86f, 0.32f),
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            Roughness = 0.05f, Metallic = 0.2f,
        };
        var kit = new MeshKit();

        void LogX(float z, float y, float x0, float x1, bool caps)
        {
            kit.CylinderBetween(new Vector3(x0, y, z), new Vector3(x1, y, z), LogR, log);
            if (!caps) return;
            var b = MeshKit.AlignY(Vector3.Right);
            kit.Cylinder(LogR * 0.92f, 0.02f, new Vector3(x0 - 0.005f, y, z), logEnd, b);
            kit.Cylinder(LogR * 0.92f, 0.02f, new Vector3(x1 + 0.005f, y, z), logEnd, b);
        }
        void LogZ(float x, float y, float z0, float z1, bool caps)
        {
            kit.CylinderBetween(new Vector3(x, y, z0), new Vector3(x, y, z1), LogR, log);
            if (!caps) return;
            var b = MeshKit.AlignY(Vector3.Back);
            kit.Cylinder(LogR * 0.92f, 0.02f, new Vector3(x, y, z0 - 0.005f), logEnd, b);
            kit.Cylinder(LogR * 0.92f, 0.02f, new Vector3(x, y, z1 + 0.005f), logEnd, b);
        }

        // ---------- Paredes de troncos ----------
        const float over = 0.3f;           // os troncos passam dos cantos (encaixe)
        const float winLo = 1.0f, winHi = 1.75f;
        float fx0 = 1.3f, fx1 = 2.3f;      // janela da frente (à direita da porta)
        float sz0 = -0.6f, sz1 = 0.6f;     // janelas dos lados
        var frontWin = (lo: float.MaxValue, hi: float.MinValue);
        var sideWin = (lo: float.MaxValue, hi: float.MinValue);
        for (int k = 0; k < 9; k++)
        {
            float y = LogR + Step * k;
            LogX(-hd, y, -hw - over, hw + over, true); // fundo
            bool inDoor = y + LogR < Cabin.DoorHeight + 0.05f;
            bool win = y >= winLo && y <= winHi;
            if (win) frontWin = (MathF.Min(frontWin.lo, y - LogR), MathF.Max(frontWin.hi, y + LogR));
            if (!inDoor) LogX(hd, y, -hw - over, hw + over, true);
            else
            {
                LogX(hd, y, -hw - over, -Cabin.DoorHalfWidth, true);
                if (!win) LogX(hd, y, Cabin.DoorHalfWidth, hw + over, true);
                else { LogX(hd, y, Cabin.DoorHalfWidth, fx0, false); LogX(hd, y, fx1, hw + over, true); }
            }
        }
        for (int k = 0; k < 8; k++)
        {
            float y = LogR + Step * k + Step / 2f;
            bool win = y >= winLo && y <= winHi;
            if (win) sideWin = (MathF.Min(sideWin.lo, y - LogR), MathF.Max(sideWin.hi, y + LogR));
            foreach (float x in new[] { -hw, hw })
            {
                if (!win) LogZ(x, y, -hd - over, hd + over, true);
                else { LogZ(x, y, -hd - over, sz0, true); LogZ(x, y, sz1, hd + over, true); }
            }
        }
        // Empenas (triângulos por baixo do telhado) nas paredes dos lados.
        float slope = (Cabin.RidgeHeight - Cabin.WallHeight) / 3.1f; // tan do ângulo do telhado
        for (int j = 0; j < 5; j++)
        {
            float y = LogR + Step * 8 + Step / 2f + Step * j;
            float half = (Cabin.RidgeHeight - (y + LogR)) / slope;
            if (half < 0.25f) break;
            foreach (float x in new[] { -hw, hw }) LogZ(x, y, -half, half, false);
        }

        // ---------- Janelas ----------
        void Window(Vector3 center, float width, float height, bool alongX)
        {
            Vector3 a = alongX ? Vector3.Right : Vector3.Back;  // ao longo da parede
            Vector3 n = alongX ? Vector3.Back : Vector3.Right;  // atravessa a parede
            Vector3 S(float along, float up, float across) => a * along + Vector3.Up * up + n * across;
            const float f = 0.07f, depth = 0.4f;
            kit.Box(S(width + 2 * f, f, depth), center + Vector3.Up * (height / 2f + f / 2f), plankDark);
            kit.Box(S(width + 2 * f, f, depth), center - Vector3.Up * (height / 2f + f / 2f), plankDark);
            kit.Box(S(f, height, depth), center + a * (width / 2f + f / 2f), plankDark);
            kit.Box(S(f, height, depth), center - a * (width / 2f + f / 2f), plankDark);
            kit.Box(S(0.04f, height, 0.05f), center, plankDark);
            kit.Box(S(width, 0.04f, 0.05f), center, plankDark);
            kit.Box(S(width, height, 0.015f), center, glass);
            // Portadas abertas, encostadas à parede do lado de fora.
            float sign = center.Dot(n) > 0 ? 1f : -1f;
            foreach (float side in new[] { -1f, 1f })
                kit.Box(S(width / 2f, height + 0.1f, 0.04f), center + a * side * (width * 0.75f + f + 0.05f) + n * sign * (LogR + 0.05f), shutter);
        }
        float fwH = frontWin.hi - frontWin.lo, swH = sideWin.hi - sideWin.lo;
        Window(new Vector3((fx0 + fx1) / 2f, (frontWin.lo + frontWin.hi) / 2f, hd), fx1 - fx0, fwH, true);
        foreach (float x in new[] { -hw, hw })
            Window(new Vector3(x, (sideWin.lo + sideWin.hi) / 2f, (sz0 + sz1) / 2f), sz1 - sz0, swH, false);

        // ---------- Alicerce, soalho e alpendre ----------
        kit.Box(new Vector3(2 * hw + 0.7f, 0.4f, 0.5f), new Vector3(0, -0.21f, -hd), stone);
        kit.Box(new Vector3(2 * hw + 0.7f, 0.4f, 0.5f), new Vector3(0, -0.21f, hd), stone);
        kit.Box(new Vector3(0.5f, 0.4f, 2 * hd), new Vector3(-hw, -0.21f, 0), stone);
        kit.Box(new Vector3(0.5f, 0.4f, 2 * hd), new Vector3(hw, -0.21f, 0), stone);
        int planks = 12;
        float pw = (2 * hw - 0.34f) / planks;
        for (int i = 0; i < planks; i++)
            kit.Box(new Vector3(pw - 0.01f, 0.05f, 2 * hd - 0.34f), new Vector3(-hw + 0.17f + pw * (i + 0.5f), 0f, 0), i % 3 == 1 ? plankDark : plank);
        float porch0 = hd + LogR + 0.02f, porch1 = hd + Cabin.PorchDepth + 0.05f;
        int deck = 6;
        float dw = (porch1 - porch0) / deck;
        for (int i = 0; i < deck; i++)
            kit.Box(new Vector3(2 * hw + 0.2f, 0.05f, dw - 0.015f), new Vector3(0, 0.005f, porch0 + dw * (i + 0.5f)), i % 2 == 0 ? plank : plankDark);
        kit.Box(new Vector3(2 * hw + 0.3f, 0.14f, 0.12f), new Vector3(0, -0.04f, porch1 + 0.05f), plankDark);
        float postTop = Cabin.RidgeHeight + 0.12f - (porch1 - 0.05f) * slope - 0.06f;
        foreach (var p in Cabin.PorchPostsLocal)
            kit.Cylinder(0.1f, postTop, new Vector3(p.X, postTop / 2f, p.Y), log);
        kit.Box(new Vector3(2 * hw + 0.2f, 0.14f, 0.14f), new Vector3(0, postTop, Cabin.PorchPostsLocal[0].Y), plankDark);
        // Degrau de pedra à porta.
        kit.Box(new Vector3(1.4f, 0.12f, 0.5f), new Vector3(0, -0.02f, porch1 + 0.35f), stone);

        // ---------- Porta: aro (a folha é um nó à parte, que roda) ----------
        float dh = Cabin.DoorHeight, dx = Cabin.DoorHalfWidth;
        kit.Box(new Vector3(0.1f, dh + 0.05f, 0.38f), new Vector3(-dx - 0.04f, dh / 2f, hd), plankDark);
        kit.Box(new Vector3(0.1f, dh + 0.05f, 0.38f), new Vector3(dx + 0.04f, dh / 2f, hd), plankDark);
        kit.Box(new Vector3(2 * dx + 0.3f, 0.12f, 0.38f), new Vector3(0, dh + 0.06f, hd), plankDark);

        // ---------- Telhado de duas águas (a da frente cobre o alpendre) ----------
        float theta = MathF.Atan(slope);
        float ridgeY = Cabin.RidgeHeight + 0.12f;
        void RoofSide(float zEnd, float dirSign)
        {
            var basis = new Basis(Vector3.Right, theta * dirSign);
            var down = new Vector3(0, -MathF.Sin(theta), MathF.Cos(theta) * dirSign);
            var normal = new Vector3(0, MathF.Cos(theta), MathF.Sin(theta) * dirSign);
            float len = MathF.Abs(zEnd) / MathF.Cos(theta);
            int rows = (int)MathF.Ceiling(len / 0.55f);
            for (int i = 0; i < rows; i++)
            {
                float s = MathF.Min(0.3f + 0.55f * i, len - 0.3f);
                kit.Box(new Vector3(2 * hw + 0.75f, 0.07f, 0.62f), new Vector3(0, ridgeY, 0) + down * s + normal * (0.025f * (i % 2)), i % 2 == 0 ? roofA : roofB, basis);
            }
        }
        RoofSide(porch1 + 0.15f, 1f);
        RoofSide(-hd - 0.95f, -1f);
        kit.Box(new Vector3(2 * hw + 0.85f, 0.12f, 0.34f), new Vector3(0, ridgeY + 0.08f, 0), roofB);
        // Vigas no interior.
        kit.CylinderBetween(new Vector3(-hw, Cabin.RidgeHeight - 0.12f, 0), new Vector3(hw, Cabin.RidgeHeight - 0.12f, 0), 0.13f, log);
        foreach (float x in new[] { -1.5f, 0f, 1.5f })
            kit.CylinderBetween(new Vector3(x, Cabin.WallHeight, -hd), new Vector3(x, Cabin.WallHeight, hd), 0.1f, log);

        // ---------- Chaminé e lareira ----------
        float chimTop = Cabin.RidgeHeight + 0.8f;
        kit.Box(new Vector3(0.8f, chimTop, 0.8f), new Vector3(-2.45f, chimTop / 2f, -2.05f), stone);
        kit.Box(new Vector3(0.96f, 0.1f, 0.96f), new Vector3(-2.45f, chimTop + 0.05f, -2.05f), stone);
        kit.Box(new Vector3(1.1f, 0.95f, 0.8f), new Vector3(-2.35f, 0.475f, -1.75f), stone);
        kit.Box(new Vector3(1.25f, 0.08f, 0.9f), new Vector3(-2.35f, 0.99f, -1.72f), plankDark); // prateleira
        kit.Box(new Vector3(0.62f, 0.5f, 0.06f), new Vector3(-2.35f, 0.33f, -1.35f), dark);
        kit.CylinderBetween(new Vector3(-2.55f, 0.12f, -1.45f), new Vector3(-2.15f, 0.14f, -1.5f), 0.06f, log);
        kit.CylinderBetween(new Vector3(-2.5f, 0.12f, -1.55f), new Vector3(-2.2f, 0.12f, -1.4f), 0.055f, log);
        var embers = MeshKit.Glow(new Color(1f, 0.45f, 0.1f), 2.5f);
        kit.Ellipsoid(new Vector3(0.18f, 0.1f, 0.08f), new Vector3(-2.35f, 0.2f, -1.47f), embers);

        // ---------- Mobília ----------
        var t = new Vector3(-2.0f, 0, -0.2f);
        kit.Cylinder(0.55f, 0.05f, t + new Vector3(0, 0.76f, 0), plank, segments: 20);
        kit.Cylinder(0.06f, 0.72f, t + new Vector3(0, 0.37f, 0), plankDark);
        kit.Cylinder(0.3f, 0.04f, t + new Vector3(0, 0.02f, 0), plankDark, segments: 14);
        kit.Cylinder(0.045f, 0.11f, t + new Vector3(0.22f, 0.84f, -0.1f), metal);
        kit.Box(new Vector3(0.42f, 0.006f, 0.3f), t + new Vector3(-0.1f, 0.79f, 0.12f), beige, new Basis(Vector3.Up, 0.3f));
        foreach (var s in new[] { new Vector3(-1.2f, 0, -0.5f), new Vector3(-2.1f, 0, 0.75f) })
        {
            kit.Cylinder(0.2f, 0.05f, s + new Vector3(0, 0.46f, 0), plank, segments: 14);
            for (int i = 0; i < 3; i++)
            {
                float a = i * MathF.Tau / 3f;
                kit.CylinderBetween(s + new Vector3(MathF.Cos(a) * 0.14f, 0, MathF.Sin(a) * 0.14f), s + new Vector3(MathF.Cos(a) * 0.08f, 0.44f, MathF.Sin(a) * 0.08f), 0.025f, plankDark, 6);
            }
        }
        kit.Box(new Vector3(2.0f, 0.012f, 1.4f), new Vector3(0.3f, 0.03f, -0.1f), rug);

        // Caixa das munições (ao lado da zona de recarga).
        var crate = new Vector3(2.25f, 0, -1.85f);
        kit.Box(new Vector3(0.9f, 0.5f, 0.6f), crate + new Vector3(0, 0.25f, 0), olive);
        kit.Box(new Vector3(0.95f, 0.06f, 0.65f), crate + new Vector3(0, 0.53f, 0), olive);
        foreach (float x in new[] { -0.3f, 0.3f }) kit.Box(new Vector3(0.05f, 0.52f, 0.62f), crate + new Vector3(x, 0.26f, 0), metal);
        for (int i = 0; i < 3; i++) kit.Box(new Vector3(0.18f, 0.1f, 0.12f), crate + new Vector3(-0.25f + i * 0.22f, 0.61f, 0.05f * (i - 1)), red);
        // Prateleira com mais caixas por cima.
        kit.Box(new Vector3(1.2f, 0.05f, 0.3f), new Vector3(2.1f, 1.45f, -hd + 0.32f), plankDark);
        for (int i = 0; i < 4; i++) kit.Box(new Vector3(0.18f, 0.12f, 0.14f), new Vector3(1.7f + i * 0.26f, 1.535f, -hd + 0.32f), i % 2 == 0 ? red : olive);

        // Cabide das espingardas na parede direita.
        foreach (float y in new[] { 1.05f, 1.7f }) kit.Box(new Vector3(0.06f, 0.1f, 1.4f), new Vector3(hw - LogR - 0.05f, y, 0.7f), plankDark);
        foreach (float z in new[] { 0.35f, 0.75f, 1.15f })
        {
            var basis = new Basis(Vector3.Back, 0.08f);
            kit.Box(new Vector3(0.05f, 0.4f, 0.09f), new Vector3(hw - LogR - 0.13f, 0.75f, z), plank, basis);
            kit.Cylinder(0.016f, 0.8f, new Vector3(hw - LogR - 0.1f, 1.35f, z), metal, basis, 8);
        }

        // Lanterna pendurada na viga do meio.
        var lamp = new Vector3(0, 2.2f, 0.25f);
        kit.Cylinder(0.008f, Cabin.WallHeight - lamp.Y - 0.12f, new Vector3(0, (Cabin.WallHeight + lamp.Y + 0.12f) / 2f, lamp.Z), metal, segments: 4);
        kit.Box(new Vector3(0.18f, 0.03f, 0.18f), lamp + new Vector3(0, 0.13f, 0), metal);
        kit.Box(new Vector3(0.18f, 0.03f, 0.18f), lamp - new Vector3(0, 0.13f, 0), metal);
        kit.Box(new Vector3(0.13f, 0.22f, 0.13f), lamp, MeshKit.Glow(new Color(1f, 0.8f, 0.45f), 3f));

        // ---------- Lá fora: lenha, cepo com machado, barril, lanterna do alpendre ----------
        for (int layer = 0; layer < 4; layer++)
            for (int i = 0; i < 14 - layer % 2; i++)
            {
                float z = -1.45f + i * 0.22f + (layer % 2) * 0.11f, y = 0.11f + layer * 0.19f;
                Vector3 a = new(-3.45f, y, z), b = new(-3.98f, y, z);
                kit.CylinderBetween(a, b, 0.1f, log, 8);
                var bx = MeshKit.AlignY(Vector3.Right);
                kit.Cylinder(0.092f, 0.012f, a + new Vector3(0.005f, 0, 0), logEnd, bx, 8);
                kit.Cylinder(0.092f, 0.012f, b - new Vector3(0.005f, 0, 0), logEnd, bx, 8);
            }
        foreach (float z in new[] { -1.62f, 1.62f }) kit.Box(new Vector3(0.6f, 0.9f, 0.08f), new Vector3(-3.71f, 0.45f, z), plankDark);
        var block = new Vector3(-4.4f, 0, 3.3f);
        kit.Cylinder(0.3f, 0.5f, block + new Vector3(0, 0.25f, 0), log, segments: 12);
        kit.Cylinder(0.28f, 0.02f, block + new Vector3(0, 0.5f, 0), logEnd, segments: 12);
        kit.CylinderBetween(block + new Vector3(0.05f, 0.5f, 0), block + new Vector3(0.35f, 1.05f, 0.1f), 0.022f, plank, 6);
        kit.Box(new Vector3(0.05f, 0.14f, 0.2f), block + new Vector3(0.06f, 0.55f, 0.0f), metal, new Basis(Vector3.Back, -0.5f));
        var barrel = new Vector3(3.7f, 0, 2.0f);
        kit.Cylinder(0.33f, 0.9f, barrel + new Vector3(0, 0.45f, 0), plank, segments: 16, topRadius: 0.3f);
        foreach (float y in new[] { 0.15f, 0.75f }) kit.Cylinder(0.335f, 0.04f, barrel + new Vector3(0, y, 0), metal, segments: 16);
        kit.Cylinder(0.28f, 0.01f, barrel + new Vector3(0, 0.86f, 0), MeshKit.Plain(new Color(0.08f, 0.12f, 0.14f), 0.1f), segments: 16);
        var porchLamp = new Vector3(Cabin.PorchPostsLocal[1].X - 0.18f, 1.85f, Cabin.PorchPostsLocal[1].Y);
        kit.Box(new Vector3(0.14f, 0.2f, 0.14f), porchLamp, MeshKit.Glow(new Color(1f, 0.8f, 0.45f), 2.5f));
        kit.Box(new Vector3(0.18f, 0.03f, 0.18f), porchLamp + new Vector3(0, 0.12f, 0), metal);

        root.AddChild(kit.Build("Estrutura"));

        // ---------- Zona de recarga (marca no chão, sem sombra) ----------
        var zone = new MeshKit();
        var ringMat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = new Color(1f, 0.82f, 0.2f, 0.9f),
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        };
        var fillMat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = new Color(1f, 0.82f, 0.2f, 0.14f),
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        };
        var zc = new Vector3(Cabin.ReloadLocal.X, 0.035f, Cabin.ReloadLocal.Y);
        zone.Add(new TorusMesh { InnerRadius = Cabin.ReloadRadius - 0.07f, OuterRadius = Cabin.ReloadRadius, Rings = 48, RingSegments = 6 },
            new Transform3D(Basis.Identity.Scaled(new Vector3(1, 0.25f, 1)), zc), ringMat);
        zone.Add(MeshKit.CylMesh(Cabin.ReloadRadius - 0.07f, Cabin.ReloadRadius - 0.07f, 0.004f, 40), new Transform3D(Basis.Identity, zc), fillMat);
        root.AddChild(zone.Build("ZonaRecarga", shadows: false));
        var label = new Label3D
        {
            Name = "EtiquetaMunicoes",
            Text = "MUNIÇÕES",
            FontSize = 40,
            OutlineSize = 10,
            PixelSize = 0.004f,
            Modulate = new Color(1f, 0.85f, 0.3f),
            Position = crate + new Vector3(0, 0.3f, 0.315f),
            Shaded = false,
        };
        root.AddChild(label);

        // ---------- Porta (roda na dobradiça) ----------
        var door = new CabinDoor { Name = "Porta", Position = new Vector3(-dx, 0, hd), HalfWidth = dx };
        var dk = new MeshKit();
        int boards = 5;
        float bw = 2 * dx / boards;
        for (int i = 0; i < boards; i++)
            dk.Box(new Vector3(bw - 0.01f, dh - 0.04f, 0.06f), new Vector3(bw * (i + 0.5f), dh / 2f, 0), i % 2 == 0 ? plank : plankDark);
        foreach (float y in new[] { 0.35f, dh - 0.35f }) dk.Box(new Vector3(2 * dx - 0.1f, 0.12f, 0.04f), new Vector3(dx, y, 0.05f), plankDark);
        dk.Box(new Vector3(0.1f, dh - 0.6f, 0.04f), new Vector3(dx, dh / 2f, 0.05f), plankDark, new Basis(Vector3.Back, 0.5f));
        dk.Cylinder(0.025f, 0.12f, new Vector3(2 * dx - 0.15f, 1.0f, 0.09f), metal, MeshKit.AlignY(Vector3.Back), 8);
        door.AddChild(dk.Build("Folha"));
        root.AddChild(door);

        // ---------- Luzes ----------
        root.AddChild(new LightFlicker { Name = "LuzLareira", Position = new Vector3(-2.35f, 0.5f, -1.15f), LightColor = new Color(1f, 0.55f, 0.25f), OmniRange = 3.5f, BaseEnergy = 0.8f, Amount = 0.25f, ShadowEnabled = false });
        root.AddChild(new LightFlicker { Name = "LuzLanterna", Position = lamp + new Vector3(0, -0.15f, 0), LightColor = new Color(1f, 0.8f, 0.55f), OmniRange = 6f, BaseEnergy = 0.9f, Amount = 0.04f, ShadowEnabled = false });
        root.AddChild(new LightFlicker { Name = "LuzAlpendre", Position = porchLamp + new Vector3(0, -0.1f, 0.15f), LightColor = new Color(1f, 0.8f, 0.55f), OmniRange = 6f, BaseEnergy = 0.6f, Amount = 0.04f, ShadowEnabled = false });

        AddPath(map, root);
        return root;
    }

    /// <summary>Caminho de pedras do alpendre para o prado (modelos RockPath do pack de natureza).</summary>
    private static void AddPath(WorldMap map, Node3D root)
    {
        var c = map.Cabin;
        string[] models = { "RockPath_Round_Small_1", "RockPath_Round_Small_2", "RockPath_Round_Small_3" };
        var byModel = new Dictionary<string, List<Transform3D>>();
        var rng = new Random(map.Seed ^ 0x51ab);
        for (float z = Cabin.HalfDepth + Cabin.PorchDepth + 0.9f; z < 11.5f; z += 0.85f)
        {
            string m = models[rng.Next(models.Length)];
            var mesh = MapBuilder.LoadMergedMesh(m);
            float s = 0.75f / MathF.Max(0.05f, mesh.GetAabb().Size.X);
            var p = c.Center + new Vector2(MathF.Sin(z * 0.45f) * 0.35f + (float)(rng.NextDouble() - 0.5) * 0.25f, z);
            var basis = new Basis(Vector3.Up, (float)rng.NextDouble() * MathF.Tau).Scaled(Vector3.One * s);
            var world = new Vector3(p.X, map.HeightAt(p) - 0.03f, p.Y);
            if (!byModel.TryGetValue(m, out var list)) byModel[m] = list = new List<Transform3D>();
            list.Add(new Transform3D(basis, world - root.Position));
        }
        foreach (var (m, list) in byModel)
        {
            var mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = MapBuilder.LoadMergedMesh(m), InstanceCount = list.Count };
            for (int i = 0; i < list.Count; i++) mm.SetInstanceTransform(i, list[i]);
            root.AddChild(new MultiMeshInstance3D { Name = "Caminho_" + m, Multimesh = mm, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        }
    }
}
