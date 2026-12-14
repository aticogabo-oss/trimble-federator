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
        List<string> logs,
        CancellationToken ct = default)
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

        // FiletoolsTaskRunner.exe requires strict flag order: /i <in> /of <out> [/view] [/over] [/lang <lang>]
        var args = new StringBuilder();
        args.Append($"/i \"{listFilePath}\" /of \"{federatedPath}\"");
        if (openAfter)
            args.Append(" /view");
        args.Append(" /over /lang es-ES");

        logs.Add($"Ejecutando Navisworks Batch Runner: {Path.GetFileName(Path.GetDirectoryName(runnerPath))}");
        logs.Add($"Uniendo {inputFiles.Count} archivos en: {federatedPath}");

        var psi = new ProcessStartInfo
        {
            FileName = runnerPath,
            Arguments = args.ToString(),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = !openAfter
        };

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("No se pudo iniciar FiletoolsTaskRunner.exe.");

        var stdOutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stdErrTask = process.StandardError.ReadToEndAsync(ct);

        await process.WaitForExitAsync(ct);

        var stdOut = await stdOutTask;
        var stdErr = await stdErrTask;

        if (!string.IsNullOrWhiteSpace(stdOut))
            logs.Add($"[Navisworks] {stdOut.Trim()}");
        if (!string.IsNullOrWhiteSpace(stdErr))
            logs.Add($"[Navisworks Error] {stdErr.Trim()}");

        if (!File.Exists(federatedPath))
            throw new InvalidOperationException($"Navisworks terminó (código {process.ExitCode}) pero no se creó el archivo federado. Revisa los logs de [Navisworks].");

        logs.Add("Federación en Navisworks completada correctamente.");
        return federatedPath;
    }

    private static string SanitizeFileName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return name.Trim();
    }
}
