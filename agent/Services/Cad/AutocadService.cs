using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TrimbleFederatorAgent.Models;

namespace TrimbleFederatorAgent.Services.Cad;

public sealed record AcadRunResult(bool Saved, int Solids, int Failed, string Report);

/// <summary>
/// Ejecuta AutoCAD Core Console (accoreconsole.exe) sin interfaz para convertir los DXF que
/// genera el Agente en DWG: polyfaces → MESH → 3D Solid, y dibujos 2D (flatshot / planta).
/// </summary>
public class AutocadService
{
    private static readonly string[] SearchRoots =
    [
        @"C:\Program Files\Autodesk",
        @"D:\Program Files\Autodesk"
    ];

    public List<AutocadInstallation> DetectInstallations()
    {
        var results = new List<AutocadInstallation>();
        foreach (var root in SearchRoots)
        {
            if (!Directory.Exists(root)) continue;
            foreach (var dir in Directory.GetDirectories(root, "AutoCAD*"))
            {
                var name = Path.GetFileName(dir);
                if (name.Contains(" LT", StringComparison.OrdinalIgnoreCase)) continue; // LT no tiene 3D Solid
                var exe = Path.Combine(dir, "accoreconsole.exe");
                if (!File.Exists(exe)) continue;
                var m = Regex.Match(name, @"(20\d{2})");
                results.Add(new AutocadInstallation(name, exe, m.Success ? int.Parse(m.Groups[1].Value) : 0));
            }
        }
        return results.OrderByDescending(i => i.Year).ThenBy(i => i.Name).ToList();
    }

    public async Task<AcadRunResult> ConvertSolidsAsync(
        string consolePath,
        Solids3dDxfResult dxf,
        string outDwg,
        int insUnits,
        bool keepRealCoordinates,
        JobState job,
        int pctFrom,
        int pctTo,
        CancellationToken ct)
    {
        var basePt = keepRealCoordinates
            ? string.Create(CultureInfo.InvariantCulture, $"\"{dxf.BaseX:0.######},{dxf.BaseY:0.######},{dxf.BaseZ:0.######}\"")
            : "nil";
        var call = $"(tfed:run3d {Lisp(dxf.DxfPath)} {Lisp(outDwg)} {{REPORT}} {basePt} {insUnits} {LispPairs(dxf.LayerNames)})";
        return await RunAsync(consolePath, dxf.DxfPath, outDwg, call, dxf.Bodies, job, pctFrom, pctTo, "AutoCAD 3D Solid", ct);
    }

    public async Task<AcadRunResult> ConvertDrawing2dAsync(
        string consolePath,
        Drawing2dResult dxf,
        string outDwg,
        int insUnits,
        double ltScale,
        JobState job,
        int pctFrom,
        int pctTo,
        CancellationToken ct)
    {
        var call = string.Create(CultureInfo.InvariantCulture,
            $"(tfed:run2d {Lisp(dxf.DxfPath)} {Lisp(outDwg)} {{REPORT}} {insUnits} {ltScale:0.######} {LispPairs(dxf.LayerNames)})");
        return await RunAsync(consolePath, dxf.DxfPath, outDwg, call, 0, job, pctFrom, pctTo, "AutoCAD 2D", ct);
    }

    private async Task<AcadRunResult> RunAsync(
        string consolePath,
        string dxfPath,
        string outDwg,
        string lispCall,
        int expectedTotal,
        JobState job,
        int pctFrom,
        int pctTo,
        string label,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(consolePath) || !File.Exists(consolePath))
            throw new InvalidOperationException("No se encontró accoreconsole.exe de AutoCAD.");

        var workDir = Path.GetDirectoryName(outDwg)!;
        Directory.CreateDirectory(workDir);
        var stem = Path.GetFileNameWithoutExtension(outDwg);
        var report = Path.Combine(workDir, $"_{stem}_autocad.log");
        var script = Path.Combine(workDir, $"_{stem}.scr");
        var lspSrc = Path.Combine(AppContext.BaseDirectory, "lisp", "tfed_core.lsp");
        if (!File.Exists(lspSrc))
            throw new InvalidOperationException($"Falta el archivo {lspSrc}. Vuelve a compilar o copiar el Agente completo.");

        foreach (var f in new[] { outDwg, report, script })
            if (File.Exists(f)) File.Delete(f);
        var bak = Path.ChangeExtension(outDwg, ".bak");
        if (File.Exists(bak)) File.Delete(bak);

        var sb = new StringBuilder();
        sb.AppendLine($"(load {Lisp(lspSrc)})");
        sb.AppendLine(lispCall.Replace("{REPORT}", Lisp(report)));
        sb.AppendLine("_.QUIT");
        sb.AppendLine("_Y");
        await File.WriteAllTextAsync(script, sb.ToString(), new UTF8Encoding(false), ct);

        var psi = new ProcessStartInfo
        {
            FileName = consolePath,
            Arguments = $"/i \"{dxfPath}\" /s \"{script}\"",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true,
            WorkingDirectory = workDir
        };

        job.AddLog($"[{label}] Ejecutando {Path.GetFileName(Path.GetDirectoryName(consolePath))} Core Console...");
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("No se pudo iniciar accoreconsole.exe.");
        job.SetActiveProcess(process);
        process.StandardInput.Close();

        // La salida de Core Console viene en UTF-16 y es muy ruidosa; solo se drena.
        var outTask = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var errTask = process.StandardError.ReadToEndAsync(CancellationToken.None);

        int lastLines = 0;
        var doneSeenAt = DateTime.MinValue;
        try
        {
            while (!process.HasExited)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(1500, ct);

                var lines = ReadReport(report);
                for (int i = lastLines; i < lines.Count; i++)
                {
                    var line = lines[i];
                    var pm = Regex.Match(line, @"^PROGRESS (\d+)/(\d+)");
                    if (pm.Success)
                    {
                        var done = int.Parse(pm.Groups[1].Value);
                        var total = Math.Max(1, int.Parse(pm.Groups[2].Value));
                        job.SetProgress($"{label}: {done}/{total} cuerpos convertidos", pctFrom + (int)((pctTo - pctFrom) * done / (double)total));
                    }
                    else if (line.StartsWith("TOTAL ", StringComparison.Ordinal))
                    {
                        job.AddLog($"[{label}] {line.Replace("TOTAL", "Cuerpos a convertir:")}");
                    }
                }
                lastLines = lines.Count;

                if (lines.Contains("DONE"))
                {
                    if (doneSeenAt == DateTime.MinValue) doneSeenAt = DateTime.UtcNow;
                    else if ((DateTime.UtcNow - doneSeenAt).TotalSeconds > 45)
                    {
                        // Ya guardó y no termina de cerrar: se cierra a la fuerza
                        try { process.Kill(entireProcessTree: true); } catch { }
                        break;
                    }
                }
            }
            await process.WaitForExitAsync(ct);
        }
        finally
        {
            job.SetActiveProcess(null);
            try { await Task.WhenAll(outTask, errTask).WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
        }

        var all = ReadReport(report);
        int solids = ParseInt(all, "SOLIDS ");
        int failed = ParseInt(all, "FAILED ");
        var saved = File.Exists(outDwg);

        if (!saved)
        {
            var tail = all.Count > 0 ? string.Join(" | ", all.TakeLast(5)) : "sin registro";
            job.AddLog($"[{label}] AutoCAD terminó sin crear {Path.GetFileName(outDwg)} ({tail}). Revisa {script}.");
        }

        return new AcadRunResult(saved, solids, failed, report);
    }

    private static List<string> ReadReport(string path)
    {
        try
        {
            if (!File.Exists(path)) return [];
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs, Encoding.Default);
            var list = new List<string>();
            string? line;
            while ((line = sr.ReadLine()) != null) list.Add(line.Trim());
            return list;
        }
        catch
        {
            return [];
        }
    }

    private static int ParseInt(List<string> lines, string prefix)
    {
        var l = lines.LastOrDefault(x => x.StartsWith(prefix, StringComparison.Ordinal));
        return l != null && int.TryParse(l[prefix.Length..].Trim(), out var v) ? v : 0;
    }

    /// <summary>Cadena LISP con barras normales (AutoCAD las acepta en rutas).</summary>
    public static string Lisp(string s) => "\"" + s.Replace('\\', '/').Replace("\"", "\\\"") + "\"";

    private static string LispPairs(IReadOnlyDictionary<string, string> pairs)
    {
        if (pairs.Count == 0) return "nil";
        var sb = new StringBuilder("(list");
        foreach (var (dxfName, friendly) in pairs)
        {
            if (string.Equals(dxfName, friendly, StringComparison.OrdinalIgnoreCase)) continue;
            sb.Append(" (cons ").Append(Lisp(dxfName)).Append(' ').Append(Lisp(friendly)).Append(')');
        }
        sb.Append(')');
        return sb.ToString() == "(list)" ? "nil" : sb.ToString();
    }
}
