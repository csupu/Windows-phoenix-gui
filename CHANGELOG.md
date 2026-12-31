# Changelog

## v1.3.0

- Added `PhoenixReadyApp.exe` (source in `windows-app/`), a Windows installer window with a self-updater, automatic re-patching after Discord updates, and problem reports. The existing tools are unchanged.
- The app keeps Vencord working in regular Discord and gives Phoenix its own shortcuts.
- Optional: show the hidden Experiments page in Phoenix.

## v1.2.0

- Added Linux x86-64 support: `PhoenixReadyLinux.py` (single-file one-click installer with embedded ELF64 engine) and `PhoenixEvalPatchLinux.py` (standalone ELF patcher).
- ELF64 engine resolves experiment descriptor slots across non-executable sections, RIP-relative `.text` references, and function boundaries from `.eh_frame` FDE/CIE records (PIE and non-PIE).
- Linux installer discovers `~/.config/discord` plus `/opt/discord`, `/usr/share/discord`, `/usr/lib/discord`, closes Discord through `/proc`, keeps `<binary>.orig`, patches atomically, verifies, updates `.desktop` entries, and launches the client; includes `check`, `restore`, and `help`.
- Verified in Ubuntu 24.04 (WSL) against ELF64 non-PIE and PIE fixtures: patched evaluator returns `1`, backup and restore hashes match byte-for-byte.

## v1.1.0

- Added `PhoenixReady.exe`, a one-click installer sharing the `PhoenixEvalPatch.cs` PE engine.
- Auto-detects the newest `phoenix-*` version folder, closes all Discord processes, keeps a clean `Discord.exe.orig`, patches in place, verifies the result, sets `distribution = "phoenix"`, repoints the desktop shortcut, and launches the client.
- Added `check` and `restore` commands plus `--dir`, `--no-processes`, `--no-distribution`, `--no-shortcut`, `--no-launch` options.
- `build.bat` now produces both `PhoenixEvalPatch.exe` and `PhoenixReady.exe`.

## v1.0.0

- Initial Windows x64 release.
- PE/x64 experiment descriptor discovery with inline slice precursor and pointer-table traversal.
- RIP-relative `.text` reference resolution and `.pdata` function boundary mapping with chained x64 unwind records.
- `--check` inspection mode for read-only evaluator reporting.
- Verified against `phoenix-2.0.102170` (2 evaluators, RVAs `0x10863261` and `0x108CB75C`).
- `build.bat` for building with the built-in Windows C# compiler.
