param()
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    dotnet test tests/Monitor.Tests/Monitor.Tests.csproj --nologo
    exit $LASTEXITCODE
} finally {
    Pop-Location
}
