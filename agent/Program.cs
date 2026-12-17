using TrimbleFederatorAgent.Models;
using TrimbleFederatorAgent.Services;
using TrimbleFederatorAgent.Services.Cad;

const string AgentVersion = "1.2.0";

// Autoprueba de las salidas CAD sin Trimble ni Navisworks:
//   TrimbleFederatorAgent.exe --autoprueba "C:\TrimbleFederado\Autoprueba"
if (args.Length > 0 && (args[0] == "--autoprueba" || args[0] == "--selftest"))
{
    var dir = args.Length > 1 ? args[1] : Path.Combine(Path.GetTempPath(), "tfed-autoprueba");
    var files = await SelfTest.RunAsync(dir, new AutocadService());
    Console.WriteLine("Archivos generados:");
    foreach (var f in files) Console.WriteLine("  " + f);
    return;
}

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    // La consola web (wwwroot) se busca junto al ejecutable, aunque se arranque con "dotnet run".
    ContentRootPath = AppContext.BaseDirectory
});

builder.Services.AddHttpClient<TrimbleApiService>(client =>
{
    client.Timeout = TimeSpan.FromMinutes(15);
});
builder.Services.AddSingleton<NavisworksService>();
builder.Services.AddSingleton<AutocadService>();
builder.Services.AddSingleton<NavisExtractService>();
builder.Services.AddSingleton<CadExportService>();
builder.Services.AddSingleton<JobManager>();

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

// CORS + Private Network Access
app.Use(async (context, next) =>
{
    var origin = context.Request.Headers.Origin.FirstOrDefault();
    context.Response.Headers["Access-Control-Allow-Origin"] = string.IsNullOrEmpty(origin) ? "*" : origin;
    context.Response.Headers["Access-Control-Allow-Methods"] = "GET, POST, OPTIONS";
    context.Response.Headers["Access-Control-Allow-Headers"] = "Content-Type, Authorization";
    context.Response.Headers["Access-Control-Allow-Private-Network"] = "true";

    if (HttpMethods.IsOptions(context.Request.Method))
    {
        context.Response.StatusCode = StatusCodes.Status204NoContent;
        return;
    }

    await next();
});

app.MapGet("/api/health", (NavisworksService navis, AutocadService autocad) =>
{
    return Results.Ok(new
    {
        status = "ok",
        version = AgentVersion,
        navisworksInstallations = navis.DetectInstallations(),
        autocadInstallations = autocad.DetectInstallations(),
        flatshotViews = FlatshotService.Views.Select(v => new { key = v.Key, label = v.Label })
    });
});

app.MapPost("/api/folders", async (FoldersRequest req, TrimbleApiService trimble, CancellationToken ct) =>
{
    try
    {
        if (string.IsNullOrWhiteSpace(req.AccessToken) || string.IsNullOrWhiteSpace(req.ProjectId))
            return Results.BadRequest(new { error = "Falta accessToken o projectId." });

        var (folders, files) = await trimble.ListTreeAsync(req.AccessToken, req.ProjectId, req.Region, ct);
        return Results.Ok(new { folders, files });
    }
    catch (Exception ex)
    {
        return Results.Json(new { error = ex.Message }, statusCode: 500);
    }
});

app.MapPost("/api/jobs/start", (
    RunJobRequest req,
    TrimbleApiService trimble,
    NavisworksService navis,
    CadExportService cadExport,
    JobManager jobs) =>
{
    if (string.IsNullOrWhiteSpace(req.AccessToken) || string.IsNullOrWhiteSpace(req.ProjectId))
        return Results.BadRequest(new { error = "Falta accessToken o projectId." });

    if (string.IsNullOrWhiteSpace(req.OutputDirectory))
        return Results.BadRequest(new { error = "Debes especificar una carpeta local de salida." });

    if (req.FileIds is { Count: 0 })
        return Results.BadRequest(new { error = "No hay archivos marcados en el árbol de carpetas." });

    var cad = req.Federate && req.Cad is { Any: true } ? req.Cad : null;
    var job = jobs.CreateJob();
    job.AddLog(!req.Federate
        ? "Trabajo iniciado: Solo descarga limpia."
        : cad == null
            ? "Trabajo iniciado: Descarga limpia + Federación en Navisworks."
            : "Trabajo iniciado: Descarga limpia + Federación en Navisworks + salidas AutoCAD (" +
              string.Join(", ", new[] { cad.Solids3d ? "DWG 3D Solid" : null, cad.Flatshot ? "Flatshot" : null, cad.Plan2d ? "Planta 2D" : null }
                  .Where(s => s != null)) + ").");

    _ = Task.Run(async () =>
    {
        try
        {
            var ct = job.Cts.Token;
            var allowedExt = new HashSet<string>(
                (req.Extensions ?? []).Select(e => e.StartsWith('.') ? e.ToLowerInvariant() : "." + e.ToLowerInvariant()),
                StringComparer.OrdinalIgnoreCase);

            var localFiles = await trimble.DownloadCleanAsync(
                req.AccessToken,
                req.ProjectId,
                req.Region,
                req.FolderIds,
                req.FileIds,
                allowedExt,
                req.PreferLightweight,
                req.OutputDirectory,
                req.Federate,
                job,
                ct);

            string? federatedPath = null;
            if (req.Federate)
            {
                var installs = navis.DetectInstallations();
                var install = installs.FirstOrDefault(i => string.Equals(i.RunnerPath, req.NavisworksRunnerPath, StringComparison.OrdinalIgnoreCase))
                              ?? installs.FirstOrDefault();

                federatedPath = await navis.FederateAsync(
                    install?.RunnerPath ?? req.NavisworksRunnerPath ?? string.Empty,
                    localFiles,
                    req.OutputDirectory,
                    req.OutputFileName,
                    req.OutputFormat,
                    req.OpenAfter && cad == null,
                    job,
                    ct,
                    maxPercent: cad == null ? 95 : 48);
                job.AddOutput(federatedPath);

                if (cad != null)
                {
                    if (install == null)
                        throw new InvalidOperationException("Las salidas AutoCAD necesitan Navisworks instalado para leer los modelos.");

                    var baseName = Path.GetFileNameWithoutExtension(federatedPath);
                    var outputs = await cadExport.RunAsync(install, federatedPath, req.OutputDirectory, baseName, cad, job, ct);
                    foreach (var o in outputs) job.AddOutput(o);

                    if (req.OpenAfter)
                        NavisworksService.OpenFile(federatedPath, job);
                }
            }

            job.Complete(federatedPath);
        }
        catch (OperationCanceledException)
        {
            job.Cancel();
            job.AddLog("Proceso detenido correctamente.");
        }
        catch (Exception ex)
        {
            job.Fail(ex.Message);
        }
    });

    return Results.Ok(new { jobId = job.JobId });
});

app.MapGet("/api/jobs/{jobId}", (string jobId, int? since, JobManager jobs) =>
{
    var job = jobs.GetJob(jobId);
    if (job == null)
        return Results.NotFound(new { error = "Trabajo no encontrado." });

    return Results.Ok(job.ToDto(since ?? 0));
});

app.MapPost("/api/jobs/{jobId}/cancel", (string jobId, JobManager jobs) =>
{
    var job = jobs.GetJob(jobId);
    if (job == null)
        return Results.NotFound(new { error = "Trabajo no encontrado." });

    job.Cancel();
    return Results.Ok(new { cancelled = true });
});

Console.WriteLine("=======================================================");
Console.WriteLine($"  Trimble Federation Gabotoxic Agent v{AgentVersion}");
Console.WriteLine("  Escuchando en: http://localhost:5179");
Console.WriteLine("  No cierres esta ventana mientras federas modelos.");
Console.WriteLine("=======================================================");

app.Run("http://localhost:5179");

