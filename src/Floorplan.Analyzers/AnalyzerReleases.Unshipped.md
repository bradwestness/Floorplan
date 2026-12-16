; Unshipped analyzer releases
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
FP0001 | Floorplan.Spec | Error | Invalid *.cs.v.md specification syntax
FP0002 | Floorplan.Capabilities | Error | Ambient capability call is not permitted inside a FloorplanCore type
FP0003 | Floorplan.CoreSubset | Error | Non-Z3-provable datatype is not permitted inside a FloorplanCore type
FP0004 | Floorplan.Dependencies | Error | Non-Floorplan dependency cannot be injected into a FloorplanCore or FloorplanShell type
