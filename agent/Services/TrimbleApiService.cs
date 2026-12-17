using System.Net.Http.Headers;
using System.Text.Json;
using TrimbleFederatorAgent.Models;

namespace TrimbleFederatorAgent.Services;

public class TrimbleApiService
{
    private readonly HttpClient _http;
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private static readonly string[] RegionalBases =
    [
        "https://app.connect.trimble.com/tc/api/2.0",
        "https://app21.connect.trimble.com/tc/api/2.0",
        "https://app22.connect.trimble.com/tc/api/2.0",
        "https://app31.connect.trimble.com/tc/api/2.0",
        "https://app32.connect.trimble.com/tc/api/2.0"
    ];

    private static readonly HashSet<string> HeavyNativeExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".rvt", ".dwg"
    };

    private static readonly HashSet<string> LightweightExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".nwc", ".nwd", ".ifc"
    };

    public TrimbleApiService(HttpClient http)
    {
        _http = http;
    }

    public static string ResolveBaseUrl(string? region)
    {
        var r = (region ?? string.Empty).Trim().ToLowerInvariant();
        if (r.Contains("europe") || r == "eu") return "https://app21.connect.trimble.com/tc/api/2.0";
        if (r.Contains("uk")) return "https://app22.connect.trimble.com/tc/api/2.0";
        if (r.Contains("australia") || r == "ap2") return "https://app32.connect.trimble.com/tc/api/2.0";
        if (r.Contains("asia") || r == "ap") return "https://app31.connect.trimble.com/tc/api/2.0";
        return "https://app.connect.trimble.com/tc/api/2.0";
    }

    public async Task<(string BaseUrl, string RootFolderId)> ResolveProjectRootAsync(
        string accessToken,
        string projectId,
        string? region,
        CancellationToken ct = default)
    {
        var candidates = new List<string> { ResolveBaseUrl(region) };
        foreach (var b in RegionalBases)
        {
            if (!candidates.Contains(b, StringComparer.OrdinalIgnoreCase))
                candidates.Add(b);
        }

        Exception? lastError = null;
        foreach (var baseUrl in candidates)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var req = CreateRequest(HttpMethod.Get, $"{baseUrl}/projects/{projectId}", accessToken);
                using var res = await _http.SendAsync(req, ct);
                if (!res.IsSuccessStatusCode)
                    continue;

                using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
                if (doc.RootElement.TryGetProperty("rootId", out var rootIdEl) && rootIdEl.ValueKind == JsonValueKind.String)
                {
                    return (baseUrl, rootIdEl.GetString()!);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                lastError = ex;
            }
        }

        throw new InvalidOperationException(
            $"No se pudo obtener la carpeta raíz del proyecto {projectId} en Trimble Connect. {lastError?.Message}");
    }

    public async Task<(List<FolderItemDto> Folders, List<FileItemDto> Files)> ListTreeAsync(
        string accessToken,
        string projectId,
        string? region,
        CancellationToken ct = default)
    {
        var (baseUrl, rootId) = await ResolveProjectRootAsync(accessToken, projectId, region, ct);
        var folders = new List<FolderItemDto>
        {
            new(rootId, "Raíz del Proyecto", "/", null)
        };
        var files = new List<FileItemDto>();

        await CollectTreeRecursiveAsync(baseUrl, accessToken, rootId, "", folders, files, ct);
        return (folders, files);
    }

    private async Task CollectTreeRecursiveAsync(
        string baseUrl,
        string accessToken,
        string folderId,
        string currentPath,
        List<FolderItemDto> folders,
        List<FileItemDto> files,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var items = await GetFolderItemsAsync(baseUrl, accessToken, folderId, ct);
        var folderPath = string.IsNullOrEmpty(currentPath) ? "/" : currentPath;

        foreach (var item in items.Where(i => string.Equals(i.Type, "FILE", StringComparison.OrdinalIgnoreCase)))
        {
            files.Add(new FileItemDto(
                item.Id,
                item.Name,
                folderId,
                folderPath,
                Path.GetExtension(item.Name).ToLowerInvariant(),
                item.Size,
                item.ModifiedOn));
        }

        foreach (var item in items.Where(i => string.Equals(i.Type, "FOLDER", StringComparison.OrdinalIgnoreCase)))
        {
            var path = string.IsNullOrEmpty(currentPath) ? $"/{item.Name}" : $"{currentPath}/{item.Name}";
            folders.Add(new FolderItemDto(item.Id, item.Name, path, folderId));
            await CollectTreeRecursiveAsync(baseUrl, accessToken, item.Id, path, folders, files, ct);
        }
    }

    public async Task<List<string>> DownloadCleanAsync(
        string accessToken,
        string projectId,
        string? region,
        List<string>? selectedFolderIds,
        List<string>? selectedFileIds,
        HashSet<string> allowedExtensions,
        bool preferLightweight,
        string outputDirectory,
        bool willFederate,
        JobState job,
        CancellationToken ct = default)
    {
        job.SetProgress("Conectando con Trimble Connect...", 3);
        var (baseUrl, rootId) = await ResolveProjectRootAsync(accessToken, projectId, region, ct);
        job.AddLog($"Servidor regional detectado: {baseUrl}");

        var modelsRoot = Path.Combine(outputDirectory, "Modelos");
        Directory.CreateDirectory(modelsRoot);

        var manifestPath = Path.Combine(outputDirectory, ".trimble_federator_state.json");
        var manifest = LoadManifest(manifestPath);

        // Si llega una lista de archivos (árbol desplegable), manda sobre la selección por carpeta.
        var fileSet = selectedFileIds != null
            ? new HashSet<string>(selectedFileIds, StringComparer.OrdinalIgnoreCase)
            : null;
        var targetSet = fileSet == null && selectedFolderIds is { Count: > 0 }
            ? new HashSet<string>(selectedFolderIds, StringComparer.OrdinalIgnoreCase)
            : null;

        if (fileSet != null)
            job.AddLog($"Selección por archivo: {fileSet.Count} archivos marcados en el árbol.");

        job.SetProgress("Escaneando carpetas en Trimble Connect...", 8);
        var discoveredFiles = new List<(TrimbleItem File, string RelativeFolder)>();
        await CollectFilesRecursiveAsync(
            baseUrl,
            accessToken,
            rootId,
            "",
            targetSet,
            fileSet,
            allowedExtensions,
            discoveredFiles,
            ct);

        int omittedDuplicates = 0;
        if (preferLightweight && discoveredFiles.Count > 0)
        {
            var lightweightKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (f, relFolder) in discoveredFiles)
            {
                var ext = Path.GetExtension(f.Name);
                if (LightweightExts.Contains(ext))
                {
                    var key = $"{relFolder}|{Path.GetFileNameWithoutExtension(f.Name)}";
                    lightweightKeys.Add(key);
                }
            }

            var filtered = new List<(TrimbleItem File, string RelativeFolder)>();
            foreach (var entry in discoveredFiles)
            {
                var ext = Path.GetExtension(entry.File.Name);
                var key = $"{entry.RelativeFolder}|{Path.GetFileNameWithoutExtension(entry.File.Name)}";
                if (HeavyNativeExts.Contains(ext) && lightweightKeys.Contains(key))
                {
                    omittedDuplicates++;
                    job.AddLog($"[Omitido nativo duplicado] {Path.Combine(entry.RelativeFolder, entry.File.Name)} (ya existe versión ligera .nwc/.ifc)");
                    continue;
                }
                filtered.Add(entry);
            }
            discoveredFiles = filtered;
        }

        job.AddLog($"Archivos a procesar: {discoveredFiles.Count}" + (omittedDuplicates > 0 ? $" ({omittedDuplicates} nativos pesados omitidos por tener versión ligera)" : ""));

        int downloaded = 0;
        int skipped = 0;
        var localFiles = new List<string>();
        int total = discoveredFiles.Count;
        int maxDownloadPct = willFederate ? 45 : 98;

        for (int idx = 0; idx < total; idx++)
        {
            ct.ThrowIfCancellationRequested();
            var (file, relFolder) = discoveredFiles[idx];
            var safeFileName = SanitizePathSegment(file.Name);
            var relativePath = string.IsNullOrEmpty(relFolder)
                ? safeFileName
                : Path.Combine(relFolder, safeFileName);
            var localPath = Path.Combine(modelsRoot, relativePath);

            Directory.CreateDirectory(Path.GetDirectoryName(localPath)!);

            var pct = total == 0 ? maxDownloadPct : 10 + (int)((idx + 1) * (maxDownloadPct - 10) / (double)total);
            job.SetProgress($"Verificando/Descargando {idx + 1}/{total}: {file.Name}", pct);

            if (manifest.TryGetValue(file.Id, out var prev) &&
                File.Exists(localPath) &&
                IsUnchanged(prev, file))
            {
                skipped++;
                localFiles.Add(localPath);
                job.SetCounts(downloaded, skipped, omittedDuplicates, total);
                continue;
            }

            var downloadUrl = await GetDownloadUrlAsync(baseUrl, accessToken, file.Id, ct);
            var tmpPath = localPath + ".downloading";

            using (var res = await _http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                res.EnsureSuccessStatusCode();
                await using var stream = await res.Content.ReadAsStreamAsync(ct);
                await using var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None);
                await stream.CopyToAsync(fs, ct);
            }

            File.Move(tmpPath, localPath, overwrite: true);

            manifest[file.Id] = new SyncManifestEntry(
                file.Id,
                file.Name,
                file.VersionId,
                file.Md5,
                relativePath,
                DateTime.UtcNow);

            downloaded++;
            localFiles.Add(localPath);
            job.SetCounts(downloaded, skipped, omittedDuplicates, total);
            job.AddLog($"[Descargado {idx + 1}/{total}] {relativePath}");
        }

        if (skipped > 0)
            job.AddLog($"Se omitieron {skipped} archivos que ya estaban actualizados en tu PC (sin cambios).");

        SaveManifest(manifestPath, manifest);
        return localFiles;
    }

    private async Task CollectFilesRecursiveAsync(
        string baseUrl,
        string accessToken,
        string folderId,
        string relativeFolder,
        HashSet<string>? targetFolderIds,
        HashSet<string>? targetFileIds,
        HashSet<string> allowedExtensions,
        List<(TrimbleItem File, string RelativeFolder)> acc,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var items = await GetFolderItemsAsync(baseUrl, accessToken, folderId, ct);
        var includeThisFolder = targetFileIds != null || targetFolderIds == null || targetFolderIds.Contains(folderId);

        foreach (var item in items)
        {
            if (string.Equals(item.Type, "FOLDER", StringComparison.OrdinalIgnoreCase))
            {
                var nextRel = string.IsNullOrEmpty(relativeFolder)
                    ? SanitizePathSegment(item.Name)
                    : Path.Combine(relativeFolder, SanitizePathSegment(item.Name));

                await CollectFilesRecursiveAsync(
                    baseUrl,
                    accessToken,
                    item.Id,
                    nextRel,
                    targetFolderIds,
                    targetFileIds,
                    allowedExtensions,
                    acc,
                    ct);
            }
            else if (string.Equals(item.Type, "FILE", StringComparison.OrdinalIgnoreCase) && includeThisFolder)
            {
                if (targetFileIds != null && !targetFileIds.Contains(item.Id))
                    continue;

                var ext = Path.GetExtension(item.Name).ToLowerInvariant();
                if (allowedExtensions.Count == 0 || allowedExtensions.Contains(ext))
                {
                    acc.Add((item, relativeFolder));
                }
            }
        }
    }

    private async Task<List<TrimbleItem>> GetFolderItemsAsync(
        string baseUrl,
        string accessToken,
        string folderId,
        CancellationToken ct)
    {
        using var req = CreateRequest(HttpMethod.Get, $"{baseUrl}/folders/{folderId}/items", accessToken);
        using var res = await _http.SendAsync(req, ct);
        res.EnsureSuccessStatusCode();

        var json = await res.Content.ReadAsStringAsync(ct);
        var items = JsonSerializer.Deserialize<List<TrimbleItem>>(json, JsonOpts);
        return items ?? [];
    }

    private async Task<string> GetDownloadUrlAsync(
        string baseUrl,
        string accessToken,
        string fileId,
        CancellationToken ct)
    {
        string[] endpoints =
        [
            $"{baseUrl}/files/fs/{fileId}/downloadurl",
            $"{baseUrl}/files/{fileId}/downloadurl"
        ];

        foreach (var url in endpoints)
        {
            using var req = CreateRequest(HttpMethod.Get, url, accessToken);
            using var res = await _http.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode)
                continue;

            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.TryGetProperty("url", out var urlProp) && urlProp.ValueKind == JsonValueKind.String)
                return urlProp.GetString()!;
            if (doc.RootElement.TryGetProperty("downloadurl", out var dlProp) && dlProp.ValueKind == JsonValueKind.String)
                return dlProp.GetString()!;
        }

        throw new InvalidOperationException($"No se pudo obtener URL de descarga para el archivo {fileId}.");
    }

    private static bool IsUnchanged(SyncManifestEntry prev, TrimbleItem current)
    {
        if (!string.IsNullOrWhiteSpace(current.VersionId) &&
            string.Equals(prev.VersionId, current.VersionId, StringComparison.Ordinal))
            return true;

        if (!string.IsNullOrWhiteSpace(current.Md5) &&
            string.Equals(prev.Md5, current.Md5, StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    private static Dictionary<string, SyncManifestEntry> LoadManifest(string path)
    {
        if (!File.Exists(path))
            return new Dictionary<string, SyncManifestEntry>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<Dictionary<string, SyncManifestEntry>>(json, JsonOpts)
                ?? new Dictionary<string, SyncManifestEntry>(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, SyncManifestEntry>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void SaveManifest(string path, Dictionary<string, SyncManifestEntry> manifest)
    {
        var json = JsonSerializer.Serialize(manifest, JsonOpts);
        File.WriteAllText(path, json);
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, string url, string accessToken)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return req;
    }

    private static string SanitizePathSegment(string segment)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
            segment = segment.Replace(c, '_');
        return segment.Trim();
    }
}
