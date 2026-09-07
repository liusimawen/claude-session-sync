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
    DateTimeOffset FileModifiedAt);

public sealed record ScanWarning(string FilePath, string Message);

public sealed record ScanResult(
    AppPaths Paths,
    IReadOnlyList<AccountScope> Scopes,
    IReadOnlyList<LocalSession> Sessions,
    IReadOnlySet<string> TranscriptIds,
    IReadOnlyList<ScanWarning> Warnings,
    int SkippedWithoutLocalTranscript);

public enum SyncActionKind
{
    Create
}

public sealed record SyncAction(
    SyncActionKind Kind,
    string CliSessionId,
    string SourcePath,
    string DestinationPath,
    AccountScope DestinationScope,
    string? SessionIdOverride = null);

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
    IReadOnlyList<BackupEntry> Entries);

public sealed record ApplyResult(string BackupDirectory, int FilesCreated);
