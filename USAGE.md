# Usage Guide

Step-by-step instructions for `PhoenixReady.exe` / `PhoenixEvalPatch.exe` (Windows x64) and `PhoenixReadyLinux.py` / `PhoenixEvalPatchLinux.py` (Linux x86-64).

---

## One-click setup (`PhoenixReady.exe`)

Download **`PhoenixReady.exe`** from the [latest release](https://github.com/OxygenTech019/PhoenixEvalPatch/releases/latest) and double-click it, or run:

```powershell
.\PhoenixReady.exe
```

It automatically:

1. Finds the newest `phoenix-*` folder under `%LOCALAPPDATA%\Discord` and opens its `Discord.exe`.
2. **Discord may be running in the background** — the tool detects all Discord processes (background/tray client and crash handler), closes them, and waits for the file lock to clear before writing. If the file is still locked, exit Discord from the tray and run it again.
3. Writes a clean `Discord.exe.orig` if no backup exists.
4. Applies the evaluator patch in place and verifies both patches.
5. Sets `distribution = "phoenix"` in `launcher_settings.toml`.
6. Points the desktop shortcut directly at the patched `Discord.exe`.
7. Launches the client.
8. When double-clicked, **waits for Enter** before closing the window so you can read the output.

Other commands:

```powershell
.\PhoenixReady.exe check     # read-only status: [unpatched] / [already patched]
.\PhoenixReady.exe restore   # restore Discord.exe.orig and switch back to app
.\PhoenixReady.exe help      # all options
```

Optional flags for custom installs and testing: `--dir <folder>`, `--no-processes`, `--no-distribution`, `--no-shortcut`, `--no-launch`.

---

## One-click setup on Linux (`PhoenixReadyLinux.py`)

Download **`PhoenixReadyLinux.py`** from the [latest release](https://github.com/OxygenTech019/PhoenixEvalPatch/releases/latest). It is a single self-contained Python 3 file; no packages, compiler, or root required.

```bash
chmod +x PhoenixReadyLinux.py
./PhoenixReadyLinux.py
```

It automatically:

1. Finds the newest `phoenix-*` (or `app-*`) ELF binary under `~/.config/discord` (or `/opt/discord`, `/usr/share/discord`, `/usr/lib/discord`, `~/.local/share/discord`).
2. Closes Discord processes matched through `/proc` and waits until they exit.
3. Writes a clean `<binary>.orig` if no backup exists.
4. Applies the evaluator patch in place with an atomic replace and verifies it.
5. Updates the `Exec=` line in `~/.local/share/applications/discord.desktop` (or `phoenix.desktop`) when present.
6. Launches the patched binary.
7. With no arguments, **waits for Enter** before closing.

Other commands:

```bash
./PhoenixReadyLinux.py check     # read-only status: [unpatched] / [already patched]
./PhoenixReadyLinux.py restore   # restore <binary>.orig
./PhoenixReadyLinux.py help      # all options
```

Optional flags: `--dir <folder>`, `--no-processes`, `--no-shortcut`, `--no-launch`.

Manual ELF patching with `PhoenixEvalPatchLinux.py` (also in the repository):

```bash
python3 PhoenixEvalPatchLinux.py --check /path/to/Discord
python3 PhoenixEvalPatchLinux.py /path/to/Discord /path/to/Discord.patched
```

---

## Manual patching (`PhoenixEvalPatch.exe`)

## 1. Get the tool

Either download `PhoenixEvalPatch.exe` from [Releases](https://github.com/OxygenTech019/PhoenixEvalPatch/releases/latest), or build it from source:

```bat
build.bat
```

No installation, no dependencies, no admin rights required. Keep `PhoenixEvalPatch.exe` anywhere you like (for example `C:\Tools\`).

---

## 2. Find your client version folder

The patcher operates on the `Discord.exe` inside the Phoenix version folder, not on the launcher at `%LOCALAPPDATA%\Discord\Discord.exe`.

Open PowerShell and list the version folders:

```powershell
Get-ChildItem "$env:LOCALAPPDATA\Discord" -Directory -Filter 'phoenix-*' | Select-Object Name, LastWriteTime
```

Pick the newest folder. Example: `C:\Users\You\AppData\Local\Discord\phoenix-2.0.102170`.

Store it in a variable so the rest of the commands are short:

```powershell
$ph = "$env:LOCALAPPDATA\Discord\phoenix-2.0.102170"
```

---

## 3. Inspect the binary (read-only)

Before changing anything, check which evaluators exist and whether the binary is already patched:

```powershell
.\PhoenixEvalPatch.exe --check "$ph\Discord.exe"
```

Unpatched output:

```text
Image: C:\Users\You\AppData\Local\Discord\phoenix-2.0.102170\Discord.exe (x64 PE, ImageBase 0x140000000)
  2026-11-phoenix-app-access: 3 slot(s)
  2026-12-phoenix-app-access-desktop: 3 slot(s)
  evaluator RVA 0x10863261 file 0x10862661 [unpatched]
  evaluator RVA 0x108CB75C file 0x108CAB5C [unpatched]
```

Already patched output shows `[already patched]` on each line — stop here, no further action needed.

If you get `ERROR: No target experiment descriptor found in this binary`, the installed client uses different experiment identifiers. See [Updating for a new client version](#6-updating-for-a-new-client-version).

---

## 4. Generate the patched file

Write the patched image to a **different** path. The input file is never modified:

```powershell
.\PhoenixEvalPatch.exe "$ph\Discord.exe" "$env:TEMP\Discord_patched.exe"
```

Output:

```text
Wrote patched image (2 patch(es)): C:\Users\You\AppData\Local\Temp\Discord_patched.exe
```

Exit codes: `0` success, `1` usage / path error, `2` PE parse or patch error.

---

## 5. Install the patched binary

### 5.1 Close every Discord process

The crash handler holds an open handle to `Discord.exe` and will block the file copy even after the main window closes. Kill all processes under the Discord folder:

```powershell
Get-Process | Where-Object { $_.Path -and $_.Path.StartsWith("$env:LOCALAPPDATA\Discord") } | Stop-Process -Force
Start-Sleep -Seconds 3
```

If the copy still fails with `The process cannot access the file ... because it is being used by another process`, another process (often a PowerShell session that read the file) holds the handle. Identify it with Restart Manager or reboot and perform the copy before opening Discord.

### 5.2 Back up and replace

```powershell
Copy-Item "$ph\Discord.exe" "$ph\Discord.exe.orig" -Force
Copy-Item "$env:TEMP\Discord_patched.exe" "$ph\Discord.exe" -Force
```

### 5.3 Verify the patch

```powershell
.\PhoenixEvalPatch.exe --check "$ph\Discord.exe"
```

Both evaluator lines must say `[already patched]`.

### 5.4 Start the client directly

```powershell
Start-Process "$ph\Discord.exe"
```

Starting through the launcher (`%LOCALAPPDATA%\Discord\Discord.exe`) can restore the original binary during its update check. To avoid that, point the desktop shortcut directly at the patched file:

```powershell
$lnk = "$env:USERPROFILE\Desktop\Discord.lnk"
$sh = New-Object -ComObject WScript.Shell
$s = $sh.CreateShortcut($lnk)
$s.TargetPath = "$ph\Discord.exe"
$s.WorkingDirectory = $ph
$s.Arguments = ''
$s.Save()
```

To restore the original installation later:

```powershell
Get-Process | Where-Object { $_.Path -and $_.Path.StartsWith("$env:LOCALAPPDATA\Discord") } | Stop-Process -Force
Start-Sleep -Seconds 3
Copy-Item "$ph\Discord.exe.orig" "$ph\Discord.exe" -Force
```

Keep the original shortcut target (`C:\Users\You\AppData\Local\Discord\Discord.exe` with arguments `--processStart Discord.exe`) if you want to return to the launcher-managed install.

---

## 6. Updating for a new client version

Client updates create a new `phoenix-<version>` folder with an unpatched `Discord.exe`. Run steps 2–5 against the new folder.

If step 3 reports no target experiment descriptor, the client introduced new experiment identifiers:

1. Open `PhoenixEvalPatch.cs` and find `TargetExperiments`.
2. Add the new identifier string next to the existing ones.
3. Rebuild with `build.bat`.
4. Repeat steps 3–5.

---

## Command reference

| Command | Purpose |
|---|---|
| `PhoenixReady.exe` | One-click detect, close, back up, patch, verify, configure, launch |
| `PhoenixReady.exe check` | Read-only status of the newest `phoenix-*` install |
| `PhoenixReady.exe restore` | Restore `Discord.exe.orig` and switch back to `app` |
| `PhoenixEvalPatch.exe --check <input.exe>` | Read-only: list descriptors, evaluator RVAs, file offsets, patch state |
| `PhoenixEvalPatch.exe <input.exe> <output.exe>` | Write patched copy; input and output paths must differ |
| `PhoenixReadyLinux.py` | Linux one-click detect, close, back up, patch, verify, configure, launch |
| `PhoenixReadyLinux.py check` | Read-only status of the discovered Linux ELF |
| `PhoenixReadyLinux.py restore` | Restore `<binary>.orig` |
| `python3 PhoenixEvalPatchLinux.py --check <input>` | Read-only ELF64 evaluator status (.eh_frame based) |
| `python3 PhoenixEvalPatchLinux.py <input> <output>` | Write patched ELF copy; input and output paths must differ |
| `build.bat` | Compile both Windows executables from the shared `PhoenixEvalPatch.cs` engine |

## Troubleshooting

| Symptom | Cause | Fix |
|---|---|---|
| `process cannot access the file` | Discord, crash handler, or another process holds `Discord.exe` | Kill all processes under `%LOCALAPPDATA%\Discord`; check handles with Restart Manager; retry |
| `No target experiment descriptor found` | Unsupported client version or changed experiment names | Add new identifiers to `TargetExperiments`, rebuild |
| Patch disappears after restart | Launcher or updater restored the original binary | Start `$ph\Discord.exe` directly or repoint the desktop shortcut |
| `Input and output must be different paths` | Same path passed for both arguments | Pass a separate output path, then copy it into place after closing Discord |
