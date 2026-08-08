using System.Globalization;
using System.Text.Json;

namespace ClaudeLocalSessionSync;

public static class SessionScanner
{
    public static ScanResult Scan(AppPaths paths)
    {
        var warnings = new List<ScanWarning>();
        var scopes = DiscoverScopes(paths.DesktopSessionRoot, warnings);
        var transcriptIds = DiscoverTranscriptIds(paths.TranscriptRoot, warnings);
        var sessions = new List<LocalSession>();
        var skipped = 0;

        foreach (var scope in scopes)
        {
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(scope.DirectoryPath, "local_*.json", SearchOption.TopDirectoryOnly);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                warnings.Add(new ScanWarning(scope.DirectoryPath, $"无法读取账号任务目录：{exception.Message}"));
                continue;
            }

            foreach (var file in files)
            {
                if (!TryReadSession(scope, file, out var session, out var warning))
                {
                    warnings.Add(new ScanWarning(file, warning));
                    continue;
                }

                if (!transcriptIds.Contains(session!.CliSessionId))
                {
                    skipped++;
                    continue;
                }

                sessions.Add(session);
            }
        }

        return new ScanResult(paths, scopes, sessions, transcriptIds, warnings, skipped);
    }

    private static IReadOnlyList<AccountScope> DiscoverScopes(
        string root,
        ICollection<ScanWarning> warnings)
    {
        var scopes = new List<AccountScope>();
        try
        {
            foreach (var accountDirectory in Directory.EnumerateDirectories(root))
            {
                var accountId = Path.GetFileName(accountDirectory);
                if (!Guid.TryParse(accountId, out _))
                {
                    continue;
                }

                var organizationScopes = new List<AccountScope>();
                foreach (var organizationDirectory in Directory.EnumerateDirectories(accountDirectory))
                {
                    var organizationId = Path.GetFileName(organizationDirectory);
                    if (!Guid.TryParse(organizationId, out _))
                    {
                        continue;
                    }

                    organizationScopes.Add(new AccountScope(accountId, organizationId, organizationDirectory));
                }

                scopes.AddRange(SelectScopesForAccount(organizationScopes));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            warnings.Add(new ScanWarning(root, $"无法扫描账号目录：{exception.Message}"));
        }

        return scopes
            .OrderBy(scope => scope.AccountId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(scope => scope.OrganizationId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static IReadOnlyList<AccountScope> SelectScopesForAccount(IReadOnlyList<AccountScope> candidates)
    {
        if (candidates.Count <= 1)
        {
            return candidates;
        }

        var withSessions = candidates
            .Where(scope => HasLocalSessionFiles(scope.DirectoryPath))
            .ToList();

        return withSessions.Count > 0 ? withSessions : candidates;
    }

    private static bool HasLocalSessionFiles(string directory)
    {
        try
        {
            return Directory.EnumerateFiles(directory, "local_*.json", SearchOption.TopDirectoryOnly).Any();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static IReadOnlySet<string> DiscoverTranscriptIds(
        string root,
        ICollection<ScanWarning> warnings)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var file in Directory.EnumerateFiles(root, "*.jsonl", SearchOption.AllDirectories))
            {
                ids.Add(Path.GetFileNameWithoutExtension(file));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            warnings.Add(new ScanWarning(root, $"无法完整扫描本地任务正文：{exception.Message}"));
        }

        return ids;
    }

    private static bool TryReadSession(
        AccountScope scope,
        string file,
        out LocalSession? session,
        out string warning)
    {
        session = null;
        warning = string.Empty;

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            var root = document.RootElement;
            var sessionId = ReadString(root, "sessionId");
            var cliSessionId = ReadString(root, "cliSessionId");
            if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(cliSessionId))
            {
                warning = "不是带本地正文的 Claude Code 任务，已跳过。";
                return false;
            }

            var modifiedAt = File.GetLastWriteTimeUtc(file);
            var activity = ReadTimestamp(root, "lastActivityAt") ?? modifiedAt;
            session = new LocalSession(
                scope,
                file,
                Path.GetFileName(file),
                sessionId,
                cliSessionId,
                activity,
                modifiedAt);
            return true;
        }
        catch (JsonException exception)
        {
            warning = $"任务索引不是有效 JSON：{exception.Message}";
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            warning = $"无法读取任务索引：{exception.Message}";
            return false;
        }
    }

    private static string? ReadString(JsonElement root, string propertyName)
    {
        return root.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static DateTimeOffset? ReadTimestamp(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(
                value.GetString(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal,
                out var parsed))
        {
            return parsed;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number))
        {
            try
            {
                return number > 100_000_000_000
                    ? DateTimeOffset.FromUnixTimeMilliseconds(number)
                    : DateTimeOffset.FromUnixTimeSeconds(number);
            }
            catch (ArgumentOutOfRangeException)
            {
                return null;
            }
        }

        return null;
    }
}

