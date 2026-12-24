# PhoenixEvalPatch

A small Windows x64 PE patcher for experiment evaluator functions in the Discord Phoenix desktop client.

It scans `.rdata` for experiment descriptor slices, resolves the corresponding code references in `.text`, maps each reference to its function boundary through `.pdata` (including chained x64 unwind entries), and rewrites the evaluator entry point to `B0 01 C3` (`mov al, 1; ret`), returning `Some(true)` for the Rust enum result.

Verified against `phoenix-2.0.102170`. Target experiment identifiers are listed in `TargetExperiments` in `PhoenixEvalPatch.cs`.

Based on the PE/x64 host logic from [Vendicated/DiscordPhoenixPatcher](https://github.com/Vendicated/DiscordPhoenixPatcher) (ISC); see [LICENSE](LICENSE).

---

## Requirements

- Windows x64
- Built-in .NET Framework C# compiler: `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe` (no Node.js or .NET SDK needed)

## Build

```bat
build.bat
```

Output: `PhoenixEvalPatch.exe` in the same directory.

## Usage

Locate the installed client folder:

```powershell
Get-ChildItem "$env:LOCALAPPDATA\Discord" -Directory -Filter 'phoenix-*'
```

Inspect a binary without modifying it:

```powershell
.\PhoenixEvalPatch.exe --check "$env:LOCALAPPDATA\Discord\phoenix-2.0.102170\Discord.exe"
```

Write a patched copy to a separate path:

```powershell
.\PhoenixEvalPatch.exe "$env:LOCALAPPDATA\Discord\phoenix-2.0.102170\Discord.exe" "$env:TEMP\Discord_patched.exe"
```

Expected output:

```text
Image: ...\phoenix-2.0.102170\Discord.exe (x64 PE, ImageBase 0x140000000)
  2026-11-phoenix-app-access: 3 slot(s)
  2026-12-phoenix-app-access-desktop: 3 slot(s)
  evaluator RVA 0x10863261 file 0x10862661 [unpatched]
  evaluator RVA 0x108CB75C file 0x108CAB5C [unpatched]
Wrote patched image (2 patch(es)): ...\Discord_patched.exe
```

`--check` reports `[already patched]` once the three bytes are in place.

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

Client updates replace `Discord.exe` with an unpatched copy. Re-run the build and replacement steps against the new version folder. If a new experiment identifier is introduced, add it to `TargetExperiments` and rebuild.
