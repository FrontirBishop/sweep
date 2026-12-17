# Decision record

Written December 2026, while building Sweep 1.0.

## Requirements

- Replace CCleaner with a cleaner that has no pop-ups, nags or paid tiers.
- Cover what people use CCleaner for: temp files, Recycle Bin, dumps, logs, Windows Update leftovers, Delivery Optimization, shader caches, prefetch, DNS, disk check fragments, browser and app caches.
- Make storage easy: free a chosen amount of space, move what Windows doesn't need on the system drive to another drive, and keep shortcuts working when things move.
- Free and open source, with nothing running in the background.

## Minimum components

- One WPF program (.NET 10), no service, no installer, no tray icon. Two builds of it: framework-dependent (small) and self-contained (one file, nothing to install).
- Tabs: Clean, Storage, Space, Startup, Updates.
- An opt-in weekly task in Task Scheduler for quiet cleaning (CCleaner's paid "scheduled cleaning").
- The program relaunches itself with admin rights only for the items that need them, once per batch.
- Moves use Windows' own tools: robocopy for copying, a junction for the old path, SHSetKnownFolderPath for user folders.
- A self-test (`--selftest`) and an off-screen renderer (`--snapshot`, `--demo`) so the safety rules and the screens can be checked without touching a real PC.

## Rejected

- Registry cleaner: no measurable benefit, real risk of breaking installed programs.
- Driver updater: Windows Update and the graphics card makers' own apps do this safely.
- Clearing event logs, jump lists and other history traces: frees no space and removes troubleshooting evidence.
- Thumbnail cache: Explorer keeps it locked; deleting it needs an Explorer restart.
- Duplicate finder and drive wiper: they act on personal files, a real data-loss risk for little gain; wiping free space is pointless on SSDs.
- Previous Windows installation (Windows.old): exists only for 10 days after a big Windows update and needs Disk Cleanup's own handler.
- Browser extension manager, bulk uninstaller, cloud drive cleaner, file recovery: separate tools do these better.
- Moving graphics shader caches: Explorer, the Start menu and every program that draws keep them open, so they cannot move while anyone is signed in.
- Applying shortcut fixes found only by file name: a name search finds old copies and build folders as often as the real program, so those are offered, never applied.

## Primary risks

- Deleting something still needed: mitigated by age rules, open-app checks, never following links, and cache-only browser cleaning.
- A move that breaks a program or loses files: the folder is locked by renaming before copying, the copy is checked, the old copy is deleted last, any failure rolls back, and folders with services, drivers or running programs are never offered.
- Sizes that promise space that never comes back: sizes are real disk use (sparse files, hard links and cloud placeholders are measured as they are).
- winget output is text, not data: it is parsed by the column positions in its header line, with a fallback for other languages.

## Summary

A Windows cleaner and storage manager that does the useful parts of CCleaner and WizTree, adds a safe way to move big folders to another drive, and stays out of the way: no ads, no service, no paid tiers.
