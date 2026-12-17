using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using TrimbleFederatorAgent.Models;

namespace TrimbleFederatorAgent.Services.Cad;

/// <summary>
/// Abre el modelo federado en Navisworks sin interfaz (Roamer.exe -NoGui) y ejecuta el plugin
/// TFedNavisExtract, que vuelca la geometría a un archivo .tfmesh.
/// El plugin se compila automáticamente la primera vez contra la versión de Navisworks instalada.
/// </summary>
public class NavisExtractService
{
    private const string PluginId = "TFedExtract.GBTX";
    private const string PluginName = "TFedNavisExtract";

    public async Task<string> EnsurePluginAsync(NavisworksInstallation navis, JobState job, CancellationToken ct)
    {
        var folder = SafeFolder(Path.GetFileName(navis.InstallDir));
        var outDir = Path.Combine(AppContext.BaseDirectory, "plugins", "navisworks", folder);
        var dll = Path.Combine(outDir, PluginName + ".dll");
        if (File.Exists(dll))
            return dll;

        var src = Path.Combine(AppContext.BaseDirectory, "plugins-src", PluginName);
        if (!File.Exists(Path.Combine(src, PluginName + ".csproj")))
            throw new InvalidOperationException(
                $"No está compilado el plugin de Navisworks ({dll}) ni su código fuente en {src}.");

        var dotnet = FindDotnet() ?? throw new InvalidOperationException(
            "Para generar DWG la primera vez hay que compilar el plugin de Navisworks y no se encontró 'dotnet' (SDK de .NET). " +
            "Instala el SDK de .NET o copia la carpeta 'plugins' desde una PC donde ya se compiló.");

        // Se compila en una copia temporal para no mezclar versiones de Navisworks
        var buildDir = Path.Combine(Path.GetTempPath(), "tfed-navis-build", folder);
        if (Directory.Exists(buildDir)) Directory.Delete(buildDir, true);
        Directory.CreateDirectory(buildDir);
        foreach (var f in Directory.GetFiles(src))
            File.Copy(f, Path.Combine(buildDir, Path.GetFileName(f)), true);

        job.SetProgress($"Compilando plugin para {navis.Name} (solo la primera vez)...", 49);
        job.AddLog($"Compilando el plugin de lectura de geometría para {navis.Name}...");

        var navisDir = navis.InstallDir.TrimEnd('\\') + "\\";
        string? lastOutput = null;
        foreach (var tfm in new[] { "net48", "net8.0-windows" })
        {
            var args = $"build \"{Path.Combine(buildDir, PluginName + ".csproj")}\" -c Release -nologo " +
                       $"-p:NavisworksDir=\"{navisDir}\" -p:TargetFramework={tfm} -o \"{outDir}\"";
            var (code, output) = await RunProcessAsync(dotnet, args, buildDir, TimeSpan.FromMinutes(5), ct);
            lastOutput = output;
            if (code == 0 && File.Exists(dll))
            {
                job.AddLog($"Plugin compilado ({tfm}): {dll}");
                return dll;
            }
        }

        var errors = string.Join(" | ", (lastOutput ?? string.Empty)
            .Split('\n')
            .Where(l => l.Contains("error", StringComparison.OrdinalIgnoreCase))
            .Select(l => l.Trim())
            .Distinct()
            .Take(4));
        throw new InvalidOperationException($"No se pudo compilar el plugin de Navisworks. {errors}");
    }

    public async Task<string> ExtractAsync(
        NavisworksInstallation navis,
        string modelPath,
        string outPath,
        JobState job,
        int pctFrom,
        int pctTo,
        CancellationToken ct)
    {
        if (!File.Exists(navis.RoamerPath))
            throw new InvalidOperationException($"No se encontró Roamer.exe en {navis.InstallDir}.");

        var plugin = await EnsurePluginAsync(navis, job, ct);
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        foreach (var suffix in new[] { "", ".done", ".error", ".progress", ".tmp" })
            if (File.Exists(outPath + suffix)) File.Delete(outPath + suffix);

        // Primero sin interfaz; si Navisworks no ejecuta el plugin así, se reintenta con la interfaz oculta.
        foreach (var uiMode in new[] { "-NoGui", "-HideGui" })
        {
            var log = outPath + ".navis.log";
            var args = $"{uiMode} -log \"{log}\" -AddPluginAssembly \"{plugin}\" -OpenFile \"{modelPath}\" " +
                       $"-ExecuteAddInPlugin \"{PluginId}\" \"{outPath}\" -Exit";

            job.AddLog($"Navisworks leyendo la geometría del modelo federado ({uiMode})...");
            job.SetProgress("Navisworks: abriendo el modelo federado...", pctFrom);

            var psi = new ProcessStartInfo
            {
                FileName = navis.RoamerPath,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = navis.InstallDir
            };

            using var process = Process.Start(psi) ?? throw new InvalidOperationException("No se pudo iniciar Roamer.exe.");
            job.SetActiveProcess(process);
            DateTime? doneAt = null;
            try
            {
                while (!process.HasExited)
                {
                    ct.ThrowIfCancellationRequested();
                    await Task.Delay(1500, ct);

                    var progress = ReadProgress(outPath + ".progress");
                    if (progress != null)
                    {
                        var (done, total, stage) = progress.Value;
                        var pct = pctFrom + (int)((pctTo - pctFrom) * (total == 0 ? 0 : done / (double)total));
                        job.SetProgress($"Navisworks: {stage} {done}/{total} objetos", pct);
                    }

                    if (File.Exists(outPath + ".done") || File.Exists(outPath + ".error"))
                    {
                        doneAt ??= DateTime.UtcNow;
                        if ((DateTime.UtcNow - doneAt.Value).TotalSeconds > 30)
                        {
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
            }

            if (File.Exists(outPath + ".error"))
            {
                var err = await File.ReadAllTextAsync(outPath + ".error", ct);
                throw new InvalidOperationException("El plugin de Navisworks falló: " + err.Split('\n').FirstOrDefault()?.Trim());
            }

            if (File.Exists(outPath + ".done") && File.Exists(outPath))
            {
                var summary = await File.ReadAllTextAsync(outPath + ".done", ct);
                job.AddLog($"Geometría extraída: {summary.Trim()}");
                return outPath;
            }

            var navisLog = File.Exists(log) ? (await File.ReadAllTextAsync(log, ct)).Trim() : string.Empty;
            job.AddLog($"Navisworks ({uiMode}) terminó sin ejecutar el plugin (código {process.ExitCode}). {Tail(navisLog)}");
        }

        throw new InvalidOperationException(
            "Navisworks no ejecutó el plugin de extracción. Revisa el archivo .navis.log en la carpeta CAD.");
    }

    public static bool IsExtractionFresh(string tfmesh, string modelPath)
    {
        return File.Exists(tfmesh) && File.Exists(tfmesh + ".done") && File.Exists(modelPath) &&
               File.GetLastWriteTimeUtc(tfmesh) >= File.GetLastWriteTimeUtc(modelPath);
    }

    private static (int Done, int Total, string Stage)? ReadProgress(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var text = File.ReadAllText(path);
            var m = Regex.Match(text, @"^(\d+)/(\d+)\|(.*)$");
            if (!m.Success) return null;
            return (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Value.Trim());
        }
        catch
        {
            return null;
        }
    }

    private static string Tail(string s) => s.Length <= 400 ? s : "..." + s[^400..];

    private static string SafeFolder(string s) => Regex.Replace(s, @"[^\w\-. ]", "_");

    private static string? FindDotnet()
    {
        var candidates = new List<string>();
        var root = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!string.IsNullOrEmpty(root)) candidates.Add(Path.Combine(root, "dotnet.exe"));
        candidates.Add(@"C:\Program Files\dotnet\dotnet.exe");
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            candidates.Add(Path.Combine(dir.Trim(), OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
        }
        return candidates.FirstOrDefault(File.Exists);
    }

    private static async Task<(int Code, string Output)> RunProcessAsync(string exe, string args, string workDir, TimeSpan timeout, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = args,
            WorkingDirectory = workDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        psi.Environment["DOTNET_NOLOGO"] = "1";

        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"No se pudo iniciar {exe}.");
        var o = p.StandardOutput.ReadToEndAsync(ct);
        var e = p.StandardError.ReadToEndAsync(ct);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await p.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        return (p.ExitCode, (await o) + "\n" + (await e));
    }
}
