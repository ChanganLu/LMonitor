# Third-party notices

LMonitor includes or links the following third-party components. The list is
kept deliberately short at the direct-dependency level; before a public
release, regenerate the complete transitive list and verify every license
text against the package versions in `Directory.Build.props` and the
`PackageReference` items.

| Component | Usage | License |
|---|---|---|
| .NET 8 runtime, WPF, Windows Desktop runtime | self-contained Windows build | MIT |
| OxyPlot / OxyPlot.Wpf | charts | MIT |
| H.NotifyIcon.Wpf | tray icon and notifications | MIT |
| SSH.NET | SSH/SFTP | MIT |
| BouncyCastle.Cryptography | SSH.NET transitive dependency | MIT-style |
| LibreHardwareMonitorLib | local hardware sensors | MPL-2.0 |
| Grpc.AspNetCore / Grpc.Net.Client / Grpc.Core.Api | Agent channel | Apache-2.0 |
| Google.Protobuf | Agent protocol | BSD-3-Clause |
| System.CommandLine | CLI parsing | MIT |
| System.Security.Cryptography.ProtectedData | DPAPI credential storage | MIT |
| HidSharp / DiskInfoToolkit | LibreHardwareMonitor transitive dependencies | see package metadata |

The source repository contains no third-party binaries except the embedded
Agent build, which is produced from this repository's `Monitor.Agent` project
and the packages above.

If you redistribute a modified build, keep this notice and the upstream
license texts with the binary. Consult the package's `LICENSE`/`NOTICE` files
in the NuGet cache for the authoritative text.
