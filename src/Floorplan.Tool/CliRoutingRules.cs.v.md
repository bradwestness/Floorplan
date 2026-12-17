# Floorplan/Tool/CliRoutingRules

Z3-proved CLI command routing, exit-code policy, and idempotent managed-file transition rules for `dotnet fp`.

## Permissions
- Only: `pure`

## Behavior

### `ClassifyCommand(arg: string) -> CliCommand`

Maps the first CLI argument to a strongly-typed `CliCommand`.

- When `arg == "-h" or arg == "--help" or arg == "help"`, returns `result == CliCommand.Help`
- When `arg == "-v" or arg == "--version" or arg == "version"`, returns `result == CliCommand.Version`
- When `arg == "init"`, returns `result == CliCommand.Init`
- When `arg == "setup"`, returns `result == CliCommand.Setup`
- When `arg == "guide"`, returns `result == CliCommand.Guide`
- When `arg == "verify"`, returns `result == CliCommand.Verify`
- When `arg == "parse"`, returns `result == CliCommand.Parse`
- When `arg == "check"`, returns `result == CliCommand.Check`
- When `arg == "doc"`, returns `result == CliCommand.Doc`
- When `arg == "mcp"`, returns `result == CliCommand.Mcp`

| arg | returns |
| --- | --- |
| "--help" | Help |
| "-v" | Version |
| "init" | Init |
| "setup" | Setup |
| "guide" | Guide |
| "verify" | Verify |
| "parse" | Parse |
| "check" | Check |
| "doc" | Doc |
| "mcp" | Mcp |
| "bogus" | Unknown |

### `ComputeExitCode(usageError: bool, failureCount: int) -> int`

Computes standard POSIX CLI exit codes (`0` = success, `1` = verification/parse failure, `2` = CLI usage error).

- Given `failureCount >= 0`
- Returns `0 <= result <= 2`
- When `usageError`, returns `result == 2`
- When `not usageError and failureCount > 0`, returns `result == 1`
- When `not usageError and failureCount == 0`, returns `result == 0`

| usageError | failureCount | returns |
| --- | --- | --- |
| false | 0 | 0 |
| false | 3 | 1 |
| true | 0 | 2 |
| true | 5 | 2 |

### `DecideManagedFileAction(fileExists: bool, contentMatches: bool, syncRequested: bool) -> ManagedFileAction`

Determines whether `dotnet fp init` creates, leaves unchanged, preserves, or updates a managed file or entry (`SKILL.md`, `AGENTS.md` block, `.vscode/settings.json`, `.mcp.json`).

- When `not fileExists`, returns `result == ManagedFileAction.Create`
- When `fileExists and contentMatches`, returns `result == ManagedFileAction.Unchanged`
- When `fileExists and not contentMatches and syncRequested`, returns `result == ManagedFileAction.Update`
- When `fileExists and not contentMatches and not syncRequested`, returns `result == ManagedFileAction.KeepExisting`

| fileExists | contentMatches | syncRequested | returns |
| --- | --- | --- | --- |
| false | false | false | Create |
| true | true | false | Unchanged |
| true | false | false | KeepExisting |
| true | false | true | Update |

### `DecideZ3Action(hasEnvOverride: bool, onPath: bool, inManagedCache: bool, allowDownload: bool, forceInstall: bool) -> Z3ResolutionAction`

Determines how `dotnet fp` resolves or provisions the `z3` executable (`FLOORPLAN_Z3` > `PATH` > managed cache > pinned download).

- When `forceInstall and allowDownload`, returns `result == Z3ResolutionAction.Download`
- When `forceInstall and not allowDownload`, returns `result == Z3ResolutionAction.Unavailable`
- When `not forceInstall and hasEnvOverride`, returns `result == Z3ResolutionAction.UseEnv`
- When `not forceInstall and not hasEnvOverride and onPath`, returns `result == Z3ResolutionAction.UsePath`
- When `not forceInstall and not hasEnvOverride and not onPath and inManagedCache`, returns `result == Z3ResolutionAction.UseManagedCache`
- When `not forceInstall and not hasEnvOverride and not onPath and not inManagedCache and allowDownload`, returns `result == Z3ResolutionAction.Download`
- When `not forceInstall and not hasEnvOverride and not onPath and not inManagedCache and not allowDownload`, returns `result == Z3ResolutionAction.Unavailable`

| hasEnvOverride | onPath | inManagedCache | allowDownload | forceInstall | returns |
| --- | --- | --- | --- | --- | --- |
| true | true | true | true | false | UseEnv |
| false | true | true | true | false | UsePath |
| false | false | true | true | false | UseManagedCache |
| false | false | false | true | false | Download |
| false | false | false | false | false | Unavailable |
| true | true | true | true | true | Download |
| false | true | true | false | true | Unavailable |

### `DecideMcpContainer(hasMcpServersObj: bool, hasMcpServersBadType: bool, hasServersObj: bool, hasServersBadType: bool) -> McpContainerTarget`

Determines which root JSON property `.mcp.json` merging targets (`mcpServers` preferred, falling back to `servers` if present, or creating `mcpServers` when absent).

- When `hasMcpServersBadType`, returns `result == McpContainerTarget.Invalid`
- When `not hasMcpServersBadType and hasMcpServersObj`, returns `result == McpContainerTarget.McpServers`
- When `not hasMcpServersBadType and not hasMcpServersObj and hasServersObj`, returns `result == McpContainerTarget.Servers`
- When `not hasMcpServersBadType and not hasMcpServersObj and not hasServersObj and hasServersBadType`, returns `result == McpContainerTarget.Invalid`
- When `not hasMcpServersBadType and not hasMcpServersObj and not hasServersObj and not hasServersBadType`, returns `result == McpContainerTarget.CreateMcpServers`

| hasMcpServersObj | hasMcpServersBadType | hasServersObj | hasServersBadType | returns |
| --- | --- | --- | --- | --- |
| true | false | false | false | McpServers |
| true | false | false | true | McpServers |
| false | true | true | false | Invalid |
| false | false | true | false | Servers |
| false | false | false | true | Invalid |
| false | false | false | false | CreateMcpServers |
