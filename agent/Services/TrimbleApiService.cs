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
            try
            {
                using var req = CreateRequest(HttpMethod.Get, $"{baseUrl}/projects/{projectId}", accessToken);
                using var res = await _http.SendAsync(req, ct);
                if (!res.IsSuccessStatusCode)
                    continue;

                using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
                if (doc.RootElement.TryGetProperty("rootId", out var rootIdEl) && rootIdEl.ValueKind == JsonValueKind.String)
                {
                    var rootId = rootIdEl.GetString()!;
                    return (baseUrl, rootId);
                }
            }
            catch (Exception ex)
            {
                lastError = ex;
            }
        }

        throw new InvalidOperationException(
            $"No se pudo obtener la carpeta raíz del proyecto {projectId} en Trimble Connect. {lastError?.Message}");
    }

    public async Task<List<FolderItemDto>> ListAllFoldersAsync(
        string accessToken,
        string projectId,
        string? region,
        CancellationToken ct = default)
    {
        var (baseUrl, rootId) = await ResolveProjectRootAsync(accessToken, projectId, region, ct);
        var folders = new List<FolderItemDto>
        {
            new(rootId, "Raíz del Proyecto", "/")
        };

        await CollectFoldersRecursiveAsync(baseUrl, accessToken, rootId, "", folders, ct);
        return folders;
    }

    private async Task CollectFoldersRecursiveAsync(
        string baseUrl,
        string accessToken,
        string folderId,
        string currentPath,
        List<FolderItemDto> acc,
        CancellationToken ct)
    {
        var items = await GetFolderItemsAsync(baseUrl, accessToken, folderId, ct);
        foreach (var item in items.Where(i => string.Equals(i.Type, "FOLDER", StringComparison.OrdinalIgnoreCase)))
        {
            var path = string.IsNullOrEmpty(currentPath) ? $"/{item.Name}" : $"{currentPath}/{item.Name}";
            acc.Add(new FolderItemDto(item.Id, item.Name, path));
            await CollectFoldersRecursiveAsync(baseUrl, accessToken, item.Id, path, acc, ct);
        }
    }

    public async Task<(int Downloaded, int Skipped, List<string> LocalFiles)> DownloadCleanAsync(
        string accessToken,
        string projectId,
        string? region,
        List<string>? selectedFolderIds,
        HashSet<string> allowedExtensions,
        string outputDirectory,
        List<string> logs,
        CancellationToken ct = default)
    {
        var (baseUrl, rootId) = await ResolveProjectRootAsync(accessToken, projectId, region, ct);
        logs.Add($"Servidor regional detectado: {baseUrl}");

        var modelsRoot = Path.Combine(outputDirectory, "Modelos");
        Directory.CreateDirectory(modelsRoot);

        var manifestPath = Path.Combine(outputDirectory, ".trimble_federator_state.json");
        var manifest = LoadManifest(manifestPath);

        var targetSet = selectedFolderIds is { Count: > 0 }
            ? new HashSet<string>(selectedFolderIds, StringComparer.OrdinalIgnoreCase)
            : null;

        var discoveredFiles = new List<(TrimbleItem File, string RelativeFolder)>();
        await CollectFilesRecursiveAsync(
            baseUrl,
            accessToken,
            rootId,
            "",
            targetSet,
            parentSelected: targetSet == null || targetSet.Contains(rootId),
            allowedExtensions,
            discoveredFiles,
            ct);

        logs.Add($"Archivos coincidentes encontrados en Trimble Connect: {discoveredFiles.Count}");

        int downloaded = 0;
        int skipped = 0;
        var localFiles = new List<string>();

        foreach (var (file, relFolder) in discoveredFiles)
        {
            var safeFileName = SanitizePathSegment(file.Name);
            var relativePath = string.IsNullOrEmpty(relFolder)
                ? safeFileName
                : Path.Combine(relFolder, safeFileName);
            var localPath = Path.Combine(modelsRoot, relativePath);

            Directory.CreateDirectory(Path.GetDirectoryName(localPath)!);

            if (manifest.TryGetValue(file.Id, out var prev) &&
                File.Exists(localPath) &&
                IsUnchanged(prev, file))
            {
                skipped++;
                localFiles.Add(localPath);
                logs.Add($"[Sin cambios] {relativePath}");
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
            logs.Add($"[Descargado] {relativePath}");
        }

        SaveManifest(manifestPath, manifest);
        return (downloaded, skipped, localFiles);
    }

    private async Task CollectFilesRecursiveAsync(
        string baseUrl,
        string accessToken,
        string folderId,
        string relativeFolder,
        HashSet<string>? targetFolderIds,
        bool parentSelected,
        HashSet<string> allowedExtensions,
        List<(TrimbleItem File, string RelativeFolder)> acc,
        CancellationToken ct)
    {
        var items = await GetFolderItemsAsync(baseUrl, accessToken, folderId, ct);
        var includeThisFolder = targetFolderIds == null || targetFolderIds.Contains(folderId);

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
                    parentSelected || includeThisFolder,
                    allowedExtensions,
                    acc,
                    ct);
            }
            else if (string.Equals(item.Type, "FILE", StringComparison.OrdinalIgnoreCase) && includeThisFolder)
            {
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
