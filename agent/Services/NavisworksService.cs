using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using TrimbleFederatorAgent.Models;

namespace TrimbleFederatorAgent.Services;

public class NavisworksService
{
    private static readonly string[] SearchRoots =
    [
        @"C:\Program Files\Autodesk",
        @"D:\Program Files\Autodesk"
    ];

    public List<NavisworksInstallation> DetectInstallations()
    {
        var results = new List<NavisworksInstallation>();

        foreach (var root in SearchRoots)
        {
            if (!Directory.Exists(root))
                continue;

            foreach (var dir in Directory.GetDirectories(root, "Navisworks*"))
            {
                var runner = Path.Combine(dir, "FiletoolsTaskRunner.exe");
                if (!File.Exists(runner))
                    continue;

                var name = Path.GetFileName(dir);
                var yearMatch = Regex.Match(name, @"(20\d{2})");
                var year = yearMatch.Success ? int.Parse(yearMatch.Groups[1].Value) : 0;

                results.Add(new NavisworksInstallation(name, runner, year));
            }
        }

        return results
            .OrderByDescending(i => i.Year)
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<string> FederateAsync(
        string runnerPath,
        List<string> inputFiles,
        string outputDirectory,
        string outputFileName,
        string outputFormat,
        bool openAfter,
        JobState job,
        CancellationToken ct = default,
        int maxPercent = 95)
    {
        if (string.IsNullOrWhiteSpace(runnerPath) || !File.Exists(runnerPath))
            throw new InvalidOperationException("No se encontró FiletoolsTaskRunner.exe de Navisworks en la ruta seleccionada.");

        if (inputFiles.Count == 0)
            throw new InvalidOperationException("No hay archivos descargados para federar.");

        var ext = string.IsNullOrWhiteSpace(outputFormat) ? ".nwd" : outputFormat.Trim().ToLowerInvariant();
        if (!ext.StartsWith('.')) ext = "." + ext;
        if (ext != ".nwd" && ext != ".nwf")
            throw new InvalidOperationException("Formato de salida no soportado. Usa .nwd o .nwf.");

        var safeName = SanitizeFileName(string.IsNullOrWhiteSpace(outputFileName) ? "Modelo_Federado" : outputFileName);
        if (safeName.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            safeName = safeName[..^ext.Length];

        Directory.CreateDirectory(outputDirectory);

        var federatedPath = Path.Combine(outputDirectory, safeName + ext);
        var listFilePath = Path.Combine(outputDirectory, "_navisworks_input_list.txt");

        await File.WriteAllLinesAsync(listFilePath, inputFiles, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), ct);

        // Run FiletoolsTaskRunner strictly headless without /view so it never hangs waiting for GUI close
        var args = $"/i \"{listFilePath}\" /of \"{federatedPath}\" /over /lang es-ES";
        var navisName = Path.GetFileName(Path.GetDirectoryName(runnerPath)) ?? "Navisworks";

        var startPct = Math.Min(maxPercent - 2, 47);
        job.SetProgress($"Iniciando {navisName} ({inputFiles.Count} modelos)...", startPct);
        job.AddLog($"Ejecutando {navisName} Batch Runner sobre {inputFiles.Count} modelos -> {federatedPath}");

        var psi = new ProcessStartInfo
        {
            FileName = runnerPath,
            Arguments = args,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("No se pudo iniciar FiletoolsTaskRunner.exe.");

        job.SetActiveProcess(process);

        var modelsRoot = Path.Combine(outputDirectory, "Modelos");
        var startedAtUtc = DateTime.UtcNow;
        var seenCaches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using var monitorCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var monitorTask = Task.Run(async () =>
        {
            var elapsed = Stopwatch.StartNew();
            while (!monitorCts.Token.IsCancellationRequested && !process.HasExited)
            {
                try
                {
                    if (Directory.Exists(modelsRoot))
                    {
                        foreach (var nwc in Directory.EnumerateFiles(modelsRoot, "*.nwc", SearchOption.AllDirectories))
                        {
                            var writeUtc = File.GetLastWriteTimeUtc(nwc);
                            if (writeUtc >= startedAtUtc && seenCaches.Add(nwc))
                            {
                                var rel = Path.GetRelativePath(modelsRoot, nwc);
                                var pct = Math.Min(maxPercent, startPct + (int)(seenCaches.Count * (maxPercent - startPct) / (double)Math.Max(1, inputFiles.Count)));
                                job.SetProgress($"Navisworks convirtiendo ({seenCaches.Count}/{inputFiles.Count}): {Path.GetFileName(rel)}", pct);
                                job.AddLog($"[Navisworks caché] {rel}");
                            }
                        }
                    }

                    if (seenCaches.Count == 0 && elapsed.Elapsed.TotalSeconds >= 10)
                    {
                        job.SetProgress($"Navisworks ensamblando {inputFiles.Count} modelos ({(int)elapsed.Elapsed.TotalSeconds}s)...", Math.Max(startPct, maxPercent - 5));
                    }

                    await Task.Delay(2000, monitorCts.Token);
                }
                catch (OperationCanceledException) { break; }
                catch { }
            }
        }, CancellationToken.None);

        var stdOutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stdErrTask = process.StandardError.ReadToEndAsync(ct);

        try
        {
            await process.WaitForExitAsync(ct);
        }
        finally
        {
            monitorCts.Cancel();
            job.SetActiveProcess(null);
            try { await monitorTask; } catch { }
        }

        var stdOut = await stdOutTask;
        var stdErr = await stdErrTask;

        if (!string.IsNullOrWhiteSpace(stdOut))
            job.AddLog($"[Navisworks] {stdOut.Trim()}");
        if (!string.IsNullOrWhiteSpace(stdErr))
            job.AddLog($"[Navisworks Error] {stdErr.Trim()}");

        if (!File.Exists(federatedPath))
            throw new InvalidOperationException($"Navisworks terminó (código {process.ExitCode}) pero no se creó el archivo federado.");

        var sizeMb = new FileInfo(federatedPath).Length / (1024.0 * 1024.0);
        job.AddLog($"Federación completada ({sizeMb:F1} MB): {federatedPath}");

        if (openAfter)
            OpenFile(federatedPath, job);

        return federatedPath;
    }

    public static void OpenFile(string path, JobState job)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            job.AddLog("Abriendo el modelo federado en Navisworks...");
        }
        catch (Exception ex)
        {
            job.AddLog($"Aviso: el archivo se creó, pero no se pudo abrir automáticamente ({ex.Message}).");
        }
    }

    private static string SanitizeFileName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return name.Trim();
    }
}
