# Floorplan/Spec/PermissionRules

Z3-proved capability canonicalization, `## Permissions` policy evaluation, and ASP.NET Core endpoint authorization decision rules.

## Permissions
- Only: `pure`

## Behavior

### `CanonicalizeCapability(token: string) -> string`

Maps VerifiedMark Core v0.1 capability vocabulary aliases to canonical lowercase capability tokens.

- When `token == "database"`, returns `result == "db"`
- When `token == "time"`, returns `result == "clock"`
- When `token == "random"`, returns `result == "rng"`
- When `token == "filesystem"`, returns `result == "fs"`
- When `token == "network" or token == "sockets"`, returns `result == "net"`
- When `token == "i/o"`, returns `result == "io"`
- When `token == "memory"`, returns `result == "alloc"`
- When `token == "none"`, returns `result == "pure"`
- When `token != "database" and token != "time" and token != "random" and token != "filesystem" and token != "network" and token != "sockets" and token != "i/o" and token != "memory" and token != "none"`, returns `result == token`

| token | returns |
| --- | --- |
| "database" | "db" |
| "time" | "clock" |
| "random" | "rng" |
| "filesystem" | "fs" |
| "network" | "net" |
| "sockets" | "net" |
| "i/o" | "io" |
| "memory" | "alloc" |
| "none" | "pure" |
| "IOrderRepository" | "IOrderRepository" |

### `IsValidAuthRequirement(value: string) -> bool`

Validates a normalized `- Auth:` permission directive (`none`, `anonymous`, `authenticated`, `policy:<Name>`, or `role:<Name>`).

- Returns `result == (value == "none" or value == "anonymous" or value == "authenticated" or (starts_with(value, "policy:") and len(value) > 7 and not starts_with(value, "policy: ") and not ends_with(value, " ") and not contains(value, "\t")) or (starts_with(value, "role:") and len(value) > 5 and not starts_with(value, "role: ") and not ends_with(value, " ") and not contains(value, "\t")))`

| value | returns |
| --- | --- |
| "none" | true |
| "anonymous" | true |
| "authenticated" | true |
| "policy:AdminOnly" | true |
| "role:Admin" | true |
| "policy:" | false |
| "policy: Admin" | false |
| "role:" | false |
| "jwt" | false |

### `IsValidTenantRequirement(value: string) -> bool`

Validates a normalized lowercase `- Tenant:` permission directive (`none`, `optional`, or `required`).

- Returns `result == (value == "none" or value == "optional" or value == "required")`

| value | returns |
| --- | --- |
| "none" | true |
| "optional" | true |
| "required" | true |
| "strict" | false |
| "" | false |

### `IsCapabilityPermitted(mode: SpecPermissionMode, inAllowed: bool, inDenied: bool) -> bool`

Evaluates least-privilege VerifiedMark capability confinement: explicit denies always win, `Only`/`Allow` require membership in the allowlist, and `Deny`-only/`Unspecified` permit any non-denied capability.

- When `inDenied`, returns `result == false`
- When `not inDenied and (mode == SpecPermissionMode.Only or mode == SpecPermissionMode.Allow)`, returns `result == inAllowed`
- When `not inDenied and (mode == SpecPermissionMode.Deny or mode == SpecPermissionMode.Unspecified)`, returns `result == true`

| mode | inAllowed | inDenied | returns |
| --- | --- | --- | --- |
| Only | true | false | true |
| Only | false | false | false |
| Only | true | true | false |
| Allow | true | false | true |
| Allow | false | false | false |
| Allow | true | true | false |
| Deny | false | false | true |
| Deny | false | true | false |
| Unspecified | false | false | true |
| Unspecified | false | true | false |

### `IsEndpointAuthSatisfied(requiresAuth: bool, allowAnonymous: bool, hasAuthorize: bool, requiresSpecificConstraint: bool, constraintMatched: bool) -> bool`

Evaluates whether an ASP.NET Core endpoint satisfies a slice's `- Auth:` requirement: `[AllowAnonymous]`/`.AllowAnonymous()` always violates required authentication, and policy/role constraints must match explicitly.

- When `not requiresAuth`, returns `result == true`
- When `requiresAuth and allowAnonymous`, returns `result == false`
- When `requiresAuth and not allowAnonymous and not hasAuthorize`, returns `result == false`
- When `requiresAuth and not allowAnonymous and hasAuthorize and requiresSpecificConstraint`, returns `result == constraintMatched`
- When `requiresAuth and not allowAnonymous and hasAuthorize and not requiresSpecificConstraint`, returns `result == true`

| requiresAuth | allowAnonymous | hasAuthorize | requiresSpecificConstraint | constraintMatched | returns |
| --- | --- | --- | --- | --- | --- |
| false | false | false | false | false | true |
| true | true | true | false | true | false |
| true | false | false | false | false | false |
| true | false | true | false | false | true |
| true | false | true | true | false | false |
| true | false | true | true | true | true |
