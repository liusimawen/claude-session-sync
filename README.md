# Claude Desktop 本地任务共享工具

让同一台 Windows 或 macOS 电脑上的多个 Claude 账号看到并继续同一批 **Claude Code 本地任务**。

工具只同步 Desktop 侧的任务入口；真正的任务正文仍由 Claude Code 保存在 `~/.claude/projects`。它不会读取、保存或切换账号令牌，也不会处理普通聊天、Cowork、Remote、Dispatch 或云端任务。

## 使用前提

1. 两个账号都至少创建过一次 `Local` 类型的 Code 任务。这样 Claude Desktop 才会为两个账号建立本地目录。
2. 切换账号并结束当前回合。
3. 正常退出 Claude Desktop，确认所有 Claude 窗口和本地任务都已关闭。

## 直接运行发布版本

仓库的 `artifacts` 目录提供三个免安装版本：

- `win-x64/claude-session-sync.exe`：64 位 Windows。
- `osx-arm64/claude-session-sync`：Apple 芯片 Mac。
- `osx-x64/claude-session-sync`：Intel Mac。

macOS 首次使用前需要赋予执行权限：

```text
chmod +x ./claude-session-sync
./claude-session-sync plan
```

这些 Mac 文件没有 Apple 开发者签名。如果系统阻止运行，建议按本文后面的构建命令在 Mac 本机生成，不要关闭系统整体安全保护。

## 常用命令

先查看当前状态和同步计划：

```text
claude-session-sync status
claude-session-sync plan
```

不带 `--apply` 的命令永远不会写入。确认计划后执行：

```text
claude-session-sync sync --apply
claude-session-sync verify
```

同步前会自动建立备份。需要撤销时：

```text
claude-session-sync restore --backup <同步时显示的备份目录>
claude-session-sync restore --backup <同步时显示的备份目录> --apply
```

恢复同样要求 Claude Desktop 完全退出。

## Windows

工具会自动查找普通安装和 Microsoft Store/MSIX 安装的 Claude Desktop 数据目录。Claude Code 本地任务正文默认位于：

```text
%USERPROFILE%\.claude\projects
```

将 `artifacts\\win-x64\\claude-session-sync.exe` 复制到 Windows 后，可在 PowerShell 中直接运行：

```powershell
.\claude-session-sync.exe plan
.\claude-session-sync.exe sync --apply
```

## macOS

工具会自动检查普通安装目录以及受容器保护的安装目录。Claude Code 本地任务正文默认位于：

```text
~/.claude/projects
```

macOS 登录凭据由系统钥匙串保护，本工具不会接触钥匙串。请先在 Claude Desktop 中完成账号切换，再运行同步。

如果自动查找失败，可以指定路径：

```text
claude-session-sync plan \
  --desktop-root "$HOME/Library/Application Support/Claude" \
  --claude-root "$HOME/.claude"
```

`--desktop-root` 既可以指向 Claude 数据目录，也可以直接指向 `claude-code-sessions`。

## 构建与测试

需要 .NET 8 SDK：

```text
dotnet build ClaudeLocalSessionSync.sln -c Release
dotnet run --project tests/ClaudeLocalSessionSync.Tests -c Release
```

发布单文件版本：

```text
dotnet publish src/ClaudeLocalSessionSync -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
dotnet publish src/ClaudeLocalSessionSync -c Release -r osx-arm64 --self-contained true -p:PublishSingleFile=true
dotnet publish src/ClaudeLocalSessionSync -c Release -r osx-x64 --self-contained true -p:PublishSingleFile=true
```

## 安全设计

- 只有能在 `~/.claude/projects` 找到对应正文的任务才会同步。
- 已存在的任务入口不会被覆盖；工具只补充缺失入口。
- 同一本地任务产生多个正文时，会用 `local_<cliSessionId>.json` 创建确定性的备用入口，不覆盖原入口。
- 遇到重复任务、备用入口仍被占用或无法识别的数据时停止写入。
- 写入前备份，写入失败时自动恢复。
- Claude 仍在运行时拒绝同步，避免与 Desktop 同时写文件。
- 不同步 `local-agent-mode-sessions`、浏览器数据库、Cookie 或任何凭据。
