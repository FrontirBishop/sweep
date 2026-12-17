# Sweep changelog

## 1.0.0
- First public release.
- Clean: temp files, Recycle Bin, crash dumps, Windows Update leftovers and old update components, logs, prefetch, disk check fragments, DNS cache, browser caches (Chrome, Edge, Brave, Vivaldi, Firefox), Steam, Epic, Discord, VS Code, Cursor, Slack and Java caches, npm, pip, uv, NuGet and Yarn caches, and old graphics shader caches. Privacy items (history, cookies, recent files) are off unless ticked.
- Close and clean: closes an open app, cleans it, and opens it again (browsers restore their tabs).
- Storage: free up a set amount of space, move folders to another drive with Move back, and fix shortcuts that point at moved or missing programs.
- Space: folders and the largest files on a drive, by real disk use.
- Startup: programs and scheduled tasks that start with Windows, with on/off switches.
- Updates: apps with newer versions through winget.
- Optional weekly clean through Task Scheduler. No service, no tray icon.
- Two builds: Sweep-portable.exe (self-contained) and Sweep.exe (needs the .NET 10 Desktop Runtime).
