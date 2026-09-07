using System.Text.Json;
using ClaudeLocalSessionSync;

var tests = new (string Name, Action Run)[]
{
    ("只同步存在本地正文的任务", SyncsOnlyTranscriptBackedSessions),
    ("同步后所有账号可见并可验证", AppliesAndVerifies),
    ("已有任务入口不会被覆盖", DoesNotOverwriteExistingSession),
    ("同名异正文会使用备用入口", UsesFallbackForCollidingLocalSessionId),
    ("损坏索引会被安全跳过", CorruptMetadataIsSkipped),
    ("同步结果可以从备份恢复", RestoresCreatedFiles),
    ("可识别直接目录和 Claude 数据目录", NormalizesExplicitDesktopRoot),
    ("一个账号存在多个组织时拒绝混用", RefusesMultipleOrganizationsPerAccount),
    ("空组织目录不阻挡同步", IgnoresEmptyOrganizationSibling),
    ("恢复清单不能操作任务目录之外的文件", RestoreCannotEscapeSessionRoot)
};

var failed = 0;
foreach (var test in tests)
{
    try
    {
        test.Run();
        Console.WriteLine($"PASS {test.Name}");
    }
    catch (Exception exception)
    {
        failed++;
        Console.Error.WriteLine($"FAIL {test.Name}: {exception.Message}");
    }
}

Console.WriteLine($"完成：{tests.Length - failed} 通过，{failed} 失败。");
return failed == 0 ? 0 : 1;

static void SyncsOnlyTranscriptBackedSessions()
{
    using var fixture = new Fixture();
    var first = Guid.NewGuid().ToString();
    var second = Guid.NewGuid().ToString();
    var missing = Guid.NewGuid().ToString();
    fixture.AddTranscript(first);
    fixture.AddTranscript(second);
    fixture.AddSession(fixture.ScopeA, Guid.NewGuid().ToString(), first, 10);
    fixture.AddSession(fixture.ScopeA, Guid.NewGuid().ToString(), missing, 20);
    fixture.AddSession(fixture.ScopeB, Guid.NewGuid().ToString(), second, 30);

    var plan = fixture.BuildPlan();
    Equal(2, plan.Actions.Count, "应互相补充两个任务入口");
    Equal(1, plan.Scan.SkippedWithoutLocalTranscript, "无正文任务应跳过");
    True(plan.Actions.Any(action => action.CliSessionId == first && action.DestinationScope == fixture.ScopeB));
    True(plan.Actions.Any(action => action.CliSessionId == second && action.DestinationScope == fixture.ScopeA));
}

static void AppliesAndVerifies()
{
    using var fixture = new Fixture();
    var first = Guid.NewGuid().ToString();
    var second = Guid.NewGuid().ToString();
    fixture.AddTranscript(first);
    fixture.AddTranscript(second);
    fixture.AddSession(fixture.ScopeA, Guid.NewGuid().ToString(), first, 10);
    fixture.AddSession(fixture.ScopeB, Guid.NewGuid().ToString(), second, 20);

    var result = BackupManager.Apply(fixture.BuildPlan());
    Equal(2, result.FilesCreated);
    True(Directory.Exists(result.BackupDirectory));

    var verification = fixture.BuildPlan();
    True(verification.IsComplete, "同步后不应再有缺失入口");
    Equal(4, verification.Scan.Sessions.Count);
}

static void DoesNotOverwriteExistingSession()
{
    using var fixture = new Fixture();
    var cliSessionId = Guid.NewGuid().ToString();
    fixture.AddTranscript(cliSessionId);
    var first = fixture.AddSession(fixture.ScopeA, Guid.NewGuid().ToString(), cliSessionId, 10, "账号A标题");
    var second = fixture.AddSession(fixture.ScopeB, Guid.NewGuid().ToString(), cliSessionId, 20, "账号B标题");
    var originalA = File.ReadAllText(first);
    var originalB = File.ReadAllText(second);

    var plan = fixture.BuildPlan();
    Equal(0, plan.Actions.Count);
    Equal(originalA, File.ReadAllText(first));
    Equal(originalB, File.ReadAllText(second));
}

static void UsesFallbackForCollidingLocalSessionId()
{
    using var fixture = new Fixture();
    var localSessionId = Guid.NewGuid().ToString();
    var firstCliSessionId = Guid.NewGuid().ToString();
    var secondCliSessionId = Guid.NewGuid().ToString();
    fixture.AddTranscript(firstCliSessionId);
    fixture.AddTranscript(secondCliSessionId);
    var first = fixture.AddSession(fixture.ScopeA, localSessionId, firstCliSessionId, 10, "旧正文");
    var second = fixture.AddSession(fixture.ScopeB, localSessionId, secondCliSessionId, 20, "新正文");
    var originalFirst = File.ReadAllText(first);
    var originalSecond = File.ReadAllText(second);

    var plan = fixture.BuildPlan();
    Equal(0, plan.Conflicts.Count, "可使用备用入口的同名任务不应阻断同步");
    Equal(2, plan.Actions.Count, "两个账号应各补充另一条正文入口");
    True(plan.Actions.All(action => action.SessionIdOverride is not null));

    var result = BackupManager.Apply(plan);
    Equal(2, result.FilesCreated);
    Equal(originalFirst, File.ReadAllText(first), "账号 A 的原入口不应被覆盖");
    Equal(originalSecond, File.ReadAllText(second), "账号 B 的原入口不应被覆盖");

    AssertFallback(fixture.ScopeA, secondCliSessionId);
    AssertFallback(fixture.ScopeB, firstCliSessionId);
    True(fixture.BuildPlan().IsComplete, "备用入口写入后应通过验证");
}

static void AssertFallback(AccountScope scope, string cliSessionId)
{
    var expectedSessionId = $"local_{Guid.Parse(cliSessionId):D}";
    var path = Path.Combine(scope.DirectoryPath, $"{expectedSessionId}.json");
    True(File.Exists(path), $"备用入口不存在：{path}");
    using var document = JsonDocument.Parse(File.ReadAllText(path));
    Equal(expectedSessionId, document.RootElement.GetProperty("sessionId").GetString());
    Equal(cliSessionId, document.RootElement.GetProperty("cliSessionId").GetString());
}

static void CorruptMetadataIsSkipped()
{
    using var fixture = new Fixture();
    File.WriteAllText(Path.Combine(fixture.ScopeA.DirectoryPath, "local_broken.json"), "{broken");
    var scan = SessionScanner.Scan(fixture.Paths);
    Equal(1, scan.Warnings.Count);
    Equal(0, scan.Sessions.Count);
}

static void RestoresCreatedFiles()
{
    using var fixture = new Fixture();
    var cliSessionId = Guid.NewGuid().ToString();
    fixture.AddTranscript(cliSessionId);
    fixture.AddSession(fixture.ScopeA, Guid.NewGuid().ToString(), cliSessionId, 10);

    var result = BackupManager.Apply(fixture.BuildPlan());
    Equal(1, result.FilesCreated);
    Equal(1, Directory.EnumerateFiles(fixture.ScopeB.DirectoryPath, "local_*.json").Count());

    var restored = BackupManager.Restore(result.BackupDirectory);
    Equal(1, restored);
    Equal(0, Directory.EnumerateFiles(fixture.ScopeB.DirectoryPath, "local_*.json").Count());
}

static void NormalizesExplicitDesktopRoot()
{
    using var fixture = new Fixture();
    Equal(
        Path.GetFullPath(fixture.Paths.DesktopSessionRoot),
        PathDiscovery.NormalizeDesktopRoot(fixture.Root));
    Equal(
        Path.GetFullPath(fixture.Paths.DesktopSessionRoot),
        PathDiscovery.NormalizeDesktopRoot(fixture.Paths.DesktopSessionRoot));
}

static void RefusesMultipleOrganizationsPerAccount()
{
    using var fixture = new Fixture();
    var cliSessionId = Guid.NewGuid().ToString();
    fixture.AddTranscript(cliSessionId);
    fixture.AddSession(fixture.ScopeA, Guid.NewGuid().ToString(), cliSessionId, 10);

    var organization = Guid.NewGuid().ToString();
    var extraPath = Path.Combine(
        fixture.Paths.DesktopSessionRoot,
        fixture.ScopeA.AccountId,
        organization);
    Directory.CreateDirectory(extraPath);
    var extraScope = new AccountScope(fixture.ScopeA.AccountId, organization, extraPath);
    fixture.AddSession(extraScope, Guid.NewGuid().ToString(), cliSessionId, 20);

    var plan = fixture.BuildPlan();
    Equal(0, plan.Actions.Count);
    Equal(1, plan.Conflicts.Count);
}

static void IgnoresEmptyOrganizationSibling()
{
    using var fixture = new Fixture();
    var cliSessionId = Guid.NewGuid().ToString();
    fixture.AddTranscript(cliSessionId);
    fixture.AddSession(fixture.ScopeA, Guid.NewGuid().ToString(), cliSessionId, 10);

    var emptyOrganization = Guid.NewGuid().ToString();
    var emptyPath = Path.Combine(
        fixture.Paths.DesktopSessionRoot,
        fixture.ScopeA.AccountId,
        emptyOrganization);
    Directory.CreateDirectory(emptyPath);
    File.WriteAllText(Path.Combine(emptyPath, "scheduled-tasks.json"), "{}");

    var plan = fixture.BuildPlan();
    Equal(0, plan.Conflicts.Count, "空组织目录不应触发冲突");
    Equal(1, plan.Actions.Count, "应同步到其它账号");
    True(plan.Actions.All(action => action.DestinationScope.DirectoryPath != emptyPath), "不应同步到空组织目录");
    False(plan.Scan.Scopes.Any(scope => string.Equals(
        scope.DirectoryPath,
        emptyPath,
        StringComparison.OrdinalIgnoreCase)), "空组织目录不应作为范围");
}

static void RestoreCannotEscapeSessionRoot()
{
    using var fixture = new Fixture();
    var backup = Path.Combine(fixture.Root, "crafted-backup");
    Directory.CreateDirectory(backup);
    var outside = Path.Combine(fixture.Root, "must-not-delete.txt");
    File.WriteAllText(outside, "保留");
    var manifest = new BackupManifest(
        1,
        DateTimeOffset.UtcNow,
        fixture.Paths.DesktopSessionRoot,
        [new BackupEntry(outside, false, null)]);
    File.WriteAllText(
        Path.Combine(backup, "manifest.json"),
        JsonSerializer.Serialize(manifest));

    var rejected = false;
    try
    {
        BackupManager.Restore(backup);
    }
    catch (InvalidDataException)
    {
        rejected = true;
    }

    True(rejected, "越界恢复应被拒绝");
    True(File.Exists(outside), "目录外文件不能被删除");
}

static void True(bool value, string message = "条件应为 true")
{
    if (!value)
    {
        throw new InvalidOperationException(message);
    }
}

static void False(bool value, string message = "条件应为 false")
{
    if (value)
    {
        throw new InvalidOperationException(message);
    }
}

static void Equal<T>(T expected, T actual, string? message = null)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException(message ?? $"期望 {expected}，实际 {actual}");
    }
}

sealed class Fixture : IDisposable
{
    public Fixture()
    {
        Root = Path.Combine(Path.GetTempPath(), "claude-session-sync-tests", Guid.NewGuid().ToString("N"));
        var desktopRoot = Path.Combine(Root, "claude-code-sessions");
        var transcriptRoot = Path.Combine(Root, ".claude", "projects");
        var backupRoot = Path.Combine(Root, "backups");
        Directory.CreateDirectory(desktopRoot);
        Directory.CreateDirectory(transcriptRoot);

        ScopeA = AddScope(desktopRoot);
        ScopeB = AddScope(desktopRoot);
        Paths = new AppPaths(desktopRoot, transcriptRoot, backupRoot);
    }

    public string Root { get; }
    public AppPaths Paths { get; }
    public AccountScope ScopeA { get; }
    public AccountScope ScopeB { get; }

    public void AddTranscript(string cliSessionId)
    {
        var project = Path.Combine(Paths.TranscriptRoot, "project-a");
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, $"{cliSessionId}.jsonl"), "{}\n");
    }

    public string AddSession(
        AccountScope scope,
        string sessionId,
        string cliSessionId,
        long activity,
        string title = "测试任务")
    {
        var path = Path.Combine(scope.DirectoryPath, $"local_{sessionId}.json");
        var payload = new
        {
            sessionId = $"local_{sessionId}",
            cliSessionId,
            title,
            lastActivityAt = DateTimeOffset.FromUnixTimeSeconds(activity).ToString("O"),
            cwd = Root
        };
        File.WriteAllText(path, JsonSerializer.Serialize(payload));
        return path;
    }

    public SyncPlan BuildPlan() => SyncPlanner.Build(SessionScanner.Scan(Paths));

    public void Dispose()
    {
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, true);
        }
    }

    private static AccountScope AddScope(string desktopRoot)
    {
        var account = Guid.NewGuid().ToString();
        var organization = Guid.NewGuid().ToString();
        var directory = Path.Combine(desktopRoot, account, organization);
        Directory.CreateDirectory(directory);
        return new AccountScope(account, organization, directory);
    }
}
