<p align="center"><img src="docs/images/icon.png" width="96" alt=""></p>

<h1 align="center">Sweep</h1>

<p align="center"><b>A free Windows cleaner and storage manager. No ads, no upsells, no background service.</b><br>
<a href="https://frontirbishop.github.io/sweep/">Try it in your browser</a> &nbsp;·&nbsp;
<a href="https://github.com/FrontirBishop/sweep/releases/latest/download/Sweep-portable.exe">Download</a> &nbsp;·&nbsp;
<a href="#questions">Questions</a></p>

Sweep clears junk, frees a set amount of space by moving big folders to another drive, fixes the shortcuts that would break, turns off startup programs and updates your apps. It runs only when you open it (or once a week, if you tick that box), and it never shows a pop-up.

**[Interactive readme](https://frontirbishop.github.io/sweep/):** click through a working copy of Sweep's window with example data, right in your browser.

<p align="center"><img src="docs/images/storage-plan.png" width="760" alt="Sweep's Storage tab: asked for 40 GB on C:, it plans to clean 19.8 GB of junk and move one 21.5 GB game to D:"></p>

## What it does

<table>
<tr>
<td width="50%" valign="top"><img src="docs/images/clean.png" alt="The Clean tab: temp files, Recycle Bin, crash dumps and Windows Update leftovers, each with its size and a tick box"><br><b>Clean</b>: temp files, Recycle Bin, crash dumps, Windows Update leftovers, logs, browser and app caches, developer package caches and old shader caches. Each row says what it removes and how much it frees.</td>
<td width="50%" valign="top"><img src="docs/images/storage-moves.png" alt="The Storage tab's move list: games, user folders and programs on C: with their sizes and a Move button each"><br><b>Move to another drive</b>: every folder that can safely live elsewhere, biggest first. Programs and games keep working, and every move has Move back.</td>
</tr>
<tr>
<td valign="top"><img src="docs/images/space.png" alt="The Space tab: folders on C: listed by size with bars and percentages"><br><b>Space</b>: what is using the disk, folder by folder, plus the largest files on the drive.</td>
<td valign="top"><img src="docs/images/startup.png" alt="The Startup tab: programs that start with Windows, each with an on/off switch"><br><b>Startup</b>: programs and scheduled tasks that start with Windows, with the same switches Task Manager uses.</td>
</tr>
<tr>
<td valign="top"><img src="docs/images/storage-shortcuts.png" alt="The Shortcuts card: 3 shortcuts fixed automatically, one with a 'Point it here' suggestion, one dead"><br><b>Shortcuts</b>: shortcuts that point at moved programs are fixed. Ones Sweep can't be sure about are shown for you to decide.</td>
<td valign="top"><img src="docs/images/updates.png" alt="The Updates tab: apps with newer versions from winget, three ticked"><br><b>Updates</b>: apps with newer versions, through winget (built into Windows). Tick and update.</td>
</tr>
</table>

> **About these pictures.** They are the real program running in its `--demo` mode, which fills every tab with made-up example data (a PC belonging to "Alex"). `Sweep.exe --demo <folder>` renders them again.

### Free up a set amount of space

Type how many GB you need on a drive and press **Make a plan**. Sweep cleans junk first, then picks the fewest folders to move: games first, then app data and loose folders, then programs and your own folders. Within each group it prefers one folder that covers what is left over several small ones, and it keeps 5 GB free on the drive it moves to. Untick anything you want to keep, then press **Do it**.

### Close and clean

If an app is open (Chrome, Edge, Steam, Discord, VS Code...), its row is skipped, not cleaned from under it. **Close Chrome and clean** closes it properly, cleans, and opens it again: browsers restore their tabs, Steam and Discord come back minimized, and editors are asked to close normally, never killed.

## How it keeps your files safe

**Cleaning**
- Recent files stay: temp files from the last 24 hours, crash dumps from the last 7 days, logs from the last 14 days, shader caches used in the last 30 days.
- Browser cleaning removes the cache only. History and cookies are separate items, off unless you tick them.
- Files in use are left alone and counted. Links inside cleaned folders are never followed.
- Sizes are what files really take on disk (sparse and hard-linked files are measured properly), so the number shown is the space you get.

**Moving folders**
- Sweep first takes the folder out of use. If any program has a file open, it stops and changes nothing.
- It copies with robocopy (keeping permissions, dates and inner links), checks the file count and size match, leaves a junction at the old path, updates shortcuts, and only then deletes the old copy. Any failure puts everything back.
- Never offered: Windows itself, folders holding a Windows service or driver, folders a running program uses, and graphics shader caches (Windows keeps them open).
- Documents, Downloads, Pictures, Music, Videos and Desktop are also re-pointed the way Windows' own Location tab does it.
- Moved folders go to `<drive>:\Moved from C\<original path>`, and `moves.json` remembers each move for **Move back**.

**Shortcuts**
- Fixed automatically only when Sweep knows where the file went: it moved it, or the same path exists on another drive.
- A file that merely has the same name is offered with **Point it here**; you decide. Dead shortcuts go to the Recycle Bin.

Each release runs Sweep's self-test, which checks these rules on a throwaway folder: junctions, files in use, read-only files, age rules, open apps, sparse files, hard links, and closing and reopening a real windowed app.

## Download

| File | Size | Needs |
|---|---|---|
| [Sweep-portable.exe](https://github.com/FrontirBishop/sweep/releases/latest/download/Sweep-portable.exe) | about 60 MB | Nothing. Any 64-bit Windows 10 or 11 PC. Best for most people. |
| [Sweep.exe](https://github.com/FrontirBishop/sweep/releases/latest/download/Sweep.exe) | about 0.5 MB | The [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64). |

1. Put the file in a folder of its own, for example `Documents\Sweep`. Settings (`settings.json`), the log and the move history (`moves.json`) are saved next to it.
2. Windows may say "Windows protected your PC" because the file is not code-signed. Press **More info**, then **Run anyway**. Each release lists SHA-256 checksums, and every file is built from this source by GitHub Actions.
3. Optional: `Sweep.exe --add-to-start` adds it to the Start menu.

Sweep is built for and tested on Windows 11. It is expected to run on 64-bit Windows 10, but that has not been tested yet.

## Questions

**Will it delete my own files?** No. Cleaning only touches caches, temp folders, logs and dumps, and keeps anything recent. The Recycle Bin row empties the Recycle Bin, as it says.

**What if the drive I moved folders to is unplugged?** Programs that use those folders can't find their files until it is back. Nothing is lost. Move to a drive that stays connected.

**How do I undo a move without Sweep?** Delete the junction at the old path (deleting a junction does not touch the files it points to) and move the folder back from `<drive>:\Moved from C\...`. For Documents and the other user folders, also set the path back on the folder's Location tab.

**Does it connect to the internet?** Sweep itself never does. The Updates tab runs winget, which contacts the winget catalogue and each app's publisher when you check or update. Nothing about you is collected or sent.

**How do I remove it?** Untick the weekly clean if you turned it on, move back anything you want back, then delete Sweep.exe and the files next to it. There is no installer.

**Why no registry cleaner or driver updater?** Registry cleaners free no meaningful space and can break installed programs. Drivers are best updated by Windows Update or your graphics card's own app.

## Command line

None of these open a window.

| Switch | What it does |
|---|---|
| `--add-to-start` | Adds Sweep to the Start menu (run again if you move it). |
| `--schedule on\|off` | Turns the weekly clean on or off. |
| `--auto` | What the weekly clean runs. Admin-only items are skipped and open apps are left alone. |
| `--clean <ids> <result.json> [--close-apps]` | Cleans the given items (ids as in settings.json). |
| `--moves <requests.json> <results.json>` | Moves folders, or moves them back, from a list of `{ "Path", "DestRoot", "KnownFolder", "Name", "Back" }`. The Storage tab's admin helper. |
| `--fix-shortcuts <results.json>` | Applies the sure shortcut fixes and lists what is still broken, with suggestions. |
| `--startup`, `--task` | The Startup tab's admin helpers. |
| `--selftest <folder ending in sweep-selftest>` | Runs 18 safety checks on a throwaway folder. Exit code 0 means all passed. |
| `--snapshot <folder> [dark\|light]` | Renders each tab of this PC to PNG, off screen, and writes a summary. Changes nothing except flushing the DNS cache. |
| `--demo <folder> [dark\|light]` | The same with made-up example data. |

## Build it yourself

Needs Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
git clone https://github.com/FrontirBishop/sweep
cd sweep
.\build.ps1                  # app\Sweep.exe (needs the .NET 10 Desktop Runtime to run)
.\build.ps1 -Portable        # also dist\Sweep-portable.exe (self-contained)
.\app\Sweep.exe --selftest "$env:TEMP\sweep-selftest"
```

- `src\`: the program (C#, WPF, .NET 10). `Cleaner.cs` is the cleaning catalogue and engine, `Mover.cs` moves folders, `Shortcuts.cs` finds and fixes shortcuts, `Demo.cs` holds the example data.
- `docs\index.html`: the interactive readme (one file, no build step).
- `make-icon.ps1`: draws `src\sweep.ico`.
- [docs/decisions.md](docs/decisions.md): what was built, what was left out, and why.

Bug reports and pull requests are welcome. Please include what you clicked, what you expected and what happened; `sweep.log` next to the exe helps.

## Licence

[MIT](LICENSE). The portable build includes the .NET runtime; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Sweep is not affiliated with CCleaner, BleachBit or Microsoft.
