namespace ClaudeLocalSessionSync;

public static class Program
{
    public const string Version = "1.1.1";

    public static int Main(string[] args)
    {
        try
        {
            var options = CliOptions.Parse(args);
            return options.Command switch
            {
                "help" or "--help" or "-h" => ShowHelp(),
                "version" or "--version" => ShowVersion(),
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
        foreach (var error in scan.Errors)
        {
            Console.Error.WriteLine(error);
        }

        return CountAccounts(scan) >= 2 && scan.Errors.Count == 0 ? 0 : 2;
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
        Console.WriteLine($"同步完成：新增 {result.FilesCreated} 个任务入口，更新 {result.FilesUpdated} 个入口，移除 {result.FilesDeleted} 个入口，写入 {result.MarkersWritten} 个删除标记。");
        Console.WriteLine($"备份位置：{result.BackupDirectory}");

        var verification = SyncPlanner.Build(SessionScanner.Scan(plan.Scan.Paths));
        if (!verification.IsComplete)
        {
            Console.Error.WriteLine("写入后的验证未通过，建议立即使用 restore 恢复备份。");
            return 2;
        }

        Console.WriteLine("验证通过：所有已发现账号的本地任务和删除状态已经一致。");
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

    private static int ShowVersion()
    {
        Console.WriteLine($"claude-session-sync {Version}（支持已有入口进度更新和历史分支保留）");
        return 0;
    }

    private static int ShowHelp()
    {
        Console.WriteLine(
            $"""
            Claude Desktop 本地任务共享工具 {Version}（Windows / macOS）

            用法：
              claude-session-sync status
              claude-session-sync --version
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
              - 仅为具有本地 JSONL 正文的 Code 任务新增入口。
              - 不读取、不保存、不切换任何账号令牌。
              - 不带 --apply 时永远不会写入。
              - Claude 运行期间拒绝同步和恢复。
              - 任一账号的删除标记会同步到所有已发现账号，仅移除入口，保留正文和项目文件。
              - 删除后仍有活动、活动时间缺失或删除标记无法识别时拒绝写入。
              - 同步已有入口的正文指向与进度，保留账号本地权限、环境和桥接设置。
              - 正文切换时保留名称可区分的历史分支，不修改或合并 JSONL 正文。
            """);
        return 0;
    }
}

