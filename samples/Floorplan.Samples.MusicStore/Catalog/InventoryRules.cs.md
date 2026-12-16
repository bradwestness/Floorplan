# MusicStore/Catalog/InventoryRules

Checked-overflow stock reservation and warehouse restock rules for vinyl & physical album inventory.

## Permissions
- Only: `pure`

## Limits
- Overflow: checked

## Behavior

### `CanReserve(stockCount: int, requestedQty: int, maxPerOrder: int) -> bool`

Checks whether a requested album quantity can be reserved within available stock and per-order purchase limits.

- Given `0 <= stockCount <= 1000000`
- Given `1 <= maxPerOrder <= 1000`
- When `requestedQty <= 0`, returns `result == false`
- When `requestedQty > maxPerOrder`, returns `result == false`
- When `requestedQty > stockCount`, returns `result == false`
- Returns `result == (requestedQty > 0 and requestedQty <= maxPerOrder and requestedQty <= stockCount)`

| stockCount | requestedQty | maxPerOrder | returns |
| --- | --- | --- | --- |
| 10 | 3 | 5 | true |
| 10 | 6 | 5 | false |
| 2 | 3 | 5 | false |
| 10 | 0 | 5 | false |

### `ReserveStock(stockCount: int, requestedQty: int) -> int`

Computes remaining stock after a validated reservation without signed integer overflow.

- Given `0 <= stockCount <= 1000000`
- Given `0 <= requestedQty <= stockCount`
- Returns `result == stockCount - requestedQty`
- Returns `0 <= result <= stockCount`

| stockCount | requestedQty | returns |
| --- | --- | --- |
| 10 | 3 | 7 |
| 5 | 5 | 0 |
| 12 | 0 | 12 |

### `Restock(stockCount: int, addedQty: int, warehouseCap: int) -> int`

Adds incoming shipment stock while clamping at `warehouseCap` without signed integer overflow.

- Given `0 <= stockCount <= warehouseCap`
- Given `0 <= addedQty <= 1000000`
- Given `0 <= warehouseCap <= 1000000`
- Returns `stockCount <= result <= warehouseCap`
- When `stockCount + addedQty <= warehouseCap`, returns `result == stockCount + addedQty`
- When `stockCount + addedQty > warehouseCap`, returns `result == warehouseCap`

| stockCount | addedQty | warehouseCap | returns |
| --- | --- | --- | --- |
| 10 | 5 | 100 | 15 |
| 90 | 25 | 100 | 100 |
| 0 | 0 | 50 | 0 |
