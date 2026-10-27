namespace ClaudeLocalSessionSync;

internal static class SessionPlanner
{
    public static void Build(ScanResult scan, HashSet<string> deleted, List<SyncAction> actions, List<string> conflicts)
    {
        var sessions = scan.Sessions.Where(session => !deleted.Contains(session.CliSessionId)).ToList();
        var effective = sessions.ToDictionary(session => session.MetadataPath, StringComparer.OrdinalIgnoreCase);
        var sources = new Dictionary<string, LocalSession>(effective, StringComparer.OrdinalIgnoreCase);
        var history = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var preferredIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var titleOverrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Desktop entry identity is stable across transcript rotations. A shared
        // transcript lineage distinguishes these from unrelated filename clashes.
        foreach (var family in sessions.GroupBy(session => session.SessionId, StringComparer.OrdinalIgnoreCase))
        {
            var members = family.ToList();
            if (members.Select(session => session.CliSessionId).Distinct(StringComparer.OrdinalIgnoreCase).Count() < 2 ||
                members.Any(session => string.IsNullOrWhiteSpace(session.Workspace)) ||
                members.Select(session => session.Workspace).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1 ||
                !Connected(members))
            {
                continue;
            }

            var canonical = Canonical(members, conflicts);
            if (canonical is null)
            {
                continue;
            }

            preferredIds[canonical.CliSessionId] = canonical.SessionId;
            foreach (var member in members)
            {
                if (!string.Equals(member.CliSessionId, canonical.CliSessionId, StringComparison.OrdinalIgnoreCase))
                {
                    history.Add(member.CliSessionId);
                }

                effective[member.MetadataPath] = WithProgress(member, canonical);
                sources[member.MetadataPath] = canonical;
            }
        }

        var reservedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in sessions.GroupBy(session => session.CliSessionId, StringComparer.OrdinalIgnoreCase))
        {
            var canonical = Canonical(group.ToList(), conflicts);
            if (canonical is null)
            {
                continue;
            }

            var isHistory = history.Contains(canonical.CliSessionId);
            var historicalTitle = isHistory ? HistoryTitle(canonical) : null;
            foreach (var scope in scan.Scopes)
            {
                var present = effective.Values.Where(session => session.Scope == scope &&
                    string.Equals(session.CliSessionId, canonical.CliSessionId, StringComparison.OrdinalIgnoreCase)).ToList();
                if (present.Count > 0)
                {
                    // A prior tool version created local_<cliId> aliases. Retain
                    // those aliases, but keep every alias at the same progress.
                    if (present.Count(session => !IsTranscriptAlias(session)) > 1)
                    {
                        conflicts.Add($"账号 {scope.DisplayName} 中任务 {canonical.CliSessionId} 有多个非备用入口，未自动处理。");
                    }

                    foreach (var target in present)
                    {
                        effective[target.MetadataPath] = WithProgress(target, canonical);
                        sources[target.MetadataPath] = canonical;
                        if (historicalTitle is not null)
                        {
                            titleOverrides[target.MetadataPath] = historicalTitle;
                        }
                    }

                    continue;
                }

                var id = isHistory ? FallbackId(canonical.CliSessionId) :
                    preferredIds.GetValueOrDefault(canonical.CliSessionId, canonical.SessionId);
                var destination = Path.Combine(scope.DirectoryPath,
                    id == canonical.SessionId ? canonical.FileName : $"{id}.json");
                if (File.Exists(destination) || reservedPaths.Contains(destination))
                {
                    id = FallbackId(canonical.CliSessionId);
                    destination = Path.Combine(scope.DirectoryPath, $"{id}.json");
                    if (File.Exists(destination) || reservedPaths.Contains(destination))
                    {
                        conflicts.Add($"目标文件及备用入口均被占用，未覆盖：{destination}");
                        continue;
                    }
                }

                reservedPaths.Add(destination);
                actions.Add(new SyncAction(SyncActionKind.Create, canonical.CliSessionId, canonical.MetadataPath,
                    destination, scope, id == canonical.SessionId ? null : id,
                    historicalTitle ?? canonical.Title, ExpectedSourceHash: canonical.ContentHash,
                    TitleOverride: historicalTitle,
                    Note: isHistory ? "切换原入口前保留历史正文分支，不合并或修改 JSONL" : null));
            }
        }

        foreach (var target in sessions)
        {
            var desired = effective[target.MetadataPath];
            var title = titleOverrides.GetValueOrDefault(target.MetadataPath);
            if (target.ProgressJson == desired.ProgressJson && (title is null || title == target.Title))
            {
                continue;
            }

            var source = sources[target.MetadataPath];
            actions.Add(new SyncAction(SyncActionKind.Update, desired.CliSessionId, source.MetadataPath,
                target.MetadataPath, target.Scope, Title: title ?? target.Title,
                ExpectedDestinationHash: target.ContentHash, ExpectedSourceHash: source.ContentHash,
                TitleOverride: title,
                Note: $"正文 {target.CliSessionId} → {desired.CliSessionId}；活动时间 {Activity(target.RecordedActivityAt)} → {Activity(desired.RecordedActivityAt)}；保留原入口 ID 和账号设置"));
        }
    }

    private static LocalSession? Canonical(List<LocalSession> members, List<string> conflicts)
    {
        var statesDiffer = members.Select(session => session.ProgressJson).Distinct(StringComparer.Ordinal).Skip(1).Any();
        if (statesDiffer && members.Any(session => session.RecordedActivityAt is null))
        {
            conflicts.Add($"任务「{members[0].Title}」缺少有效活动时间，无法安全更新正文进度。");
            return null;
        }

        var ordered = members.OrderByDescending(session => session.RecordedActivityAt)
            .ThenBy(session => session.MetadataPath, StringComparer.OrdinalIgnoreCase).ToList();
        var newest = ordered[0];
        var tied = ordered.Where(session => session.RecordedActivityAt == newest.RecordedActivityAt).ToList();
        if (tied.Select(session => session.CliSessionId).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1 ||
            tied.Where(session => session.LastAssistantUuid is not null).Select(session => session.LastAssistantUuid)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
        {
            conflicts.Add($"任务「{newest.Title}」在相同活动时间存在不同正文或消息分支，无法判断最新进度。");
            return null;
        }

        return newest;
    }

    private static LocalSession WithProgress(LocalSession target, LocalSession source) => target with
    {
        CliSessionId = source.CliSessionId,
        LastActivityAt = source.LastActivityAt,
        RecordedActivityAt = source.RecordedActivityAt,
        ProgressJson = source.ProgressJson,
        LastAssistantUuid = source.LastAssistantUuid,
        PriorCliSessionIds = source.PriorCliSessionIds
    };

    private static bool Connected(List<LocalSession> members)
    {
        var reached = new HashSet<LocalSession> { members[0] };
        while (true)
        {
            var next = members.Where(candidate => !reached.Contains(candidate) && reached.Any(member =>
                member.PriorCliSessionIds.Append(member.CliSessionId).Intersect(
                    candidate.PriorCliSessionIds.Append(candidate.CliSessionId), StringComparer.OrdinalIgnoreCase).Any())).ToList();
            if (next.Count == 0)
            {
                return reached.Count == members.Count;
            }

            reached.UnionWith(next);
        }
    }

    private static bool IsTranscriptAlias(LocalSession session) =>
        string.Equals(session.SessionId, $"local_{session.CliSessionId}", StringComparison.OrdinalIgnoreCase);

    private static string Activity(DateTimeOffset? value) =>
        value?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz") ?? "未知";

    private static string HistoryTitle(LocalSession session)
    {
        var suffix = $"（历史分支 {session.CliSessionId[..Math.Min(8, session.CliSessionId.Length)]}）";
        var title = session.Title ?? "本地任务";
        return title.EndsWith(suffix, StringComparison.Ordinal) ? title : title + suffix;
    }

    private static string FallbackId(string cliSessionId) => Guid.TryParse(cliSessionId, out var id)
        ? $"local_{id:D}"
        : throw new InvalidDataException($"Claude Code 任务 ID 不是有效 UUID：{cliSessionId}");
}
