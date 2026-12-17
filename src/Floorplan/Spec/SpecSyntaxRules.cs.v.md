# Floorplan/Spec/SpecSyntaxRules

Z3-proved classification and bounds predicates used by Floorplan's `*.cs.v.md` parser, contract tokenizer, and workspace discovery.

## Permissions
- Only: `pure`

## Behavior

### `ClassifySectionHeading(heading: string) -> SpecSectionKind`

Classifies a level-2 Markdown heading inside a VerifiedMark `*.cs.v.md` document.

- When `heading == "Permissions"`, returns `result == SpecSectionKind.Permissions`
- When `heading == "Constants"`, returns `result == SpecSectionKind.Constants`
- When `heading == "Invariants"`, returns `result == SpecSectionKind.Invariants`
- When `heading == "Limits"`, returns `result == SpecSectionKind.Limits`
- When `heading == "State Machine"`, returns `result == SpecSectionKind.States`
- When `heading == "Implements"`, returns `result == SpecSectionKind.Implements`
- When `heading == "Imports"`, returns `result == SpecSectionKind.Imports`
- When `heading == "Bindings"`, returns `result == SpecSectionKind.Bindings`
- When `heading == "Topology"`, returns `result == SpecSectionKind.Topology`
- When `heading == "Behavior"`, returns `result == SpecSectionKind.Behavior`
- When `heading == "Interface"`, returns `result == SpecSectionKind.Interface`
- When `heading == "Tests"`, returns `result == SpecSectionKind.Tests`
- When `heading == "Expect Failure"`, returns `result == SpecSectionKind.ExpectFailure`
- When `heading == "Sequence" or starts_with(heading, "Sequence:")`, returns `result == SpecSectionKind.Sequence`

| heading | returns |
| --- | --- |
| "Permissions" | Permissions |
| "Constants" | Constants |
| "Invariants" | Invariants |
| "Limits" | Limits |
| "State Machine" | States |
| "States" | Other |
| "Implements" | Implements |
| "Imports" | Imports |
| "Bindings" | Bindings |
| "Topology" | Topology |
| "Behavior" | Behavior |
| "Interface" | Interface |
| "Tests" | Tests |
| "Expect Failure" | ExpectFailure |
| "Sequence" | Sequence |
| "Sequence: happy-path" | Sequence |
| "Notes" | Other |

### `ClassifyOverflowMode(value: string) -> OverflowMode`

Classifies an `- Overflow:` setting from `## Limits`.

- When `value == "checked"`, returns `result == OverflowMode.Checked`
- When `value == "bv"`, returns `result == OverflowMode.BitVec`
- When `value != "checked" and value != "bv"`, returns `result == OverflowMode.Unbounded`

| value | returns |
| --- | --- |
| "checked" | Checked |
| "bv" | BitVec |
| "unbounded" | Unbounded |

### `IsValidOverflowMode(value: string) -> bool`

Returns `true` if `value` is a recognized lowercase `- Overflow:` mode (`checked`, `unbounded`, or `bv`).

- Returns `result == (value == "checked" or value == "unbounded" or value == "bv")`

| value | returns |
| --- | --- |
| "checked" | true |
| "unbounded" | true |
| "bv" | true |
| "int" | false |
| "bv32" | false |
| "bv64" | false |
| "check" | false |
| "" | false |

### `ClassifyKeyword(word: string) -> ContractTokenKind`

Classifies a contract-expression identifier word into a keyword token or `ContractTokenKind.Identifier`.

- When `word == "and"`, returns `result == ContractTokenKind.And`
- When `word == "or"`, returns `result == ContractTokenKind.Or`
- When `word == "not"`, returns `result == ContractTokenKind.Not`
- When `word == "implies"`, returns `result == ContractTokenKind.Implies`
- When `word == "true"`, returns `result == ContractTokenKind.True`
- When `word == "false"`, returns `result == ContractTokenKind.False`
- When `word == "null"`, returns `result == ContractTokenKind.Null`

| word | returns |
| --- | --- |
| "and" | And |
| "or" | Or |
| "not" | Not |
| "implies" | Implies |
| "true" | True |
| "false" | False |
| "null" | Null |
| "amountCents" | Identifier |

### `IsAsciiIdentStart(codePoint: int) -> bool`

Returns `true` if `codePoint` is an ASCII letter (`A-Z`, `a-z`) or underscore (`_`).

- Returns `result == ((65 <= codePoint <= 90) or (97 <= codePoint <= 122) or codePoint == 95)`

| codePoint | returns |
| --- | --- |
| 65 | true |
| 95 | true |
| 122 | true |
| 48 | false |

### `IsAsciiIdentPart(codePoint: int) -> bool`

Returns `true` if `codePoint` is an ASCII letter, digit (`0-9`), or underscore (`_`).

- Returns `result == ((65 <= codePoint <= 90) or (97 <= codePoint <= 122) or (48 <= codePoint <= 57) or codePoint == 95)`

| codePoint | returns |
| --- | --- |
| 48 | true |
| 57 | true |
| 95 | true |
| 45 | false |

### `IsValidParamColonIndex(colonIndex: int, segmentLength: int) -> bool`

Ensures a parameter `name: type` colon separator leaves non-empty slices on both sides.

- Returns `result == (colonIndex > 0 and colonIndex < segmentLength - 1)`

| colonIndex | segmentLength | returns |
| --- | --- | --- |
| 1 | 5 | true |
| 0 | 5 | false |
| 4 | 5 | false |
| -1 | 5 | false |

### `IsValidBacktickBounds(length: int, firstChar: int, lastChar: int) -> bool`

Validates that a backtick-wrapped contract expression has non-empty interior content surrounded by ASCII backticks (`96`).

- Returns `result == (length >= 3 and firstChar == 96 and lastChar == 96)`

| length | firstChar | lastChar | returns |
| --- | --- | --- | --- |
| 5 | 96 | 96 | true |
| 2 | 96 | 96 | false |
| 5 | 34 | 96 | false |

### `IsBuildArtifactPath(normalizedPath: string) -> bool`

Identifies forward-slash-normalized paths inside `/bin/`, `/obj/`, or `/.floorplan-cache/` directories.

- Returns `result == (contains(normalizedPath, "/bin/") or contains(normalizedPath, "/obj/") or contains(normalizedPath, "/.floorplan-cache/"))`

| normalizedPath | returns |
| --- | --- |
| "src/Floorplan/bin/Release/Foo.cs" | true |
| "src/Floorplan/obj/Debug/Foo.cs" | true |
| "src/Floorplan/.floorplan-cache/abc.proof" | true |
| "src/Floorplan/Spec/SpecParser.cs" | false |

### `IsSafeRelativeFixturePath(path: string) -> bool`

Rejects empty, leading/trailing-whitespace, absolute, drive-qualified, or parent-traversing `@file(...)` fixture paths.

- Returns `result == (not is_empty(path) and not starts_with(path, " ") and not ends_with(path, " ") and not starts_with(path, "\t") and not ends_with(path, "\t") and not starts_with(path, "\r") and not ends_with(path, "\r") and not starts_with(path, "\n") and not ends_with(path, "\n") and not starts_with(path, "/") and not starts_with(path, "\\") and not contains(path, "..") and not contains(path, ":"))`

| path | returns |
| --- | --- |
| "fixtures/escaped.html" | true |
| "../secret.txt" | false |
| "/etc/passwd" | false |
| " /etc/passwd" | false |
| "\tfixtures/a.txt" | false |
| "C:\\secret.txt" | false |
| "" | false |

### `IsSafeRelativeImportPath(path: string) -> bool`

Rejects empty, leading/trailing-whitespace, absolute, or drive-qualified `## Imports` paths while permitting `..` segments that are subsequently confined to the workspace root.

- Returns `result == (not is_empty(path) and not starts_with(path, " ") and not ends_with(path, " ") and not starts_with(path, "\t") and not ends_with(path, "\t") and not starts_with(path, "\r") and not ends_with(path, "\r") and not starts_with(path, "\n") and not ends_with(path, "\n") and not starts_with(path, "/") and not starts_with(path, "\\") and not contains(path, ":"))`

| path | returns |
| --- | --- |
| "../rust-core/src/pricing.rs.v.md" | true |
| "sibling.cs.v.md" | true |
| "/etc/passwd" | false |
| " ../sibling.cs.v.md" | false |
| "C:\\secret.v.md" | false |
| "" | false |

### `IsValidSimulationBounds(seeds: int, seedStart: long) -> bool`

Validates `#### Simulate (N seeds, seed_start: M)` bounds (`1 <= seeds <= 10000`, `seedStart >= 0`, and `seedStart + (seeds - 1)` fits in signed 64-bit `long`).

- Returns `result == (1 <= seeds <= 10000 and seedStart >= 0 and seedStart <= 9223372036854775807 - (seeds - 1))`

| seeds | seedStart | returns |
| --- | --- | --- |
| 1 | 0 | true |
| 50 | 1000 | true |
| 10000 | 1 | true |
| 1 | 9223372036854775807 | true |
| 2 | 9223372036854775807 | false |
| 0 | 1 | false |
| 10001 | 1 | false |
| 10 | -1 | false |
