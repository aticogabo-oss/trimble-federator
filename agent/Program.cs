using TrimbleFederatorAgent.Models;
using TrimbleFederatorAgent.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHttpClient<TrimbleApiService>(client =>
{
    client.Timeout = TimeSpan.FromMinutes(15);
});
builder.Services.AddSingleton<NavisworksService>();

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

// CORS + Private Network Access (allows GitHub Pages / Trimble Connect Web to call http://localhost:5179)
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
        version = "1.0.0",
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
        return Results.Problem(detail: ex.Message, statusCode: 500, title: "Error consultando carpetas");
    }
});

app.MapPost("/api/run", async (
    RunJobRequest req,
    TrimbleApiService trimble,
    NavisworksService navis,
    CancellationToken ct) =>
{
    try
    {
        if (string.IsNullOrWhiteSpace(req.AccessToken) || string.IsNullOrWhiteSpace(req.ProjectId))
            return Results.BadRequest(new { error = "Falta accessToken o projectId." });

        if (string.IsNullOrWhiteSpace(req.OutputDirectory))
            return Results.BadRequest(new { error = "Debes especificar una carpeta local de salida." });

        var logs = new List<string>();
        var allowedExt = new HashSet<string>(
            (req.Extensions ?? []).Select(e => e.StartsWith('.') ? e.ToLowerInvariant() : "." + e.ToLowerInvariant()),
            StringComparer.OrdinalIgnoreCase);

        var (downloaded, skipped, localFiles) = await trimble.DownloadCleanAsync(
            req.AccessToken,
            req.ProjectId,
            req.Region,
            req.FolderIds,
            allowedExt,
            req.OutputDirectory,
            logs,
            ct);

        string? federatedPath = null;
        if (req.Federate)
        {
            var runnerPath = req.NavisworksRunnerPath;
            if (string.IsNullOrWhiteSpace(runnerPath))
            {
                runnerPath = navis.DetectInstallations().FirstOrDefault()?.RunnerPath;
            }

            federatedPath = await navis.FederateAsync(
                runnerPath ?? string.Empty,
                localFiles,
                req.OutputDirectory,
                req.OutputFileName,
                req.OutputFormat,
                req.OpenAfter,
                logs,
                ct);
        }

        return Results.Ok(new RunJobResponse(
            downloaded,
            skipped,
            localFiles.Count,
            federatedPath,
            logs));
    }
    catch (Exception ex)
    {
        return Results.Json(new { error = ex.Message }, statusCode: 500);
    }
});

Console.WriteLine("=======================================================");
Console.WriteLine("  Trimble Federation Gabotoxic Agent v1.0.0");
Console.WriteLine("  Escuchando en: http://localhost:5179");
Console.WriteLine("  No cierres esta ventana mientras federas modelos.");
Console.WriteLine("=======================================================");

app.Run("http://localhost:5179");
