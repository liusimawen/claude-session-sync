namespace ClaudeLocalSessionSync;

public static class SyncPlanner
{
    public static SyncPlan Build(ScanResult scan)
    {
        var actions = new List<SyncAction>();
        var conflicts = new List<string>();
        var accountsWithMultipleOrganizations = scan.Scopes
            .GroupBy(scope => scope.AccountId, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Select(scope => scope.OrganizationId).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
            .ToList();

        foreach (var account in accountsWithMultipleOrganizations)
        {
            conflicts.Add(
                $"账号 {Short(account.Key)} 同时存在 {account.Count()} 个组织目录；为避免组织间混用，已拒绝自动同步。");
        }

        if (conflicts.Count > 0)
        {
            return new SyncPlan(scan, actions, conflicts);
        }

        var canonicalSessions = scan.Sessions
            .GroupBy(session => session.CliSessionId, StringComparer.OrdinalIgnoreCase)
            .Select(group => group
                .OrderByDescending(session => session.LastActivityAt)
                .ThenByDescending(session => session.FileModifiedAt)
                .ThenBy(session => session.MetadataPath, StringComparer.OrdinalIgnoreCase)
                .First())
            .ToList();

        var sessionsByScope = scan.Sessions
            .GroupBy(session => session.Scope.DirectoryPath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.ToLookup(session => session.CliSessionId, StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase);

        foreach (var canonical in canonicalSessions)
        {
            foreach (var scope in scan.Scopes)
            {
                var present = sessionsByScope.TryGetValue(scope.DirectoryPath, out var lookup)
                    ? lookup[canonical.CliSessionId].ToList()
                    : [];

                if (present.Count > 0)
                {
                    if (present.Count > 1)
                    {
                        conflicts.Add(
                            $"账号 {scope.DisplayName} 中任务 {Short(canonical.CliSessionId)} 有重复索引，未自动处理。");
                    }

                    continue;
                }

                var destination = Path.Combine(scope.DirectoryPath, canonical.FileName);
                string? sessionIdOverride = null;
                if (File.Exists(destination))
                {
                    sessionIdOverride = CreateFallbackSessionId(canonical.CliSessionId);
                    destination = Path.Combine(scope.DirectoryPath, $"{sessionIdOverride}.json");
                    if (File.Exists(destination))
                    {
                        conflicts.Add(
                            $"目标文件及备用入口均被另一任务占用，未覆盖：{destination}");
                        continue;
                    }
                }

                actions.Add(new SyncAction(
                    SyncActionKind.Create,
                    canonical.CliSessionId,
                    canonical.MetadataPath,
                    destination,
                    scope,
                    sessionIdOverride));
            }
        }

        return new SyncPlan(scan, actions, conflicts);
    }

    private static string CreateFallbackSessionId(string cliSessionId)
    {
        if (!Guid.TryParse(cliSessionId, out var parsed))
        {
            throw new InvalidDataException($"Claude Code 任务 ID 不是有效 UUID：{cliSessionId}");
        }

        return $"local_{parsed:D}";
    }

    private static string Short(string value) => value.Length <= 8 ? value : value[..8];
}
