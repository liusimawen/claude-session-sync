namespace ClaudeLocalSessionSync;

public sealed record CliOptions(
    string Command,
    string? DesktopRoot,
    string? ClaudeRoot,
    string? TranscriptRoot,
    string? BackupRoot,
    string? BackupDirectory,
    bool Apply)
{
    public static CliOptions Parse(string[] args)
    {
        var command = args.Length == 0 ? "help" : args[0].ToLowerInvariant();
        string? desktopRoot = null;
        string? claudeRoot = null;
        string? transcriptRoot = null;
        string? backupRoot = null;
        string? backupDirectory = null;
        var apply = false;

        for (var index = 1; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--apply":
                    apply = true;
                    break;
                case "--desktop-root":
                    desktopRoot = ReadValue(args, ref index);
                    break;
                case "--claude-root":
                    claudeRoot = ReadValue(args, ref index);
                    break;
                case "--transcript-root":
                    transcriptRoot = ReadValue(args, ref index);
                    break;
                case "--backup-root":
                    backupRoot = ReadValue(args, ref index);
                    break;
                case "--backup":
                    backupDirectory = ReadValue(args, ref index);
                    break;
                default:
                    throw new ArgumentException($"未知参数：{args[index]}");
            }
        }

        return new CliOptions(
            command,
            desktopRoot,
            claudeRoot,
            transcriptRoot,
            backupRoot,
            backupDirectory,
            apply);
    }

    private static string ReadValue(string[] args, ref int index)
    {
        index++;
        if (index >= args.Length || string.IsNullOrWhiteSpace(args[index]))
        {
            throw new ArgumentException("参数后缺少路径。");
        }

        return args[index];
    }
}

