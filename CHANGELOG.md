# Changelog

## v1.0.0

- Initial Windows x64 release.
- PE/x64 experiment descriptor discovery with inline slice precursor and pointer-table traversal.
- RIP-relative `.text` reference resolution and `.pdata` function boundary mapping with chained x64 unwind records.
- `--check` inspection mode for read-only evaluator reporting.
- Verified against `phoenix-2.0.102170` (2 evaluators, RVAs `0x10863261` and `0x108CB75C`).
- `build.bat` for building with the built-in Windows C# compiler.
