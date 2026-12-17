using Clipper2Lib;

namespace TrimbleFederatorAgent.Services.Cad;

public sealed record ViewDef(string Key, string Label, double[] Eye, double[] U, double[] V);

public sealed class ProjectedLayerPaths
{
    public List<List<(double X, double Y)>> Visible { get; } = [];
    public List<List<(double X, double Y)>> Hidden { get; } = [];
}

public sealed class ProjectedView
{
    public required ViewDef View { get; init; }
    // Coordenadas locales de la vista (u, v) con el punto base restado.
    public Dictionary<string, ProjectedLayerPaths> ByModel { get; } = new(StringComparer.OrdinalIgnoreCase);
    public double MinU = double.MaxValue, MinV = double.MaxValue, MaxU = double.MinValue, MaxV = double.MinValue;
    public int VisibleSegments;
    public int HiddenSegments;

    public void Grow(double u, double v)
    {
        if (u < MinU) MinU = u;
        if (u > MaxU) MaxU = u;
        if (v < MinV) MinV = v;
        if (v > MaxV) MaxV = v;
    }

    public bool IsEmpty => MinU > MaxU;
}

/// <summary>
/// Equivalente a FLATSHOT de AutoCAD: proyecta el modelo sobre un plano de vista y elimina
/// líneas ocultas. Dibuja siluetas, aristas vivas (&gt;30°) y bordes visibles de cada objeto,
/// recortados por la huella de los objetos que están delante (Clipper2).
/// La oclusión se resuelve por objeto (orden por profundidad), como aproximación al flatshot.
/// </summary>
public static class FlatshotService
{
    private const double CreaseCos = 0.866; // 30°

    public static readonly IReadOnlyList<ViewDef> Views =
    [
        new("planta", "PLANTA", [0, 0, 1], [1, 0, 0], [0, 1, 0]),
        new("frontal", "ELEVACION FRONTAL (SUR)", [0, -1, 0], [1, 0, 0], [0, 0, 1]),
        new("posterior", "ELEVACION POSTERIOR (NORTE)", [0, 1, 0], [-1, 0, 0], [0, 0, 1]),
        new("izquierda", "ELEVACION IZQUIERDA (OESTE)", [-1, 0, 0], [0, -1, 0], [0, 0, 1]),
        new("derecha", "ELEVACION DERECHA (ESTE)", [1, 0, 0], [0, 1, 0], [0, 0, 1]),
        Iso("iso_se", "ISOMETRICA SE", 1, -1),
        Iso("iso_so", "ISOMETRICA SO", -1, -1),
        Iso("iso_ne", "ISOMETRICA NE", 1, 1),
        Iso("iso_no", "ISOMETRICA NO", -1, 1)
    ];

    private static ViewDef Iso(string key, string label, double sx, double sy)
    {
        var e = Normalize([sx, sy, 1]);
        var u = Normalize([-sy, sx, 0]);
        var v = Normalize(Cross(e, u));
        return new ViewDef(key, label, e, u, v);
    }

    public static ViewDef? Find(string key) =>
        Views.FirstOrDefault(v => string.Equals(v.Key, key, StringComparison.OrdinalIgnoreCase));

    private sealed class ItemProjection
    {
        public required string Model;
        public required PathsD Footprint;
        public required PathsD Edges;
        public double MaxDepth;
        public double MinU, MinV, MaxU, MaxV;
    }

    public static ProjectedView Project(
        MeshScene scene,
        ViewDef view,
        bool includeHidden,
        (double X, double Y, double Z) basePt,
        Action<int, int>? progress = null,
        CancellationToken ct = default)
    {
        var result = new ProjectedView { View = view };
        var projections = new List<ItemProjection>(scene.Items.Count);

        var b = scene.Bounds();
        var extent = Math.Max(Math.Max(b.MaxX - b.MinX, b.MaxY - b.MinY), Math.Max(b.MaxZ - b.MinZ, 1e-6));
        var precision = (int)Math.Clamp(Math.Floor(12 - Math.Log10(Math.Max(extent, 1e-6))), 0, 8);

        for (int i = 0; i < scene.Items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (i % 200 == 0) progress?.Invoke(i, scene.Items.Count * 2);
            var p = ProjectItem(scene.Items[i], view, basePt, precision);
            if (p != null) projections.Add(p);
        }

        // Más cerca del observador primero
        projections.Sort((a, c) => c.MaxDepth.CompareTo(a.MaxDepth));

        // Rejilla espacial para encontrar rápido qué objetos ya procesados pueden tapar a cada uno
        double gMinU = projections.Count > 0 ? projections.Min(p => p.MinU) : 0;
        double gMinV = projections.Count > 0 ? projections.Min(p => p.MinV) : 0;
        double gMaxU = projections.Count > 0 ? projections.Max(p => p.MaxU) : 1;
        double gMaxV = projections.Count > 0 ? projections.Max(p => p.MaxV) : 1;
        const int gridN = 128;
        var cellU = Math.Max((gMaxU - gMinU) / gridN, 1e-9);
        var cellV = Math.Max((gMaxV - gMinV) / gridN, 1e-9);
        var grid = new List<int>?[gridN * gridN];
        var stamp = new int[projections.Count];
        int stampId = 0;

        for (int i = 0; i < projections.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (i % 200 == 0) progress?.Invoke(scene.Items.Count + i, scene.Items.Count * 2);
            var p = projections[i];

            int cu0 = Math.Clamp((int)((p.MinU - gMinU) / cellU), 0, gridN - 1);
            int cu1 = Math.Clamp((int)((p.MaxU - gMinU) / cellU), 0, gridN - 1);
            int cv0 = Math.Clamp((int)((p.MinV - gMinV) / cellV), 0, gridN - 1);
            int cv1 = Math.Clamp((int)((p.MaxV - gMinV) / cellV), 0, gridN - 1);

            stampId++;
            var occluders = new PathsD();
            for (int cu = cu0; cu <= cu1; cu++)
            {
                for (int cv = cv0; cv <= cv1; cv++)
                {
                    var cell = grid[cv * gridN + cu];
                    if (cell == null) continue;
                    foreach (var j in cell)
                    {
                        if (stamp[j] == stampId) continue;
                        stamp[j] = stampId;
                        var q = projections[j];
                        if (q.MaxU < p.MinU || q.MinU > p.MaxU || q.MaxV < p.MinV || q.MinV > p.MaxV) continue;
                        occluders.AddRange(q.Footprint);
                    }
                }
            }

            var layer = result.ByModel.TryGetValue(p.Model, out var lp) ? lp : (result.ByModel[p.Model] = new ProjectedLayerPaths());

            if (occluders.Count == 0)
            {
                AddPaths(result, lp: layer.Visible, p.Edges, visible: true);
            }
            else
            {
                var visible = ClipOpen(p.Edges, occluders, ClipType.Difference, precision);
                AddPaths(result, layer.Visible, visible, visible: true);
                if (includeHidden)
                {
                    var hidden = ClipOpen(p.Edges, occluders, ClipType.Intersection, precision);
                    AddPaths(result, layer.Hidden, hidden, visible: false);
                }
            }

            if (p.Footprint.Count > 0)
            {
                for (int cu = cu0; cu <= cu1; cu++)
                {
                    for (int cv = cv0; cv <= cv1; cv++)
                    {
                        var idx = cv * gridN + cu;
                        (grid[idx] ??= []).Add(i);
                    }
                }
            }
        }

        progress?.Invoke(scene.Items.Count * 2, scene.Items.Count * 2);
        return result;
    }

    private static void AddPaths(ProjectedView view, List<List<(double X, double Y)>> lp, PathsD paths, bool visible)
    {
        foreach (var path in paths)
        {
            if (path.Count < 2) continue;
            var list = new List<(double X, double Y)>(path.Count);
            foreach (var pt in path)
            {
                list.Add((pt.x, pt.y));
                view.Grow(pt.x, pt.y);
            }
            lp.Add(list);
            if (visible) view.VisibleSegments += path.Count - 1;
            else view.HiddenSegments += path.Count - 1;
        }
    }

    private static PathsD ClipOpen(PathsD open, PathsD clip, ClipType type, int precision)
    {
        var c = new ClipperD(precision);
        c.AddOpenSubject(open);
        c.AddClip(clip);
        var closed = new PathsD();
        var result = new PathsD();
        c.Execute(type, FillRule.NonZero, closed, result);
        return result;
    }

    private static ItemProjection? ProjectItem(MeshItem item, ViewDef view, (double X, double Y, double Z) bp, int precision)
    {
        int nv = item.VertexCount;
        int nt = item.TriangleCount;
        if (nv < 3 || nt < 1) return null;

        var e = view.Eye; var U = view.U; var V = view.V;
        var pu = new double[nv];
        var pv = new double[nv];
        double maxDepth = double.MinValue;
        double minU = double.MaxValue, minV = double.MaxValue, maxU = double.MinValue, maxV = double.MinValue;

        for (int i = 0; i < nv; i++)
        {
            var x = item.Vertices[i * 3] - bp.X;
            var y = item.Vertices[i * 3 + 1] - bp.Y;
            var z = item.Vertices[i * 3 + 2] - bp.Z;
            pu[i] = x * U[0] + y * U[1] + z * U[2];
            pv[i] = x * V[0] + y * V[1] + z * V[2];
            var d = x * e[0] + y * e[1] + z * e[2];
            if (d > maxDepth) maxDepth = d;
            if (pu[i] < minU) minU = pu[i];
            if (pu[i] > maxU) maxU = pu[i];
            if (pv[i] < minV) minV = pv[i];
            if (pv[i] > maxV) maxV = pv[i];
        }

        var size = Math.Max(maxU - minU, maxV - minV);
        var areaEps = Math.Max(size * size * 1e-10, 1e-18);

        // Normales de cara (3D) y orientación respecto al observador
        var front = new sbyte[nt]; // 1 frente, -1 espalda, 0 de canto
        var nx = new double[nt]; var ny = new double[nt]; var nz = new double[nt];
        var tris = new PathsD(nt);

        for (int t = 0; t < nt; t++)
        {
            int a = item.Triangles[t * 3], c = item.Triangles[t * 3 + 1], d = item.Triangles[t * 3 + 2];
            double ux = item.Vertices[c * 3] - item.Vertices[a * 3];
            double uy = item.Vertices[c * 3 + 1] - item.Vertices[a * 3 + 1];
            double uz = item.Vertices[c * 3 + 2] - item.Vertices[a * 3 + 2];
            double wx = item.Vertices[d * 3] - item.Vertices[a * 3];
            double wy = item.Vertices[d * 3 + 1] - item.Vertices[a * 3 + 1];
            double wz = item.Vertices[d * 3 + 2] - item.Vertices[a * 3 + 2];
            double cx = uy * wz - uz * wy, cy = uz * wx - ux * wz, cz = ux * wy - uy * wx;
            var len = Math.Sqrt(cx * cx + cy * cy + cz * cz);
            if (len > 0) { cx /= len; cy /= len; cz /= len; }
            nx[t] = cx; ny[t] = cy; nz[t] = cz;
            var dot = cx * e[0] + cy * e[1] + cz * e[2];
            front[t] = (sbyte)(dot > 1e-4 ? 1 : dot < -1e-4 ? -1 : 0);

            // Huella: todos los triángulos con área proyectada, orientados en sentido antihorario
            var area2 = (pu[c] - pu[a]) * (pv[d] - pv[a]) - (pu[d] - pu[a]) * (pv[c] - pv[a]);
            if (Math.Abs(area2) > areaEps)
            {
                var tri = area2 > 0
                    ? new PathD { new PointD(pu[a], pv[a]), new PointD(pu[c], pv[c]), new PointD(pu[d], pv[d]) }
                    : new PathD { new PointD(pu[a], pv[a]), new PointD(pu[d], pv[d]), new PointD(pu[c], pv[c]) };
                tris.Add(tri);
            }
        }

        var footprint = tris.Count > 0 ? Clipper.Union(tris, null, FillRule.NonZero, precision) : new PathsD();

        // Aristas visibles candidatas: siluetas, aristas vivas y bordes de caras de frente
        var edgeFaces = new Dictionary<long, (int F1, int F2, int Count)>(nt * 2);
        for (int t = 0; t < nt; t++)
        {
            for (int k = 0; k < 3; k++)
            {
                int a = item.Triangles[t * 3 + k], c = item.Triangles[t * 3 + (k + 1) % 3];
                var key = a < c ? ((long)a << 32) | (uint)c : ((long)c << 32) | (uint)a;
                if (edgeFaces.TryGetValue(key, out var ef))
                    edgeFaces[key] = (ef.F1, ef.Count == 1 ? t : ef.F2, ef.Count + 1);
                else
                    edgeFaces[key] = (t, -1, 1);
            }
        }

        var segments = new List<(int A, int B)>();
        foreach (var (key, ef) in edgeFaces)
        {
            bool keep;
            if (ef.Count == 1)
            {
                keep = front[ef.F1] >= 0;
            }
            else if (ef.Count == 2)
            {
                var f1 = front[ef.F1] > 0;
                var f2 = front[ef.F2] > 0;
                if (f1 != f2) keep = true; // silueta
                else if (!f1) keep = false;
                else
                {
                    var cos = nx[ef.F1] * nx[ef.F2] + ny[ef.F1] * ny[ef.F2] + nz[ef.F1] * nz[ef.F2];
                    keep = cos < CreaseCos; // arista viva
                }
            }
            else
            {
                keep = front[ef.F1] > 0 || (ef.F2 >= 0 && front[ef.F2] > 0);
            }

            if (!keep) continue;
            int va = (int)(key >> 32), vb = (int)(key & 0xffffffff);
            var du = pu[va] - pu[vb]; var dv = pv[va] - pv[vb];
            if (du * du + dv * dv <= areaEps) continue; // se proyecta como punto
            segments.Add((va, vb));
        }

        var edges = ChainSegments(segments, pu, pv);
        if (edges.Count == 0 && footprint.Count == 0) return null;

        return new ItemProjection
        {
            Model = item.Model,
            Footprint = footprint,
            Edges = edges,
            MaxDepth = maxDepth,
            MinU = minU, MinV = minV, MaxU = maxU, MaxV = maxV
        };
    }

    /// <summary>Une segmentos sueltos en polilíneas para reducir el número de entidades.</summary>
    private static PathsD ChainSegments(List<(int A, int B)> segs, double[] pu, double[] pv)
    {
        var result = new PathsD();
        if (segs.Count == 0) return result;

        var adj = new Dictionary<int, List<int>>();
        for (int i = 0; i < segs.Count; i++)
        {
            (adj.TryGetValue(segs[i].A, out var la) ? la : adj[segs[i].A] = []).Add(i);
            (adj.TryGetValue(segs[i].B, out var lb) ? lb : adj[segs[i].B] = []).Add(i);
        }

        var used = new bool[segs.Count];

        int NextSeg(int vertex)
        {
            foreach (var s in adj[vertex])
                if (!used[s]) return s;
            return -1;
        }

        // Empezar por extremos (vértices de grado impar) para formar cadenas largas
        var starts = adj.Where(kv => kv.Value.Count != 2).Select(kv => kv.Key).Concat(adj.Keys).ToList();
        foreach (var start in starts)
        {
            int s;
            while ((s = NextSeg(start)) >= 0)
            {
                var path = new PathD { new PointD(pu[start], pv[start]) };
                var cur = start;
                while (s >= 0)
                {
                    used[s] = true;
                    var next = segs[s].A == cur ? segs[s].B : segs[s].A;
                    path.Add(new PointD(pu[next], pv[next]));
                    cur = next;
                    // No seguir por vértices donde se cruzan varias aristas
                    s = adj[cur].Count == 2 ? NextSeg(cur) : -1;
                }
                result.Add(path);
            }
        }

        return result;
    }

    private static double[] Normalize(double[] v)
    {
        var l = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
        return [v[0] / l, v[1] / l, v[2] / l];
    }

    private static double[] Cross(double[] a, double[] b) =>
        [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
}
