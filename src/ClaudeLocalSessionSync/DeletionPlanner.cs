namespace ClaudeLocalSessionSync;

internal static class DeletionPlanner
{
    // A native marker can name either a CLI transcript or a Desktop entry. Only
    // unambiguous entry IDs may be translated into a transcript-wide deletion.
    public static HashSet<string> Build(ScanResult scan, List<SyncAction> actions, List<string> conflicts)
    {
        var suppressed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var groups = new Dictionary<string, List<DeletionMarker>>(StringComparer.OrdinalIgnoreCase);
        foreach (var marker in scan.DeletionMarkers)
        {
            var targets = Targets(scan, marker.Id);
            if (targets.Count > 1)
            {
                conflicts.Add($"删除标记 {marker.FilePath} 对应多个不同正文，无法确定删除对象。");
                suppressed.UnionWith(targets);
                continue;
            }

            var id = targets.SingleOrDefault() ?? marker.Id;
            suppressed.Add(id);
            if (!groups.TryGetValue(id, out var markers))
            {
                groups[id] = markers = [];
            }

            markers.Add(marker);
        }

        foreach (var (id, markers) in groups)
        {
            var newest = markers.OrderByDescending(marker => marker.DeletedAt).First();
            var sessions = scan.IndexedSessions
                .Where(session => string.Equals(session.CliSessionId, id, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var title = sessions.FirstOrDefault()?.Title ?? $"已删除任务 {id}";
            if (!Guid.TryParseExact(id, "D", out _))
            {
                conflicts.Add($"删除对象的正文 ID 不是有效 UUID：{id}");
                continue;
            }

            if (sessions.Any(session => session.RecordedActivityAt is null ||
                    session.RecordedActivityAt > newest.DeletedAt))
            {
                conflicts.Add($"任务「{title}」({id}) 在删除后仍有活动，或缺少有效活动时间；请确认保留或删除后重试。");
                continue;
            }

            var markerIds = new HashSet<string>(markers.Select(marker => marker.Id), StringComparer.OrdinalIgnoreCase)
            {
                id
            };
            foreach (var session in sessions)
            {
                var localId = EntryId(session);
                if (localId is not null && Targets(scan, localId).Count == 1)
                {
                    markerIds.Add(localId);
                }
            }

            foreach (var scope in scan.Scopes)
            {
                foreach (var markerId in markerIds.Order(StringComparer.OrdinalIgnoreCase))
                {
                    var existing = scan.DeletionMarkers.FirstOrDefault(marker =>
                        marker.Scope == scope && string.Equals(marker.Id, markerId, StringComparison.OrdinalIgnoreCase));
                    if (existing is not null && existing.DeletedAt >= newest.DeletedAt)
                    {
                        continue;
                    }

                    actions.Add(new SyncAction(SyncActionKind.WriteDeletionMarker, id, newest.FilePath,
                        existing?.FilePath ?? Path.Combine(scope.DirectoryPath, $"deleted_{markerId}"), scope,
                        Title: title, DeletedAt: newest.DeletedAt,
                        ExpectedDestinationHash: existing?.ContentHash));
                }
            }

            foreach (var session in sessions)
            {
                actions.Add(new SyncAction(SyncActionKind.Delete, id, session.MetadataPath,
                    session.MetadataPath, session.Scope, Title: title,
                    ExpectedDestinationHash: session.ContentHash));
            }
        }

        return suppressed;
    }

    private static HashSet<string> Targets(ScanResult scan, string id) => scan.IndexedSessions
        .Where(session => string.Equals(session.CliSessionId, id, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(EntryId(session), id, StringComparison.OrdinalIgnoreCase))
        .Select(session => session.CliSessionId)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static string? EntryId(LocalSession session)
    {
        var id = session.SessionId.StartsWith("local_", StringComparison.Ordinal)
            ? session.SessionId["local_".Length..]
            : null;
        return Guid.TryParseExact(id, "D", out _) ? id : null;
    }
}
