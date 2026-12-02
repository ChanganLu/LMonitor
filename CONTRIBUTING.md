# Contributing

1. Use .NET 8 SDK (the repository is built with the .NET 8 target framework).
2. Build and test:
   ```powershell
   dotnet build Monitor.sln
   dotnet test tests\Monitor.Tests\Monitor.Tests.csproj
   ```
3. Keep the instance-key contract `(serverId, type, selector)` intact.
4. Do not commit real SSH hosts, usernames, private-key paths, passwords, or
   customer host names. Use the RFC 5737 documentation ranges
   (`192.0.2.0/24`, `198.51.100.0/24`, `203.0.113.0/24`) in examples.
5. For Windows release changes, run `scripts\release.ps1` and verify the
   generated checksums.
6. Keep UI strings in Chinese consistent with the existing application.

Pull requests should include tests for behavior changes. Report security
issues through the process in `SECURITY.md`, not public issues.
