namespace ClaudeLocalSessionSync;

public static class ConsoleReporter
{
    public static void PrintStatus(ScanResult scan)
    {
        Console.WriteLine($"claude-session-sync {Program.Version}");
        Console.WriteLine($"Desktop 任务索引：{scan.Paths.DesktopSessionRoot}");
        Console.WriteLine($"本地任务正文：{scan.Paths.TranscriptRoot}");
        Console.WriteLine($"发现账号/组织范围：{scan.Scopes.Count}");
        foreach (var scope in scan.Scopes)
        {
            var count = scan.Sessions.Count(session =>
                string.Equals(
                    session.Scope.DirectoryPath,
                    scope.DirectoryPath,
                    StringComparison.OrdinalIgnoreCase));
            Console.WriteLine($"  - {scope.DisplayName}: {count} 个可共享本地任务");
        }

        Console.WriteLine($"本地任务正文总数：{scan.TranscriptIds.Count}");
        Console.WriteLine($"删除标记：{scan.DeletionMarkers.Count}");
        if (scan.SkippedWithoutLocalTranscript > 0)
        {
            Console.WriteLine($"跳过无本地正文的索引：{scan.SkippedWithoutLocalTranscript}");
        }

        PrintWarnings(scan.Warnings);
    }

    public static void PrintPlan(SyncPlan plan)
    {
        PrintStatus(plan.Scan);
        Console.WriteLine();
        Console.WriteLine($"需要补充的任务入口：{plan.Actions.Count(action => action.Kind == SyncActionKind.Create)}");
        Console.WriteLine($"需要更新的任务入口：{plan.Actions.Count(action => action.Kind == SyncActionKind.Update)}");
        Console.WriteLine($"需要移除的任务入口：{plan.Actions.Count(action => action.Kind == SyncActionKind.Delete)}");
        Console.WriteLine($"需要写入的删除标记：{plan.Actions.Count(action => action.Kind == SyncActionKind.WriteDeletionMarker)}");
        foreach (var group in plan.Actions.GroupBy(action => action.DestinationScope))
        {
            Console.WriteLine($"  - 账号 {group.Key.DisplayName}: 新增入口 {group.Count(action => action.Kind == SyncActionKind.Create)}，" +
                $"移除入口 {group.Count(action => action.Kind == SyncActionKind.Delete)}，" +
                $"更新进度 {group.Count(action => action.Kind == SyncActionKind.Update)}，" +
                $"写入标记 {group.Count(action => action.Kind == SyncActionKind.WriteDeletionMarker)}");
            foreach (var action in group)
            {
                var label = action.Kind switch
                {
                    SyncActionKind.Create => "新增入口",
                    SyncActionKind.Delete => "移除入口",
                    SyncActionKind.Update => "更新入口进度",
                    _ => "写入删除标记"
                };
                Console.WriteLine($"    {label}：「{action.Title ?? action.CliSessionId}」({action.CliSessionId}) → {action.DestinationPath}");
                if (action.Note is not null)
                {
                    Console.WriteLine($"      {action.Note}");
                }
            }
        }

        var fallbackCount = plan.Actions.Count(action => action.Kind == SyncActionKind.Create && action.SessionIdOverride is not null);
        if (fallbackCount > 0)
        {
            Console.WriteLine($"  - 其中 {fallbackCount} 个同名任务将使用备用本地入口（不会覆盖现有任务）");
        }

        if (plan.Conflicts.Count > 0)
        {
            Console.WriteLine("冲突：");
            foreach (var conflict in plan.Conflicts)
            {
                Console.WriteLine($"  - {conflict}");
            }
        }

        if (plan.Actions.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine(plan.Conflicts.Count == 0
                ? "当前只是预览；确认 Claude 已完全退出后，执行 sync --apply。删除将同步到所有已发现账号，正文和项目文件保留。"
                : "存在冲突，整个计划均不会执行；处理冲突后重新运行 plan。");
        }
        else if (plan.Conflicts.Count == 0)
        {
            Console.WriteLine("所有已发现账号的本地任务入口和删除状态已经一致。");
        }
    }

    private static void PrintWarnings(IReadOnlyList<ScanWarning> warnings)
    {
        if (warnings.Count == 0)
        {
            return;
        }

        Console.WriteLine($"提醒：{warnings.Count} 项");
        foreach (var warning in warnings.Take(10))
        {
            Console.WriteLine($"  - {warning.Message} [{warning.FilePath}]");
        }

        if (warnings.Count > 10)
        {
            Console.WriteLine($"  - 其余 {warnings.Count - 10} 项未展开。");
        }
    }
}
