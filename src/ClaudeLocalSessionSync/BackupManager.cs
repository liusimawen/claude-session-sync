using System.Text.Json;
using System.Text.Json.Nodes;
using System.Globalization;
using System.Security.Cryptography;

namespace ClaudeLocalSessionSync;

public static class BackupManager
{
    private const string ManifestFileName = "manifest.json";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static ApplyResult Apply(SyncPlan plan)
    {
        if (plan.Conflicts.Count > 0)
        {
            throw new InvalidOperationException("存在冲突，已拒绝写入。请先查看 plan 输出。");
        }

        if (plan.Actions.Count == 0)
        {
            return new ApplyResult(string.Empty, 0);
        }

        // Check the whole plan before any write: a preview must not remove or
        // replace files that changed after scanning.
        foreach (var marker in plan.Scan.DeletionMarkers)
        {
            CheckSnapshot(marker.FilePath, marker.ContentHash);
        }

        var sourceContents = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var action in plan.Actions)
        {
            EnsureContainedPath(plan.Scan.Paths.DesktopSessionRoot, action.DestinationPath, "同步目标超出任务索引目录");
            CheckSnapshot(action.DestinationPath, action.ExpectedDestinationHash);
            if (action.Kind is SyncActionKind.Create or SyncActionKind.Update)
            {
                sourceContents[action.SourcePath] = CheckSnapshot(action.SourcePath, action.ExpectedSourceHash)
                    ?? throw new InvalidDataException($"源入口已不存在：{action.SourcePath}");
            }
            else if (action.Kind == SyncActionKind.WriteDeletionMarker && action.DeletedAt is null)
            {
                throw new InvalidDataException("删除标记缺少删除时间。");
            }
        }

        var backupDirectory = CreateUniqueBackupDirectory(plan.Scan.Paths.BackupRoot);
        var filesDirectory = Path.Combine(backupDirectory, "files");
        Directory.CreateDirectory(filesDirectory);

        var entries = new List<BackupEntry>();
        for (var index = 0; index < plan.Actions.Count; index++)
        {
            var action = plan.Actions[index];
            var existed = File.Exists(action.DestinationPath);
            string? relativeBackup = null;
            if (existed)
            {
                relativeBackup = Path.Combine("files", $"{index:D4}.json");
                File.Copy(action.DestinationPath, Path.Combine(backupDirectory, relativeBackup), true);
            }

            entries.Add(new BackupEntry(action.DestinationPath, existed, relativeBackup));
        }

        var manifest = new BackupManifest(
            1,
            DateTimeOffset.UtcNow,
            plan.Scan.Paths.DesktopSessionRoot,
            entries,
            Program.Version,
            Environment.ProcessPath);
        File.WriteAllText(
            Path.Combine(backupDirectory, ManifestFileName),
            JsonSerializer.Serialize(manifest, JsonOptions));

        try
        {
            foreach (var action in plan.Actions)
            {
                switch (action.Kind)
                {
                    case SyncActionKind.Create:
                    case SyncActionKind.Update:
                        WriteMetadata(action, sourceContents[action.SourcePath]);
                        break;
                    case SyncActionKind.Delete:
                        File.Delete(action.DestinationPath);
                        break;
                    case SyncActionKind.WriteDeletionMarker:
                        AtomicWrite(action.DestinationPath,
                            action.DeletedAt!.Value.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
                        break;
                    default:
                        throw new InvalidDataException($"未知同步操作：{action.Kind}");
                }
            }
        }
        catch
        {
            RestoreInternal(backupDirectory, manifest);
            throw;
        }

        return new ApplyResult(backupDirectory,
            plan.Actions.Count(action => action.Kind == SyncActionKind.Create),
            plan.Actions.Count(action => action.Kind == SyncActionKind.Delete),
            plan.Actions.Count(action => action.Kind == SyncActionKind.WriteDeletionMarker),
            plan.Actions.Count(action => action.Kind == SyncActionKind.Update));
    }

    public static BackupManifest ReadManifest(string backupDirectory)
    {
        var manifestPath = Path.Combine(Path.GetFullPath(backupDirectory), ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            throw new FileNotFoundException("备份清单不存在。", manifestPath);
        }

        var manifest = JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(manifestPath));
        if (manifest is null || manifest.FormatVersion != 1)
        {
            throw new InvalidDataException("无法识别该备份清单。");
        }

        return manifest;
    }

    public static int Restore(string backupDirectory)
    {
        var fullPath = Path.GetFullPath(backupDirectory);
        var manifest = ReadManifest(fullPath);
        RestoreInternal(fullPath, manifest);
        return manifest.Entries.Count;
    }

    private static void RestoreInternal(string backupDirectory, BackupManifest manifest)
    {
        var sessionRoot = Path.GetFullPath(manifest.DesktopSessionRoot);
        var fullBackupDirectory = Path.GetFullPath(backupDirectory);
        // Validate every entry before restoring any file.
        foreach (var entry in manifest.Entries)
        {
            EnsureContainedPath(sessionRoot, entry.DestinationPath, "备份目标超出 Claude 任务索引目录");
            if (entry.ExistedBefore)
            {
                if (string.IsNullOrWhiteSpace(entry.BackupRelativePath))
                {
                    throw new InvalidDataException($"备份项缺少文件：{entry.DestinationPath}");
                }

                var source = Path.Combine(fullBackupDirectory, entry.BackupRelativePath);
                EnsureContainedPath(fullBackupDirectory, source, "备份文件路径无效");
                if (!File.Exists(source))
                {
                    throw new FileNotFoundException("备份文件不存在。", source);
                }
            }
        }

        foreach (var entry in manifest.Entries.Reverse())
        {
            if (entry.ExistedBefore)
            {
                var source = Path.Combine(fullBackupDirectory, entry.BackupRelativePath!);
                AtomicCopy(source, entry.DestinationPath);
            }
            else if (File.Exists(entry.DestinationPath))
            {
                File.Delete(entry.DestinationPath);
            }
        }
    }

    private static byte[]? CheckSnapshot(string path, string? expectedHash)
    {
        var content = File.Exists(path) ? File.ReadAllBytes(path) : null;
        if (Directory.Exists(path) ||
            (expectedHash is null ? content is not null :
                content is null || Convert.ToHexString(SHA256.HashData(content)) != expectedHash))
        {
            throw new InvalidDataException($"文件状态在扫描后发生变化，请重新生成同步计划：{path}");
        }

        return content;
    }

    private static void AtomicWrite(string destination, string content)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, content);
            File.Move(temporary, destination, true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static void WriteMetadata(SyncAction action, byte[] sourceBytes)
    {
        var source = JsonNode.Parse(sourceBytes) as JsonObject
            ?? throw new InvalidDataException($"任务索引不是 JSON 对象：{action.SourcePath}");
        var metadata = source;
        if (action.Kind == SyncActionKind.Update)
        {
            metadata = JsonNode.Parse(File.ReadAllBytes(action.DestinationPath)) as JsonObject
                ?? throw new InvalidDataException($"任务索引不是 JSON 对象：{action.DestinationPath}");
            SessionProgress.Copy(source, metadata);
        }

        if (action.SessionIdOverride is not null)
        {
            metadata["sessionId"] = action.SessionIdOverride;
        }

        if (action.TitleOverride is not null)
        {
            metadata["title"] = action.TitleOverride;
            metadata["titleSource"] = "user";
        }

        AtomicWrite(action.DestinationPath, metadata.ToJsonString());
    }

    private static string CreateUniqueBackupDirectory(string root)
    {
        Directory.CreateDirectory(root);
        var prefix = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss");
        for (var suffix = 0; suffix < 1000; suffix++)
        {
            var name = suffix == 0 ? prefix : $"{prefix}-{suffix:D3}";
            var path = Path.Combine(root, name);
            if (Directory.Exists(path))
            {
                continue;
            }

            Directory.CreateDirectory(path);
            return path;
        }

        throw new IOException("无法创建唯一的备份目录。");
    }

    private static void AtomicCopy(
        string source,
        string destination,
        string? sessionIdOverride = null)
    {
        var destinationDirectory = Path.GetDirectoryName(destination)
            ?? throw new InvalidOperationException($"目标路径无效：{destination}");
        Directory.CreateDirectory(destinationDirectory);

        var temporary = Path.Combine(
            destinationDirectory,
            $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.tmp");
        try
        {
            if (sessionIdOverride is null)
            {
                File.Copy(source, temporary, true);
            }
            else
            {
                var metadata = JsonNode.Parse(File.ReadAllText(source)) as JsonObject
                    ?? throw new InvalidDataException($"任务索引不是 JSON 对象：{source}");
                metadata["sessionId"] = sessionIdOverride;
                File.WriteAllText(temporary, metadata.ToJsonString());
            }

            File.Move(temporary, destination, true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private static void EnsureContainedPath(string root, string candidate, string message)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(candidate));
        if (Path.IsPathRooted(relative) ||
            relative.Equals("..", StringComparison.Ordinal) ||
            relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
            relative.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"{message}：{candidate}");
        }
    }
}
