namespace TrimbleFederatorAgent.Models;

public record NavisworksInstallation(string Name, string RunnerPath, int Year)
{
    public string InstallDir => Path.GetDirectoryName(RunnerPath) ?? string.Empty;
    public string RoamerPath => Path.Combine(InstallDir, "Roamer.exe");
}

public record AutocadInstallation(string Name, string ConsolePath, int Year);

public record FoldersRequest(string AccessToken, string ProjectId, string? Region);

public record FolderItemDto(string Id, string Name, string Path, string? ParentId);

public record FileItemDto(
    string Id,
    string Name,
    string FolderId,
    string FolderPath,
    string Extension,
    long? Size,
    string? ModifiedOn);

public record CadOutputOptions(
    bool Solids3d = false,
    bool Flatshot = false,
    List<string>? FlatshotViews = null,
    bool Plan2d = false,
    bool IncludeHiddenLines = false,
    bool KeepRealCoordinates = true,
    string? AutocadConsolePath = null,
    bool ReuseExtraction = true
)
{
    public bool Any => Solids3d || Flatshot || Plan2d;
}

public record RunJobRequest(
    string AccessToken,
    string ProjectId,
    string? Region,
    List<string>? FolderIds,
    List<string>? Extensions,
    string OutputDirectory,
    string OutputFileName,
    string OutputFormat,
    string? NavisworksRunnerPath,
    bool Federate,
    bool OpenAfter,
    bool PreferLightweight = true,
    List<string>? FileIds = null,
    CadOutputOptions? Cad = null
);

public record TrimbleItem(
    string Id,
    string Name,
    string Type,
    string? VersionId,
    string? Md5,
    string? ParentId,
    long? Size = null,
    string? ModifiedOn = null
);

public record SyncManifestEntry(
    string FileId,
    string Name,
    string? VersionId,
    string? Md5,
    string RelativePath,
    DateTime UpdatedUtc
);

public record JobStatusDto(
    string JobId,
    string State,
    string Stage,
    int Percent,
    int DownloadedCount,
    int SkippedCount,
    int OmittedDuplicatesCount,
    int TotalFiles,
    string? FederatedOutputPath,
    string? Error,
    List<string> Logs,
    List<string> OutputFiles
);
