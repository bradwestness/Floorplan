# site

Pure-Terrane Slipform + Tarmac static site builder for **`floorplan.westness.cc`**.
Renders `index.html` and `sitemap.xml` from compile-time verified Tarmac `views/*.trn.{html,xml}`
templates (`@extends`, `@slot`, `@yield`, `@include`, `@theme`), emits `terrane.boot.mjs` via
`ext/browser/bridge::boot_module_js()`, and copies static site assets (`styles.css`, `robots.txt`,
`og-image.png`) into `<out_dir>`.

## Permissions
- Only: `alloc, io, fs, dom`

## Dependencies
- `std` (allow: `alloc, io, fs`)
- `ext/browser` (allow: `alloc, dom`)

## Entrypoint
- `main`

## Limits
- Wasm size: <= 512 KB
- Memory: <= 16 MB
- Fuel: <= 200,000,000
- Overflow: checked
