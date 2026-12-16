# MusicStore/Security/ReceiptChecksum

Deterministic 32-bit two's-complement receipt integrity tag verified in exact Z3 bit-vector (`bv32`) mode.

## Permissions
- Only: `pure`

## Limits
- Overflow: bv32

## Behavior

### `ComputeTag(orderId: int, totalCents: int, tenantId: int) -> int`

Computes a non-negative 31-bit receipt integrity tag using exact 32-bit wrapping arithmetic, hex masks, XOR, and shifts.

- Returns `result >= 0`
- Returns `result == ((((orderId ^ (tenantId << 5)) + (totalCents ^ 0x5A5A)) ^ ((orderId >>> 3) + (tenantId << 1))) & 0x7FFFFFFF)`

| orderId | totalCents | tenantId | returns |
| --- | --- | --- | --- |
| 0 | 0 | 0 | 23130 |
| 16 | 2500 | 1 | 21450 |
| -1 | 23130 | 0 | 1610612736 |

### `VerifyTag(orderId: int, totalCents: int, tenantId: int, expectedTag: int) -> bool`

Verifies that a stored receipt integrity tag is non-negative and matches `ComputeTag`.

- When `expectedTag < 0`, returns `result == false`
- When `expectedTag == ((((orderId ^ (tenantId << 5)) + (totalCents ^ 0x5A5A)) ^ ((orderId >>> 3) + (tenantId << 1))) & 0x7FFFFFFF)`, returns `result == true`
- When `expectedTag != ((((orderId ^ (tenantId << 5)) + (totalCents ^ 0x5A5A)) ^ ((orderId >>> 3) + (tenantId << 1))) & 0x7FFFFFFF)`, returns `result == false`

| orderId | totalCents | tenantId | expectedTag | returns |
| --- | --- | --- | --- | --- |
| 0 | 0 | 0 | 23130 | true |
| 16 | 2500 | 1 | 21450 | true |
| 16 | 2500 | 1 | 21451 | false |
| -1 | 23130 | 0 | 1610612736 | true |
| 16 | 2500 | 1 | -1 | false |
