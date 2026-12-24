# PhoenixEvalPatch

Windows x64 toolkit for experiment evaluator patching in the Discord Phoenix desktop client. Includes a **one-click installer** (`PhoenixReady.exe`) and a standalone patcher (`PhoenixEvalPatch.exe`).

It scans `.rdata` for experiment descriptor slices, resolves the corresponding code references in `.text`, maps each reference to its function boundary through `.pdata` (including chained x64 unwind entries), and rewrites the evaluator entry point to `B0 01 C3` (`mov al, 1; ret`), returning `Some(true)` for the Rust enum result.

Verified against `phoenix-2.0.102170`. Target experiment identifiers are listed in `TargetExperiments` in `PhoenixEvalPatch.cs`.

Based on the PE/x64 host logic from [Vendicated/DiscordPhoenixPatcher](https://github.com/Vendicated/DiscordPhoenixPatcher) (ISC); see [LICENSE](LICENSE).

---

## Features

- **Descriptor discovery** — finds experiment name slices in `.rdata`, walks inline slice precursors, and follows one level of pointer-table indirection across all non-executable sections.
- **Accurate function boundaries** — resolves RIP-relative `mov`/`lea` references in `.text` and maps them through `.pdata` with chained x64 unwind record support.
- **Multi-experiment support** — patches every matching evaluator; add new identifiers to `TargetExperiments` as client builds change.
- **Inspection mode** — `--check` reports each evaluator RVA, file offset, and whether the image is patched, without writing anything.
- **Deterministic output** — only the target three-byte sequences change; patched output is byte-for-byte reproducible and hash-verifiable.
- **Zero external dependencies** — single C# source file (C# 5 syntax), built with the `csc.exe` already present on Windows; no Node.js, SDK, or third-party packages.
- **Safe replacement flow** — reads input into memory and writes a separate output file; refuses identical input/output paths.
- **One-click installer (`PhoenixReady.exe`)** — detects the newest `phoenix-*` folder, closes all Discord processes, keeps a clean `Discord.exe.orig`, patches in place, verifies the result, sets `distribution = "phoenix"`, points the desktop shortcut at the patched binary, and launches it. Includes `check` and `restore` commands.

---

## How to use

New here? Follow the [Usage Guide](USAGE.md) for complete step-by-step instructions: one-click setup, manual patching, version detection, verification, and restoring the original.

### One-click setup (recommended)

The `v1.1.0` release contains a single file: **`PhoenixReady.exe`**. Download it and double-click it (or run `.\PhoenixReady.exe` in PowerShell).

What happens when you run it:

1. It locates the newest `phoenix-*` folder under `%LOCALAPPDATA%\Discord` and opens its `Discord.exe`.
2. **Discord can be running in the background** — the tool detects every Discord process (including the background/tray client and the crash handler), closes them, and waits until the file handle is released before touching `Discord.exe`. If another process still holds the file, close Discord from the tray and run it again.
3. It writes a clean `Discord.exe.orig` backup, applies the patch, and verifies both evaluators.
4. It sets `distribution = "phoenix"`, points the desktop shortcut at the patched binary, and starts Phoenix.
5. When double-clicked, the window **waits for Enter** before closing so you can read every step.

```powershell
.\PhoenixReady.exe check     # read-only status report
.\PhoenixReady.exe restore   # restore Discord.exe.orig and switch back to app
.\PhoenixReady.exe help      # all options
```

### Manual patching (`PhoenixEvalPatch.exe`)

Build `PhoenixEvalPatch.exe` with `build.bat` (or grab it from the `v1.0.0` release); the `v1.1.0` release ships `PhoenixReady.exe` only.

```powershell
$ph = "$env:LOCALAPPDATA\Discord\phoenix-2.0.102170"
.\PhoenixEvalPatch.exe --check "$ph\Discord.exe"
.\PhoenixEvalPatch.exe "$ph\Discord.exe" "$env:TEMP\Discord_patched.exe"
```

## Build from source

Requirements: Windows x64 with `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe` (no Node.js or .NET SDK needed).

```bat
build.bat
```

Output: `PhoenixEvalPatch.exe` and `PhoenixReady.exe` in the same directory (both share `PhoenixEvalPatch.cs` as the PE engine).

## Usage

```
PhoenixReady.exe [install|restore|check] [--dir <folder>] [--no-processes] [--no-distribution] [--no-shortcut] [--no-launch]
PhoenixEvalPatch.exe <input.exe> <output.exe>
PhoenixEvalPatch.exe --check <input.exe>
```

Locate the installed client folder:

```powershell
Get-ChildItem "$env:LOCALAPPDATA\Discord" -Directory -Filter 'phoenix-*'
```

Expected output on an unpatched `2.0.102170` binary:

```text
Image: ...\phoenix-2.0.102170\Discord.exe (x64 PE, ImageBase 0x140000000)
  2026-11-phoenix-app-access: 3 slot(s)
  2026-12-phoenix-app-access-desktop: 3 slot(s)
  evaluator RVA 0x10863261 file 0x10862661 [unpatched]
  evaluator RVA 0x108CB75C file 0x108CAB5C [unpatched]
Wrote patched image (2 patch(es)): ...\Discord_patched.exe
```

`--check` reports `[already patched]` once the three bytes are in place. Exit codes: `0` success, `1` usage or path error, `2` PE parse or patch error.

## Replacing the binary

1. Close every process under `%LOCALAPPDATA%\Discord`, including the crash handler that keeps a file handle open:

```powershell
Get-Process | Where-Object { $_.Path -and $_.Path.StartsWith("$env:LOCALAPPDATA\Discord") } | Stop-Process -Force
Start-Sleep -Seconds 3
```

2. Keep a copy of the original and install the patched image:

```powershell
$ph = "$env:LOCALAPPDATA\Discord\phoenix-2.0.102170"
Copy-Item "$ph\Discord.exe" "$ph\Discord.exe.orig" -Force
Copy-Item "$env:TEMP\Discord_patched.exe" "$ph\Discord.exe" -Force
```

3. Start `"$ph\Discord.exe"` directly, or point the desktop shortcut to it. The launcher in `%LOCALAPPDATA%\Discord\Discord.exe` can restore the version's original binary during its update check.

4. Verify:

```powershell
.\PhoenixEvalPatch.exe --check "$env:LOCALAPPDATA\Discord\phoenix-2.0.102170\Discord.exe"
```

## After a client update

Client updates replace `Discord.exe` with an unpatched copy. Re-run the patch against the new version folder. If a new experiment identifier is introduced, add it to `TargetExperiments` and rebuild. See [CHANGELOG.md](CHANGELOG.md) and [Releases](../../releases) for version history.
