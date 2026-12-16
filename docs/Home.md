# Floorplan Wiki

Welcome to **Floorplan** (`dotnet fp`)—an agent-first Executable Markdown (`*.cs.md`) specification, Roslyn capability confinement, and Z3 formal verification toolkit for .NET / C# applications.

## Philosophy: Review the Floorplan, Not the Wiring

- **Humans own `*.cs.md`:** Concise, GitHub-rendered specifications declaring capabilities (`## Permissions`), formal contracts (`Given` / `When` / `Returns`), state machines, and executable examples.
- **Agents own `*.g.cs`:** Generated and agent-authored C# implementations collapsed in PR diffs via `*.g.cs linguist-generated=true` in `.gitattributes`.
- **Mechanical verification replaces manual code review:** Roslyn capability analyzers (`FP0001`–`FP0002`), Z3 formal proofs on `[FloorplanCore]` types, and deterministic scenario harnesses verify that implementations match their specs.

## Documentation

- [Spec Format (`*.cs.md`)](Spec-Format)
