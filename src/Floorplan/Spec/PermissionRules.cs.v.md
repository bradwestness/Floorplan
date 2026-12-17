# Floorplan/Spec/PermissionRules

Z3-proved capability canonicalization, `## Permissions` policy evaluation, and ASP.NET Core endpoint authorization decision rules.

## Permissions
- Only: `pure`

## Behavior

### `CanonicalizeCapability(token: string) -> string`

Returns a capability token unchanged under VerifiedMark Core v0.2 (legacy v0.1 aliases were removed).

- Returns `result == token`

| token | returns |
| --- | --- |
| "pure" | "pure" |
| "db" | "db" |
| "clock" | "clock" |
| "io" | "io" |
| "tenant" | "tenant" |
| "IOrderRepository" | "IOrderRepository" |

### `IsRemovedCapabilityAlias(token: string) -> bool`

Returns `true` if `token` is a removed VerifiedMark v0.1 lowercase capability alias (`none`, `memory`, `i/o`, `console`, `time`, `random`, `filesystem`, `database`, `network`, or `sockets`).

- Returns `result == (token == "none" or token == "memory" or token == "i/o" or token == "console" or token == "time" or token == "random" or token == "filesystem" or token == "database" or token == "network" or token == "sockets")`

| token | returns |
| --- | --- |
| "none" | true |
| "memory" | true |
| "i/o" | true |
| "console" | true |
| "time" | true |
| "random" | true |
| "filesystem" | true |
| "database" | true |
| "network" | true |
| "sockets" | true |
| "pure" | false |
| "io" | false |
| "db" | false |
| "IOrderRepository" | false |

### `IsValidAuthRequirement(value: string) -> bool`

Validates a normalized `- Auth:` permission directive (`none`, `authenticated`, `policy:<Name>`, or `role:<Name>`).

- Returns `result == (value == "none" or value == "authenticated" or (starts_with(value, "policy:") and value != "policy:" and not starts_with(value, "policy: ") and not ends_with(value, " ") and not contains(value, "\t")) or (starts_with(value, "role:") and value != "role:" and not starts_with(value, "role: ") and not ends_with(value, " ") and not contains(value, "\t")))`

| value | returns |
| --- | --- |
| "none" | true |
| "anonymous" | false |
| "authenticated" | true |
| "policy:AdminOnly" | true |
| "role:Admin" | true |
| "policy:" | false |
| "policy: Admin" | false |
| "role:" | false |
| "jwt" | false |

### `IsValidTenantRequirement(value: string) -> bool`

Validates a normalized lowercase `- Tenant:` permission directive (`none` or `required`).

- Returns `result == (value == "none" or value == "required")`

| value | returns |
| --- | --- |
| "none" | true |
| "optional" | false |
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
