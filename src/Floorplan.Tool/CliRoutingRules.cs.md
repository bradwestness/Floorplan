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
- When `arg == "guide"`, returns `result == CliCommand.Guide`
- When `arg == "verify"`, returns `result == CliCommand.Verify`
- When `arg == "parse"`, returns `result == CliCommand.Parse`
- When `arg == "check"`, returns `result == CliCommand.Check`

| arg | returns |
| --- | --- |
| "--help" | Help |
| "-v" | Version |
| "init" | Init |
| "guide" | Guide |
| "verify" | Verify |
| "parse" | Parse |
| "check" | Check |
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

Determines whether `dotnet fp init` creates, leaves unchanged, preserves, or updates a managed file (`SKILL.md`, `AGENTS.md` block).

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
