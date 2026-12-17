# Floorplan/Tool/Verification/ProjectGraphRules

Z3-proved policy rules for `<ProjectReference>` filtering, host-provided assembly detection, and topological dependency cycle classification in `dotnet fp verify`.

## Permissions
- Only: `pure`

## Limits
- Overflow: checked

## Behavior

### `IsCompileTimeProjectReference(outputItemType: string, referenceOutputAssembly: string) -> bool`

Determines whether a `<ProjectReference>` element (with lowercased, trimmed `OutputItemType` and `ReferenceOutputAssembly` metadata, or empty strings when omitted) contributes a compile-time assembly reference.

- When `outputItemType == "analyzer" or referenceOutputAssembly == "false"`, returns `result == false`
- When `outputItemType != "analyzer" and referenceOutputAssembly != "false"`, returns `result == true`

| outputItemType | referenceOutputAssembly | returns |
| --- | --- | --- |
| "" | "" | true |
| "" | "true" | true |
| "analyzer" | "" | false |
| "" | "false" | false |
| "analyzer" | "false" | false |

### `IsHostProvidedAssembly(normalizedAssemblyName: string) -> bool`

Determines whether a lowercased assembly name corresponds to a Floorplan host runtime assembly already loaded in `Floorplan.Tool`'s default load context.

- When `normalizedAssemblyName == "floorplan" or normalizedAssemblyName == "floorplan.analyzers" or normalizedAssemblyName == "floorplan.tool"`, returns `result == true`
- When `normalizedAssemblyName != "floorplan" and normalizedAssemblyName != "floorplan.analyzers" and normalizedAssemblyName != "floorplan.tool"`, returns `result == false`

| normalizedAssemblyName | returns |
| --- | --- |
| "floorplan" | true |
| "floorplan.analyzers" | true |
| "floorplan.tool" | true |
| "shared.domain" | false |
| "musicstore.core" | false |

### `HasDependencyCycle(totalNodes: int, sortedNodes: int) -> bool`

Returns `true` if and only if Kahn's topological sort emitted fewer nodes than exist in the project graph, proving a `<ProjectReference>` cycle.

- Given `totalNodes >= 0 and sortedNodes >= 0 and sortedNodes <= totalNodes`
- When `sortedNodes < totalNodes`, returns `result == true`
- When `sortedNodes == totalNodes`, returns `result == false`

| totalNodes | sortedNodes | returns |
| --- | --- | --- |
| 0 | 0 | false |
| 3 | 3 | false |
| 3 | 1 | true |
| 2 | 0 | true |
