using TrimbleFederatorAgent.Models;
using TrimbleFederatorAgent.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHttpClient<TrimbleApiService>(client =>
{
    client.Timeout = TimeSpan.FromMinutes(15);
});
builder.Services.AddSingleton<NavisworksService>();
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

app.MapGet("/api/health", (NavisworksService navis) =>
{
    var installations = navis.DetectInstallations();
    return Results.Ok(new
    {
        status = "ok",
        version = "1.1.0",
        navisworksInstallations = installations
    });
});

app.MapPost("/api/folders", async (FoldersRequest req, TrimbleApiService trimble, CancellationToken ct) =>
{
    try
    {
        if (string.IsNullOrWhiteSpace(req.AccessToken) || string.IsNullOrWhiteSpace(req.ProjectId))
            return Results.BadRequest(new { error = "Falta accessToken o projectId." });

        var folders = await trimble.ListAllFoldersAsync(req.AccessToken, req.ProjectId, req.Region, ct);
        return Results.Ok(new { folders });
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
    JobManager jobs) =>
{
    if (string.IsNullOrWhiteSpace(req.AccessToken) || string.IsNullOrWhiteSpace(req.ProjectId))
        return Results.BadRequest(new { error = "Falta accessToken o projectId." });

    if (string.IsNullOrWhiteSpace(req.OutputDirectory))
        return Results.BadRequest(new { error = "Debes especificar una carpeta local de salida." });

    var job = jobs.CreateJob();
    job.AddLog(req.Federate ? "Trabajo iniciado: Descarga limpia + Federación en Navisworks." : "Trabajo iniciado: Solo descarga limpia.");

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
                allowedExt,
                req.PreferLightweight,
                req.OutputDirectory,
                req.Federate,
                job,
                ct);

            string? federatedPath = null;
            if (req.Federate)
            {
                var runnerPath = string.IsNullOrWhiteSpace(req.NavisworksRunnerPath)
                    ? navis.DetectInstallations().FirstOrDefault()?.RunnerPath
                    : req.NavisworksRunnerPath;

                federatedPath = await navis.FederateAsync(
                    runnerPath ?? string.Empty,
                    localFiles,
                    req.OutputDirectory,
                    req.OutputFileName,
                    req.OutputFormat,
                    req.OpenAfter,
                    job,
                    ct);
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
Console.WriteLine("  Trimble Federation Gabotoxic Agent v1.1.0");
Console.WriteLine("  Escuchando en: http://localhost:5179");
Console.WriteLine("  No cierres esta ventana mientras federas modelos.");
Console.WriteLine("=======================================================");

app.Run("http://localhost:5179");
