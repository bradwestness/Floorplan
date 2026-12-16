# Floorplan/Verification/Z3OutputRules

Z3-proved classification predicates for Z3 solver stdout verdicts and SMT-LIB2 model entries.

## Permissions
- Only: `pure`

## Behavior

### `ClassifyStatusLine(firstLine: string) -> Z3Status`

Classifies the first non-empty output line returned by Z3.

- When `firstLine == "unsat"`, returns `result == Z3Status.Proved`
- When `firstLine == "sat"`, returns `result == Z3Status.Counterexample`
- When `firstLine != "unsat" and firstLine != "sat"`, returns `result == Z3Status.Unknown`

| firstLine | returns |
| --- | --- |
| "unsat" | Proved |
| "sat" | Counterexample |
| "unknown" | Unknown |
| "" | Unknown |

### `IsInternalHelperName(symbolName: string) -> bool`

Identifies Floorplan's internal SMT-LIB2 helper definitions (`fp_*`) that should be omitted from user counterexamples.

- Returns `result == starts_with(symbolName, "fp_")`

| symbolName | returns |
| --- | --- |
| "fp_div" | true |
| "fp_rem" | true |
| "amountCents" | false |

### `IsNegativeSmtTerm(raw: string) -> bool`

Identifies parenthesized negative SMT-LIB2 integer terms (`(- n)`).

- Returns `result == (starts_with(raw, "(- ") and ends_with(raw, ")"))`

| raw | returns |
| --- | --- |
| "(- 5)" | true |
| "42" | false |
| "(- 5" | false |
