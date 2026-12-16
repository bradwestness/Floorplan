# Floorplan/Spec/SpecSyntaxRules

Z3-proved classification and bounds predicates used by Floorplan's `*.cs.md` parser, contract tokenizer, and workspace discovery.

## Permissions
- Only: `pure`

## Behavior

### `ClassifySectionHeading(heading: string) -> SpecSectionKind`

Classifies a level-2 Markdown heading inside a `*.cs.md` document.

- When `heading == "Permissions"`, returns `result == SpecSectionKind.Permissions`
- When `heading == "Limits"`, returns `result == SpecSectionKind.Limits`
- When `heading == "States"`, returns `result == SpecSectionKind.States`
- When `heading == "Behavior"`, returns `result == SpecSectionKind.Behavior`
- When `heading != "Permissions" and heading != "Limits" and heading != "States" and heading != "Behavior"`, returns `result == SpecSectionKind.Other`

| heading | returns |
| --- | --- |
| "Permissions" | Permissions |
| "Limits" | Limits |
| "States" | States |
| "Behavior" | Behavior |
| "Notes" | Other |

### `ClassifyOverflowMode(value: string) -> OverflowMode`

Classifies an `- Overflow:` setting from `## Limits`.

- When `value == "checked"`, returns `result == OverflowMode.Checked`
- When `value == "bv32"`, returns `result == OverflowMode.BitVec32`
- When `value == "bv64"`, returns `result == OverflowMode.BitVec64`
- When `value != "checked" and value != "bv32" and value != "bv64"`, returns `result == OverflowMode.Unbounded`

| value | returns |
| --- | --- |
| "checked" | Checked |
| "bv32" | BitVec32 |
| "bv64" | BitVec64 |
| "unbounded" | Unbounded |
| "int" | Unbounded |

### `ClassifyKeyword(word: string) -> ContractTokenKind`

Classifies a contract-expression identifier word into a keyword token or `ContractTokenKind.Identifier`.

- When `word == "and"`, returns `result == ContractTokenKind.And`
- When `word == "or"`, returns `result == ContractTokenKind.Or`
- When `word == "not"`, returns `result == ContractTokenKind.Not`
- When `word == "implies"`, returns `result == ContractTokenKind.Implies`
- When `word == "true"`, returns `result == ContractTokenKind.True`
- When `word == "false"`, returns `result == ContractTokenKind.False`

| word | returns |
| --- | --- |
| "and" | And |
| "or" | Or |
| "not" | Not |
| "implies" | Implies |
| "true" | True |
| "false" | False |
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
