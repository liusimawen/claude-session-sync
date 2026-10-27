using System.Text.Json;
using ClaudeLocalSessionSync;

var tests = new (string Name, Action Run)[]
{
    ("只同步存在本地正文的任务", SyncsOnlyTranscriptBackedSessions),
    ("同步后所有账号可见并可验证", AppliesAndVerifies),
    ("已有入口更新进度但保留账号设置", RefreshesProgressWithoutReplacingAccountSettings),
    ("同名异正文会使用备用入口", UsesFallbackForCollidingLocalSessionId),
    ("损坏索引会被安全跳过", CorruptMetadataIsSkipped),
    ("同步结果可以从备份恢复", RestoresCreatedFiles),
    ("可识别直接目录和 Claude 数据目录", NormalizesExplicitDesktopRoot),
    ("一个账号存在多个组织时拒绝混用", RefusesMultipleOrganizationsPerAccount),
    ("空组织目录不阻挡同步", IgnoresEmptyOrganizationSibling),
    ("恢复清单不能操作任务目录之外的文件", RestoreCannotEscapeSessionRoot),
    ("删除跨账号同步且不受文件修改时间影响", DeletesAcrossAccounts),
    ("入口和新旧删除标记可以完整恢复", RestoresDeletionsAndMarkers),
    ("写入失败会撤销已删除入口和删除标记", RollsBackPartialDeletion),
    ("删除后继续活动会拒绝同步", RefusesActivityAfterDeletion),
    ("缺少活动时间会拒绝自动删除", RefusesUnknownActivity),
    ("同一入口对应多个正文时拒绝推断删除", RefusesAmbiguousDeletion),
    ("正文ID删除不会误删同名的另一正文", DeletesOnlyMatchingTranscript),
    ("没有正文的残留入口仍能同步删除", DeletesWithoutTranscript),
    ("仅有删除标记的组织也参与扫描", DiscoversMarkerOnlyScope),
    ("损坏删除标记阻止所有写入", RefusesInvalidDeletionMarkers),
    ("没有残留入口时仍传播删除标记", PropagatesOrphanMarkers),
    ("预览列出标题入口和标记且不写入", PreviewsDeletionDetails),
    ("扫描后入口变化会拒绝写入", RefusesChangedDeletionTarget),
    ("扫描后撤销删除标记会拒绝写入", RefusesRemovedDeletionMarker),
    ("只有入口ID标记也能关联正文并同步删除", DeletesFromEntryIdMarker),
    ("多账号补充同名任务不会互相覆盖", ReservesPlannedFallbackPaths),
    ("正文轮换会更新原入口并保留历史分支", FollowsTranscriptRotation),
    ("复现今日祖先分支与昨日续写分支及旧备用入口", RepairsDivergedBranchesAndLegacyAliases),
    ("相同时间的不同正文拒绝猜测最新分支", RefusesTiedTranscriptHeads),
    ("同正文相同时间的不同消息拒绝猜测", RefusesTiedMessageHeads),
    ("更新进度遇到缺失时间时拒绝写入", RefusesUnknownProgressTime),
    ("更新入口和新增历史分支可以完整恢复", RestoresProgressAndBranches),
    ("更新失败自动回滚入口和历史分支", RollsBackPartialProgressUpdate),
    ("源入口先更新仍能保留原历史分支", CapturesSourcesBeforeUpdating),
    ("扫描后源入口变化会拒绝更新", RefusesChangedProgressSource),
    ("不同工作目录的同名入口不会自动切换正文", KeepsSeparateWorkspaceBranches)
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

static void RefreshesProgressWithoutReplacingAccountSettings()
{
    using var fixture = new Fixture();
    var cliSessionId = Guid.NewGuid().ToString();
    fixture.AddTranscript(cliSessionId);
    var first = fixture.AddSession(fixture.ScopeA, Guid.NewGuid().ToString(), cliSessionId, 10, "账号A标题");
    var second = fixture.AddSession(fixture.ScopeB, Guid.NewGuid().ToString(), cliSessionId, 20, "账号B标题");
    EditMetadata(first, root =>
    {
        root["permissionMode"] = "default";
        root["bridgeSessionIds"] = new System.Text.Json.Nodes.JsonArray("account-a-bridge");
        root["envScopeId"] = "account-a-env";
        root["lastAssistantUuid"] = "old-head";
        root["postTurnSummary"] = "stale summary";
    });
    EditMetadata(second, root =>
    {
        root["permissionMode"] = "bypassPermissions";
        root["bridgeSessionIds"] = new System.Text.Json.Nodes.JsonArray("account-b-bridge");
        root["envScopeId"] = "account-b-env";
        root["lastAssistantUuid"] = "new-head";
        root["completedTurns"] = 20;
    });
    File.SetLastWriteTimeUtc(first, DateTime.UtcNow.AddDays(1));
    var originalB = File.ReadAllText(second);

    var plan = fixture.BuildPlan();
    Equal(1, plan.Actions.Count);
    Equal(SyncActionKind.Update, plan.Actions.Single().Kind);
    var result = BackupManager.Apply(plan);
    Equal(1, result.FilesUpdated);
    var manifest = BackupManager.ReadManifest(result.BackupDirectory);
    Equal(ClaudeLocalSessionSync.Program.Version, manifest.ToolVersion);
    True(!string.IsNullOrEmpty(manifest.ExecutablePath));
    var updated = ReadMetadata(first);
    Equal("账号A标题", updated["title"]!.GetValue<string>());
    Equal("default", updated["permissionMode"]!.GetValue<string>());
    Equal("account-a-env", updated["envScopeId"]!.GetValue<string>());
    Equal("account-a-bridge", updated["bridgeSessionIds"]![0]!.GetValue<string>());
    Equal("new-head", updated["lastAssistantUuid"]!.GetValue<string>());
    Equal(20, updated["completedTurns"]!.GetValue<int>());
    False(updated.ContainsKey("postTurnSummary"), "源入口不存在的旧进度字段应被清除");
    Equal(originalB, File.ReadAllText(second));
    True(fixture.BuildPlan().IsComplete);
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

static void DeletesAcrossAccounts()
{
    using var fixture = new Fixture();
    var cli = Guid.NewGuid().ToString();
    var local = Guid.NewGuid().ToString();
    fixture.AddTranscript(cli);
    var path = fixture.AddSession(fixture.ScopeB, local, cli, 10, "已删除的任务");
    File.SetLastWriteTimeUtc(path, DateTime.UtcNow); // Opening a stale entry must not revive it.
    fixture.AddMarker(fixture.ScopeA, cli, 20_000);
    fixture.AddMarker(fixture.ScopeA, local, 20_000);
    var plan = fixture.BuildPlan();
    Equal(0, plan.Conflicts.Count);
    Equal(0, plan.Actions.Count(action => action.Kind == SyncActionKind.Create));
    Equal(1, plan.Actions.Count(action => action.Kind == SyncActionKind.Delete));
    var result = BackupManager.Apply(plan);
    Equal(1, result.FilesDeleted);
    False(File.Exists(path));
    True(File.Exists(Path.Combine(fixture.Paths.TranscriptRoot, "project-a", $"{cli}.jsonl")));
    True(File.Exists(Path.Combine(fixture.ScopeB.DirectoryPath, $"deleted_{cli}")));
    True(fixture.BuildPlan().IsComplete, "删除同步应可重复执行，不能补回会话");
}

static void RestoresDeletionsAndMarkers()
{
    using var fixture = new Fixture();
    var cli = Guid.NewGuid().ToString();
    fixture.AddTranscript(cli);
    fixture.AddSession(fixture.ScopeB, Guid.NewGuid().ToString(), cli, 10);
    fixture.AddMarker(fixture.ScopeA, cli, 20_000);
    fixture.AddMarker(fixture.ScopeB, cli, 5_000);
    var before = Snapshot(fixture.Paths.DesktopSessionRoot);
    var result = BackupManager.Apply(fixture.BuildPlan());
    Equal("20000", File.ReadAllText(Path.Combine(fixture.ScopeB.DirectoryPath, $"deleted_{cli}")));
    BackupManager.Restore(result.BackupDirectory);
    Equal(before, Snapshot(fixture.Paths.DesktopSessionRoot), "恢复应逐字还原入口及已有标记，并移除新增标记");
}

static void RollsBackPartialDeletion()
{
    using var fixture = new Fixture();
    var cli = Guid.NewGuid().ToString();
    fixture.AddTranscript(cli);
    fixture.AddSession(fixture.ScopeB, Guid.NewGuid().ToString(), cli, 10);
    fixture.AddMarker(fixture.ScopeA, cli, 20_000);
    var plan = fixture.BuildPlan();
    var before = Snapshot(fixture.Paths.DesktopSessionRoot);
    // Fault injection after the real marker writes and entry deletion.
    var fault = new SyncAction((SyncActionKind)999, cli, "",
        Path.Combine(fixture.ScopeB.DirectoryPath, "injected-failure"), fixture.ScopeB);
    ThrowsInvalidData(() => BackupManager.Apply(plan with { Actions = [.. plan.Actions, fault] }));
    Equal(before, Snapshot(fixture.Paths.DesktopSessionRoot), "部分写入失败后必须回滚全部入口和标记");
}

static void RefusesActivityAfterDeletion()
{
    using var fixture = new Fixture();
    var cli = Guid.NewGuid().ToString();
    fixture.AddTranscript(cli);
    fixture.AddSession(fixture.ScopeB, Guid.NewGuid().ToString(), cli, 30);
    fixture.AddMarker(fixture.ScopeA, cli, 20_000);
    var before = Snapshot(fixture.Paths.DesktopSessionRoot);
    var plan = fixture.BuildPlan();
    True(plan.Conflicts.Any(message => message.Contains("删除后仍有活动")));
    ThrowsInvalidOperation(() => BackupManager.Apply(plan));
    Equal(before, Snapshot(fixture.Paths.DesktopSessionRoot));
}

static void RefusesUnknownActivity()
{
    using var fixture = new Fixture();
    var cli = Guid.NewGuid().ToString();
    fixture.AddTranscript(cli);
    var path = fixture.AddSession(fixture.ScopeB, Guid.NewGuid().ToString(), cli, 10);
    var document = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
    document.Remove("lastActivityAt");
    File.WriteAllText(path, document.ToJsonString());
    fixture.AddMarker(fixture.ScopeA, cli, 20_000);
    True(fixture.BuildPlan().Conflicts.Count > 0);
}

static void RefusesAmbiguousDeletion()
{
    using var fixture = new Fixture();
    var local = Guid.NewGuid().ToString();
    var first = Guid.NewGuid().ToString();
    var second = Guid.NewGuid().ToString();
    fixture.AddTranscript(first);
    fixture.AddTranscript(second);
    fixture.AddSession(fixture.ScopeA, local, first, 10);
    fixture.AddSession(fixture.ScopeB, local, second, 10);
    fixture.AddMarker(fixture.ScopeA, local, 20_000);
    var plan = fixture.BuildPlan();
    True(plan.Conflicts.Any(message => message.Contains("多个不同正文")));
    ThrowsInvalidOperation(() => BackupManager.Apply(plan));
}

static void DeletesOnlyMatchingTranscript()
{
    using var fixture = new Fixture();
    var local = Guid.NewGuid().ToString();
    var first = Guid.NewGuid().ToString();
    var second = Guid.NewGuid().ToString();
    fixture.AddTranscript(first);
    fixture.AddTranscript(second);
    var removed = fixture.AddSession(fixture.ScopeA, local, first, 10);
    var kept = fixture.AddSession(fixture.ScopeB, local, second, 10);
    fixture.AddMarker(fixture.ScopeA, first, 20_000);
    var original = File.ReadAllText(kept);
    var plan = fixture.BuildPlan();
    Equal(0, plan.Conflicts.Count);
    BackupManager.Apply(plan);
    False(File.Exists(removed));
    Equal(original, File.ReadAllText(kept));
    False(File.Exists(Path.Combine(fixture.ScopeB.DirectoryPath, $"deleted_{local}")), "不能传播有歧义的入口删除标记");
    True(fixture.BuildPlan().IsComplete);
}

static void DeletesWithoutTranscript()
{
    using var fixture = new Fixture();
    var cli = Guid.NewGuid().ToString();
    var path = fixture.AddSession(fixture.ScopeB, Guid.NewGuid().ToString(), cli, 10);
    fixture.AddMarker(fixture.ScopeA, cli, 20_000);
    var plan = fixture.BuildPlan();
    Equal(0, plan.Scan.Sessions.Count);
    Equal(1, plan.Actions.Count(action => action.Kind == SyncActionKind.Delete));
    BackupManager.Apply(plan);
    False(File.Exists(path));
    True(fixture.BuildPlan().IsComplete);
}

static void DiscoversMarkerOnlyScope()
{
    using var fixture = new Fixture();
    fixture.AddMarker(fixture.ScopeA, Guid.NewGuid().ToString(), 20_000);
    var emptySibling = Path.Combine(fixture.Paths.DesktopSessionRoot, fixture.ScopeA.AccountId, Guid.NewGuid().ToString());
    Directory.CreateDirectory(emptySibling);
    var scan = SessionScanner.Scan(fixture.Paths);
    True(scan.Scopes.Any(scope => scope.DirectoryPath == fixture.ScopeA.DirectoryPath));
    False(scan.Scopes.Any(scope => scope.DirectoryPath == emptySibling));
    Equal(1, scan.DeletionMarkers.Count);
}

static void RefusesInvalidDeletionMarkers()
{
    foreach (var value in new[] { "invalid", "-1", "999999999999999999", "" })
    {
        using var fixture = new Fixture();
        var cli = Guid.NewGuid().ToString();
        fixture.AddTranscript(cli);
        fixture.AddSession(fixture.ScopeB, Guid.NewGuid().ToString(), cli, 10);
        File.WriteAllText(Path.Combine(fixture.ScopeA.DirectoryPath, $"deleted_{cli}"), value);
        var plan = fixture.BuildPlan();
        True(plan.Conflicts.Count > 0, $"应拒绝删除时间：{value}");
        Equal(0, plan.Actions.Count);
        ThrowsInvalidOperation(() => BackupManager.Apply(plan));
        False(Directory.Exists(fixture.Paths.BackupRoot));
    }
}

static void PropagatesOrphanMarkers()
{
    using var fixture = new Fixture();
    var cli = Guid.NewGuid().ToString();
    fixture.AddMarker(fixture.ScopeA, cli, 20_000);
    var plan = fixture.BuildPlan();
    Equal(1, plan.Actions.Count);
    Equal(SyncActionKind.WriteDeletionMarker, plan.Actions.Single().Kind);
    BackupManager.Apply(plan);
    True(fixture.BuildPlan().IsComplete);
}

static void PreviewsDeletionDetails()
{
    using var fixture = new Fixture();
    var cli = Guid.NewGuid().ToString();
    fixture.AddSession(fixture.ScopeB, Guid.NewGuid().ToString(), cli, 10, "删除预览标题");
    fixture.AddMarker(fixture.ScopeA, cli, 20_000);
    var before = Snapshot(fixture.Paths.DesktopSessionRoot);
    var original = Console.Out;
    using var output = new StringWriter();
    try
    {
        Console.SetOut(output);
        ConsoleReporter.PrintPlan(fixture.BuildPlan());
    }
    finally
    {
        Console.SetOut(original);
    }
    True(output.ToString().Contains("删除预览标题"));
    True(output.ToString().Contains("需要移除的任务入口：1"));
    True(output.ToString().Contains("写入删除标记"));
    Equal(before, Snapshot(fixture.Paths.DesktopSessionRoot));
    False(Directory.Exists(fixture.Paths.BackupRoot));
}

static void RefusesChangedDeletionTarget()
{
    using var fixture = new Fixture();
    var cli = Guid.NewGuid().ToString();
    var path = fixture.AddSession(fixture.ScopeB, Guid.NewGuid().ToString(), cli, 10);
    fixture.AddMarker(fixture.ScopeA, cli, 20_000);
    var plan = fixture.BuildPlan();
    File.AppendAllText(path, " ");
    var before = Snapshot(fixture.Paths.DesktopSessionRoot);
    ThrowsInvalidData(() => BackupManager.Apply(plan));
    Equal(before, Snapshot(fixture.Paths.DesktopSessionRoot));
    False(Directory.Exists(fixture.Paths.BackupRoot));
}

static void RefusesRemovedDeletionMarker()
{
    using var fixture = new Fixture();
    var cli = Guid.NewGuid().ToString();
    fixture.AddSession(fixture.ScopeB, Guid.NewGuid().ToString(), cli, 10);
    var marker = fixture.AddMarker(fixture.ScopeA, cli, 20_000);
    var plan = fixture.BuildPlan();
    File.Delete(marker);
    var before = Snapshot(fixture.Paths.DesktopSessionRoot);
    ThrowsInvalidData(() => BackupManager.Apply(plan));
    Equal(before, Snapshot(fixture.Paths.DesktopSessionRoot));
}

static void DeletesFromEntryIdMarker()
{
    using var fixture = new Fixture();
    var cli = Guid.NewGuid().ToString();
    var local = Guid.NewGuid().ToString();
    var path = fixture.AddSession(fixture.ScopeB, local, cli, 10);
    fixture.AddMarker(fixture.ScopeA, local, 20_000);
    var plan = fixture.BuildPlan();
    Equal(0, plan.Conflicts.Count);
    BackupManager.Apply(plan);
    False(File.Exists(path));
    True(File.Exists(Path.Combine(fixture.ScopeA.DirectoryPath, $"deleted_{cli}")));
    True(File.Exists(Path.Combine(fixture.ScopeB.DirectoryPath, $"deleted_{cli}")));
    True(fixture.BuildPlan().IsComplete);
}

static void ReservesPlannedFallbackPaths()
{
    using var fixture = new Fixture();
    var local = Guid.NewGuid().ToString();
    var first = Guid.NewGuid().ToString();
    var second = Guid.NewGuid().ToString();
    fixture.AddTranscript(first);
    fixture.AddTranscript(second);
    fixture.AddSession(fixture.ScopeA, local, first, 10);
    fixture.AddSession(fixture.ScopeB, local, second, 10);
    var third = Path.Combine(fixture.Paths.DesktopSessionRoot, Guid.NewGuid().ToString(), Guid.NewGuid().ToString());
    Directory.CreateDirectory(third);
    var plan = fixture.BuildPlan();
    Equal(0, plan.Conflicts.Count);
    Equal(plan.Actions.Count, plan.Actions.Select(action => action.DestinationPath).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    BackupManager.Apply(plan);
    Equal(2, Directory.GetFiles(third, "local_*.json").Length);
    True(fixture.BuildPlan().IsComplete);
}

static void FollowsTranscriptRotation()
{
    using var fixture = new Fixture();
    var oldCli = Guid.NewGuid().ToString();
    var newCli = Guid.NewGuid().ToString();
    var local = Guid.NewGuid().ToString();
    fixture.AddTranscript(oldCli);
    fixture.AddTranscript(newCli);
    var first = fixture.AddSession(fixture.ScopeA, local, oldCli, 10);
    var second = fixture.AddSession(fixture.ScopeB, local, newCli, 20);
    EditMetadata(second, root => root["priorCliSessionIds"] = new System.Text.Json.Nodes.JsonArray(oldCli));
    var transcripts = Snapshot(fixture.Paths.TranscriptRoot);
    var plan = fixture.BuildPlan();
    Equal(0, plan.Conflicts.Count);
    Equal(1, plan.Actions.Count(action => action.Kind == SyncActionKind.Update && action.DestinationPath == first));
    BackupManager.Apply(plan);
    foreach (var path in new[] { first, second })
    {
        Equal(newCli, ReadMetadata(path)["cliSessionId"]!.GetValue<string>());
        Equal($"local_{local}", ReadMetadata(path)["sessionId"]!.GetValue<string>());
    }

    foreach (var scope in new[] { fixture.ScopeA, fixture.ScopeB })
    {
        var saved = ReadMetadata(Path.Combine(scope.DirectoryPath, $"local_{oldCli}.json"));
        Equal(oldCli, saved["cliSessionId"]!.GetValue<string>());
        True(saved["title"]!.GetValue<string>().Contains("历史分支"));
        False(File.Exists(Path.Combine(scope.DirectoryPath, $"local_{newCli}.json")), "原入口可更新时不应生成同名备用入口");
    }

    Equal(transcripts, Snapshot(fixture.Paths.TranscriptRoot));
    True(fixture.BuildPlan().IsComplete);
}

static void RepairsDivergedBranchesAndLegacyAliases()
{
    using var fixture = new Fixture();
    var today = Guid.NewGuid().ToString();
    var yesterday = Guid.NewGuid().ToString();
    var local = Guid.NewGuid().ToString();
    fixture.AddTranscript(today);
    fixture.AddTranscript(yesterday);
    var source = fixture.AddSession(fixture.ScopeA, local, today, 30, "DLL 动态下载内存加载方案");
    var target = fixture.AddSession(fixture.ScopeB, local, yesterday, 20, "DLL 动态下载内存加载方案");
    EditMetadata(source, root => root["lastAssistantUuid"] = "today-head");
    EditMetadata(target, root =>
    {
        root["priorCliSessionIds"] = new System.Text.Json.Nodes.JsonArray(today);
        root["lastAssistantUuid"] = "yesterday-head";
    });
    var todayAlias = fixture.AddSession(fixture.ScopeB, today, today, 30);
    CopyMetadata(source, todayAlias, $"local_{today}");
    var yesterdayAlias = fixture.AddSession(fixture.ScopeA, yesterday, yesterday, 20);
    CopyMetadata(target, yesterdayAlias, $"local_{yesterday}");
    var plan = fixture.BuildPlan();
    Equal(0, plan.Conflicts.Count);
    Equal(plan.Actions.Count, plan.Actions.Select(action => action.DestinationPath).Distinct().Count());
    BackupManager.Apply(plan);
    Equal(today, ReadMetadata(target)["cliSessionId"]!.GetValue<string>());
    Equal("today-head", ReadMetadata(target)["lastAssistantUuid"]!.GetValue<string>());
    Equal("today-head", ReadMetadata(todayAlias)["lastAssistantUuid"]!.GetValue<string>());
    True(ReadMetadata(yesterdayAlias)["title"]!.GetValue<string>().Contains("历史分支"));
    Equal("yesterday-head", ReadMetadata(Path.Combine(fixture.ScopeB.DirectoryPath, $"local_{yesterday}.json"))["lastAssistantUuid"]!.GetValue<string>());
    True(fixture.BuildPlan().IsComplete, "旧版本生成的备用入口不应导致重复索引冲突或重复更新");
}

static void RefusesTiedTranscriptHeads()
{
    using var fixture = new Fixture();
    var first = Guid.NewGuid().ToString();
    var second = Guid.NewGuid().ToString();
    var local = Guid.NewGuid().ToString();
    fixture.AddTranscript(first);
    fixture.AddTranscript(second);
    fixture.AddSession(fixture.ScopeA, local, first, 10);
    var path = fixture.AddSession(fixture.ScopeB, local, second, 10);
    EditMetadata(path, root => root["priorCliSessionIds"] = new System.Text.Json.Nodes.JsonArray(first));
    var before = Snapshot(fixture.Paths.DesktopSessionRoot);
    var plan = fixture.BuildPlan();
    True(plan.Conflicts.Any(message => message.Contains("相同活动时间")));
    ThrowsInvalidOperation(() => BackupManager.Apply(plan));
    Equal(before, Snapshot(fixture.Paths.DesktopSessionRoot));
}

static void RefusesTiedMessageHeads()
{
    using var fixture = new Fixture();
    var cli = Guid.NewGuid().ToString();
    fixture.AddTranscript(cli);
    var first = fixture.AddSession(fixture.ScopeA, Guid.NewGuid().ToString(), cli, 10);
    var second = fixture.AddSession(fixture.ScopeB, Guid.NewGuid().ToString(), cli, 10);
    EditMetadata(first, root => root["lastAssistantUuid"] = "head-a");
    EditMetadata(second, root => root["lastAssistantUuid"] = "head-b");
    var plan = fixture.BuildPlan();
    True(plan.Conflicts.Count > 0);
    ThrowsInvalidOperation(() => BackupManager.Apply(plan));
}

static void RefusesUnknownProgressTime()
{
    using var fixture = new Fixture();
    var cli = Guid.NewGuid().ToString();
    fixture.AddTranscript(cli);
    var first = fixture.AddSession(fixture.ScopeA, Guid.NewGuid().ToString(), cli, 10);
    fixture.AddSession(fixture.ScopeB, Guid.NewGuid().ToString(), cli, 20);
    EditMetadata(first, root => root.Remove("lastActivityAt"));
    var plan = fixture.BuildPlan();
    True(plan.Conflicts.Any(message => message.Contains("缺少有效活动时间")));
    ThrowsInvalidOperation(() => BackupManager.Apply(plan));
}

static void RestoresProgressAndBranches()
{
    using var fixture = new Fixture();
    AddRotatedSessions(fixture);
    var before = Snapshot(fixture.Paths.DesktopSessionRoot);
    var result = BackupManager.Apply(fixture.BuildPlan());
    True(result.FilesUpdated > 0);
    BackupManager.Restore(result.BackupDirectory);
    Equal(before, Snapshot(fixture.Paths.DesktopSessionRoot));
}

static void RollsBackPartialProgressUpdate()
{
    using var fixture = new Fixture();
    AddRotatedSessions(fixture);
    var before = Snapshot(fixture.Paths.DesktopSessionRoot);
    var plan = fixture.BuildPlan();
    var fault = new SyncAction((SyncActionKind)999, "fault", "", Path.Combine(fixture.ScopeA.DirectoryPath, "fault"), fixture.ScopeA);
    ThrowsInvalidData(() => BackupManager.Apply(plan with { Actions = [.. plan.Actions, fault] }));
    Equal(before, Snapshot(fixture.Paths.DesktopSessionRoot));
}

static void CapturesSourcesBeforeUpdating()
{
    using var fixture = new Fixture();
    var (oldCli, _, _) = AddRotatedSessions(fixture);
    var plan = fixture.BuildPlan();
    BackupManager.Apply(plan with { Actions = plan.Actions.OrderBy(action => action.Kind == SyncActionKind.Update ? 0 : 1).ToList() });
    foreach (var scope in new[] { fixture.ScopeA, fixture.ScopeB })
    {
        Equal(oldCli, ReadMetadata(Path.Combine(scope.DirectoryPath, $"local_{oldCli}.json"))["cliSessionId"]!.GetValue<string>());
    }

    True(fixture.BuildPlan().IsComplete);
}

static void RefusesChangedProgressSource()
{
    using var fixture = new Fixture();
    var (_, _, source) = AddRotatedSessions(fixture);
    var plan = fixture.BuildPlan();
    File.AppendAllText(source, " ");
    var before = Snapshot(fixture.Paths.DesktopSessionRoot);
    ThrowsInvalidData(() => BackupManager.Apply(plan));
    Equal(before, Snapshot(fixture.Paths.DesktopSessionRoot));
}

static void KeepsSeparateWorkspaceBranches()
{
    using var fixture = new Fixture();
    var (_, _, source) = AddRotatedSessions(fixture);
    EditMetadata(source, root => root["cwd"] = Path.Combine(fixture.Root, "different-project"));
    var plan = fixture.BuildPlan();
    Equal(0, plan.Conflicts.Count);
    False(plan.Actions.Any(action => action.Kind == SyncActionKind.Update));
    Equal(2, plan.Actions.Count(action => action.Kind == SyncActionKind.Create));
}

static (string OldCli, string NewCli, string Source) AddRotatedSessions(Fixture fixture)
{
    var oldCli = Guid.NewGuid().ToString();
    var newCli = Guid.NewGuid().ToString();
    var local = Guid.NewGuid().ToString();
    fixture.AddTranscript(oldCli);
    fixture.AddTranscript(newCli);
    fixture.AddSession(fixture.ScopeA, local, oldCli, 10);
    var source = fixture.AddSession(fixture.ScopeB, local, newCli, 20);
    EditMetadata(source, root => root["priorCliSessionIds"] = new System.Text.Json.Nodes.JsonArray(oldCli));
    return (oldCli, newCli, source);
}

static System.Text.Json.Nodes.JsonObject ReadMetadata(string path) =>
    System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();

static void EditMetadata(string path, Action<System.Text.Json.Nodes.JsonObject> edit)
{
    var root = ReadMetadata(path);
    edit(root);
    File.WriteAllText(path, root.ToJsonString());
}

static void CopyMetadata(string source, string destination, string sessionId)
{
    var root = ReadMetadata(source);
    root["sessionId"] = sessionId;
    File.WriteAllText(destination, root.ToJsonString());
}

static string Snapshot(string root) => string.Join("\n", Directory.GetFiles(root, "*", SearchOption.AllDirectories)
    .Order(StringComparer.Ordinal).Select(path => $"{Path.GetRelativePath(root, path)}:{Convert.ToBase64String(File.ReadAllBytes(path))}"));

static void ThrowsInvalidData(Action action)
{
    try { action(); }
    catch (InvalidDataException) { return; }
    throw new InvalidOperationException("应拒绝无效或已变化的数据。");
}

static void ThrowsInvalidOperation(Action action)
{
    try { action(); }
    catch (InvalidOperationException) { return; }
    throw new Exception("应在冲突时拒绝写入。");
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

    public string AddMarker(AccountScope scope, string id, long milliseconds)
    {
        var path = Path.Combine(scope.DirectoryPath, $"deleted_{id}");
        File.WriteAllText(path, milliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return path;
    }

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
