# Inventory/CapRules

Sample .NET Profile (`verifiedmark-dotnet/0.2`) specification exercising `Nullable<T>`, `null` contract equality, `## Constants`, and `Overflow: bv`.

## Permissions
- Only: `pure`

## Constants
- `DEFAULT_CAP = 100`
- `LOW_BYTE_MASK = 0xFF`

## Limits
- Overflow: bv

## Behavior

### `ClampWithCap(qty: int, cap: int?) -> int`

Clamps a quantity against an optional cap, returning `qty` unchanged when `cap` is `null`.

- Given `qty >= 0`
- Given `cap != null implies cap.Value >= 0`
- When `cap == null`, returns `result == qty`
- When `cap != null and qty > cap.Value`, returns `result == cap.Value`
- Returns `result >= 0`

| qty | cap | returns |
| --- | --- | --- |
| 25 | null | 25 |
| 150 | DEFAULT_CAP | DEFAULT_CAP |

### `MaskOptional(flags: int?) -> int?`

Masks the low byte of an optional 32-bit flag word, preserving `null`.

- When `flags == null`, returns `result == null`
- When `flags != null`, returns `result != null and result.Value == (flags.Value & LOW_BYTE_MASK)`

| flags | returns |
| --- | --- |
| null | null |
| 0x1234 | 0x34 |
