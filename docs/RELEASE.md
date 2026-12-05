# Release notes — Windows x64 (0.9.1)

This release is Windows x64 only. The UI is WPF and the tray, floating ball,
toast, and Windows credential storage are Windows-specific.

## Assets

| Asset | Size (approx.) | Requires .NET | Notes |
|---|---:|---|---|
| `LMonitor-0.9.1-win-x64.exe` | 192.8 MiB | no | self-contained single file; recommended default |
| `LMonitor-0.9.1-win-x64-framework-dependent.zip` | 14.3 MiB compressed (32.8 MiB exe) | .NET 8 Desktop Runtime x64 | smaller download; DLLs are bundled into a single exe |
| `LMonitor-0.9.1-win-x64-folder.zip` | 87.3 MiB compressed (198.7 MiB unpacked) | no | self-contained folder with the runtime and all DLLs |
| `SHA256SUMS.txt` | small | — | verify downloads |

## Why the self-contained exe is large

`Monitor.exe` is a .NET single-file bundle, not a statically linked C++ binary.
It contains:

- the .NET 8 runtime and Windows Desktop runtime (CoreCLR/JIT, base class
  libraries, WPF/WinForms components);
- application assemblies (`Monitor.*`) and NuGet dependencies (OxyPlot,
  SSH.NET, gRPC, LibreHardwareMonitor, H.NotifyIcon, etc.);
- the trimmed `linux-x64` Agent (about 16.8 MiB) embedded as a resource.

The self-contained folder build has about 415 files and 198.7 MiB, while the
framework-dependent folder is about 7 files and 32.8 MiB. Managed assemblies
are separate DLLs in a folder build but bundled into the single file by the
.NET single-file host. Native runtime libraries are bundled/extracted at
startup; they are not statically linked into one native executable.

## Build a release locally

```powershell
powershell -ExecutionPolicy Bypass -File scripts\release.ps1 -Version 0.9.1
```

The output is under `artifacts\release\`. The GitHub workflow builds the same
assets from a `v*` tag and publishes a Release.

## Verification

1. Check `SHA256SUMS.txt`.
2. Run on a clean Windows 10/11 x64 VM without the .NET Desktop Runtime for the
   self-contained assets.
3. For the framework-dependent asset, install the .NET 8 Desktop Runtime x64.
4. Test SSH host-key verification, a failed/denied host, and the floating ball
   context menu in both themes.

## Cross-platform status

Not included in this release. The current `Monitor.Cli` project targets
`net8.0-windows`, enables WPF, and references `Monitor.Ui` and the Windows-only
`Monitor.Collectors`; it therefore cannot publish a working linux-x64 or
osx-x64 CLI as-is. A future cross-platform effort needs:

- a separate `net8.0` CLI host without WPF/UI references;
- platform abstractions for the local collector, DPAPI credential storage, and
  Win32 console attachment;
- an Avalonia (or web) UI if a graphical UI is wanted off Windows;
- Agent builds for Linux/macOS x64/arm64.

`Monitor.Core` and `Monitor.Parsers` are platform-neutral and are the best
candidates to reuse first. Remote SSH/Agent commands can become cross-platform;
Windows-local collection, `--ui`, `--ball`, and `--set-password` remain
Windows-specific unless separate implementations are added.
