namespace ClaudeLocalSessionSync;

public static class SyncPlanner
{
    public static SyncPlan Build(ScanResult scan)
    {
        var actions = new List<SyncAction>();
        var conflicts = new List<string>(scan.Errors);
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

        var deleted = DeletionPlanner.Build(scan, actions, conflicts);
        SessionPlanner.Build(scan, deleted, actions, conflicts);

        return new SyncPlan(scan, actions, conflicts);
    }

    private static string Short(string value) => value.Length <= 8 ? value : value[..8];
}
