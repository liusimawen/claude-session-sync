using System.Text.Json;
using System.Text.Json.Nodes;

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
            entries);
        File.WriteAllText(
            Path.Combine(backupDirectory, ManifestFileName),
            JsonSerializer.Serialize(manifest, JsonOptions));

        try
        {
            foreach (var action in plan.Actions)
            {
                AtomicCopy(action.SourcePath, action.DestinationPath, action.SessionIdOverride);
            }
        }
        catch
        {
            RestoreInternal(backupDirectory, manifest);
            throw;
        }

        return new ApplyResult(backupDirectory, plan.Actions.Count);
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
        foreach (var entry in manifest.Entries.Reverse())
        {
            EnsureContainedPath(sessionRoot, entry.DestinationPath, "备份目标超出 Claude 任务索引目录");
            if (entry.ExistedBefore)
            {
                if (string.IsNullOrWhiteSpace(entry.BackupRelativePath))
                {
                    throw new InvalidDataException($"备份项缺少文件：{entry.DestinationPath}");
                }

                var source = Path.Combine(backupDirectory, entry.BackupRelativePath);
                EnsureContainedPath(fullBackupDirectory, source, "备份文件路径无效");
                if (!File.Exists(source))
                {
                    throw new FileNotFoundException("备份文件不存在。", source);
                }

                AtomicCopy(source, entry.DestinationPath);
            }
            else if (File.Exists(entry.DestinationPath))
            {
                File.Delete(entry.DestinationPath);
            }
        }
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
