using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;

public static class Mesh3mf
{
    // Lê um .model do 3MF, aplica a transformação 3x4 (coluna 3MF: m00 m01 m02 m10 ... m32),
    // simplifica por agrupamento de vértices numa grelha e escreve um binário:
    // int nv, float[nv*3], int nt, int[nt*3]. Devolve um resumo.
    public static string Convert(string modelPath, string transform, double cell, string outPath)
    {
        var inv = CultureInfo.InvariantCulture;
        var t = Array.ConvertAll(transform.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries), s => double.Parse(s, inv));
        var vx = new List<double>(); var vy = new List<double>(); var vz = new List<double>();
        var tris = new List<int>();
        using (var r = XmlReader.Create(modelPath))
        {
            while (r.Read())
            {
                if (r.NodeType != XmlNodeType.Element) continue;
                if (r.LocalName == "vertex")
                {
                    double x = double.Parse(r.GetAttribute("x"), inv), y = double.Parse(r.GetAttribute("y"), inv), z = double.Parse(r.GetAttribute("z"), inv);
                    // 3MF: p' = (x y z 1) * M, M em linhas de 3: [m00 m01 m02; m10 m11 m12; m20 m21 m22; m30 m31 m32]
                    vx.Add(x * t[0] + y * t[3] + z * t[6] + t[9]);
                    vy.Add(x * t[1] + y * t[4] + z * t[7] + t[10]);
                    vz.Add(x * t[2] + y * t[5] + z * t[8] + t[11]);
                }
                else if (r.LocalName == "triangle")
                {
                    tris.Add(int.Parse(r.GetAttribute("v1"), inv));
                    tris.Add(int.Parse(r.GetAttribute("v2"), inv));
                    tris.Add(int.Parse(r.GetAttribute("v3"), inv));
                }
            }
        }
        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
        for (int i = 0; i < vx.Count; i++)
        {
            minX = Math.Min(minX, vx[i]); maxX = Math.Max(maxX, vx[i]);
            minY = Math.Min(minY, vy[i]); maxY = Math.Max(maxY, vy[i]);
            minZ = Math.Min(minZ, vz[i]); maxZ = Math.Max(maxZ, vz[i]);
        }
        // Agrupamento: cada célula da grelha vira um vértice (média das posições).
        var cellOf = new Dictionary<long, int>();
        var map = new int[vx.Count];
        var sx = new List<double>(); var sy = new List<double>(); var sz = new List<double>(); var cnt = new List<int>();
        for (int i = 0; i < vx.Count; i++)
        {
            long cx = (long)Math.Floor((vx[i] - minX) / cell), cy = (long)Math.Floor((vy[i] - minY) / cell), cz = (long)Math.Floor((vz[i] - minZ) / cell);
            long key = (cx * 4096 + cy) * 4096 + cz;
            int id;
            if (!cellOf.TryGetValue(key, out id)) { id = sx.Count; cellOf[key] = id; sx.Add(0); sy.Add(0); sz.Add(0); cnt.Add(0); }
            sx[id] += vx[i]; sy[id] += vy[i]; sz[id] += vz[i]; cnt[id]++;
            map[i] = id;
        }
        var outTris = new List<int>();
        var seen = new HashSet<string>();
        for (int i = 0; i < tris.Count; i += 3)
        {
            int a = map[tris[i]], b = map[tris[i + 1]], c = map[tris[i + 2]];
            if (a == b || b == c || a == c) continue;
            int lo = Math.Min(a, Math.Min(b, c)), hi = Math.Max(a, Math.Max(b, c)), mid = a + b + c - lo - hi;
            if (!seen.Add(lo + "," + mid + "," + hi)) continue;
            outTris.Add(a); outTris.Add(b); outTris.Add(c);
        }
        using (var w = new BinaryWriter(File.Create(outPath)))
        {
            w.Write(sx.Count);
            for (int i = 0; i < sx.Count; i++) { w.Write((float)(sx[i] / cnt[i])); w.Write((float)(sy[i] / cnt[i])); w.Write((float)(sz[i] / cnt[i])); }
            w.Write(outTris.Count / 3);
            foreach (var k in outTris) w.Write(k);
        }
        return string.Format(inv, "orig v={0} t={1}; out v={2} t={3}; bounds x[{4:0.0},{5:0.0}] y[{6:0.0},{7:0.0}] z[{8:0.0},{9:0.0}]",
            vx.Count, tris.Count / 3, sx.Count, outTris.Count / 3, minX, maxX, minY, maxY, minZ, maxZ);
    }
}
