# Fuzz endpoint counts

## Behavior

### `within_limit(value: i64) -> bool`

- Returns `result == (value <= 7)`

#### Fuzz (1 runs, `value`: int(7..=LIMIT))

- `within_limit(value) == true`

#### Fuzz (2 runs, `value`: int(6..=8))

- `within_limit(value) == (value <= LIMIT)`

## Constants

- `LIMIT = 7`
