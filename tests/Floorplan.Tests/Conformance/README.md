# VerifiedMark Core v0.3 Conformance Corpus

This directory contains portable, profile-independent VerifiedMark fixtures (`*.v.md`) and profile specimens (`*.wasm.v.md`, `*.cs.v.md`, `*.rs.v.md`) exercising [`SPEC.md`](../SPEC.md):

- `valid/` (`*.v.md`) — Conforming VerifiedMark Core documents that every Core parser MUST accept.
- `invalid/` (`*.v.md`) — Malformed or unsound documents that every conforming parser MUST reject explicitly.
- `profiles/` (`*.wasm.v.md`, `*.cs.v.md`, `*.rs.v.md`) — Canonical ecosystem profile fixtures.
- `reports/` (`*.json`) — Valid and invalid `verifiedmark-report/0.3` JSON fixtures.

Run the structural conformance validator locally:

```bash
python3 scripts/validate-conformance.py
```
