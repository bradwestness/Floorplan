# site_client

Pure-Terrane, Z3-verified browser WebAssembly controller (`Only: alloc, dom`) powering client-side
interactivity for **`floorplan.westness.cc`**: light/dark studio theme toggle (`#theme-toggle` with
`matchMedia` follow-system behavior and `localStorage` persistence under `"theme"`) and one-click
install-command clipboard copy (`#copy-install` / `#install-cmd` with timed `.copied` confirmation).

Compiled to `wasm/site.wasm` and loaded via `terrane.boot.mjs` (`ext/browser/bridge::boot_module_js()`)
with zero hand-written UI JavaScript.

## Permissions
- Only: `alloc, dom`

## Dependencies
- `std/core` (allow: `pure`)
- `std/alloc` (allow: `alloc`)
- `ext/browser` (allow: `alloc, dom`)

## Entrypoint
- `main::mount`

## Limits
- Wasm size: <= 64 KB
- Memory: <= 2 MB
- Fuel: <= 2,000,000
- Overflow: checked
