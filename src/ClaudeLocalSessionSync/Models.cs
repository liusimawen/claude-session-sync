namespace ClaudeLocalSessionSync;

public sealed record AppPaths(
    string DesktopSessionRoot,
    string TranscriptRoot,
    string BackupRoot);

public sealed record AccountScope(
    string AccountId,
    string OrganizationId,
    string DirectoryPath)
{
    public string DisplayName => $"{Short(AccountId)}/{Short(OrganizationId)}";

    private static string Short(string value) =>
        value.Length <= 8 ? value : value[..8];
}

public sealed record LocalSession(
    AccountScope Scope,
    string MetadataPath,
    string FileName,
    string SessionId,
    string CliSessionId,
    DateTimeOffset LastActivityAt,
    DateTimeOffset FileModifiedAt,
    DateTimeOffset? RecordedActivityAt = null,
    string? Title = null,
    string ContentHash = "")
{
    public string ProgressJson { get; init; } = "{}";
    public string? Workspace { get; init; }
    public string? LastAssistantUuid { get; init; }
    public IReadOnlyList<string> PriorCliSessionIds { get; init; } = [];
}

public sealed record DeletionMarker(
    AccountScope Scope,
    string FilePath,
    string Id,
    DateTimeOffset DeletedAt,
    string ContentHash);

public sealed record ScanWarning(string FilePath, string Message);

public sealed record ScanResult(
    AppPaths Paths,
    IReadOnlyList<AccountScope> Scopes,
    IReadOnlyList<LocalSession> Sessions,
    IReadOnlySet<string> TranscriptIds,
    IReadOnlyList<ScanWarning> Warnings,
    int SkippedWithoutLocalTranscript)
{
    public IReadOnlyList<LocalSession> IndexedSessions { get; init; } = Sessions;
    public IReadOnlyList<DeletionMarker> DeletionMarkers { get; init; } = [];
    public IReadOnlyList<string> Errors { get; init; } = [];
}

public enum SyncActionKind
{
    Create,
    Delete,
    WriteDeletionMarker,
    Update
}

public sealed record SyncAction(
    SyncActionKind Kind,
    string CliSessionId,
    string SourcePath,
    string DestinationPath,
    AccountScope DestinationScope,
    string? SessionIdOverride = null,
    string? Title = null,
    DateTimeOffset? DeletedAt = null,
    string? ExpectedDestinationHash = null,
    string? ExpectedSourceHash = null,
    string? TitleOverride = null,
    string? Note = null);

public sealed record SyncPlan(
    ScanResult Scan,
    IReadOnlyList<SyncAction> Actions,
    IReadOnlyList<string> Conflicts)
{
    public bool IsComplete => Actions.Count == 0 && Conflicts.Count == 0;
}

public sealed record BackupEntry(
    string DestinationPath,
    bool ExistedBefore,
    string? BackupRelativePath);

public sealed record BackupManifest(
    int FormatVersion,
    DateTimeOffset CreatedAt,
    string DesktopSessionRoot,
    IReadOnlyList<BackupEntry> Entries,
    string? ToolVersion = null,
    string? ExecutablePath = null);

public sealed record ApplyResult(
    string BackupDirectory,
    int FilesCreated,
    int FilesDeleted = 0,
    int MarkersWritten = 0,
    int FilesUpdated = 0);
