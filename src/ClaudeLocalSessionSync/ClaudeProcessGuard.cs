using System.Diagnostics;

namespace ClaudeLocalSessionSync;

public static class ClaudeProcessGuard
{
    public static IReadOnlyList<string> FindRunningClaudeProcesses()
    {
        var results = new List<string>();
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var name = process.ProcessName;
                if (string.Equals(name, "claude", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("Claude Helper", StringComparison.OrdinalIgnoreCase))
                {
                    results.Add($"{name} (PID {process.Id})");
                }
            }
            catch
            {
                // A process can disappear or deny access while enumerating.
            }
            finally
            {
                process.Dispose();
            }
        }

        return results;
    }
}

