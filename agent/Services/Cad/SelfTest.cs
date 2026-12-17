using TrimbleFederatorAgent.Models;

namespace TrimbleFederatorAgent.Services.Cad;

/// <summary>
/// Autoprueba sin Trimble ni Navisworks: arma una escena de ejemplo (losa, columnas, vigas,
/// tubería abierta y tanque) en coordenadas UTM en milímetros y genera las salidas CAD.
/// Si hay AutoCAD instalado, también genera los DWG.
///   TrimbleFederatorAgent.exe --autoprueba "C:\TrimbleFederado\Autoprueba"
/// </summary>
public static class SelfTest
{
    public static MeshScene BuildScene()
    {
        // Coordenadas reales tipo UTM (mm) para probar la precisión lejos del origen
        const double ox = 350_000_000, oy = 8_500_000_000, oz = 3_800_000;
        var scene = new MeshScene { Units = "Millimeters", SourceFile = "autoprueba.nwd" };

        scene.Items.Add(Box("SG-EST-001.nwc", "Losa", 120, 120, 120, ox, oy, oz, 0, 0, -300, 10000, 6000, 0));
        foreach (var (x, y) in new[] { (300.0, 300.0), (9300.0, 300.0), (300.0, 5300.0), (9300.0, 5300.0) })
            scene.Items.Add(Box("SG-EST-001.nwc", "Columna", 150, 150, 150, ox, oy, oz, x, y, 0, x + 400, y + 400, 4000));
        scene.Items.Add(Box("SG-EST-001.nwc", "Viga", 160, 140, 120, ox, oy, oz, 300, 300, 3600, 9700, 700, 4000));
        scene.Items.Add(Box("SG-EST-001.nwc", "Viga", 160, 140, 120, ox, oy, oz, 300, 5300, 3600, 9700, 5700, 4000));

        // Tubería horizontal con extremos abiertos (el Agente debe tapar los extremos)
        scene.Items.Add(Cylinder("SG-TUB-010.nwc", "Tubería 6\"", 30, 200, 30, ox, oy, oz, axis: 'x',
            cx: 0, cy: 3000, cz: 2500, radius: 150, from: 500, to: 9500, caps: false, segments: 24));
        // Tubería vertical
        scene.Items.Add(Cylinder("SG-TUB-010.nwc", "Tubería 4\"", 30, 200, 30, ox, oy, oz, axis: 'z',
            cx: 2000, cy: 3000, cz: 0, radius: 100, from: 0, to: 2500, caps: false, segments: 20));
        // Tanque vertical cerrado
        scene.Items.Add(Cylinder("SG-MEC-005.nwc", "Tanque TK-101", 220, 60, 60, ox, oy, oz, axis: 'z',
            cx: 7000, cy: 3000, cz: 0, radius: 1200, from: 0, to: 3000, caps: true, segments: 48));
        return scene;
    }

    public static async Task<List<string>> RunAsync(string outDir, AutocadService autocad)
    {
        Directory.CreateDirectory(outDir);
        var scene = BuildScene();
        var tfmesh = Path.Combine(outDir, "autoprueba.tfmesh");
        scene.Write(tfmesh);
        scene = MeshScene.Read(tfmesh); // valida lectura/escritura del formato

        var job = new JobState();
        var opt = new CadOutputOptions(
            Solids3d: true,
            Flatshot: true,
            FlatshotViews: ["planta", "frontal", "derecha", "iso_se"],
            Plan2d: true,
            IncludeHiddenLines: true);

        var outputs = new List<string>();
        var b = scene.Bounds();
        var basePt = Solids3dExporter.RoundBase(b.MinX, b.MinY, b.MinZ, Math.Max(b.MaxX - b.MinX, b.MaxY - b.MinY));
        var acad = autocad.DetectInstallations().FirstOrDefault()?.ConsolePath;

        var dxf3d = Solids3dExporter.WriteDxf(scene, Path.Combine(outDir, "autoprueba_3D_solidos.dxf"));
        Console.WriteLine($"3D: {dxf3d.Bodies} cuerpos, {dxf3d.ClosedBodies} cerrados, {dxf3d.HolesFilled} agujeros tapados");
        outputs.Add(dxf3d.DxfPath);
        if (acad != null)
        {
            var r = await autocad.ConvertSolidsAsync(acad, dxf3d, Path.ChangeExtension(dxf3d.DxfPath, ".dwg"), scene.InsUnits, true, job, 0, 100, CancellationToken.None);
            Console.WriteLine($"AutoCAD 3D: guardado={r.Saved} sólidos={r.Solids} fallidos={r.Failed}");
            if (r.Saved) outputs.Add(Path.ChangeExtension(dxf3d.DxfPath, ".dwg"));
        }

        foreach (var (suffix, keys, labels) in new[]
                 {
                     ("_flatshot", opt.FlatshotViews!, true),
                     ("_planta_2D", new List<string> { "planta" }, false)
                 })
        {
            var views = keys.Select(k => FlatshotService.Project(scene, FlatshotService.Find(k)!, opt.IncludeHiddenLines, basePt)).ToList();
            foreach (var v in views)
                Console.WriteLine($"{v.View.Label}: {v.VisibleSegments} visibles, {v.HiddenSegments} ocultos");
            var res = Drawing2dExporter.WriteDxf(scene, views, basePt, Path.Combine(outDir, "autoprueba" + suffix + ".dxf"), labels);
            outputs.Add(res.DxfPath);
            if (acad != null)
            {
                var dwg = Path.ChangeExtension(res.DxfPath, ".dwg");
                var r = await autocad.ConvertDrawing2dAsync(acad, res, dwg, scene.InsUnits, 25, job, 0, 100, CancellationToken.None);
                Console.WriteLine($"AutoCAD 2D {suffix}: guardado={r.Saved}");
                if (r.Saved) outputs.Add(dwg);
            }
        }

        foreach (var l in job.ToDto().Logs) Console.WriteLine(l);
        return outputs;
    }

    private static MeshItem Box(string model, string name, byte r, byte g, byte b,
        double ox, double oy, double oz, double x0, double y0, double z0, double x1, double y1, double z1)
    {
        double[] v =
        [
            x0, y0, z0, x1, y0, z0, x1, y1, z0, x0, y1, z0,
            x0, y0, z1, x1, y0, z1, x1, y1, z1, x0, y1, z1
        ];
        for (int i = 0; i < v.Length; i += 3) { v[i] += ox; v[i + 1] += oy; v[i + 2] += oz; }
        int[] t =
        [
            0, 2, 1, 0, 3, 2,   // abajo (-Z)
            4, 5, 6, 4, 6, 7,   // arriba (+Z)
            0, 1, 5, 0, 5, 4,   // -Y
            1, 2, 6, 1, 6, 5,   // +X
            2, 3, 7, 2, 7, 6,   // +Y
            3, 0, 4, 3, 4, 7    // -X
        ];
        return new MeshItem { Model = model, Name = name, R = r, G = g, B = b, Vertices = v, Triangles = t };
    }

    private static MeshItem Cylinder(string model, string name, byte r, byte g, byte b,
        double ox, double oy, double oz, char axis, double cx, double cy, double cz,
        double radius, double from, double to, bool caps, int segments)
    {
        var rad = radius;
        var v = new List<double>();
        var t = new List<int>();

        (double X, double Y, double Z) P(double along, double ang)
        {
            var a = Math.Cos(ang) * rad;
            var c = Math.Sin(ang) * rad;
            return axis switch
            {
                'x' => (along, cy + a, cz + c),
                'y' => (cx + c, along, cz + a),
                _ => (cx + a, cy + c, along)
            };
        }

        for (int i = 0; i < segments; i++)
        {
            var ang = 2 * Math.PI * i / segments;
            var p0 = P(from, ang);
            var p1 = P(to, ang);
            v.AddRange([p0.X, p0.Y, p0.Z, p1.X, p1.Y, p1.Z]);
        }
        for (int i = 0; i < segments; i++)
        {
            int a0 = i * 2, a1 = i * 2 + 1, b0 = ((i + 1) % segments) * 2, b1 = ((i + 1) % segments) * 2 + 1;
            t.AddRange([a0, b0, b1, a0, b1, a1]);
        }
        if (caps)
        {
            var c0 = v.Count / 3;
            // centros de las tapas
            var center0 = axis switch { 'x' => (from, cy, cz), 'y' => (cx, from, cz), _ => (cx, cy, from) };
            var center1 = axis switch { 'x' => (to, cy, cz), 'y' => (cx, to, cz), _ => (cx, cy, to) };
            v.AddRange([center0.Item1, center0.Item2, center0.Item3, center1.Item1, center1.Item2, center1.Item3]);
            for (int i = 0; i < segments; i++)
            {
                int a0 = i * 2, b0 = ((i + 1) % segments) * 2;
                int a1 = i * 2 + 1, b1 = ((i + 1) % segments) * 2 + 1;
                t.AddRange([c0, b0, a0]);
                t.AddRange([c0 + 1, a1, b1]);
            }
        }

        var arr = v.ToArray();
        for (int i = 0; i < arr.Length; i += 3) { arr[i] += ox; arr[i + 1] += oy; arr[i + 2] += oz; }
        return new MeshItem { Model = model, Name = name, R = r, G = g, B = b, Vertices = arr, Triangles = t.ToArray() };
    }
}
