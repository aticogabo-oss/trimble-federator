namespace TrimbleFederatorAgent.Services.Cad;

public sealed record MeshBody(double[] Vertices, int[] Triangles, bool Closed, int HolesFilled);

/// <summary>
/// Limpieza de mallas antes de pasarlas a AutoCAD para convertirlas en 3D Solid:
/// quita triángulos degenerados y caras dobles, separa cuerpos sueltos y tapa agujeros planos
/// (por ejemplo, los extremos abiertos de una tubería).
/// </summary>
public static class MeshTools
{
    public static List<MeshBody> PrepareBodies(MeshItem item, int maxHoleEdges = 4096)
    {
        var verts = item.Vertices;
        var diag = Diagonal(verts);
        if (diag <= 0) return [];

        var areaEps = diag * diag * 1e-14;
        var clean = new List<int>(item.Triangles.Length);
        var faceKeys = new Dictionary<(int, int, int), (int Count, int Sign, int Index)>();

        for (int t = 0; t < item.Triangles.Length; t += 3)
        {
            int a = item.Triangles[t], b = item.Triangles[t + 1], c = item.Triangles[t + 2];
            if (a == b || b == c || a == c) continue;
            if (TriangleArea2(verts, a, b, c) <= areaEps) continue;

            var key = SortedKey(a, b, c, out var sign);
            if (faceKeys.TryGetValue(key, out var prev))
            {
                // Misma cara repetida: si viene con la orientación opuesta es una cara interior doble.
                faceKeys[key] = (prev.Count + 1, prev.Sign == sign ? prev.Sign : 0, prev.Index);
                continue;
            }
            faceKeys[key] = (1, sign, clean.Count);
            clean.Add(a); clean.Add(b); clean.Add(c);
        }

        if (faceKeys.Values.Any(v => v.Sign == 0))
        {
            var drop = new HashSet<int>(faceKeys.Values.Where(v => v.Sign == 0).Select(v => v.Index));
            var filtered = new List<int>(clean.Count);
            for (int t = 0; t < clean.Count; t += 3)
            {
                if (drop.Contains(t)) continue;
                filtered.Add(clean[t]); filtered.Add(clean[t + 1]); filtered.Add(clean[t + 2]);
            }
            clean = filtered;
        }

        if (clean.Count == 0) return [];

        // Cuerpos conectados (union-find por vértices compartidos)
        var parent = new int[item.VertexCount];
        for (int i = 0; i < parent.Length; i++) parent[i] = i;
        for (int t = 0; t < clean.Count; t += 3)
        {
            Union(parent, clean[t], clean[t + 1]);
            Union(parent, clean[t], clean[t + 2]);
        }

        var groups = new Dictionary<int, List<int>>();
        for (int t = 0; t < clean.Count; t += 3)
        {
            var root = Find(parent, clean[t]);
            if (!groups.TryGetValue(root, out var list))
            {
                list = [];
                groups[root] = list;
            }
            list.Add(t);
        }

        var bodies = new List<MeshBody>(groups.Count);
        foreach (var triStarts in groups.Values)
        {
            var remap = new Dictionary<int, int>();
            var bv = new List<double>();
            var bt = new List<int>(triStarts.Count * 3);
            foreach (var t in triStarts)
            {
                for (int k = 0; k < 3; k++)
                {
                    var vi = clean[t + k];
                    if (!remap.TryGetValue(vi, out var ni))
                    {
                        ni = bv.Count / 3;
                        remap[vi] = ni;
                        bv.Add(verts[vi * 3]); bv.Add(verts[vi * 3 + 1]); bv.Add(verts[vi * 3 + 2]);
                    }
                    bt.Add(ni);
                }
            }

            var filled = FillPlanarHoles(bv, bt, maxHoleEdges);
            var closed = IsClosed(bt);
            bodies.Add(new MeshBody(bv.ToArray(), bt.ToArray(), closed, filled));
        }

        return bodies;
    }

    private static int FillPlanarHoles(List<double> v, List<int> t, int maxHoleEdges)
    {
        var edgeUse = new Dictionary<(int, int), int>();
        for (int i = 0; i < t.Count; i += 3)
        {
            for (int k = 0; k < 3; k++)
            {
                int a = t[i + k], b = t[i + (k + 1) % 3];
                var key = a < b ? (a, b) : (b, a);
                edgeUse[key] = edgeUse.TryGetValue(key, out var n) ? n + 1 : 1;
            }
        }

        // Aristas de borde con la dirección que tienen en su triángulo
        var outgoing = new Dictionary<int, List<int>>();
        int boundaryCount = 0;
        for (int i = 0; i < t.Count; i += 3)
        {
            for (int k = 0; k < 3; k++)
            {
                int a = t[i + k], b = t[i + (k + 1) % 3];
                var key = a < b ? (a, b) : (b, a);
                if (edgeUse[key] != 1) continue;
                if (!outgoing.TryGetValue(a, out var list))
                {
                    list = [];
                    outgoing[a] = list;
                }
                list.Add(b);
                boundaryCount++;
            }
        }

        if (boundaryCount == 0 || boundaryCount > maxHoleEdges) return 0;

        int filled = 0;
        var used = new HashSet<(int, int)>();
        foreach (var start in outgoing.Keys.ToList())
        {
            foreach (var firstNext in outgoing[start])
            {
                if (used.Contains((start, firstNext))) continue;

                var loop = new List<int> { start };
                var cur = firstNext;
                used.Add((start, firstNext));
                bool ok = false;
                int guard = 0;
                while (guard++ < maxHoleEdges)
                {
                    if (cur == start) { ok = true; break; }
                    loop.Add(cur);
                    if (!outgoing.TryGetValue(cur, out var nexts)) break;
                    int next = -1;
                    foreach (var n in nexts)
                    {
                        if (!used.Contains((cur, n))) { next = n; break; }
                    }
                    if (next < 0) break;
                    used.Add((cur, next));
                    cur = next;
                }

                if (!ok || loop.Count < 3) continue;
                if (!IsPlanar(v, loop)) continue;

                // Tapa en abanico desde el centroide; orientación opuesta a la arista de borde.
                double cx = 0, cy = 0, cz = 0;
                foreach (var vi in loop)
                {
                    cx += v[vi * 3]; cy += v[vi * 3 + 1]; cz += v[vi * 3 + 2];
                }
                cx /= loop.Count; cy /= loop.Count; cz /= loop.Count;
                var ci = v.Count / 3;
                v.Add(cx); v.Add(cy); v.Add(cz);

                for (int i = 0; i < loop.Count; i++)
                {
                    int a = loop[i], b = loop[(i + 1) % loop.Count];
                    t.Add(b); t.Add(a); t.Add(ci);
                }
                filled++;
            }
        }

        return filled;
    }

    private static bool IsPlanar(List<double> v, List<int> loop)
    {
        // Normal de Newell y desviación máxima respecto al plano medio
        double nx = 0, ny = 0, nz = 0, cx = 0, cy = 0, cz = 0;
        for (int i = 0; i < loop.Count; i++)
        {
            int a = loop[i] * 3, b = loop[(i + 1) % loop.Count] * 3;
            nx += (v[a + 1] - v[b + 1]) * (v[a + 2] + v[b + 2]);
            ny += (v[a + 2] - v[b + 2]) * (v[a] + v[b]);
            nz += (v[a] - v[b]) * (v[a + 1] + v[b + 1]);
            cx += v[a]; cy += v[a + 1]; cz += v[a + 2];
        }
        var len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
        if (len <= 0) return false;
        nx /= len; ny /= len; nz /= len;
        cx /= loop.Count; cy /= loop.Count; cz /= loop.Count;

        double maxDev = 0, extent = 0;
        foreach (var vi in loop)
        {
            var dx = v[vi * 3] - cx; var dy = v[vi * 3 + 1] - cy; var dz = v[vi * 3 + 2] - cz;
            maxDev = Math.Max(maxDev, Math.Abs(dx * nx + dy * ny + dz * nz));
            extent = Math.Max(extent, Math.Sqrt(dx * dx + dy * dy + dz * dz));
        }
        return extent > 0 && maxDev <= extent * 0.02;
    }

    public static bool IsClosed(IReadOnlyList<int> t)
    {
        var edgeUse = new Dictionary<(int, int), int>();
        for (int i = 0; i < t.Count; i += 3)
        {
            for (int k = 0; k < 3; k++)
            {
                int a = t[i + k], b = t[i + (k + 1) % 3];
                var key = a < b ? (a, b) : (b, a);
                edgeUse[key] = edgeUse.TryGetValue(key, out var n) ? n + 1 : 1;
            }
        }
        return edgeUse.Count > 0 && edgeUse.Values.All(n => n == 2);
    }

    private static (int, int, int) SortedKey(int a, int b, int c, out int sign)
    {
        // sign: paridad de la permutación (orientación)
        int x = a, y = b, z = c;
        sign = 1;
        if (x > y) { (x, y) = (y, x); sign = -sign; }
        if (y > z) { (y, z) = (z, y); sign = -sign; }
        if (x > y) { (x, y) = (y, x); sign = -sign; }
        return (x, y, z);
    }

    private static double TriangleArea2(double[] v, int a, int b, int c)
    {
        double ux = v[b * 3] - v[a * 3], uy = v[b * 3 + 1] - v[a * 3 + 1], uz = v[b * 3 + 2] - v[a * 3 + 2];
        double wx = v[c * 3] - v[a * 3], wy = v[c * 3 + 1] - v[a * 3 + 1], wz = v[c * 3 + 2] - v[a * 3 + 2];
        double cx = uy * wz - uz * wy, cy = uz * wx - ux * wz, cz = ux * wy - uy * wx;
        return cx * cx + cy * cy + cz * cz;
    }

    public static double Diagonal(double[] v)
    {
        if (v.Length < 3) return 0;
        double minX = v[0], minY = v[1], minZ = v[2], maxX = v[0], maxY = v[1], maxZ = v[2];
        for (int i = 3; i < v.Length; i += 3)
        {
            minX = Math.Min(minX, v[i]); maxX = Math.Max(maxX, v[i]);
            minY = Math.Min(minY, v[i + 1]); maxY = Math.Max(maxY, v[i + 1]);
            minZ = Math.Min(minZ, v[i + 2]); maxZ = Math.Max(maxZ, v[i + 2]);
        }
        var dx = maxX - minX; var dy = maxY - minY; var dz = maxZ - minZ;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    private static int Find(int[] p, int x)
    {
        while (p[x] != x)
        {
            p[x] = p[p[x]];
            x = p[x];
        }
        return x;
    }

    private static void Union(int[] p, int a, int b)
    {
        a = Find(p, a);
        b = Find(p, b);
        if (a != b) p[a] = b;
    }
}
