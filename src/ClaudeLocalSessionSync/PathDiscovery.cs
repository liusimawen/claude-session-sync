namespace ClaudeLocalSessionSync;

public static class PathDiscovery
{
    private const string SessionDirectoryName = "claude-code-sessions";

    public static AppPaths Discover(CliOptions options)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
        {
            throw new DirectoryNotFoundException("无法确定当前用户主目录。");
        }

        var sessionRoot = options.DesktopRoot is not null
            ? NormalizeDesktopRoot(options.DesktopRoot)
            : DiscoverDesktopSessionRoot(home);

        var transcriptRoot = options.TranscriptRoot is not null
            ? Path.GetFullPath(options.TranscriptRoot)
            : options.ClaudeRoot is not null
                ? Path.Combine(Path.GetFullPath(options.ClaudeRoot), "projects")
                : Path.Combine(home, ".claude", "projects");

        if (!Directory.Exists(transcriptRoot))
        {
            throw new DirectoryNotFoundException($"未找到本地任务正文目录：{transcriptRoot}");
        }

        var backupRoot = options.BackupRoot is not null
            ? Path.GetFullPath(options.BackupRoot)
            : GetDefaultBackupRoot(home);

        return new AppPaths(sessionRoot, transcriptRoot, backupRoot);
    }

    public static string NormalizeDesktopRoot(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (string.Equals(
                Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
                SessionDirectoryName,
                StringComparison.OrdinalIgnoreCase))
        {
            return RequireDirectory(fullPath);
        }

        return RequireDirectory(Path.Combine(fullPath, SessionDirectoryName));
    }

    private static string DiscoverDesktopSessionRoot(string home)
    {
        var candidates = new List<string>();

        if (OperatingSystem.IsWindows())
        {
            AddWindowsCandidates(candidates);
        }
        else if (OperatingSystem.IsMacOS())
        {
            AddMacCandidates(candidates, home);
        }
        else
        {
            throw new PlatformNotSupportedException("Claude Desktop 本地任务同步目前只支持 Windows 和 macOS。");
        }

        var existing = candidates
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(Directory.Exists)
            .Select(path => new
            {
                Path = Path.GetFullPath(path),
                SessionCount = SafeCountSessions(path),
                ModifiedAt = Directory.GetLastWriteTimeUtc(path)
            })
            .OrderByDescending(item => item.SessionCount)
            .ThenByDescending(item => item.ModifiedAt)
            .ToList();

        if (existing.Count == 0)
        {
            var checkedPaths = string.Join(Environment.NewLine, candidates.Select(path => $"  - {path}"));
            throw new DirectoryNotFoundException(
                $"未找到 Claude Desktop 本地任务索引。检查过：{Environment.NewLine}{checkedPaths}{Environment.NewLine}" +
                "可使用 --desktop-root 手动指定 Claude 数据目录或 claude-code-sessions 目录。");
        }

        return existing[0].Path;
    }

    private static void AddWindowsCandidates(List<string> candidates)
    {
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        if (!string.IsNullOrWhiteSpace(roaming))
        {
            candidates.Add(Path.Combine(roaming, "Claude", SessionDirectoryName));
        }

        if (string.IsNullOrWhiteSpace(local))
        {
            return;
        }

        candidates.Add(Path.Combine(local, "Claude", SessionDirectoryName));
        var packages = Path.Combine(local, "Packages");
        if (!Directory.Exists(packages))
        {
            return;
        }

        try
        {
            foreach (var package in Directory.EnumerateDirectories(packages, "Claude_*", SearchOption.TopDirectoryOnly))
            {
                candidates.Add(Path.Combine(
                    package,
                    "LocalCache",
                    "Roaming",
                    "Claude",
                    SessionDirectoryName));
            }
        }
        catch (UnauthorizedAccessException)
        {
            // The explicit --desktop-root option remains available.
        }
    }

    private static void AddMacCandidates(List<string> candidates, string home)
    {
        candidates.Add(Path.Combine(
            home,
            "Library",
            "Application Support",
            "Claude",
            SessionDirectoryName));

        var containers = Path.Combine(home, "Library", "Containers");
        if (!Directory.Exists(containers))
        {
            return;
        }

        try
        {
            foreach (var container in Directory.EnumerateDirectories(containers, "*Claude*", SearchOption.TopDirectoryOnly))
            {
                candidates.Add(Path.Combine(
                    container,
                    "Data",
                    "Library",
                    "Application Support",
                    "Claude",
                    SessionDirectoryName));
            }
        }
        catch (UnauthorizedAccessException)
        {
            // macOS privacy controls can deny Containers enumeration.
        }
    }

    private static string GetDefaultBackupRoot(string home)
    {
        if (OperatingSystem.IsWindows())
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(local, "ClaudeLocalSessionSync", "backups");
        }

        return Path.Combine(
            home,
            "Library",
            "Application Support",
            "ClaudeLocalSessionSync",
            "backups");
    }

    private static int SafeCountSessions(string root)
    {
        try
        {
            return Directory.EnumerateFiles(root, "local_*.json", SearchOption.AllDirectories).Count();
        }
        catch
        {
            return 0;
        }
    }

    private static string RequireDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            throw new DirectoryNotFoundException($"目录不存在：{path}");
        }

        return Path.GetFullPath(path);
    }
}

