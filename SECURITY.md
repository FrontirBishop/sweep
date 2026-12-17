# Security

Sweep deletes and moves files, so problems that could lose data or reach files it should not touch matter most: following a link out of a cleaned folder, cleaning a file an open program needs, or a move that leaves a folder half copied.

## Reporting a problem

Please report security problems and data-loss bugs privately through GitHub's
**Security → Report a vulnerability** on this repository, not in a public issue.
Include what you found, how to reproduce it, and the relevant lines of `sweep.log`
(it sits next to Sweep.exe). Remove any file paths or names you would rather not share.

## Checking a download

Every release is built from this repository by GitHub Actions and lists the SHA-256
checksum of each file. To check yours in PowerShell:

```powershell
Get-FileHash .\Sweep-portable.exe -Algorithm SHA256
```
