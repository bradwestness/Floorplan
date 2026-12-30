# site/main

Pure-Terrane static site builder CLI for `floorplan.westness.cc`.
Renders `index.html` and `sitemap.xml` from compile-time verified Tarmac templates
(`site/views/index.trn.html` and `site/views/sitemap.trn.xml`), verifies internal links and
`#anchor` targets at build time via `ext/slipform/site_index::ssg_check_links`, writes
`terrane.boot.mjs` from `ext/browser/bridge::boot_module_js()`, copies static assets (`styles.css`,
`robots.txt`, `og-image.png`) into the target output directory, and supports `--serve [--port <N>]`
zero-Node live-reload local preview via `ext/slipform/serve::slipform_serve`.

## Permissions
- Only: `alloc, async, clock, fs, io, net, rng`

## Dependencies
- `std` (allow: `alloc, async, clock, fs, io, net, rng`)
- `ext/slipform` (allow: `alloc, async, clock, fs, io, net, rng`)
- `ext/browser` (allow: `alloc`)

## Limits
- Wasm size: <= 768 KB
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

### `parse_port_or(s: bytes, def_port: int) -> int`

Parses an ASCII decimal TCP port in `1..=65535` from `s`, falling back to `def_port` (or `8080`
when `def_port` is out of range) on empty or invalid input.

- Returns `1 <= result <= 65535`

| s | def_port | returns |
| --- | --- | --- |
| "8080" | 8080 | 8080 |
| "3000" | 8080 | 3000 |
| "" | 8080 | 8080 |
| "99999" | 8080 | 8080 |
| "abc" | 8080 | 8080 |

### `main(args: string) -> int`

Runs the static site build targeting relative output directory `args` (defaulting to
`"site-dist"` when omitted) and audits rendered HTML links with
`ext/slipform/site_index::ssg_check_links`. Pass `--serve` (with optional `--port <N>`, default
`8080`) to build and launch Slipform's live-reload preview server on `127.0.0.1:<port>`. Returns
`0` on success or `1` on broken links, write/copy error, or bind failure.

- Returns `result == 0 or result == 1`
