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
    bool OpenAfter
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

public record RunJobResponse(
    int DownloadedCount,
    int SkippedCount,
    int TotalFiles,
    string? FederatedOutputPath,
    List<string> Logs
);
