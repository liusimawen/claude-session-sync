using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace ClaudeLocalSessionSync;

public static class SessionScanner
{
    public static ScanResult Scan(AppPaths paths)
    {
        var warnings = new List<ScanWarning>();
        var errors = new List<string>();
        var scopes = DiscoverScopes(paths.DesktopSessionRoot, warnings, errors);
        var transcriptIds = DiscoverTranscriptIds(paths.TranscriptRoot, warnings);
        var sessions = new List<LocalSession>();
        var indexedSessions = new List<LocalSession>();
        var deletions = new List<DeletionMarker>();
        var skipped = 0;

        foreach (var scope in scopes)
        {
            IEnumerable<string> files;
            try
            {
                files = Directory.GetFiles(scope.DirectoryPath, "local_*.json");
                foreach (var markerPath in Directory.GetFiles(scope.DirectoryPath, "deleted_*"))
                {
                    try
                    {
                        var id = Path.GetFileName(markerPath)["deleted_".Length..];
                        var content = File.ReadAllBytes(markerPath);
                        if (!Guid.TryParseExact(id, "D", out _) ||
                            !long.TryParse(System.Text.Encoding.UTF8.GetString(content).Trim(), NumberStyles.None,
                                CultureInfo.InvariantCulture, out var timestamp))
                        {
                            throw new InvalidDataException("删除标记必须包含 UUID 文件名和 Unix 毫秒时间戳。");
                        }

                        deletions.Add(new DeletionMarker(scope, markerPath, id,
                            DateTimeOffset.FromUnixTimeMilliseconds(timestamp), Convert.ToHexString(SHA256.HashData(content))));
                    }
                    catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentOutOfRangeException)
                    {
                        errors.Add($"无法识别或读取删除标记，已拒绝同步：{markerPath}（{exception.Message}）");
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                warnings.Add(new ScanWarning(scope.DirectoryPath, $"无法读取账号任务目录：{exception.Message}"));
                errors.Add($"账号目录读取不完整，无法安全判断删除状态：{scope.DirectoryPath}");
                continue;
            }

            foreach (var file in files)
            {
                if (!TryReadSession(scope, file, out var session, out var warning))
                {
                    warnings.Add(new ScanWarning(file, warning));
                    continue;
                }

                indexedSessions.Add(session!);
                if (!transcriptIds.Contains(session!.CliSessionId))
                {
                    skipped++;
                    continue;
                }

                sessions.Add(session);
            }
        }

        return new ScanResult(paths, scopes, sessions, transcriptIds, warnings, skipped)
        {
            IndexedSessions = indexedSessions,
            DeletionMarkers = deletions,
            Errors = errors
        };
    }

    private static IReadOnlyList<AccountScope> DiscoverScopes(
        string root,
        ICollection<ScanWarning> warnings,
        ICollection<string> errors)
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
            errors.Add($"账号目录扫描不完整，已拒绝同步：{root}");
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
            return Directory.EnumerateFiles(directory, "local_*.json").Any() ||
                Directory.EnumerateFiles(directory, "deleted_*").Any();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Include an unreadable scope so Scan reports a blocking error instead of ignoring deletions.
            return true;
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
            var content = File.ReadAllBytes(file);
            using var document = JsonDocument.Parse(content);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                warning = "任务索引不是 JSON 对象，已跳过。";
                return false;
            }
            var sessionId = ReadString(root, "sessionId");
            var cliSessionId = ReadString(root, "cliSessionId");
            if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(cliSessionId))
            {
                warning = "不是带本地正文的 Claude Code 任务，已跳过。";
                return false;
            }

            var modifiedAt = File.GetLastWriteTimeUtc(file);
            var recordedActivity = ReadTimestamp(root, "lastActivityAt");
            var activity = recordedActivity ?? modifiedAt;
            session = new LocalSession(
                scope,
                file,
                Path.GetFileName(file),
                sessionId,
                cliSessionId,
                activity,
                modifiedAt,
                recordedActivity,
                ReadString(root, "title"),
                Convert.ToHexString(SHA256.HashData(content)))
            {
                ProgressJson = SessionProgress.Extract(root),
                Workspace = ReadString(root, "cwd"),
                LastAssistantUuid = ReadString(root, "lastAssistantUuid"),
                PriorCliSessionIds = root.TryGetProperty("priorCliSessionIds", out var prior) && prior.ValueKind == JsonValueKind.Array
                    ? prior.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.String)
                        .Select(value => value.GetString()!).ToArray()
                    : []
            };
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

