namespace TrimbleFederatorAgent.Models;

public record NavisworksInstallation(string Name, string RunnerPath, int Year);

public record FoldersRequest(string AccessToken, string ProjectId, string? Region);

public record FolderItemDto(string Id, string Name, string Path);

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
    bool PreferLightweight = true
);

public record TrimbleItem(
    string Id,
    string Name,
    string Type,
    string? VersionId,
    string? Md5,
    string? ParentId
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
    List<string> Logs
);
