# PhoenixReady app for Windows

An installer window for the Phoenix evaluator patch. One program of about 120 KB, no admin rights, nothing else to install.

**Unofficial.** It modifies `Discord.exe`, which can break Discord's Terms of Service. Your account carries that risk.

## Use

Run `PhoenixReadyApp.exe` and press **Install**. Discord closes, is patched, and reopens. To undo it, press **Restore original**, or uninstall PhoenixReady from Windows Settings > Apps. The program is not code-signed, so SmartScreen may warn about it.

| Part | Behaviour |
| --- | --- |
| Patch | Same method as `PhoenixEvalPatch.cs`. The result is verified, then swapped in by renaming. |
| Backup | The original stays beside it as `Discord.exe.orig`, and is only restored if it matches the installed build. |
| Discord updates | A tray process notices a new Discord build and patches it, without closing Discord. |
| App updates | Checked at start and every 6 hours from this repository's latest release. A download is used only if it matches the SHA-256 GitHub publishes for it. |
| Problem reports | Saved in `%LOCALAPPDATA%\PhoenixReady\crashes` with the user name and PC name removed. **Send report** opens a pre-filled public issue here. Nothing is sent automatically. |

Discord crashes are read from the Windows Application log. Discord's own crash handler can catch a crash first, so some will not appear.

Commands: `install`, `restore`, `check`, `uninstall`, with `--dir <folder>` and `--no-launch`.

## Experiments

**Show Discord's hidden Experiments** adds the Experiments page to Phoenix settings, like Vencord's Experiments plugin does in regular Discord. It is off by default. Experiments are unfinished features that can break the client, and using them may put your account at risk. If a Phoenix build does not have the page where expected, the option is skipped and the rest of the patch still works.

The method comes from [Vendicated/DiscordPhoenixPatcher](https://github.com/Vendicated/DiscordPhoenixPatcher) (ISC).

## With Vencord

Vencord [does not support Phoenix](https://github.com/Vendicated/Vencord/issues/4890): it modifies regular Discord's JavaScript, and Phoenix has none. If the installer finds Vencord in regular Discord, it keeps both usable:

- The usual Discord shortcuts and launcher still open regular Discord with Vencord.
- Phoenix gets its own **Discord Phoenix** shortcuts.
- The window has a button for each. Using it closes the other client first.

If you add or remove Vencord later, press **Restore original** and then **Install** again.

## Build

Run `build.bat`. It uses the C# compiler that ships with Windows, runs the tests, and writes `dist\PhoenixReadyApp.exe`.

## Publish an update

The updater depends on releases in this repository:

1. Raise `Version` in `src/App.cs` and run `build.bat`.
2. Publish a release tagged with the same version, such as `v1.3.0`, and attach `PhoenixReadyApp.exe` under that exact name.

Every installed copy with updates turned on runs what is published here, so protect the account with two-factor sign-in.

New experiment names go in `TargetExperiments` in `src/PatchEngine.cs` as well as the existing tools.
