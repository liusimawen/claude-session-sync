# Claude Desktop 本地任务共享工具

让同一台 Windows 或 macOS 电脑上的多个 Claude 账号看到并继续同一批 **Claude Code 本地任务**。

工具只同步 Desktop 侧的任务入口；真正的任务正文仍由 Claude Code 保存在 `~/.claude/projects`。它不会读取、保存或切换账号令牌，也不会处理普通聊天、Cowork、Remote、Dispatch 或云端任务。

**删除状态也会跨账号同步**：任一已发现账号留下的 Claude `deleted_<UUID>` 标记，会阻止同一任务再次补回，并移除其他账号的对应入口。同步保留 JSONL 正文、项目文件和 worktree。

**1.1.0 起也更新已有会话的正文指向和进度**：切换账号后原入口会跟随最新活动，不再只补充同名入口。只更新对话进度字段，保留目标账号的权限、桥接、环境、标题及归档设置。

## 使用前提

1. 两个账号都至少创建过一次 `Local` 类型的 Code 任务。这样 Claude Desktop 才会为两个账号建立本地目录。
2. 切换账号并结束当前回合。
3. 正常退出 Claude Desktop，确认所有 Claude 窗口和本地任务都已关闭。

## 直接运行发布版本

本次生成的 `artifacts` 目录包含两个免安装版本：

- `win-x64/claude-session-sync.exe`：64 位 Windows。
- `osx-arm64/claude-session-sync`：Apple 芯片 Mac。

Intel Mac 可按下文的 `osx-x64` 发布命令构建。

macOS 首次使用前需要赋予执行权限：

```text
chmod +x ./claude-session-sync
./claude-session-sync plan
```

可先运行 `claude-session-sync --version` 确认使用的是 `1.1.0` 或更新版本。`status` / `plan` 也会显示版本，备份清单会记录版本和执行路径，便于排查误用旧文件。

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

## 删除会话后避免切换账号时再次出现

1. 在 Claude Desktop 中删除不再需要的本地 Code 任务。
2. 完全退出 Claude Desktop。
3. 运行 `claude-session-sync plan`，查看将新增/移除的入口、任务标题和将写入的删除标记。
4. 确认计划后执行 `claude-session-sync sync --apply`，再重新打开 Claude、切换账号。

本工具是手动同步工具。仅在 Claude 中点击删除后直接切换账号，其他账号的旧入口会一直保留，直到执行同步。

删除标记按正文 `cliSessionId` 关联，也兼容 Claude 为 Desktop 入口 ID 写入的标记。没有正文的残留入口仍可同步删除；仅有删除标记的账号/组织目录也会参与扫描。即使所有入口均已删除，标记仍会传播，防止旧副本被重新导入。

如果发现删除后仍有会话活动、活动时间缺失、删除标记损坏或入口 ID 对应多个不同正文，工具会报告冲突，整个计划不会写入。活动时间取自入口中的 `lastActivityAt`，不会把打开旧会话导致的文件修改时间变化当成新活动。

需要保留有冲突的任务时，先在 Claude 中确认并重新导入/继续任务，再在备份后处理各账号对应的旧删除标记；需要删除时，确认该任务不再使用后，在 Claude 中重新删除较新的入口，再生成同步计划。工具不会自行猜测应保留还是删除。

每次写入前会备份受影响的入口和删除标记，写入失败自动回滚；`restore` 会恢复被删除的入口、被更新的旧标记，并移除本次新增的标记。恢复不会撤销原本就存在的删除标记，后续再次同步仍会尊重这些标记。

## 同步今天的对话进度

同步先识别相同 Desktop `sessionId`。如果正文 ID 不同，只有工作目录相同且 `priorCliSessionIds` 能证明属于同一正文链时，才会更新原入口；仅标题相同不会合并。相同正文的已有入口和旧版本生成的备用入口，也会更新到一致的对话进度。

最新进度取自 `lastActivityAt`，不会使用文件修改时间决定覆盖方向。活动时间缺失，或最新时间相同却对应不同正文/消息头时，工具会报告冲突并拒绝整个计划。

同一入口的相关正文已经分叉时，原入口指向最近活动的正文，同时为其余正文保留带“历史分支 <正文 ID 前八位>”后缀的入口。不同分支的 JSONL 都保留，不拼接或改写正文。已由旧版生成的同一正文备用入口会保留并更新进度。

`plan` 会明确列出更新前后的正文 ID 和活动时间。更新入口、创建/标注历史分支都纳入备份和失败回滚；执行前会验证源入口和目标入口是否在扫描后发生变化。

## Windows

工具会自动查找普通安装和 Microsoft Store/MSIX 安装的 Claude Desktop 数据目录，包括新版 Claude 迁移后的 `%LOCALAPPDATA%\Claude-Data\<安装标识>`（1.1.1 起）。旧目录里留有 `.user-data-left.*` 迁移标记时会被跳过。Claude Code 本地任务正文默认位于：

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

推荐使用发布脚本生成单文件版本，并同时更新 `artifacts` 和旧的 `bin/.../publish` 目录，避免运行到上次遗留的旧文件：

```text
sh scripts/publish.sh
sh scripts/publish.sh osx-x64
```

脚本默认发布 Apple 芯片 Mac 和 Windows x64；第二条命令可单独发布 Intel Mac。也可手动指定统一输出位置：

```text
dotnet publish src/ClaudeLocalSessionSync -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o artifacts/win-x64
dotnet publish src/ClaudeLocalSessionSync -c Release -r osx-arm64 --self-contained true -p:PublishSingleFile=true -o artifacts/osx-arm64
dotnet publish src/ClaudeLocalSessionSync -c Release -r osx-x64 --self-contained true -p:PublishSingleFile=true -o artifacts/osx-x64
```

## 安全设计

- 只为能在 `~/.claude/projects` 找到对应正文的任务新增入口；已删除任务的残留入口即使正文缺失也会移除。
- 正常任务的已有入口只更新进度字段，保留账号设置；缺失入口仅在没有删除标记时补充。
- 同一入口的相关正文切换时先保留历史分支，所有 JSONL 正文均不修改。
- 删除标记优先，同一任务的删除状态会同步到所有已发现账号；仅移除入口，保留正文和项目文件。
- 删除后出现新活动、时间缺失、标记无法识别或删除对象存在歧义时停止写入。
- 同一本地任务产生多个正文时，会用 `local_<cliSessionId>.json` 创建确定性的备用入口，不覆盖原入口。
- 正常任务遇到重复入口、备用入口仍被占用或删除状态无法识别时停止写入。
- 写入前备份，写入失败时自动恢复。
- 执行前检查入口和删除标记是否在扫描后发生变化，发现变化拒绝写入并要求重新生成计划。
- Claude 仍在运行时拒绝同步，避免与 Desktop 同时写文件。
- 不同步 `local-agent-mode-sessions`、浏览器数据库、Cookie 或任何凭据。
