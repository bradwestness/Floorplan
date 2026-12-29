# site/main

Pure-Terrane static site builder CLI for `floorplan.westness.cc`.
Renders `index.html` and `sitemap.xml` from compile-time verified Tarmac templates
(`site/views/index.trn.html` and `site/views/sitemap.trn.xml`), writes `terrane.boot.mjs` from
`ext/browser/bridge::boot_module_js()`, and copies static assets (`styles.css`, `robots.txt`,
`og-image.png`) into the target output directory.

## Permissions
- Only: `alloc, io, fs`

## Dependencies
- `std` (allow: `alloc, io, fs`)
- `ext/browser` (allow: `alloc`)

## Limits
- Wasm size: <= 512 KB
- Memory: <= 16 MB
- Fuel: <= 200,000,000
- Overflow: checked

## Behavior

### `join_path(dir: bytes, rel: bytes) -> bytes`

Joins relative output directory `dir` and relative path `rel` with a single `/` separator when
`dir` is non-empty and does not already end with `/`.

- Returns `len(result) >= len(rel)`

| dir | rel | returns |
| --- | --- | --- |
| "site-dist" | "index.html" | "site-dist/index.html" |
| "site-dist/" | "styles.css" | "site-dist/styles.css" |
| "" | "robots.txt" | "robots.txt" |

### `main(args: string) -> int`

Runs the static site build targeting relative output directory `args` (defaulting to
`"site-dist"` when empty). Returns `0` on success or `1` on error.

- Returns `result == 0 or result == 1`
