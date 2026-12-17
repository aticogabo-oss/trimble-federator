namespace TrimbleFederatorAgent.Services.Cad;

public sealed record Solids3dDxfResult(
    string DxfPath,
    int Items,
    int Bodies,
    int ClosedBodies,
    int HolesFilled,
    int OversizedBodies,
    double BaseX,
    double BaseY,
    double BaseZ,
    IReadOnlyDictionary<string, string> LayerNames);

/// <summary>
/// Escribe cada cuerpo del modelo como polyface en un DXF R12, trasladado cerca del origen
/// (los sólidos ACIS pierden precisión con coordenadas UTM). AutoCAD lo convierte luego a 3D Solid
/// y lo devuelve a sus coordenadas reales.
/// </summary>
public static class Solids3dExporter
{
    private const int MaxPolyfaceCount = 32000;

    public static Solids3dDxfResult WriteDxf(MeshScene scene, string dxfPath, Action<int, int>? progress = null)
    {
        var b = scene.Bounds();
        var (baseX, baseY, baseZ) = RoundBase(b.MinX, b.MinY, b.MinZ, Math.Max(b.MaxX - b.MinX, b.MaxY - b.MinY));

        int bodies = 0, closed = 0, holes = 0, oversized = 0;
        using var dxf = new DxfR12Writer(dxfPath);

        for (int i = 0; i < scene.Items.Count; i++)
        {
            if (i % 200 == 0) progress?.Invoke(i, scene.Items.Count);
            var item = scene.Items[i];
            var layer = dxf.Layer(LayerName(item.Model), DxfR12Writer.NearestAci(item.R, item.G, item.B));
            var color = DxfR12Writer.NearestAci(item.R, item.G, item.B);

            foreach (var body in MeshTools.PrepareBodies(item))
            {
                bodies++;
                if (body.Closed) closed++;
                holes += body.HolesFilled;

                var local = new double[body.Vertices.Length];
                for (int k = 0; k < local.Length; k += 3)
                {
                    local[k] = body.Vertices[k] - baseX;
                    local[k + 1] = body.Vertices[k + 1] - baseY;
                    local[k + 2] = body.Vertices[k + 2] - baseZ;
                }

                if (local.Length / 3 <= MaxPolyfaceCount && body.Triangles.Length / 3 <= MaxPolyfaceCount)
                {
                    dxf.Polyface(layer, color, local, body.Triangles);
                    continue;
                }

                // R12 limita la polyface a 32767 vértices/caras: se parte en trozos (no se podrán cerrar como sólido).
                oversized++;
                foreach (var (cv, ct) in SplitChunks(local, body.Triangles))
                    dxf.Polyface(layer, color, cv, ct);
            }
        }

        progress?.Invoke(scene.Items.Count, scene.Items.Count);
        dxf.Close();
        return new Solids3dDxfResult(dxfPath, scene.Items.Count, bodies, closed, holes, oversized, baseX, baseY, baseZ, dxf.LayerNames);
    }

    public static string LayerName(string model)
    {
        var name = Path.GetFileNameWithoutExtension(model.Trim());
        if (string.IsNullOrWhiteSpace(name)) name = model;
        name = DxfR12Writer.RemoveAccents(name).Replace('_', ' ').Trim();
        foreach (var c in "<>/\\\":;?*|,=`")
            name = name.Replace(c, '-');
        return string.IsNullOrWhiteSpace(name) ? "MODELO" : name;
    }

    public static (double, double, double) RoundBase(double minX, double minY, double minZ, double size)
    {
        var step = size > 0 ? Math.Pow(10, Math.Floor(Math.Log10(size))) : 1.0;
        return (Math.Floor(minX / step) * step, Math.Floor(minY / step) * step, Math.Floor(minZ / step) * step);
    }

    private static IEnumerable<(double[] Verts, int[] Tris)> SplitChunks(double[] verts, int[] tris)
    {
        var map = new Dictionary<int, int>();
        var cv = new List<double>();
        var ct = new List<int>();
        for (int t = 0; t < tris.Length; t += 3)
        {
            if (cv.Count / 3 + 3 > MaxPolyfaceCount || ct.Count / 3 + 1 > MaxPolyfaceCount)
            {
                yield return (cv.ToArray(), ct.ToArray());
                map.Clear(); cv.Clear(); ct.Clear();
            }
            for (int k = 0; k < 3; k++)
            {
                var vi = tris[t + k];
                if (!map.TryGetValue(vi, out var ni))
                {
                    ni = cv.Count / 3;
                    map[vi] = ni;
                    cv.Add(verts[vi * 3]); cv.Add(verts[vi * 3 + 1]); cv.Add(verts[vi * 3 + 2]);
                }
                ct.Add(ni);
            }
        }
        if (ct.Count > 0) yield return (cv.ToArray(), ct.ToArray());
    }
}
