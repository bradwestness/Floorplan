# site_client/main

Browser WebAssembly controller for `floorplan.westness.cc` (`Only: alloc, dom`), replacing all
inline page JavaScript with a Z3-verified `.wasm` module mounted automatically by `terrane.boot.mjs`.

## Permissions
- Only: `alloc, dom`

## Dependencies
- `std/core` (allow: `pure`)
- `std/alloc` (allow: `alloc`)
- `ext/browser` (allow: `alloc, dom`)

## Limits
- Wasm size: <= 64 KB
- Memory: <= 2 MB
- Fuel: <= 2,000,000
- Overflow: checked

## Behavior

### `is_copy_ok(status: bytes) -> bool`

Returns `true` iff clipboard write callback status equals `"ok"`.

- When `len(status) != 2`, returns `result == false`

| status | returns |
| --- | --- |
| "ok" | true |
| "err" | false |
| "" | false |

### `mount() -> unit`

Wires `#theme-toggle` via `ext/browser/ux::mount_theme_toggle` (using `localStorage` key `"theme"`
with `follow_system = true`) and wires `#copy-install` to copy `#install-cmd` text via
`ext/browser/device::clipboard_write`, toggling the `.copied` feedback class for 1600 ms.

- Unchecked: `browser DOM event listeners, timers, and clipboard host FFI`
