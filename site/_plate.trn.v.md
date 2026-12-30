# site

Pure-Terrane Slipform + Tarmac static site builder for **`floorplan.westness.cc`**.
Renders `index.html` and `sitemap.xml` from compile-time verified Tarmac `views/*.trn.{html,xml}`
templates (`@extends`, `@slot`, `@yield`, `@include`, `@theme`), verifies internal links and
`#anchor` fragments at build time via `ext/slipform/site_index::ssg_check_links`, emits
`terrane.boot.mjs` via `ext/browser/bridge::boot_module_js()`, copies static site assets
(`styles.css`, `robots.txt`, `og-image.png`) into `<out_dir>`, and supports zero-Node live-reload
local preview (`--serve [--port <N>]`) via `ext/slipform/serve::slipform_serve`.

## Permissions
- Only: `alloc, async, clock, fs, io, net, rng, dom`

## Dependencies
- `std` (allow: `alloc, async, clock, fs, io, net, rng`)
- `ext/slipform` (allow: `alloc, async, clock, fs, io, net, rng`)
- `ext/browser` (allow: `alloc, dom`)

## Entrypoint
- `main`

## Limits
- Wasm size: <= 768 KB
- Memory: <= 16 MB
- Fuel: <= 200,000,000
- Overflow: checked
