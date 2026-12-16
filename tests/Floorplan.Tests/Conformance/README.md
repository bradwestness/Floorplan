# VerifiedMark Core `v0.1` Conformance Fixtures

Vendored directly from [`bradwestness/verifiedmark`](https://github.com/bradwestness/verifiedmark/tree/main/conformance) (`verifiedmark-core/0.1`).

- `valid/` (`01`–`06`): Conforming VerifiedMark Core Level 1 & Level 2 documents that `SpecParser` and `FloorplanSpecGenerator` MUST parse cleanly.
- `invalid/` (`01`–`09`): Non-conforming documents that `SpecParser` MUST reject with `SpecParseException` and `FloorplanSpecGenerator` MUST flag with `FP0001`.
