namespace ClaudeLocalSessionSync;

public static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            var options = CliOptions.Parse(args);
            return options.Command switch
            {
                "help" or "--help" or "-h" => ShowHelp(),
                "status" => RunStatus(options),
                "plan" => RunPlan(options),
                "sync" => RunSync(options),
                "verify" => RunVerify(options),
                "restore" => RunRestore(options),
                _ => throw new ArgumentException($"未知命令：{options.Command}")
            };
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"失败：{exception.Message}");
            return 1;
        }
    }

    private static int RunStatus(CliOptions options)
    {
        var scan = SessionScanner.Scan(PathDiscovery.Discover(options));
        ConsoleReporter.PrintStatus(scan);
        return CountAccounts(scan) >= 2 ? 0 : 2;
    }

    private static int RunPlan(CliOptions options)
    {
        var plan = BuildPlan(options);
        ConsoleReporter.PrintPlan(plan);
        return plan.Conflicts.Count == 0 ? 0 : 2;
    }

    private static int RunSync(CliOptions options)
    {
        var plan = BuildPlan(options);
        ConsoleReporter.PrintPlan(plan);
        if (!options.Apply)
        {
            return plan.Conflicts.Count == 0 ? 0 : 2;
        }

        if (plan.Actions.Count == 0)
        {
            return plan.Conflicts.Count == 0 ? 0 : 2;
        }

        var running = ClaudeProcessGuard.FindRunningClaudeProcesses();
        if (running.Count > 0)
        {
            Console.Error.WriteLine("Claude 仍在运行，已拒绝写入。请正常结束任务并完全退出 Claude Desktop：");
            foreach (var process in running)
            {
                Console.Error.WriteLine($"  - {process}");
            }

            return 3;
        }

        var result = BackupManager.Apply(plan);
        Console.WriteLine();
        Console.WriteLine($"同步完成：新增 {result.FilesCreated} 个任务入口。");
        Console.WriteLine($"备份位置：{result.BackupDirectory}");

        var verification = SyncPlanner.Build(SessionScanner.Scan(plan.Scan.Paths));
        if (!verification.IsComplete)
        {
            Console.Error.WriteLine("写入后的验证未通过，建议立即使用 restore 恢复备份。");
            return 2;
        }

        Console.WriteLine("验证通过：所有已发现账号都能看到同一批本地任务。");
        return 0;
    }

    private static int RunVerify(CliOptions options)
    {
        var plan = BuildPlan(options);
        ConsoleReporter.PrintPlan(plan);
        if (CountAccounts(plan.Scan) < 2)
        {
            Console.Error.WriteLine("只发现一个账号范围。请先用另一个账号创建一次本地 Code 任务，再重新验证。");
            return 2;
        }

        return plan.IsComplete ? 0 : 2;
    }

    private static int RunRestore(CliOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.BackupDirectory))
        {
            throw new ArgumentException("restore 需要 --backup <备份目录>。");
        }

        var manifest = BackupManager.ReadManifest(options.BackupDirectory);
        Console.WriteLine($"备份时间：{manifest.CreatedAt.LocalDateTime}");
        Console.WriteLine($"将恢复的文件：{manifest.Entries.Count}");
        Console.WriteLine($"原任务索引：{manifest.DesktopSessionRoot}");
        if (!options.Apply)
        {
            Console.WriteLine("当前只是预览；确认 Claude 已完全退出后，增加 --apply 执行恢复。");
            return 0;
        }

        var running = ClaudeProcessGuard.FindRunningClaudeProcesses();
        if (running.Count > 0)
        {
            Console.Error.WriteLine("Claude 仍在运行，已拒绝恢复。");
            return 3;
        }

        var restored = BackupManager.Restore(options.BackupDirectory);
        Console.WriteLine($"恢复完成：处理 {restored} 个文件。");
        return 0;
    }

    private static SyncPlan BuildPlan(CliOptions options)
    {
        var paths = PathDiscovery.Discover(options);
        return SyncPlanner.Build(SessionScanner.Scan(paths));
    }

    private static int CountAccounts(ScanResult scan) => scan.Scopes
        .Select(scope => scope.AccountId)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Count();

    private static int ShowHelp()
    {
        Console.WriteLine(
            """
            Claude Desktop 本地任务共享工具（Windows / macOS）

            用法：
              claude-session-sync status
              claude-session-sync plan
              claude-session-sync sync
              claude-session-sync sync --apply
              claude-session-sync verify
              claude-session-sync restore --backup <目录>
              claude-session-sync restore --backup <目录> --apply

            可选路径：
              --desktop-root <目录>     Claude 数据目录或 claude-code-sessions 目录
              --claude-root <目录>      默认是 ~/.claude
              --transcript-root <目录>  直接指定 projects 目录
              --backup-root <目录>      指定备份保存位置

            安全约定：
              - 只同步具有本地 JSONL 正文的 Code 任务。
              - 不读取、不保存、不切换任何账号令牌。
              - 不带 --apply 时永远不会写入。
              - Claude 运行期间拒绝同步和恢复。
            """);
        return 0;
    }
}

