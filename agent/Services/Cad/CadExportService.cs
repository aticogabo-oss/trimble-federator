using System.Text;
using TrimbleFederatorAgent.Models;

namespace TrimbleFederatorAgent.Services.Cad;

/// <summary>
/// Orquesta las salidas para AutoCAD a partir del modelo federado:
///   1) Navisworks extrae la geometría (.tfmesh)
///   2) DWG 3D con 3D Solids, Flatshot (vistas 2D) y/o Planta 2D
/// Los DXF intermedios quedan en la carpeta CAD por si AutoCAD no está instalado.
/// </summary>
public class CadExportService(NavisExtractService navisExtract, AutocadService autocad)
{
    public async Task<List<string>> RunAsync(
        NavisworksInstallation navis,
        string federatedPath,
        string outputDirectory,
        string baseName,
        CadOutputOptions opt,
        JobState job,
        CancellationToken ct)
    {
        var outputs = new List<string>();
        var cadDir = Path.Combine(outputDirectory, "CAD");
        Directory.CreateDirectory(cadDir);

        // 1) Geometría desde Navisworks (se reutiliza si el federado no cambió)
        var tfmesh = Path.Combine(cadDir, baseName + ".tfmesh");
        if (opt.ReuseExtraction && NavisExtractService.IsExtractionFresh(tfmesh, federatedPath))
        {
            job.AddLog("Geometría ya extraída para este federado: se reutiliza (sin volver a abrir Navisworks).");
        }
        else
        {
            await navisExtract.ExtractAsync(navis, federatedPath, tfmesh, job, 50, 70, ct);
        }

        job.SetProgress("Leyendo geometría extraída...", 71);
        var scene = MeshScene.Read(tfmesh);
        var tris = scene.Items.Sum(i => (long)i.TriangleCount);
        job.AddLog($"Geometría: {scene.Items.Count} objetos, {tris:N0} triángulos, unidades {scene.Units}.");
        if (scene.Items.Count == 0)
            throw new InvalidOperationException("Navisworks no devolvió geometría para el modelo federado.");

        var acadPath = ResolveAutocad(opt.AutocadConsolePath);
        if (acadPath == null)
            job.AddLog("Aviso: no se encontró AutoCAD (accoreconsole.exe). Se dejan los DXF; el 3D quedará como polyface hasta convertirlo en AutoCAD.");

        var b = scene.Bounds();
        var size = Math.Max(Math.Max(b.MaxX - b.MinX, b.MaxY - b.MinY), b.MaxZ - b.MinZ);
        var basePt = Solids3dExporter.RoundBase(b.MinX, b.MinY, b.MinZ, Math.Max(b.MaxX - b.MinX, b.MaxY - b.MinY));

        // 2) DWG 3D con 3D Solids
        if (opt.Solids3d)
        {
            ct.ThrowIfCancellationRequested();
            job.SetProgress("Preparando cuerpos 3D (limpieza y cierre de mallas)...", 72);
            var dxfPath = Path.Combine(cadDir, baseName + "_3D_solidos.dxf");
            var res = Solids3dExporter.WriteDxf(scene, dxfPath, (i, n) =>
                job.SetProgress($"Preparando cuerpos 3D {i}/{n}...", 72 + (int)(6.0 * i / Math.Max(1, n))));
            job.AddLog($"Cuerpos 3D: {res.Bodies} ({res.ClosedBodies} cerrados, {res.HolesFilled} agujeros planos tapados" +
                       (res.OversizedBodies > 0 ? $", {res.OversizedBodies} demasiado grandes para R12" : "") + ").");

            if (acadPath != null)
            {
                var dwg = Path.Combine(cadDir, baseName + "_3D_solidos.dwg");
                var run = await autocad.ConvertSolidsAsync(acadPath, res, dwg, scene.InsUnits, opt.KeepRealCoordinates, job, 78, 90, ct);
                if (run.Saved)
                {
                    outputs.Add(dwg);
                    job.AddLog($"DWG 3D listo: {run.Solids} sólidos (3DSOLID)" +
                               (run.Failed > 0 ? $"; {run.Failed} cuerpos no cerraron como sólido y se descartaron (ver {Path.GetFileName(run.Report)})." : "."));
                    TryDelete(dxfPath);
                }
                else
                {
                    outputs.Add(dxfPath);
                }
            }
            else
            {
                outputs.Add(dxfPath);
            }
        }

        // 3) Flatshot (varias vistas) y 4) Planta 2D
        var flatViews = (opt.FlatshotViews is { Count: > 0 } ? opt.FlatshotViews : ["planta", "frontal", "derecha", "iso_se"])
            .Select(FlatshotService.Find).Where(v => v != null).Cast<ViewDef>().ToList();

        var jobs2d = new List<(string Suffix, List<ViewDef> Views, bool Labels)>();
        if (opt.Flatshot && flatViews.Count > 0) jobs2d.Add(("_flatshot", flatViews, true));
        if (opt.Plan2d) jobs2d.Add(("_planta_2D", [FlatshotService.Find("planta")!], false));

        var cache = new Dictionary<string, ProjectedView>();
        int step = 0;
        foreach (var (suffix, views, labels) in jobs2d)
        {
            ct.ThrowIfCancellationRequested();
            var projected = new List<ProjectedView>();
            foreach (var view in views)
            {
                if (!cache.TryGetValue(view.Key, out var pv))
                {
                    var from = 90 + step * 4;
                    pv = FlatshotService.Project(scene, view, opt.IncludeHiddenLines, basePt,
                        (i, n) => job.SetProgress($"Flatshot {view.Label}: {i}/{n}", Math.Min(98, from + (int)(4.0 * i / Math.Max(1, n)))), ct);
                    cache[view.Key] = pv;
                    job.AddLog($"Vista {view.Label}: {pv.VisibleSegments:N0} segmentos visibles" +
                               (opt.IncludeHiddenLines ? $", {pv.HiddenSegments:N0} ocultos." : "."));
                    step = Math.Min(step + 1, 2);
                }
                projected.Add(pv);
            }

            var dxfPath = Path.Combine(cadDir, baseName + suffix + ".dxf");
            var res = Drawing2dExporter.WriteDxf(scene, projected, basePt, dxfPath, labels);

            if (acadPath != null)
            {
                var dwg = Path.Combine(cadDir, baseName + suffix + ".dwg");
                var run = await autocad.ConvertDrawing2dAsync(acadPath, res, dwg, scene.InsUnits, Math.Max(size / 400.0, 0), job, 96, 99, ct);
                if (run.Saved)
                {
                    outputs.Add(dwg);
                    TryDelete(dxfPath);
                    job.AddLog($"DWG 2D listo: {Path.GetFileName(dwg)} ({res.Views} vista(s)).");
                    continue;
                }
            }
            outputs.Add(dxfPath);
            job.AddLog($"DXF 2D listo: {Path.GetFileName(dxfPath)} ({res.Views} vista(s)).");
        }

        await File.WriteAllTextAsync(Path.Combine(cadDir, "_LEEME.txt"), BuildReadme(scene, outputs), Encoding.UTF8, ct);
        return outputs;
    }

    private string? ResolveAutocad(string? requested)
    {
        if (!string.IsNullOrWhiteSpace(requested) && File.Exists(requested)) return requested;
        return autocad.DetectInstallations().FirstOrDefault()?.ConsolePath;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static string BuildReadme(MeshScene scene, List<string> outputs)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Trimble Federation Gabotoxic - salidas para AutoCAD");
        sb.AppendLine($"Generado: {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"Unidades del modelo: {scene.Units}");
        sb.AppendLine();
        foreach (var o in outputs) sb.AppendLine(" - " + Path.GetFileName(o));
        sb.AppendLine();
        sb.AppendLine("Capas: una por archivo de origen (disciplina). En 2D, las líneas ocultas van en '<capa> OCULTO'.");
        sb.AppendLine("El archivo .tfmesh es la geometría extraída de Navisworks; se reutiliza si el federado no cambia.");
        return sb.ToString();
    }
}
